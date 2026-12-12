using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Pharmacy.Desktop.Theme;

public sealed class SidebarNavItem : Control
{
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
        Height = 50;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 2, 0, 2);
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var rtl = RightToLeft == RightToLeft.Yes;
        var bounds = new Rectangle(8, 2, Width - 16, Height - 4);
        if (Active || _hot)
        {
            using var bg = new SolidBrush(Active ? Color.FromArgb(15, 118, 110) : AppTheme.SidebarHover);
            using var path = Rounded(bounds, 8);
            g.FillPath(bg, path);
        }

        if (Active)
        {
            using var bar = new SolidBrush(Color.FromArgb(153, 246, 228));
            var x = rtl ? Width - 6 : 2;
            g.FillRectangle(bar, x, 10, 3, Height - 20);
        }

        using var iconFont = new Font("Segoe MDL2 Assets", 12f);
        using var textFont = AppTheme.FontBold(11.5f);
        using var brush = new SolidBrush(Active || _hot ? Color.White : AppTheme.SidebarText);
        using var iconFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var iconRect = rtl ? new RectangleF(Width - 48, 0, 28, Height) : new RectangleF(20, 0, 28, Height);
        g.DrawString(Glyph, iconFont, brush, iconRect, iconFormat);
        var textRect = rtl ? new RectangleF(16, 0, Width - 68, Height) : new RectangleF(52, 0, Width - 68, Height);
        using var textFormat = new StringFormat
        {
            Alignment = rtl ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = (rtl ? StringFormatFlags.DirectionRightToLeft : 0) | StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        g.DrawString(Label, textFont, brush, textRect, textFormat);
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
        Height = 138;
        Margin = new Padding(8);
        BackColor = AppTheme.CardBg;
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
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = SidebarNavItem.Rounded(rect, AppTheme.Radius);
        using var fill = new SolidBrush(AppTheme.CardBg);
        using var border = new Pen(AppTheme.BorderColor);
        g.FillPath(fill, path);
        g.DrawPath(border, path);

        var rtl = RightToLeft == RightToLeft.Yes;
        using var accent = new SolidBrush(Accent);
        var bar = rtl ? new Rectangle(Width - 8, 16, 4, Height - 32) : new Rectangle(4, 16, 4, Height - 32);
        g.FillRectangle(accent, bar);

        using var titleFont = AppTheme.FontRegular(11f);
        using var valueFont = AppTheme.FontHeading(18f);
        using var hintFont = AppTheme.FontRegular(10.5f);
        using var titleBrush = new SolidBrush(AppTheme.TextMuted);
        using var valueBrush = new SolidBrush(AppTheme.TextPrimary);
        using var hintBrush = new SolidBrush(Accent);
        using var format = new StringFormat
        {
            Alignment = rtl ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = StringAlignment.Near,
            FormatFlags = (rtl ? StringFormatFlags.DirectionRightToLeft : 0) | StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        // Cairo's reported line height is taller than the glyphs. Size the
        // three lines from the point size so the hint stays inside the card.
        float Line(float points) => points * g.DpiY / 72f * 1.55f;
        var titleH = Line(11f);
        var valueH = Line(18f);
        var hintH = Line(10.5f);
        var x = 16f;
        var w = Math.Max(20, Width - 32);
        var y = 12f;
        g.DrawString(Title, titleFont, titleBrush, new RectangleF(x, y, w, titleH), format);
        g.DrawString(ValueText, valueFont, valueBrush, new RectangleF(x, y + titleH, w, valueH), format);
        g.DrawString(Hint, hintFont, hintBrush, new RectangleF(x, y + titleH + valueH + 2, w, hintH), format);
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
            using var emptyFont = AppTheme.FontRegular(10f);
            using var muted = new SolidBrush(AppTheme.TextMuted);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft };
            g.DrawString("لا توجد مبيعات في هذه الفترة.", emptyFont, muted, ClientRectangle, format);
            return;
        }

        var plot = new Rectangle(48, 12, Width - 64, Height - 56);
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
            g.DrawString(Points[i].Label, labelFont, labelBrush, x - size.Width / 2f, plot.Bottom + 6);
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
        var rtl = RightToLeft == RightToLeft.Yes;
        using var format = new StringFormat
        {
            Alignment = rtl ? StringAlignment.Far : StringAlignment.Near,
            FormatFlags = (rtl ? StringFormatFlags.DirectionRightToLeft : 0) | StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };

        if (Rows.Count == 0)
        {
            g.DrawString("لا توجد عمليات بيع حديثة.", titleFont, muted, new RectangleF(12, 14, Width - 24, titleFont.Height + 6), format);
            return;
        }

        var y = 4f;
        foreach (var row in Rows)
        {
            if (y > Height - 8) break;
            g.DrawString(row.Title, titleFont, text, new RectangleF(12, y, Width - 24, titleFont.Height + 2), format);
            g.DrawString($"{row.Detail}   ·   {row.When}", subFont, muted, new RectangleF(12, y + titleFont.Height, Width - 24, subFont.Height + 2), format);
            y += titleFont.Height + subFont.Height + 8;
            g.DrawLine(line, 8, y, Width - 8, y);
            y += 6;
        }
    }
}
