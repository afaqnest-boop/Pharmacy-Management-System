using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

/// <summary>Migration 31 (PackagingBreakdown note) and mixed-quantity purchase lines.</summary>
public sealed class PackagingBreakdownTests
{
    // ── Migration 31 ─────────────────────────────────────────────────────────

    [Fact]
    public void Migration31_AddsNullableColumn_ToTheThreeItemTables_AndIsIdempotent()
    {
        using var fx = new TestDatabaseFixture();
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 31;"));
        foreach (var table in DatabaseInitializer.PackagingBreakdownTables)
        {
            Assert.Equal(1L, Scalar(conn, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'PackagingBreakdown';"));
            Assert.Equal(0L, Scalar(conn, $"SELECT \"notnull\" FROM pragma_table_info('{table}') WHERE name = 'PackagingBreakdown';"));
            Assert.Equal("TEXT", ScalarText(conn, $"SELECT type FROM pragma_table_info('{table}') WHERE name = 'PackagingBreakdown';"));
        }
    }

    [Fact]
    public void Migration31_OnADatabaseWithoutTheColumn_KeepsRowsAndLeavesThemNull()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = SeedCarton(fx);
        fx.Purchases.CreatePurchase(Request(fx, supplier.Id, Plain(med.Id, quantity: 2, cost: 1000, unit: PackagingUnitNames.Carton, factor: 100)));

        // Back to the version-30 shape: no PackagingBreakdown anywhere.
        using (var conn = fx.Factory.OpenConnection())
        {
            foreach (var table in DatabaseInitializer.PackagingBreakdownTables)
                Exec(conn, $"ALTER TABLE {table} DROP COLUMN PackagingBreakdown;");
            Exec(conn, "DELETE FROM SchemaMigrations WHERE Version >= 31;");
            Assert.Equal(30L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
        }

        long itemsBefore, purchasesBefore, batchesBefore;
        using (var conn = fx.Factory.OpenConnection())
        {
            itemsBefore = Scalar(conn, "SELECT COUNT(*) FROM PurchaseItems;");
            purchasesBefore = Scalar(conn, "SELECT COUNT(*) FROM Purchases;");
            batchesBefore = Scalar(conn, "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches;");
        }

        fx.Initializer.Initialize();

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(32L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(itemsBefore, Scalar(after, "SELECT COUNT(*) FROM PurchaseItems;"));
        Assert.Equal(purchasesBefore, Scalar(after, "SELECT COUNT(*) FROM Purchases;"));
        Assert.Equal(batchesBefore, Scalar(after, "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches;"));
        Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM PurchaseItems WHERE PackagingBreakdown IS NOT NULL;"));
        foreach (var table in DatabaseInitializer.PackagingBreakdownTables)
            Assert.Equal(1L, Scalar(after, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'PackagingBreakdown';"));
    }

    // ── Rules ───────────────────────────────────────────────────────────────

    [Fact]
    public void ProratedLineTotal_RoundsHalfUp_AndNeverDropsBelowTheStockValue()
    {
        Assert.Equal(2300, PackagingUnitRules.ProratedLineTotal(1000, 100, 230));
        Assert.Equal(1333, PackagingUnitRules.ProratedLineTotal(1000, 3, 4));   // 1333.33
        Assert.Equal(1667, PackagingUnitRules.ProratedLineTotal(1000, 3, 5));   // 1666.67
        Assert.Equal(3, PackagingUnitRules.ProratedLineTotal(5, 2, 1));         // 2.5 → 3
        Assert.Equal(0, PackagingUnitRules.ProratedLineTotal(1000, 3, 0));
        for (var qty = 0; qty < 50; qty++)
            Assert.True(PackagingUnitRules.ProratedLineTotal(1000, 7, qty) >= PackagingUnitRules.ToBaseUnitPrice(1000, 7) * qty);
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.ProratedLineTotal(-1, 3, 1));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.ProratedLineTotal(1, 0, 1));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.ProratedLineTotal(1, 3, -1));
    }

    [Fact]
    public void BreakdownJson_IsCompact_RoundTrips_AndMustMatchTheQuantity()
    {
        PackagingBreakdownPart[] parts = [new("كرتون", 100, 2), new("باكت", 10, 3), new("حبة", 1, 0)];
        var json = PackagingUnitRules.BreakdownToJson(parts);
        Assert.Equal("""[{"u":"كرتون","f":100,"q":2},{"u":"باكت","f":10,"q":3}]""", json);
        Assert.Equal([new PackagingBreakdownPart("كرتون", 100, 2), new PackagingBreakdownPart("باكت", 10, 3)],
            PackagingUnitRules.ValidateBreakdown(json!, 230));
        Assert.Null(PackagingUnitRules.BreakdownToJson([new("حبة", 1, 0)]));

        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.ValidateBreakdown(json!, 231));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.BreakdownFromJson("not json"));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.BreakdownFromJson("[]"));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.BreakdownFromJson("""[{"u":"","f":1,"q":1}]"""));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.BreakdownFromJson("""[{"u":"كرتون","f":0,"q":1}]"""));
    }

    [Fact]
    public void MixedLine_SubtotalAndRounding_UseThePricedUnit()
    {
        var divisible = Mixed("m", baseQty: 230, cost: 1000, priceFactor: 100, null);
        Assert.Equal(2300, PurchaseReceivingRules.ComputeSubtotal([divisible]));
        Assert.Equal(0, PurchaseReceivingRules.CostRounding([divisible]));
        Assert.Equal(10, PurchaseReceivingRules.BaseCostOf(divisible));

        var odd = Mixed("m", baseQty: 4, cost: 1000, priceFactor: 3, null);
        Assert.Equal(1333, PurchaseReceivingRules.ComputeSubtotal([odd]));
        Assert.Equal(1333 - 333 * 4, PurchaseReceivingRules.CostRounding([odd]));

        // Plain lines are unchanged: entered cost × entered quantity.
        var plain = Plain("m", quantity: 2, cost: 1000, unit: PackagingUnitNames.Carton, factor: 3);
        Assert.Equal(2000, PurchaseReceivingRules.ComputeSubtotal([plain]));
        Assert.Equal(2, PurchaseReceivingRules.CostRounding([plain]));
    }

    // ── Receive ─────────────────────────────────────────────────────────────

    [Fact]
    public void ReceiveMixedLine_StocksBaseUnits_KeepsTotals_AndStoresTheNote()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = SeedCarton(fx);
        var note = PackagingUnitRules.BreakdownToJson([new("كرتون", 100, 2), new("باكت", 10, 3)]);

        var purchase = fx.Purchases.CreatePurchase(Request(fx, supplier.Id,
            Mixed(med.Id, baseQty: 230, cost: 1000, priceFactor: 100, note),
            Plain(med.Id, quantity: 1, cost: 1000, unit: PackagingUnitNames.Carton, factor: 100, batch: "P2")));

        Assert.Equal(2300 + 1000, purchase.TotalCostMinor);
        var mixed = purchase.Items[0];
        Assert.Equal(230, mixed.Quantity);
        Assert.Equal(10, mixed.UnitCostMinor);
        Assert.Equal(2300, mixed.LineTotalMinor);
        Assert.Equal(1, mixed.PackagingFactor);
        Assert.Equal(note, mixed.PackagingBreakdown);
        Assert.Null(purchase.Items[1].PackagingBreakdown);
        Assert.Equal(330, fx.Medicines.GetById(med.Id)!.TotalQuantity);

        var reloaded = fx.Purchases.GetById(purchase.Id)!;
        Assert.Equal(note, reloaded.Items[0].PackagingBreakdown);
        Assert.Null(reloaded.Items[1].PackagingBreakdown);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(note, ScalarText(conn, $"SELECT PackagingBreakdown FROM PurchaseItems WHERE Id = '{mixed.Id}';"));
        Assert.Equal(3300, LedgerWriter.AccountBalance(conn, null, AccountCodes.Inventory));
        AssertBalancedJournal(conn);
    }

    [Fact]
    public void ReceiveMixedLine_PriceNotDivisible_BooksTheUsualRoundingDifference()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "مركب غير قابل للقسمة", SalePriceMinor = 400 });
        new MedicineUnitRepository(fx.Factory, fx.UnitOfWork).ReplaceForMedicine(med.Id, [(PackagingUnitNames.Carton, 3)], fx.Admin.Id);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد مركب" });
        var note = PackagingUnitRules.BreakdownToJson([new("كرتون", 3, 1), new("حبة", 1, 1)]);

        var purchase = fx.Purchases.CreatePurchase(Request(fx, supplier.Id, Mixed(med.Id, baseQty: 4, cost: 1000, priceFactor: 3, note)));

        Assert.Equal(1333, purchase.TotalCostMinor);
        Assert.Equal(333, purchase.Items[0].UnitCostMinor);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1332, LedgerWriter.AccountBalance(conn, null, AccountCodes.Inventory));
        Assert.Equal(1, LedgerWriter.AccountBalance(conn, null, AccountCodes.Cogs));
        Assert.Equal(-1333, LedgerWriter.AccountBalance(conn, null, AccountCodes.Payables));
        AssertBalancedJournal(conn);
    }

    [Fact]
    public void ReceiveMixedLine_PackOnlyMedicine_UsesThePackAsBase()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "بالباكت فقط", SalePriceMinor = 500 });
        new MedicineUnitRepository(fx.Factory, fx.UnitOfWork)
            .ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 1), (PackagingUnitNames.Carton, 10)], fx.Admin.Id);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الباكت" });
        var note = PackagingUnitRules.BreakdownToJson([new("كرتون", 10, 2), new("باكت", 1, 3)]);

        var purchase = fx.Purchases.CreatePurchase(Request(fx, supplier.Id,
            Mixed(med.Id, baseQty: 23, cost: 5000, priceFactor: 10, note, unit: PackagingUnitNames.Pack)));

        Assert.Equal(23, purchase.Items[0].Quantity);
        Assert.Equal(11_500, purchase.TotalCostMinor);
        Assert.Equal(PackagingUnitNames.Pack, purchase.Items[0].PackagingUnitNameAr);
        Assert.Equal(23, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void ReceiveMixedLine_NoteThatDoesNotMatch_IsRejected_AndSavesNothing()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = SeedCarton(fx);
        var wrong = PackagingUnitRules.BreakdownToJson([new("كرتون", 100, 2)]);

        Assert.ThrowsAny<ArgumentException>(() =>
            fx.Purchases.CreatePurchase(Request(fx, supplier.Id, Mixed(med.Id, baseQty: 230, cost: 1000, priceFactor: 100, wrong))));

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM Purchases;"));
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM PurchaseItems;"));
        Assert.Equal(0, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static (Medicine Med, Supplier Supplier) SeedCarton(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء مركب", SalePriceMinor = 20 });
        new MedicineUnitRepository(fx.Factory, fx.UnitOfWork)
            .ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 10), (PackagingUnitNames.Carton, 100)], fx.Admin.Id);
        return (med, fx.SaveSupplier(new Supplier { Name = "مورد مركب" }));
    }

    private static PurchaseCreateRequest Request(TestDatabaseFixture fx, string supplierId, params PurchaseCreateItemRequest[] items) => new()
    {
        SupplierId = supplierId,
        RecordedByUserId = fx.Admin.Id,
        PaymentMode = PurchasePaymentMode.SupplierDebt,
        PaymentMethod = PaymentMethods.Cash,
        Items = [.. items]
    };

    private static PurchaseCreateItemRequest Plain(string medicineId, int quantity, long cost, string unit, int factor, string batch = "P1") => new()
    {
        MedicineId = medicineId,
        BatchNumber = batch,
        ExpiryDate = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
        Quantity = quantity,
        UnitCostMinor = cost,
        PackagingUnitNameAr = unit,
        PackagingFactor = factor
    };

    private static PurchaseCreateItemRequest Mixed(string medicineId, int baseQty, long cost, int priceFactor, string? note,
        string unit = PackagingUnitNames.Base) => new()
    {
        MedicineId = medicineId,
        BatchNumber = "M1",
        ExpiryDate = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
        Quantity = baseQty,
        UnitCostMinor = cost,
        PackagingUnitNameAr = unit,
        PackagingFactor = 1,
        PriceUnitFactor = priceFactor,
        PackagingBreakdown = note
    };

    private static void AssertBalancedJournal(SqliteConnection conn) =>
        Assert.Equal(0L, Scalar(conn, """
            SELECT COUNT(*) FROM (
                SELECT JournalEntryId FROM JournalLines
                GROUP BY JournalEntryId
                HAVING SUM(DebitMinor) <> SUM(CreditMinor))
            """));

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string? ScalarText(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }
}
