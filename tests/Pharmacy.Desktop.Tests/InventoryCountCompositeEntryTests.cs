using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class InventoryCountCompositeEntryTests
{
    [Fact]
    public void MixedCount_SavesBaseQuantityWithNote_AndShowsAnRtlSummary()
    {
        RunWithServices(services =>
        {
            var med = SeedStock(services, "دواء جرد مركب", [("باكت", 10), ("كرتون", 100)], baseQty: 250);
            var (control, lineId) = OpenCount(services, med.Id);

            Assert.Equal(["كرتون", "باكت", "حبة"], control.CompositeUnitNamesForTests(lineId));
            Assert.Equal("تحديد…", control.LineCellForTests(lineId, "Composite"));

            control.ApplyCompositeForTests(lineId, [("كرتون", 2), ("باكت", 3), ("حبة", 5)]);
            var line = control.LinesForTests.Single(l => l.Id == lineId);
            Assert.Equal(235, line.CountedQty);
            Assert.Equal(PackagingUnitRules.BreakdownToJson([new("كرتون", 100, 2), new("باكت", 10, 3), new("حبة", 1, 5)]),
                line.PackagingBreakdown);
            Assert.Equal("235", control.LineCellForTests(lineId, "Counted"));
            Assert.Equal("-15", control.LineCellForTests(lineId, "Variance"));
            Assert.Equal("2 كرتون + 3 باكت + 5 حبة", control.LineCellForTests(lineId, "Composite"));
            Assert.Equal("المجموع: 2 كرتون + 3 باكت + 5 حبة = 235 حبة", control.CompositeTooltipForTests(lineId));
            Assert.True(control.CompositeCellFitsForTests(lineId));

            // Stored as the base quantity; reopening the session shows the same summary.
            var stored = services.InventoryCounts.GetById(line.SessionId)!.Lines.Single(l => l.Id == lineId);
            Assert.Equal(235, stored.CountedQty);
            Assert.Equal(line.PackagingBreakdown, stored.PackagingBreakdown);
            control.SelectSessionForTests(line.SessionId);
            Assert.Equal("2 كرتون + 3 باكت + 5 حبة", control.LineCellForTests(lineId, "Composite"));

            // A plain count afterwards replaces the note.
            control.TypeCountedForTests(lineId, 240);
            Assert.Null(services.InventoryCounts.GetById(line.SessionId)!.Lines.Single(l => l.Id == lineId).PackagingBreakdown);
            Assert.Equal("تحديد…", control.LineCellForTests(lineId, "Composite"));
        });
    }

    [Fact]
    public void PackOnlyMedicine_CountsInItsSmallestSellableUnit()
    {
        RunWithServices(services =>
        {
            var med = SeedStock(services, "دواء بالباكت", [("باكت", 1), ("كرتون", 10)], baseQty: 30);
            var (control, lineId) = OpenCount(services, med.Id);

            Assert.Equal(["كرتون", "باكت"], control.CompositeUnitNamesForTests(lineId));
            control.ApplyCompositeForTests(lineId, [("كرتون", 2), ("باكت", 3)]);
            Assert.Equal(23, control.LinesForTests.Single(l => l.Id == lineId).CountedQty);
            Assert.Equal("المجموع: 2 كرتون + 3 باكت = 23 باكت", control.CompositeTooltipForTests(lineId));
            Assert.True(control.CompositeCellFitsForTests(lineId));
        });
    }

    private static Medicine SeedStock(AppServices services, string name, IReadOnlyList<(string, int)> units, int baseQty)
    {
        var userId = services.RequireUserId();
        var med = services.Medicines.Save(new Medicine { ArabicName = name, SalePriceMinor = 20, DefaultPurchasePriceMinor = 10 }, userId);
        services.MedicineUnits.ReplaceForMedicine(med.Id, units, userId);
        services.PurchaseReceiving.Receive(new PurchaseCreateRequest
        {
            RecordedByUserId = userId,
            PaymentMode = PurchasePaymentMode.PayFullAmount,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "LOT-" + Guid.NewGuid().ToString("N")[..6],
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = baseQty,
                    UnitCostMinor = 10,
                    UnitSalePriceMinor = 20
                }
            ]
        });
        return med;
    }

    private static (InventoryCountControl Control, string LineId) OpenCount(AppServices services, string medicineId)
    {
        var session = services.InventoryCounts.Start(new InventoryCountStartRequest
        {
            Name = "جرد مركب",
            CreatedByUserId = services.RequireUserId()
        });
        var host = new Form { Width = 1500, Height = 900 };
        var control = new InventoryCountControl(services);
        host.Controls.Add(control);
        host.Show();
        control.RefreshData();
        control.SelectSessionForTests(session.Id);
        Application.DoEvents();
        return (control, session.Lines.Single(l => l.MedicineId == medicineId).Id);
    }

    private static void RunWithServices(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_count_composite_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
                foreach (var form in Application.OpenForms.Cast<Form>().ToList())
                    form.Dispose();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix);
            }
            catch
            {
            }
        }
        Assert.True(failure is null, failure?.ToString());
    }
}
