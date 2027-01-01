using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Pharmacy.Desktop.Printing;

public static partial class SheetExport
{
    private static readonly XNamespace Xl = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    // Excel puts numbers and words on opposite sides of a right-to-left column, so numbers and headers are centred.
    private const int Number = 3;

    private enum XlLook { Text, Bold, Title, Header, Cell, CellBold }

    /// <summary>One right-to-left sheet. Amounts are real numbers, so they can be added up.</summary>
    private static void WriteExcel(PrintSheet sheet, Stream output)
    {
        var styles = new XlStyles();
        var rows = new List<XElement>();
        var widths = new List<int>();
        string? repeated = null;

        void Row(IEnumerable<(string Text, XlLook Look)> cells, bool measured, double? height = null)
        {
            var number = rows.Count + 1;
            var row = new XElement(Xl + "row", new XAttribute("r", number));
            if (height is { } h)
                row.Add(new XAttribute("ht", h.ToString(CultureInfo.InvariantCulture)), new XAttribute("customHeight", 1));
            var column = 0;
            foreach (var (text, look) in cells)
            {
                if (measured)
                {
                    while (widths.Count <= column) widths.Add(10);
                    widths[column] = Math.Max(widths[column], Math.Min(48, text.Length + 4));
                }
                row.Add(Cell($"{ColumnName(column++)}{number}", text, look, styles));
            }
            rows.Add(row);
        }

        foreach (var (text, title) in Heading(sheet))
            Row([(text, title ? XlLook.Title : XlLook.Text)], measured: false, title ? 24 : null);
        foreach (var block in Blocks(sheet))
        {
            Row([], measured: false);
            switch (block)
            {
                case PrintFields fields:
                    foreach (var field in fields.Items.Where(f => f.HasValue))
                        Row([(Plain(field.Label), XlLook.Text), (Plain(field.Value), XlLook.Bold)], measured: true);
                    break;
                case PrintTotals totals:
                    foreach (var field in Fields(totals))
                        Row([(Plain(field.Label), field.Strong ? XlLook.CellBold : XlLook.Cell), (Plain(field.Value), field.Strong ? XlLook.CellBold : XlLook.Cell)], measured: true);
                    break;
                case PrintNote note:
                    if (!string.IsNullOrWhiteSpace(note.Heading)) Row([(Plain(note.Heading), XlLook.Bold)], measured: false);
                    foreach (var line in Lines(note.Text)) Row([(line, XlLook.Text)], measured: false);
                    break;
                case PrintSignatures signatures:
                    Row(signatures.Labels.Select(l => (Plain(l) + ": ____________", XlLook.Text)), measured: true);
                    break;
                case PrintTable table:
                    Row(table.Columns.Select(c => (Plain(c.Header), XlLook.Header)), measured: true);
                    repeated ??= $"${rows.Count}:${rows.Count}";
                    foreach (var cells in table.Rows)
                        Row(cells.Select((c, i) => (Plain(c), table.Columns[i].Strong ? XlLook.CellBold : XlLook.Cell)), measured: true);
                    if (table.Totals is { Count: > 0 } sums)
                        Row(sums.Select(c => (Plain(c), XlLook.CellBold)), measured: true);
                    break;
            }
        }
        foreach (var line in Lines(sheet.ClosingMessage))
            Row([(line, XlLook.Text)], measured: false);

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        const string type = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
        Package(zip, "xl/workbook.xml", type + "sheet.main+xml", ("xl/worksheets/sheet1.xml", type + "worksheet+xml"), ("xl/styles.xml", type + "styles+xml"));
        XNamespace links = "http://schemas.openxmlformats.org/package/2006/relationships";
        Part(zip, "xl/_rels/workbook.xml.rels", new XElement(links + "Relationships",
            Link(links, "rId1", "worksheet", "worksheets/sheet1.xml"), Link(links, "rId2", "styles", "styles.xml")));
        const string name = "المستند";
        Part(zip, "xl/workbook.xml", new XElement(Xl + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", Rel),
            new XElement(Xl + "sheets", new XElement(Xl + "sheet", new XAttribute("name", name), new XAttribute("sheetId", 1), new XAttribute(Rel + "id", "rId1"))),
            repeated is null ? null : new XElement(Xl + "definedNames",
                new XElement(Xl + "definedName", new XAttribute("name", "_xlnm.Print_Titles"), new XAttribute("localSheetId", 0), $"'{name}'!{repeated}"))));
        Part(zip, "xl/worksheets/sheet1.xml", new XElement(Xl + "worksheet",
            new XElement(Xl + "sheetPr", new XElement(Xl + "pageSetUpPr", new XAttribute("fitToPage", 1))),
            new XElement(Xl + "sheetViews", new XElement(Xl + "sheetView", new XAttribute("rightToLeft", 1), new XAttribute("workbookViewId", 0))),
            widths.Count == 0 ? null : new XElement(Xl + "cols", widths.Select((w, i) => new XElement(Xl + "col",
                new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))),
            new XElement(Xl + "sheetData", rows),
            new XElement(Xl + "pageSetup", new XAttribute("paperSize", sheet.Paper == PrintPaper.A5 ? 11 : 9),
                new XAttribute("fitToHeight", 0), new XAttribute("orientation", sheet.Paper == PrintPaper.A4Landscape ? "landscape" : "portrait"))));
        Part(zip, "xl/styles.xml", styles.Build());
    }

    private static XElement Cell(string place, string text, XlLook look, XlStyles styles)
    {
        var cell = new XElement(Xl + "c", new XAttribute("r", place));
        // Excel turns a date and its time around in a right-to-left cell.
        var reading = text.Any(c => c >= 0x0590 && char.IsLetter(c)) ? 2 : 1;
        if (MoneyText().Match(text) is { Success: true } money)
        {
            cell.Add(new XAttribute("s", styles.Of(look, money.Groups[2].Success ? $"#,##0.00 \"{money.Groups[2].Value.Replace("\"", "")}\"" : "#,##0.00", Number)),
                new XElement(Xl + "v", money.Groups[1].Value.Replace(",", "")));
        }
        else if (look != XlLook.Header && CountText().IsMatch(text))
        {
            cell.Add(new XAttribute("s", styles.Of(look, null, Number)), new XElement(Xl + "v", text));
        }
        else
        {
            // Inline text is never read as a formula, whatever it starts with.
            if (reading == 2)
                text = LatinText().Replace(text, m => !char.IsLetter(m.Value[0]) && m.Value.Contains(' ') ? "\u200E" + m.Value : m.Value);
            cell.Add(new XAttribute("s", styles.Of(look, null, reading)), new XAttribute("t", "inlineStr"),
                new XElement(Xl + "is", new XElement(Xl + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
        }
        return cell;
    }

    private static string ColumnName(int index) => index < 26 ? ((char)('A' + index)).ToString() : ColumnName(index / 26 - 1) + (char)('A' + index % 26);

    private sealed class XlStyles
    {
        private readonly List<(XlLook Look, string? Format, int Reading)> _used = [(XlLook.Text, null, 2)];
        private readonly List<string> _formats = [];

        /// <param name="reading">1 is left to right, 2 is right to left, and <see cref="Number"/> is a number.</param>
        public int Of(XlLook look, string? format, int reading)
        {
            if (format is not null && !_formats.Contains(format)) _formats.Add(format);
            var at = _used.IndexOf((look, format, reading));
            if (at >= 0) return at;
            _used.Add((look, format, reading));
            return _used.Count - 1;
        }

        public XElement Build()
        {
            XElement Font(bool bold, int size) => new(Xl + "font", bold ? new XElement(Xl + "b") : null,
                new XElement(Xl + "sz", new XAttribute("val", size)), new XElement(Xl + "name", new XAttribute("val", "Arial")));
            XElement Fill(string pattern, string? color = null) => new(Xl + "fill", new XElement(Xl + "patternFill", new XAttribute("patternType", pattern),
                color is null ? null : new XElement(Xl + "fgColor", new XAttribute("rgb", color))));
            XElement Edge(string side) => new(Xl + side, new XAttribute("style", "thin"), new XElement(Xl + "color", new XAttribute("rgb", "FFA0A0A0")));
            return new XElement(Xl + "styleSheet",
                _formats.Count == 0 ? null : new XElement(Xl + "numFmts", new XAttribute("count", _formats.Count),
                    _formats.Select((f, i) => new XElement(Xl + "numFmt", new XAttribute("numFmtId", 164 + i), new XAttribute("formatCode", f)))),
                new XElement(Xl + "fonts", new XAttribute("count", 3), Font(false, 11), Font(true, 11), Font(true, 15)),
                new XElement(Xl + "fills", new XAttribute("count", 3), Fill("none"), Fill("gray125"), Fill("solid", "FFF0F0F0")),
                new XElement(Xl + "borders", new XAttribute("count", 2),
                    new XElement(Xl + "border", new XElement(Xl + "left"), new XElement(Xl + "right"), new XElement(Xl + "top"), new XElement(Xl + "bottom")),
                    new XElement(Xl + "border", Edge("left"), Edge("right"), Edge("top"), Edge("bottom"))),
                new XElement(Xl + "cellStyleXfs", new XAttribute("count", 1), new XElement(Xl + "xf")),
                new XElement(Xl + "cellXfs", new XAttribute("count", _used.Count), _used.Select(u => new XElement(Xl + "xf",
                    new XAttribute("numFmtId", u.Format is null ? 0 : 164 + _formats.IndexOf(u.Format)),
                    new XAttribute("fontId", u.Look switch { XlLook.Title => 2, XlLook.Bold or XlLook.Header or XlLook.CellBold => 1, _ => 0 }),
                    new XAttribute("fillId", u.Look == XlLook.Header ? 2 : 0),
                    new XAttribute("borderId", u.Look is XlLook.Header or XlLook.Cell or XlLook.CellBold ? 1 : 0),
                    new XAttribute("xfId", 0), new XAttribute("applyNumberFormat", 1), new XAttribute("applyFont", 1),
                    new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1), new XAttribute("applyAlignment", 1),
                    new XElement(Xl + "alignment", new XAttribute("horizontal", u.Reading == Number || u.Look == XlLook.Header ? "center" : "right"), new XAttribute("vertical", "center"), new XAttribute("readingOrder", u.Reading == Number ? 2 : u.Reading),
                        new XAttribute("wrapText", u.Look is XlLook.Header or XlLook.Cell or XlLook.CellBold ? 1 : 0))))));
        }
    }
}
