using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class BatchIdentityAndCostTests
{
    [Fact]
    public void RepeatedPurchase_MergesBatch_AndAveragesTheCost()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد التكلفة" });
        var med = SaveMedicine(fx, "أموكسيسيلين", "622910000001");
        var expiry = DateTime.Today.AddMonths(9).ToString("yyyy-MM-dd");

        var first = Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-A", expiry, 4, Money.FromDecimal(70m));
        var second = Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-A", expiry, 3, Money.FromDecimal(90m));

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        var batch = Assert.Single(batches);
        Assert.Equal(first.Items[0].BatchId, batch.Id);
        Assert.Equal(second.Items[0].BatchId, batch.Id);
        Assert.Equal(7, batch.QuantityRemaining);
        var average = Money.FromDecimal(4 * 70m + 3 * 90m) / 7;
        Assert.Equal(average, batch.UnitCostMinor);
        AssertStockMatchesLedger(fx);
        Assert.Equal(Money.FromDecimal(70m), first.Items[0].UnitCostMinor);
        Assert.Equal(Money.FromDecimal(90m), second.Items[0].UnitCostMinor);
        Assert.Equal(Money.FromDecimal(4 * 70m), first.TotalCostMinor);
        Assert.Equal(Money.FromDecimal(3 * 90m), second.TotalCostMinor);

        Assert.Equal(Money.FromDecimal(70m), MovementCost(fx, first.Id));
        Assert.Equal(Money.FromDecimal(90m), MovementCost(fx, second.Id));

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(240m),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = Money.FromDecimal(120m) }]
        });
        Assert.Equal(average, sale.Items.Single().UnitCostMinor);
        Assert.Equal(5, fx.Medicines.GetBatchesForMedicine(med.Id).Single().QuantityRemaining);
    }

    [Fact]
    public void MergedBatch_SoldOut_LeavesNoStockValue_AndTheRealProfit()
    {
        using var fx = new TestDatabaseFixture();
        var (med, expiry, supplier) = TwoPrices(fx, 10, 100, 10, 120);
        Assert.Equal(110, Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id)).UnitCostMinor);

        Sell(fx, med.Id, 20);
        Assert.Equal(0, Ledger(fx, AccountCodes.Inventory));
        Assert.Equal(2_200, Ledger(fx, AccountCodes.Cogs));
        var income = new AccountingReportRepository(fx.Factory).GetIncomeStatement(DateTime.Today, DateTime.Today);
        Assert.Equal(800, income.NetProfitMinor);
    }

    [Theory]
    [InlineData(10, 100, 5, 101)]
    [InlineData(1_000, 100, 1, 7)]
    [InlineData(3, 70, 4, 0)]
    public void MergedBatch_UnevenAverage_KeepsStockEqualToTheLedger(int firstQty, long firstCost, int secondQty, long secondCost)
    {
        using var fx = new TestDatabaseFixture();
        TwoPrices(fx, firstQty, firstCost, secondQty, secondCost);
        AssertStockMatchesLedger(fx);
    }

    [Theory]
    [InlineData("void")]
    [InlineData("return")]
    [InlineData("quick")]
    public void UnitsSoldBeforeTheMerge_ComeBackAtTheCostTheyLeftWith(string way)
    {
        using var fx = new TestDatabaseFixture();
        var (med, expiry, supplier) = TwoPrices(fx, 10, 100, 0, 0);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل" });
        var sale = Sell(fx, med.Id, 5, way == "void" ? customer.Id : null);
        Purchase(fx, fx.Admin.Id, supplier, med.Id, "LOT-M", expiry, 5, 120);
        Assert.Equal(110, Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id)).UnitCostMinor);

        if (way == "void")
            fx.Sales.VoidSale(sale.Id, "خطأ", fx.Admin.Id);
        else if (way == "return")
            fx.Sales.PostSaleReturn(new SaleReturnRequest
            {
                SaleId = sale.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "r", Reason = "مرتجع", RefundMethod = PaymentMethods.Cash,
                Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 5 }]
            });
        else
            fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
            {
                ActingUserId = fx.Admin.Id, ClientRequestId = "q", Reason = "مرتجع", RefundMethod = PaymentMethods.Cash,
                Lines = [new QuickSaleReturnMedicineRequest { MedicineId = med.Id, ResellableQuantity = 5 }]
            });
        // 15 units that cost 1,600: 106 each, and the 10 that no unit can carry is an expense.
        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id));
        Assert.Equal((15, 106L), (batch.QuantityRemaining, batch.UnitCostMinor));
        Assert.Equal(10, Ledger(fx, AccountCodes.Cogs));
        AssertStockMatchesLedger(fx);
    }

    [Fact]
    public void CountFinishedAfterAMerge_UsesTheCurrentCost()
    {
        using var fx = new TestDatabaseFixture();
        var (med, expiry, supplier) = TwoPrices(fx, 10, 100, 0, 0);
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        Purchase(fx, fx.Admin.Id, supplier, med.Id, "LOT-M", expiry, 10, 120);
        counts.ArmLine(session.Id, session.Lines[0].Id, fx.Admin.Id);
        Assert.True(counts.AcceptLineEdit(session.Id, session.Lines[0].Id, 18, null, fx.Admin.Id).Accepted);
        counts.Complete(session.Id, fx.Admin.Id);
        Assert.Equal(18 * 110, Ledger(fx, AccountCodes.Inventory));
        AssertStockMatchesLedger(fx);
    }

    [Fact]
    public void SupplierDiscount_LowersTheCost_AndBecomesProfitOnlyWhenSold()
    {
        using var fx = new TestDatabaseFixture();
        var purchase = Discounted(fx, 300, ("أ", 10, 60), ("ب", 4, 100));
        var costs = purchase.Items.Select(i => i.UnitCostMinor).ToList();
        Assert.Equal([42L, 70L], costs);
        Assert.Equal((700, 300), (purchase.TotalCostMinor, purchase.DiscountMinor));
        Assert.Equal(700, Ledger(fx, AccountCodes.Inventory));
        Assert.Equal(0, Profit(fx));
        AssertStockMatchesLedger(fx);

        Sell(fx, purchase.Items[0].MedicineId, 10);
        Assert.Equal(1_500 - 420, Profit(fx));
        // The next invoice still starts from the price on the supplier's invoice.
        Assert.Equal(60, fx.Medicines.GetById(purchase.Items[0].MedicineId)!.DefaultPurchasePriceMinor);
    }

    [Theory]
    [InlineData(301, 3)]
    [InlineData(1_000, 10)]
    public void SupplierDiscount_ReturnedWhole_LeavesNothingBehind(long discount, int quantity)
    {
        using var fx = new TestDatabaseFixture();
        var purchase = Discounted(fx, discount, ("أ", quantity, 1_000 / quantity), ("ب", 7, 0));
        AssertStockMatchesLedger(fx);
        fx.Purchases.CancelPurchase(purchase.Id, "خطأ", fx.Admin.Id);
        Assert.Equal(0, Ledger(fx, AccountCodes.Inventory));
        Assert.Equal(0, Profit(fx));
        AssertStockMatchesLedger(fx);
    }

    private static Purchase Discounted(TestDatabaseFixture fx, long discount, params (string Name, int Quantity, long Cost)[] lines)
    {
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الخصم" });
        var subtotal = lines.Sum(l => l.Quantity * l.Cost);
        return fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, DiscountMinor = Math.Min(discount, subtotal),
            Items = lines.Select((l, i) => new PurchaseCreateItemRequest
            {
                MedicineId = SaveMedicine(fx, "دواء " + l.Name, "62291000001" + i).Id, BatchNumber = "D" + i,
                ExpiryDate = DateTime.Today.AddMonths(9).ToString("yyyy-MM-dd"), Quantity = l.Quantity, UnitCostMinor = l.Cost
            }).ToList()
        });
    }

    private static long Profit(TestDatabaseFixture fx) =>
        new AccountingReportRepository(fx.Factory).GetIncomeStatement(DateTime.Today, DateTime.Today).NetProfitMinor;

    private static (Medicine Med, string Expiry, string SupplierId) TwoPrices(
        TestDatabaseFixture fx, int firstQty, long firstCost, int secondQty, long secondCost)
    {
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد السعرين" });
        var med = SaveMedicine(fx, "دواء بسعرين", "622910000009");
        var expiry = DateTime.Today.AddMonths(9).ToString("yyyy-MM-dd");
        Purchase(fx, fx.Admin.Id, supplier.Id, med.Id, "LOT-M", expiry, firstQty, firstCost);
        if (secondQty > 0)
            Purchase(fx, fx.Admin.Id, supplier.Id, med.Id, "LOT-M", expiry, secondQty, secondCost);
        return (med, expiry, supplier.Id);
    }

    private static Sale Sell(TestDatabaseFixture fx, string medicineId, int quantity, string? debtor = null) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = debtor,
            PaidAmountMinor = debtor is null ? quantity * 150 : 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = quantity, UnitPriceMinor = 150 }]
        });

    private static long Ledger(TestDatabaseFixture fx, string account)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, account);
    }

    private static void AssertStockMatchesLedger(TestDatabaseFixture fx) =>
        Assert.Equal(fx.Reports.GetInventoryValueMinor(), Ledger(fx, AccountCodes.Inventory));

    [Fact]
    public void Purchase_UsesNewCost_OnlyAfterTheBatchIsFullyDepleted()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الإعادة" });
        var med = SaveMedicine(fx, "باراسيتامول", "622910000002");
        var expiry = DateTime.Today.AddMonths(4).ToString("yyyy-MM-dd");

        Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-B", expiry, 2, Money.FromDecimal(50m));
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(160m),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = Money.FromDecimal(80m) }]
        });

        Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-B", expiry, 5, Money.FromDecimal(65m));
        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true));
        Assert.Equal(5, batch.QuantityRemaining);
        Assert.Equal(Money.FromDecimal(65m), batch.UnitCostMinor);
    }

    [Fact]
    public void DifferentBatchNumberOrExpiry_RemainsASeparateBatch()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الفصل" });
        var med = SaveMedicine(fx, "شراب", "622910000003");
        var early = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd");
        var later = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");

        Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-1", early, 2, Money.FromDecimal(10m));
        Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-2", early, 3, Money.FromDecimal(11m));
        Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-1", later, 4, Money.FromDecimal(12m));

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Equal(3, batches.Count);
        Assert.Equal(9, batches.Sum(b => b.QuantityRemaining));
    }

    [Fact]
    public async Task ConcurrentPurchases_CreateOneBatchAndAddQuantities()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد التزامن" });
        var med = SaveMedicine(fx, "كبسولات", "622910000004");
        var expiry = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd");

        var tasks = Enumerable.Range(0, 2).Select(i => Task.Run(() =>
            Purchase(fx, admin.Id, supplier.Id, med.Id, "LOT-RACE", expiry, 4, Money.FromDecimal(20m + i)))).ToArray();
        await Task.WhenAll(tasks);

        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true));
        Assert.Equal(8, batch.QuantityRemaining);
        Assert.Equal(Money.FromDecimal(20.5m), batch.UnitCostMinor);
    }

    [Fact]
    public void Migration3_AddsUniqueIndex_WithoutChangingExistingInventory()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_batch_idx_{Guid.NewGuid():N}.db");
        try
        {
            var factory = new SqliteConnectionFactory(dbPath);
            CreateVersion2Database(factory, duplicateBatches: false);
            new DatabaseInitializer(factory).Initialize();

            using var conn = factory.OpenConnection();
            using (var version = conn.CreateCommand())
            {
                version.CommandText = "SELECT Name FROM SchemaMigrations WHERE Version = 3;";
                Assert.Equal("UniqueMedicineBatchIdentity", version.ExecuteScalar()?.ToString());
            }

            using (var index = conn.CreateCommand())
            {
                index.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = 'UX_MedicineBatches_Identity';";
                var sql = index.ExecuteScalar()?.ToString() ?? "";
                Assert.Contains("MedicineId", sql, StringComparison.Ordinal);
                Assert.Contains("BatchNumber", sql, StringComparison.Ordinal);
                Assert.Contains("ExpiryDate", sql, StringComparison.Ordinal);
                Assert.Contains("UNIQUE", sql, StringComparison.OrdinalIgnoreCase);
            }

            using (var batch = conn.CreateCommand())
            {
                batch.CommandText = "SELECT QuantityRemaining, UnitCostMinor FROM MedicineBatches WHERE Id = 'batch-1';";
                using var reader = batch.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(9, reader.GetInt32(0));
                Assert.Equal(1400, reader.GetInt64(1));
            }

            using (var links = conn.CreateCommand())
            {
                links.CommandText = """
                    SELECT
                        (SELECT COUNT(*) FROM PurchaseItems WHERE BatchId = 'batch-1'),
                        (SELECT COUNT(*) FROM StockMovements WHERE BatchId = 'batch-1');
                    """;
                using var reader = links.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(1, reader.GetInt32(0));
                Assert.Equal(1, reader.GetInt32(1));
            }

            using var duplicate = conn.CreateCommand();
            duplicate.CommandText = """
                INSERT INTO MedicineBatches (
                    Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                    UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                VALUES (
                    'batch-copy', 'med-1', 'LOT-1', '2027-05-01', 1,
                    999, 1, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
                """;
            Assert.Throws<SqliteException>(() => duplicate.ExecuteNonQuery());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(dbPath);
            TryDelete(dbPath + "-wal");
            TryDelete(dbPath + "-shm");
        }
    }

    [Fact]
    public void Migration3_RefusesIndex_WhenDuplicatesExist_AndLeavesRowsUntouched()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_batch_dups_{Guid.NewGuid():N}.db");
        try
        {
            var factory = new SqliteConnectionFactory(dbPath);
            CreateVersion2Database(factory, duplicateBatches: true);

            var error = Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(factory).Initialize());
            Assert.Contains("مكررة", error.Message);

            using var conn = factory.OpenConnection();
            using (var version = conn.CreateCommand())
            {
                version.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM SchemaMigrations;";
                Assert.Equal(2, Convert.ToInt32(version.ExecuteScalar()));
            }

            using (var index = conn.CreateCommand())
            {
                index.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'UX_MedicineBatches_Identity';";
                Assert.Equal(0, Convert.ToInt32(index.ExecuteScalar()));
            }

            using var rows = conn.CreateCommand();
            rows.CommandText = """
                SELECT Id, QuantityRemaining, UnitCostMinor
                FROM MedicineBatches
                ORDER BY Id;
                """;
            using var reader = rows.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("batch-1", reader.GetString(0));
            Assert.Equal(9, reader.GetInt32(1));
            Assert.Equal(1400, reader.GetInt64(2));
            Assert.True(reader.Read());
            Assert.Equal("batch-dup", reader.GetString(0));
            Assert.Equal(2, reader.GetInt32(1));
            Assert.Equal(1800, reader.GetInt64(2));
            Assert.False(reader.Read());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(dbPath);
            TryDelete(dbPath + "-wal");
            TryDelete(dbPath + "-shm");
        }
    }

    private static long MovementCost(TestDatabaseFixture fx, string purchaseId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT UnitCostMinor FROM StockMovements WHERE ReferenceId = @Id AND MovementType = 'PurchaseIn';";
        cmd.Parameters.AddWithValue("@Id", purchaseId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static Medicine SaveMedicine(TestDatabaseFixture fx, string name, string barcode) =>
        fx.SaveMedicine(new Medicine
        {
            ArabicName = name,
            Barcode = barcode,
            DefaultPurchasePriceMinor = Money.FromDecimal(10m),
            SalePriceMinor = Money.FromDecimal(20m)
        });

    private static Purchase Purchase(
        TestDatabaseFixture fx,
        string userId,
        string supplierId,
        string medicineId,
        string batchNumber,
        string expiry,
        int quantity,
        long unitCost) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId,
            RecordedByUserId = userId,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicineId,
                    BatchNumber = batchNumber,
                    ExpiryDate = expiry,
                    Quantity = quantity,
                    UnitCostMinor = unitCost
                }
            ]
        });

    private static void CreateVersion2Database(SqliteConnectionFactory factory, bool duplicateBatches)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var duplicateSql = duplicateBatches
            ? """
              ,('batch-dup', 'med-1', 'LOT-1', '2027-05-01', 2, 1800, 1, '2026-01-03T00:00:00.000Z', '2026-01-03T00:00:00.000Z')
              """
            : "";
        cmd.CommandText = $"""
            CREATE TABLE SchemaMigrations (
                Version INTEGER PRIMARY KEY,
                Name TEXT NOT NULL,
                AppliedAtUtc TEXT NOT NULL
            );
            INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES
                (1, 'InitialCloudReadySchema', '2026-01-01T00:00:00.000Z'),
                (2, 'MedicineBatchNonNegativeQuantity', '2026-01-01T00:00:00.000Z');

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
                QuantityRemaining INTEGER NOT NULL DEFAULT 0 CHECK (QuantityRemaining >= 0),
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
                ('batch-1', 'med-1', 'LOT-1', '2027-05-01', 9, 1400, 2, '2026-01-01T00:00:00.000Z', '2026-01-02T00:00:00.000Z')
                {duplicateSql};
            CREATE INDEX IX_MedicineBatches_FEFO ON MedicineBatches(MedicineId, ExpiryDate, QuantityRemaining);
            CREATE INDEX IX_MedicineBatches_Expiry ON MedicineBatches(ExpiryDate, QuantityRemaining);

            CREATE TABLE PurchaseItems (
                Id TEXT PRIMARY KEY,
                PurchaseId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NOT NULL,
                BatchNumber TEXT NOT NULL,
                ExpiryDate TEXT NOT NULL,
                Quantity INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL,
                LineTotalMinor INTEGER NOT NULL
            );
            INSERT INTO PurchaseItems (
                Id, PurchaseId, MedicineId, BatchId, BatchNumber, ExpiryDate,
                Quantity, UnitCostMinor, LineTotalMinor)
            VALUES ('pi-1', 'pur-1', 'med-1', 'batch-1', 'LOT-1', '2027-05-01', 9, 1400, 12600);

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
                OccurredAtUtc TEXT NOT NULL
            );
            INSERT INTO StockMovements (
                Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, OccurredAtUtc)
            VALUES (
                'mov-1', 'ph-1', 'dev-1', 'med-1', 'batch-1', 'PurchaseIn',
                9, 1400, 'Purchase', 'pur-1', '2026-01-01T00:00:00.000Z');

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
