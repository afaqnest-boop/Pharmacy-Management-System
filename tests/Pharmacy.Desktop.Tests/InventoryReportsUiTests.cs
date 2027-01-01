using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class InventoryReportsUiTests
{
    [Fact]
    public void EveryReport_IsReachable_WithItsOwnFiltersOnly()
    {
        Run(services =>
        {
            Stock(services, "أموكسيسيلين", "A", 20);
            Open(services, reports =>
            {
                Assert.Equal(15, InventoryReportCatalog.All.Count);
                for (var i = 0; i < InventoryReportCatalog.All.Count; i++)
                {
                    reports.ShowReport(i);
                    Loaded(reports);
                    var report = InventoryReportCatalog.All[i];
                    Assert.Same(report, reports.ShownForTests!.Report);
                    Assert.NotEmpty(reports.ResultForTests!.Columns);
                    Assert.Equal(report.Filters.HasFlag(InventoryFilters.Period), Flatten(reports).OfType<DateRangeFilter>().Single().Visible);
                    var shown = Flatten(reports).OfType<KryptonComboBox>().Where(c => c.Visible).Select(c => c.AccessibleName).ToList();
                    Assert.Equal(report.Filters.HasFlag(InventoryFilters.Supplier), shown.Contains("المورد"));
                    Assert.Equal(report.Filters.HasFlag(InventoryFilters.Expiry), shown.Contains("فترة الصلاحية"));
                    Assert.Equal(report.Filters.HasFlag(InventoryFilters.Medicine), shown.Contains("الدواء"));
                }
            });
        });
    }

    [Fact]
    public void Filters_Search_AndSorting_NarrowTheRows()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!.Id;
            var (first, second) = (services.Suppliers.Save(new Supplier { Name = "مورد أول" }, admin), services.Suppliers.Save(new Supplier { Name = "مورد ثانٍ" }, admin));
            var amox = Medicine(services, "أموكسيسيلين", "مضاد حيوي");
            var para = Medicine(services, "باراسيتامول", "مسكن");
            Receive(services, first, amox, "LOT-A", 30, 20);
            Receive(services, second, para, "LOT-B", 5, 400);
            services.Medicines.AddOrAdjustBatch(para.Id, "OLD", Day(-2), 9, 100, StockMovementTypes.Adjustment, null, admin);
            Open(services, reports =>
            {
                List<string?> Names() { Loaded(reports); return reports.ResultForTests!.Lines.Select(l => l.MedicineId).ToList(); }

                reports.ShowReport(0);
                Assert.Equal(2, Names().Count);
                // Typed without the hamza, by code, and by batch number.
                reports.SearchForTests("اموكسي");
                Assert.Equal([amox.Id], Names());
                reports.SearchForTests(services.Medicines.GetById(para.Id)!.Code!);
                Assert.Equal([para.Id], Names());
                reports.SearchForTests("LOT-B");
                Assert.Equal([para.Id], Names());
                reports.SearchForTests("");
                reports.ChooseForTests("الفئة", "مضاد حيوي");
                Assert.Equal([amox.Id], Names());
                reports.ChooseForTests("الفئة", null);
                reports.ChooseForTests("المورد", second.Id);
                Assert.Equal([para.Id], Names());
                reports.ChooseForTests("المورد", null);
                reports.ChooseForTests("حالة المخزون", "expired");
                Assert.Equal([para.Id], Names());
                reports.ChooseForTests("حالة المخزون", null);

                Loaded(reports);
                reports.SortForTests("Sellable");
                Assert.Equal([para.Id, amox.Id], Names());
                reports.SortForTests("Sellable");
                Assert.Equal([amox.Id, para.Id], Names());

                reports.ShowReport(4);
                Assert.Equal(3, Names().Count);
                reports.ChooseForTests("فترة الصلاحية", -1);
                Assert.Equal("OLD", Assert.Single(Rows(reports)).Values[2]);
                reports.ChooseForTests("فترة الصلاحية", 30);
                Assert.Equal([amox.Id], Names());
                reports.ChooseForTests("فترة الصلاحية", 181);
                Assert.Equal([para.Id], Names());

                reports.ShowReport(5);
                Assert.Equal(3, Names().Count);
                reports.ChooseForTests("نوع الحركة", StockMovementTypes.Adjustment);
                Assert.Equal([para.Id], Names());
                reports.SetPeriodForTests(DateTime.Today.AddDays(-9), DateTime.Today.AddDays(-1));
                Assert.Empty(Names());
            });
        });
    }

    [Fact]
    public void Totals_AndExport_CarryTheRealFigures()
    {
        Run(services =>
        {
            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد العروض" }, services.CurrentUser!.Id);
            var medicine = Medicine(services, "صنف العرض", "عروض");
            Receive(services, supplier, medicine, "FREE-1", 100, 300, free: 50, cost: 100_000);
            Open(services, reports =>
            {
                reports.ShowReport(14);
                Loaded(reports);
                object? Value(string key) => Assert.Single(reports.ResultForTests!.Lines).Values[reports.ResultForTests.Columns.ToList().FindIndex(c => c.Key == key)];
                Assert.Equal((100L, 50L, 150L, 10_000_000L), (Value("Purchased"), Value("Free"), Value("Received"), Value("Value")));

                var table = reports.ExportForTests();
                var row = Assert.Single(table.Rows);
                Assert.Equal("100000.00", row[table.Columns.ToList().FindIndex(c => c.Header.StartsWith("القيمة المستحقة", StringComparison.Ordinal))]);
                Assert.Contains("666.66", row);
                Assert.Contains("FREE-1", row);
                Assert.Equal(row.Count, table.TotalsRow!.Count);

                reports.ShowReport(1);
                Loaded(reports);
                var result = reports.ResultForTests!;
                Assert.Equal(services.Reports.GetInventoryValueMinor(), result.Totals[result.Columns.ToList().FindIndex(c => c.Key == "Value")]);
            });
        });
    }

    [Fact]
    public void LongReport_ShowsOnePageAtATime_AndPrintsAll()
    {
        Run(services =>
        {
            for (var i = 0; i < 130; i++)
                Stock(services, $"دواء {i:000}", "L", 5);
            Open(services, reports =>
            {
                reports.ShowReport(0);
                Loaded(reports);
                Assert.Equal(130, reports.ResultForTests!.Lines.Count);
                var grid = Flatten(reports).OfType<KryptonDataGridView>().Single();
                Assert.InRange(grid.Rows.Count, 1, 129);
                Assert.Equal(130, reports.ExportForTests().Rows.Count);
            });
        });
    }

    [Fact]
    public void Rows_LeadToTheExactRecord_AndMarkIt()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!.Id;
            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد" }, admin);
            var other = Stock(services, "صنف آخر", "O-1", 50);
            var medicine = Medicine(services, "الصنف المطلوب", "فئة");
            var purchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id, RecordedByUserId = admin, PaidAmountMinor = 0,
                Items = [Line(other, "O-2", 5), Line(medicine, "M-1", 40)]
            });
            var sale = services.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin, PaidAmountMinor = 5_000,
                Items = [Sold(other, 2), Sold(medicine, 3)]
            });
            services.SalesCheckout.PostSaleReturn(new SaleReturnRequest
            {
                SaleId = sale.Id, ActingUserId = admin, ClientRequestId = "nav", Reason = "زائد", RefundMethod = "Cash",
                Lines = services.SalesCheckout.GetById(sale.Id)!.Items.Select(i => new SaleReturnQuantityRequest { SaleItemId = i.Id, ResellableQuantity = 1 }).ToList()
            });
            var batch = services.Medicines.GetBatchesForMedicine(medicine.Id).Single();
            services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
            {
                PurchaseId = purchase.Id, ActingUserId = admin, ClientRequestId = "sup", Reason = "زائد",
                Lines = purchase.Items.Where(i => i.MedicineId == medicine.Id).Select(i => new PurchaseReturnQuantityRequest { PurchaseItemId = i.Id, Quantity = 2 }).ToList()
            });
            var session = services.InventoryCounts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = admin });
            var counted = session.Lines.Single(l => l.BatchId == batch.Id);
            services.InventoryCounts.ArmLine(session.Id, counted.Id, admin);
            services.InventoryCounts.AcceptLineEdit(session.Id, counted.Id, counted.DisplayBookQty - 1, null, admin);
            services.InventoryCounts.Complete(session.Id, admin);
            services.Medicines.AddOrAdjustBatch(medicine.Id, "M-1", batch.ExpiryDate, -1, 100, StockMovementTypes.Adjustment, "تسوية", admin);

            using var main = ShowMain(services);
            InventoryReportsControl Reports()
            {
                main.NavigateTo(AppNavKeys.InventoryReports);
                var screen = Assert.IsType<InventoryReportsControl>(main.ScreenForTests);
                screen.ShowStatement(medicine.Id);
                Loaded(screen);
                return screen;
            }
            Snap(Reports().FindForm()!, "statement");
            Assert.Equal(6, Reports().ResultForTests!.Lines.Count);

            foreach (var (type, screen, dialog) in new[]
                     {
                         (StockMovementTypes.PurchaseIn, AppNavKeys.Purchases, typeof(PurchaseDetailForm)),
                         (StockMovementTypes.SaleOut, AppNavKeys.SalesLog, typeof(InvoiceDetailForm)),
                         (StockMovementTypes.SaleReturnIn, AppNavKeys.ReturnsLog, typeof(ReturnsLogDetailForm)),
                         (StockMovementTypes.PurchaseReturnOut, AppNavKeys.ReturnsLog, typeof(ReturnsLogDetailForm))
                     })
            {
                var opened = OpenDialog(() => Press(Reports(), InventoryReportRules.MovementLabel(type), "فتح السجل"), form => AssertMarked("الصنف المطلوب", form, type));
                Assert.Equal((dialog, screen), (opened.GetType(), main.ActiveScreenForTests));
            }

            var statement = Reports();
            Press(statement, session.SessionNumber, "فتح السجل");
            Assert.Equal(AppNavKeys.InventoryCount, main.ActiveScreenForTests);
            Assert.Equal(session.Id, Assert.IsType<InventoryCountControl>(main.ScreenForTests).ActiveSessionIdForTests);
            AssertMarked("الصنف المطلوب", main, "count");

            Press(Reports(), "ADJ", "فتح السجل");
            var inventory = Assert.IsType<InventoryControl>(main.ScreenForTests);
            Assert.Equal((medicine.Id, batch.Id), (inventory.SelectedMedicineIdForTests, inventory.SelectedBatchIdForTests));
            AssertMarked("M-1", main, "batch");
            main.Close();
        });
    }

    [Fact]
    public void Access_FollowsTheRole_AndTheScreenOfEachRecord()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!.Id;
            var medicine = Stock(services, "دواء", "D-1", 20);
            services.Sales.CompleteSale(new SaleCheckoutRequest { CashierUserId = admin, PaidAmountMinor = 1_000, Items = [Sold(medicine, 1)] });

            // An assistant manager with the reports only: the report opens, the invoice behind it does not.
            var assistant = services.Users.Create("asst", "1234", "مساعد", UserRoles.AssistantManager,
                allowedTabs: AppNavKeys.Serialize([AppNavKeys.InventoryReports]), actingUserId: admin);
            services.CurrentUser = assistant;
            using (var main = ShowMain(services))
            {
                main.NavigateTo(AppNavKeys.InventoryReports);
                var reports = Assert.IsType<InventoryReportsControl>(main.ScreenForTests);
                reports.ShowStatement(medicine.Id);
                Loaded(reports);
                var messages = new List<string>();
                main.SearchMessageForTests = messages.Add;
                Press(reports, InventoryReportRules.MovementLabel(StockMovementTypes.SaleOut), "فتح السجل");
                Assert.Equal([AccessPolicy.DeniedMessage], messages);
                Assert.Equal(AppNavKeys.InventoryReports, main.ActiveScreenForTests);
                main.Close();
            }

            var cashier = services.Users.Create("cash", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: admin);
            cashier.AllowedTabs = AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.InventoryReports]);
            services.CurrentUser = cashier;
            Assert.False(services.CanOpenScreen(AppNavKeys.InventoryReports));
            Assert.Throws<UnauthorizedAccessException>(() => new InventoryReportsControl(services));
        });
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static IReadOnlyList<InventoryReportLine> Rows(InventoryReportsControl reports)
    {
        Loaded(reports);
        return reports.ResultForTests!.Lines;
    }

    private static void Open(AppServices services, Action<InventoryReportsControl> use)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var host = new Form { Width = 1500, Height = 1000 };
        var reports = new InventoryReportsControl(services);
        host.Controls.Add(reports);
        host.Show();
        reports.RefreshData();
        Loaded(reports);
        use(reports);
    }

    private static MainForm ShowMain(AppServices services)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var main = new MainForm(services) { SearchMessageForTests = message => throw new InvalidDataException(message) };
        main.Show();
        Application.DoEvents();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        return main;
    }

    private static void Loaded(InventoryReportsControl reports)
    {
        var end = DateTime.UtcNow.AddSeconds(15);
        while (reports.Loading)
        {
            Assert.True(DateTime.UtcNow < end, "التقرير لم يكتمل.");
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Application.DoEvents();
    }

    /// <summary>Selects the row that holds this text and presses a button of the screen.</summary>
    private static void Press(InventoryReportsControl reports, string text, string button)
    {
        var grid = Flatten(reports).OfType<KryptonDataGridView>().Single();
        var row = grid.Rows.Cast<DataGridViewRow>().First(r => r.Cells.Cast<DataGridViewCell>().Any(c => c.Value?.ToString()?.Contains(text) == true));
        grid.ClearSelection();
        row.Selected = true;
        AttentionFlash.LastForTests = null;
        var found = Flatten(reports).OfType<KryptonButton>().Single(b => b.Text.Contains(button));
        Assert.True(found.Enabled);
        found.PerformClick();
        Application.DoEvents();
    }

    private static Form OpenDialog(Action open, Action<Form> check)
    {
        Form? dialog = null;
        Exception? failure = null;
        using var timer = new System.Windows.Forms.Timer { Interval = 200 };
        timer.Tick += (_, _) =>
        {
            if (Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal) is not { } form)
                return;
            timer.Stop();
            dialog = form;
            try { check(form); }
            catch (Exception ex) { failure = ex; }
            form.Close();
        };
        timer.Start();
        open();
        Assert.True(failure is null, failure?.ToString());
        return dialog ?? throw new InvalidOperationException("لم تُفتح نافذة.");
    }

    private static void AssertMarked(string text, Form form, string name)
    {
        Snap(form, "open-" + name);
        var (target, row) = AttentionFlash.LastForTests ?? throw new InvalidOperationException("لا يوجد تمييز.");
        var grid = Assert.IsAssignableFrom<DataGridView>(target);
        Assert.Same(form, grid.FindForm());

        Assert.Contains(grid.Rows[row].Cells.Cast<DataGridViewCell>(), c => c.Value?.ToString()?.Contains(text) == true);
    }

    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, "inventory-" + name + ".png"));
    }

    private static string Day(int fromToday) => DateTime.Today.AddDays(fromToday).ToString("yyyy-MM-dd");

    private static Medicine Medicine(AppServices services, string name, string category) => services.Medicines.Save(
        new Medicine { ArabicName = name, Category = category, SalePriceMinor = 1_000, DefaultPurchasePriceMinor = 500, ReorderLevel = 2 }, services.CurrentUser!.Id);

    private static Medicine Stock(AppServices services, string name, string batch, int quantity)
    {
        var medicine = Medicine(services, name, "عام");
        services.Medicines.AddOrAdjustBatch(medicine.Id, batch, Day(500), quantity, 100, StockMovementTypes.Adjustment, null, services.CurrentUser!.Id);
        return medicine;
    }

    private static SaleCheckoutItemRequest Sold(Medicine medicine, int quantity) =>
        new() { MedicineId = medicine.Id, Quantity = quantity, UnitPriceMinor = 1_000 };

    private static PurchaseCreateItemRequest Line(Medicine medicine, string batch, int quantity, int days = 300, int free = 0, long cost = 500) => new()
    {
        MedicineId = medicine.Id, BatchNumber = batch, ExpiryDate = Day(days), Quantity = quantity, FreeQuantity = free, UnitCostMinor = cost
    };

    private static void Receive(AppServices services, Supplier supplier, Medicine medicine, string batch, int quantity, int days, int free = 0, long cost = 500) =>
        services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = services.CurrentUser!.Id, PaidAmountMinor = 0,
            Items = [Line(medicine, batch, quantity, days, free, cost)]
        });

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.OfType<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_inventory_reports_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة الاختبار.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
    }
}
