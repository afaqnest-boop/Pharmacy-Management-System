using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Xunit;

namespace Pharmacy.Tests;

public sealed class InventoryCountTests
{
    [Fact]
    public void ComputeAppliedDelta_CapsShortageAtBook_AndPassesSurplus()
    {
        Assert.Equal(0, InventoryCountRules.ComputeAppliedDelta(10, 10));
        Assert.Equal(3, InventoryCountRules.ComputeAppliedDelta(10, 13));
        Assert.Equal(-4, InventoryCountRules.ComputeAppliedDelta(10, 6));
        Assert.Equal(-10, InventoryCountRules.ComputeAppliedDelta(10, 0));
        Assert.Equal(-10, InventoryCountRules.ComputeAppliedDelta(10, -5)); // counted clamped by caller; delta still capped
        Assert.Equal(0, InventoryCountRules.ComputeAppliedDelta(0, 0));
        Assert.Equal(2, InventoryCountRules.ComputeAppliedDelta(0, 2));
    }

    [Fact]
    public void Complete_AppliesBatchSafeAdjustments_WithoutNegativeQty()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var counts = new Pharmacy.Data.Repositories.InventoryCountRepository(fx.Factory, fx.UnitOfWork);

        var med = fx.Medicines.Save(new Medicine
        {
            ArabicName = "دواء جرد",
            Barcode = "CNT-001",
            DefaultPurchasePriceMinor = 1000,
            SalePriceMinor = 2000,
            ReorderLevel = 2
        });

        fx.Medicines.AddOrAdjustBatch(
            med.Id, "LOT-A", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
            quantityDelta: 10, unitCostMinor: 1000,
            movementType: StockMovementTypes.Adjustment, notes: "seed");

        var session = counts.Start(new InventoryCountStartRequest
        {
            Name = "جلسة اختبار",
            CreatedByUserId = admin.Id
        });
        Assert.Equal(InventoryCountStatuses.Open, session.Status);
        Assert.Single(session.Lines);
        Assert.Equal(10, session.Lines[0].BookQty);

        session.Lines[0].CountedQty = 7; // shortage 3
        counts.SaveLines(session.Id, session.Lines);

        var done = counts.Complete(session.Id, admin.Id);
        Assert.Equal(InventoryCountStatuses.Completed, done.Status);

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Single(batches);
        Assert.Equal(7, batches[0].QuantityRemaining);

        // Second session: surplus on same batch
        var session2 = counts.Start(new InventoryCountStartRequest
        {
            Name = "جلسة زيادة",
            CreatedByUserId = admin.Id
        });
        session2.Lines[0].CountedQty = 12;
        counts.SaveLines(session2.Id, session2.Lines);
        counts.Complete(session2.Id, admin.Id);

        batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Equal(12, batches[0].QuantityRemaining);
    }
}
