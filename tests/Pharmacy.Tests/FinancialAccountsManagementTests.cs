using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class FinancialAccountsManagementTests
{
    // ── Migration 28 ────────────────────────────────────────────────────────

    [Fact]
    public void Migration28_FailureRollsBack_RetryPreservesSystemAccounts_AndRepeatIsNoOp()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, """
                ALTER TABLE SalePayments DROP COLUMN FinancialAccountId;
                ALTER TABLE PurchasePayments DROP COLUMN FinancialAccountId;
                ALTER TABLE SaleReturns DROP COLUMN FinancialAccountId;
                ALTER TABLE QuickSaleReturns DROP COLUMN FinancialAccountId;
                ALTER TABLE PurchaseReturns DROP COLUMN FinancialAccountId;
                ALTER TABLE CashVouchers DROP COLUMN FinancialAccountId;
                DROP TABLE IF EXISTS FinancialTransfers;
                DROP INDEX IF EXISTS UX_FinancialAccounts_DefaultMethod;
                DROP INDEX IF EXISTS UX_FinancialAccounts_ClientRequestId;
                DROP TABLE IF EXISTS FinancialAccounts;
                DELETE FROM SchemaMigrations WHERE Version >= 27;
                CREATE TRIGGER TR_Test_Block28 BEFORE INSERT ON SchemaMigrations
                WHEN NEW.Version = 28 BEGIN SELECT RAISE(ABORT, 'forced'); END;
                """);
        }

        Assert.ThrowsAny<Exception>(() => fx.Initializer.Initialize());

        string systemRows;
        string ledger;
        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(27L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM pragma_table_info('FinancialAccounts') WHERE name IN ('Notes','RowVersion','ClientRequestId');"));
            systemRows = SystemRows(conn);
            ledger = LedgerChecksum(conn);
            Exec(conn, "DROP TRIGGER TR_Test_Block28;");
        }

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(48L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 28;"));
        Assert.Equal(systemRows, SystemRows(after));
        Assert.Equal(ledger, LedgerChecksum(after));
        Assert.Equal(8L, Scalar(after, """
            SELECT COUNT(*) FROM pragma_table_info('FinancialAccounts')
            WHERE name IN ('Notes','OpeningJournalEntryId','ClientRequestId','RowVersion',
                           'CreatedByUserId','UpdatedByUserId','DeactivatedAtUtc','DeactivatedByUserId');
            """));
        Assert.Contains("IsActive = 1", Text(after, "SELECT sql FROM sqlite_master WHERE name = 'UX_FinancialAccounts_DefaultMethod';"));
        Assert.Equal(4L, Scalar(after, "SELECT COUNT(*) FROM FinancialAccounts WHERE RowVersion = 1 AND IsSystem = 1;"));
    }

    [Fact]
    public void DefaultMethod_IsUniqueAmongActiveAccountsOnly()
    {
        using var fx = new TestDatabaseFixture();
        var created = Service(fx).Create(Request(fx, "بنك الاختبار"));
        Assert.Null(created.DefaultPaymentMethod);

        using var conn = fx.Factory.OpenConnection();
        Assert.Throws<SqliteException>(() => Exec(conn, $"UPDATE FinancialAccounts SET DefaultPaymentMethod = 'Cash' WHERE Id = '{created.Id}';"));
        Exec(conn, $"UPDATE FinancialAccounts SET IsActive = 0 WHERE Id = '{created.Id}';");
        Exec(conn, $"UPDATE FinancialAccounts SET DefaultPaymentMethod = 'Cash' WHERE Id = '{created.Id}';");
        Assert.Equal("Cash", Text(conn, "SELECT DefaultPaymentMethod FROM FinancialAccounts WHERE Id = 'fin-1110';"));
    }

    // ── Creation & opening balance ───────────────────────────────────────────

    [Fact]
    public void Create_PositiveOpening_PostsBalancedOpeningEntry_ExcludedFromIncomeStatement()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        var reports = new AccountingReportRepository(fx.Factory);
        var incomeBefore = Describe(reports.GetIncomeStatement(DateTime.Today.AddDays(-1), DateTime.Today));

        var account = Service(fx).Create(Request(fx, "بنك الراجحي", opening: 500_000, bank: "الراجحي", number: "123"));

        Assert.StartsWith("1152-", account.AccountCode);
        Assert.False(account.IsSystem);
        Assert.False(account.AllowNegativeBalance);
        Assert.Equal("الراجحي", account.BankName);
        Assert.Equal(500_000, account.BalanceMinor);
        Assert.NotNull(account.OpeningJournalEntryId);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(500_000, LedgerWriter.AccountBalance(conn, null, account.AccountCode));
        Assert.Equal("Asset|Debit|0|1", Text(conn, $"SELECT Type || '|' || NormalSide || '|' || IsSystem || '|' || IsActive FROM Accounts WHERE Id = '{account.AccountId}';"));
        Assert.Equal($"FinancialAccountOpening|{account.Id}|Opening|1",
            Text(conn, $"SELECT SourceType || '|' || SourceId || '|' || SourcePurpose || '|' || IsOpeningBalance FROM JournalEntries WHERE Id = '{account.OpeningJournalEntryId}';"));
        var lines = LedgerWriter.LoadLines(conn, conn.BeginTransaction(), account.OpeningJournalEntryId!);
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.AccountCode == account.AccountCode && l.DebitMinor == 500_000);
        Assert.Contains(lines, l => l.AccountCode == AccountCodes.OpeningEquity && l.CreditMinor == 500_000);

        Assert.Equal(incomeBefore, Describe(reports.GetIncomeStatement(DateTime.Today.AddDays(-1), DateTime.Today)));
        var trial = reports.GetTrialBalance();
        Assert.Equal(trial.Sum(r => r.DebitMinor), trial.Sum(r => r.CreditMinor));
        Assert.Contains(trial, r => r.AccountCode == account.AccountCode && r.BalanceMinor == 500_000);
    }

    [Fact]
    public void Create_ZeroOpening_PostsNoJournalEntry()
    {
        using var fx = new TestDatabaseFixture();
        long entriesBefore;
        using (var conn = fx.Factory.OpenConnection())
            entriesBefore = Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;");

        var account = Service(fx).Create(Request(fx, "محفظة", kind: FinancialAccountKinds.Wallet));

        Assert.Null(account.OpeningJournalEntryId);
        Assert.Equal(0, account.BalanceMinor);
        Assert.StartsWith("1154-", account.AccountCode);
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(entriesBefore, Scalar(after, "SELECT COUNT(*) FROM JournalEntries;"));
    }

    [Fact]
    public void Create_NegativeOpening_RejectedByDefault_PostedReversedWhenAllowed()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var accountsBefore = CountAccounts(fx);

        var error = Assert.Throws<ArgumentException>(() => service.Create(Request(fx, "بنك مكشوف", opening: -10_000)));
        Assert.Equal(FinancialAccountRules.NegativeOpeningMessage, error.Message);
        Assert.Equal(accountsBefore, CountAccounts(fx));

        var account = service.Create(Request(fx, "بنك مكشوف", opening: -10_000, allowNegative: true));
        Assert.True(account.AllowNegativeBalance);
        Assert.Equal(-10_000, account.BalanceMinor);

        using var conn = fx.Factory.OpenConnection();
        var lines = LedgerWriter.LoadLines(conn, conn.BeginTransaction(), account.OpeningJournalEntryId!);
        Assert.Contains(lines, l => l.AccountCode == AccountCodes.OpeningEquity && l.DebitMinor == 10_000);
        Assert.Contains(lines, l => l.AccountCode == account.AccountCode && l.CreditMinor == 10_000);
    }

    [Fact]
    public void Create_SameRequestTwice_ReturnsSameAccount_WithOneOpeningEntry()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var request = Request(fx, "بنك مكرر", opening: 7_000);
        var accountsBefore = CountAccounts(fx);

        var first = service.Create(request);
        var second = service.Create(Request(fx, "بنك مكرر", opening: 7_000, clientRequestId: request.ClientRequestId));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.AccountCode, second.AccountCode);
        Assert.Equal((accountsBefore.Ledger + 1, accountsBefore.Financial + 1), CountAccounts(fx));
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, $"SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'FinancialAccountOpening' AND SourceId = '{first.Id}';"));
        Assert.Equal(7_000, LedgerWriter.AccountBalance(conn, null, first.AccountCode));
    }

    [Fact]
    public void Create_WhenOpeningCannotPost_RollsBackEverything()
    {
        using var fx = new TestDatabaseFixture();
        long outboxBefore;
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, "DELETE FROM AppSettings WHERE Key = 'AccountingCutoverUtc';");
            outboxBefore = Scalar(conn, "SELECT COUNT(*) FROM SyncOutbox;");
        }

        var accountsBefore = CountAccounts(fx);
        var error = Assert.Throws<InvalidOperationException>(() => Service(fx).Create(Request(fx, "بنك فاشل", opening: 1_000)));

        Assert.Equal(FinancialAccountRules.OpeningNotPostedMessage, error.Message);
        Assert.Equal(accountsBefore, CountAccounts(fx));
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(outboxBefore, Scalar(after, "SELECT COUNT(*) FROM SyncOutbox;"));
        Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialAccountCreated';"));
    }

    [Fact]
    public void Create_QueuesAccountBeforeOpeningJournal_WithStableIds_AndLogsActivity()
    {
        using var fx = new TestDatabaseFixture();
        var account = Service(fx).Create(Request(fx, "بنك مزامنة", opening: 2_500));

        using var conn = fx.Factory.OpenConnection();
        var accountSeq = Scalar(conn, $"SELECT SeqNo FROM SyncOutbox WHERE AggregateType = '{SyncAggregateTypes.FinancialAccount}' AND AggregateId = '{account.Id}';");
        var journalSeq = Scalar(conn, $"SELECT SeqNo FROM SyncOutbox WHERE AggregateType = '{SyncAggregateTypes.JournalEntry}' AND AggregateId = '{account.OpeningJournalEntryId}';");
        Assert.True(accountSeq < journalSeq);
        Assert.Matches("^fin-[0-9a-f-]{36}$", account.Id);
        Assert.Matches("^acct-[0-9a-f-]{36}$", account.AccountId);
        Assert.Contains(account.AccountId, Text(conn, $"SELECT PayloadJson FROM SyncOutbox WHERE SeqNo = {accountSeq};"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialAccountCreated';"));
    }

    // ── Account codes ────────────────────────────────────────────────────────

    [Fact]
    public void AccountCodes_DifferAcrossDevices_AndStayUniqueOnOneDevice()
    {
        using var deviceA = new TestDatabaseFixture();
        using var deviceB = new TestDatabaseFixture();
        var a = Service(deviceA).Create(Request(deviceA, "بنك", kind: FinancialAccountKinds.Bank));
        var b = Service(deviceB).Create(Request(deviceB, "بنك", kind: FinancialAccountKinds.Bank));

        Assert.NotEqual(a.AccountCode, b.AccountCode);
        Assert.EndsWith("-001", a.AccountCode);
        Assert.EndsWith("-001", b.AccountCode);
        Assert.Contains(DeviceToken(deviceA), a.AccountCode);
        Assert.Contains(DeviceToken(deviceB), b.AccountCode);

        var a2 = Service(deviceA).Create(Request(deviceA, "بنك 2"));
        Assert.EndsWith("-002", a2.AccountCode);

        using (var conn = deviceA.Factory.OpenConnection())
            Exec(conn, $"UPDATE LocalSequences SET CurrentValue = 0 WHERE Name = '{FinancialAccountRepository.CodeSequenceName}';");
        var a3 = Service(deviceA).Create(Request(deviceA, "بنك 3"));
        Assert.EndsWith("-003", a3.AccountCode);

        Assert.NotEqual(
            FinancialAccountRules.ComposeAccountCode(FinancialAccountKinds.Bank, Guid.NewGuid().ToString(), 1),
            FinancialAccountRules.ComposeAccountCode(FinancialAccountKinds.Bank, Guid.NewGuid().ToString(), 1));
        Assert.True(string.CompareOrdinal(a.AccountCode, AccountCodes.OtherClearing) > 0);
        Assert.True(string.CompareOrdinal(a.AccountCode, AccountCodes.Receivables) < 0);
    }

    // ── Editing ─────────────────────────────────────────────────────────────

    [Fact]
    public void Update_ChangesDescriptiveFieldsOnly_AndKeepsJournalIntact()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var account = service.Create(Request(fx, "بنك قديم", opening: 3_000, bank: "بنك أ", number: "1"));
        string ledgerBefore;
        using (var conn = fx.Factory.OpenConnection())
            ledgerBefore = LedgerChecksum(conn);

        var updated = service.Update(new FinancialAccountUpdateRequest
        {
            Id = account.Id,
            NameAr = "  بنك جديد  ",
            BankName = "بنك ب",
            AccountNumber = "999",
            Notes = "ملاحظة",
            ExpectedRowVersion = account.RowVersion,
            ActingUserId = fx.Admin.Id
        });

        Assert.Equal("بنك جديد", updated.NameAr);
        Assert.Equal("بنك ب", updated.BankName);
        Assert.Equal("999", updated.AccountNumber);
        Assert.Equal("ملاحظة", updated.Notes);
        Assert.Equal(account.AccountCode, updated.AccountCode);
        Assert.Equal(account.Kind, updated.Kind);
        Assert.Equal(account.OpeningJournalEntryId, updated.OpeningJournalEntryId);
        Assert.Equal(account.RowVersion + 1, updated.RowVersion);
        Assert.Equal(3_000, updated.BalanceMinor);

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(ledgerBefore, LedgerChecksum(after));
        Assert.Equal("بنك جديد", Text(after, $"SELECT NameAr FROM Accounts WHERE Id = '{account.AccountId}';"));
        Assert.Contains(new AccountingReportRepository(fx.Factory).GetTrialBalance(), r => r.AccountCode == account.AccountCode && r.AccountNameAr == "بنك جديد");
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialAccountUpdated';"));
    }

    [Fact]
    public void Update_WithStaleRowVersion_IsRejected()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var account = service.Create(Request(fx, "بنك"));
        var edit = new FinancialAccountUpdateRequest { Id = account.Id, NameAr = "أ", ExpectedRowVersion = account.RowVersion, ActingUserId = fx.Admin.Id };
        service.Update(edit);

        var stale = new FinancialAccountUpdateRequest { Id = account.Id, NameAr = "ب", ExpectedRowVersion = account.RowVersion, ActingUserId = fx.Admin.Id };
        var error = Assert.Throws<InvalidOperationException>(() => service.Update(stale));
        Assert.Equal(FinancialAccountRules.ConcurrencyMessage, error.Message);
        Assert.Equal("أ", new FinancialAccountRepository(fx.Factory).GetById(account.Id)!.NameAr);
    }

    [Fact]
    public void Update_SystemAccount_KeepsLedgerNameDefaultsAndNegativeSetting()
    {
        using var fx = new TestDatabaseFixture();
        var cash = new FinancialAccountRepository(fx.Factory).GetById("fin-1110")!;

        var updated = Service(fx).Update(new FinancialAccountUpdateRequest
        {
            Id = cash.Id,
            NameAr = "الصندوق المركزي",
            BankName = "لا ينطبق",
            ExpectedRowVersion = cash.RowVersion,
            ActingUserId = fx.Admin.Id
        });

        Assert.Equal("الصندوق المركزي", updated.NameAr);
        Assert.Null(updated.BankName);
        Assert.Equal(PaymentMethods.Cash, updated.DefaultPaymentMethod);
        Assert.False(updated.AllowNegativeBalance);
        Assert.True(updated.IsSystem && updated.IsActive);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal("الصندوق", Text(conn, "SELECT NameAr FROM Accounts WHERE Code = '1110';"));
    }

    // ── Deactivation ────────────────────────────────────────────────────────

    [Fact]
    public void Deactivate_SystemAccounts_AreRejected()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        foreach (var account in service.List(fx.Admin))
        {
            var error = Assert.Throws<InvalidOperationException>(() => service.Deactivate(Deactivation(fx, account)));
            Assert.Contains("حسابات النظام", error.Message);
        }
        Assert.All(service.List(fx.Admin), a => Assert.True(a.IsActive));
    }

    [Fact]
    public void Deactivate_RejectsNonZeroBalance_DefaultMethod_AndCashboxLink()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);

        var funded = service.Create(Request(fx, "بنك برصيد", opening: 1_000));
        var balanceError = Assert.Throws<InvalidOperationException>(() => service.Deactivate(Deactivation(fx, funded)));
        Assert.Contains("ليس صفراً", balanceError.Message);

        var withDefault = service.Create(Request(fx, "حساب افتراضي"));
        var linked = service.Create(Request(fx, "حساب صندوق", kind: FinancialAccountKinds.Cash));
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, $"UPDATE FinancialAccounts SET DefaultPaymentMethod = 'Wallet' WHERE Id = '{withDefault.Id}';");
            Exec(conn, $"INSERT INTO Cashboxes (Id, NameAr, AccountId, CreatedAtUtc) VALUES ('cashbox-test', 'صندوق فرعي', '{linked.AccountId}', '2026-01-01T00:00:00Z');");
        }

        var repo = new FinancialAccountRepository(fx.Factory);
        Assert.Contains("الافتراضي", Assert.Throws<InvalidOperationException>(() => service.Deactivate(Deactivation(fx, repo.GetById(withDefault.Id)!))).Message);
        Assert.Contains("مرتبط بصندوق", Assert.Throws<InvalidOperationException>(() => service.Deactivate(Deactivation(fx, repo.GetById(linked.Id)!))).Message);
        Assert.All(new[] { funded, withDefault, linked }, a => Assert.True(repo.GetById(a.Id)!.IsActive));
    }

    [Fact]
    public void Deactivate_ZeroBalance_KeepsLedgerAccountHistoryAndReports()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var account = service.Create(Request(fx, "بنك مُغلق", opening: 4_000));
        fx.UnitOfWork.ExecuteImmediate((conn, tx) => LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = "Test",
            SourceId = "zero-out",
            SourcePurpose = JournalPurposes.Post,
            Description = "تصفير اختباري",
            ResponsibleUserId = fx.Admin.Id,
            Lines =
            [
                new JournalLineDraft { AccountCode = AccountCodes.OpeningEquity, DebitMinor = 4_000 },
                new JournalLineDraft { AccountCode = account.AccountCode, CreditMinor = 4_000 }
            ]
        }));

        var current = new FinancialAccountRepository(fx.Factory).GetById(account.Id)!;
        Assert.Equal(0, current.BalanceMinor);
        var deactivated = service.Deactivate(Deactivation(fx, current));

        Assert.False(deactivated.IsActive);
        Assert.NotNull(deactivated.DeactivatedAtUtc);
        Assert.Equal(fx.Admin.Id, deactivated.DeactivatedByUserId);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, $"SELECT IsActive FROM Accounts WHERE Id = '{account.AccountId}';"));
        Assert.Equal(1L, Scalar(conn, $"SELECT COUNT(*) FROM FinancialAccounts WHERE Id = '{account.Id}';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialAccountDeactivated';"));
        Assert.Equal(2, service.GetHistory(fx.Admin, account.Id).Count);
        Assert.Contains(new AccountingReportRepository(fx.Factory).GetTrialBalance(), r => r.AccountCode == account.AccountCode);
        Assert.DoesNotContain(service.List(fx.Admin, includeInactive: false), a => a.Id == account.Id);
        Assert.Contains(service.List(fx.Admin, includeInactive: true), a => a.Id == account.Id && !a.IsActive);

        Assert.Throws<InvalidOperationException>(() => service.Deactivate(Deactivation(fx, deactivated)));
    }

    [Fact]
    public void Activate_PutsAStoppedAccountBackIntoUse_UnlessItsNameWasTaken()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        FinancialAccountActivateRequest Activation(FinancialAccount a, string? user = null) =>
            new() { Id = a.Id, ExpectedRowVersion = a.RowVersion, ActingUserId = user ?? fx.Admin.Id };
        var account = service.Create(Request(fx, "محفظة"));
        Assert.Throws<InvalidOperationException>(() => service.Activate(Activation(account)));

        var stopped = service.Deactivate(Deactivation(fx, account));
        var cashier = fx.Users.Create("act-cash", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => service.Activate(Activation(stopped, cashier.Id)));
        Assert.Throws<InvalidOperationException>(() => service.Activate(Activation(account)));

        var other = service.Create(Request(fx, "محفظة"));
        Assert.Equal(FinancialAccountRules.DuplicateNameMessage, Assert.Throws<InvalidOperationException>(() => service.Activate(Activation(stopped))).Message);
        service.Deactivate(Deactivation(fx, other));

        var active = service.Activate(Activation(stopped));
        Assert.True(active.IsActive);
        Assert.Null(active.DeactivatedAtUtc);
        Assert.Null(active.DeactivatedByUserId);
        Assert.Contains(service.List(fx.Admin, includeInactive: false), a => a.Id == account.Id);
        Assert.False(service.Deactivate(Deactivation(fx, active)).IsActive);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialAccountActivated';"));
    }

    [Fact]
    public void CashierBoxAccount_CanBeStoppedAfterItsBox_AndTheBoxWaitsForItsAccount()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        new CashboxRepository(fx.Factory, fx.UnitOfWork).ConfirmOpening(new OpeningConfirmRequest { CountedCashMinor = 10_000, ActingUserId = fx.Admin.Id, ClientRequestId = "open" });
        var shifts = new CashierShiftRepository(fx.Factory, fx.UnitOfWork);
        var box = shifts.CreateBox(new CashierBoxCreateRequest { NameAr = "صندوق كاشير", CurrencyCode = Money.DefaultSymbol, ActingUserId = fx.Admin.Id, ClientRequestId = "box" });
        FinancialAccount Account() => service.List(fx.Admin, includeInactive: true).Single(a => a.Id == box.FinancialAccountId);
        Assert.Contains("أوقف صندوق الكاشير أولاً", Assert.Throws<InvalidOperationException>(() => service.Deactivate(Deactivation(fx, Account()))).Message);

        box = shifts.UpdateBox(box.Id, false, box.RowVersion, fx.Admin.Id);
        var stopped = service.Deactivate(Deactivation(fx, Account()));
        Assert.Contains("فعّله أولاً", Assert.Throws<InvalidOperationException>(() => shifts.UpdateBox(box.Id, true, box.RowVersion, fx.Admin.Id)).Message);

        service.Activate(new FinancialAccountActivateRequest { Id = stopped.Id, ExpectedRowVersion = stopped.RowVersion, ActingUserId = fx.Admin.Id });
        Assert.True(shifts.UpdateBox(box.Id, true, box.RowVersion, fx.Admin.Id).IsActive);
    }

    // ── Authorization ───────────────────────────────────────────────────────

    [Fact]
    public void Writes_RequireAnActiveUserWithAccountingAccess()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var cashier = fx.Users.Create("cash1", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        var granted = fx.Users.Create("cash2", "1234", "كاشير له المحاسبة", UserRoles.Cashier, allowedTabs: AppNavKeys.Accounting, actingUserId: fx.Admin.Id);
        var noTab = fx.Users.Create("admin2", "1234", "مدير بلا محاسبة", UserRoles.Admin, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        var inactive = fx.Users.Create("admin3", "1234", "مدير موقوف", UserRoles.Admin, actingUserId: fx.Admin.Id);
        using (var conn = fx.Factory.OpenConnection())
            Exec(conn, $"UPDATE Users SET IsActive = 0 WHERE Id = '{inactive.Id}';");

        var accountsBefore = CountAccounts(fx);
        foreach (var user in new[] { cashier, noTab, inactive })
        {
            Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, "ممنوع " + user.Username, actingUserId: user.Id)));
        }
        Assert.Equal(accountsBefore, CountAccounts(fx));

        var target = service.Create(Request(fx, "حساب", actingUserId: granted.Id));
        foreach (var user in new[] { cashier, noTab, inactive })
        {
            Assert.Throws<InvalidOperationException>(() => service.Update(new FinancialAccountUpdateRequest
            {
                Id = target.Id, NameAr = "x", ExpectedRowVersion = target.RowVersion, ActingUserId = user.Id
            }));
            Assert.Throws<InvalidOperationException>(() => service.Deactivate(new FinancialAccountDeactivateRequest
            {
                Id = target.Id, ExpectedRowVersion = target.RowVersion, ActingUserId = user.Id
            }));
        }

        Assert.True(FinancialAccountService.CanManage(fx.Admin));
        Assert.False(FinancialAccountService.CanManage(cashier));
        Assert.False(FinancialAccountService.CanManage(noTab));
        Assert.Equal("حساب", new FinancialAccountRepository(fx.Factory).GetById(target.Id)!.NameAr);
    }

    // ── Existing behavior unchanged ─────────────────────────────────────────

    [Fact]
    public void ExistingSales_StillPostTo1110And1130_AfterNewAccountsExist()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var newCash = service.Create(Request(fx, "صندوق فرعي", kind: FinancialAccountKinds.Cash));
        var newCard = service.Create(Request(fx, "بطاقات فرعية", kind: FinancialAccountKinds.Card));

        SeedSales(fx);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1_500, LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash));
        Assert.Equal(2_000, LedgerWriter.AccountBalance(conn, null, AccountCodes.CardClearing));
        Assert.Equal(0, LedgerWriter.AccountBalance(conn, null, newCash.AccountCode));
        Assert.Equal(0, LedgerWriter.AccountBalance(conn, null, newCard.AccountCode));
    }

    [Fact]
    public void OpeningWizard_TrialBalanceAndCashbox_AreUnaffectedByNewAccounts()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        var reports = new AccountingReportRepository(fx.Factory);
        var previewBefore = Describe(cashbox.PreviewOpening(10_000));
        var trialBefore = TrialWithout(reports, AccountCodes.OpeningEquity);
        var nonCashBefore = string.Join(";", reports.GetNonCashSummary(DateTime.Today.AddDays(-1), DateTime.Today).Select(r => $"{r.AccountNameAr}:{r.InMinor}:{r.OutMinor}"));

        var service = Service(fx);
        var bank = service.Create(Request(fx, "بنك جديد", opening: 90_000));
        var wallet = service.Create(Request(fx, "محفظة", kind: FinancialAccountKinds.Wallet, opening: 5_000));

        Assert.Equal(previewBefore, Describe(cashbox.PreviewOpening(10_000)));
        Assert.Equal(trialBefore, TrialWithout(reports, AccountCodes.OpeningEquity, bank.AccountCode, "1154-"));
        var nonCashAfter = reports.GetNonCashSummary(DateTime.Today.AddDays(-1), DateTime.Today);
        foreach (var before in nonCashBefore.Split(';', StringSplitOptions.RemoveEmptyEntries))
            Assert.Contains(nonCashAfter, r => $"{r.AccountNameAr}:{r.InMinor}:{r.OutMinor}" == before);
        Assert.Contains(nonCashAfter, r => r.AccountCode == bank.AccountCode && r.AccountNameAr == "بنك جديد" && r.InMinor == 90_000);
        Assert.Contains(nonCashAfter, r => r.AccountCode == wallet.AccountCode && r.AccountNameAr == "محفظة" && r.InMinor == 5_000);

        cashbox.ConfirmOpening(new OpeningConfirmRequest { CountedCashMinor = 10_000, ActingUserId = fx.Admin.Id, ClientRequestId = "open-1" });
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(10_000, LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash));
        Assert.Equal(90_000, LedgerWriter.AccountBalance(conn, null, bank.AccountCode));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static FinancialAccountService Service(TestDatabaseFixture fx) =>
        new(new FinancialAccountRepository(fx.Factory, fx.UnitOfWork), new AccountingReportRepository(fx.Factory));

    private static FinancialAccountCreateRequest Request(
        TestDatabaseFixture fx,
        string name,
        string kind = FinancialAccountKinds.Bank,
        long opening = 0,
        bool allowNegative = false,
        string? bank = null,
        string? number = null,
        string? clientRequestId = null,
        string? actingUserId = null) => new()
    {
        NameAr = name,
        Kind = kind,
        BankName = bank,
        AccountNumber = number,
        OpeningBalanceMinor = opening,
        AllowNegativeBalance = allowNegative,
        ClientRequestId = clientRequestId ?? Guid.NewGuid().ToString("D"),
        ActingUserId = actingUserId ?? fx.Admin.Id
    };

    private static FinancialAccountDeactivateRequest Deactivation(TestDatabaseFixture fx, FinancialAccount account) => new()
    {
        Id = account.Id,
        ExpectedRowVersion = account.RowVersion,
        ActingUserId = fx.Admin.Id
    };

    private static void SeedSales(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "إدارة حسابات", SalePriceMinor = 500 });
        fx.AdjustBatch(med.Id, "FM", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 100, StockMovementTypes.Adjustment);
        foreach (var (qty, method) in new[] { (2, PaymentMethods.Cash), (1, PaymentMethods.Cash), (4, PaymentMethods.Card) })
        {
            fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = fx.Admin.Id,
                PaymentMethod = method,
                PaidAmountMinor = qty * 500,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = 500 }]
            });
        }
    }

    private static string DeviceToken(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        return Text(conn, "SELECT DeviceId FROM SyncState WHERE Id = 1;").Replace("-", "").ToUpperInvariant();
    }

    private static (long Ledger, long Financial) CountAccounts(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        return (Scalar(conn, "SELECT COUNT(*) FROM Accounts;"), Scalar(conn, "SELECT COUNT(*) FROM FinancialAccounts;"));
    }

    private static string SystemRows(SqliteConnection conn) => Text(conn, """
        SELECT group_concat(Row, '|') FROM (
            SELECT Id || ':' || AccountId || ':' || Kind || ':' || NameAr || ':' || COALESCE(DefaultPaymentMethod, '') || ':' ||
                   AllowNegativeBalance || ':' || IsSystem || ':' || IsActive || ':' || SortOrder || ':' || UpdatedAtUtc AS Row
            FROM FinancialAccounts WHERE IsSystem = 1 ORDER BY Id);
        """);

    private static string LedgerChecksum(SqliteConnection conn) => string.Join("|",
        Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"),
        Scalar(conn, "SELECT COUNT(*) FROM JournalLines;"),
        Scalar(conn, "SELECT COALESCE(SUM(DebitMinor),0) FROM JournalLines;"),
        Scalar(conn, "SELECT COALESCE(SUM(CreditMinor),0) FROM JournalLines;"),
        Text(conn, "SELECT COALESCE(group_concat(Code || ':' || Id, ','), '') FROM (SELECT Code, Id FROM Accounts ORDER BY Code);"),
        Scalar(conn, "SELECT COUNT(*) FROM CashVouchers;"));

    private static string TrialWithout(AccountingReportRepository reports, params string[] excludedPrefixes) =>
        string.Join(";", reports.GetTrialBalance()
            .Where(r => !excludedPrefixes.Any(p => r.AccountCode.StartsWith(p, StringComparison.Ordinal)))
            .Select(r => $"{r.AccountCode}:{r.DebitMinor}:{r.CreditMinor}:{r.BalanceMinor}"));

    private static string Describe(IncomeStatement s) =>
        $"{s.SalesMinor}|{s.SalesDiscountMinor}|{s.SalesReturnsMinor}|{s.NetSalesMinor}|{s.CogsMinor}|{s.GrossProfitMinor}|{s.ServiceIncomeMinor}|{s.OtherIncomeMinor}|{s.ExpensesMinor}|{s.NetProfitMinor}";

    private static string Describe(OpeningPreview p) =>
        $"{p.CountedCashMinor}|{p.LedgerCashSinceCutoverMinor}|{p.OpeningCashMinor}|{p.InventoryMinor}|{p.LedgerInventoryMinor}|{p.OpeningInventoryMinor}|"
        + $"{p.ReceivablesDerivedMinor}|{p.LedgerReceivablesMinor}|{p.OpeningReceivablesMinor}|{p.PayablesDerivedMinor}|{p.LedgerPayablesMinor}|{p.OpeningPayablesMinor}|{p.EquityPlugMinor}";

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string Text(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
