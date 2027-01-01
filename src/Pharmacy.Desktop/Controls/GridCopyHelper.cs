using System.Runtime.InteropServices;
using System.Text;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>One column of a row: its header and its whole displayed value.</summary>
public sealed record GridField(string Header, string Value);

/// <summary>
/// Row details and copying for any grid: a right-click menu, Ctrl+C for the current cell,
/// Ctrl+Shift+C for the row, and optionally a double click that opens <see cref="GridRowDetailDialog"/>.
/// </summary>
public static class GridCopyHelper
{
    private const string EmptyValue = "—";

    /// <summary>Replaced by tests so they never touch the real clipboard.</summary>
    public static Action<string> WriteClipboard { get; set; } = text => Clipboard.SetDataObject(text, copy: true, retryTimes: 5, retryDelay: 60);

    /// <param name="openOnDoubleClick">Only for grids whose double click does nothing else.</param>
    /// <param name="hiddenColumns">Hidden columns to include, when the screen shows their values another way.</param>
    public static ContextMenuStrip Attach(DataGridView grid, bool openOnDoubleClick = false, params string[] hiddenColumns)
    {
        var details = new ToolStripMenuItem("عرض التفاصيل");
        var copyCell = new ToolStripMenuItem("نسخ الخلية") { ShortcutKeyDisplayString = "Ctrl+C" };
        var copyRow = new ToolStripMenuItem("نسخ الصف") { ShortcutKeyDisplayString = "Ctrl+Shift+C" };
        var menu = new ContextMenuStrip
        {
            RightToLeft = RightToLeft.Yes,
            Font = AppTheme.FontRegular(10.5f),
            ShowImageMargin = false
        };
        menu.Items.AddRange([details, new ToolStripSeparator(), copyCell, copyRow]);

        // Read when the menu opens, so a refresh behind the menu cannot swap the row under it.
        IReadOnlyList<GridField> fields = [];
        var cellText = "";
        DataGridView.HitTestInfo? clicked = null;

        grid.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right)
                return;
            clicked = grid.HitTest(e.X, e.Y);
            if (clicked.Type == DataGridViewHitTestType.Cell)
                SelectCell(grid, clicked.RowIndex, clicked.ColumnIndex);
        };
        menu.Opening += (_, e) =>
        {
            // No mouse press means the keyboard menu key: use the current cell.
            var hit = clicked;
            clicked = null;
            var rowIndex = hit?.RowIndex ?? CurrentRow(grid)?.Index ?? -1;
            var columnIndex = hit?.ColumnIndex ?? grid.CurrentCell?.ColumnIndex ?? -1;
            if (rowIndex < 0 || rowIndex >= grid.Rows.Count || (hit is not null && columnIndex < 0))
            {
                e.Cancel = true;
                return;
            }

            // The strip starts empty-sized on first use, which would otherwise pre-cancel the opening.
            e.Cancel = false;
            var row = grid.Rows[rowIndex];
            fields = BuildFields(row, hiddenColumns);
            cellText = columnIndex >= 0 ? CellText(row.Cells[columnIndex]) : "";
            copyCell.Enabled = cellText.Length > 0;
            copyRow.Enabled = details.Enabled = fields.Count > 0;
        };
        details.Click += (_, _) => ShowDetails(grid, fields);
        copyCell.Click += (_, _) => Copy(grid, cellText);
        copyRow.Click += (_, _) => Copy(grid, FormatRow(fields));

        grid.KeyDown += (_, e) =>
        {
            if (e.KeyData is not ((Keys.Control | Keys.C) or (Keys.Control | Keys.Shift | Keys.C)))
                return;
            // A dragged block of cells keeps the grid's own copy where the screen turned it on.
            if (!e.Shift && grid.SelectedCells.Count > 1 && grid.SelectionMode == DataGridViewSelectionMode.CellSelect
                && grid.ClipboardCopyMode == DataGridViewClipboardCopyMode.EnableWithoutHeaderText)
                return;
            // Replaces the built-in copy, which joins the row with tabs and drops the headers.
            e.Handled = e.SuppressKeyPress = true;
            if (CurrentRow(grid) is not { } row)
                return;
            Copy(grid, !e.Shift && grid.CurrentCell is { } cell ? CellText(cell) : FormatRow(BuildFields(row, hiddenColumns)));
        };

        if (openOnDoubleClick)
        {
            grid.KeyDown += (_, e) =>
            {
                if (e.KeyData != Keys.Enter || !grid.ReadOnly || grid.CurrentCell?.OwningRow is not { } row)
                    return;
                e.Handled = e.SuppressKeyPress = true;
                ShowDetails(grid, BuildFields(row, hiddenColumns));
            };
            grid.CellMouseDoubleClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                    ShowDetails(grid, BuildFields(grid.Rows[e.RowIndex], hiddenColumns));
            };
        }

        grid.ContextMenuStrip = menu;
        grid.Disposed += (_, _) => menu.Dispose();
        return menu;
    }

    /// <summary>
    /// Header and full value of every visible column in display order. Button columns are skipped, and other
    /// hidden columns stay out because they hold internal identifiers.
    /// </summary>
    public static IReadOnlyList<GridField> BuildFields(DataGridViewRow row, params string[] hiddenColumns)
    {
        if (row.DataGridView is not { } grid)
            return [];
        return grid.Columns.Cast<DataGridViewColumn>()
            .Where(c => c is not DataGridViewButtonColumn && (c.Visible || hiddenColumns.Contains(c.Name)))
            .OrderBy(c => c.DisplayIndex)
            .Select(c => new GridField(HeaderText(c), CellText(row.Cells[c.Index])))
            .ToList();
    }

    /// <summary>One "header: value" line per column.</summary>
    public static string FormatRow(IEnumerable<GridField> fields) =>
        string.Join(Environment.NewLine, fields.Select(f => $"{f.Header}: {(f.Value.Length == 0 ? EmptyValue : f.Value)}"));

    /// <summary>The value as displayed, whole and without the invisible direction marks used for drawing.</summary>
    public static string CellText(DataGridViewCell cell) =>
        Clean(Convert.ToString(cell.FormattedValue) is { Length: > 0 } shown ? shown : Convert.ToString(cell.Value));

    public static bool Copy(IWin32Window? owner, string text)
    {
        if (text.Length == 0)
            return false;
        try
        {
            WriteClipboard(text);
            return true;
        }
        catch (ExternalException)
        {
            AppTheme.ShowRtlMessage(owner, "تعذر النسخ لأن برنامجاً آخر يستخدم الحافظة. حاول مرة أخرى.", "نسخ",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private static void ShowDetails(DataGridView grid, IReadOnlyList<GridField> fields)
    {
        if (fields.Count == 0)
            return;
        using var dialog = new GridRowDetailDialog(fields);
        dialog.ShowDialog(grid.FindForm());
    }

    private static DataGridViewRow? CurrentRow(DataGridView grid) =>
        grid.CurrentCell?.OwningRow ?? (grid.SelectedRows.Count > 0 ? grid.SelectedRows[0] : null);

    private static void SelectCell(DataGridView grid, int rowIndex, int columnIndex)
    {
        try
        {
            grid.CurrentCell = grid.Rows[rowIndex].Cells[columnIndex];
        }
        catch (InvalidOperationException)
        {
            // An edit that cannot be committed keeps its cell; the menu still uses the clicked one.
        }
    }

    private static string HeaderText(DataGridViewColumn column)
    {
        // Columns bound to Arabic property names use "_" for a space.
        var header = Clean(column.HeaderText).Replace('_', ' ').Trim();
        return header.Length > 0 ? header : column.Name;
    }

    private static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is not ('\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))
                clean.Append(c);
        }
        return clean.ToString().Trim();
    }
}
