using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

/// <summary>Pack prices that do not divide by the pack factor (1000 for 3 حبة) must not shrink invoice totals.</summary>
public sealed class PriceRoundingTests
{
    [Fact]
    public void LineTotal_IsEnteredPriceTimesEnteredQuantity()
    {
        Assert.Equal(1000, PackagingUnitRules.LineTotal(1000, 1));
        Assert.Equal(3000, PackagingUnitRules.LineTotal(1000, 3));
        Assert.Equal(0, PackagingUnitRules.LineTotal(1000, 0));
        // The old per-حبة path loses the remainder.
        Assert.Equal(999, PackagingUnitRules.ToBaseUnitPrice(1000, 3) * 3);
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.LineTotal(-1, 1));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.LineTotal(1, -1));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.LineTotal(long.MaxValue, 2));
    }

    [Fact]
    public void LineTotalShare_SplitsOverSlices_WithoutLosingTheRemainder()
    {
        // 1 pack of 3 @ 1000 taken as 1 + 2 from two batches.
        var first = PackagingUnitRules.LineTotalShare(1000, takenBefore: 0, take: 1, baseQty: 3);
        var second = PackagingUnitRules.LineTotalShare(1000, takenBefore: 1, take: 2, baseQty: 3);
        Assert.Equal(333, first);
        Assert.Equal(667, second);
        Assert.Equal(1000, first + second);

        // Any split of an odd total adds up exactly.
        int[] slices = [4, 1, 6, 2];
        long sum = 0;
        var taken = 0;
        foreach (var take in slices)
        {
            sum += PackagingUnitRules.LineTotalShare(10_001, taken, take, 13);
            taken += take;
        }
        Assert.Equal(10_001, sum);

        // Divisible prices keep the per-حبة amount per slice.
        Assert.Equal(500, PackagingUnitRules.LineTotalShare(2000, 10, 5, 20));

        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.LineTotalShare(1000, 2, 2, 3));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.LineTotalShare(1000, 0, 1, 0));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.LineTotalShare(-1, 0, 1, 3));
    }

    [Fact]
    public void PurchaseSubtotal_KeepsFullValue_AndReportsTheStockRounding()
    {
        Assert.Equal(2000, PurchaseReceivingRules.ComputeSubtotal([(2, 1000L, 3)]));
        Assert.Equal(2, PurchaseReceivingRules.CostRounding([(2, 1000L, 3)]));
        // Mixed lines: divisible lines add no rounding.
        Assert.Equal(2000 + 1500 + 700, PurchaseReceivingRules.ComputeSubtotal([(2, 1000L, 3), (3, 500L, 10), (7, 100L, 1)]));
        Assert.Equal(2, PurchaseReceivingRules.CostRounding([(2, 1000L, 3), (3, 500L, 10), (7, 100L, 1)]));
        Assert.Equal(0, PurchaseReceivingRules.CostRounding([(3, 500L, 10)]));
    }

    [Fact]
    public void PurchaseJournal_BooksTheRoundingToCostOfGoods_AndStaysBalanced()
    {
        var lines = PostingRules.Purchase(2000, 0, 2000, "s1", costRoundingMinor: 2);
        Assert.Equal(lines.Sum(l => l.DebitMinor), lines.Sum(l => l.CreditMinor));
        Assert.Equal(1998, lines.Single(l => l.AccountCode == AccountCodes.Inventory).DebitMinor);
        Assert.Equal(2, lines.Single(l => l.AccountCode == AccountCodes.Cogs).DebitMinor);
        Assert.Equal(2000, lines.Single(l => l.AccountCode == AccountCodes.Payables).CreditMinor);

        // No rounding: no cost-of-goods line.
        Assert.DoesNotContain(PostingRules.Purchase(2000, 0, 2000, "s1"), l => l.AccountCode == AccountCodes.Cogs);
        Assert.ThrowsAny<ArgumentException>(() => PostingRules.Purchase(2000, 0, 2000, "s1", costRoundingMinor: -1));
    }

    [Fact]
    public void PurchaseReceive_PackPriceNotDivisible_InvoiceKeepsFullTotal_InventoryMatchesBatches()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "تقريب مشتريات", SalePriceMinor = 500 });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد التقريب" });

        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaymentMode = PurchasePaymentMode.SupplierDebt,
            PaymentMethod = PaymentMethods.Cash,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "R1",
                    ExpiryDate = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
                    Quantity = 2,
                    UnitCostMinor = 1000,
                    PackagingUnitNameAr = PackagingUnitNames.Pack,
                    PackagingFactor = 3
                }
            ]
        });

        Assert.Equal(2000, purchase.TotalCostMinor);
        Assert.Equal(2000, purchase.RemainingMinor);
        var item = Assert.Single(purchase.Items);
        Assert.Equal(2000, item.LineTotalMinor);
        Assert.Equal(6, item.Quantity);
        Assert.Equal(333, item.UnitCostMinor);
        Assert.Equal(2000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        using var conn = fx.Factory.OpenConnection();
        var stockValue = Scalar(conn, "SELECT SUM(QuantityRemaining * UnitCostMinor) FROM MedicineBatches WHERE MedicineId = @Id;", med.Id);
        Assert.Equal(1998, stockValue);
        Assert.Equal(stockValue, LedgerWriter.AccountBalance(conn, null, AccountCodes.Inventory));
        Assert.Equal(2, LedgerWriter.AccountBalance(conn, null, AccountCodes.Cogs));
        Assert.Equal(-2000, LedgerWriter.AccountBalance(conn, null, AccountCodes.Payables));
        AssertBalancedJournal(conn);
    }

    [Fact]
    public void Sale_PackPriceNotDivisible_AcrossTwoBatches_ChargesTheFullPrice()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "تقريب بيع", SalePriceMinor = 333 });
        new MedicineUnitRepository(fx.Factory, fx.UnitOfWork).ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 3)], fx.Admin.Id);
        // One حبة in the nearer batch forces the pack to split 1 + 2 across batches.
        fx.AdjustBatch(med.Id, "NEAR", DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd"),
            quantityDelta: 1, unitCostMinor: 100, movementType: StockMovementTypes.PurchaseIn, notes: "seed");
        fx.AdjustBatch(med.Id, "FAR", DateTime.Today.AddMonths(9).ToString("yyyy-MM-dd"),
            quantityDelta: 10, unitCostMinor: 100, movementType: StockMovementTypes.PurchaseIn, notes: "seed");

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 2000,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new SaleCheckoutItemRequest
                {
                    MedicineId = med.Id,
                    Quantity = 2,
                    PackagingUnitNameAr = PackagingUnitNames.Pack,
                    PackagingFactor = 3,
                    UnitPriceMinor = 1000
                }
            ]
        });

        Assert.Equal(2000, sale.SubtotalMinor);
        Assert.Equal(2000, sale.NetTotalMinor);
        Assert.Equal(2000, sale.Items.Sum(i => i.LineTotalMinor));
        Assert.Equal(6, sale.Items.Sum(i => i.Quantity));
        Assert.Equal(2, sale.Items.Count);
        Assert.Equal(0, sale.ChangeAmountMinor);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(2000, Scalar(conn, "SELECT SUM(LineTotalMinor) FROM SaleItems WHERE SaleId = @Id;", sale.Id));
        AssertBalancedJournal(conn);
    }

    [Fact]
    public void Sale_DivisiblePackPrice_IsUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "بيع قابل للقسمة", SalePriceMinor = 100 });
        fx.AdjustBatch(med.Id, "L1", DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
            quantityDelta: 30, unitCostMinor: 50, movementType: StockMovementTypes.PurchaseIn, notes: "seed");

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 2000,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new SaleCheckoutItemRequest
                {
                    MedicineId = med.Id,
                    Quantity = 2,
                    PackagingUnitNameAr = PackagingUnitNames.Pack,
                    PackagingFactor = 10,
                    UnitPriceMinor = 1000
                }
            ]
        });

        var line = Assert.Single(sale.Items);
        Assert.Equal(100, line.UnitPriceMinor);
        Assert.Equal(2000, line.LineTotalMinor);
        Assert.Equal(2000, sale.NetTotalMinor);
    }

    private static void AssertBalancedJournal(SqliteConnection conn) =>
        Assert.Equal(0L, Scalar(conn, """
            SELECT COUNT(*) FROM (
                SELECT JournalEntryId FROM JournalLines
                GROUP BY JournalEntryId
                HAVING SUM(DebitMinor) <> SUM(CreditMinor))
            """));

    private static long Scalar(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
