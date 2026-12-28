using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Printing;

namespace Pharmacy.Desktop.Tests;

/// <summary>What a printed document says, and where each line lands on the paper.</summary>
internal static class PrintedLines
{
    public static PrintContext Context(bool thermal, string currency = "ر.ي") => new(new PharmacySettings
    {
        PharmacyName = "صيدلية الاختبار",
        Address = "صنعاء - شارع حدة",
        Phone = "+967 777 123 456",
        CurrencySymbol = currency,
        PrinterFormat = thermal ? PrinterFormats.Thermal80mm : PrinterFormats.A5
    }, "مدير");

    public static IReadOnlyList<string> Of(ReturnReceiptDocument document, bool thermal, string currency) =>
        PrintDocuments.SaleReturn(document, Context(thermal, currency)).TextLines().ToList();

    public static IReadOnlyList<string> Of(PurchaseReturnReceiptDocument document, bool thermal, string currency) =>
        PrintDocuments.PurchaseReturn(document, Context(thermal, currency)).TextLines().ToList();

    public static IReadOnlyList<string> Of(CashVoucherReceiptDocument document, bool thermal, string currency) =>
        PrintDocuments.Voucher(document, Context(thermal, currency)).TextLines().ToList();

    public static (float Width, float Height) Content(PrintSheet sheet) => sheet.Paper switch
    {
        PrintPaper.Thermal80 => (283, 1_000_000),
        PrintPaper.A5 => (583 - 64, 827 - 64),
        PrintPaper.A4 => (827 - 80, 1169 - 80),
        _ => (1169 - 80, 827 - 80)
    };

    /// <summary>Every line of each page with its place inside the margins.</summary>
    public static List<List<(string Text, RectangleF Place)>> Drawn(PrintSheet sheet)
    {
        var (width, height) = Content(sheet);
        using var layout = new PrintLayout(sheet, width, height);
        using var bitmap = new Bitmap(10, 10);
        using var g = Graphics.FromImage(bitmap);
        var pages = new List<List<(string, RectangleF)>>();
        for (var page = 0; page < layout.PageCount; page++)
        {
            var lines = new List<(string, RectangleF)>();
            layout.DrawnForTests = (text, place) => lines.Add((text, place));
            layout.Draw(g, page, 0, 0, height, smooth: false);
            pages.Add(lines);
        }
        return pages;
    }
}
