using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

/// <summary>Entering, reading and returning the supplier's free goods on the screens.</summary>
public sealed class FreeGoodsUiTests
{
    [Fact]
    public void Entry_TakesBoughtAndFreeApart_AndShowsWhatTheOfferReallyCosts() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        using var host = Host(services, out var control);
        control.TypeSupplierForTests(supplier.Name);
        Assert.True(control.TryResolveSupplierForTests(out _));
        control.SelectMedicineForTests(medicine.Id);
        control.SelectPackUnitForTests("علبة");
        control.SetQuantitiesForTests(100, 50);
        control.SetUnitCostForTests(1_000m);
        control.SetBatchForTests("B1");
        Application.DoEvents();
        Assert.True(control.FormFieldsFitWithoutScrollForTests);
        Assert.StartsWith("سيُعتمد عند الإضافة: الكمية 100 علبة = 1000 حبة. ومعها 50 علبة مجاناً، فيدخل المخزون 150 علبة بتكلفة فعلية", control.EntryStatusForTests);
        Assert.Contains("666.67", control.EntryStatusForTests);
        Snap(host, "free-entry");

        control.AddDraftItemForTests();
        Assert.Equal(0, control.FreeQuantityForTests);
        Assert.Equal(("100", "50 علبة", "150 علبة"),
            (control.DraftCellForTests(0, "Qty"), control.DraftCellForTests(0, "Free"), control.DraftCellForTests(0, "Received")));
        Assert.Equal(10_000_000, control.DraftSubtotalForTests);
        Snap(host, "free-draft");

        // Editing the line brings the offer back into the field.
        control.EditDraftLineForTests(0);
        Assert.Equal(50, control.FreeQuantityForTests);
        control.AddDraftItemForTests();
        Assert.Equal(50, Assert.Single(control.DraftRequestsForTests).FreeQuantity);

        var purchase = control.SaveForTests(PurchasePaymentMode.SupplierDebt);
        Assert.Equal((10_000_000L, 10_000_000L), (purchase.TotalCostMinor, services.Suppliers.GetById(supplier.Id)!.BalanceMinor));
        Assert.Equal((1_500, 500), (purchase.Items[0].Quantity, purchase.Items[0].FreeQuantity));
        Assert.Equal(1_500, services.Medicines.GetById(medicine.Id)!.TotalQuantity);
    });

    [Fact]
    public void Entry_WarnsAboutFreeGoodsWithNothingBought_AndBesideTheSameBatch() => Run(services =>
    {
        var (_, medicine) = Seed(services);
        using var host = Host(services, out var control);
        control.SelectMedicineForTests(medicine.Id);
        control.SetBatchForTests("B1");
        control.SetQuantitiesForTests(0, 5);
        Assert.Contains("ولا تُضاف إلى دين المورد", control.EntryStatusForTests);
        control.AddDraftItemForTests();
        Assert.Contains("بتكلفة 0.00", control.EntryStatusForTests);

        control.SetQuantitiesForTests(10, 0);
        control.SetUnitCostForTests(100m);
        control.AddDraftItemForTests();
        control.SetQuantitiesForTests(0, 5);
        control.AddDraftItemForTests();
        Assert.Contains("اكتب المجاني في السطر نفسه", control.EntryStatusForTests);
    });

    [Fact]
    public void Correction_KeepsAFreeQuantityTheUnitCannotExpress() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var original = Buy(services, supplier.Id, medicine.Id, free: 7, freeFactor: 1);
        using var host = Host(services, out var control);
        Assert.True(control.StartCorrection(original.Id));
        Assert.Equal("7 حبة", control.DraftCellForTests(0, "Free"));
        control.EditDraftLineForTests(0);
        Assert.Contains("ومعها 7 حبة مجاناً", control.EntryStatusForTests);
        control.SetUnitCostForTests(900m);
        control.AddDraftItemForTests();
        var line = Assert.Single(control.DraftRequestsForTests);
        Assert.Equal((100, 7), (line.Quantity, PurchaseReceivingRules.FreeQuantityOf(line)));
        var corrected = control.SaveForTests(PurchasePaymentMode.ManualAmount);
        Assert.Equal((1_007, 9_000_000L), (services.Medicines.GetById(medicine.Id)!.TotalQuantity, corrected.TotalCostMinor));
    });

    [Fact]
    public void DetailsReturnAndPrint_ShowTheFreeQuantity() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var purchase = Buy(services, supplier.Id, medicine.Id, free: 50, freeFactor: 10);

        using (var form = new PurchaseReturnForm(services, purchase.Id) { ConfirmForTests = _ => true, ReturnReason = "تالف" })
        {
            form.Show();
            form.SetReturnQuantity(0, 100);
            form.SetReturnFreeQuantity(0, 50);
            Application.DoEvents();
            Assert.Contains("10,000.00", form.PreviewText);
            Snap(form, "free-return");
            form.RequestPost();
            Assert.StartsWith("تم تسجيل المرتجع", form.StatusMessage);
            Assert.Equal("100 حبة + 50 مجانية", Assert.Single(form.PostedReceipt!.Lines).QuantityText);
        }
        Assert.Equal(1_350, services.Medicines.GetById(medicine.Id)!.TotalQuantity);
        Assert.Equal(9_000_000, services.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        using (var form = new PurchaseDetailForm(services, purchase.Id, allowCorrection: true))
        {
            form.Show();
            Application.DoEvents();
            Assert.True(form.TablesFitForTests);
            var grid = Flatten(form).OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Returnable"));
            string Cell(string name) => (grid.Rows[0].Cells[name].Value?.ToString() ?? "").Replace("\u200F", "");
            Assert.Equal(("1000", "500", "1500", "100 + 50 مجاني", "1350"),
                (Cell("Qty"), Cell("Free"), Cell("Received"), Cell("Returned"), Cell("Returnable")));
            Assert.Contains("100.00", Cell("Price"));
            Assert.Contains("66.66", Cell("Cost"));
            Snap(form, "free-details");
        }

        var table = PrintDocuments.Purchase(services.Purchases.GetById(purchase.Id)!, services.PrintContext).Blocks.OfType<PrintTable>().Single();
        Assert.Contains(table.Columns, c => c.Header == "المجاني");
        Assert.Equal(("100 علبة", "50 علبة"), (table.Rows[0][3], table.Rows[0][4]));
    });

    [Fact]
    public void Reports_ListTheBonusesByMedicineSupplierAndLine() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        Buy(services, supplier.Id, medicine.Id, free: 50, freeFactor: 10);
        services.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = services.RequireUserId(), PaidAmountMinor = 300 * 15_000,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 300, UnitPriceMinor = 15_000 }]
        });
        using var host = new Form { Width = 1500, Height = 1000 };
        var control = new ReportsControl(services) { Dock = DockStyle.Fill };
        host.Controls.Add(control);
        host.Show();
        var grid = Flatten(control).OfType<KryptonDataGridView>().Single();
        string Cell(string name) => grid.Rows[0].Cells[name].Value?.ToString() ?? "";
        for (var report = 9; report <= 11; report++)
        {
            control.ShowReport(report);
            Application.DoEvents();
            Assert.Equal(("1000", "500", "1500"), (Cell("Purchased"), Cell("Free"), Cell("Received")));
            Assert.Contains("50,000.00", Cell("Bonus"));
            if (report == 9)
            {
                Assert.Contains("66.66", Cell("Cost"));
                Assert.Contains("25,002.00", Cell("Profit"));
            }
            Snap(host, "free-report-" + report);
            Snap(grid.Parent!, "free-table-" + report);
        }
        control.ShowReport(4);
        Assert.Equal(("1000", "500"), (Cell("Units"), Cell("Free")));
    });

    [Fact]
    public void Reports_ListQuickReturns_AndReturnsToSuppliers() => Run(services =>
    {
        var (supplier, medicine) = Seed(services);
        var user = services.RequireUserId();
        var purchase = Buy(services, supplier.Id, medicine.Id, free: 50, freeFactor: 10);
        services.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id, ActingUserId = user, ClientRequestId = "r1", Reason = "قريب الانتهاء",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = purchase.Items[0].Id, Quantity = 100, FreeQuantity = 50 }]
        });
        services.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = user, PaidAmountMinor = 5 * 15_000,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 5, UnitPriceMinor = 15_000 }]
        });
        services.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = user, ClientRequestId = "q1", Reason = "العميل غيّر رأيه", RefundMethod = PaymentMethods.Cash,
            Lines =
            [
                new QuickSaleReturnMedicineRequest
                {
                    MedicineId = medicine.Id, ResellableQuantity = 1, WriteOffQuantity = 2, WriteOffReason = SaleReturnWriteOffReasons.Damaged
                }
            ]
        });

        using var host = new Form { Width = 1500, Height = 1000 };
        var control = new ReportsControl(services) { Dock = DockStyle.Fill };
        host.Controls.Add(control);
        host.Show();
        var grid = Flatten(control).OfType<KryptonDataGridView>().Single();
        string Cell(int row, string name) => grid.Rows[row].Cells[name].Value?.ToString() ?? "";

        control.ShowReport(12);
        Application.DoEvents();
        Assert.Equal(2, grid.Rows.Count);
        Assert.Equal(["1 قابلة للبيع", "2 غير قابلة للبيع · تالف"],
            Enumerable.Range(0, 2).Select(i => Cell(i, "Qty") + " " + Cell(i, "State")).Order(StringComparer.Ordinal));
        Assert.Equal("العميل غيّر رأيه", Cell(0, "Reason"));
        Snap(host, "returns-quick");
        Snap(grid.Parent!, "returns-quick-table");

        control.ShowReport(13);
        Application.DoEvents();
        Assert.Single(grid.Rows.Cast<DataGridViewRow>());
        Assert.Equal(("150", "50", "خصم من الدين", "مرتجع"), (Cell(0, "Qty"), Cell(0, "Free"), Cell(0, "Settled"), Cell(0, "Kind")));
        Assert.Equal(purchase.InvoiceNumber, Cell(0, "Invoice"));
        Assert.Contains("10,000.00", Cell(0, "Value"));
        Snap(host, "returns-supplier");
        Snap(grid.Parent!, "returns-supplier-table");
    });

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static (Supplier, Medicine) Seed(AppServices services)
    {
        var user = services.RequireUserId();
        var supplier = services.Suppliers.Save(new Supplier { Name = "شركة الندى للأدوية" }, user);
        var medicine = services.Medicines.Save(new Medicine { ArabicName = "بنادول", SalePriceMinor = 15_000, DefaultPurchasePriceMinor = 10_000 }, user);
        services.MedicineUnits.ReplaceForMedicine(medicine.Id, [("علبة", 10)], user);
        return (supplier, medicine);
    }

    /// <summary>100 boxes of ten at 1,000.00 a box, and free units on top.</summary>
    private static Purchase Buy(AppServices services, string supplierId, string medicineId, int free, int freeFactor) =>
        services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId, RecordedByUserId = services.RequireUserId(),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicineId, BatchNumber = "B1", ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = 100, UnitCostMinor = 100_000, PackagingUnitNameAr = "علبة", PackagingFactor = 10,
                    FreeQuantity = free, FreeUnitFactor = freeFactor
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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_free_goods_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار البضاعة المجانية.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(dbPath + suffix); } catch (IOException) { }
    }
}
