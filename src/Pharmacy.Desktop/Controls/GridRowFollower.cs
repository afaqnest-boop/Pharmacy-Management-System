namespace Pharmacy.Desktop.Controls;

/// <summary>
/// A grid that shows all its rows leaves scrolling to the page around it, so moving through it with the keyboard could
/// select a row below the edge of the window. This moves the page with the selected row.
/// </summary>
public static class GridRowFollower
{
    private const int Margin = 12;
    /// <summary>Room for the bar with the next and previous buttons under the last row.</summary>
    private const int BelowLastRow = 120;

    public static void Attach(DataGridView grid)
    {
        grid.CurrentCellChanged -= OnCurrentCellChanged;
        grid.CurrentCellChanged += OnCurrentCellChanged;
    }

    private static void OnCurrentCellChanged(object? sender, EventArgs e)
    {
        // A clicked row is already in sight, and moving it under the mouse would send the second click to another row.
        if (sender is DataGridView { ContainsFocus: true } grid && Control.MouseButtons == MouseButtons.None)
            Reveal(grid);
    }

    /// <summary>Scrolls only as far as needed to show the whole current row; the first row brings the column titles with it.</summary>
    public static void Reveal(DataGridView grid)
    {
        if (!grid.IsHandleCreated || grid.CurrentCell is not { } cell)
            return;
        ScrollableControl? page = null;
        for (var parent = grid.Parent; parent is not null && page is null; parent = parent.Parent)
            page = parent is ScrollableControl { AutoScroll: true, VerticalScroll.Visible: true } found ? found : null;
        if (page is null)
            return;
        var row = grid.GetRowDisplayRectangle(cell.RowIndex, false);
        if (row.IsEmpty)
            return;

        var area = page.RectangleToClient(grid.RectangleToScreen(row));
        var (top, bottom) = (area.Top - Margin, area.Bottom + Margin);
        if (cell.RowIndex == 0)
            top -= grid.ColumnHeadersHeight;
        if (cell.RowIndex == grid.Rows.Count - 1)
        {
            var end = page.DisplayRectangle.Bottom;
            bottom = end - area.Bottom <= BelowLastRow ? end : bottom;
        }

        var height = page.ClientSize.Height;
        // In a window shorter than the row and its surroundings, the row itself comes first.
        var delta = top < 0 ? top : bottom > height ? Math.Min(bottom - height, Math.Max(0, area.Top)) : 0;
        if (delta == 0)
            return;
        if (page is PageScrollPanel panel)
            panel.ScrollBy(delta);
        else
            page.AutoScrollPosition = new Point(-page.AutoScrollPosition.X, Math.Max(0, delta - page.AutoScrollPosition.Y));
    }
}
