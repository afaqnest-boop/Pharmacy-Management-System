using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class FinancialAccountsTests
{
    [Fact]
    public void FreshDatabase_SeedsTheFourExistingMoneyAccounts()
    {
        using var fx = new TestDatabaseFixture();
        var accounts = Service(fx).List(fx.Admin);

        Assert.Equal(
            [AccountCodes.Cash, AccountCodes.Bank, AccountCodes.CardClearing, AccountCodes.OtherClearing],
            accounts.Select(a => a.AccountCode).ToArray());
        Assert.All(accounts, a => Assert.Equal("acct-" + a.AccountCode, a.AccountId));
        Assert.All(accounts, a => Assert.True(a.IsSystem));
        Assert.All(accounts, a => Assert.True(a.IsActive));

        var cash = accounts.Single(a => a.AccountCode == AccountCodes.Cash);
        Assert.Equal(FinancialAccountKinds.Cash, cash.Kind);
        Assert.Equal(PaymentMethods.Cash, cash.DefaultPaymentMethod);
        Assert.False(cash.AllowNegativeBalance);
        Assert.Equal(PaymentMethods.BankTransfer, accounts.Single(a => a.AccountCode == AccountCodes.Bank).DefaultPaymentMethod);
        Assert.Equal(PaymentMethods.Card, accounts.Single(a => a.AccountCode == AccountCodes.CardClearing).DefaultPaymentMethod);
        Assert.Equal(PaymentMethods.Other, accounts.Single(a => a.AccountCode == AccountCodes.OtherClearing).DefaultPaymentMethod);
    }

    [Fact]
    public void NewRows_DoNotAllowNegativeBalanceByDefault()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal("0", Text(conn, "SELECT dflt_value FROM pragma_table_info('FinancialAccounts') WHERE name = 'AllowNegativeBalance';"));
    }

    [Fact]
    public void Balances_MatchTheExistingLedger()
    {
        using var fx = new TestDatabaseFixture();
        SeedActivity(fx);
        var accounts = Service(fx).List(fx.Admin);

        using var conn = fx.Factory.OpenConnection();
        foreach (var account in accounts)
            Assert.Equal(LedgerWriter.AccountBalance(conn, null, account.AccountCode), account.BalanceMinor);

        Assert.Equal(1_500, accounts.Single(a => a.AccountCode == AccountCodes.Cash).BalanceMinor);
        Assert.Equal(2_000, accounts.Single(a => a.AccountCode == AccountCodes.CardClearing).BalanceMinor);
        Assert.Equal(0, accounts.Single(a => a.AccountCode == AccountCodes.Bank).BalanceMinor);
    }

    [Fact]
    public void History_ReusesTheAccountLedger()
    {
        using var fx = new TestDatabaseFixture();
        SeedActivity(fx);
        var service = Service(fx);
        var reports = new AccountingReportRepository(fx.Factory);

        foreach (var account in service.List(fx.Admin))
        {
            var history = service.GetHistory(fx.Admin, account.Id);
            var expected = reports.GetAccountLedger(account.AccountCode, FinancialAccountService.HistoryStart, DateTime.Today);
            Assert.Equal(Describe(expected), Describe(history));
            Assert.Equal(account.BalanceMinor, history.Count == 0 ? 0 : history[^1].RunningBalanceMinor);
        }

        var cashHistory = service.GetHistory(fx.Admin, "fin-" + AccountCodes.Cash);
        Assert.Equal(2, cashHistory.Count);
        Assert.Equal(1_500, cashHistory.Sum(r => r.DebitMinor - r.CreditMinor));
        Assert.Single(service.GetHistory(fx.Admin, "fin-" + AccountCodes.CardClearing));
    }

    [Fact]
    public void WithoutTheAccountingTab_IsDenied_AndWithItAnyRoleMayRead()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var cashier = new User { Role = UserRoles.Cashier, AllowedTabs = AppNavKeys.Pos, IsActive = true };
        var adminWithoutTab = new User { Role = UserRoles.Admin, AllowedTabs = AppNavKeys.Pos, IsActive = true };

        Assert.ThrowsAny<Exception>(() => service.List(cashier));
        Assert.ThrowsAny<Exception>(() => service.List(adminWithoutTab));
        Assert.ThrowsAny<Exception>(() => service.GetHistory(cashier, "fin-" + AccountCodes.Cash));
        cashier.AllowedTabs = AppNavKeys.Accounting;
        Assert.NotEmpty(service.List(cashier));
    }

    [Fact]
    public void UpgradeFromVersion26_KeepsReportsCashboxAndLedgerUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        SeedActivity(fx);
        using (var conn = fx.Factory.OpenConnection())
            RevertToVersion26(conn);

        var before = AccountingSnapshot(fx);
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        Assert.Equal(before, AccountingSnapshot(fx));
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(48L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 27;"));
        Assert.Equal(4L, Scalar(after, "SELECT COUNT(*) FROM FinancialAccounts;"));
    }

    [Fact]
    public void FailedMigration27_RollsBackCompletely_ThenRetrySucceeds()
    {
        using var fx = new TestDatabaseFixture();
        SeedActivity(fx);
        using (var conn = fx.Factory.OpenConnection())
        {
            RevertToVersion26(conn);
            Exec(conn, """
                CREATE TRIGGER TR_Test_BlockMigration27 BEFORE INSERT ON SchemaMigrations
                WHEN NEW.Version = 27
                BEGIN SELECT RAISE(ABORT, 'forced failure'); END;
                """);
        }

        var before = AccountingSnapshot(fx);
        Assert.ThrowsAny<Exception>(() => fx.Initializer.Initialize());

        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(26L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('FinancialAccounts','UX_FinancialAccounts_DefaultMethod');"));
            Exec(conn, "DROP TRIGGER TR_Test_BlockMigration27;");
        }
        Assert.Equal(before, AccountingSnapshot(fx));

        fx.Initializer.Initialize();
        Assert.Equal(before, AccountingSnapshot(fx));
        Assert.Equal(4, Service(fx).List(fx.Admin).Count);
    }

    private static FinancialAccountService Service(TestDatabaseFixture fx) =>
        new(new FinancialAccountRepository(fx.Factory), new AccountingReportRepository(fx.Factory));

    private static void SeedActivity(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "حسابات مالية", SalePriceMinor = 500 });
        fx.AdjustBatch(med.Id, "FA", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 100, StockMovementTypes.Adjustment);
        Sell(fx, med, 2, PaymentMethods.Cash);
        Sell(fx, med, 1, PaymentMethods.Cash);
        Sell(fx, med, 4, PaymentMethods.Card);
    }

    private static void Sell(TestDatabaseFixture fx, Medicine med, int qty, string method) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaymentMethod = method,
            PaidAmountMinor = qty * 500,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = 500 }]
        });

    private static void RevertToVersion26(SqliteConnection conn) => Exec(conn, """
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
        """);

    private static string AccountingSnapshot(TestDatabaseFixture fx)
    {
        var reports = new AccountingReportRepository(fx.Factory);
        var trial = reports.GetTrialBalance()
            .Select(r => $"{r.AccountCode}:{r.DebitMinor}:{r.CreditMinor}:{r.BalanceMinor}");
        var cashLedger = Describe(reports.GetAccountLedger(AccountCodes.Cash, FinancialAccountService.HistoryStart, DateTime.Today));
        using var conn = fx.Factory.OpenConnection();
        return string.Join("|",
            string.Join(";", trial),
            cashLedger,
            Scalar(conn, "SELECT COUNT(*) FROM Accounts;"),
            Text(conn, "SELECT group_concat(Code || ':' || Id, ',') FROM (SELECT Code, Id FROM Accounts ORDER BY Code);"),
            Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"),
            Scalar(conn, "SELECT COUNT(*) FROM JournalLines;"),
            Scalar(conn, "SELECT COALESCE(SUM(DebitMinor),0) FROM JournalLines;"),
            Scalar(conn, "SELECT COALESCE(SUM(CreditMinor),0) FROM JournalLines;"),
            Scalar(conn, "SELECT COUNT(*) FROM CashVouchers;"),
            Text(conn, "SELECT AccountId FROM Cashboxes WHERE Id = 'cashbox-main';"),
            LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash));
    }

    private static string Describe(IEnumerable<LedgerLineRow> rows) =>
        string.Join(";", rows.Select(r => $"{r.EntryNumber}:{r.DebitMinor}:{r.CreditMinor}:{r.RunningBalanceMinor}"));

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
