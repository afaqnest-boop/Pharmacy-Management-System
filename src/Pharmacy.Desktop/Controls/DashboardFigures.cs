using System.Drawing.Drawing2D;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>One number on the dashboard, and the screen that lists what it counts.</summary>
public sealed record DashboardFigure(string Key, string Title, string Value, string Note, Action Open);

/// <summary>A dashboard card: pressed by the mouse, or by Enter or Space after Tab.</summary>
public sealed class DashboardCard : Control
{
    private readonly Font _titleFont = AppTheme.FontRegular(10.5f);
    private readonly Font _valueFont = AppTheme.FontBold(17f);
    private readonly Font _noteFont = AppTheme.FontRegular(9.5f);
    private DashboardFigure _figure;
    private bool _hover;

    public DashboardCard(DashboardFigure figure)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        BackColor = AppTheme.CanvasBg;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        _figure = figure;
        Show(figure);
    }

    public DashboardFigure Figure => _figure;

    public int NeededHeight => _titleFont.Height + _valueFont.Height + _noteFont.Height + 32;

    public void Show(DashboardFigure figure)
    {
        _figure = figure;
        Name = "dashboard_" + figure.Key;
        AccessibleName = $"{figure.Title}: {figure.Value}، {figure.Note}";
        Invalidate();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        _figure.Open();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyData is not (Keys.Enter or Keys.Space))
            return;
        e.Handled = e.SuppressKeyPress = true;
        _figure.Open();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var accent = AppTheme.Primary;
        using (var path = SidebarNavItem.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 10))
        {
            g.FillPath(Brushes.White, path);
            using var border = new Pen(Focused || _hover ? accent : AppTheme.BorderColor, Focused ? 2f : 1f);
            g.DrawPath(border, path);
        }
        using (var bar = new SolidBrush(accent))
            g.FillRectangle(bar, Width - 7, 14, 4, Height - 28);

        const TextFormatFlags flags = TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var top = 14;
        void Line(string text, Font font, Color color)
        {
            TextRenderer.DrawText(g, text, font, new Rectangle(12, top, Width - 34, font.Height + 2), color, flags);
            top += font.Height + 2;
        }
        Line(_figure.Title, _titleFont, AppTheme.TextMuted);
        Line(_figure.Value, _valueFont, AppTheme.TextPrimary);
        Line(_figure.Note, _noteFont, AppTheme.TextMuted);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _valueFont.Dispose();
            _noteFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
