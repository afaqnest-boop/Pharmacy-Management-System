using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Reflection;
using System.Text.RegularExpressions;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>Presses the real print button of every report screen and looks at the pages that come out.</summary>
public sealed partial class ReportPrintingTests
{
    private const string PdfPrinter = "Microsoft Print to PDF";

    [Fact]
    public void EveryReport_PrintsInBlackAndWhite_WithoutTheSummaryBoxes() => Run(services =>
    {
        var printed = PrintEverything(services);
        foreach (var (name, sheet) in printed)
            SavePages(name, sheet);
        foreach (var (name, sheet) in printed)
        {
            AssertMonochrome(name, sheet);
            // The closing of a shift is a document of figures without a table.
            if (sheet.Blocks.OfType<PrintTable>().LastOrDefault() is not { } table)
                continue;
            var pages = PrintedLines.Drawn(sheet);

            // The title and what belongs to it, then the table: no totals or counts between them.
            var intro = sheet.Blocks.TakeWhile(b => b is not PrintTable).ToList();
            Assert.All(intro, b => Assert.True(b is PrintNote or PrintFields, $"{name}: {b.GetType().Name}"));
            var said = Plain(string.Join("\n", intro.SelectMany(b => b.TextLines())));
            Assert.False(AmountOrCount().IsMatch(said), $"{name}: {said}");
            Assert.Contains(pages[0], l => sheet.Title.StartsWith(l.Text.Split(' ')[0], StringComparison.Ordinal));

            // Every page repeats the headings, and every row is there.
            Assert.All(pages, p => Assert.Contains(p, l => l.Text == Plain(table.Columns[0].Header) || Plain(table.Columns[0].Header).StartsWith(l.Text, StringComparison.Ordinal)));
            var (width, height) = PrintedLines.Content(sheet);
            Assert.All(pages.SelectMany(p => p), l => Assert.True(
                l.Place.Left >= -1 && l.Place.Right <= width + 1 && l.Place.Bottom <= height + 1, $"{name}: {l.Text} {l.Place}"));
            for (var i = 0; i < pages.Count; i++)
                Assert.Contains(pages[i], l => l.Text == $"صفحة {i + 1} من {pages.Count}");
        }
        Assert.Contains(printed, p => p.Name == "reports-08" && PrintedLines.Drawn(p.Sheet).Count > 1);
        Assert.Equal(InventoryReportCatalog.All.Count + 2, printed.Count(p => p.Name.StartsWith("stock-", StringComparison.Ordinal)));
    });

    // ── Printing ────────────────────────────────────────────────────────────

    private static List<(string Name, PrintSheet Sheet)> PrintEverything(AppServices services)
    {
        var printed = new List<(string, PrintSheet)>();
        var current = "";
        PrintPreviewForm.ShowForTests = sheet => printed.Add((current, sheet));
        try
        {
            void Press(string name, Control root, string button, int nth = 0)
            {
                current = name;
                var before = printed.Count;
                // Without a message loop DoEvents takes the context away, and the notification log would finish on another thread.
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                Click(Flatten(root).OfType<KryptonButton>().Where(b => b.Text.Contains(button)).ElementAt(nth));
                for (var i = 0; i < 300 && printed.Count == before; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Assert.True(printed.Count == before + 1, $"{name}: nothing was printed");
            }
            void Open(Control control, Action<Control> use)
            {
                using var host = control as Form ?? new Form { Width = 1500, Height = 1000 };
                if (control != host)
                {
                    control.Dock = DockStyle.Fill;
                    host.Controls.Add(control);
                }
                AppTheme.PolishText(host);
                host.Show();
                (control as IRefreshableScreen)?.RefreshData();
                (control as PurchaseLogPanel)?.Reload();
                Application.DoEvents();
                use(control);
            }

            Open(new ReportsControl(services), c =>
            {
                for (var i = 0; i < ReportTypeChooser.Titles.Length; i++)
                {
                    ((ReportsControl)c).ShowReport(i);
                    Application.DoEvents();
                    if (i == 8)
                        SaveScreen("reports-08", c.FindForm()!);
                    Press($"reports-{i:00}", c, "طباعة التقرير");
                }
            });
            Open(new InventoryReportsControl(services), c =>
            {
                var reports = (InventoryReportsControl)c;
                var medicine = services.Reports.GetStockItems().Values.First(i => i.Name.Contains("Augmentin")).MedicineId;
                void Loaded()
                {
                    var end = DateTime.UtcNow.AddSeconds(15);
                    while (reports.Loading && DateTime.UtcNow < end)
                    {
                        Application.DoEvents();
                        Thread.Sleep(5);
                    }
                }
                void Show(string name)
                {
                    Loaded();
                    SaveScreen(name, c.FindForm()!);
                    Press(name, c, "طباعة التقرير");
                }
                for (var i = 0; i < InventoryReportCatalog.All.Count; i++)
                {
                    if (InventoryReportCatalog.All[i].Kind == InventoryReportKind.Statement)
                        reports.ShowStatement(medicine);
                    else
                        reports.ShowReport(i);
                    Show($"stock-{i:00}");
                }
                reports.ShowReport(0);
                reports.ChooseForTests("العرض", 1);
                Show("stock-00-batches");
                reports.ShowReport(1);
                reports.ChooseForTests("العرض", 1);
                Show("stock-01-categories");
            });
            Open(new AccountingControl(services), c =>
            {
                for (var i = 0; i < AccountingControl.ReportTitles.Length; i++)
                {
                    ((AccountingControl)c).ShowReport(i);
                    Application.DoEvents();
                    if (i == 0)
                        SaveScreen("accounting-00", c.FindForm()!);
                    Press($"accounting-{i:00}", c, "طباعة التقرير");
                }
                Press("accounting-ledger", c, "طباعة السجل");
                Press("accounting-period", c, "طباعة كشف الفترة");
            });
            Open(new FinancialAccountsPanel(services), c =>
            {
                ((FinancialAccountsPanel)c).RefreshData();
                Application.DoEvents();
                Press("account-statement", c, "طباعة الكشف");
            });
            Open(new FinancialTransfersPanel(services), c => { ((FinancialTransfersPanel)c).RefreshData(); Press("transfers", c, "طباعة السجل"); });
            Open(new CashboxControl(services), c =>
            {
                SaveScreen("cashbox", c.FindForm()!);
                Press("cashbox", c, "طباعة الكشف");
            });
            Open(new CustomersControl(services), c => Press("customers", c, "طباعة"));
            Open(new SuppliersControl(services), c => Press("suppliers", c, "طباعة"));
            Open(new InventoryControl(services), c => Press("inventory", c, "طباعة"));
            Open(new ReturnsLogControl(services), c => Press("returns-log", c, "طباعة"));
            Open(new SalesHistoryPanel(services), c => Press("sales-log", c, "طباعة السجل"));
            Open(new PurchaseLogPanel(services), c => Press("purchase-log", c, "طباعة السجل"));
            Open(new SaleShortagesControl(services), c => Press("shortages", c, "طباعة"));
            Open(new ShiftReportsPanel(services, manager: true), c =>
            {
                var panel = (ShiftReportsPanel)c;
                panel.RefreshData();
                for (var i = 0; i < CashierShiftReports.ManagerTitles.Length; i++)
                {
                    panel.SelectReportForTests(CashierShiftReports.ManagerTitles[i]);
                    Application.DoEvents();
                    Press($"shifts-{i}", c, "طباعة");
                }
            });
            Open(new InventoryCountControl(services), c =>
            {
                var counts = (InventoryCountControl)c;
                Press("count-sessions", c, "طباعة", nth: Flatten(c).OfType<KryptonButton>().Where(b => b.Text.Contains("طباعة")).ToList().FindIndex(b => b.Text == "طباعة"));
                counts.SelectSessionForTests(services.InventoryCounts.ListSessions()[0].Id);
                current = "count-sheet";
                ReportExportHelper.PrintTablePreview(counts.BuildBlankCountSheetForTests(), services.PrintContext);
                current = "count-report";
                ReportExportHelper.PrintTablePreview(counts.BuildCountVarianceReportForTests(false), services.PrintContext);
            });

            var customer = services.Customers.Search("").MaxBy(c => services.CustomerAccounts.GetAccount(c.Id).Payments.Count)!;
            var supplier = services.Suppliers.GetAll().MaxBy(s => services.SupplierAccounts.GetAccount(s.Id).Purchases.Count)!;
            foreach (var isSupplier in new[] { false, true })
            {
                var party = isSupplier ? "supplier" : "customer";
                Open(new PartyStatementPanel(services, isSupplier, isSupplier ? supplier.Id : customer.Id), c =>
                {
                    ((PartyStatementPanel)c).SetPeriodForTests(DateTime.Today.AddDays(-60), DateTime.Today);
                    SaveScreen(party + "-statement", c.FindForm()!);
                    Press(party + "-statement", c, "طباعة الكشف");
                });
                Open(isSupplier ? new SupplierAccountForm(services, supplier.Id) : new CustomerAccountForm(services, customer.Id), c =>
                {
                    Press(party + "-outstanding", c, "طباعة المستحقات");
                    Press(party + "-invoices", c, "طباعة السجل");
                    Press(party + "-payments", c, "طباعة السجل", nth: 1);
                });
            }
            Open(new CustomerDebtReportsForm(services), c =>
            {
                Press("debts-aging", c, "طباعة");
                Flatten(c).OfType<PharmacyTabHost>().First().SelectPage(1);
                Application.DoEvents();
                SaveScreen("debts-collections", c.FindForm()!);
                Press("debts-collections", c, "طباعة");
            });
            printed.Add(("shift-closing", PrintDocuments.ShiftClosing(
                services.CashierShifts.ListShifts(services.CurrentUser!, new CashierShiftQuery())[0], PrintedLines.Context(thermal: false))));
            Open(new NotificationCenterForm(services), c => Press("notifications", c, "طباعة السجل"));
            Open(new StockWriteOffLogForm(services), c => Press("write-offs", c, "طباعة"));
            Open(new UserActivityForm(services), c => Press("activity", c, "طباعة"));
        }
        finally
        {
            PrintPreviewForm.ShowForTests = null;
        }
        return printed;
    }

    // ── Pages ───────────────────────────────────────────────────────────────

    /// <summary>The pages as the preview window gets them.</summary>
    private static List<Bitmap> Preview(PrintSheet sheet, float scale)
    {
        var controller = new PreviewPrintController { UseAntiAlias = true };
        using var document = new SheetPrintDocument(sheet) { PrintController = controller };
        document.Print();
        return controller.GetPreviewPageInfo().Select(page =>
        {
            var bitmap = new Bitmap((int)(page.PhysicalSize.Width * scale), (int)(page.PhysicalSize.Height * scale));
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.White);
            g.DrawImage(page.Image, 0, 0, bitmap.Width, bitmap.Height);
            page.Image.Dispose();
            return bitmap;
        }).ToList();
    }

    private static void AssertMonochrome(string name, PrintSheet sheet)
    {
        foreach (var page in Preview(sheet, 1f))
        {
            using (page)
            {
                var data = page.LockBits(new Rectangle(Point.Empty, page.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var pixels = new int[data.Stride / 4 * data.Height];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                page.UnlockBits(data);
                var dark = 0;
                foreach (var pixel in pixels)
                {
                    int r = pixel >> 16 & 255, green = pixel >> 8 & 255, b = pixel & 255;
                    // The message is built only when it is needed: a page has a million pixels.
                    if (Math.Max(r, Math.Max(green, b)) - Math.Min(r, Math.Min(green, b)) > 6)
                        Assert.Fail($"{name}: colour {r},{green},{b}");
                    if (green < 230)
                        dark++;
                }
                Assert.True(dark < pixels.Length * 0.2, $"{name}: {100.0 * dark / pixels.Length:0}% of the page is inked");
            }
        }
    }

    /// <summary>Pages and a real PDF for a person to look at; only when a folder is named.</summary>
    private static void SavePages(string name, PrintSheet sheet)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_PRINT_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        var pages = Preview(sheet, 1.2f);
        for (var i = 0; i < pages.Count; i++)
        {
            if (i < 2 || i == pages.Count - 1)
                pages[i].Save(Path.Combine(folder, $"{name}-p{i + 1}.png"));
            pages[i].Dispose();
        }
        if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(PdfPrinter))
            return;
        using var document = new SheetPrintDocument(sheet, PdfPrinter) { PrintController = new StandardPrintController() };
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = Path.Combine(folder, name + ".pdf");
        document.Print();
    }

    private static void SaveScreen(string name, Control screen)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_PRINT_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = new Bitmap(screen.Width, screen.Height);
        screen.DrawToBitmap(bitmap, new Rectangle(Point.Empty, screen.Size));
        bitmap.Save(Path.Combine(folder, $"screen-{name}.png"));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    [GeneratedRegex(@"\d\.\d{2}(?!\d)|(?<!\p{L})(عدد|العدد|إجمالي|الإجمالي)")]
    private static partial Regex AmountOrCount();

    private static string Plain(string text) => PopupStyle.Plain(text).Replace('\u00A0', ' ');

    // PerformClick does nothing on a tab that is not in front.
    private static void Click(Control button) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    /// <summary>On top of the demo data: many collections, a closed shift, a count, a write-off and a transfer.</summary>
    private static void AddRecords(AppServices services)
    {
        var admin = services.CurrentUser!;
        var customer = services.Customers.Save(new Customer { Name = "سالم العولقي (Salem Trading Est.)", Phone = "777123456" }, admin.Id);
        var medicine = services.Medicines.Save(new Medicine
        {
            ArabicName = "أموكسيسيلين مع حمض الكلافولانيك Augmentin 1g أقراص مغلفة", SalePriceMinor = 150_000, DefaultPurchasePriceMinor = 90_000
        }, admin.Id);
        var batch = services.Medicines.AddOrAdjustBatch(medicine.Id, "LOT-2026-A1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 500, 90_000,
            StockMovementTypes.Adjustment, null, admin.Id);
        var debt = services.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id, CustomerId = customer.Id, PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 100, UnitPriceMinor = 150_000 }]
        });
        for (var i = 1; i <= 60; i++)
            services.CustomerAccounts.CollectPayment(new CustomerPaymentRequest
            {
                CustomerId = customer.Id, AmountMinor = 100_000 + i * 1_250, RecordedByUserId = admin.Id, ClientRequestId = $"print-{i}",
                Allocations = [new CustomerPaymentAllocationRequest { SaleId = debt.Id, AmountMinor = 100_000 + i * 1_250 }],
                Notes = i % 7 == 0 ? "دفعة على الحساب بموجب إشعار رقم REF-2026/00" + i : null
            });

        // One medicine for each list the demo data leaves empty: not selling and brought with free units, low, and out of stock.
        Medicine Short(string name) => services.Medicines.Save(new Medicine
        {
            ArabicName = name, SalePriceMinor = 20_000, DefaultPurchasePriceMinor = 10_000, ReorderLevel = 10
        }, admin.Id);
        var idle = Short("شراب لا يباع");
        var supplier = services.Suppliers.GetAll()[0];
        foreach (var days in new[] { 200, 0 })
            services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id, RecordedByUserId = admin.Id, PaidAmountMinor = 0,
                PurchaseDateUtcOverride = DateTime.UtcNow.AddDays(-days),
                Items = [new PurchaseCreateItemRequest { MedicineId = idle.Id, BatchNumber = "IDLE-" + days, ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), Quantity = 100, FreeQuantity = 50, UnitCostMinor = 100_000 }]
            });
        services.Medicines.AddOrAdjustBatch(Short("أقراص ناقصة").Id, "LOW", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 4, 10_000, StockMovementTypes.Adjustment, null, admin.Id);
        Short("مرهم نفد");

        using (var form = new StockWriteOffForm(services, medicine, batch.Id))
        {
            form.Show();
            form.SaveForTests(2, "تالف", "انكسرت العلبة");
        }

        var cashier = services.Users.Create("print-ui", "1234", "أحمد الكاشير", UserRoles.Cashier, actingUserId: admin.Id);
        var box = services.CashierShifts.CreateBox(new CashierBoxCreateRequest { NameAr = "صندوق أحمد", CurrencyCode = Money.DefaultSymbol, ActingUserId = admin.Id });
        services.CashierShifts.Assign(box.Id, cashier.Id, admin);
        services.CashierShifts.SetActivated(cashier.Id, true, admin);
        services.CashierShifts.MoveFloat(new CashierFloatRequest { BoxId = box.Id, AmountMinor = 20_000, ActingUserId = admin.Id });
        var shift = services.CashierShifts.OpenShift(cashier, "print-shift");
        services.CashierShifts.Approve(new HandoverApproveRequest
        {
            HandoverId = services.CashierShifts.CloseShift(new ShiftCloseRequest
            {
                ShiftId = shift.Id, ActingUserId = cashier.Id,
                Lines = shift.Boxes.Select(b => new ShiftCountLine { BoxId = b.BoxId, CountedMinor = b.ExpectedMinor - 5_000, Reason = "عجز" }).ToList()
            }).Handover!.Id,
            ActingUserId = admin.Id
        });

        var cash = services.FinancialAccounts.List(admin).First(a => a.BalanceMinor > 100_000 && !a.IsForeign);
        var bank = services.FinancialAccounts.Create(new FinancialAccountCreateRequest { NameAr = "بنك الكريمي Kuraimi Bank", Kind = FinancialAccountKinds.Bank, ClientRequestId = "print-bank", ActingUserId = admin.Id });
        services.FinancialTransfers.Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = cash.Id, ToFinancialAccountId = bank.Id, AmountMinor = 50_000, ClientRequestId = "print-transfer", ActingUserId = admin.Id
        });

        var session = services.InventoryCounts.Start(new InventoryCountStartRequest { Name = "جرد نهاية العام", CreatedByUserId = admin.Id });
        foreach (var line in session.Lines.Take(3))
        {
            services.InventoryCounts.ArmLine(session.Id, line.Id, admin.Id);
            services.InventoryCounts.AcceptLineEdit(session.Id, line.Id, line.DisplayBookQty + 1, null, admin.Id);
        }
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_print_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                DemoSeedService.Run(dbPath);
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.GetAll().First(u => u.Role == UserRoles.Admin);
                AddRecords(services);
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(8)), "انتهت مهلة اختبار الطباعة.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(dbPath + suffix); } catch (IOException) { }
    }
}
