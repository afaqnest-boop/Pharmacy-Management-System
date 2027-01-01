using System.ComponentModel;
using System.Drawing.Drawing2D;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Card of report types. Every option stays visible; the chosen type is highlighted.
/// </summary>
public sealed class ReportTypeChooser : Panel
{
    public static readonly string[] Titles =
    [
        "ملخص المبيعات والمشتريات والأرباح",
        "تقرير المبيعات التفصيلي",
        "تقرير الخصومات",
        "تقرير الموظفين (مبيعات وخصومات ومقبوضات)",
        "تقرير المشتريات التفصيلي",
        "أكثر الأدوية مبيعاً خلال الفترة",
        "تقرير النواقص وتنبيهات الصلاحية",
        "أعمار ديون العملاء",
        "سجل تحصيل ديون العملاء",
        "البضاعة المجانية والربح حسب الدواء",
        "البضاعة المجانية حسب المورد",
        "تفاصيل البضاعة المجانية المستلمة",
        "تقرير المرتجع السريع",
        "تقرير المرتجع إلى الموردين"
    ];

    private const int CardPad = 10;
    private const int TileGap = 8;
    private const int TwoColumnMinWidth = 640;


    private readonly List<ReportTypeTile> _tiles = [];
    private readonly int _maxColumns;
    private readonly int _tileMinWidth;
    private int _selectedIndex;
    private bool _layingOut;

    public ReportTypeChooser() : this(Titles, 2)
    {
    }

    /// <param name="columns">Most options in one row; fewer when the card is narrow.</param>
    public ReportTypeChooser(IReadOnlyList<string> titles, int columns, int tileMinWidth = 300)
    {
        _maxColumns = columns;
        _tileMinWidth = tileMinWidth;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        TabStop = false;
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = "نوع التقرير";
        Name = "reportTypeChooser";

        AddTiles(titles);
        ApplySelectionVisuals();
        Height = 120;
    }

    private void AddTiles(IReadOnlyList<string> titles)
    {
        for (var i = 0; i < titles.Count; i++)
        {
            var tile = new ReportTypeTile(i, titles[i]);
            tile.Click += (_, _) => SelectIndex(tile.Index, raise: true);
            tile.KeyDown += OnTileKeyDown;
            _tiles.Add(tile);
            Controls.Add(tile);
        }
    }

    /// <summary>Other options in place of the current ones, with one of them chosen. Raises nothing.</summary>
    public void SetTitles(IReadOnlyList<string> titles, int selected)
    {
        SuspendLayout();
        if (!_tiles.Select(t => t.Caption).SequenceEqual(titles))
        {
            foreach (var tile in _tiles)
                tile.Dispose();
            _tiles.Clear();
            AddTiles(titles);
        }
        _selectedIndex = selected;
        ApplySelectionVisuals();
        ResumeLayout();
        LayoutTiles();
    }

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex => _selectedIndex;

    public string SelectedText => _tiles[_selectedIndex].Caption;

    public int OptionCount => _tiles.Count;

    public void SelectIndex(int index) => SelectIndex(index, raise: true);

    public Control TileAt(int index) => _tiles[index];

    private void SelectIndex(int index, bool raise)
    {
        if (index < 0 || index >= _tiles.Count)
            return;
        if (_selectedIndex == index)
        {
            ApplySelectionVisuals();
            return;
        }

        _selectedIndex = index;
        ApplySelectionVisuals();
        if (raise)
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        LayoutTiles();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LayoutTiles();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.White);
        var rect = new Rectangle(0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
        if (rect.Width < 8 || rect.Height < 8)
            return;
        using var path = DashTheme.RoundedRect(rect, 10);
        using var fill = new SolidBrush(Color.White);
        g.FillPath(fill, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
        if (rect.Width < 8 || rect.Height < 8)
            return;
        using var path = DashTheme.RoundedRect(rect, 10);
        using var pen = new Pen(AppTheme.BorderColor);
        g.DrawPath(pen, path);
    }

    private void LayoutTiles()
    {
        if (_layingOut || Width < 40)
            return;

        _layingOut = true;
        try
        {
            var columns = _maxColumns == 2 ? (Width >= TwoColumnMinWidth ? 2 : 1)
                : Math.Clamp(Width / _tileMinWidth, 1, Math.Min(_maxColumns, _tiles.Count));
            // Six options on two full rows look better than four and two.
            if (_tiles.Count > columns && _tiles.Count % columns != 0 && columns > 3)
                columns = 3;
            var innerW = Math.Max(80, Width - CardPad * 2);
            var colW = Math.Max(80, (innerW - TileGap * (columns - 1)) / columns);
            using var font = AppTheme.FontBold(10.5f);
            var rowH = Math.Max(AppTheme.InputHeight(10.5f), font.Height + 18);

            foreach (var tile in _tiles)
            {
                var textW = Math.Max(40, colW - ReportTypeTile.TextInset);
                var measured = TextRenderer.MeasureText(
                    tile.Caption,
                    font,
                    new Size(textW, int.MaxValue),
                    TextFormatFlags.Right | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.RightToLeft);
                rowH = Math.Max(rowH, measured.Height + 16);
            }

            var rows = (int)Math.Ceiling(_tiles.Count / (double)columns);
            for (var i = 0; i < _tiles.Count; i++)
            {
                var col = i % columns;
                var row = i / columns;
                // First option sits on the physical right.
                var x = Width - CardPad - colW - col * (colW + TileGap);
                var y = CardPad + row * (rowH + TileGap);
                _tiles[i].SetBounds(x, y, colW, rowH);
            }

            var needed = CardPad * 2 + rows * rowH + Math.Max(0, rows - 1) * TileGap;
            if (Height != needed)
                Height = needed;
        }
        finally
        {
            _layingOut = false;
        }
    }

    private void ApplySelectionVisuals()
    {
        foreach (var tile in _tiles)
            tile.Selected = tile.Index == _selectedIndex;
    }

    private void OnTileKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ReportTypeTile tile)
            return;

        var next = e.KeyCode switch
        {
            Keys.Left or Keys.Down => tile.Index + 1,
            Keys.Right or Keys.Up => tile.Index - 1,
            Keys.Home => 0,
            Keys.End => _tiles.Count - 1,
            _ => -1
        };
        if (next < 0)
            return;

        e.Handled = true;
        e.SuppressKeyPress = true;
        next = Math.Clamp(next, 0, _tiles.Count - 1);
        SelectIndex(next, raise: true);
        _tiles[next].Focus();
    }

    private sealed class ReportTypeTile : Control
    {
        public const int TextInset = 44;
        private bool _hot;
        private bool _selected;

        public ReportTypeTile(int index, string caption)
        {
            Index = index;
            Caption = caption;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            RightToLeft = RightToLeft.No;
            Cursor = Cursors.Hand;
            TabStop = true;
            Name = "reportType_" + index;
            AccessibleRole = AccessibleRole.RadioButton;
            AccessibleName = caption;
            Text = caption;
        }

        public int Index { get; }
        public string Caption { get; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value)
                    return;
                _selected = value;
                AccessibleDescription = value ? "محدد" : "غير محدد";
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hot = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hot = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }

            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            var bounds = new Rectangle(0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
            if (bounds.Width < 8 || bounds.Height < 8)
                return;

            var fill = _selected
                ? AppTheme.PrimaryLight
                : _hot
                    ? Color.FromArgb(248, 250, 252)
                    : Color.White;
            var border = _selected || Focused ? AppTheme.Primary : AppTheme.BorderColor;
            var textColor = _selected ? AppTheme.PrimaryDark : AppTheme.TextPrimary;

            using (var path = DashTheme.RoundedRect(bounds, 8))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, _selected || Focused ? 1.6f : 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            // Selection mark on the physical right.
            var mark = new Rectangle(Width - 28, (Height - 16) / 2, 16, 16);
            using (var ring = new Pen(_selected ? AppTheme.Primary : AppTheme.InputBorder, 1.5f))
                g.DrawEllipse(ring, mark);
            if (_selected)
            {
                var dot = Rectangle.Inflate(mark, -4, -4);
                using var dotBrush = new SolidBrush(AppTheme.Primary);
                g.FillEllipse(dotBrush, dot);
            }

            using var font = _selected ? AppTheme.FontBold(10.5f) : AppTheme.FontRegular(10.5f);
            var textRect = new Rectangle(12, 4, Math.Max(8, Width - TextInset), Height - 8);
            var flags = TextFormatFlags.Right
                        | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.WordBreak
                        | TextFormatFlags.NoPrefix
                        | TextFormatFlags.RightToLeft
                        | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Caption, font, textRect, textColor, flags);
        }
    }
}
