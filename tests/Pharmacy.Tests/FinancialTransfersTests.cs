using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class FinancialTransfersTests
{
    // ── Migration 29 ────────────────────────────────────────────────────────

    [Fact]
    public void Migration29_CreatesGuardedTable_AndRepeatInitIsNoOp()
    {
        using var fx = new TestDatabaseFixture();
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(48L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 29 AND Name = 'FinancialTransfers';"));
        Assert.Equal(7L, Scalar(conn, """
            SELECT COUNT(*) FROM sqlite_master WHERE name IN (
                'FinancialTransfers','IX_FinancialTransfers_From','IX_FinancialTransfers_To','IX_FinancialTransfers_BusinessDate',
                'UX_FinancialTransfers_JournalEntry','UX_FinancialTransfers_Reverses','TR_FinancialTransfers_NoUpdate');
            """));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'TR_FinancialTransfers_NoDelete';"));
        Assert.Equal(4L, Scalar(conn, "SELECT COUNT(*) FROM pragma_foreign_key_list('FinancialTransfers') WHERE \"table\" IN ('FinancialAccounts','Accounts');"));
    }

    [Fact]
    public void Migration29_FailureRollsBack_ThenRetrySucceeds_WithoutTouchingLedger()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, """
                DROP TABLE FinancialTransfers;
                DELETE FROM SchemaMigrations WHERE Version >= 29;
                CREATE TRIGGER TR_Test_Block29 BEFORE INSERT ON SchemaMigrations
                WHEN NEW.Version = 29 BEGIN SELECT RAISE(ABORT, 'forced'); END;
                """);
        }

        Assert.ThrowsAny<Exception>(() => fx.Initializer.Initialize());

        string ledger;
        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(28L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE '%FinancialTransfers%';"));
            ledger = LedgerChecksum(conn);
            Exec(conn, "DROP TRIGGER TR_Test_Block29;");
        }

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(48L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(ledger, LedgerChecksum(after));
        Assert.Equal(4L, Scalar(after, "SELECT COUNT(*) FROM FinancialAccounts WHERE IsSystem = 1;"));
    }

    [Fact]
    public void Schema_RejectsInvalidRows_AndBlocksUpdateAndDelete()
    {
        using var fx = new TestDatabaseFixture();
        var (a, b) = TwoBanks(fx, 10_000);
        var transfer = Transfers(fx).Create(Request(fx, a, b, 1_000));

        using var conn = fx.Factory.OpenConnection();
        Assert.Throws<SqliteException>(() => Exec(conn, "UPDATE FinancialTransfers SET AmountMinor = 5;"));
        Assert.Throws<SqliteException>(() => Exec(conn, "DELETE FROM FinancialTransfers;"));
        Assert.Contains("CHECK", Assert.Throws<SqliteException>(() => Exec(conn, RawInsert("x1", a, b, 0, a.OpeningJournalEntryId!, fx.Admin.Id))).Message);
        Assert.Contains("CHECK", Assert.Throws<SqliteException>(() => Exec(conn, RawInsert("x2", a, a, 100, a.OpeningJournalEntryId!, fx.Admin.Id))).Message);
        var reversalWithoutReason = RawInsert("x3", a, b, 100, a.OpeningJournalEntryId!, fx.Admin.Id)
            .Replace("CreatedAtUtc)", "CreatedAtUtc, ReversesTransferId)")
            .Replace("Z');", $"Z', '{transfer.Id}');");
        Assert.Contains("CHECK", Assert.Throws<SqliteException>(() => Exec(conn, reversalWithoutReason)).Message);
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM FinancialTransfers;"));
        Assert.Equal(1_000L, Scalar(conn, "SELECT AmountMinor FROM FinancialTransfers;"));
    }

    // ── Posting ─────────────────────────────────────────────────────────────

    [Fact]
    public void Create_PostsBalancedEntry_DebitDestinationCreditSource_WithoutIncomeEffect()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        var reports = new AccountingReportRepository(fx.Factory);
        var (a, b) = TwoBanks(fx, 50_000);
        var incomeBefore = Describe(reports.GetIncomeStatement(DateTime.Today.AddDays(-1), DateTime.Today));

        var transfer = Transfers(fx).Create(Request(fx, a, b, 12_500, reference: "إيداع 77", notes: "تغذية"));

        Assert.StartsWith("FTR-", transfer.TransferNumber);
        Assert.Equal(a.Id, transfer.FromFinancialAccountId);
        Assert.Equal(b.Id, transfer.ToFinancialAccountId);
        Assert.Equal("إيداع 77", transfer.Reference);
        Assert.Equal(DateTime.Today.ToString("yyyy-MM-dd"), transfer.BusinessDate);
        Assert.Equal(fx.Admin.Id, transfer.ResponsibleUserId);
        Assert.False(transfer.IsReversal);
        Assert.False(transfer.IsReversed);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(37_500, LedgerWriter.AccountBalance(conn, null, a.AccountCode));
        Assert.Equal(62_500, LedgerWriter.AccountBalance(conn, null, b.AccountCode));
        Assert.Equal($"FinancialTransfer|{transfer.Id}|Post|0",
            Text(conn, $"SELECT SourceType || '|' || SourceId || '|' || SourcePurpose || '|' || IsOpeningBalance FROM JournalEntries WHERE Id = '{transfer.JournalEntryId}';"));
        using var tx = conn.BeginTransaction();
        var lines = LedgerWriter.LoadLines(conn, tx, transfer.JournalEntryId!);
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.AccountCode == b.AccountCode && l.DebitMinor == 12_500 && l.PaymentMethod == PaymentMethods.BankTransfer);
        Assert.Contains(lines, l => l.AccountCode == a.AccountCode && l.CreditMinor == 12_500);
        tx.Rollback();

        Assert.Equal(incomeBefore, Describe(reports.GetIncomeStatement(DateTime.Today.AddDays(-1), DateTime.Today)));
        var trial = reports.GetTrialBalance();
        Assert.Equal(trial.Sum(r => r.DebitMinor), trial.Sum(r => r.CreditMinor));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialTransferRecorded';"));
        Assert.True(reports.CheckIntegrity().Ok);
    }

    [Fact]
    public void Create_RejectsInvalidRequests_WithoutWritingAnything()
    {
        using var fx = new TestDatabaseFixture();
        var accounts = Accounts(fx);
        var (a, b) = TwoBanks(fx, 10_000);
        var idle = accounts.Create(Bank(fx, "موقوف"));
        accounts.Deactivate(new FinancialAccountDeactivateRequest { Id = idle.Id, ExpectedRowVersion = idle.RowVersion, ActingUserId = fx.Admin.Id });
        var service = Transfers(fx);
        var before = Snapshot(fx);

        Assert.Equal(FinancialTransferRules.SameAccountMessage,
            Assert.Throws<ArgumentException>(() => service.Create(Request(fx, a, a, 100))).Message);
        Assert.Equal(FinancialTransferRules.AmountRequiredMessage,
            Assert.Throws<ArgumentException>(() => service.Create(Request(fx, a, b, 0))).Message);
        Assert.Throws<ArgumentException>(() => service.Create(Request(fx, a, b, -5)));
        Assert.Equal(FinancialTransferRules.FutureDateMessage,
            Assert.Throws<ArgumentException>(() => service.Create(Request(fx, a, b, 100, date: DateTime.Today.AddDays(1)))).Message);
        Assert.Equal(FinancialTransferRules.BeforeCutoverMessage,
            Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, a, b, 100, date: DateTime.Today.AddDays(-3)))).Message);
        Assert.Contains("موقوف", Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, a, idle, 100))).Message);
        Assert.Contains("موقوف", Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, idle, a, 100))).Message);
        Assert.Throws<InvalidOperationException>(() => service.Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = a.Id, ToFinancialAccountId = "fin-missing", AmountMinor = 100,
            ClientRequestId = "x", ActingUserId = fx.Admin.Id
        }));

        using (var conn = fx.Factory.OpenConnection())
            Exec(conn, $"UPDATE AppSettings SET Value = '{DateTime.Today:yyyy-MM-dd}' WHERE Key = 'ClosedThroughBusinessDate';");
        Assert.Equal(FinancialTransferRules.ClosedDateMessage,
            Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, a, b, 100))).Message);

        Assert.Equal(before, Snapshot(fx));
    }

    [Fact]
    public void Create_BackdatedTransfer_UsesChosenBusinessDate()
    {
        using var fx = new TestDatabaseFixture();
        MoveCutoverBack(fx, days: 10);
        var (a, b) = TwoBanks(fx, 10_000);

        var transfer = Transfers(fx).Create(Request(fx, a, b, 700, date: DateTime.Today.AddDays(-4)));

        Assert.Equal(DateTime.Today.AddDays(-4).ToString("yyyy-MM-dd"), transfer.BusinessDate);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(transfer.BusinessDate, Text(conn, $"SELECT BusinessDate FROM JournalEntries WHERE Id = '{transfer.JournalEntryId}';"));
        var bounds = Transfers(fx).GetDateBounds();
        Assert.True(bounds.AccountingEnabled);
        Assert.Equal(DateTime.Today.AddDays(-10), bounds.MinDate);
        Assert.Equal(DateTime.Today, bounds.MaxDate);
    }

    [Fact]
    public void NegativePolicy_AppliesToNewAccounts_AndSystemAccountsKeepTheirBehavior()
    {
        using var fx = new TestDatabaseFixture();
        var accounts = Accounts(fx);
        var strict = accounts.Create(Bank(fx, "بنك صارم", opening: 1_000));
        var flexible = accounts.Create(Bank(fx, "بنك مرن", allowNegative: true));
        var target = accounts.Create(Bank(fx, "وجهة"));
        var service = Transfers(fx);

        var rejected = Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, strict, target, 1_500)));
        Assert.Contains("لا يسمح برصيد سالب", rejected.Message);

        service.Create(Request(fx, strict, target, 1_000));
        service.Create(Request(fx, flexible, target, 2_000));
        var bank1120 = accounts.List(fx.Admin).Single(x => x.AccountCode == AccountCodes.Bank);
        Assert.True(bank1120.AllowNegativeBalance);
        service.Create(Request(fx, bank1120, target, 300));

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0, LedgerWriter.AccountBalance(conn, null, strict.AccountCode));
        Assert.Equal(-2_000, LedgerWriter.AccountBalance(conn, null, flexible.AccountCode));
        Assert.Equal(-300, LedgerWriter.AccountBalance(conn, null, AccountCodes.Bank));
        Assert.Equal(3_300, LedgerWriter.AccountBalance(conn, null, target.AccountCode));
    }

    [Fact]
    public void MainCashbox_RequiresConfirmedOpening_AndCannotGoNegative()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        var accounts = Accounts(fx);
        var bank = accounts.Create(Bank(fx, "بنك"));
        var cash = accounts.List(fx.Admin).Single(x => x.AccountCode == AccountCodes.Cash);
        var service = Transfers(fx);

        Assert.Equal(FinancialTransferRules.CashboxNotOpenedMessage,
            Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, cash, bank, 100))).Message);
        Assert.Equal(FinancialTransferRules.CashboxNotOpenedMessage,
            Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, bank, cash, 100))).Message);

        OpenCashbox(fx, 10_000);
        cash = accounts.List(fx.Admin).Single(x => x.AccountCode == AccountCodes.Cash);
        Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, cash, bank, 10_001)));
        var deposit = service.Create(Request(fx, cash, bank, 4_000));

        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        Assert.Equal(6_000, cashbox.GetSnapshot().CurrentBalanceMinor);
        var row = cashbox.GetStatement(DateTime.Today, DateTime.Today).Rows.Single(r => r.SourceId == deposit.Id);
        Assert.Equal(4_000, row.AmountMinor);
        Assert.Equal(JournalSourceTypes.FinancialTransfer, row.SourceType);
        Assert.Equal(PaymentMethods.Cash, row.PaymentMethod);
        Assert.Contains(deposit.TransferNumber, row.Reason);

        var daily = new AccountingReportRepository(fx.Factory).GetDailyCashSummary(DateTime.Today);
        Assert.Contains(daily.OutBySource, r => r.AccountCode == JournalSourceTypes.FinancialTransfer && r.CreditMinor == 4_000);
        Assert.Equal(6_000, daily.ExpectedMinor);
    }

    [Fact]
    public void Create_IsIdempotent_AndRollsBackEverythingWhenPostingFails()
    {
        using var fx = new TestDatabaseFixture();
        var (a, b) = TwoBanks(fx, 10_000);
        var service = Transfers(fx);
        var request = Request(fx, a, b, 900);

        var first = service.Create(request);
        var replay = service.Create(Request(fx, a, b, 900, clientRequestId: request.ClientRequestId));
        Assert.Equal(first.Id, replay.Id);
        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM FinancialTransfers;"));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'FinancialTransfer';"));
            Exec(conn, "CREATE TRIGGER TR_Test_FailLines BEFORE INSERT ON JournalLines BEGIN SELECT RAISE(ABORT, 'forced'); END;");
        }

        var before = Snapshot(fx);
        Assert.ThrowsAny<Exception>(() => service.Create(Request(fx, a, b, 500)));
        Assert.Equal(before, Snapshot(fx));

        using (var conn = fx.Factory.OpenConnection())
            Exec(conn, "DROP TRIGGER TR_Test_FailLines;");
        service.Create(Request(fx, a, b, 500));
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(8_600, LedgerWriter.AccountBalance(after, null, a.AccountCode));
    }

    // ── Reversal ────────────────────────────────────────────────────────────

    [Fact]
    public void Reverse_RestoresBalances_LinksToOriginal_AndLeavesOriginalUntouched()
    {
        using var fx = new TestDatabaseFixture();
        var (a, b) = TwoBanks(fx, 10_000);
        var service = Transfers(fx);
        var original = service.Create(Request(fx, a, b, 3_000));
        string originalRow;
        using (var conn = fx.Factory.OpenConnection())
            originalRow = RowText(conn, original.Id);

        Assert.Equal(FinancialTransferRules.ReasonRequiredMessage,
            Assert.Throws<ArgumentException>(() => service.Reverse(Reversal(fx, original, "  "))).Message);

        var reverseRequest = Reversal(fx, original, "مبلغ خاطئ");
        var reversal = service.Reverse(reverseRequest);
        Assert.Equal(reversal.Id, service.Reverse(reverseRequest).Id);

        Assert.StartsWith("RFT-", reversal.TransferNumber);
        Assert.Equal(original.Id, reversal.ReversesTransferId);
        Assert.Equal("مبلغ خاطئ", reversal.ReversalReason);
        Assert.Equal(b.Id, reversal.FromFinancialAccountId);
        Assert.Equal(a.Id, reversal.ToFinancialAccountId);
        var reloaded = service.GetById(fx.Admin, original.Id)!;
        Assert.True(reloaded.IsReversed);
        Assert.Equal(reversal.TransferNumber, reloaded.ReversedByTransferNumber);

        using var conn2 = fx.Factory.OpenConnection();
        Assert.Equal(originalRow, RowText(conn2, original.Id));
        Assert.Equal(10_000, LedgerWriter.AccountBalance(conn2, null, a.AccountCode));
        Assert.Equal(10_000, LedgerWriter.AccountBalance(conn2, null, b.AccountCode));
        Assert.Equal($"Reverse|{original.JournalEntryId}",
            Text(conn2, $"SELECT SourcePurpose || '|' || ReversesEntryId FROM JournalEntries WHERE Id = '{reversal.JournalEntryId}';"));
        Assert.Equal(1L, Scalar(conn2, $"SELECT COUNT(*) FROM JournalEntries WHERE Id = '{original.JournalEntryId}';"));
        Assert.Equal(1L, Scalar(conn2, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'FinancialTransferReversed';"));

        Assert.Equal(FinancialTransferRules.AlreadyReversedMessage,
            Assert.Throws<InvalidOperationException>(() => service.Reverse(Reversal(fx, original, "مرة ثانية"))).Message);
        Assert.Equal(FinancialTransferRules.ReverseOfReverseMessage,
            Assert.Throws<InvalidOperationException>(() => service.Reverse(Reversal(fx, reversal, "عكس العكس"))).Message);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void Reverse_RespectsNegativePolicy_AndClosedPeriod()
    {
        using var fx = new TestDatabaseFixture();
        var accounts = Accounts(fx);
        var a = accounts.Create(Bank(fx, "أ", opening: 1_000));
        var b = accounts.Create(Bank(fx, "ب"));
        var c = accounts.Create(Bank(fx, "ج"));
        var service = Transfers(fx);
        var first = service.Create(Request(fx, a, b, 1_000));
        service.Create(Request(fx, b, c, 1_000));

        Assert.Contains("لا يسمح برصيد سالب",
            Assert.Throws<InvalidOperationException>(() => service.Reverse(Reversal(fx, first, "سبب"))).Message);

        var second = service.Create(Request(fx, c, a, 400));
        using (var conn = fx.Factory.OpenConnection())
            Exec(conn, $"UPDATE AppSettings SET Value = '{DateTime.Today:yyyy-MM-dd}' WHERE Key = 'ClosedThroughBusinessDate';");
        Assert.Equal(LedgerWriter.ClosedPeriodMessage,
            Assert.Throws<InvalidOperationException>(() => service.Reverse(Reversal(fx, second, "سبب"))).Message);
        Assert.False(service.GetById(fx.Admin, second.Id)!.IsReversed);
    }

    // ── Authorization & sync ────────────────────────────────────────────────

    [Fact]
    public void Writes_RequireAnActiveUserWithAccountingAccess()
    {
        using var fx = new TestDatabaseFixture();
        var (a, b) = TwoBanks(fx, 10_000);
        var service = Transfers(fx);
        var original = service.Create(Request(fx, a, b, 100));
        var cashier = fx.Users.Create("cash1", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        var granted = fx.Users.Create("acc1", "1234", "محاسب", UserRoles.Accountant, actingUserId: fx.Admin.Id);
        var noTab = fx.Users.Create("admin2", "1234", "مدير بلا محاسبة", UserRoles.Admin, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        var inactive = fx.Users.Create("admin3", "1234", "مدير موقوف", UserRoles.Admin, actingUserId: fx.Admin.Id);
        using (var conn = fx.Factory.OpenConnection())
            Exec(conn, $"UPDATE Users SET IsActive = 0 WHERE Id = '{inactive.Id}';");

        var before = Snapshot(fx);
        foreach (var user in new[] { cashier, noTab, inactive })
        {
            Assert.Throws<InvalidOperationException>(() => service.Create(Request(fx, a, b, 100, actingUserId: user.Id)));
            var reverse = Reversal(fx, original, "سبب");
            reverse.ActingUserId = user.Id;
            Assert.Throws<InvalidOperationException>(() => service.Reverse(reverse));
        }
        Assert.Equal(before, Snapshot(fx));

        Assert.NotNull(service.Create(Request(fx, a, b, 100, actingUserId: granted.Id)));
        Assert.True(FinancialTransferService.CanTransfer(fx.Admin));
        Assert.True(FinancialTransferService.CanTransfer(granted));
        Assert.False(FinancialTransferService.CanTransfer(cashier));
        Assert.False(FinancialTransferService.CanTransfer(noTab));
        Assert.False(FinancialTransferService.CanTransfer(null));
        OperationAuthorization.Require(fx.Admin, PharmacyOperation.FinancialAccountsTransfer);
    }

    [Fact]
    public void Outbox_QueuesTransferBeforeItsJournalEntry_WithStableIds()
    {
        using var fx = new TestDatabaseFixture();
        var (a, b) = TwoBanks(fx, 10_000);
        var service = Transfers(fx);
        var transfer = service.Create(Request(fx, a, b, 250));
        var reversal = service.Reverse(Reversal(fx, transfer, "سبب"));

        using var conn = fx.Factory.OpenConnection();
        foreach (var t in new[] { transfer, reversal })
        {
            var transferSeq = Scalar(conn, $"SELECT SeqNo FROM SyncOutbox WHERE AggregateType = '{SyncAggregateTypes.FinancialTransfer}' AND AggregateId = '{t.Id}';");
            var entrySeq = Scalar(conn, $"SELECT SeqNo FROM SyncOutbox WHERE AggregateType = '{SyncAggregateTypes.JournalEntry}' AND AggregateId = '{t.JournalEntryId}';");
            Assert.True(transferSeq < entrySeq);
            var payload = Text(conn, $"SELECT PayloadJson FROM SyncOutbox WHERE AggregateId = '{t.Id}';");
            Assert.Contains(t.Id, payload);
            Assert.Contains(t.TransferNumber, payload);
            Assert.Contains(t.FromFinancialAccountId, payload);
        }
        Assert.Contains(transfer.Id, Text(conn, $"SELECT PayloadJson FROM SyncOutbox WHERE AggregateId = '{reversal.Id}';"));
    }

    // ── Existing cashbox transfers & reports ─────────────────────────────────

    [Fact]
    public void ExistingCashboxTransferVouchers_StillWork_AndAreNotCopied()
    {
        using var fx = new TestDatabaseFixture();
        SeedSales(fx);
        OpenCashbox(fx, 10_000);
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        var voucher = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Transfer,
            AmountMinor = 2_000,
            CategoryId = "cat-xfer",
            Description = "إيداع بنكي",
            CashToBank = true,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "trf-1"
        });
        Assert.StartsWith("TRF-", voucher.VoucherNumber);

        var (a, b) = TwoBanks(fx, 5_000);
        Transfers(fx).Create(Request(fx, a, b, 1_000));

        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(8_000, LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash));
            Assert.Equal(2_000, LedgerWriter.AccountBalance(conn, null, AccountCodes.Bank));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM CashVouchers;"));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM FinancialTransfers;"));
        }

        cashbox.ReverseVoucher(new CashVoucherReverseRequest { VoucherId = voucher.Id, Reason = "خطأ", ActingUserId = fx.Admin.Id, ClientRequestId = "rev-1" });
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(10_000, LedgerWriter.AccountBalance(after, null, AccountCodes.Cash));
        Assert.Equal(0, LedgerWriter.AccountBalance(after, null, AccountCodes.Bank));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM FinancialTransfers;"));
    }

    [Fact]
    public void NonCashSummary_FiltersLinesByDate_IncludingTransfers()
    {
        using var fx = new TestDatabaseFixture();
        MoveCutoverBack(fx, days: 10);
        SeedSales(fx);
        var accounts = Accounts(fx);
        var all = accounts.List(fx.Admin);
        var bank1120 = all.Single(x => x.AccountCode == AccountCodes.Bank);
        var card1130 = all.Single(x => x.AccountCode == AccountCodes.CardClearing);
        var target = accounts.Create(Bank(fx, "بنك جديد"));
        var service = Transfers(fx);
        service.Create(Request(fx, bank1120, target, 100, date: DateTime.Today.AddDays(-3)));
        service.Create(Request(fx, bank1120, card1130, 200, date: DateTime.Today.AddDays(-1)));

        var reports = new AccountingReportRepository(fx.Factory);
        string Row(DateTime from, DateTime to) =>
            string.Join(";", reports.GetNonCashSummary(from, to).Select(r => $"{r.AccountCode}:{r.InMinor}:{r.OutMinor}:{r.NetMinor}"));

        Assert.Equal($"1120:0:100:-100;1130:0:0:0;1140:0:0:0;{target.AccountCode}:100:0:100", Row(DateTime.Today.AddDays(-3), DateTime.Today.AddDays(-3)));
        Assert.Equal($"1120:0:200:-200;1130:200:0:200;1140:0:0:0;{target.AccountCode}:0:0:0", Row(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(-1)));
        Assert.Equal($"1120:0:0:0;1130:2000:0:2000;1140:0:0:0;{target.AccountCode}:0:0:0", Row(DateTime.Today, DateTime.Today));
        Assert.Equal($"1120:0:300:-300;1130:2200:0:2200;1140:0:0:0;{target.AccountCode}:100:0:100", Row(DateTime.Today.AddDays(-10), DateTime.Today));
        Assert.Equal($"1120:0:0:0;1130:0:0:0;1140:0:0:0;{target.AccountCode}:0:0:0", Row(DateTime.Today.AddDays(-9), DateTime.Today.AddDays(-5)));
    }

    [Fact]
    public void ListAndHistory_ShowTransfersByDateAndAccount()
    {
        using var fx = new TestDatabaseFixture();
        MoveCutoverBack(fx, days: 10);
        var (a, b) = TwoBanks(fx, 10_000);
        var c = Accounts(fx).Create(Bank(fx, "ثالث"));
        var service = Transfers(fx);
        var old = service.Create(Request(fx, a, b, 100, date: DateTime.Today.AddDays(-5)));
        var recent = service.Create(Request(fx, b, c, 50));

        Assert.Equal([recent.Id, old.Id], service.List(fx.Admin, DateTime.Today.AddDays(-10), DateTime.Today).Select(t => t.Id));
        Assert.Equal([recent.Id], service.List(fx.Admin, DateTime.Today, DateTime.Today).Select(t => t.Id));
        Assert.Equal([old.Id], service.List(fx.Admin, DateTime.Today.AddDays(-10), DateTime.Today, a.Id).Select(t => t.Id));
        Assert.Equal(2, service.List(fx.Admin, DateTime.Today.AddDays(-10), DateTime.Today, b.Id).Count);
        Assert.Equal(fx.Admin.FullName, recent.ResponsibleFullName);

        var history = Accounts(fx).GetHistory(fx.Admin, b.Id);
        Assert.Contains(history, l => l.DebitMinor == 100 && l.Description.Contains(old.TransferNumber));
        Assert.Contains(history, l => l.CreditMinor == 50 && l.Description.Contains(recent.TransferNumber));
        var cashier = fx.Users.Create("cash9", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        Assert.ThrowsAny<Exception>(() => service.List(cashier, DateTime.Today, DateTime.Today));
    }

    [Fact]
    public void Rules_DescribeMethodsAndDates()
    {
        Assert.Equal(PaymentMethods.Cash, FinancialTransferRules.MethodForKind(FinancialAccountKinds.Cash));
        Assert.Equal(PaymentMethods.BankTransfer, FinancialTransferRules.MethodForKind(FinancialAccountKinds.Wallet));
        Assert.Equal(PaymentMethods.Card, FinancialTransferRules.MethodForKind(FinancialAccountKinds.Card));
        Assert.Equal(PaymentMethods.Other, FinancialTransferRules.MethodForKind(FinancialAccountKinds.Other));
        var today = new DateTime(2026, 5, 10);
        Assert.Null(FinancialTransferRules.DateError(today, today, "2026-05-09", "2026-05-01"));
        Assert.Equal(FinancialTransferRules.ClosedDateMessage, FinancialTransferRules.DateError(today.AddDays(-1), today, "2026-05-09", null));
        Assert.Equal(FinancialTransferRules.BeforeCutoverMessage, FinancialTransferRules.DateError(new DateTime(2026, 4, 30), today, null, "2026-05-01"));
        Assert.Equal(FinancialTransferRules.FutureDateMessage, FinancialTransferRules.DateError(today.AddDays(1), today, null, null));
        var lines = PostingRules.FinancialTransfer("1151-X", PaymentMethods.BankTransfer, "1110", PaymentMethods.Cash, 900);
        Assert.Equal(lines.Sum(l => l.DebitMinor), lines.Sum(l => l.CreditMinor));
        Assert.Contains(lines, l => l.AccountCode == "1110" && l.DebitMinor == 900);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static FinancialTransferService Transfers(TestDatabaseFixture fx) =>
        new(new FinancialTransferRepository(fx.Factory, fx.UnitOfWork));

    private static FinancialAccountService Accounts(TestDatabaseFixture fx) =>
        new(new FinancialAccountRepository(fx.Factory, fx.UnitOfWork), new AccountingReportRepository(fx.Factory));

    private static FinancialAccountCreateRequest Bank(TestDatabaseFixture fx, string name, long opening = 0, bool allowNegative = false) => new()
    {
        NameAr = name,
        Kind = FinancialAccountKinds.Bank,
        OpeningBalanceMinor = opening,
        AllowNegativeBalance = allowNegative,
        ClientRequestId = Guid.NewGuid().ToString("D"),
        ActingUserId = fx.Admin.Id
    };

    private static (FinancialAccount A, FinancialAccount B) TwoBanks(TestDatabaseFixture fx, long opening)
    {
        var accounts = Accounts(fx);
        return (accounts.Create(Bank(fx, "بنك أ " + Guid.NewGuid().ToString("N")[..4], opening)),
                accounts.Create(Bank(fx, "بنك ب " + Guid.NewGuid().ToString("N")[..4], opening)));
    }

    private static FinancialTransferRequest Request(
        TestDatabaseFixture fx,
        FinancialAccount from,
        FinancialAccount to,
        long amount,
        DateTime? date = null,
        string? reference = null,
        string? notes = null,
        string? clientRequestId = null,
        string? actingUserId = null) => new()
    {
        FromFinancialAccountId = from.Id,
        ToFinancialAccountId = to.Id,
        AmountMinor = amount,
        TransferDate = date,
        Reference = reference,
        Notes = notes,
        ClientRequestId = clientRequestId ?? Guid.NewGuid().ToString("D"),
        ActingUserId = actingUserId ?? fx.Admin.Id
    };

    private static FinancialTransferReverseRequest Reversal(TestDatabaseFixture fx, FinancialTransfer t, string reason) => new()
    {
        TransferId = t.Id,
        Reason = reason,
        ClientRequestId = "rev:" + t.Id + ":" + reason,
        ActingUserId = fx.Admin.Id
    };

    private static void SeedSales(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "تحويلات", SalePriceMinor = 500 });
        fx.AdjustBatch(med.Id, "FT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 100, StockMovementTypes.Adjustment);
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

    private static void OpenCashbox(TestDatabaseFixture fx, long counted) =>
        new CashboxRepository(fx.Factory, fx.UnitOfWork).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "open-" + Guid.NewGuid().ToString("N")
        });

    private static void MoveCutoverBack(TestDatabaseFixture fx, int days)
    {
        var cutover = UtcClock.ToIso(DateTime.SpecifyKind(DateTime.Today.AddDays(-days), DateTimeKind.Local).ToUniversalTime());
        using var conn = fx.Factory.OpenConnection();
        Exec(conn, $"UPDATE AppSettings SET Value = '{cutover}' WHERE Key = 'AccountingCutoverUtc';");
    }

    private static string RawInsert(string id, FinancialAccount from, FinancialAccount to, long amount, string entryId, string userId) => $"""
        INSERT INTO FinancialTransfers (Id, TransferNumber, FromFinancialAccountId, ToFinancialAccountId, FromAccountId, ToAccountId,
            AmountMinor, TransferDateUtc, BusinessDate, ResponsibleUserId, ClientRequestId, JournalEntryId, CreatedAtUtc)
        VALUES ('{id}', '{id}', '{from.Id}', '{to.Id}', '{from.AccountId}', '{to.AccountId}',
            {amount}, '2026-01-01T00:00:00.000Z', '2026-01-01', '{userId}', '{id}', '{entryId}', '2026-01-01T00:00:00.000Z');
        """;

    private static string RowText(SqliteConnection conn, string id) => Text(conn, $"""
        SELECT Id || TransferNumber || FromFinancialAccountId || ToFinancialAccountId || AmountMinor || TransferDateUtc ||
               BusinessDate || COALESCE(Reference,'') || ClientRequestId || JournalEntryId || CreatedAtUtc
        FROM FinancialTransfers WHERE Id = '{id}';
        """);

    private static string Snapshot(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        return string.Join("|",
            LedgerChecksum(conn),
            Scalar(conn, "SELECT COUNT(*) FROM FinancialTransfers;"),
            Scalar(conn, "SELECT COUNT(*) FROM SyncOutbox;"),
            Scalar(conn, "SELECT COUNT(*) FROM UserActivityLogs;"));
    }

    private static string LedgerChecksum(SqliteConnection conn) => string.Join("|",
        Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"),
        Scalar(conn, "SELECT COUNT(*) FROM JournalLines;"),
        Scalar(conn, "SELECT COALESCE(SUM(DebitMinor),0) FROM JournalLines;"),
        Scalar(conn, "SELECT COALESCE(SUM(CreditMinor),0) FROM JournalLines;"),
        Scalar(conn, "SELECT COUNT(*) FROM Accounts;"),
        Scalar(conn, "SELECT COUNT(*) FROM CashVouchers;"));

    private static string Describe(IncomeStatement s) =>
        $"{s.SalesMinor}|{s.SalesDiscountMinor}|{s.SalesReturnsMinor}|{s.NetSalesMinor}|{s.CogsMinor}|{s.GrossProfitMinor}|{s.ServiceIncomeMinor}|{s.OtherIncomeMinor}|{s.ExpensesMinor}|{s.NetProfitMinor}";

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
