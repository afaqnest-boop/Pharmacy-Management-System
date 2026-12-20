using System.Drawing.Drawing2D;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Two overlapping sheets: the usual "copy" glyph. Shared by the sales log grid and the invoice details header.</summary>
internal static class CopyIcon
{
    public const int Size = 16;

    public static void Draw(Graphics g, Rectangle bounds, Color color, Color fill)
    {
        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.6f) { LineJoin = LineJoin.Round };
        var sheet = Math.Min(bounds.Width, bounds.Height) - 5;
        var back = new Rectangle(bounds.Left + 4, bounds.Top, sheet, sheet);
        var front = new Rectangle(bounds.Left, bounds.Top + 4, sheet, sheet);
        using (var path = Round(back, 2))
            g.DrawPath(pen, path);
        using (var fillBrush = new SolidBrush(fill))
        using (var path = Round(front, 2))
        {
            g.FillPath(fillBrush, path);
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = previous;
    }

    private static GraphicsPath Round(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Small clickable copy icon with hover feedback and a tooltip.</summary>
internal sealed class CopyIconButton : Control
{
    private bool _hover;
    private readonly ToolTip _tip = new();

    public CopyIconButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(30, 30);
        Cursor = Cursors.Hand;
        BackColor = Color.White;
        TabStop = false;
        AccessibleName = "نسخ رقم الفاتورة";
        _tip.SetToolTip(this, "نسخ رقم الفاتورة");
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_hover ? AppTheme.PrimaryLight : BackColor);
        var icon = new Rectangle((Width - CopyIcon.Size) / 2, (Height - CopyIcon.Size) / 2, CopyIcon.Size, CopyIcon.Size);
        CopyIcon.Draw(e.Graphics, icon, _hover ? AppTheme.PrimaryDark : AppTheme.TextMuted, _hover ? AppTheme.PrimaryLight : BackColor);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tip.Dispose();
        base.Dispose(disposing);
    }
}
