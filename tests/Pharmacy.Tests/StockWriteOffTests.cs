using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class StockWriteOffTests
{
    [Theory]
    [InlineData(StockMovementTypes.ExpiredWriteOff, -3)]
    [InlineData(StockMovementTypes.DamagedWriteOff, 200)]
    [InlineData(StockMovementTypes.UnfitWriteOff, 200)]
    public void WriteOff_UsesTheBatchCost_AndPostsTheLoss(string reason, int days)
    {
        using var fx = new TestDatabaseFixture();
        var batch = Stock(fx, days);

        var movement = fx.Medicines.WriteOffBatch(batch.Id, 4, reason, " كسر ", fx.Admin.Id);

        var after = Assert.Single(fx.Medicines.GetBatchesForMedicine(batch.MedicineId, includeEmpty: true));
        Assert.Equal(6, after.QuantityRemaining);
        Assert.Equal(70, after.UnitCostMinor);
        Assert.Equal(-4, movement.QuantityDelta);
        Assert.Equal(280, Balance(fx, AccountCodes.UnsellableLoss));
        Assert.Equal(0, Balance(fx, AccountCodes.InventoryShortage));
        Assert.Equal(6 * 70, Balance(fx, AccountCodes.Inventory));

        var row = Assert.Single(fx.Medicines.ListWriteOffs());
        Assert.Equal((reason, 4, 280L, "كسر", movement.AdjustmentNumber), (row.MovementType, row.Quantity, row.LossMinor, row.Notes, row.Number));
        Assert.Equal(fx.Admin.FullName, row.RecordedByFullName);
    }

    [Fact]
    public void WriteOff_RejectsWrongReasonOrQuantity_AndChangesNothing()
    {
        using var fx = new TestDatabaseFixture();
        // Still sellable today, so not expired yet.
        var batch = Stock(fx, 0);

        void Rejected(int quantity, string type) =>
            Assert.Throws<ArgumentException>(() => fx.Medicines.WriteOffBatch(batch.Id, quantity, type, null, fx.Admin.Id));
        Rejected(1, StockMovementTypes.ExpiredWriteOff);
        Rejected(0, StockMovementTypes.DamagedWriteOff);
        Rejected(11, StockMovementTypes.DamagedWriteOff);
        Rejected(1, StockMovementTypes.Adjustment);
        Assert.ThrowsAny<Exception>(() => fx.Medicines.WriteOffBatch(batch.Id, 1, StockMovementTypes.DamagedWriteOff));

        Assert.Equal(10, Assert.Single(fx.Medicines.GetBatchesForMedicine(batch.MedicineId)).QuantityRemaining);
        Assert.Empty(fx.Medicines.ListWriteOffs());
        Assert.Equal(0, Balance(fx, AccountCodes.UnsellableLoss));
    }

    [Fact]
    public void OrdinaryReduction_IsAShortage_AndNotInTheWriteOffLog()
    {
        using var fx = new TestDatabaseFixture();
        var batch = Stock(fx, 200);
        fx.Medicines.AddOrAdjustBatch(batch.MedicineId, batch.BatchNumber, batch.ExpiryDate, -2, 70, StockMovementTypes.Adjustment, null, fx.Admin.Id);
        Assert.Empty(fx.Medicines.ListWriteOffs());
        Assert.Equal(140, Balance(fx, AccountCodes.InventoryShortage));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(12, 0)]
    [InlineData(3, 1)]
    public void Shortages_CountOnlyUnitsThatCanStillBeSold(int validUnits, int expectedAlerts)
    {
        using var fx = new TestDatabaseFixture();
        var before = fx.Reports.GetDashboardSummary().LowStockCount;
        var med = fx.Medicines.Save(new Medicine { ArabicName = "دواء نواقص", SalePriceMinor = 200, ReorderLevel = 5 }, fx.Admin.Id);
        void Add(string batch, int days, int quantity) => fx.Medicines.AddOrAdjustBatch(med.Id, batch,
            DateTime.Today.AddDays(days).ToString("yyyy-MM-dd"), quantity, 70, StockMovementTypes.Adjustment, null, fx.Admin.Id);
        Add("OLD", -1, 50);
        if (validUnits > 0)
            Add("NEW", 0, validUnits);

        var alerts = fx.Reports.GetLowStockAlerts().Where(a => a.MedicineId == med.Id).ToList();
        Assert.Equal(expectedAlerts, alerts.Count);
        Assert.All(alerts, a => Assert.Equal(validUnits, a.CurrentQuantity));
        Assert.Equal(before + expectedAlerts, fx.Reports.GetDashboardSummary().LowStockCount);

        var service = new NotificationService(fx.Factory);
        service.Refresh();
        var types = service.List(fx.Admin.Id, new NotificationQuery(NotificationStates.Active), 1000)
            .Where(n => n.EntityId == med.Id).Select(n => n.Type).ToList();
        Assert.Equal(expectedAlerts == 0 ? [] : [validUnits == 0 ? NotificationTypes.OutOfStock : NotificationTypes.LowStock], types);
    }

    /// <summary>Ten units at 70, on a medicine whose card says 100.</summary>
    private static MedicineBatch Stock(TestDatabaseFixture fx, int days)
    {
        var med = fx.Medicines.Save(new Medicine { ArabicName = "دواء إتلاف", DefaultPurchasePriceMinor = 100, SalePriceMinor = 200 }, fx.Admin.Id);
        return fx.Medicines.AddOrAdjustBatch(med.Id, "W-1", DateTime.Today.AddDays(days).ToString("yyyy-MM-dd"), 10, 70,
            StockMovementTypes.Adjustment, null, fx.Admin.Id);
    }

    private static long Balance(TestDatabaseFixture fx, string account)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, account);
    }
}
