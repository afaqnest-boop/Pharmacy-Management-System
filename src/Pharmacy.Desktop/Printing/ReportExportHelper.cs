using System.Drawing.Printing;
using System.Text;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

public static class ReportExportHelper
{
    /// <returns>True when a file was written; false when the user cancelled.</returns>
    public static bool ExportGridToCsv(DataGridView grid, string defaultFileName, IWin32Window? owner = null)
    {
        return ExportTableToCsv(FromGrid(grid), defaultFileName, owner);
    }

    public static void PrintGridPreview(DataGridView grid, string reportTitle, string subtitle, string summaryLine, IWin32Window? owner = null)
    {
        var table = FromGrid(grid, reportTitle, subtitle, summaryLine);
        PrintTablePreview(table, owner);
    }

    /// <returns>True when a file was written; false when the user cancelled.</returns>
    public static bool ExportTableToCsv(ReportTable table, string defaultFileName, IWin32Window? owner = null)
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "جدول بيانات (*.csv)|*.csv",
            FileName = $"{defaultFileName}_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            Title = "تصدير التقرير إلى جدول"
        };

        if (sfd.ShowDialog(owner) != DialogResult.OK)
            return false;

        WriteCsvFile(sfd.FileName, table);
        return true;
    }

    public static void WriteCsvFile(string path, ReportTable table)
    {
        // UTF-8 with BOM so Microsoft Excel detects Arabic text automatically
        File.WriteAllText(path, BuildCsv(table), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string BuildCsv(ReportTable table)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", table.Columns.Select(c => EscapeCsv(c.Header))));
        foreach (var row in table.Rows)
            sb.AppendLine(string.Join(",", PadRow(row, table.Columns.Count).Select(EscapeCsv)));
        if (table.TotalsRow is { Count: > 0 })
            sb.AppendLine(string.Join(",", PadRow(table.TotalsRow, table.Columns.Count).Select(EscapeCsv)));
        return sb.ToString();
    }

    public static void PrintTablePreview(ReportTable table, IWin32Window? owner = null)
    {
        using var doc = CreatePrintDocument(table);
        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            Width = 960,
            Height = 720,
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Text = $"معاينة طباعة: {table.Title}"
        };
        preview.ShowDialog(owner);
    }

    public static PrintDocument CreatePrintDocument(ReportTable table)
    {
        var rowIndex = 0;
        var footerIndex = 0;
        var headerBlockDrawn = false;

        var doc = new PrintDocument { DocumentName = table.Title };
        doc.DefaultPageSettings.Landscape = table.Landscape || table.Columns.Count > 6;
        doc.DefaultPageSettings.Margins = new Margins(40, 40, 40, 40);
        doc.BeginPrint += (_, _) =>
        {
            rowIndex = 0;
            footerIndex = 0;
            headerBlockDrawn = false;
        };

        doc.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            var g = e.Graphics;
            var bounds = e.MarginBounds;
            float y = bounds.Top;
            var rowHeight = table.RowHeight < 20f ? 24f : table.RowHeight;

            using var fTitle = new Font(AppTheme.FontFamilyName, 14f, FontStyle.Bold);
            using var fSub = new Font(AppTheme.FontFamilyName, 9.5f, FontStyle.Regular);
            using var fHeader = new Font(AppTheme.FontFamilyName, 9f, FontStyle.Bold);
            using var fCell = new Font(AppTheme.FontFamilyName, 8.5f, FontStyle.Regular);
            using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft };
            using var sfRight = new StringFormat { Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.DirectionRightToLeft };

            if (!headerBlockDrawn)
            {
                g.DrawString(table.Title, fTitle, Brushes.Black, new RectangleF(bounds.Left, y, bounds.Width, 28), sfCenter);
                y += 28;
                if (!string.IsNullOrWhiteSpace(table.Subtitle))
                {
                    g.DrawString(PrintText(table.Subtitle), fSub, Brushes.DimGray, new RectangleF(bounds.Left, y, bounds.Width, 20), sfCenter);
                    y += 24;
                }

                foreach (var line in table.HeaderLines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    g.DrawString(PrintText(line), fSub, Brushes.Black, new RectangleF(bounds.Left, y, bounds.Width, 20), sfRight);
                    y += 20;
                }

                if (!string.IsNullOrWhiteSpace(table.SummaryLine))
                {
                    using var sumBg = new SolidBrush(Color.FromArgb(241, 245, 249));
                    g.FillRectangle(sumBg, bounds.Left, y, bounds.Width, 26);
                    g.DrawString(PrintText(table.SummaryLine), fHeader, Brushes.Black, new RectangleF(bounds.Left + 8, y + 4, bounds.Width - 16, 20), sfRight);
                    y += 32;
                }

                headerBlockDrawn = true;
            }

            if (table.Columns.Count == 0)
            {
                e.HasMorePages = false;
                return;
            }

            var widths = ColumnWidths(table.Columns, bounds.Width);

            using var hdrBrush = new SolidBrush(Color.FromArgb(226, 232, 240));
            g.FillRectangle(hdrBrush, bounds.Left, y, bounds.Width, 26);
            DrawRow(g, table.Columns.Select(c => c.Header).ToList(), widths, bounds.Right, y, 26, fHeader, sfCenter, Pens.DimGray);
            y += 26;

            while (rowIndex < table.Rows.Count)
            {
                if (y + rowHeight > bounds.Bottom)
                {
                    e.HasMorePages = true;
                    return;
                }

                DrawRow(g, PadRow(table.Rows[rowIndex], table.Columns.Count), widths, bounds.Right, y, rowHeight, fCell, sfCenter, Pens.Gray);
                y += rowHeight;
                rowIndex++;
            }

            if (table.TotalsRow is { Count: > 0 })
            {
                if (y + rowHeight > bounds.Bottom)
                {
                    e.HasMorePages = true;
                    return;
                }

                using var totBg = new SolidBrush(Color.FromArgb(241, 245, 249));
                g.FillRectangle(totBg, bounds.Left, y, bounds.Width, rowHeight);
                DrawRow(g, PadRow(table.TotalsRow, table.Columns.Count), widths, bounds.Right, y, rowHeight, fHeader, sfCenter, Pens.DimGray);
                y += rowHeight + 8;
            }

            while (footerIndex < table.FooterLines.Count)
            {
                if (y + 22 > bounds.Bottom)
                {
                    e.HasMorePages = true;
                    return;
                }

                var footer = table.FooterLines[footerIndex];
                if (!string.IsNullOrWhiteSpace(footer))
                    g.DrawString(PrintText(footer), fSub, Brushes.Black, new RectangleF(bounds.Left, y, bounds.Width, 20), sfRight);
                y += 22;
                footerIndex++;
            }

            e.HasMorePages = false;
        };

        return doc;
    }

    public static ReportTable FromGrid(DataGridView grid, string reportTitle = "", string subtitle = "", string summaryLine = "")
    {
        var visibleCols = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).ToList();
        var rows = new List<IReadOnlyList<string>>();
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.IsNewRow) continue;
            rows.Add(visibleCols.Select(c => row.Cells[c.Index].Value?.ToString() ?? "").ToList());
        }

        return new ReportTable
        {
            Title = reportTitle,
            Subtitle = subtitle,
            SummaryLine = summaryLine,
            Landscape = visibleCols.Count > 6,
            Columns = visibleCols.Select(c => new ReportTableColumn(c.HeaderText)).ToList(),
            Rows = rows
        };
    }

    internal static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }

    private static float[] ColumnWidths(IReadOnlyList<ReportTableColumn> columns, float totalWidth)
    {
        var weights = columns.Select(c => c.WidthWeight <= 0 ? 1f : c.WidthWeight).ToArray();
        var sum = weights.Sum();
        if (sum <= 0) sum = columns.Count;
        var widths = new float[columns.Count];
        float used = 0;
        for (var i = 0; i < columns.Count; i++)
        {
            widths[i] = i == columns.Count - 1
                ? Math.Max(24f, totalWidth - used)
                : Math.Max(24f, totalWidth * (weights[i] / sum));
            used += widths[i];
        }

        if (used > totalWidth + 0.5f && used > 0)
        {
            var scale = totalWidth / used;
            for (var i = 0; i < widths.Length; i++)
                widths[i] *= scale;
        }

        return widths;
    }

    /// <summary>
    /// Direction marks print as boxes, so they are dropped; a minus gets the one mark that stays invisible,
    /// or it would print after its number.
    /// </summary>
    public static string PrintText(string text) =>
        System.Text.RegularExpressions.Regex.Replace(PopupStyle.Plain(text), @"(?<!\w)[+\-](?=\d)", "\u200E$0");

    private static void DrawRow(
        Graphics g,
        IReadOnlyList<string> cells,
        float[] widths,
        float right,
        float y,
        float height,
        Font font,
        StringFormat format,
        Pen border)
    {
        float xRight = right;
        for (var i = 0; i < widths.Length; i++)
        {
            var width = widths[i];
            var x = xRight - width;
            g.DrawRectangle(border, x, y, width, height);
            var text = i < cells.Count ? cells[i] : "";
            g.DrawString(PrintText(text), font, Brushes.Black, new RectangleF(x + 3, y + 3, width - 6, height - 6), format);
            xRight = x;
        }
    }

    private static IReadOnlyList<string> PadRow(IReadOnlyList<string> row, int count)
    {
        if (row.Count == count) return row;
        var padded = new string[count];
        for (var i = 0; i < count; i++)
            padded[i] = i < row.Count ? row[i] ?? "" : "";
        return padded;
    }
}
