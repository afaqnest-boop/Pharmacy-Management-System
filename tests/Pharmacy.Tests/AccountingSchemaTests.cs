using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class AccountingSchemaTests
{
    [Fact]
    public void FreshDatabase_AppliesAccountingMigrations()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(34L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 28 AND Name = 'FinancialAccountsManagement';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 27 AND Name = 'FinancialAccounts';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 26 AND Name = 'PurchaseReturnNavKey';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 25 AND Name = 'CustomerDebtCollectionNavKey';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 23 AND Name = 'CustomerOpeningDebts';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 24 AND Name = 'CustomerRegistrationRequestId';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'CustomerOpeningDebts';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'CustomerOpeningDebtPaymentAllocations';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 18 AND Name = 'AccountingFoundation';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 19 AND Name = 'CashboxAndAccountingNavKeys';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'JournalEntries';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'CashVouchers';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM Cashboxes WHERE Id = 'cashbox-main';"));
        Assert.True(Scalar(conn, "SELECT COUNT(*) FROM Accounts;") >= 30);
        Assert.Equal("false", Text(conn, "SELECT Value FROM AppSettings WHERE Key = 'CashboxOpened';"));
        Assert.False(string.IsNullOrWhiteSpace(Text(conn, "SELECT Value FROM AppSettings WHERE Key = 'AccountingCutoverUtc';")));
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"));
    }

    [Fact]
    public void Migration18_IsIdempotent_AndDoesNotRewriteOperationalRows()
    {
        using var fx = new TestDatabaseFixture();
        var med = SeedStock(fx);
        var sale = Sell(fx, med);
        var before = Snapshot(fx);

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        Assert.Equal(before, Snapshot(fx));
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 18;"));
        Assert.Equal(sale.NetTotalMinor, Scalar(conn, "SELECT NetTotalMinor FROM Sales WHERE Id = @Id;", sale.Id));
        Assert.Equal(sale.PaidAmountMinor, Scalar(conn, "SELECT PaidAmountMinor FROM Sales WHERE Id = @Id;", sale.Id));
    }

    [Fact]
    public void UpgradeFromVersion17_PreservesChecksums_AndDoesNotFabricateHistory()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_acct_upgrade_{Guid.NewGuid():N}.db");
        try
        {
            var factory = new SqliteConnectionFactory(dbPath);
            new DatabaseInitializer(factory).Initialize();
            var users = new UserRepository(factory, new SqliteUnitOfWork(factory));
            var admin = users.Authenticate("admin", "1234")!;
            var medicines = new MedicineRepository(factory, new SqliteUnitOfWork(factory));
            var sales = new SalesRepository(factory, new SqliteUnitOfWork(factory));
            var med = medicines.Save(new Medicine { ArabicName = "قديم", SalePriceMinor = 500 }, admin.Id);
            medicines.AddOrAdjustBatch(med.Id, "B", DateTime.Today.AddMonths(4).ToString("yyyy-MM-dd"), 5, 100, "PurchaseIn", null, admin.Id);

            using (var conn = factory.OpenConnection())
            {
                DropAccounting(conn);
            }

            string checksumBefore;
            using (var conn = factory.OpenConnection())
                checksumBefore = OperationalChecksum(conn);

            new DatabaseInitializer(factory).Initialize();

            using var after = factory.OpenConnection();
            Assert.Equal(34L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
            Assert.Equal(4L, Scalar(after, "SELECT COUNT(*) FROM FinancialAccounts;"));
            Assert.Equal(checksumBefore, OperationalChecksum(after));
            Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM JournalEntries;"));
            Assert.Equal(5L, Scalar(after, "SELECT QuantityRemaining FROM MedicineBatches WHERE MedicineId = @Id;", med.Id));
        }
        finally
        {
            TryDelete(dbPath);
        }
    }

    [Fact]
    public void JournalTriggers_BlockUpdateAndDelete_AndUniqueSourceRejectsDuplicate()
    {
        using var fx = new TestDatabaseFixture();
        var med = SeedStock(fx);
        Sell(fx, med);
        using var conn = fx.Factory.OpenConnection();
        var entryId = Text(conn, "SELECT Id FROM JournalEntries WHERE SourceType = 'Sale' LIMIT 1;");
        Assert.Throws<SqliteException>(() => Exec(conn, "UPDATE JournalEntries SET Description = 'x' WHERE Id = @Id;", entryId));
        Assert.Throws<SqliteException>(() => Exec(conn, "DELETE FROM JournalEntries WHERE Id = @Id;", entryId));
        Assert.Throws<SqliteException>(() => Exec(conn, "UPDATE JournalLines SET DebitMinor = 1 WHERE JournalEntryId = @Id;", entryId));
        Assert.Throws<SqliteException>(() => Exec(conn, "DELETE FROM JournalLines WHERE JournalEntryId = @Id;", entryId));

        var sourceId = Text(conn, "SELECT SourceId FROM JournalEntries WHERE Id = @Id;", entryId);
        Assert.Throws<SqliteException>(() =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO JournalEntries (
                    Id, EntryNumber, JournalSeq, EntryDateUtc, BusinessDate, SourceType, SourceId, SourcePurpose,
                    Description, ResponsibleUserId, IsOpeningBalance, CreatedAtUtc)
                SELECT 'dup', 'JE-DUP', 999999, EntryDateUtc, BusinessDate, SourceType, SourceId, SourcePurpose,
                       Description, ResponsibleUserId, 0, CreatedAtUtc
                FROM JournalEntries WHERE Id = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", entryId);
            cmd.ExecuteNonQuery();
        });
        Assert.False(string.IsNullOrWhiteSpace(sourceId));
    }

    private static Pharmacy.Core.Entities.Medicine SeedStock(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Pharmacy.Core.Entities.Medicine { ArabicName = "محاسبة", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 200, Pharmacy.Core.Entities.StockMovementTypes.Adjustment);
        return med;
    }

    private static Pharmacy.Core.Entities.Sale Sell(TestDatabaseFixture fx, Pharmacy.Core.Entities.Medicine med) =>
        fx.Sales.CompleteSale(new Pharmacy.Core.Entities.SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            Items = [new Pharmacy.Core.Entities.SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });

    private static string Snapshot(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        return OperationalChecksum(conn);
    }

    private static string OperationalChecksum(SqliteConnection conn) =>
        string.Join("|",
            Scalar(conn, "SELECT COUNT(*) FROM Sales;"),
            Scalar(conn, "SELECT COALESCE(SUM(NetTotalMinor),0) FROM Sales;"),
            Scalar(conn, "SELECT COALESCE(SUM(PaidAmountMinor),0) FROM Sales;"),
            Scalar(conn, "SELECT COUNT(*) FROM Purchases;"),
            Scalar(conn, "SELECT COALESCE(SUM(TotalCostMinor),0) FROM Purchases;"),
            Scalar(conn, "SELECT COUNT(*) FROM Customers;"),
            Scalar(conn, "SELECT COALESCE(SUM(BalanceMinor),0) FROM Customers;"),
            Scalar(conn, "SELECT COUNT(*) FROM Suppliers;"),
            Scalar(conn, "SELECT COALESCE(SUM(BalanceMinor),0) FROM Suppliers;"),
            Scalar(conn, "SELECT COUNT(*) FROM MedicineBatches;"),
            Scalar(conn, "SELECT COALESCE(SUM(QuantityRemaining),0) FROM MedicineBatches;"));

    private static void DropAccounting(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DROP TRIGGER IF EXISTS TR_JournalEntries_NoUpdate;
            DROP TRIGGER IF EXISTS TR_JournalEntries_NoDelete;
            DROP TRIGGER IF EXISTS TR_JournalLines_NoUpdate;
            DROP TRIGGER IF EXISTS TR_JournalLines_NoDelete;
            DROP TRIGGER IF EXISTS TR_CashVouchers_NoUpdate;
            DROP TRIGGER IF EXISTS TR_CashVouchers_NoDelete;
            DROP TRIGGER IF EXISTS TR_CashReconciliations_NoDelete;
            DROP TRIGGER IF EXISTS TR_CashReconciliations_ApprovedLock;
            DROP TRIGGER IF EXISTS TR_FinancialTransfers_NoUpdate;
            DROP TRIGGER IF EXISTS TR_FinancialTransfers_NoDelete;
            ALTER TABLE SalePayments DROP COLUMN FinancialAccountId;
            ALTER TABLE PurchasePayments DROP COLUMN FinancialAccountId;
            ALTER TABLE SaleReturns DROP COLUMN FinancialAccountId;
            ALTER TABLE QuickSaleReturns DROP COLUMN FinancialAccountId;
            ALTER TABLE PurchaseReturns DROP COLUMN FinancialAccountId;
            DROP TABLE IF EXISTS FinancialTransfers;
            DROP TABLE IF EXISTS CashReconciliations;
            DROP TABLE IF EXISTS CashVouchers;
            DROP TABLE IF EXISTS VoucherCategories;
            DROP TABLE IF EXISTS Cashboxes;
            DROP TABLE IF EXISTS FinancialAccounts;
            DROP TABLE IF EXISTS JournalLines;
            DROP TABLE IF EXISTS JournalEntries;
            DROP TABLE IF EXISTS Accounts;
            DROP TABLE IF EXISTS QuickSaleReturnSales;
            DROP TABLE IF EXISTS QuickSaleReturnAllocations;
            DROP TABLE IF EXISTS QuickSaleReturnItems;
            DROP TABLE IF EXISTS QuickSaleReturns;
            DELETE FROM SchemaMigrations WHERE Version >= 18;
            DELETE FROM AppSettings WHERE Key IN ('AccountingCutoverUtc','AccountingCutoverJournalSeq','ClosedThroughBusinessDate','CashboxOpened');
            """;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string Text(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static void Exec(SqliteConnection conn, string sql, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        cmd.ExecuteNonQuery();
    }

    private static void TryDelete(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(path + suffix))
                    File.Delete(path + suffix);
            }
            catch
            {
            }
        }
    }
}
