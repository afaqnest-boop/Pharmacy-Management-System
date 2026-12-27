using Pharmacy.Core.Common;
using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Pharmacy.Desktop.Theme;

/// <summary>
/// Painted chrome for the dark navy dashboard. Uses GDI+ only, so no extra UI library is required.
/// Krypton controls are used for buttons, the chart range combo, and the host form.
/// </summary>
public static class DashTheme
{
    public static readonly Color Window = Color.FromArgb(10, 22, 48);
    public static readonly Color Sidebar = Color.FromArgb(8, 18, 40);
    public static readonly Color Panel = Color.FromArgb(16, 32, 64);
    public static readonly Color PanelBorder = Color.FromArgb(36, 58, 102);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentBright = Color.FromArgb(59, 130, 246);
    public static readonly Color Text = Color.White;
    public static readonly Color Muted = Color.FromArgb(148, 163, 184);
    public static readonly Color StatusBar = Color.FromArgb(7, 16, 36);

    public static readonly Color SalesA = Color.FromArgb(29, 78, 216);
    public static readonly Color SalesB = Color.FromArgb(37, 99, 235);
    public static readonly Color PurchaseA = Color.FromArgb(21, 128, 61);
    public static readonly Color PurchaseB = Color.FromArgb(22, 163, 74);
    public static readonly Color MedicineA = Color.FromArgb(109, 40, 217);
    public static readonly Color MedicineB = Color.FromArgb(139, 92, 246);
    public static readonly Color CustomerA = Color.FromArgb(217, 119, 6);
    public static readonly Color CustomerB = Color.FromArgb(245, 158, 11);

    public static Font Ui(float size, FontStyle style = FontStyle.Regular) =>
        new(AppTheme.FontFamilyName, size, style);

    public static Font Icon(float size) => new("Segoe MDL2 Assets", size, FontStyle.Regular);

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        if (bounds.Width < d || bounds.Height < d)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

public sealed class StatCard : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ColorA { get; set; } = DashTheme.SalesA;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ColorB { get; set; } = DashTheme.SalesB;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = "\uE7BF";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ValueText { get; set; } = "0";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string DeltaText { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool DeltaPositive { get; set; } = true;

    public StatCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 132;
        Margin = new Padding(8);
    }

    public void SetValues(string value, string delta, bool positive)
    {
        ValueText = value;
        DeltaText = delta;
        DeltaPositive = positive;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = DashTheme.RoundedRect(rect, 16);
        using var brush = new LinearGradientBrush(rect, ColorA, ColorB, LinearGradientMode.ForwardDiagonal);
        g.FillPath(brush, path);

        using var wave = new GraphicsPath();
        var y = Height - 28;
        wave.AddBezier(0, y + 10, Width * 0.25f, y - 8, Width * 0.55f, y + 22, Width, y);
        wave.AddLine(Width, Height, 0, Height);
        wave.CloseFigure();
        using var waveBrush = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
        g.SetClip(path);
        g.FillPath(waveBrush, wave);
        g.ResetClip();

        var rtl = RightToLeft == RightToLeft.Yes;
        var iconRect = rtl ? new Rectangle(Width - 60, 18, 42, 42) : new Rectangle(18, 18, 42, 42);
        using var iconBg = new SolidBrush(Color.FromArgb(55, 255, 255, 255));
        g.FillEllipse(iconBg, iconRect);
        using var iconFont = DashTheme.Icon(16f);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Glyph, iconFont, Brushes.White, iconRect, sf);

        using var titleFont = DashTheme.Ui(10f);
        using var valueFont = DashTheme.Ui(18f, FontStyle.Bold);
        using var deltaFont = DashTheme.Ui(9f, FontStyle.Bold);
        using var textFormat = new StringFormat
        {
            Alignment = rtl ? StringAlignment.Far : StringAlignment.Near,
            FormatFlags = rtl ? StringFormatFlags.DirectionRightToLeft : 0
        };
        g.DrawString(Title, titleFont, Brushes.White, new RectangleF(rtl ? 16 : 72, 20, Width - 88f, 22), textFormat);
        g.DrawString(ValueText, valueFont, Brushes.White, new RectangleF(18, 70, Width - 32, 34), textFormat);
        var deltaColor = DeltaPositive ? Color.FromArgb(187, 247, 208) : Color.FromArgb(254, 202, 202);
        using var deltaBrush = new SolidBrush(deltaColor);
        g.DrawString(DeltaText, deltaFont, deltaBrush, new RectangleF(18, 104, Width - 32, 20), textFormat);
    }
}

public sealed class SalesChartPanel : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(string Label, long Value)> Points { get; set; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string CurrencySymbol { get; set; } = Money.DefaultSymbol;

    /// <summary>Short axis label with the currency, thousands written as a word.</summary>
    public static string TickText(decimal minor, string? currencySymbol)
    {
        var amount = minor / Money.MinorUnitsPerMajor;
        var text = amount >= 1000 ? $"{amount / 1000m:0.#} ألف" : amount.ToString("0");
        return $"{text} {currencySymbol}".TrimEnd();
    }

    public SalesChartPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = DashTheme.Panel;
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
        if (Points.Count == 0 || Width < 80 || Height < 80)
            return;

        var rtl = RightToLeft == RightToLeft.Yes;
        var plot = rtl
            ? new Rectangle(16, 56, Width - 86, Height - 96)
            : new Rectangle(58, 56, Width - 86, Height - 96);
        var max = Points.Max(p => p.Value);
        if (max <= 0) max = 1;

        using var gridPen = new Pen(Color.FromArgb(40, 148, 163, 184));
        using var labelFont = DashTheme.Ui(8f);
        using var muted = new SolidBrush(DashTheme.Muted);
        for (var i = 0; i <= 3; i++)
        {
            var y = plot.Bottom - (plot.Height * i / 3f);
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            var tickText = TickText(max * i / 3m, CurrencySymbol);
            var tickRect = rtl
                ? new RectangleF(plot.Right + 4, y - 8, 58, 16)
                : new RectangleF(4, y - 8, 50, 16);
            g.DrawString(tickText, labelFont, muted, tickRect,
                new StringFormat { Alignment = rtl ? StringAlignment.Near : StringAlignment.Far });
        }

        var step = Points.Count == 1 ? plot.Width : plot.Width / (float)(Points.Count - 1);
        var pts = new PointF[Points.Count];
        for (var i = 0; i < Points.Count; i++)
        {
            var x = rtl ? plot.Right - step * i : plot.Left + step * i;
            var y = plot.Bottom - (float)(Points[i].Value / (double)max) * plot.Height;
            pts[i] = new PointF(x, y);
            var labelSize = g.MeasureString(Points[i].Label, labelFont);
            g.DrawString(Points[i].Label, labelFont, muted, x - labelSize.Width / 2f, plot.Bottom + 8);
        }

        if (pts.Length >= 2)
        {
            using var line = new Pen(Color.FromArgb(96, 165, 250), 2.5f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(line, pts);
        }

        using var dot = new SolidBrush(Color.FromArgb(147, 197, 253));
        using var dotRing = new Pen(Color.White, 2f);
        foreach (var p in pts)
        {
            g.FillEllipse(dot, p.X - 5, p.Y - 5, 10, 10);
            g.DrawEllipse(dotRing, p.X - 5, p.Y - 5, 10, 10);
        }
    }
}

public sealed class IconShortcut : Control
{
    public string Glyph { get; }
    public string Caption { get; }
    private bool _hot;

    public IconShortcut(string glyph, string caption)
    {
        Glyph = glyph;
        Caption = caption;
        Size = new Size(124, 64);
        Margin = new Padding(0, 0, 10, 0);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = DashTheme.RoundedRect(rect, 12);
        using var bg = new SolidBrush(_hot ? DashTheme.Accent : Color.FromArgb(17, 36, 72));
        g.FillPath(bg, path);
        using var iconFont = DashTheme.Icon(14f);
        using var textFont = DashTheme.Ui(8.5f, FontStyle.Bold);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Glyph, iconFont, Brushes.White, new RectangleF(0, 6, Width, 26), sf);
        g.DrawString(Caption, textFont, Brushes.White, new RectangleF(4, 32, Width - 8, 24), sf);
    }
}

public sealed class ActivityListPanel : Control
{
    public sealed class Item
    {
        public string Glyph { get; init; } = "\uE7BF";
        public Color Badge { get; init; }
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string When { get; init; } = "";
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<Item> Items { get; private set; } = [];

    public ActivityListPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = DashTheme.Panel;
    }

    public void SetItems(IReadOnlyList<Item> items)
    {
        Items = items;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var titleFont = DashTheme.Ui(9.5f, FontStyle.Bold);
        using var subFont = DashTheme.Ui(8.5f);
        using var whenFont = DashTheme.Ui(8f);
        using var iconFont = DashTheme.Icon(11f);
        using var text = new SolidBrush(DashTheme.Text);
        using var muted = new SolidBrush(DashTheme.Muted);
        using var line = new Pen(Color.FromArgb(30, 148, 163, 184));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        var rtl = RightToLeft == RightToLeft.Yes;
        using var rtlText = new StringFormat
        {
            Alignment = StringAlignment.Near,
            FormatFlags = StringFormatFlags.DirectionRightToLeft
        };
        var y = 8f;
        if (Items.Count == 0)
        {
            g.DrawString("لا توجد نشاطات بعد", titleFont, muted, new RectangleF(16, 24, Width - 32, 24), rtl ? rtlText : new StringFormat());
            return;
        }

        foreach (var item in Items)
        {
            if (y > Height - 8) break;
            var badge = rtl
                ? new Rectangle(Width - 50, (int)y + 6, 34, 34)
                : new Rectangle(16, (int)y + 6, 34, 34);
            using var badgeBrush = new SolidBrush(item.Badge);
            g.FillEllipse(badgeBrush, badge);
            g.DrawString(item.Glyph, iconFont, Brushes.White, badge, sf);

            var textRect = rtl
                ? new RectangleF(88, y + 4, Width - 148, 20)
                : new RectangleF(60, y + 4, Width - 150, 20);
            var subRect = rtl
                ? new RectangleF(88, y + 24, Width - 148, 18)
                : new RectangleF(60, y + 24, Width - 150, 18);
            g.DrawString(item.Title, titleFont, text, textRect, rtl ? rtlText : new StringFormat());
            g.DrawString(item.Subtitle, subFont, muted, subRect, rtl ? rtlText : new StringFormat());
            var whenSize = g.MeasureString(item.When, whenFont);
            var whenX = rtl ? 16f : Width - whenSize.Width - 16;
            g.DrawString(item.When, whenFont, muted, whenX, y + 10);
            y += 58;
            g.DrawLine(line, 16, y, Width - 16, y);
            y += 4;
        }
    }
}
