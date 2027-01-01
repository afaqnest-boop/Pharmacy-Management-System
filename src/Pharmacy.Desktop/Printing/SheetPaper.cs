namespace Pharmacy.Desktop.Printing;

/// <summary>The size of each paper and the part of it that is written on, in hundredths of an inch.</summary>
public static class SheetPaper
{
    // 72 mm is what an 80 mm printer can really reach; a wider layout loses its edges.
    public const float ThermalWidth = 283f;
    public const int ThermalMargin = 12;
    private const int ThermalPaperWidth = 315;
    // Taller than any receipt: the first pass only finds out how long the paper must be.
    private const float Unlimited = 1_000_000f;

    public static int Margin(PrintPaper paper) => paper switch { PrintPaper.Thermal80 => ThermalMargin, PrintPaper.A5 => 32, _ => 40 };

    public static (int Width, int Height, RectangleF Area) Of(PrintSheet sheet)
    {
        var (width, height) = sheet.Paper switch
        {
            PrintPaper.Thermal80 => (ThermalPaperWidth, RollLength(sheet)),
            PrintPaper.A5 => (583, 827),
            PrintPaper.A4Landscape => (1169, 827),
            _ => (827, 1169)
        };
        var margin = Margin(sheet.Paper);
        var written = sheet.IsThermal ? ThermalWidth : width - margin * 2;
        return (width, height, new RectangleF((width - written) / 2f, margin, written, height - margin * 2));
    }

    private static int RollLength(PrintSheet sheet)
    {
        using var layout = new PrintLayout(sheet, ThermalWidth, Unlimited);
        return (int)Math.Ceiling(layout.ContentHeight + ThermalMargin * 2);
    }

    public static string Name(PrintPaper paper) => paper switch
    {
        PrintPaper.Thermal80 => "إيصال حراري 80 مم",
        PrintPaper.A5 => "A5",
        PrintPaper.A4Landscape => "A4 بالعرض",
        _ => "A4"
    };

    /// <summary>Papers the document can move to. A list with many columns has no readable form on a small paper.</summary>
    public static IReadOnlyList<PrintPaper> Choices(PrintSheet sheet) =>
        sheet.IsReport && sheet.Number is null && sheet.Paper is PrintPaper.A4 or PrintPaper.A4Landscape
            ? [PrintPaper.A4, PrintPaper.A4Landscape]
            : [PrintPaper.A4, PrintPaper.A5, PrintPaper.Thermal80];
}
