using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

public enum SheetFileKind { Pdf, Excel, Word, Image }

/// <summary>Saves a printed document as a file. PDF and pictures are the printed pages themselves; Excel and Word can be edited.</summary>
public static partial class SheetExport
{
    private const int PdfDpi = 200;
    private const int ImageDpi = 200;

    public static string Extension(SheetFileKind kind) => kind switch
    {
        SheetFileKind.Pdf => ".pdf",
        SheetFileKind.Excel => ".xlsx",
        SheetFileKind.Word => ".docx",
        _ => ".png"
    };

    /// <summary>The title and the number, without anything Windows refuses in a file name.</summary>
    public static string FileName(PrintSheet sheet)
    {
        var number = sheet.Number is { } text ? Plain(text[(text.LastIndexOf(": ", StringComparison.Ordinal) is >= 0 and var at ? at + 2 : 0)..]) : DateTime.Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
        var name = string.Join("-", $"{Plain(sheet.Title)} {number}".Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return (name.Length > 120 ? name[..120] : name).Trim().TrimEnd('.');
    }

    /// <returns>The files written: a picture of a long document is one file per page.</returns>
    public static IReadOnlyList<string> Save(PrintSheet sheet, SheetFileKind kind, string path)
    {
        if (kind == SheetFileKind.Image)
            return SaveImages(sheet, path);
        // Built in memory first, so a failure never leaves half a file behind.
        using var content = new MemoryStream();
        switch (kind)
        {
            case SheetFileKind.Pdf: WritePdf(sheet, content); break;
            case SheetFileKind.Excel: WriteExcel(sheet, content); break;
            default: WriteWord(sheet, content); break;
        }
        File.WriteAllBytes(path, content.ToArray());
        return [path];
    }

    // ── Pages as pictures ───────────────────────────────────────────────────

    private static IReadOnlyList<string> SaveImages(PrintSheet sheet, string path)
    {
        var files = new List<string>();
        foreach (var (page, count, bitmap) in Pages(sheet, ImageDpi))
        {
            using (bitmap)
            {
                var file = count == 1 ? path
                    : Path.Combine(Path.GetDirectoryName(path) ?? "", $"{Path.GetFileNameWithoutExtension(path)} - {page + 1}{Path.GetExtension(path)}");
                bitmap.Save(file, ImageFormat.Png);
                files.Add(file);
            }
        }
        return files;
    }

    private static IEnumerable<(int Page, int Count, Bitmap Picture)> Pages(PrintSheet sheet, int dpi)
    {
        var (width, height, area) = SheetPaper.Of(sheet);
        using var layout = new PrintLayout(sheet, area.Width, area.Height);
        for (var page = 0; page < layout.PageCount; page++)
        {
            var bitmap = new Bitmap(width * dpi / 100, height * dpi / 100, PixelFormat.Format24bppRgb);
            bitmap.SetResolution(dpi, dpi);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.White);
                g.PageUnit = GraphicsUnit.Inch;
                g.PageScale = 0.01f;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                layout.Draw(g, page, area.X, area.Y, area.Height, smooth: true);
            }
            yield return (page, layout.PageCount, bitmap);
        }
    }

    // ── PDF ─────────────────────────────────────────────────────────────────

    /// <summary>Each page is a picture: Arabic looks the same on every phone and computer, whatever fonts it has.</summary>
    private static void WritePdf(PrintSheet sheet, Stream output)
    {
        var (width, height, _) = SheetPaper.Of(sheet);
        var size = string.Create(CultureInfo.InvariantCulture, $"{width * 0.72:0.##} {height * 0.72:0.##}");
        var scale = string.Create(CultureInfo.InvariantCulture, $"{width * 0.72:0.##} 0 0 {height * 0.72:0.##} 0 0");
        var offsets = new SortedDictionary<int, long>();
        void Text(string text) => output.Write(Encoding.ASCII.GetBytes(text));
        void Begin(int id)
        {
            offsets[id] = output.Position;
            Text($"{id} 0 obj\n");
        }

        Text("%PDF-1.4\n");
        output.Write([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        var pages = new List<int>();
        foreach (var (page, _, bitmap) in Pages(sheet, PdfDpi))
        {
            using (bitmap)
            {
                var id = 4 + page * 3;
                pages.Add(id);
                Begin(id);
                Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size}] /Resources << /XObject << /P {id + 2} 0 R >> >> /Contents {id + 1} 0 R >>\nendobj\n");
                var draw = $"q {scale} cm /P Do Q";
                Begin(id + 1);
                Text($"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream\nendobj\n");
                var pixels = Pixels(bitmap);
                Begin(id + 2);
                Text($"<< /Type /XObject /Subtype /Image /Width {bitmap.Width} /Height {bitmap.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {pixels.Length} >>\nstream\n");
                output.Write(pixels);
                Text("\nendstream\nendobj\n");
            }
        }
        Begin(1);
        Text("<< /Type /Catalog /Pages 2 0 R /ViewerPreferences << /DisplayDocTitle true >> >>\nendobj\n");
        Begin(2);
        Text($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(" ", pages.Select(p => $"{p} 0 R"))}] >>\nendobj\n");
        Begin(3);
        Text($"<< /Title <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(Plain(sheet.DocumentName)))}> >>\nendobj\n");
        var table = output.Position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Values)
            Text(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 3 0 R >>\nstartxref\n{table}\n%%EOF\n");
    }

    /// <summary>The picture as compressed red, green and blue, the order a PDF reads.</summary>
    private static byte[] Pixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            using var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            {
                var row = new byte[bitmap.Width * 3];
                for (var y = 0; y < bitmap.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    for (var x = 0; x < row.Length; x += 3)
                        (row[x], row[x + 2]) = (row[x + 2], row[x]);
                    zip.Write(row);
                }
            }
            return packed.ToArray();
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    // ── Shared pieces ───────────────────────────────────────────────────────

    private static string Plain(string? text) =>
        new([.. PopupStyle.Plain(text ?? "").Replace('\u00A0', ' ').Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))]);

    private static string[] Lines(string? text) => Plain(text).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The name of the pharmacy, how to reach it, and what the document is.</summary>
    private static IEnumerable<(string Text, bool Title)> Heading(PrintSheet sheet)
    {
        var settings = sheet.Context.Settings;
        yield return (Plain(settings.PharmacyName), true);
        foreach (var line in Lines(settings.Address)) yield return (line, false);
        if (!string.IsNullOrWhiteSpace(settings.Phone)) yield return ($"هاتف: {Plain(settings.Phone)}", false);
        yield return (Plain(sheet.Title), true);
        if (!string.IsNullOrWhiteSpace(sheet.Number)) yield return (Plain(sheet.Number), false);
        if (!string.IsNullOrWhiteSpace(sheet.Banner)) yield return (Plain(sheet.Banner), true);
        foreach (var line in Lines(sheet.BannerDetail)) yield return (line, false);
    }

    private static IEnumerable<PrintBlock> Blocks(PrintSheet sheet) =>
        sheet.Blocks.SelectMany(b => b is PrintSplit split ? new PrintBlock[] { split.Totals, split.Details } : [b]);

    private static IEnumerable<PrintField> Fields(PrintTotals totals) =>
        totals.Items.Concat(totals.Grand is { } grand ? [grand with { Strong = true }] : []).Concat(totals.After).Where(f => f.HasValue);

    private static void Part(ZipArchive zip, string name, XElement root)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root).Save(writer);
    }

    private static void Package(ZipArchive zip, string main, string mainType, params (string Name, string Type)[] others)
    {
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace links = "http://schemas.openxmlformats.org/package/2006/relationships";
        Part(zip, "[Content_Types].xml", new XElement(types + "Types",
            new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            others.Prepend((main, mainType)).Select(p => new XElement(types + "Override", new XAttribute("PartName", "/" + p.Item1), new XAttribute("ContentType", p.Item2)))));
        Part(zip, "_rels/.rels", new XElement(links + "Relationships", Link(links, "rId1", "officeDocument", main)));
    }

    private static XElement Link(XNamespace links, string id, string type, string target) =>
        new(links + "Relationship", new XAttribute("Id", id),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/" + type), new XAttribute("Target", target));

    [GeneratedRegex(@"^(-?[\d,]+\.\d{2})(?: (\S.{0,9}))?$")]
    private static partial Regex MoneyText();
    // Longer digits are barcodes and phone numbers, which must stay as written.
    [GeneratedRegex(@"^-?(?:0|[1-9]\d{0,8})$")]
    private static partial Regex CountText();
}
