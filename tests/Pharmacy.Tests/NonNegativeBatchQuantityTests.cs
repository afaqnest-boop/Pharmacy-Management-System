using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Xunit;

namespace Pharmacy.Tests;

public sealed class NonNegativeBatchQuantityTests
{
    [Fact]
    public void Database_RejectsInsertAndUpdateThatWouldMakeBatchQuantityNegative()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "فيتامين سي",
            Barcode = "622900000001",
            SalePriceMinor = Money.FromDecimal(20m),
            DefaultPurchasePriceMinor = Money.FromDecimal(10m)
        });
        var batch = fx.AdjustBatch(
            med.Id, "LOT-1", DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
            4, Money.FromDecimal(10m), StockMovementTypes.Adjustment);

        var adjust = Assert.Throws<InvalidOperationException>(() =>
            fx.AdjustBatch(
                med.Id, "LOT-1", batch.ExpiryDate, -5, Money.FromDecimal(10m), StockMovementTypes.Adjustment));
        Assert.Contains("سالبة", adjust.Message);
        Assert.Equal(4, fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).Single().QuantityRemaining);

        using var conn = fx.Factory.OpenConnection();
        using var update = conn.CreateCommand();
        update.CommandText = "UPDATE MedicineBatches SET QuantityRemaining = -1 WHERE Id = @Id;";
        update.Parameters.AddWithValue("@Id", batch.Id);
        var updateError = Assert.Throws<SqliteException>(() => update.ExecuteNonQuery());
        Assert.Contains("CHECK", updateError.Message, StringComparison.OrdinalIgnoreCase);

        using var insert = conn.CreateCommand();
        insert.CommandText = """
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('neg-batch', @MedicineId, 'NEG', '2027-01-01', -3, 100, 1, @Now, @Now);
            """;
        insert.Parameters.AddWithValue("@MedicineId", med.Id);
        insert.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        var insertError = Assert.Throws<SqliteException>(() => insert.ExecuteNonQuery());
        Assert.Contains("CHECK", insertError.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(4, fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).Single().QuantityRemaining);
    }

    [Fact]
    public void Sale_RollsBackEveryDeduction_WhenAnyBatchCannotCoverTheRequest()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var expiry = DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd");
        var first = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء أول",
            Barcode = "622900000002",
            SalePriceMinor = Money.FromDecimal(30m),
            DefaultPurchasePriceMinor = Money.FromDecimal(10m)
        });
        var second = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء ثان",
            Barcode = "622900000003",
            SalePriceMinor = Money.FromDecimal(30m),
            DefaultPurchasePriceMinor = Money.FromDecimal(10m)
        });
        fx.AdjustBatch(first.Id, "A", expiry, 4, Money.FromDecimal(10m), StockMovementTypes.Adjustment);
        fx.AdjustBatch(second.Id, "B", expiry, 1, Money.FromDecimal(10m), StockMovementTypes.Adjustment);

        ForbidShortages(fx);
        var pendingBefore = fx.SyncRepo.GetOutboxCounts().PendingCount;
        var error = Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                Items =
                [
                    new SaleCheckoutItemRequest { MedicineId = first.Id, Quantity = 2, UnitPriceMinor = Money.FromDecimal(30m) },
                    new SaleCheckoutItemRequest { MedicineId = second.Id, Quantity = 3, UnitPriceMinor = Money.FromDecimal(30m) }
                ]
            }));

        Assert.Contains("غير كافية", error.Message);
        Assert.Equal(4, fx.Medicines.GetBatchesForMedicine(first.Id, includeEmpty: true).Single().QuantityRemaining);
        Assert.Equal(1, fx.Medicines.GetBatchesForMedicine(second.Id, includeEmpty: true).Single().QuantityRemaining);
        Assert.Empty(fx.Sales.GetRecent());
        Assert.Equal(pendingBefore, fx.SyncRepo.GetOutboxCounts().PendingCount);
        Assert.DoesNotContain(fx.SyncRepo.GetRecentOutboxItems(), item => item.AggregateType == SyncAggregateTypes.Sale);
    }

    [Fact]
    public void ConditionalDeduction_DoesNotChangeBatch_WhenRequestedQuantityExceedsRemaining()
    {
        using var fx = new TestDatabaseFixture();
        var expiry = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd");
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "شراب سعال",
            Barcode = "622900000004",
            SalePriceMinor = Money.FromDecimal(15m),
            DefaultPurchasePriceMinor = Money.FromDecimal(8m)
        });
        var batch = fx.AdjustBatch(med.Id, "C", expiry, 2, Money.FromDecimal(8m), StockMovementTypes.Adjustment);

        using var conn = fx.Factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var update = conn.CreateCommand();
        update.Transaction = tx;
        update.CommandText = """
            UPDATE MedicineBatches
            SET QuantityRemaining = QuantityRemaining - @Take,
                RowVersion = RowVersion + 1,
                UpdatedAtUtc = @Now
            WHERE Id = @BatchId
              AND QuantityRemaining >= @Take;
            """;
        update.Parameters.AddWithValue("@Take", 5);
        update.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        update.Parameters.AddWithValue("@BatchId", batch.Id);
        Assert.Equal(0, update.ExecuteNonQuery());
        tx.Commit();

        Assert.Equal(2, fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).Single().QuantityRemaining);
    }

    [Fact]
    public void PurchaseAdjustmentAndValidSale_StillUpdateStockWithoutGoingNegative()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الحماية" });
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "مسكن",
            Barcode = "622900000005",
            SalePriceMinor = Money.FromDecimal(25m),
            DefaultPurchasePriceMinor = Money.FromDecimal(12m)
        });
        var expiry = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");

        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "PUR-1",
                    ExpiryDate = expiry,
                    Quantity = 6,
                    UnitCostMinor = Money.FromDecimal(12m)
                }
            ]
        });
        fx.AdjustBatch(med.Id, "PUR-1", expiry, 2, Money.FromDecimal(12m), StockMovementTypes.Adjustment);

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(75m),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 3, UnitPriceMinor = Money.FromDecimal(25m) }]
        });

        Assert.Equal(3, sale.Items.Single().Quantity);
        Assert.Equal(5, fx.Medicines.GetBatchesForMedicine(med.Id).Single().QuantityRemaining);
        Assert.Contains(fx.SyncRepo.GetRecentOutboxItems(), item => item.AggregateType == SyncAggregateTypes.Sale && item.AggregateId == sale.Id);
    }

    [Fact]
    public async Task ConcurrentSales_CannotDriveBatchQuantityNegative()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "مضاد حيوي",
            Barcode = "622900000006",
            SalePriceMinor = Money.FromDecimal(40m),
            DefaultPurchasePriceMinor = Money.FromDecimal(18m)
        });
        fx.AdjustBatch(
            med.Id, "RACE", DateTime.Today.AddMonths(5).ToString("yyyy-MM-dd"),
            5, Money.FromDecimal(18m), StockMovementTypes.Adjustment);

        ForbidShortages(fx);
        var sales = new System.Collections.Concurrent.ConcurrentBag<int>();
        var failures = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            try
            {
                var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
                {
                    CashierUserId = admin.Id,
                    PaidAmountMinor = Money.FromDecimal(200m),
                    Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 5, UnitPriceMinor = Money.FromDecimal(40m) }]
                });
                sales.Add(sale.Items.Sum(i => i.Quantity));
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        var remaining = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).Sum(b => b.QuantityRemaining);
        var sold = Assert.Single(sales);
        Assert.Equal(5, sold);
        var failure = Assert.Single(failures);
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Equal(0, remaining);
        Assert.Single(fx.SyncRepo.GetRecentOutboxItems(), item => item.AggregateType == SyncAggregateTypes.Sale);
    }

    [Fact]
    public void Migration2_PreservesExistingInventory_AndAddsNonNegativeCheck()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_migrate_{Guid.NewGuid():N}.db");
        try
        {
            var factory = new SqliteConnectionFactory(dbPath);
            CreateVersion1DatabaseWithInventory(factory);

            var initializer = new DatabaseInitializer(factory);
            initializer.Initialize();

            using var conn = factory.OpenConnection();
            using (var version = conn.CreateCommand())
            {
                version.CommandText = "SELECT Name FROM SchemaMigrations WHERE Version = 2;";
                Assert.Equal("MedicineBatchNonNegativeQuantity", version.ExecuteScalar()?.ToString());
            }

            using (var schema = conn.CreateCommand())
            {
                schema.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'MedicineBatches';";
                var sql = schema.ExecuteScalar()?.ToString() ?? "";
                Assert.Contains("QuantityRemaining", sql, StringComparison.Ordinal);
                Assert.Contains(">= 0", sql, StringComparison.Ordinal);
            }

            using (var indexes = conn.CreateCommand())
            {
                indexes.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'MedicineBatches';";
                var names = new List<string>();
                using var reader = indexes.ExecuteReader();
                while (reader.Read()) names.Add(reader.GetString(0));
                Assert.Contains("IX_MedicineBatches_FEFO", names);
                Assert.Contains("IX_MedicineBatches_Expiry", names);
            }

            using (var batches = conn.CreateCommand())
            {
                batches.CommandText = """
                    SELECT Id, QuantityRemaining, UnitCostMinor, BatchNumber
                    FROM MedicineBatches
                    ORDER BY Id;
                    """;
                using var reader = batches.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal("batch-keep", reader.GetString(0));
                Assert.Equal(12, reader.GetInt32(1));
                Assert.Equal(1500, reader.GetInt64(2));
                Assert.Equal("LOT-KEEP", reader.GetString(3));
                Assert.True(reader.Read());
                Assert.Equal("batch-zero", reader.GetString(0));
                Assert.Equal(0, reader.GetInt32(1));
                Assert.False(reader.Read());
            }

            using (var links = conn.CreateCommand())
            {
                links.CommandText = """
                    SELECT
                        (SELECT COUNT(*) FROM SaleItems WHERE BatchId = 'batch-keep'),
                        (SELECT COUNT(*) FROM PurchaseItems WHERE BatchId = 'batch-keep'),
                        (SELECT COUNT(*) FROM StockMovements WHERE BatchId = 'batch-zero');
                    """;
                using var reader = links.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(1, reader.GetInt32(0));
                Assert.Equal(1, reader.GetInt32(1));
                Assert.Equal(1, reader.GetInt32(2));
            }

            using (var reject = conn.CreateCommand())
            {
                reject.CommandText = "UPDATE MedicineBatches SET QuantityRemaining = -1 WHERE Id = 'batch-keep';";
                var error = Assert.Throws<SqliteException>(() => reject.ExecuteNonQuery());
                Assert.Contains("CHECK", error.Message, StringComparison.OrdinalIgnoreCase);
            }

            initializer.Initialize();
            using var after = conn.CreateCommand();
            after.CommandText = "SELECT QuantityRemaining FROM MedicineBatches WHERE Id = 'batch-keep';";
            Assert.Equal(12, Convert.ToInt32(after.ExecuteScalar()));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(dbPath);
            TryDelete(dbPath + "-wal");
            TryDelete(dbPath + "-shm");
        }
    }

    private static void ForbidShortages(TestDatabaseFixture fx)
    {
        var settings = fx.Settings.GetSettings();
        settings.MaxSaleShortageQuantity = 0;
        fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id);
    }

    private static void CreateVersion1DatabaseWithInventory(SqliteConnectionFactory factory)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE SchemaMigrations (
                Version INTEGER PRIMARY KEY,
                Name TEXT NOT NULL,
                AppliedAtUtc TEXT NOT NULL
            );
            INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc)
            VALUES (1, 'InitialCloudReadySchema', '2026-01-01T00:00:00.000Z');

            CREATE TABLE Medicines (
                Id TEXT PRIMARY KEY,
                Barcode TEXT NULL,
                ArabicName TEXT NOT NULL,
                ScientificName TEXT NULL,
                Category TEXT NULL,
                Unit TEXT NOT NULL DEFAULT 'علبة',
                DefaultPurchasePriceMinor INTEGER NOT NULL DEFAULT 0,
                SalePriceMinor INTEGER NOT NULL DEFAULT 0,
                ReorderLevel INTEGER NOT NULL DEFAULT 10,
                IsActive INTEGER NOT NULL DEFAULT 1,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                DeletedAtUtc TEXT NULL
            );
            INSERT INTO Medicines (
                Id, ArabicName, Unit, DefaultPurchasePriceMinor, SalePriceMinor,
                ReorderLevel, IsActive, RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES (
                'med-1', 'دواء محفوظ', 'علبة', 1000, 2000,
                5, 1, 1, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');

            CREATE TABLE MedicineBatches (
                Id TEXT PRIMARY KEY,
                MedicineId TEXT NOT NULL,
                BatchNumber TEXT NOT NULL,
                ExpiryDate TEXT NOT NULL,
                QuantityRemaining INTEGER NOT NULL DEFAULT 0,
                UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id)
            );
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES
                ('batch-keep', 'med-1', 'LOT-KEEP', '2027-06-01', 12, 1500, 3, '2026-01-01T00:00:00.000Z', '2026-02-01T00:00:00.000Z'),
                ('batch-zero', 'med-1', 'LOT-ZERO', '2027-08-01', 0, 900, 1, '2026-01-02T00:00:00.000Z', '2026-01-02T00:00:00.000Z');
            CREATE INDEX IX_MedicineBatches_FEFO ON MedicineBatches(MedicineId, ExpiryDate, QuantityRemaining);
            CREATE INDEX IX_MedicineBatches_Expiry ON MedicineBatches(ExpiryDate, QuantityRemaining);

            CREATE TABLE Suppliers (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Phone TEXT NULL,
                Address TEXT NULL,
                Notes TEXT NULL,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                DeletedAtUtc TEXT NULL
            );
            INSERT INTO Suppliers (Id, Name, RowVersion, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('sup-1', 'مورد قديم', 1, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');

            CREATE TABLE Users (
                Id TEXT PRIMARY KEY,
                Username TEXT NOT NULL UNIQUE,
                PasswordHash TEXT NOT NULL,
                FullName TEXT NOT NULL,
                Role TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                UpdatedAtUtc TEXT NOT NULL,
                DeletedAtUtc TEXT NULL
            );
            INSERT INTO Users (Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc)
            VALUES ('user-1', 'keeper', 'hash', 'أمين المخزن', 'Admin', 1, 1, '2026-01-01T00:00:00.000Z');

            CREATE TABLE Purchases (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                InvoiceNumber TEXT NOT NULL UNIQUE,
                SupplierId TEXT NULL,
                SupplierInvoiceRef TEXT NULL,
                PurchaseDateUtc TEXT NOT NULL,
                TotalCostMinor INTEGER NOT NULL,
                Notes TEXT NULL,
                RecordedByUserId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
                FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
            );
            INSERT INTO Purchases (
                Id, PharmacyId, DeviceId, InvoiceNumber, SupplierId, PurchaseDateUtc,
                TotalCostMinor, RecordedByUserId, CreatedAtUtc)
            VALUES (
                'pur-1', 'ph-1', 'dev-1', 'PUR-OLD-1', 'sup-1', '2026-01-01T00:00:00.000Z',
                18000, 'user-1', '2026-01-01T00:00:00.000Z');

            CREATE TABLE PurchaseItems (
                Id TEXT PRIMARY KEY,
                PurchaseId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NOT NULL,
                BatchNumber TEXT NOT NULL,
                ExpiryDate TEXT NOT NULL,
                Quantity INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL,
                LineTotalMinor INTEGER NOT NULL,
                FOREIGN KEY (PurchaseId) REFERENCES Purchases(Id),
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
            );
            INSERT INTO PurchaseItems (
                Id, PurchaseId, MedicineId, BatchId, BatchNumber, ExpiryDate,
                Quantity, UnitCostMinor, LineTotalMinor)
            VALUES ('pi-1', 'pur-1', 'med-1', 'batch-keep', 'LOT-KEEP', '2027-06-01', 12, 1500, 18000);

            CREATE TABLE Sales (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                InvoiceNumber TEXT NOT NULL UNIQUE,
                SaleDateUtc TEXT NOT NULL,
                CustomerName TEXT NULL,
                SubtotalMinor INTEGER NOT NULL,
                DiscountMinor INTEGER NOT NULL DEFAULT 0,
                NetTotalMinor INTEGER NOT NULL,
                PaidAmountMinor INTEGER NOT NULL,
                ChangeAmountMinor INTEGER NOT NULL DEFAULT 0,
                PaymentMethod TEXT NOT NULL DEFAULT 'Cash',
                Status TEXT NOT NULL DEFAULT 'Completed',
                CashierUserId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (CashierUserId) REFERENCES Users(Id)
            );
            INSERT INTO Sales (
                Id, PharmacyId, DeviceId, InvoiceNumber, SaleDateUtc, SubtotalMinor,
                DiscountMinor, NetTotalMinor, PaidAmountMinor, ChangeAmountMinor,
                PaymentMethod, Status, CashierUserId, CreatedAtUtc)
            VALUES (
                'sale-1', 'ph-1', 'dev-1', 'INV-OLD-1', '2026-03-01T00:00:00.000Z', 2000,
                0, 2000, 2000, 0, 'Cash', 'Completed', 'user-1', '2026-03-01T00:00:00.000Z');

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
            VALUES ('si-1', 'sale-1', 'med-1', 'batch-keep', 1, 2000, 1500, 2000);

            CREATE TABLE StockMovements (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NULL,
                MovementType TEXT NOT NULL,
                QuantityDelta INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                ReferenceType TEXT NOT NULL,
                ReferenceId TEXT NULL,
                Notes TEXT NULL,
                OccurredAtUtc TEXT NOT NULL,
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
            );
            INSERT INTO StockMovements (
                Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, OccurredAtUtc)
            VALUES (
                'mov-1', 'ph-1', 'dev-1', 'med-1', 'batch-zero', 'Adjustment',
                0, 900, 'Adjustment', 'batch-zero', '2026-01-02T00:00:00.000Z');

            CREATE TABLE AppSettings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL,
                IsEncrypted INTEGER NOT NULL DEFAULT 0,
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE SyncState (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                DeviceCode TEXT NOT NULL DEFAULT 'D01',
                CloudBaseUrl TEXT NOT NULL DEFAULT '',
                LastPushedSeqNo INTEGER NOT NULL DEFAULT 0,
                LastPulledCursor TEXT NULL,
                LastSuccessfulSyncAtUtc TEXT NULL,
                LastSyncError TEXT NULL
            );
            INSERT INTO SyncState (Id, PharmacyId, DeviceId, DeviceCode, CloudBaseUrl, LastPushedSeqNo)
            VALUES (1, 'ph-1', 'dev-1', 'D01', '', 0);
            """;
        cmd.ExecuteNonQuery();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
