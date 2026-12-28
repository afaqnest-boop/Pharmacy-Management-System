using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Pharmacy.Desktop.Theme;

public sealed class SidebarNavItem : Control
{
    public const int ItemHeight = 52;
    public const int ItemGap = 4;
    private const int IconCol = 36;
    private const int SidePad = 10;
    private bool _hot;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Label { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Active { get; set; }

    public SidebarNavItem()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        // Keep LTR host; paint Arabic on the physical right (same pattern as form labels).
        RightToLeft = RightToLeft.No;
        Height = ItemHeight;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, ItemGap / 2, 0, ItemGap / 2);
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var bounds = new Rectangle(6, 2, Math.Max(8, Width - 12), Height - 4);
        if (Active || _hot)
        {
            using var bg = new SolidBrush(Active ? Color.FromArgb(15, 118, 110) : AppTheme.SidebarHover);
            using var path = Rounded(bounds, 8);
            g.FillPath(bg, path);
        }

        if (Active)
        {
            using var bar = new SolidBrush(Color.FromArgb(153, 246, 228));
            g.FillRectangle(bar, Width - 5, 12, 3, Height - 24);
        }

        using var iconFont = new Font("Segoe MDL2 Assets", 12f);
        using var textFont = AppTheme.FontBold(11f);
        var fg = Active || _hot ? Color.White : AppTheme.SidebarText;
        using var brush = new SolidBrush(fg);

        // Icon on the physical right; label fills the rest, right-aligned for Arabic.
        var iconRect = new Rectangle(Width - SidePad - IconCol, 0, IconCol, Height);
        using var iconFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(Glyph, iconFont, brush, iconRect, iconFormat);

        var textLeft = SidePad;
        var textRight = iconRect.Left - 6;
        var textRect = new Rectangle(textLeft, 0, Math.Max(8, textRight - textLeft), Height);
        var flags = TextFormatFlags.Right
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.SingleLine
                    | TextFormatFlags.NoPadding
                    | TextFormatFlags.NoPrefix;
        var oneLine = TextRenderer.MeasureText(g, Label, textFont, new Size(int.MaxValue, Height), flags).Width;
        if (oneLine <= textRect.Width)
        {
            TextRenderer.DrawText(g, Label, textFont, textRect, fg, flags);
            return;
        }

        // Too long for one line: wrap to two lines with a slightly smaller font instead of cutting.
        using var wrapFont = AppTheme.FontBold(10f);
        var wrapFlags = TextFormatFlags.Right
                        | TextFormatFlags.WordBreak
                        | TextFormatFlags.EndEllipsis
                        | TextFormatFlags.NoPadding
                        | TextFormatFlags.NoPrefix;
        var wrappedH = Math.Min(Height - 4, TextRenderer.MeasureText(g, Label, wrapFont, new Size(textRect.Width, int.MaxValue), wrapFlags).Height);
        var wrapRect = new Rectangle(textRect.X, Math.Max(2, (Height - wrappedH) / 2), textRect.Width, wrappedH);
        TextRenderer.DrawText(g, Label, wrapFont, wrapRect, fg, wrapFlags);
    }

    internal static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Clickable sidebar section header with an expand/collapse chevron.</summary>
public sealed class SidebarNavSection : Control
{
    public const int HeaderHeight = 32;
    private bool _hot;
    private bool _expanded;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            Invalidate();
        }
    }

    public SidebarNavSection()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        RightToLeft = RightToLeft.No;
        Height = HeaderHeight;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 10, 0, 2);
        AccessibleRole = AccessibleRole.ButtonDropDown;
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        if (_hot)
        {
            using var bg = new SolidBrush(AppTheme.SidebarHover);
            using var path = SidebarNavItem.Rounded(new Rectangle(6, 2, Math.Max(8, Width - 12), Height - 4), 8);
            g.FillPath(bg, path);
        }

        using var iconFont = new Font("Segoe MDL2 Assets", 9f);
        using var textFont = AppTheme.FontBold(9.5f);
        var fg = _hot ? Color.White : AppTheme.SidebarMuted;
        using var brush = new SolidBrush(fg);

        var chevron = Expanded ? "\uE70D" : "\uE76B";
        var chevronRect = new Rectangle(8, 0, 22, Height);
        using var iconFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(chevron, iconFont, brush, chevronRect, iconFormat);

        var textRect = new Rectangle(32, 0, Math.Max(8, Width - 44), Height);
        var flags = TextFormatFlags.Right
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPadding
                    | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, Title, textFont, textRect, fg, flags);
    }
}
