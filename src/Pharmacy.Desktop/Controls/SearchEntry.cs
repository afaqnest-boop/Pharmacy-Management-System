using System.ComponentModel;
using System.Drawing.Drawing2D;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Header entry that opens global search: a search field in looks, a button in behaviour.</summary>
public sealed class SearchEntry : Control
{
    private const int IconColumn = 40;
    private const int FullWidth = 230;
    private const string Shortcut = "Ctrl+K";
    private readonly Font _glyphFont = new("Segoe MDL2 Assets", 12f);
    private readonly Font _textFont = AppTheme.FontRegular(10f);
    private readonly Font _keyFont = AppTheme.FontRegular(8.5f);
    private bool _hot;
    private bool _compact;

    public SearchEntry()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(FullWidth, Math.Max(40, _textFont.Height + 14));
        BackColor = Color.White;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = "بحث شامل";
        AccessibleDescription = Shortcut;
    }

    /// <summary>Icon only, for a narrow header.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            Width = value ? IconColumn + 4 : FullWidth;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using (var path = SidebarNavItem.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8))
        using (var back = new SolidBrush(AppTheme.CanvasBg))
        using (var border = new Pen(_hot || Focused ? AppTheme.Primary : AppTheme.BorderColor))
        {
            g.FillPath(back, path);
            g.DrawPath(border, path);
        }

        const TextFormatFlags middle = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, "\uE721", _glyphFont, new Rectangle(Width - IconColumn - 2, 0, IconColumn, Height), AppTheme.PrimaryDark,
            middle | TextFormatFlags.HorizontalCenter);
        if (_compact)
            return;
        var keyWidth = TextRenderer.MeasureText(Shortcut, _keyFont, Size.Empty, TextFormatFlags.NoPadding).Width + 12;
        TextRenderer.DrawText(g, Shortcut, _keyFont, new Rectangle(4, 0, keyWidth, Height), AppTheme.TextMuted,
            middle | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, "بحث شامل", _textFont, new Rectangle(keyWidth + 4, 0, Width - keyWidth - IconColumn - 8, Height),
            AppTheme.TextMuted, middle | TextFormatFlags.Right | TextFormatFlags.RightToLeft);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _glyphFont.Dispose();
            _textFont.Dispose();
            _keyFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
