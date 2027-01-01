using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>The preview of every document: its paper, and the files it can be saved as.</summary>
public sealed class SheetExportTests
{
    private static readonly SheetFileKind[] Kinds = Enum.GetValues<SheetFileKind>();

    [Fact]
    public void OfficeDocuments_AreA4_AndReceiptsFollowTheSettings()
    {
        foreach (var thermal in new[] { true, false })
        {
            var context = PrintedLines.Context(thermal);
            var receipt = thermal ? PrintPaper.Thermal80 : PrintPaper.A5;
            Assert.Equal(receipt, PrintDocuments.Sale(new Sale(), context).Paper);
            Assert.Equal(receipt, PrintDocuments.SaleReturn(new ReturnReceiptDocument(), context).Paper);
            Assert.All(new[]
            {
                PrintDocuments.Purchase(Purchase(2), context),
                PrintDocuments.PurchaseReturn(new PurchaseReturnReceiptDocument(), context),
                PrintDocuments.Voucher(new CashVoucherReceiptDocument(), context),
                PrintDocuments.CustomerPayment(new SalePayment(), context),
                PrintDocuments.SupplierPayment(new PurchasePayment(), context),
                PrintDocuments.Transfer(new FinancialTransfer(), context)
            }, sheet =>
            {
                Assert.Equal(PrintPaper.A4, sheet.Paper);
                // An A4 page is never sent to the receipt printer without asking.
                Assert.False(ReceiptPrinter.FitsUsualPrinter(sheet));
            });
        }
        var a4 = PrintedLines.Context(true);
        a4.Settings.PrinterFormat = PrinterFormats.A4;
        Assert.Equal(PrintPaper.A4, PrintDocuments.Sale(new Sale(), a4).Paper);
    }

    [Fact]
    public void Purchase_ShowsThePriceOnA4Only_AndOnlyWhereItExplainsTheTotal()
    {
        var purchase = Purchase(2);
        purchase.Items[1].UnitCostMinor = 1;
        var sheet = PrintDocuments.Purchase(purchase, PrintedLines.Context(true));
        var wide = PrintedLines.Drawn(sheet).SelectMany(p => p).Select(l => l.Text).ToList();
        Assert.Contains("السعر", wide);
        Assert.Contains("12.50", wide);
        Assert.DoesNotContain("0.01", wide);
        foreach (var paper in new[] { PrintPaper.A5, PrintPaper.Thermal80 })
        {
            var narrow = PrintedLines.Drawn(sheet with { Paper = paper }).SelectMany(p => p).Select(l => l.Text).ToList();
            Assert.DoesNotContain("السعر", narrow);
            Assert.DoesNotContain("12.50", narrow);
            Assert.Contains("الإجمالي", narrow);
        }
    }

    [Fact]
    public void EveryDocument_IsSavedInEveryForm() => InFolder(folder =>
    {
        var context = PrintedLines.Context(true);
        var report = PrintDocuments.Report(new ReportTable
        {
            Title = "سجل المشتريات", Subtitle = "الفترة من 2026-12-01 إلى 2026-12-31",
            Columns = [new("الرقم"), new("البيان", 3), new("الباركود"), new("الكمية"), new("المبلغ")],
            Rows = Enumerable.Range(1, 90).Select(i => (IReadOnlyList<string>)[$"PUR-{i:000}", "=1+1", "6291100080012", $"{i}", $"{i * 1000:N0}.00 ر.ي"]).ToList()
        }, context);
        foreach (var (name, sheet, pages) in new[]
                 {
                     ("purchase", PrintDocuments.Purchase(Purchase(6), context), 1),
                     ("roll", PrintDocuments.Purchase(Purchase(6), context) with { Paper = PrintPaper.Thermal80 }, 1),
                     ("report", report, 0)
                 })
        {
            foreach (var kind in Kinds)
            {
                var path = Path.Combine(folder, name + SheetExport.Extension(kind));
                var files = SheetExport.Save(sheet, kind, path);
                Assert.All(files, f => Assert.True(new FileInfo(f).Length > 500, f));
                if (kind != SheetFileKind.Image) Assert.Equal([path], files);
                else if (pages == 1) Assert.Equal([path], files);
                else Assert.True(files.Count > 1 && files.Distinct().Count() == files.Count);
            }

            var pdf = File.ReadAllText(Path.Combine(folder, name + ".pdf"), Encoding.Latin1);
            Assert.StartsWith("%PDF-1.4", pdf);
            var table = int.Parse(pdf[(pdf.LastIndexOf("startxref", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
            Assert.Equal("xref", pdf.Substring(table, 4));
            var offsets = pdf[table..].Split('\n').Where(l => l.EndsWith(" n ")).Select(l => int.Parse(l[..10])).ToList();
            for (var i = 0; i < offsets.Count; i++)
                Assert.StartsWith($"{i + 1} 0 obj", pdf.Substring(offsets[i], 12));
        }

        var cells = Entry(folder, "purchase.xlsx", "xl/worksheets/sheet1.xml");
        XNamespace xl = cells.Root!.Name.Namespace;
        Assert.Equal("1", (string?)cells.Descendants(xl + "sheetView").Single().Attribute("rightToLeft"));
        var numbers = cells.Descendants(xl + "v").Select(v => v.Value).ToList();
        Assert.Contains("12.50", numbers);
        Assert.Contains("750.00", numbers);
        Assert.Contains("دواء رقم 1", cells.Descendants(xl + "t").Select(t => t.Value));
        var listed = Entry(folder, "report.xlsx", "xl/worksheets/sheet1.xml");
        Assert.Equal(90, listed.Descendants(xl + "t").Count(t => t.Value == "6291100080012"));
        Assert.Empty(listed.Descendants(xl + "f"));

        var text = string.Concat(Entry(folder, "purchase.docx", "word/document.xml").Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value));
        Assert.Contains("PUR-D01-2026-000015", text);
        Assert.Contains("شركة الدواء", text);
    });

    [Fact]
    public void EveryPaper_IsBlackOnWhite() => InFolder(folder =>
    {
        var context = PrintedLines.Context(true);
        var report = PrintDocuments.Report(new ReportTable { Title = "سجل", Columns = [new("الرقم"), new("الرصيد")], Rows = [["1", "5.00 ر.ي"]] }, context);
        var sheets = new[] { PrintDocuments.Sale(new Sale(), context), PrintDocuments.Purchase(Purchase(2), context), PrintDocuments.SupplierPayment(new PurchasePayment(), context) }
            .SelectMany(s => new[] { PrintPaper.Thermal80, PrintPaper.A5, PrintPaper.A4 }.Select(p => s with { Paper = p })).Append(report);
        foreach (var sheet in sheets)
        {
            using var page = new Bitmap(SheetExport.Save(sheet, SheetFileKind.Image, Path.Combine(folder, $"bw-{Guid.NewGuid():N}.png"))[0]);
            for (var y = 0; y < page.Height; y += 3)
            {
                for (var x = 0; x < page.Width; x += 3)
                {
                    var c = page.GetPixel(x, y);
                    if (c.R != c.G || c.G != c.B) Assert.Fail($"{sheet.Title} {sheet.Paper}: {c}");
                }
            }
        }
    });

    [Fact]
    public void EveryPrintButton_IsBlackOnWhite() => OnScreen(services =>
    {
        var checkedButtons = 0;
        foreach (var create in new Func<Control>[]
                 {
                     () => new InventoryControl(services), () => new CustomersControl(services), () => new SuppliersControl(services), () => new ReturnsLogControl(services),
                     () => new CashboxControl(services), () => new AccountingControl(services), () => new ReportsControl(services), () => new InventoryReportsControl(services),
                     () => new InventoryCountControl(services)
                 })
        {
            using var host = new Form { Size = new Size(1400, 900), StartPosition = FormStartPosition.Manual, Location = new Point(-6000, 0) };
            var screen = create();
            screen.Dock = DockStyle.Fill;
            host.Controls.Add(screen);
            host.Show();
            Application.DoEvents();
            foreach (var button in Flatten(host).OfType<KryptonButton>().Where(b => b.IsHandleCreated && b.Text.Contains("طباعة")))
            {
                checkedButtons++;
                AssertPlain(button, screen.GetType().Name);
            }
            Snap(host, "screen-" + screen.GetType().Name);
        }
        Assert.True(checkedButtons >= 9, $"only {checkedButtons}");

        using var voucher = new SaleReturnDetailForm(new SaleReturnRecord { ReturnNumber = "R-1" }, "ر.ي", new ReturnReceiptDocument(), services.CurrentSettings);
        voucher.Show();
        Application.DoEvents();
        AssertPlain(Flatten(voucher).OfType<KryptonButton>().Single(b => b.Text.Contains("طباعة")), "voucher");

        static void AssertPlain(KryptonButton button, string where)
        {
            Assert.True(button.StateNormal.Back.Color1 == Color.White && button.StateNormal.Content.ShortText.Color1 == Color.Black
                && button.StateNormal.Border.Color1 == Color.Black && button.OverrideDefault.Back.Color1 == Color.White, $"{where}: {button.Text}");
        }
    });

    [Fact]
    public void FileName_HasNothingWindowsRefuses()
    {
        var sheet = PrintDocuments.Purchase(Purchase(1), PrintedLines.Context(true));
        Assert.Equal("فاتورة مشتريات PUR-D01-2026-000015", SheetExport.FileName(sheet));
        var odd = SheetExport.FileName(sheet with { Title = "كشف: مورد/عميل?", Number = null });
        Assert.DoesNotContain(odd, c => Path.GetInvalidFileNameChars().Contains(c));
    }

    [Fact]
    public void Preview_ChangesPaper_AndKeepsItsButtonsInside() => OnScreen(_ =>
    {
        if (System.Drawing.Printing.PrinterSettings.InstalledPrinters.Count == 0) return;
        using var form = new PrintPreviewForm(PrintDocuments.Purchase(Purchase(6), PrintedLines.Context(true)));
        AppTheme.PolishText(form);
        form.Show();
        Settle();
        Assert.Equal(PrintPaper.A4, form.PaperForTests);
        Assert.Equal("صفحة 1 من 1", form.PositionForTests);
        var buttons = Flatten(form).OfType<KryptonButton>().ToList();
        foreach (var text in new[] { "طباعة", "حفظ PDF", "حفظ إكسل", "حفظ وورد", "حفظ صورة", "ملاءمة" })
        {
            var button = Assert.Single(buttons, b => PopupStyle.Plain(b.Text).Trim() == text);
            Assert.True(button.Visible && button.Parent!.ClientRectangle.Contains(button.Bounds), text);
        }
        // One row for each group: a button alone under the others looks lost.
        Assert.All(buttons.GroupBy(b => b.Parent).Where(g => g.Key is FlowLayoutPanel), g => Assert.Single(g.Where(b => b.Visible).Select(b => b.Top).Distinct()));
        Snap(form, "preview-a4");
        form.ChoosePaperForTests(PrintPaper.Thermal80);
        Settle();
        Assert.Equal(PrintPaper.Thermal80, form.PaperForTests);
        Assert.Equal("صفحة 1 من 1", form.PositionForTests);
        Snap(form, "preview-roll");
    });

    [Fact]
    public void PurchaseDetails_EachTabPrintsWhatItShows() => OnScreen(services =>
    {
        var admin = services.CurrentUser!;
        var supplier = services.Suppliers.Save(new Supplier { Name = "مورد الطباعة" }, admin.Id);
        var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء", SalePriceMinor = 200 }, admin.Id);
        var purchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = admin.Id,
            Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = "B1", ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), Quantity = 4, UnitCostMinor = 100 }]
        });
        using (var back = new PurchaseReturnForm(services, purchase.Id) { ReturnReason = "تالف", ConfirmForTests = _ => true })
        {
            back.SetReturnQuantity(0, 1);
            back.RequestPost();
        }

        using var form = new PurchaseDetailForm(services, purchase.Id);
        form.Show();
        Settle();
        Assert.Equal((true, false), Shown());
        Snap(form, "detail-lines");
        var tabs = Flatten(form).OfType<PharmacyTabHost>().Single();
        tabs.SelectPage(1);
        Settle();
        Assert.Equal((false, true), Shown());
        Snap(form, "detail-returns");

        PrintSheet? sheet = null;
        PrintPreviewForm.ShowForTests = s => sheet = s;
        try { Find("طباعة سند المرتجع").PerformClick(); }
        finally { PrintPreviewForm.ShowForTests = null; }
        Assert.Equal(("سند مرتجع مشتريات", PrintPaper.A4), (sheet!.Title, sheet.Paper));
        tabs.SelectPage(0);
        Assert.Equal((true, false), Shown());

        KryptonButton Find(string text) => Flatten(form).OfType<KryptonButton>().Single(b => PopupStyle.Plain(b.Text).Trim() == text);
        (bool Invoice, bool Return) Shown() => (Find("طباعة الفاتورة").Visible, Find("طباعة سند المرتجع").Visible);
    });

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static Purchase Purchase(int items) => new()
    {
        InvoiceNumber = "PUR-D01-2026-000015", PurchaseDateUtc = "2026-12-18T14:00:00Z", SupplierName = "شركة الدواء", SupplierCode = "S-00003",
        SupplierInvoiceRef = "INV/77-A", RecordedByFullName = "مدير الصيدلية", RecordedByCode = "E-00001", Notes = "توصيل إلى المخزن",
        TotalCostMinor = 75_000, PaidAmountMinor = 50_000, PaymentStatus = PurchasePaymentStatuses.Partial, PaymentMethod = PaymentMethods.Cash,
        Items = Enumerable.Range(1, items).Select(i => new PurchaseItem
        {
            MedicineArabicName = $"دواء رقم {i}", BatchNumber = $"LOT-{i:000}-A", ExpiryDate = "2028-02-20",
            Quantity = i * 10, UnitCostMinor = 1_250, LineTotalMinor = i * 12_500
        }).ToList()
    };

    private static XDocument Entry(string folder, string file, string entry)
    {
        using var zip = ZipFile.OpenRead(Path.Combine(folder, file));
        using var stream = zip.GetEntry(entry)!.Open();
        return XDocument.Load(stream);
    }

    private static void InFolder(Action<string> body)
    {
        var keep = Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is { Length: > 0 };
        var folder = keep ? Path.Combine(Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS")!, "files") : Path.Combine(Path.GetTempPath(), $"pharmacy_export_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try { body(folder); }
        finally { if (!keep) Directory.Delete(folder, recursive: true); }
    }

    private static void Settle()
    {
        for (var i = 0; i < 20; i++)
        {
            Application.DoEvents();
            Thread.Sleep(30);
        }
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static void OnScreen(Action<AppServices> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pharmacy_sheet_export_{Guid.NewGuid():N}.db");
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
