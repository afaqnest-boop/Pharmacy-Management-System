using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Database;

namespace Pharmacy.Tests;

public sealed class SaleReturnSchemaTests
{
    [Fact]
    public void FreshDatabase_AppliesMigration16()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();

        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 16 AND Name = 'SaleReturns';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'SaleReturns';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'SaleReturnItems';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'UX_SaleReturns_ReturnNumber';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'UX_SaleReturns_ClientRequestId';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_SaleReturns_SaleId_ReturnDateUtc';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_SaleReturnItems_SaleReturnId';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_SaleReturnItems_SaleItemId';"));

        var columns = ColumnNames(conn, "SaleReturns");
        Assert.Contains("ReturnNumber", columns);
        Assert.Contains("ClientRequestId", columns);
        Assert.Contains("DebtCancelledMinor", columns);
        Assert.Contains("RefundMethod", columns);
        Assert.Contains("RecordedByUserId", columns);

        var itemColumns = ColumnNames(conn, "SaleReturnItems");
        Assert.Contains("SaleItemId", itemColumns);
        Assert.Contains("Disposition", itemColumns);
        Assert.Contains("WriteOffReason", itemColumns);
        Assert.Contains("UnitCostMinor", itemColumns);
        Assert.Contains("MedicineArabicName", itemColumns);
        Assert.Contains("BatchNumber", itemColumns);
    }

    [Fact]
    public void Version15Database_UpgradesWithoutChangingTheInvoiceOrPayment()
    {
        var dbPath = TempDb();
        try
        {
            var factory = new SqliteConnectionFactory(dbPath);
            CreateVersion15Database(factory);

            string[] salesColumnsBefore;
            using (var before = factory.OpenConnection())
            {
                salesColumnsBefore = ColumnNames(before, "Sales");
                Assert.Equal(15L, Scalar(before, "SELECT MAX(Version) FROM SchemaMigrations;"));
                Assert.Equal(10_000L, Scalar(before, "SELECT NetTotalMinor FROM Sales WHERE Id = 'sale-1';"));
                Assert.Equal(4_000L, Scalar(before, "SELECT PaidAmountMinor FROM Sales WHERE Id = 'sale-1';"));
                Assert.Equal(5L, Scalar(before, "SELECT Quantity FROM SaleItems WHERE Id = 'item-1';"));
                Assert.Equal(800L, Scalar(before, "SELECT UnitCostMinor FROM SaleItems WHERE Id = 'item-1';"));
                Assert.Equal(4_000L, Scalar(before, "SELECT AmountMinor FROM SalePayments WHERE Id = 'pay-1';"));
            }

            new DatabaseInitializer(factory).Initialize();

            using var conn = factory.OpenConnection();
            Assert.Equal(48L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 16 AND Name = 'SaleReturns';"));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 15 AND Name = 'SaleVoidDetails';"));
            Assert.Equal([.. salesColumnsBefore, "DueDate"], ColumnNames(conn, "Sales"));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM Sales WHERE DueDate IS NULL;"));
            Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM Sales;"));
            Assert.Equal(10_000L, Scalar(conn, "SELECT NetTotalMinor FROM Sales WHERE Id = 'sale-1';"));
            Assert.Equal(4_000L, Scalar(conn, "SELECT PaidAmountMinor FROM Sales WHERE Id = 'sale-1';"));
            Assert.Equal("Completed", Text(conn, "SELECT Status FROM Sales WHERE Id = 'sale-1';"));
            Assert.Equal("INV-1", Text(conn, "SELECT InvoiceNumber FROM Sales WHERE Id = 'sale-1';"));
            Assert.Equal(5L, Scalar(conn, "SELECT Quantity FROM SaleItems WHERE Id = 'item-1';"));
            Assert.Equal(800L, Scalar(conn, "SELECT UnitCostMinor FROM SaleItems WHERE Id = 'item-1';"));
            Assert.Equal(10_000L, Scalar(conn, "SELECT LineTotalMinor FROM SaleItems WHERE Id = 'item-1';"));
            Assert.Equal(4_000L, Scalar(conn, "SELECT AmountMinor FROM SalePayments WHERE Id = 'pay-1';"));
            Assert.Equal("Cash", Text(conn, "SELECT PaymentMethod FROM SalePayments WHERE Id = 'pay-1';"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM SaleReturns;"));
        }
        finally
        {
            DeleteTemp(dbPath);
        }
    }

    [Fact]
    public void ForeignKeys_RejectUnknownInvoiceUserAndSaleLine()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        InsertParentInvoice(conn, fx.Admin.Id);

        var unknownSale = Assert.Throws<SqliteException>(() => InsertReturn(conn, fx.Admin.Id, "ret-bad-sale", "RET-1", "sale-missing"));
        Assert.Contains("FOREIGN KEY", unknownSale.Message, StringComparison.OrdinalIgnoreCase);

        var unknownUser = Assert.Throws<SqliteException>(() => InsertReturn(conn, "user-missing", "ret-bad-user", "RET-2", "sale-1"));
        Assert.Contains("FOREIGN KEY", unknownUser.Message, StringComparison.OrdinalIgnoreCase);

        InsertReturn(conn, fx.Admin.Id, "ret-1", "RET-1", "sale-1");
        var unknownItem = Assert.Throws<SqliteException>(() =>
            InsertPortion(conn, "portion-bad", "ret-1", "item-missing", SaleReturnDispositions.Resellable, null));
        Assert.Contains("FOREIGN KEY", unknownItem.Message, StringComparison.OrdinalIgnoreCase);

        InsertPortion(conn, "portion-1", "ret-1", "item-1", SaleReturnDispositions.Resellable, null);
        var deleteInvoice = Assert.Throws<SqliteException>(() => Execute(conn, "DELETE FROM Sales WHERE Id = 'sale-1';"));
        Assert.Contains("FOREIGN KEY", deleteInvoice.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM Sales WHERE Id = 'sale-1';"));
    }

    [Fact]
    public void ReturnNumber_IsUnique()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        InsertParentInvoice(conn, fx.Admin.Id);
        InsertReturn(conn, fx.Admin.Id, "ret-1", "RET-D01-2026-1", "sale-1", clientRequestId: "req-1");

        var duplicate = Assert.Throws<SqliteException>(() =>
            InsertReturn(conn, fx.Admin.Id, "ret-2", "RET-D01-2026-1", "sale-1", clientRequestId: "req-2"));
        Assert.Contains("ReturnNumber", duplicate.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SaleReturns;"));
    }

    [Fact]
    public void DuplicateClientRequestId_IsRejected_AndNullsAreAllowed()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        InsertParentInvoice(conn, fx.Admin.Id);
        InsertReturn(conn, fx.Admin.Id, "ret-1", "RET-1", "sale-1", clientRequestId: "same-request");
        InsertReturn(conn, fx.Admin.Id, "ret-2", "RET-2", "sale-1");
        InsertReturn(conn, fx.Admin.Id, "ret-3", "RET-3", "sale-1");

        var duplicate = Assert.Throws<SqliteException>(() =>
            InsertReturn(conn, fx.Admin.Id, "ret-4", "RET-4", "sale-1", clientRequestId: "same-request"));
        Assert.Contains("ClientRequestId", duplicate.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3L, Scalar(conn, "SELECT COUNT(*) FROM SaleReturns;"));
        Assert.Equal(2L, Scalar(conn, "SELECT COUNT(*) FROM SaleReturns WHERE ClientRequestId IS NULL;"));
    }

    [Fact]
    public void SameSaleItem_CanHaveResellableAndWriteOffPortions()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        InsertParentInvoice(conn, fx.Admin.Id);
        InsertReturn(
            conn, fx.Admin.Id, "ret-1", "RET-1", "sale-1",
            merchandise: 6_000, debtCancelled: 2_000, refund: 4_000, refundMethod: PaymentMethods.Card);

        InsertPortion(conn, "portion-sell", "ret-1", "item-1", SaleReturnDispositions.Resellable, null, quantity: 2, value: 4_000);
        InsertPortion(
            conn, "portion-loss", "ret-1", "item-1", SaleReturnDispositions.WriteOff,
            SaleReturnWriteOffReasons.Damaged, quantity: 1, value: 2_000);

        Assert.Equal(2L, Scalar(conn, "SELECT COUNT(*) FROM SaleReturnItems WHERE SaleItemId = 'item-1';"));
        Assert.Equal(2L, Scalar(conn, """
            SELECT COUNT(DISTINCT Disposition) FROM SaleReturnItems WHERE SaleItemId = 'item-1';
            """));
        Assert.Equal(5L, Scalar(conn, "SELECT Quantity FROM SaleItems WHERE Id = 'item-1';"));
        Assert.Equal(4_000L, Scalar(conn, "SELECT PaidAmountMinor FROM Sales WHERE Id = 'sale-1';"));
    }

    [Fact]
    public void NegativeQuantityAndMoney_AreRejected()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        InsertParentInvoice(conn, fx.Admin.Id);

        InsertReturn(conn, fx.Admin.Id, "ret-qty", "RET-QTY", "sale-1");
        var badQuantity = Assert.Throws<SqliteException>(() =>
            InsertPortion(conn, "bad-qty", "ret-qty", "item-1", SaleReturnDispositions.Resellable, null, quantity: -1));
        Assert.Contains("CHECK", badQuantity.Message, StringComparison.OrdinalIgnoreCase);

        var negativeMoney = Assert.Throws<SqliteException>(() =>
            InsertReturn(conn, fx.Admin.Id, "ret-money", "RET-MONEY", "sale-1", merchandise: -1, debtCancelled: 0, refund: -1));
        Assert.Contains("CHECK", negativeMoney.Message, StringComparison.OrdinalIgnoreCase);

        var unbalanced = Assert.Throws<SqliteException>(() =>
            InsertReturn(conn, fx.Admin.Id, "ret-split", "RET-SPLIT", "sale-1", merchandise: 100, debtCancelled: 30, refund: 60, refundMethod: PaymentMethods.Cash));
        Assert.Contains("CHECK", unbalanced.Message, StringComparison.OrdinalIgnoreCase);

        var refundWithoutMethod = Assert.Throws<SqliteException>(() =>
            InsertReturn(conn, fx.Admin.Id, "ret-method", "RET-METHOD", "sale-1", merchandise: 100, debtCancelled: 0, refund: 100));
        Assert.Contains("CHECK", refundWithoutMethod.Message, StringComparison.OrdinalIgnoreCase);

        var negativeCost = Assert.Throws<SqliteException>(() =>
            InsertPortion(conn, "bad-cost", "ret-qty", "item-1", SaleReturnDispositions.Resellable, null, unitCost: -1));
        Assert.Contains("CHECK", negativeCost.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM SaleReturnItems;"));
    }

    [Fact]
    public void Migration16_RollsBackWhenTheSecondTableAlreadyExists()
    {
        var dbPath = TempDb();
        try
        {
            var factory = new SqliteConnectionFactory(dbPath);
            CreateVersion15Database(factory);
            using (var prepare = factory.OpenConnection())
            {
                Execute(prepare, "CREATE TABLE SaleReturnItems (Id TEXT PRIMARY KEY);");
            }

            var error = Assert.Throws<SqliteException>(() => new DatabaseInitializer(factory).Initialize());
            Assert.Contains("SaleReturnItems", error.Message, StringComparison.OrdinalIgnoreCase);

            using var conn = factory.OpenConnection();
            Assert.Equal(15L, Scalar(conn, "SELECT COALESCE(MAX(Version), 0) FROM SchemaMigrations;"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'SaleReturns';"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'UX_SaleReturns_ReturnNumber';"));
            Assert.DoesNotContain("SaleItemId", ColumnNames(conn, "SaleReturnItems"));
            Assert.Equal(10_000L, Scalar(conn, "SELECT NetTotalMinor FROM Sales WHERE Id = 'sale-1';"));
            Assert.Equal(4_000L, Scalar(conn, "SELECT PaidAmountMinor FROM Sales WHERE Id = 'sale-1';"));
            Assert.Equal(4_000L, Scalar(conn, "SELECT AmountMinor FROM SalePayments WHERE Id = 'pay-1';"));
        }
        finally
        {
            DeleteTemp(dbPath);
        }
    }

    private static void InsertParentInvoice(SqliteConnection conn, string userId)
    {
        Execute(conn, """
            INSERT INTO Medicines (Id, ArabicName, Unit, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('med-1', 'دواء', 'علبة', '2026-12-01T00:00:00.000Z', '2026-12-01T00:00:00.000Z');
            """);
        Execute(conn, """
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES (
                'batch-1', 'med-1', 'LOT-1', '2027-01-01', 20,
                800, 1, '2026-12-01T00:00:00.000Z', '2026-12-01T00:00:00.000Z');
            """);
        using var sale = conn.CreateCommand();
        sale.CommandText = """
            INSERT INTO Sales (
                Id, PharmacyId, DeviceId, InvoiceNumber, SaleDateUtc,
                SubtotalMinor, DiscountMinor, NetTotalMinor, PaidAmountMinor, ChangeAmountMinor,
                PaymentMethod, Status, CashierUserId, CreatedAtUtc, PaymentStatus)
            VALUES (
                'sale-1', 'pharm', 'dev', 'INV-1', '2026-12-01T00:00:00.000Z',
                10000, 0, 10000, 4000, 0,
                'Cash', 'Completed', @UserId, '2026-12-01T00:00:00.000Z', 'Partial');
            """;
        sale.Parameters.AddWithValue("@UserId", userId);
        sale.ExecuteNonQuery();
        Execute(conn, """
            INSERT INTO SaleItems (
                Id, SaleId, MedicineId, BatchId, Quantity,
                UnitPriceMinor, UnitCostMinor, LineTotalMinor)
            VALUES ('item-1', 'sale-1', 'med-1', 'batch-1', 5, 2000, 800, 10000);
            """);
    }

    private static void InsertReturn(
        SqliteConnection conn,
        string userId,
        string id,
        string returnNumber,
        string saleId,
        long merchandise = 0,
        long debtCancelled = 0,
        long refund = 0,
        string? refundMethod = null,
        string? clientRequestId = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO SaleReturns (
                Id, SaleId, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc,
                RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor,
                RefundMinor, RefundMethod)
            VALUES (
                @Id, @SaleId, @ReturnNumber, @ClientRequestId, '2026-12-14T00:00:00.000Z', '2026-12-14T00:00:01.000Z',
                @UserId, 'مرتجع', @Merchandise, @Debt, @Refund, @Method);
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        cmd.Parameters.AddWithValue("@SaleId", saleId);
        cmd.Parameters.AddWithValue("@ReturnNumber", returnNumber);
        cmd.Parameters.AddWithValue("@ClientRequestId", (object?)clientRequestId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@UserId", userId);
        cmd.Parameters.AddWithValue("@Merchandise", merchandise);
        cmd.Parameters.AddWithValue("@Debt", debtCancelled);
        cmd.Parameters.AddWithValue("@Refund", refund);
        cmd.Parameters.AddWithValue("@Method", (object?)refundMethod ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void InsertPortion(
        SqliteConnection conn,
        string id,
        string returnId,
        string saleItemId,
        string disposition,
        string? writeOffReason,
        int quantity = 1,
        long value = 0,
        long unitCost = 800)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO SaleReturnItems (
                Id, SaleReturnId, SaleItemId, Quantity, ValueMinor, Disposition, WriteOffReason,
                MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor)
            VALUES (
                @Id, @ReturnId, @SaleItemId, @Quantity, @Value, @Disposition, @Reason,
                'med-1', 'دواء', 'batch-1', 'LOT-1', '2027-01-01', @Cost);
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        cmd.Parameters.AddWithValue("@ReturnId", returnId);
        cmd.Parameters.AddWithValue("@SaleItemId", saleItemId);
        cmd.Parameters.AddWithValue("@Quantity", quantity);
        cmd.Parameters.AddWithValue("@Value", value);
        cmd.Parameters.AddWithValue("@Disposition", disposition);
        cmd.Parameters.AddWithValue("@Reason", (object?)writeOffReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Cost", unitCost);
        cmd.ExecuteNonQuery();
    }

    private static void CreateVersion15Database(SqliteConnectionFactory factory)
    {
        using var conn = factory.OpenConnection();
        Execute(conn, """
            CREATE TABLE SchemaMigrations (
                Version INTEGER PRIMARY KEY,
                Name TEXT NOT NULL,
                AppliedAtUtc TEXT NOT NULL
            );
            INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES
                (15, 'SaleVoidDetails', '2026-01-01T00:00:00.000Z');

            CREATE TABLE Users (
                Id TEXT PRIMARY KEY,
                Username TEXT NOT NULL UNIQUE,
                PasswordHash TEXT NOT NULL,
                FullName TEXT NOT NULL,
                Role TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                UpdatedAtUtc TEXT NOT NULL
            );
            INSERT INTO Users (Id, Username, PasswordHash, FullName, Role, UpdatedAtUtc)
            VALUES ('user-1', 'admin', 'hash', 'مدير', 'Admin', '2026-01-01T00:00:00.000Z');

            CREATE TABLE Medicines (
                Id TEXT PRIMARY KEY,
                ArabicName TEXT NOT NULL,
                Unit TEXT NOT NULL DEFAULT 'علبة',
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            INSERT INTO Medicines (Id, ArabicName, Unit, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('med-1', 'دواء محفوظ', 'علبة', '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');

            CREATE TABLE MedicineBatches (
                Id TEXT PRIMARY KEY,
                MedicineId TEXT NOT NULL,
                BatchNumber TEXT NOT NULL,
                ExpiryDate TEXT NOT NULL,
                QuantityRemaining INTEGER NOT NULL DEFAULT 0,
                UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id)
            );
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining, UnitCostMinor, CreatedAtUtc, UpdatedAtUtc)
            VALUES (
                'batch-1', 'med-1', 'LOT-1', '2027-01-01', 20, 800,
                '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');

            CREATE TABLE Sales (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                InvoiceNumber TEXT NOT NULL UNIQUE,
                SaleDateUtc TEXT NOT NULL,
                SubtotalMinor INTEGER NOT NULL,
                DiscountMinor INTEGER NOT NULL DEFAULT 0,
                NetTotalMinor INTEGER NOT NULL,
                PaidAmountMinor INTEGER NOT NULL,
                ChangeAmountMinor INTEGER NOT NULL DEFAULT 0,
                PaymentMethod TEXT NOT NULL,
                Status TEXT NOT NULL,
                CashierUserId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                PaymentStatus TEXT NOT NULL,
                FOREIGN KEY (CashierUserId) REFERENCES Users(Id)
            );
            INSERT INTO Sales (
                Id, PharmacyId, DeviceId, InvoiceNumber, SaleDateUtc,
                SubtotalMinor, DiscountMinor, NetTotalMinor, PaidAmountMinor, ChangeAmountMinor,
                PaymentMethod, Status, CashierUserId, CreatedAtUtc, PaymentStatus)
            VALUES (
                'sale-1', 'pharm', 'dev', 'INV-1', '2026-12-01T00:00:00.000Z',
                10000, 0, 10000, 4000, 0,
                'Cash', 'Completed', 'user-1', '2026-12-01T00:00:00.000Z', 'Partial');

            CREATE TABLE SaleItems (
                Id TEXT PRIMARY KEY,
                SaleId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NULL,
                Quantity INTEGER NOT NULL,
                UnitPriceMinor INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL,
                LineTotalMinor INTEGER NOT NULL,
                FOREIGN KEY (SaleId) REFERENCES Sales(Id),
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
            );
            INSERT INTO SaleItems (
                Id, SaleId, MedicineId, BatchId, Quantity, UnitPriceMinor, UnitCostMinor, LineTotalMinor)
            VALUES ('item-1', 'sale-1', 'med-1', 'batch-1', 5, 2000, 800, 10000);

            CREATE TABLE SalePayments (
                Id TEXT PRIMARY KEY,
                AmountMinor INTEGER NOT NULL,
                PaymentMethod TEXT NOT NULL,
                PaidAtUtc TEXT NOT NULL,
                RecordedByUserId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
            );
            INSERT INTO SalePayments (
                Id, AmountMinor, PaymentMethod, PaidAtUtc, RecordedByUserId, CreatedAtUtc)
            VALUES ('pay-1', 4000, 'Cash', '2026-12-01T00:00:00.000Z', 'user-1', '2026-12-01T00:00:00.000Z');

            CREATE TABLE SyncState (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                DeviceCode TEXT NOT NULL DEFAULT 'D01',
                CloudBaseUrl TEXT NOT NULL DEFAULT '',
                LastPushedSeqNo INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO SyncState (Id, PharmacyId, DeviceId, DeviceCode, CloudBaseUrl, LastPushedSeqNo)
            VALUES (1, 'pharm', 'dev', 'D01', '', 0);

            CREATE TABLE AppSettings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL,
                IsEncrypted INTEGER NOT NULL DEFAULT 0,
                UpdatedAtUtc TEXT NOT NULL
            );
            INSERT INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES ('CurrencySymbol', 'ر.ي', 0, '2026-01-01T00:00:00.000Z');
            """);
    }

    private static string[] ColumnNames(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
            names.Add(reader.GetString(1));
        return names.ToArray();
    }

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
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    private static void Execute(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string TempDb() =>
        Path.Combine(Path.GetTempPath(), $"pharmacy_return_schema_{Guid.NewGuid():N}.db");

    private static void DeleteTemp(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        TryDelete(dbPath);
        TryDelete(dbPath + "-wal");
        TryDelete(dbPath + "-shm");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
