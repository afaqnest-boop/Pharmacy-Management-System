using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Xunit;

namespace Pharmacy.Tests;

public sealed class SalesPurchasesAndReportsTests
{
    [Fact]
    public void PurchaseAndSale_UsesFefoBatchDeduction_SnapshotsUnitCost_AndEnqueuesOutbox()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;

        var supplier = fx.SaveSupplier(new Supplier { Name = "شركة الدواء المتحدة", Phone = "0100000000" });
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "أوجمنتين 1 جم",
            ScientificName = "Amoxicillin / Clavulanic Acid",
            Barcode = "622300112233",
            DefaultPurchasePriceMinor = Money.FromDecimal(80m),
            SalePriceMinor = Money.FromDecimal(120m),
            ReorderLevel = 5
        });

        // Batch 1 (earlier expiry, cost 70.00, qty 3)
        // Batch 2 (later expiry, cost 90.00, qty 5)
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "EXP-EARLY",
                    ExpiryDate = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd"),
                    Quantity = 3,
                    UnitCostMinor = Money.FromDecimal(70m)
                },
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "EXP-LATE",
                    ExpiryDate = DateTime.Today.AddMonths(18).ToString("yyyy-MM-dd"),
                    Quantity = 5,
                    UnitCostMinor = Money.FromDecimal(90m)
                }
            ]
        });

        Assert.StartsWith("PUR-D01-", purchase.InvoiceNumber);
        Assert.Equal(Money.FromDecimal(3 * 70m + 5 * 90m), purchase.TotalCostMinor);

        // Sell 5 units -> must take all 3 from EXP-EARLY (cost 70) and 2 from EXP-LATE (cost 90)
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CustomerName = "أحمد علي",
            CashierUserId = admin.Id,
            DiscountMinor = Money.FromDecimal(20m),
            DiscountReason = "عرض ترويجي",
            PaidAmountMinor = Money.FromDecimal(600m),
            Items =
            [
                new SaleCheckoutItemRequest
                {
                    MedicineId = med.Id,
                    Quantity = 5,
                    UnitPriceMinor = Money.FromDecimal(120m)
                }
            ]
        });

        Assert.StartsWith("INV-D01-", sale.InvoiceNumber);
        Assert.Equal(Money.FromDecimal(600m), sale.SubtotalMinor);
        Assert.Equal(Money.FromDecimal(580m), sale.NetTotalMinor);
        Assert.Equal(Money.FromDecimal(20m), sale.ChangeAmountMinor);
        Assert.Equal("عرض ترويجي", sale.DiscountReason);
        Assert.Equal("عرض ترويجي", fx.Sales.GetById(sale.Id)?.DiscountReason);
        Assert.Equal(2, sale.Items.Count);
        Assert.Equal(3, sale.Items[0].Quantity);
        Assert.Equal(Money.FromDecimal(70m), sale.Items[0].UnitCostMinor);
        Assert.Equal(2, sale.Items[1].Quantity);
        Assert.Equal(Money.FromDecimal(90m), sale.Items[1].UnitCostMinor);

        // Remaining stock should be 3 (all from EXP-LATE)
        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: false);
        Assert.Single(batches);
        Assert.Equal("EXP-LATE", batches[0].BatchNumber);
        Assert.Equal(3, batches[0].QuantityRemaining);

        // Supplier + Medicine + MedicinePackaging + Purchase + Sale, plus one journal per posted source.
        var (pending, dead, _) = fx.SyncRepo.GetOutboxCounts();
        Assert.Equal(8, pending);
        Assert.Equal(0, dead);

        // Insufficient stock must reject and rollback cleanly
        Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 12000L * 500,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 500, UnitPriceMinor = 12000 }]
            }));

        Assert.Equal(8, fx.SyncRepo.GetOutboxCounts().PendingCount);
    }

    [Fact]
    public void FlexibleDateRangeReports_CalculateSalesPurchasesProfitAndAlertsAccurately()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;

        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "بانادول إكسترا",
            Barcode = "622111222333",
            DefaultPurchasePriceMinor = Money.FromDecimal(30m),
            SalePriceMinor = Money.FromDecimal(50m),
            ReorderLevel = 10
        });

        var day1 = DateTime.Today.AddDays(-5);
        var day2 = DateTime.Today;

        // Purchase 10 units on day1 (cost 300)
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد التقارير" });
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            PurchaseDateUtcOverride = day1.AddHours(10).ToUniversalTime(),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "B1",
                    ExpiryDate = DateTime.Today.AddDays(40).ToString("yyyy-MM-dd"),
                    Quantity = 10,
                    UnitCostMinor = Money.FromDecimal(30m)
                }
            ]
        });

        // Sale 2 units on day1 (revenue 100, cost 60, profit 40)
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(100m),
            SaleDateUtcOverride = day1.AddHours(14).ToUniversalTime(),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = Money.FromDecimal(50m) }]
        });

        // Sale 4 units on day2 (revenue 200, cost 120, profit 80)
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(200m),
            SaleDateUtcOverride = day2.AddHours(11).ToUniversalTime(),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 4, UnitPriceMinor = Money.FromDecimal(50m) }]
        });

        // Report for day2 only
        var todaySummary = fx.Reports.GetFinancialSummary(day2, day2);
        Assert.Equal(Money.FromDecimal(200m), todaySummary.TotalSalesMinor);
        Assert.Equal(0, todaySummary.TotalPurchasesMinor);
        Assert.Equal(Money.FromDecimal(80m), todaySummary.GrossProfitMinor);

        // Report for full range [day1..day2]
        var fullSummary = fx.Reports.GetFinancialSummary(day1, day2);
        Assert.Equal(Money.FromDecimal(300m), fullSummary.TotalSalesMinor);
        Assert.Equal(Money.FromDecimal(300m), fullSummary.TotalPurchasesMinor);
        Assert.Equal(Money.FromDecimal(180m), fullSummary.CostOfGoodsSoldMinor);
        Assert.Equal(Money.FromDecimal(120m), fullSummary.GrossProfitMinor);
        Assert.Equal(2, fullSummary.SalesInvoiceCount);
        Assert.Equal(1, fullSummary.PurchaseInvoiceCount);
        Assert.Single(fullSummary.TopMedicines);
        Assert.Equal(6, fullSummary.TopMedicines[0].TotalQuantitySold);

        // Alerts: remaining stock is 4 <= ReorderLevel 10, and expires in 40 days <= 90 days
        Assert.Single(fx.Reports.GetLowStockAlerts());
        Assert.Single(fx.Reports.GetExpiryAlerts(90));
    }

    [Fact]
    public void VoidSale_RestoresStockAndExcludesFromCompletedSalesReport()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;

        var med = fx.SaveMedicine(new Medicine { ArabicName = "فيتامين سي", SalePriceMinor = 4000 });
        fx.AdjustBatch(med.Id, "V1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 2000, StockMovementTypes.Adjustment);

        var customer = fx.SaveCustomer(new Customer { Name = "عميل إلغاء" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 3, UnitPriceMinor = 4000 }]
        });

        Assert.Equal(0, sale.PaidAmountMinor);
        Assert.Equal(7, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(12000, fx.Customers.GetById(customer.Id)!.BalanceMinor);

        fx.Sales.VoidSale(sale.Id, "إلغاء بطلب العميل", admin.Id);

        Assert.Equal(10, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        var report = fx.Reports.GetSalesReport(DateTime.Today, DateTime.Today, includeVoided: false);
        Assert.Equal(0, report.InvoiceCount);
        Assert.Equal(0, report.TotalSalesMinor);
        var financial = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(0, financial.TotalSalesMinor);
        Assert.Empty(financial.TopMedicines);
    }
}
