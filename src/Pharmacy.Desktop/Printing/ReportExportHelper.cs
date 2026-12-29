using System.Text;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

public static class ReportExportHelper
{
    /// <returns>True when a file was written; false when the user cancelled.</returns>
    public static bool ExportGridToCsv(DataGridView grid, string defaultFileName, IWin32Window? owner = null)
    {
        return ExportTableToCsv(FromGrid(grid), defaultFileName, owner);
    }

    /// <param name="totals">The bottom row, when the caller knows it; otherwise the movement columns are added up.</param>
    public static void PrintGridPreview(
        DataGridView grid, string reportTitle, string subtitle, string summaryLine, PrintContext context,
        IWin32Window? owner = null, IReadOnlyList<string>? totals = null) =>
        PrintTablePreview(WithMovementTotals(FromGrid(grid, reportTitle, subtitle, summaryLine) with { TotalsRow = totals }), context, owner);

    /// <summary>Prints every row of a log, not only the page on screen.</summary>
    public static void PrintLog(Control owner, DataGridView grid, CapturedGridPager pager, string title, string subtitle, string summary, PrintContext context)
    {
        pager.ShowAll();
        try { PrintGridPreview(grid, title, subtitle, summary, context, owner.FindForm()); }
        catch (Exception ex) { AppTheme.ShowRtlMessage(owner.FindForm(), ex.Message, "تعذرت الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { pager.ShowPage(); }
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

    public static void PrintTablePreview(ReportTable table, PrintContext context, IWin32Window? owner = null) =>
        PrintPreviewForm.Show(PrintDocuments.Report(table, context), printerName: null, owner);

    /// <summary>
    /// Totals of the movement columns, added up from the printed rows themselves. Null when a cell is not an amount or
    /// the amounts are in different currencies.
    /// </summary>
    public static ReportTable WithMovementTotals(ReportTable table)
    {
        if (table.Rows.Count == 0 || table.TotalsRow is not null)
            return table;
        var totals = new string[table.Columns.Count];
        Array.Fill(totals, "");
        var found = false;
        for (var i = 0; i < totals.Length; i++)
        {
            if (table.Columns[i].Header is not ("مدين" or "دائن" or "وارد" or "صادر" or "تحويل وارد" or "تحويل صادر"))
                continue;
            decimal sum = 0;
            string? symbol = null;
            foreach (var row in table.Rows)
            {
                var parts = PopupStyle.Plain(row[i]).Replace('\u00A0', ' ').Split(' ', 2);
                if (parts.Length != 2 || (symbol ??= parts[1]) != parts[1]
                    || !decimal.TryParse(parts[0], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount))
                    return table;
                sum += amount;
            }
            totals[i] = Pharmacy.Core.Common.Money.FormatPlain(Pharmacy.Core.Common.Money.FromDecimal(sum), symbol);
            found = true;
        }
        if (!found)
            return table;
        totals[0] = "الإجمالي";
        return table with { TotalsRow = totals };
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

    private static IReadOnlyList<string> PadRow(IReadOnlyList<string> row, int count)
    {
        if (row.Count == count) return row;
        var padded = new string[count];
        for (var i = 0; i < count; i++)
            padded[i] = i < row.Count ? row[i] ?? "" : "";
        return padded;
    }
}
