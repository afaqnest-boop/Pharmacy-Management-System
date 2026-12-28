using System.Drawing.Printing;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Printing;

namespace Pharmacy.Desktop.Tests;

public sealed class PrintingTests
{
    private const string LongName = "أموكسيسيلين مع حمض الكلافولانيك 1000 مجم أقراص مغلفة Augmentin 1g Film-Coated Tablets";

    public static TheoryData<int, bool> SaleSizes => new()
    {
        { 1, true }, { 1, false }, { 12, true }, { 12, false }, { 90, true }, { 90, false }
    };

    [Theory]
    [MemberData(nameof(SaleSizes))]
    public void Sale_KeepsEveryItem_InsideThePaper(int items, bool thermal)
    {
        var sheet = PrintDocuments.Sale(Sale(items), PrintedLines.Context(thermal));
        var pages = PrintedLines.Drawn(sheet);
        AssertFits(sheet, pages);
        for (var i = 1; i <= items; i++)
            Assert.Single(pages.SelectMany(p => p), l => l.Text == $"{1000 + i:N0}.00");
        Assert.All(pages.Where(p => p.Any(l => l.Text.EndsWith(" حبة"))), p => Assert.Contains(p, l => l.Text == "الكمية"));
        Assert.Single(pages.SelectMany(p => p), l => l.Text == "الإجمالي الصافي");
        if (thermal)
            Assert.Single(pages);
        else
            Assert.Equal(items == 90, pages.Count > 1);
    }

    [Fact]
    public void Sale_SaysWhatWasPaid_WhatIsOwed_AndWhatAReturnCancelled()
    {
        var sale = Sale(2);
        sale.PaidAmountMinor = 50_000;
        sale.PaymentStatus = SalePaymentStatuses.Partial;
        var lines = Lines();
        Assert.Contains("المدفوع: 500.00 ر.ي", lines);
        Assert.Contains("المستحق على العميل: 1,500.00 ر.ي", lines);
        Assert.Contains("حالة الدفع: مدفوعة جزئياً", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("الخصم") || l.StartsWith("أُلغي بالمرتجعات") || l.StartsWith("الباقي للعميل"));

        sale.ReturnDebtCancelledMinor = 150_000;
        sale.PaymentStatus = SalePaymentStatuses.Paid;
        lines = Lines();
        Assert.Contains("أُلغي بالمرتجعات: 1,500.00 ر.ي", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("المستحق على العميل"));

        sale.Status = SaleStatuses.Voided;
        sale.VoidReason = "خطأ في الإدخال";
        lines = Lines();
        Assert.Contains("فاتورة ملغاة", lines);
        Assert.Contains(lines, l => l.Contains("خطأ في الإدخال"));

        List<string> Lines() => PrintDocuments.Sale(sale, PrintedLines.Context(thermal: true)).TextLines().Select(Plain).ToList();
    }

    [Fact]
    public void Sale_NamesPacksOnlyWhenTheyCoverTheWholeQuantity()
    {
        var sale = Sale(0);
        sale.Items =
        [
            Pack("كاملة", quantity: 40, packs: 2),
            // Two batches of one line: the pack count is stored on the first only.
            Pack("مقسومة", quantity: 15, packs: 1), Pack("مقسومة", quantity: 5, packs: null),
            Pack("ناقصة", quantity: 25, packs: 1)
        ];
        var lines = PrintDocuments.Sale(sale, PrintedLines.Context(thermal: true)).TextLines().Select(Plain).ToList();
        Assert.Contains(lines, l => l.Contains("كاملة") && l.Contains("2 علبة") && l.Contains("200.00"));
        Assert.Contains(lines, l => l.Contains("مقسومة") && l.Contains("1 علبة") && l.Contains("200.00"));
        Assert.Contains(lines, l => l.Contains("ناقصة") && l.Contains("25 حبة") && l.Contains("10.00"));

        static SaleItem Pack(string name, int quantity, int? packs) => new()
        {
            MedicineId = name, MedicineArabicName = name, Quantity = quantity, UnitPriceMinor = 1_000, LineTotalMinor = quantity * 1_000,
            PackagingUnitNameAr = "علبة", PackagingFactor = 20, PackagingQty = packs
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryVoucher_FitsItsPaper_AndNamesItsParties(bool thermal)
    {
        var context = PrintedLines.Context(thermal);
        var purchase = new Purchase
        {
            InvoiceNumber = "PUR-1", PurchaseDateUtc = "2026-12-25T12:00:00Z", SupplierName = "شركة الدواء", SupplierCode = "S-00004",
            TotalCostMinor = 90_000, PaidAmountMinor = 40_000, PaymentStatus = PurchasePaymentStatuses.Partial, PaymentMethod = PaymentMethods.Cash,
            Items = [new PurchaseItem { MedicineArabicName = LongName, BatchNumber = "LOT-2026-12-LONG-000001", ExpiryDate = "2028-01-01", Quantity = 9, LineTotalMinor = 90_000 }]
        };
        var received = new SalePayment
        {
            PaymentNumber = "CP-1", PaidAtUtc = "2026-12-25T12:00:00Z", CustomerName = "Ahmed Senan", CustomerCode = "C-00029", AmountMinor = 12_300,
            PaymentMethod = PaymentMethods.Cash, Allocations = [new SalePaymentAllocation { SaleInvoiceNumber = "INV-1", AmountMinor = 12_300 }]
        };
        var paid = new PurchasePayment
        {
            PaymentNumber = "SP-1", PaidAtUtc = "2026-12-25T12:00:00Z", SupplierName = "شركة الدواء", AmountMinor = 45_600,
            PaymentMethod = PaymentMethods.BankTransfer, Allocations = [new PurchasePaymentAllocation { PurchaseInvoiceNumber = "PUR-1", AmountMinor = 45_600 }]
        };
        var transfer = new FinancialTransfer
        {
            TransferNumber = "TRF-1", FromAccountName = "الصندوق", ToAccountName = "بنك الكريمي", AmountMinor = 78_900,
            BusinessDate = "2026-12-25", Notes = string.Join(" ", Enumerable.Repeat("ملاحظة طويلة", 30))
        };
        foreach (var (sheet, expected) in new (PrintSheet, string[])[]
                 {
                     (PrintDocuments.Purchase(purchase, context), ["فاتورة مشتريات", "المورد: شركة الدواء (S-00004)", "الإجمالي الصافي: 900.00 ر.ي", "المتبقي للمورد: 500.00 ر.ي"]),
                     (PrintDocuments.CustomerPayment(received, context), ["سند قبض من عميل", "العميل: Ahmed Senan (C-00029)", "المبلغ المقبوض: 123.00 ر.ي", "سداد عن: INV-1 بمبلغ 123.00 ر.ي"]),
                     (PrintDocuments.SupplierPayment(paid, context), ["سند صرف لمورد", "المبلغ المدفوع: 456.00 ر.ي", "سداد عن: PUR-1 بمبلغ 456.00 ر.ي"]),
                     (PrintDocuments.Transfer(transfer, context), ["سند تحويل مالي", "من حساب: الصندوق", "إلى حساب: بنك الكريمي", "المبلغ المحوّل: 789.00 ر.ي"])
                 })
        {
            var text = sheet.TextLines().SelectMany(l => l.Split('\n')).Select(Plain).ToList();
            Assert.All(expected, line => Assert.Contains(line, text));
            AssertFits(sheet, PrintedLines.Drawn(sheet));
        }
    }

    [Fact]
    public void LongReport_RepeatsItsHeader_NumbersItsPages_AndLosesNoRow()
    {
        var rows = Enumerable.Range(1, 200).Select(i => (IReadOnlyList<string>)
            [$"2026/12/25 10:{i % 60:00}", $"REF-{i:0000}", i % 9 == 0 ? string.Join(" ", Enumerable.Repeat(LongName, 3)) : "سند قبض", $"{i}.00 ر.ي", "0.00 ر.ي", $"{i}.50 ر.ي"]).ToList();
        var table = new ReportTable
        {
            Title = "السجل الموحد",
            Subtitle = "الفترة من 2026-12-01 إلى 2026-12-25 - صيدلية الاختبار",
            SummaryLine = "افتتاحي 0.00 ر.ي · وارد 20,100.00 ر.ي · ختامي 20,100.00 ر.ي",
            Columns = [new("التاريخ"), new("المرجع"), new("البيان", 3), new("مدين"), new("دائن"), new("الرصيد")],
            Rows = rows
        };
        var sheet = PrintDocuments.Report(ReportExportHelper.WithMovementTotals(table), PrintedLines.Context(thermal: false));
        var pages = PrintedLines.Drawn(sheet);
        AssertFits(sheet, pages);
        Assert.True(pages.Count > 3);
        for (var i = 0; i < pages.Count; i++)
        {
            Assert.Contains(pages[i], l => l.Text == $"صفحة {i + 1} من {pages.Count}");
            Assert.Contains(pages[i], l => l.Text == "البيان");
        }
        Assert.Equal(rows.Select(r => r[1]), pages.SelectMany(p => p).Select(l => l.Text).Where(t => t.StartsWith("REF-")));

        // The total closes the table; the one currency and the period are said once.
        Assert.Contains(pages[^1], l => l.Text == "20,100.00");
        Assert.Contains(pages[0], l => l.Text.Contains("المبالغ بعملة: ر.ي"));
        Assert.Contains(pages[0], l => l.Text == "الفترة من 2026-12-01 إلى 2026-12-25");
        Assert.Contains(pages[0], l => l.Text == "ختامي");
        Assert.DoesNotContain(pages.SelectMany(p => p), l => l.Text == "0.00");
    }

    [Fact]
    public void Totals_AreLeftOut_WhenAmountsAreInDifferentCurrencies_AndTheCsvStaysAsItWas()
    {
        var table = new ReportTable
        {
            Title = "حركات", Subtitle = "", SummaryLine = "",
            Columns = [new("المرجع"), new("مدين"), new("دائن")],
            Rows = [["A", "1.00 ر.ي", "0.00 ر.ي"], ["B", "2.00 $", "0.00 $"]]
        };
        Assert.Null(ReportExportHelper.WithMovementTotals(table).TotalsRow);
        var lines = PrintDocuments.Report(table, PrintedLines.Context(thermal: false)).TextLines().Select(Plain).ToList();
        Assert.Contains(lines, l => l.Contains("1.00 ر.ي"));
        Assert.Contains(lines, l => l.Contains("2.00 $"));
        Assert.DoesNotContain(lines, l => l.Contains("المبالغ بعملة"));

        var single = table with { Rows = [["A", "1.00 ر.ي", "0.00 ر.ي"], ["B", "2.00 ر.ي", "0.50 ر.ي"]] };
        var before = ReportExportHelper.BuildCsv(single);
        Assert.Equal(["الإجمالي", "3.00", "0.50"], ReportExportHelper.WithMovementTotals(single).TotalsRow!.Select(c => Plain(c).Replace(" ر.ي", "")));
        Assert.Equal(before, ReportExportHelper.BuildCsv(single));
    }

    [Fact]
    public void Paper_FollowsTheDocument_AndSurvivesChoosingAnotherPrinter()
    {
        using var small = new SheetPrintDocument(PrintDocuments.Sale(Sale(1), PrintedLines.Context(thermal: true)));
        using var large = new SheetPrintDocument(PrintDocuments.Sale(Sale(40), PrintedLines.Context(thermal: true)));
        Assert.Equal(315, small.DefaultPageSettings.PaperSize.Width);
        Assert.True(large.DefaultPageSettings.PaperSize.Height > small.DefaultPageSettings.PaperSize.Height * 3);

        using var a5 = new SheetPrintDocument(PrintDocuments.Sale(Sale(1), PrintedLines.Context(thermal: false)));
        a5.PrinterSettings = new PrinterSettings();
        Assert.Equal((583, 827), (a5.DefaultPageSettings.PaperSize.Width, a5.DefaultPageSettings.PaperSize.Height));
        Assert.Equal(32, a5.DefaultPageSettings.Margins.Left);
    }

    [Fact]
    public void NarrowRoll_GetsItsOwnLayout()
    {
        var sheet = PrintDocuments.Sale(Sale(5), PrintedLines.Context(thermal: true));
        using var layout = new PrintLayout(sheet, 189, 1_000_000);
        using var bitmap = new Bitmap(10, 10);
        using var g = Graphics.FromImage(bitmap);
        layout.DrawnForTests = (text, place) => Assert.True(place.Left >= -1 && place.Right <= 190, $"{text}: {place}");
        layout.Draw(g, 0, 0, 0, 1_000_000, smooth: false);
    }

    private static void AssertFits(PrintSheet sheet, List<List<(string Text, RectangleF Place)>> pages)
    {
        var (width, height) = PrintedLines.Content(sheet);
        foreach (var page in pages)
        {
            Assert.All(page, l => Assert.True(
                l.Place.Left >= -1 && l.Place.Right <= width + 1 && l.Place.Top >= -1 && l.Place.Bottom <= height + 1, $"outside: {l.Text} {l.Place}"));
            for (var i = 0; i < page.Count; i++)
            {
                for (var j = i + 1; j < page.Count; j++)
                {
                    var common = RectangleF.Intersect(page[i].Place, page[j].Place);
                    Assert.False(common.Width > 1 && common.Height > 3, $"overlap: {page[i]} / {page[j]}");
                }
            }
        }
    }

    private static string Plain(string text) => Theme.PopupStyle.Plain(text).Replace('\u00A0', ' ');

    private static Sale Sale(int items) => new()
    {
        InvoiceNumber = "INV-D01-2026-000042",
        SaleDateUtc = "2026-12-25T12:00:00Z",
        CustomerName = "سالم العولقي",
        CustomerCode = "C-00007",
        CashierFullName = "أحمد الصيدلي",
        CashierCode = "E-00002",
        SubtotalMinor = 200_000,
        NetTotalMinor = 200_000,
        PaidAmountMinor = 200_000,
        PaymentMethod = PaymentMethods.BankTransfer,
        PaymentStatus = SalePaymentStatuses.Paid,
        Items = Enumerable.Range(1, items).Select(i => new SaleItem
        {
            MedicineId = $"m{i}",
            MedicineArabicName = i % 3 == 0 ? $"{LongName} {i}" : $"دواء رقم {i}",
            Quantity = i,
            UnitPriceMinor = 1_250,
            LineTotalMinor = (1000 + i) * 100
        }).ToList()
    };
}
