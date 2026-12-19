using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Pharmacy.Desktop.Theme;

/// <summary>Small glyph button for the top bar (hover/press feedback only).</summary>
public sealed class ShellIconButton : Control
{
    private bool _hot;
    private bool _down;
    private readonly Font _glyphFont = new("Segoe MDL2 Assets", 12f);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = "\uE700";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color GlyphColor { get; set; } = AppTheme.TextPrimary;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color HotBackColor { get; set; } = AppTheme.CanvasBg;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color DownBackColor { get; set; } = Color.FromArgb(203, 213, 225);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color HotGlyphColor { get; set; } = Color.Empty;

    /// <summary>Square hover fill (window caption buttons) instead of a rounded chip.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FlatHover { get; set; }

    public ShellIconButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size(40, 40);
        Cursor = Cursors.Hand;
        BackColor = Color.White;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        if (_hot || _down)
        {
            using var bg = new SolidBrush(_down ? DownBackColor : HotBackColor);
            if (FlatHover)
                g.FillRectangle(bg, ClientRectangle);
            else
            {
                using var path = SidebarNavItem.Rounded(r, 8);
                g.FillPath(bg, path);
            }
        }
        var fg = (_hot || _down) && !HotGlyphColor.IsEmpty ? HotGlyphColor : GlyphColor;
        TextRenderer.DrawText(g, Glyph, _glyphFont, r, fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _glyphFont.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Dark navy renderer for the classic top menu bar.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkMenuColors())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? AppTheme.SidebarText : AppTheme.SidebarMuted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = AppTheme.SidebarMuted;
        base.OnRenderArrow(e);
    }

    private sealed class DarkMenuColors : ProfessionalColorTable
    {
        private static readonly Color Bg = AppTheme.SidebarBg;
        private static readonly Color Hover = AppTheme.SidebarHover;
        private static readonly Color Border = Color.FromArgb(51, 65, 85);

        public override Color MenuStripGradientBegin => Bg;
        public override Color MenuStripGradientEnd => Bg;
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientMiddle => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color MenuItemBorder => Border;
        public override Color MenuBorder => Border;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => AppTheme.PrimaryDark;
        public override Color CheckSelectedBackground => AppTheme.PrimaryDark;
        public override Color CheckPressedBackground => AppTheme.PrimaryDark;
    }
}

/// <summary>
/// Thin rounded vertical scrollbar for the navy sidebar. Hidden when content fits.
/// </summary>
public sealed class SidebarScrollBar : Control
{
    private const int TrackInset = 2;
    private const int MinThumb = 32;
    private int _content;
    private int _viewport;
    private int _value;
    private bool _hot;
    private bool _dragging;
    private int _dragStartY;
    private int _dragStartValue;

    public event Action? ValueChanged;

    public SidebarScrollBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Width = 10;
        BackColor = AppTheme.SidebarBg;
        Visible = false;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value => _value;

    private int MaxValue => Math.Max(0, _content - _viewport);

    public void SetRange(int content, int viewport)
    {
        _content = Math.Max(0, content);
        _viewport = Math.Max(1, viewport);
        Visible = _content > _viewport;
        SetValue(_value, force: true);
        Invalidate();
    }

    public void SetValue(int value, bool force = false)
    {
        var v = Math.Clamp(value, 0, MaxValue);
        if (v == _value && !force)
            return;
        _value = v;
        Invalidate();
        ValueChanged?.Invoke();
    }

    public void ScrollByWheel(int delta, int step) => SetValue(_value - Math.Sign(delta) * step);

    private Rectangle Track => new(TrackInset, TrackInset, Math.Max(2, Width - TrackInset * 2), Math.Max(2, Height - TrackInset * 2));

    private Rectangle Thumb
    {
        get
        {
            var t = Track;
            if (_content <= 0)
                return t;
            var h = Math.Clamp((int)(t.Height * (_viewport / (double)_content)), MinThumb, t.Height);
            var y = MaxValue == 0 ? t.Top : t.Top + (int)((t.Height - h) * (_value / (double)MaxValue));
            return new Rectangle(t.Left, y, t.Width, h);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var t = Track;
        var radius = Math.Max(1, t.Width / 2);
        using (var track = new SolidBrush(AppTheme.SidebarHover))
        using (var trackPath = SidebarNavItem.Rounded(t, radius))
            g.FillPath(track, trackPath);

        var thumbColor = _dragging || _hot ? AppTheme.Primary : Color.FromArgb(71, 85, 105);
        using var thumb = new SolidBrush(thumbColor);
        using var thumbPath = SidebarNavItem.Rounded(Thumb, radius);
        g.FillPath(thumb, thumbPath);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        var thumb = Thumb;
        if (thumb.Contains(e.Location))
        {
            _dragging = true;
            _dragStartY = e.Y;
            _dragStartValue = _value;
            Capture = true;
            Invalidate();
        }
        else
        {
            SetValue(_value + (e.Y < thumb.Top ? -_viewport : _viewport));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
            return;
        var travel = Track.Height - Thumb.Height;
        if (travel <= 0)
            return;
        var dv = (int)((e.Y - _dragStartY) * (MaxValue / (double)travel));
        SetValue(_dragStartValue + dv);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging)
            return;
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        ScrollByWheel(e.Delta, SidebarNavItem.ItemHeight);
        if (e is HandledMouseEventArgs h)
            h.Handled = true;
        base.OnMouseWheel(e);
    }
}
