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

public sealed class MetricCard : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ValueText { get; set; } = "—";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Hint { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Accent { get; set; } = AppTheme.Primary;

    public MetricCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 180;
        Margin = new Padding(8);
        BackColor = AppTheme.CardBg;
        RightToLeft = RightToLeft.Yes;
    }

    public void Set(string value, string hint)
    {
        ValueText = value;
        Hint = hint;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(AppTheme.CardBg);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = SidebarNavItem.Rounded(rect, AppTheme.Radius);
        using var fill = new SolidBrush(AppTheme.CardBg);
        using var border = new Pen(AppTheme.BorderColor);
        g.FillPath(fill, path);
        g.DrawPath(border, path);

        using var accent = new SolidBrush(Accent);
        var bar = new Rectangle(Width - 10, 18, 4, Height - 36);
        g.FillRectangle(accent, bar);

        using var titleFont = AppTheme.FontRegular(11f);
        using var valueFont = AppTheme.FontHeading(18f);
        using var hintFont = AppTheme.FontRegular(10.5f);

        static string Mark(string s) =>
            string.IsNullOrEmpty(s) || s.StartsWith('\u200F') ? s : "\u200F" + s;

        var x = 16;
        var w = Math.Max(20, Width - 40);
        var y = 16;
        // Top alignment + generous boxes — VerticalCenter was clipping Arabic ascenders/descenders.
        var titleH = Math.Max(TextRenderer.MeasureText("أبجد هوز", titleFont).Height + 12, 32);
        var valueH = Math.Max(TextRenderer.MeasureText("2,450.00 ر.ي", valueFont).Height + 14, 48);
        var hintH = Math.Max(TextRenderer.MeasureText("أبجد هوز حرف", hintFont).Height + 12, 30);
        var flags = TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping
                    | TextFormatFlags.TextBoxControl;

        TextRenderer.DrawText(g, Mark(Title), titleFont, new Rectangle(x, y, w, titleH), AppTheme.TextMuted, flags);
        TextRenderer.DrawText(g, Mark(ValueText), valueFont, new Rectangle(x, y + titleH, w, valueH), AppTheme.TextPrimary, flags);
        TextRenderer.DrawText(g, Mark(Hint), hintFont, new Rectangle(x, y + titleH + valueH, w, hintH), Accent, flags);

        var measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        var clipped = TextRenderer.MeasureText(g, Mark(Hint), hintFont, new Size(int.MaxValue, hintH), measure).Width > w
                      || TextRenderer.MeasureText(g, Mark(Title), titleFont, new Size(int.MaxValue, titleH), measure).Width > w
                      || TextRenderer.MeasureText(g, Mark(ValueText), valueFont, new Size(int.MaxValue, valueH), measure).Width > w;
        var tip = clipped ? $"{Title}\n{ValueText}\n{Hint}".Trim() : "";
        if (_tipText != tip)
        {
            _tipText = tip;
            _tip.SetToolTip(this, tip);
        }
    }

    private readonly ToolTip _tip = new() { ShowAlways = true };
    private string _tipText = "";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tip.Dispose();
        base.Dispose(disposing);
    }
}

public sealed class LightSalesChart : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(string Label, long Value)> Points { get; private set; } = [];

    public LightSalesChart()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = AppTheme.CardBg;
    }

    public void SetPoints(IReadOnlyList<(string Label, long Value)> points)
    {
        Points = points;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (Points.Count == 0 || Width < 80 || Height < 80)
            return;

        if (Points.All(p => p.Value <= 0))
        {
            using var emptyFont = AppTheme.FontRegular(11f);
            using var muted = new SolidBrush(AppTheme.TextMuted);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.DirectionRightToLeft
            };
            g.DrawString("\u200Fلا توجد مبيعات في هذه الفترة.", emptyFont, muted, ClientRectangle, format);
            return;
        }

        const int labelBand = 32;
        var plot = new Rectangle(52, 14, Math.Max(40, Width - 68), Math.Max(40, Height - 14 - labelBand));
        var max = Points.Max(p => p.Value);
        if (max <= 0) max = 1;
        using var gridPen = new Pen(AppTheme.BorderColor);
        using var labelFont = AppTheme.FontRegular(10f);
        using var labelBrush = new SolidBrush(AppTheme.TextMuted);
        for (var i = 0; i <= 3; i++)
        {
            var y = plot.Bottom - (plot.Height * i / 3f);
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
        }

        var step = Points.Count <= 1 ? plot.Width : plot.Width / (float)(Points.Count - 1);
        var rtl = RightToLeft == RightToLeft.Yes;
        var pts = new PointF[Points.Count];
        for (var i = 0; i < Points.Count; i++)
        {
            var x = rtl ? plot.Right - step * i : plot.Left + step * i;
            var y = plot.Bottom - (float)(Points[i].Value / (double)max) * plot.Height;
            pts[i] = new PointF(x, y);
            var size = g.MeasureString(Points[i].Label, labelFont);
            // Keep date labels fully inside the control (no horizontal/vertical clip).
            var labelX = Math.Clamp(x - size.Width / 2f, 4f, Math.Max(4f, Width - size.Width - 4f));
            var labelY = Math.Min(plot.Bottom + 8f, Height - size.Height - 4f);
            g.DrawString(Points[i].Label, labelFont, labelBrush, labelX, labelY);
        }

        if (pts.Length >= 2)
        {
            var fillPts = new PointF[pts.Length + 2];
            Array.Copy(pts, fillPts, pts.Length);
            fillPts[^2] = new PointF(pts[^1].X, plot.Bottom);
            fillPts[^1] = new PointF(pts[0].X, plot.Bottom);
            using var area = new SolidBrush(Color.FromArgb(36, AppTheme.Primary));
            g.FillPolygon(area, fillPts);

            using var line = new Pen(AppTheme.Primary, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(line, pts);
        }

        using var dot = new SolidBrush(AppTheme.Primary);
        using var halo = new Pen(Color.White, 2f);
        foreach (var p in pts)
        {
            g.FillEllipse(dot, p.X - 4.5f, p.Y - 4.5f, 9, 9);
            g.DrawEllipse(halo, p.X - 4.5f, p.Y - 4.5f, 9, 9);
        }
    }
}

public sealed class RecentSalesList : Control
{
    public sealed class Row
    {
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public string When { get; init; } = "";
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public RecentSalesList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = AppTheme.CardBg;
    }

    public void SetRows(IReadOnlyList<Row> rows)
    {
        Rows = rows;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var titleFont = AppTheme.FontBold(11f);
        using var subFont = AppTheme.FontRegular(10.5f);
        using var text = new SolidBrush(AppTheme.TextPrimary);
        using var muted = new SolidBrush(AppTheme.TextMuted);
        using var line = new Pen(AppTheme.BorderColor);
        static string Mark(string s) =>
            string.IsNullOrEmpty(s) || s.StartsWith('\u200F') ? s : "\u200F" + s;

        var flags = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

        if (Rows.Count == 0)
        {
            TextRenderer.DrawText(
                g,
                "\u200Fلا توجد عمليات بيع حديثة.",
                titleFont,
                new Rectangle(12, 14, Math.Max(20, Width - 24), titleFont.Height + 12),
                AppTheme.TextMuted,
                flags);
            return;
        }

        var titleH = titleFont.Height + 10;
        var subH = subFont.Height + 10;
        var y = 8;
        foreach (var row in Rows)
        {
            if (y > Height - 8) break;
            var w = Math.Max(20, Width - 24);
            TextRenderer.DrawText(g, Mark(row.Title), titleFont, new Rectangle(12, y, w, titleH), AppTheme.TextPrimary, flags);
            TextRenderer.DrawText(
                g,
                Mark($"{row.Detail}   ·   {row.When}"),
                subFont,
                new Rectangle(12, y + titleH, w, subH),
                AppTheme.TextMuted,
                flags);
            y += titleH + subH + 6;
            g.DrawLine(line, 8, y, Width - 8, y);
            y += 8;
        }
    }
}
