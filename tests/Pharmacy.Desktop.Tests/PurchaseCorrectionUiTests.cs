using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class PurchaseCorrectionUiTests
{
    [Fact]
    public void Correction_OpensAnEditableCopy_AndSavingReplacesTheInvoice() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var original = Buy(services, supplier.Id, medicine.Id, packs: 3, cost: 1_000, paid: 500);

        using var host = Host(services, out var control);
        Assert.True(control.StartCorrection(original.Id));
        Application.DoEvents();
        Assert.True(control.IsCorrectingForTests);
        Assert.Contains(original.InvoiceNumber, control.CorrectionTextForTests);
        Assert.True(control.TryResolveSupplierForTests(out var name));
        Assert.Equal(supplier.Name, name);
        Assert.Equal(5m, control.PaymentForTests.Paid);
        Snap(host, "correction");

        // Leaving the screen and coming back keeps the copy and its supplier.
        control.RefreshData();
        Assert.True(control.TryResolveSupplierForTests(out name));
        Assert.Equal(supplier.Name, name);

        // The line is edited in place: same unit and quantity, new cost.
        control.EditDraftLineForTests(0);
        Assert.Equal(10m, control.UnitCostForTests);
        Snap(host, "line-edit");
        control.SetUnitCostForTests(8m);
        control.AddDraftItemForTests();
        var line = Assert.Single(control.DraftRequestsForTests);
        Assert.Equal((3, 10, 800L, "B1"), (line.Quantity, line.PackagingFactor, line.UnitCostMinor, line.BatchNumber));

        var corrected = control.SaveForTests(PurchasePaymentMode.ManualAmount);
        Assert.Equal(2_400, corrected.TotalCostMinor);
        Assert.Equal(500, corrected.PaidAmountMinor);
        Assert.Equal(30, services.Medicines.GetById(medicine.Id)!.TotalQuantity);
        Assert.Equal(1_900, services.Suppliers.GetById(supplier.Id)!.BalanceMinor);
    });

    [Fact]
    public void Log_ShowsThePeriodWithItsTotals_AndMarksACancelledInvoice() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var old = Buy(services, supplier.Id, medicine.Id, 1, 1_000, 0, DateTime.Today.AddDays(-40));
        var kept = Buy(services, supplier.Id, medicine.Id, 2, 1_000, 0, batch: "B2");
        var cancelled = Buy(services, supplier.Id, medicine.Id, 3, 1_000, 0, batch: "B3");
        services.PurchaseReceiving.Cancel(cancelled.Id, "أُدخلت مرتين", services.RequireUserId());

        using var host = Host(services, out var control);
        control.ShowTab(1);
        Application.DoEvents();
        var log = control.LogForTests;
        log.SetPeriod(DateTime.Today, DateTime.Today);
        Assert.Equal([cancelled.InvoiceNumber, kept.InvoiceNumber], log.CellsForTests("Inv").OrderDescending());
        Assert.Contains("ملغاة", log.CellsForTests("Status"));
        Assert.Contains("عدد الفواتير: 2 (منها 1 ملغاة)", log.SummaryForTests);
        Snap(host, "log");

        log.SetPeriod(DateTime.Today.AddDays(-45), DateTime.Today.AddDays(-35));
        Assert.Equal([old.InvoiceNumber], log.CellsForTests("Inv"));
        log.SetPeriod(DateTime.Today.AddDays(-34), DateTime.Today.AddDays(-30));
        Assert.Empty(log.CellsForTests("Inv"));
        Assert.Equal("لا توجد فواتير مشتريات في هذه الفترة.", log.SummaryForTests);

        control.ShowTab(2);
        Snap(host, "suppliers");
    });

    [Fact]
    public void Details_OfferCorrectionOnlyWhereItCanOpen_AndNothingOnACancelledInvoice() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var purchase = Buy(services, supplier.Id, medicine.Id, 2, 1_000, 0);
        var other = Buy(services, supplier.Id, medicine.Id, 2, 1_000, 0, batch: "B2");

        using (var form = new PurchaseDetailForm(services, purchase.Id, allowCorrection: true))
        {
            form.Show();
            Application.DoEvents();
            Assert.True(form.CanCorrect);
            Assert.Equal(["إرجاع للمورد", "تصحيح الفاتورة", "إلغاء الفاتورة"], Reversals(form));
            Assert.Single(Flatten(form), c => c.Name == "ClientTitleLabel");
            Snap(form, "details");
        }
        using (var form = new PurchaseDetailForm(services, purchase.Id))
        {
            form.Show();
            Application.DoEvents();
            Assert.Equal(["إرجاع للمورد", "إلغاء الفاتورة"], Reversals(form));
        }

        // With a partial return there is one more button: it must still fit.
        services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
        {
            PurchaseId = other.Id, ActingUserId = services.RequireUserId(), ClientRequestId = "part", Reason = "تالف",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = other.Items[0].Id, Quantity = 1 }]
        });
        using (var form = new PurchaseDetailForm(services, other.Id, allowCorrection: true))
        {
            form.Show();
            Application.DoEvents();
            Assert.Equal(3, Reversals(form).Count);
            Snap(form, "details-returned");
        }

        services.PurchaseReceiving.Cancel(purchase.Id, "خطأ", services.RequireUserId());
        using (var form = new PurchaseDetailForm(services, purchase.Id, allowCorrection: true))
        {
            form.Show();
            Application.DoEvents();
            Assert.Contains("ملغاة", form.HeaderText);
            Assert.Empty(Reversals(form));
            Snap(form, "details-cancelled");
        }
    });

    [Fact]
    public void Details_ExplainWhyNothingCanBeReturned_InsteadOfOfferingIt() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var purchase = Buy(services, supplier.Id, medicine.Id, 2, 1_000, 0);
        // The same batch bought again: its units can no longer be traced to one invoice.
        Buy(services, supplier.Id, medicine.Id, 2, 1_000, 0);

        using var form = new PurchaseDetailForm(services, purchase.Id, allowCorrection: true);
        form.Show();
        Application.DoEvents();
        Assert.Empty(Reversals(form));
        Assert.Contains("لا يمكن إرجاعها أو تصحيحها أو إلغاؤها", form.HeaderText);
    });

    /// <summary>Visible reversal buttons from right to left; none may overlap another button.</summary>
    private static List<string> Reversals(Form form)
    {
        var buttons = Flatten(form).OfType<Krypton.Toolkit.KryptonButton>()
            .Where(b => b.Visible && b.Parent is Panel { Dock: DockStyle.Bottom, Height: >= 64 }).OrderBy(b => b.Top).ThenByDescending(b => b.Left).ToList();
        Assert.All(buttons.Zip(buttons.Skip(1)), pair => Assert.True(pair.Second.Left >= 0 && (pair.Second.Right <= pair.First.Left || pair.Second.Top >= pair.First.Bottom)));
        return buttons.Select(b => b.Text).Where(t => t is "إرجاع للمورد" or "تصحيح الفاتورة" or "إلغاء الفاتورة").ToList();
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static (Supplier, Medicine) Seed(AppServices services)
    {
        var user = services.RequireUserId();
        var supplier = services.Suppliers.Save(new Supplier { Name = "شركة الندى للأدوية" }, user);
        var medicine = services.Medicines.Save(new Medicine { ArabicName = "بنادول", SalePriceMinor = 200, DefaultPurchasePriceMinor = 100 }, user);
        services.MedicineUnits.ReplaceForMedicine(medicine.Id, [("باكت", 10)], user);
        return (supplier, medicine);
    }

    private static Purchase Buy(
        AppServices services, string supplierId, string medicineId, int packs, long cost, long paid, DateTime? date = null, string batch = "B1") =>
        services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId, RecordedByUserId = services.RequireUserId(), PaidAmountMinor = paid,
            PurchaseDateUtcOverride = date?.ToUniversalTime(),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicineId, BatchNumber = batch, ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = packs, UnitCostMinor = cost, PackagingUnitNameAr = "باكت", PackagingFactor = 10
                }
            ]
        });

    private static Form Host(AppServices services, out PurchasesControl control)
    {
        var host = new Form { Width = 1400, Height = 950 };
        control = new PurchasesControl(services);
        host.Controls.Add(control);
        host.Show();
        control.RefreshData();
        Application.DoEvents();
        return host;
    }

    /// <summary>Pictures for a person to look at; only when a folder is named.</summary>
    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        Application.DoEvents();
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_purchase_correction_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار تصحيح المشتريات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(dbPath + suffix); } catch (IOException) { }
    }
}
