using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Pharmacy.Desktop.Printing;

public static partial class SheetExport
{
    private static readonly XNamespace Wd = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static XAttribute W(string name, object value) => new(Wd + name, value);

    /// <summary>An editable right-to-left document. A receipt roll has no page in Word, so it goes on A4.</summary>
    private static void WriteWord(PrintSheet sheet, Stream output)
    {
        var (width, height) = sheet.Paper switch { PrintPaper.A5 => (8391, 11906), PrintPaper.A4Landscape => (16838, 11906), _ => (11906, 16838) };
        const int margin = 720;
        var content = width - margin * 2;
        var body = new XElement(Wd + "body");
        foreach (var (text, title) in Heading(sheet))
            body.Add(Paragraph(text, title, title ? 30 : 20, center: true));
        foreach (var block in Blocks(sheet))
        {
            body.Add(Paragraph("", false, 12));
            switch (block)
            {
                case PrintFields fields:
                    var items = fields.Items.Where(f => f.HasValue).ToList();
                    if (items.Count > 0)
                        body.Add(Table([3, 7], content, items.Select(f => (IReadOnlyList<(string, bool)>)[(f.Label + ":", false), (f.Value!, true)]), header: false, borders: false));
                    break;
                case PrintTotals totals:
                    body.Add(Table([1, 1], content / 2, Fields(totals).Select(f => (IReadOnlyList<(string, bool)>)[(f.Label, f.Strong), (f.Value!, f.Strong)]), header: false, borders: true));
                    break;
                case PrintNote note:
                    if (!string.IsNullOrWhiteSpace(note.Heading)) body.Add(Paragraph(note.Heading, true, 20));
                    foreach (var line in Lines(note.Text)) body.Add(Paragraph(line, false, 20));
                    break;
                case PrintSignatures signatures:
                    body.Add(Paragraph("", false, 20));
                    body.Add(Table(signatures.Labels.Select(_ => 1f).ToList(), content,
                        [signatures.Labels.Select(l => (l + ": ________________", false)).ToList()], header: false, borders: false));
                    break;
                case PrintTable table:
                    body.Add(Table(table.Columns.Select(c => c.Weight).ToList(), content,
                        new[] { table.Columns.Select(c => (c.Header, true)).ToList() }
                            .Concat(table.Rows.Select(r => r.Select((c, i) => (c, table.Columns[i].Strong)).ToList()))
                            .Concat(table.Totals is { Count: > 0 } sums ? [sums.Select(c => (c, true)).ToList()] : []),
                        header: true, borders: true));
                    break;
            }
        }
        body.Add(Paragraph("", false, 12));
        foreach (var line in Lines(sheet.ClosingMessage))
            body.Add(Paragraph(line, false, 20, center: true));
        body.Add(new XElement(Wd + "sectPr",
            new XElement(Wd + "pgSz", W("w", width), W("h", height), sheet.Paper == PrintPaper.A4Landscape ? W("orient", "landscape") : null),
            new XElement(Wd + "pgMar", W("top", margin), W("right", margin), W("bottom", margin), W("left", margin), W("header", 360), W("footer", 360), W("gutter", 0)),
            new XElement(Wd + "bidi")));

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Package(zip, "word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml");
        Part(zip, "word/document.xml", new XElement(Wd + "document", new XAttribute(XNamespace.Xmlns + "w", Wd), body));
    }

    private static XElement Table(IReadOnlyList<float> weights, int width, IEnumerable<IReadOnlyList<(string Text, bool Bold)>> rows, bool header, bool borders)
    {
        var total = weights.Sum();
        var widths = weights.Select(w => (int)(width * w / total)).ToList();
        XElement Edge(string side) => new(Wd + side, W("val", borders ? "single" : "nil"), W("sz", 4), W("space", 0), W("color", "A0A0A0"));
        return new XElement(Wd + "tbl",
            new XElement(Wd + "tblPr", new XElement(Wd + "bidiVisual"), new XElement(Wd + "tblW", W("w", width), W("type", "dxa")),
                new XElement(Wd + "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(Edge)),
                new XElement(Wd + "tblLayout", W("type", "fixed")),
                new XElement(Wd + "tblCellMar", new[] { "left", "right" }.Select(s => new XElement(Wd + s, W("w", 90), W("type", "dxa"))))),
            new XElement(Wd + "tblGrid", widths.Select(w => new XElement(Wd + "gridCol", W("w", w)))),
            rows.Select((row, i) => new XElement(Wd + "tr",
                new XElement(Wd + "trPr", new XElement(Wd + "cantSplit"), header && i == 0 ? new XElement(Wd + "tblHeader") : null),
                row.Select((cell, c) => new XElement(Wd + "tc",
                    new XElement(Wd + "tcPr", new XElement(Wd + "tcW", W("w", widths[c]), W("type", "dxa")),
                        header && i == 0 ? new XElement(Wd + "shd", W("val", "clear"), W("color", "auto"), W("fill", "F0F0F0")) : null,
                        new XElement(Wd + "vAlign", W("val", "center"))),
                    Paragraph(cell.Text, cell.Bold, 20))))));
    }

    /// <summary>Sizes are in half points, as Word stores them.</summary>
    private static XElement Paragraph(string text, bool bold, int size, bool center = false)
    {
        // Names, codes and dates are written left to right inside the Arabic line, or Word turns their parts around.
        XElement Run(string part, bool arabic) => new(Wd + "r",
            new XElement(Wd + "rPr", new XElement(Wd + "rFonts", W("ascii", "Arial"), W("hAnsi", "Arial"), W("cs", "Arial")),
                bold ? new object[] { new XElement(Wd + "b"), new XElement(Wd + "bCs") } : null,
                new XElement(Wd + "sz", W("val", size)), new XElement(Wd + "szCs", W("val", size)),
                arabic ? new XElement(Wd + "rtl") : null),
            new XElement(Wd + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), part));
        var clean = Plain(text).Replace("\r", "").Replace('\n', ' ');
        var runs = new List<XElement>();
        var at = 0;
        foreach (Match match in LatinText().Matches(clean))
        {
            if (match.Index > at) runs.Add(Run(clean[at..match.Index], true));
            runs.Add(Run(match.Value, false));
            at = match.Index + match.Length;
        }
        if (at < clean.Length) runs.Add(Run(clean[at..], true));
        return new XElement(Wd + "p",
            new XElement(Wd + "pPr", new XElement(Wd + "bidi"), new XElement(Wd + "spacing", W("before", 20), W("after", 20)),
                new XElement(Wd + "jc", W("val", center ? "center" : "left"))),
            runs);
    }

    [GeneratedRegex(@"[+\-]?[A-Za-z0-9](?:[A-Za-z0-9 \-_/.,:+%]*[A-Za-z0-9%])?")]
    private static partial Regex LatinText();
}
