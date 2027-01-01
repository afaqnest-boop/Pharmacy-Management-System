using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>What the user is told once a count is completed.</summary>
public sealed class InventoryCountResultTests
{
    [Fact]
    public void Completing_AdjustsTheStock_AndShowsTheResult() => Run(services =>
    {
        var admin = services.RequireUserId();
        var batches = new Dictionary<string, string>();
        foreach (var (name, quantity) in new[] { ("ناقص", 50), ("زائد", 20), ("مطابق", 30), ("غير معدود", 15) })
        {
            var medicine = services.Medicines.Save(new Medicine { ArabicName = name, SalePriceMinor = 2_000 }, admin);
            services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = services.Suppliers.Save(new Supplier { Name = "مورد " + name }, admin).Id, RecordedByUserId = admin,
                Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = "B-" + name, ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), Quantity = quantity, UnitCostMinor = 1_000 }]
            });
            batches[name] = medicine.Id;
        }
        var session = services.InventoryCounts.Start(new InventoryCountStartRequest { Name = "جرد الرف الأول", CreatedByUserId = admin });
        foreach (var (name, counted) in new[] { ("ناقص", 47), ("زائد", 22), ("مطابق", 30) })
        {
            var line = session.Lines.Single(l => l.MedicineId == batches[name]);
            services.InventoryCounts.ArmLine(session.Id, line.Id, admin);
            Assert.True(services.InventoryCounts.AcceptLineEdit(session.Id, line.Id, counted, null, admin).Accepted);
        }

        using var host = new Form { Size = new Size(1400, 900) };
        var screen = new InventoryCountControl(services) { Dock = DockStyle.Fill };
        host.Controls.Add(screen);
        host.Show();
        screen.RefreshData();
        Assert.True(screen.ShowSession(session.Id));
        using var form = screen.CompleteForTests();
        AppTheme.PolishText(form);
        form.Show();
        Application.DoEvents();
        var text = form.TextForTests.Replace('\u00A0', ' ');
        Assert.Contains("تشغيلات معدودة: 3", text);
        Assert.Contains("مطابقة: 1", text);
        Assert.Contains("فيها عجز: 1 (الكمية 3)\nبتكلفة 30.00", text);
        Assert.Contains("فيها زيادة: 1 (الكمية 2)\nبتكلفة 20.00", text);
        Assert.Contains("لم تُعدّ (بقيت كما هي): 1", text);
        Assert.Contains("خسارة 10.00", text);
        Snap(form, "count-result");

        var after = services.InventoryCounts.Start(new InventoryCountStartRequest { Name = "تحقق", CreatedByUserId = admin });
        int Stock(string name) => after.Lines.Single(l => l.MedicineId == batches[name]).BookQty;
        Assert.Equal((47, 22, 30, 15), (Stock("ناقص"), Stock("زائد"), Stock("مطابق"), Stock("غير معدود")));

        PrintSheet? printed = null;
        PrintPreviewForm.ShowForTests = sheet => printed = sheet;
        try { form.PrintForTests(); }
        finally { PrintPreviewForm.ShowForTests = null; }
        var lines = string.Join("\n", printed!.TextLines());
        Assert.Contains("ناقص", lines);
        Assert.Contains("زائد", lines);
        Assert.DoesNotContain("غير معدود", lines);
    });

    [Fact]
    public void NothingToPrint_WhenEverythingMatches() => Run(_ =>
    {
        var summary = InventoryCountSummary.From([new InventoryCountLine { ObservationAccepted = true, CountedQty = 5, BookQty = 5, UnitCostMinor = 100 }, new InventoryCountLine { BookQty = 9 }]);
        Assert.Equal((1, 1, 1, false, 0L), (summary.Counted, summary.Matching, summary.NotCounted, summary.HasDifferences, summary.NetMinor));
        using var form = new InventoryCountResultForm(summary, "CNT-1", "ر.ي", () => { });
        form.Show();
        Application.DoEvents();
        Assert.False(form.OffersPrintForTests);
        Assert.Contains("لا يوجد", form.TextForTests);
        Snap(form, "count-match");
    });

    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static void Run(Action<AppServices> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pharmacy_count_result_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(path);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex) { failure = ex; }
            finally { services?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)));
        Assert.True(failure is null, failure?.ToString());
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(path + suffix); }
            catch (IOException) { }
        }
    }
}
