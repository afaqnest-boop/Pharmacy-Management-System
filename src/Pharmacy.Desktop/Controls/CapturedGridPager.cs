namespace Pharmacy.Desktop.Controls;

/// <summary>
/// After a read-only grid is filled with every row, keeps that full set and shows ten rows at a time.
/// </summary>
public sealed class CapturedGridPager
{
    private readonly DataGridView _grid;
    private readonly List<CapturedRow> _rows = [];
    private readonly List<CapturedColumn> _columns = [];
    private bool _rendering;
    private bool _hideWhenSinglePage;

    public GridPagerBar Bar { get; }
    public int TotalCount => _rows.Count;
    public int Offset => Bar.Offset;

    public event EventHandler? PageChanged;

    private CapturedGridPager(DataGridView grid, GridPagerBar bar)
    {
        _grid = grid;
        Bar = bar;
        Bar.PageChanged += (_, _) =>
        {
            RenderPage();
            PageChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <param name="hideWhenSinglePage">Drops the bar while every row fits on one page.</param>
    public static CapturedGridPager Attach(Control host, DataGridView grid, bool hideWhenSinglePage = false)
    {
        var bar = new GridPagerBar();
        host.Controls.Add(bar);
        return new CapturedGridPager(grid, bar) { _hideWhenSinglePage = hideWhenSinglePage };
    }

    /// <summary>Height the bar takes, 0 while it is hidden for a single page.</summary>
    public int BarHeight => _hideWhenSinglePage && _rows.Count <= Bar.PageSize ? 0 : Bar.Height;

    public int AbsoluteIndex(int visibleIndex) => Bar.AbsoluteIndex(visibleIndex);

    /// <summary>Reads every row currently in the grid, then shows one page.</summary>
    public void Capture(bool resetPage = false)
    {
        if (_rendering)
            return;

        _rows.Clear();
        _columns.Clear();
        foreach (DataGridViewColumn column in _grid.Columns)
            _columns.Add(CapturedColumn.From(column));
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow)
                continue;
            _rows.Add(CapturedRow.From(row));
        }

        Bar.Bind(_rows.Count, resetPage);
        if (_hideWhenSinglePage)
            Bar.Visible = _rows.Count > Bar.PageSize;
        RenderPage();
    }

    public void ShowAll()
    {
        Render(_rows);
    }

    public void ShowPage() => RenderPage();

    public void GoToIndex(int absoluteIndex)
    {
        Bar.GoToIndex(absoluteIndex);
        RenderPage();
    }

    private void RenderPage() =>
        Render(_rows.Skip(Bar.Offset).Take(Bar.PageSize).ToList());

    private void Render(IReadOnlyList<CapturedRow> rows)
    {
        _rendering = true;
        try
        {
            if (_grid.DataSource is not null)
                _grid.DataSource = null;

            if (_grid.Columns.Count == 0)
            {
                foreach (var column in _columns)
                    _grid.Columns.Add(column.Create());
            }

            _grid.Rows.Clear();
            foreach (var captured in rows)
            {
                var index = _grid.Rows.Add(captured.Values.Select(v => v ?? (object)string.Empty).ToArray());
                captured.Apply(_grid.Rows[index]);
            }

            _grid.ClearSelection();
            _grid.CurrentCell = null;
            TryShowFirstRow();
        }
        finally
        {
            _rendering = false;
        }
    }

    private void TryShowFirstRow()
    {
        if (_grid.Rows.Count == 0 || !_grid.IsHandleCreated || !_grid.Visible)
            return;
        try
        {
            if (_grid.DisplayedRowCount(false) > 0)
                _grid.FirstDisplayedScrollingRowIndex = 0;
        }
        catch (InvalidOperationException)
        {
            // The grid can be bound before it has a laid-out viewport.
        }
    }

    private sealed class CapturedColumn
    {
        public string Name { get; init; } = "";
        public string HeaderText { get; init; } = "";
        public bool Visible { get; init; } = true;
        public int Width { get; init; }
        public float FillWeight { get; init; } = 100;
        public DataGridViewAutoSizeColumnMode AutoSizeMode { get; init; }

        public static CapturedColumn From(DataGridViewColumn column) => new()
        {
            Name = column.Name,
            HeaderText = column.HeaderText,
            Visible = column.Visible,
            Width = column.Width,
            FillWeight = column.FillWeight,
            AutoSizeMode = column.AutoSizeMode
        };

        public DataGridViewTextBoxColumn Create() => new()
        {
            Name = Name,
            DataPropertyName = Name,
            HeaderText = HeaderText,
            Visible = Visible,
            Width = Math.Max(Width, 40),
            FillWeight = FillWeight <= 0 ? 100 : FillWeight,
            AutoSizeMode = AutoSizeMode
        };
    }

    private sealed class CapturedRow
    {
        public object?[] Values { get; init; } = [];
        public object? Tag { get; init; }
        public Color? ForeColor { get; init; }
        public Color? BackColor { get; init; }
        public Color?[] CellForeColors { get; init; } = [];
        public string?[] ToolTips { get; init; } = [];

        public static CapturedRow From(DataGridViewRow row)
        {
            var values = new object?[row.Cells.Count];
            var cellFore = new Color?[row.Cells.Count];
            var tips = new string?[row.Cells.Count];
            for (var i = 0; i < row.Cells.Count; i++)
            {
                values[i] = row.Cells[i].Value;
                tips[i] = row.Cells[i].ToolTipText;
                if (!row.Cells[i].Style.ForeColor.IsEmpty)
                    cellFore[i] = row.Cells[i].Style.ForeColor;
            }

            return new CapturedRow
            {
                Values = values,
                Tag = row.Tag,
                ForeColor = row.DefaultCellStyle.ForeColor.IsEmpty ? null : row.DefaultCellStyle.ForeColor,
                BackColor = row.DefaultCellStyle.BackColor.IsEmpty ? null : row.DefaultCellStyle.BackColor,
                CellForeColors = cellFore,
                ToolTips = tips
            };
        }

        public void Apply(DataGridViewRow row)
        {
            row.Tag = Tag;
            if (ForeColor is { } fore)
                row.DefaultCellStyle.ForeColor = fore;
            if (BackColor is { } back)
                row.DefaultCellStyle.BackColor = back;
            for (var i = 0; i < row.Cells.Count && i < CellForeColors.Length; i++)
            {
                if (CellForeColors[i] is { } cellFore)
                    row.Cells[i].Style.ForeColor = cellFore;
                if (!string.IsNullOrEmpty(ToolTips[i]))
                    row.Cells[i].ToolTipText = ToolTips[i];
            }
        }
    }
}
