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
        Height = 46;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 2, 0, 2);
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
        using var textFont = AppTheme.FontBold(10.5f);
        using var brush = new SolidBrush(Active || _hot ? Color.White : AppTheme.SidebarText);
        using var iconFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var iconRect = rtl ? new RectangleF(Width - 48, 0, 28, Height) : new RectangleF(20, 0, 28, Height);
        g.DrawString(Glyph, iconFont, brush, iconRect, iconFormat);
        var textRect = rtl ? new RectangleF(16, 0, Width - 68, Height) : new RectangleF(52, 0, Width - 68, Height);
        using var textFormat = new StringFormat
        {
            Alignment = rtl ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = rtl ? StringFormatFlags.DirectionRightToLeft : 0,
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
        Height = 118;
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

        using var titleFont = AppTheme.FontRegular(9.5f);
        using var valueFont = AppTheme.FontHeading(16f);
        using var hintFont = AppTheme.FontRegular(8.5f);
        using var titleBrush = new SolidBrush(AppTheme.TextMuted);
        using var valueBrush = new SolidBrush(AppTheme.TextPrimary);
        using var hintBrush = new SolidBrush(Accent);
        using var format = new StringFormat
        {
            Alignment = rtl ? StringAlignment.Far : StringAlignment.Near,
            FormatFlags = rtl ? StringFormatFlags.DirectionRightToLeft : 0,
            Trimming = StringTrimming.EllipsisCharacter
        };
        var text = new RectangleF(16, 16, Width - 36, Height - 28);
        g.DrawString(Title, titleFont, titleBrush, new RectangleF(text.X, text.Y, text.Width, 22), format);
        g.DrawString(ValueText, valueFont, valueBrush, new RectangleF(text.X, text.Y + 28, text.Width, 32), format);
        g.DrawString(Hint, hintFont, hintBrush, new RectangleF(text.X, text.Y + 66, text.Width, 22), format);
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

        var plot = new Rectangle(48, 16, Width - 64, Height - 48);
        var max = Points.Max(p => p.Value);
        if (max <= 0) max = 1;
        using var gridPen = new Pen(AppTheme.BorderColor);
        using var labelFont = AppTheme.FontRegular(8f);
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
            using var line = new Pen(AppTheme.Primary, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(line, pts);
        }

        using var dot = new SolidBrush(AppTheme.Primary);
        foreach (var p in pts)
            g.FillEllipse(dot, p.X - 3.5f, p.Y - 3.5f, 7, 7);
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
        using var titleFont = AppTheme.FontBold(9.5f);
        using var subFont = AppTheme.FontRegular(8.5f);
        using var text = new SolidBrush(AppTheme.TextPrimary);
        using var muted = new SolidBrush(AppTheme.TextMuted);
        using var line = new Pen(AppTheme.BorderColor);
        var rtl = RightToLeft == RightToLeft.Yes;
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            FormatFlags = rtl ? StringFormatFlags.DirectionRightToLeft : 0,
            Trimming = StringTrimming.EllipsisCharacter
        };

        if (Rows.Count == 0)
        {
            g.DrawString("لا توجد عمليات بيع حديثة.", titleFont, muted, new RectangleF(8, 12, Width - 16, 28), format);
            return;
        }

        var y = 4f;
        foreach (var row in Rows)
        {
            if (y > Height - 8) break;
            g.DrawString(row.Title, titleFont, text, new RectangleF(8, y, Width - 16, 20), format);
            g.DrawString($"{row.Detail}   ·   {row.When}", subFont, muted, new RectangleF(8, y + 20, Width - 16, 18), format);
            y += 46;
            g.DrawLine(line, 8, y, Width - 8, y);
            y += 6;
        }
    }
}
