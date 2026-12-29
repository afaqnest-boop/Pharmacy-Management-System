using System.Runtime.CompilerServices;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Blinks the row or the figure that a notification or a search result leads to, after scrolling to it. The row stays
/// selected afterwards. With Windows animations turned off the mark is steady for the same time instead of blinking.
/// </summary>
public static class AttentionFlash
{
    private const int StepMilliseconds = 280;
    /// <summary>On and off in turn, so three blinks.</summary>
    private const int Steps = 6;

    private static readonly ConditionalWeakTable<Control, Flash> Running = new();

    /// <summary>What was marked last on this thread, with the first row index or -1.</summary>
    [ThreadStatic] private static (Control Target, int Row)? _last;
    public static (Control Target, int Row)? LastForTests { get => _last; set => _last = value; }

    /// <summary>Turns to the page of a row, counted over all pages, then selects and marks it.</summary>
    public static bool Row(DataGridView grid, CapturedGridPager pager, int index)
    {
        if (index < 0 || index >= pager.TotalCount)
            return false;
        pager.GoToIndex(index);
        return Rows(grid, [index - pager.Offset]);
    }

    /// <summary>Rows of the page on show; the first one becomes the selected row.</summary>
    public static bool Rows(DataGridView grid, IReadOnlyList<int> rows)
    {
        if (rows.Count == 0 || rows.Any(r => r < 0 || r >= grid.Rows.Count))
            return false;
        var first = grid.Rows[rows[0]];
        grid.ClearSelection();
        grid.CurrentCell = first.Cells.Cast<DataGridViewCell>().First(c => c.Visible);
        first.Selected = true;
        Start(grid, rows.Select(r => grid.Rows[r]).ToList(), rows[0]);
        return true;
    }

    /// <summary>Every row on show, for a notification about a total.</summary>
    public static void List(DataGridView grid) => Start(grid, grid.Rows.Cast<DataGridViewRow>().ToList(), -1);

    public static void Figure(Label label) => Start(label, [], -1);

    private static void Start(Control target, List<DataGridViewRow> rows, int row)
    {
        if (Running.TryGetValue(target, out var earlier))
            earlier.Dispose();
        Running.AddOrUpdate(target, new Flash(target, rows));
        _last = (target, row);
    }

    private sealed class Flash : IDisposable
    {
        private readonly Control _target;
        private readonly List<DataGridViewRow> _rows;
        private readonly Color _back;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = StepMilliseconds };
        private readonly bool _steady = !SystemInformation.UIEffectsEnabled;
        private int _step;
        private bool _on = true;
        private bool _ended;

        public Flash(Control target, List<DataGridViewRow> rows)
        {
            _target = target;
            _rows = rows;
            _back = target.BackColor;
            if (target is DataGridView grid)
                grid.RowPostPaint += PaintRow;
            target.Disposed += OnTargetDisposed;
            _timer.Tick += (_, _) => Next();
            _timer.Start();
            Apply();
            Reveal();
        }

        private void Next()
        {
            // The page may have been laid out again since the start, once its rows had their height.
            if (_step == 0)
                Reveal();
            if (++_step >= Steps)
            {
                Dispose();
                return;
            }
            _on = _steady || _step % 2 == 0;
            Apply();
        }

        private void Apply()
        {
            if (_target is Label)
                _target.BackColor = _on ? AppTheme.PrimaryLight : _back;
            else
                _target.Invalidate();
        }

        private void PaintRow(object? sender, DataGridViewRowPostPaintEventArgs e)
        {
            var grid = (DataGridView)sender!;
            if (!_on || !_rows.Contains(grid.Rows[e.RowIndex]))
                return;
            var area = Rectangle.Intersect(e.RowBounds, grid.DisplayRectangle);
            if (area.Width < 4 || area.Height < 4)
                return;
            using var fill = new SolidBrush(Color.FromArgb(70, AppTheme.Primary));
            using var edge = new Pen(AppTheme.PrimaryDark, 2);
            e.Graphics.FillRectangle(fill, area);
            e.Graphics.DrawRectangle(edge, area.X + 1, area.Y + 1, area.Width - 3, area.Height - 3);
        }

        /// <summary>Grids show all their rows and leave scrolling to the page around them.</summary>
        private void Reveal()
        {
            var page = _target.Parent;
            while (page is not null and not PageScrollPanel)
                page = page.Parent;
            if (page is not PageScrollPanel { IsHandleCreated: true } panel || !_target.IsHandleCreated)
                return;
            var area = _target.ClientRectangle;
            if (_target is DataGridView grid && _rows.FirstOrDefault() is { Index: >= 0 } row && row.DataGridView == grid)
                area = grid.GetRowDisplayRectangle(row.Index, false);
            if (area.IsEmpty)
                return;
            area = panel.RectangleToClient(_target.RectangleToScreen(area));
            if (area.Top < 0)
                panel.ScrollBy(area.Top - 12);
            else if (area.Bottom > panel.ClientSize.Height)
                panel.ScrollBy(Math.Min(area.Top, area.Bottom - panel.ClientSize.Height + 12));
        }

        private void OnTargetDisposed(object? sender, EventArgs e) => Dispose();

        public void Dispose()
        {
            if (_ended)
                return;
            _ended = true;
            _timer.Dispose();
            _target.Disposed -= OnTargetDisposed;
            if (_target is DataGridView grid)
                grid.RowPostPaint -= PaintRow;
            _on = false;
            if (!_target.IsDisposed)
                Apply();
        }
    }
}
