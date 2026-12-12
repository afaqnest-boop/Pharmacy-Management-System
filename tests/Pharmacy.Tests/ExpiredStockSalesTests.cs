using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Xunit;

namespace Pharmacy.Tests;

public sealed class ExpiredStockSalesTests
{
    [Fact]
    public void CompleteSale_SkipsExpiredBatches_AndKeepsFefoAmongValidStock()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var med = SaveMedicine(fx, "أموكسيسيلين", "622555000111");

        var yesterday = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var later = DateTime.Today.AddMonths(4).ToString("yyyy-MM-dd");

        var expired = fx.Medicines.AddOrAdjustBatch(med.Id, "EXPIRED", yesterday, 8, Money.FromDecimal(10m), StockMovementTypes.Adjustment);
        var dueToday = fx.Medicines.AddOrAdjustBatch(med.Id, "TODAY", today, 2, Money.FromDecimal(40m), StockMovementTypes.Adjustment);
        var laterBatch = fx.Medicines.AddOrAdjustBatch(med.Id, "LATER", later, 5, Money.FromDecimal(70m), StockMovementTypes.Adjustment);

        var byBarcode = fx.Medicines.FindByBarcode(med.Barcode!);
        var bySearch = fx.Medicines.Search(med.Barcode).Single();
        Assert.Equal(7, byBarcode!.TotalQuantity);
        Assert.Equal(7, bySearch.TotalQuantity);

        var pendingBefore = fx.SyncRepo.GetOutboxCounts().PendingCount;

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(300m),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 4, UnitPriceMinor = Money.FromDecimal(50m) }]
        });

        Assert.Equal(2, sale.Items.Count);
        Assert.Equal(dueToday.Id, sale.Items[0].BatchId);
        Assert.Equal(2, sale.Items[0].Quantity);
        Assert.Equal(Money.FromDecimal(40m), sale.Items[0].UnitCostMinor);
        Assert.Equal(laterBatch.Id, sale.Items[1].BatchId);
        Assert.Equal(2, sale.Items[1].Quantity);
        Assert.Equal(Money.FromDecimal(70m), sale.Items[1].UnitCostMinor);
        Assert.DoesNotContain(sale.Items, item => item.BatchId == expired.Id);

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Equal(8, batches.Single(b => b.Id == expired.Id).QuantityRemaining);
        Assert.Equal(0, batches.Single(b => b.Id == dueToday.Id).QuantityRemaining);
        Assert.Equal(3, batches.Single(b => b.Id == laterBatch.Id).QuantityRemaining);

        var saleEvents = fx.SyncRepo.GetRecentOutboxItems()
            .Where(item => item.AggregateType == SyncAggregateTypes.Sale && item.AggregateId == sale.Id)
            .ToList();
        Assert.Single(saleEvents);
        Assert.Equal(SyncOperations.Append, saleEvents[0].Operation);
        Assert.Equal(pendingBefore + 1, fx.SyncRepo.GetOutboxCounts().PendingCount);

        var pendingAfterSale = fx.SyncRepo.GetOutboxCounts().PendingCount;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 4, UnitPriceMinor = Money.FromDecimal(50m) }]
            }));
        Assert.Contains("غير منتهي الصلاحية", ex.Message);

        Assert.Equal(pendingAfterSale, fx.SyncRepo.GetOutboxCounts().PendingCount);
        batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Equal(8, batches.Single(b => b.Id == expired.Id).QuantityRemaining);
        Assert.Equal(3, batches.Single(b => b.Id == laterBatch.Id).QuantityRemaining);
    }

    [Fact]
    public void CompleteSale_FailsWhenEveryRemainingBatchIsExpired_AndDoesNotEnqueueASale()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var med = SaveMedicine(fx, "شراب منتهي", "622555000222");

        var expired = fx.Medicines.AddOrAdjustBatch(
            med.Id,
            "OLD",
            DateTime.Today.AddDays(-10).ToString("yyyy-MM-dd"),
            6,
            Money.FromDecimal(15m),
            StockMovementTypes.Adjustment);

        Assert.Equal(0, fx.Medicines.FindByBarcode(med.Barcode!)!.TotalQuantity);
        Assert.Equal(0, fx.Medicines.Search(med.ArabicName).Single().TotalQuantity);

        var pendingBefore = fx.SyncRepo.GetOutboxCounts().PendingCount;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = Money.FromDecimal(20m) }]
            }));

        Assert.Contains("غير منتهي الصلاحية", ex.Message);
        Assert.Equal(pendingBefore, fx.SyncRepo.GetOutboxCounts().PendingCount);
        Assert.DoesNotContain(fx.SyncRepo.GetRecentOutboxItems(), item => item.AggregateType == SyncAggregateTypes.Sale);
        Assert.Equal(6, fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).Single(b => b.Id == expired.Id).QuantityRemaining);
    }

    private static Medicine SaveMedicine(TestDatabaseFixture fx, string name, string barcode)
    {
        return fx.Medicines.Save(new Medicine
        {
            ArabicName = name,
            Barcode = barcode,
            DefaultPurchasePriceMinor = Money.FromDecimal(10m),
            SalePriceMinor = Money.FromDecimal(50m),
            ReorderLevel = 2
        });
    }
}
