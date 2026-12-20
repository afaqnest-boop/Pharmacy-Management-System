using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class InventoryCountPackagingBreakdownTests
{
    private static readonly string Mixed = PackagingUnitRules.BreakdownToJson(
        [new(PackagingUnitNames.Carton, 100, 2), new(PackagingUnitNames.Pack, 10, 3), new(PackagingUnitNames.Base, 1, 5)])!;

    [Fact]
    public void NewSession_LeavesTheNoteNull()
    {
        using var fx = new TestDatabaseFixture();
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        Seed(fx, 250);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        Assert.Null(Assert.Single(session.Lines).PackagingBreakdown);
        Assert.Null(StoredNote(fx, session.Lines[0].Id));
    }

    [Fact]
    public void MixedCount_StoresBaseQuantityAndNote_AndCompleteAdjustsInBase()
    {
        using var fx = new TestDatabaseFixture();
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = Seed(fx, 250);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد مركب", CreatedByUserId = fx.Admin.Id });
        var line = session.Lines[0];

        counts.ArmLine(session.Id, line.Id, fx.Admin.Id);
        // Extra spaces and a zero part are normalised away.
        var loose = """[ {"u":"كرتون","f":100,"q":2}, {"u":"باكت","f":10,"q":3}, {"u":"حبة","f":1,"q":5}, {"u":"شريط","f":5,"q":0} ]""";
        var result = counts.AcceptLineEdit(session.Id, line.Id, 235, null, fx.Admin.Id, loose);
        Assert.True(result.Accepted);
        Assert.Equal(235, result.CountedQty);

        var reloaded = counts.GetById(session.Id)!.Lines[0];
        Assert.Equal(235, reloaded.CountedQty);
        Assert.Equal(Mixed, reloaded.PackagingBreakdown);
        Assert.Equal(-15, reloaded.Variance);

        counts.Complete(session.Id, fx.Admin.Id);
        Assert.Equal(235, fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).Sum(b => b.QuantityRemaining));
        Assert.Equal(Mixed, StoredNote(fx, line.Id));
    }

    [Fact]
    public void MismatchedNote_IsRejected_AndNothingIsSaved()
    {
        using var fx = new TestDatabaseFixture();
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        Seed(fx, 250);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        var line = session.Lines[0];
        counts.ArmLine(session.Id, line.Id, fx.Admin.Id);

        var ex = Assert.Throws<ArgumentException>(() => counts.AcceptLineEdit(session.Id, line.Id, 230, null, fx.Admin.Id, Mixed));
        Assert.Contains("الكمية المعدودة", ex.Message);
        Assert.Throws<ArgumentException>(() => counts.AcceptLineEdit(session.Id, line.Id, 235, null, fx.Admin.Id, "not json"));

        var reloaded = counts.GetById(session.Id)!.Lines[0];
        Assert.False(reloaded.ObservationAccepted);
        Assert.Null(reloaded.CountedQty);
        Assert.Null(reloaded.PackagingBreakdown);
    }

    [Fact]
    public void PlainRecount_ClearArm_AndChangedDraftCount_DropTheNote()
    {
        using var fx = new TestDatabaseFixture();
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        Seed(fx, 250);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        var id = session.Lines[0].Id;

        counts.ArmLine(session.Id, id, fx.Admin.Id);
        counts.AcceptLineEdit(session.Id, id, 235, null, fx.Admin.Id, Mixed);
        counts.AcceptLineEdit(session.Id, id, 240, null, fx.Admin.Id);
        Assert.Null(StoredNote(fx, id));

        counts.AcceptLineEdit(session.Id, id, 235, null, fx.Admin.Id, Mixed);
        var line = counts.GetById(session.Id)!.Lines[0];
        counts.SaveLines(session.Id, [line], fx.Admin.Id);
        Assert.Equal(Mixed, StoredNote(fx, id));
        line.CountedQty = 236;
        counts.SaveLines(session.Id, [line], fx.Admin.Id);
        Assert.Null(StoredNote(fx, id));

        counts.AcceptLineEdit(session.Id, id, 235, null, fx.Admin.Id, Mixed);
        counts.ClearArm(session.Id, id, fx.Admin.Id);
        Assert.Null(StoredNote(fx, id));
    }

    [Fact]
    public void StockMovedAfterArming_RejectsTheCount_AndLeavesTheNoteNull()
    {
        using var fx = new TestDatabaseFixture();
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = Seed(fx, 250);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        var id = session.Lines[0].Id;

        counts.ArmLine(session.Id, id, fx.Admin.Id);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 2000,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 2000 }]
        });
        var result = counts.AcceptLineEdit(session.Id, id, 235, null, fx.Admin.Id, Mixed);
        Assert.False(result.Accepted);
        Assert.Null(StoredNote(fx, id));
    }

    private static Medicine Seed(TestDatabaseFixture fx, int qty)
    {
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء جرد مركب",
            Barcode = "CMP-" + Guid.NewGuid().ToString("N")[..8],
            DefaultPurchasePriceMinor = 10,
            SalePriceMinor = 2000
        });
        new MedicineUnitRepository(fx.Factory, fx.UnitOfWork)
            .ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 10), (PackagingUnitNames.Carton, 100)], fx.Admin.Id);
        fx.AdjustBatch(med.Id, "LOT-C", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
            qty, 10, StockMovementTypes.Adjustment, "seed");
        return med;
    }

    private static string? StoredNote(TestDatabaseFixture fx, string lineId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PackagingBreakdown FROM InventoryCountLines WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", lineId);
        return cmd.ExecuteScalar() is string s ? s : null;
    }
}
