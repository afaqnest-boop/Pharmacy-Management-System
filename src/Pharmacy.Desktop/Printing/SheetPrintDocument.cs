using System.Drawing.Printing;

namespace Pharmacy.Desktop.Printing;

/// <summary>The one print document behind every preview and every printer.</summary>
public sealed class SheetPrintDocument : PrintDocument
{
    private PrintLayout? _layout;
    private RectangleF _area;
    private int _page;
    private int _last;

    public SheetPrintDocument(PrintSheet sheet, string? printerName = null)
    {
        Sheet = sheet;
        DocumentName = sheet.DocumentName;
        if (!string.IsNullOrWhiteSpace(printerName))
            PrinterSettings.PrinterName = printerName;
        // Assigned, not just changed: otherwise choosing another printer would put that printer's own paper back.
        DefaultPageSettings = new PageSettings(PrinterSettings);
        DefaultPageSettings.PaperSize = sheet.Paper switch
        {
            PrintPaper.Thermal80 => RollPaper(sheet),
            PrintPaper.A5 => new PaperSize("A5", 583, 827) { RawKind = (int)PaperKind.A5 },
            _ => new PaperSize("A4", 827, 1169) { RawKind = (int)PaperKind.A4 }
        };
        DefaultPageSettings.Landscape = sheet.Paper == PrintPaper.A4Landscape;
        var margin = SheetPaper.Margin(sheet.Paper);
        DefaultPageSettings.Margins = new Margins(margin, margin, margin, margin);
    }

    public PrintSheet Sheet { get; }
    public int PageCount => _layout?.PageCount ?? 0;

    private static PaperSize RollPaper(PrintSheet sheet)
    {
        var (width, height, _) = SheetPaper.Of(sheet);
        return new PaperSize("Thermal80mm", width, height);
    }

    protected override void OnBeginPrint(PrintEventArgs e)
    {
        base.OnBeginPrint(e);
        var some = !PrintController.IsPreview && PrinterSettings.PrintRange == PrintRange.SomePages;
        _page = some ? Math.Max(0, PrinterSettings.FromPage - 1) : 0;
        _last = some ? Math.Max(_page, PrinterSettings.ToPage - 1) : int.MaxValue;
    }

    protected override void OnPrintPage(PrintPageEventArgs e)
    {
        base.OnPrintPage(e);
        if (e.Graphics is null)
            return;
        var area = ContentArea(e);
        if (_layout is null || area != _area)
        {
            _layout?.Dispose();
            _layout = new PrintLayout(Sheet, area.Width, area.Height);
            _area = area;
        }
        _page = Math.Min(_page, _layout.PageCount - 1);

        // A printer starts at the edge it can reach, a preview at the edge of the paper.
        if (!PrintController.IsPreview)
            e.Graphics.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
        _layout.Draw(e.Graphics, _page, area.X, area.Y, area.Height, PrintController.IsPreview);
        e.HasMorePages = _page < Math.Min(_last, _layout.PageCount - 1);
        _page++;
    }

    /// <summary>Follows the paper the printer really has: a narrower roll or a shorter sheet gets its own layout.</summary>
    private RectangleF ContentArea(PrintPageEventArgs e)
    {
        var bounds = e.MarginBounds;
        if (!Sheet.IsThermal)
            return bounds;
        var width = Math.Min(SheetPaper.ThermalWidth, bounds.Width);
        try
        {
            if (e.PageSettings.PrintableArea.Width is > 100 and var printable)
                width = Math.Min(width, printable);
        }
        catch (InvalidPrinterException)
        {
        }
        return new RectangleF(e.PageBounds.Left + (e.PageBounds.Width - width) / 2f, bounds.Top, width, bounds.Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _layout?.Dispose();
        base.Dispose(disposing);
    }
}
