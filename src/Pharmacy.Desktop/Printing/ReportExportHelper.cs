using System.Drawing.Printing;
using System.Text;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

public static class ReportExportHelper
{
    public static void ExportGridToCsv(DataGridView grid, string defaultFileName, IWin32Window? owner = null)
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "جدول بيانات (*.csv)|*.csv",
            FileName = $"{defaultFileName}_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            Title = "تصدير التقرير إلى جدول"
        };

        if (sfd.ShowDialog(owner) != DialogResult.OK)
            return;

        var sb = new StringBuilder();
        var visibleCols = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).ToList();

        sb.AppendLine(string.Join(",", visibleCols.Select(c => EscapeCsv(c.HeaderText))));
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.IsNewRow) continue;
            var values = visibleCols.Select(c => EscapeCsv(row.Cells[c.Index].Value?.ToString() ?? ""));
            sb.AppendLine(string.Join(",", values));
        }

        // UTF-8 with BOM so Microsoft Excel detects Arabic text automatically
        File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static void PrintGridPreview(DataGridView grid, string reportTitle, string subtitle, string summaryLine, IWin32Window? owner = null)
    {
        var visibleCols = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).ToList();
        var rows = grid.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).ToList();
        var rowIndex = 0;

        var doc = new PrintDocument { DocumentName = reportTitle };
        doc.DefaultPageSettings.Landscape = visibleCols.Count > 6;
        doc.DefaultPageSettings.Margins = new Margins(40, 40, 40, 40);

        doc.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            var g = e.Graphics;
            var bounds = e.MarginBounds;
            float y = bounds.Top;

            using var fTitle = new Font(AppTheme.FontFamilyName, 14f, FontStyle.Bold);
            using var fSub = new Font(AppTheme.FontFamilyName, 9.5f, FontStyle.Regular);
            using var fHeader = new Font(AppTheme.FontFamilyName, 9f, FontStyle.Bold);
            using var fCell = new Font(AppTheme.FontFamilyName, 8.5f, FontStyle.Regular);
            using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft };
            using var sfRight = new StringFormat { Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.DirectionRightToLeft };

            g.DrawString(reportTitle, fTitle, Brushes.Black, new RectangleF(bounds.Left, y, bounds.Width, 28), sfCenter);
            y += 28;
            g.DrawString(subtitle, fSub, Brushes.DimGray, new RectangleF(bounds.Left, y, bounds.Width, 20), sfCenter);
            y += 24;

            if (!string.IsNullOrWhiteSpace(summaryLine))
            {
                using var sumBg = new SolidBrush(Color.FromArgb(241, 245, 249));
                g.FillRectangle(sumBg, bounds.Left, y, bounds.Width, 26);
                g.DrawString(summaryLine, fHeader, Brushes.Black, new RectangleF(bounds.Left + 8, y + 4, bounds.Width - 16, 20), sfRight);
                y += 32;
            }

            if (visibleCols.Count == 0)
            {
                e.HasMorePages = false;
                return;
            }

            float colWidth = bounds.Width / (float)visibleCols.Count;

            // Header row (RTL: column 0 drawn on rightmost side)
            using var hdrBrush = new SolidBrush(Color.FromArgb(226, 232, 240));
            g.FillRectangle(hdrBrush, bounds.Left, y, bounds.Width, 26);
            for (var i = 0; i < visibleCols.Count; i++)
            {
                float x = bounds.Right - (i + 1) * colWidth;
                g.DrawRectangle(Pens.Silver, x, y, colWidth, 26);
                g.DrawString(visibleCols[i].HeaderText, fHeader, Brushes.Black, new RectangleF(x + 3, y + 4, colWidth - 6, 20), sfCenter);
            }
            y += 26;

            while (rowIndex < rows.Count)
            {
                if (y + 24 > bounds.Bottom)
                {
                    e.HasMorePages = true;
                    return;
                }

                var row = rows[rowIndex];
                for (var i = 0; i < visibleCols.Count; i++)
                {
                    float x = bounds.Right - (i + 1) * colWidth;
                    var text = row.Cells[visibleCols[i].Index].Value?.ToString() ?? "";
                    g.DrawRectangle(Pens.Gainsboro, x, y, colWidth, 24);
                    g.DrawString(text, fCell, Brushes.Black, new RectangleF(x + 3, y + 4, colWidth - 6, 18), sfCenter);
                }

                y += 24;
                rowIndex++;
            }

            e.HasMorePages = false;
        };

        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            Width = 960,
            Height = 720,
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Text = $"معاينة طباعة: {reportTitle}"
        };
        preview.ShowDialog(owner);
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
