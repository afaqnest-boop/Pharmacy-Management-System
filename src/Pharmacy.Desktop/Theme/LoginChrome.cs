using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Pharmacy.Desktop.Theme;

/// <summary>Soft navy atmospheric backdrop for the login window.</summary>
public sealed class LoginBackdrop : Panel
{
    public LoginBackdrop()
    {
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        BackColor = AppTheme.SidebarBg;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var bg = new LinearGradientBrush(
            ClientRectangle,
            Color.FromArgb(15, 23, 42),
            Color.FromArgb(17, 55, 64),
            140f);
        g.FillRectangle(bg, ClientRectangle);

        using var glow = new SolidBrush(Color.FromArgb(40, 13, 148, 136));
        g.FillEllipse(glow, Width * 0.52f, -Height * 0.2f, Width * 0.72f, Height * 0.58f);
        using var glow2 = new SolidBrush(Color.FromArgb(28, 15, 23, 42));
        g.FillEllipse(glow2, -Width * 0.28f, Height * 0.52f, Width * 0.58f, Height * 0.62f);

        using var ring = new Pen(Color.FromArgb(24, 255, 255, 255), 1.5f);
        g.DrawEllipse(ring, Width - 210, 40, 150, 150);
        g.DrawEllipse(ring, -50, Height - 190, 190, 190);
    }
}

/// <summary>White elevated login card with rounded border and soft shadow.</summary>
public sealed class LoginCardSurface : Panel
{
    public LoginCardSurface()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        BackColor = Color.FromArgb(15, 23, 42);
        RightToLeft = RightToLeft.No;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var shadow = new Rectangle(12, 14, Width - 24, Height - 22);
        using (var path = SidebarNavItem.Rounded(shadow, AppTheme.Radius + 2))
        using (var brush = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            g.FillPath(brush, path);

        var card = new Rectangle(8, 8, Width - 20, Height - 20);
        using (var path = SidebarNavItem.Rounded(card, AppTheme.Radius))
        using (var fill = new SolidBrush(Color.White))
        using (var border = new Pen(Color.FromArgb(226, 232, 240)))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }
}

/// <summary>Compact pharmacy mark: teal rounded square with a white cross.</summary>
public sealed class PharmacyMark : Control
{
    public PharmacyMark()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size(44, 44);
        BackColor = Color.White;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = SidebarNavItem.Rounded(rect, 11);
        using var fill = new LinearGradientBrush(rect, AppTheme.Primary, AppTheme.PrimaryDark, 90f);
        g.FillPath(fill, path);

        using var cross = new SolidBrush(Color.White);
        var cx = Width / 2f;
        var cy = Height / 2f;
        var arm = Math.Min(Width, Height) * 0.17f;
        var thick = Math.Max(3.2f, Math.Min(Width, Height) * 0.13f);
        g.FillRectangle(cross, cx - thick / 2f, cy - arm * 1.55f, thick, arm * 3.1f);
        g.FillRectangle(cross, cx - arm * 1.55f, cy - thick / 2f, arm * 3.1f, thick);
    }
}

/// <summary>
/// Login input: rounded fill + border painted by the shell; only the TextBox is a child,
/// inset so corners stay visible. Icons are painted (not child Labels) to avoid covering corners.
/// </summary>
public sealed class LoginFieldShell : Panel
{
    private const int EmSetMargins = 0xD3;
    private const int EcLeftMargin = 0x1;
    private const int EcRightMargin = 0x2;
    private const int CornerRadius = 10;
    private const int SidePad = 14;
    private const int IconSlot = 36;

    private readonly TextBox _input;
    private readonly string _glyph;
    private string? _actionGlyph;
    private Rectangle _actionHit = Rectangle.Empty;
    private bool _focused;
    private bool _hover;
    private bool _actionHot;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TextBox Input => _input;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public event EventHandler? ActionClick;

    public LoginFieldShell(string glyph, bool password = false, string? actionGlyph = null)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        var height = Math.Max(56, AppTheme.InputHeight(11f) + 4);
        Height = height;
        MinimumSize = new Size(120, height);
        MaximumSize = new Size(10000, height);
        BackColor = Color.White;
        DoubleBuffered = true;
        RightToLeft = RightToLeft.No;
        Padding = Padding.Empty;
        Margin = new Padding(1, 4, 1, 4);
        Cursor = Cursors.IBeam;

        _glyph = glyph;
        _actionGlyph = actionGlyph;

        var fill = Color.FromArgb(248, 250, 252);
        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = AppTheme.FontRegular(11.5f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = fill,
            RightToLeft = RightToLeft.Yes,
            TextAlign = HorizontalAlignment.Left,
            Margin = Padding.Empty,
            Multiline = false,
            AutoSize = false
        };
        if (password)
        {
            // Bullet mask: between tiny middle-dot and oversized system password char.
            _input.Font = AppTheme.FontRegular(11f);
            _input.UseSystemPasswordChar = false;
            _input.PasswordChar = '\u2022';
        }

        _input.GotFocus += (_, _) =>
        {
            SetFocus(true);
            if (_input.TextLength == 0)
                _input.Select(0, 0);
        };
        _input.LostFocus += (_, _) => SetFocus(false);
        _input.HandleCreated += (_, _) => ApplyEditMargins();
        _input.TextChanged += (_, _) => Invalidate();

        Controls.Add(_input);

        Resize += (_, _) => LayoutShell();
        HandleCreated += (_, _) => LayoutShell();
        MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        MouseLeave += (_, _) =>
        {
            _hover = false;
            _actionHot = false;
            Invalidate();
        };
        MouseMove += (_, e) =>
        {
            if (_actionGlyph is null) return;
            var hot = _actionHit.Contains(e.Location);
            if (hot == _actionHot) return;
            _actionHot = hot;
            Cursor = hot ? Cursors.Hand : Cursors.IBeam;
            Invalidate();
        };
        MouseClick += (_, e) =>
        {
            if (_actionGlyph is not null && _actionHit.Contains(e.Location))
                ActionClick?.Invoke(this, EventArgs.Empty);
            else
                _input.Focus();
        };
        Click += (_, _) =>
        {
            if (_actionGlyph is null || !_actionHit.Contains(PointToClient(Cursor.Position)))
                _input.Focus();
        };

        LayoutShell();
    }

    private void LayoutShell()
    {
        if (Width < 24 || Height < 24)
            return;

        // Keep a full ring around the TextBox so the rounded border is never covered.
        const int ring = 3;
        var hasAction = !string.IsNullOrEmpty(_actionGlyph);
        var left = ring + (hasAction ? IconSlot + 4 : SidePad);
        var right = Width - ring - IconSlot - 4;
        var top = (Height - _input.PreferredHeight) / 2;
        // Cairo caret sits high — slight downward nudge.
        top = Math.Max(ring + 2, top + 2);
        var h = Math.Max(18, Height - top - ring - 2);
        _input.SetBounds(left, top, Math.Max(40, right - left), h);

        if (hasAction)
            _actionHit = new Rectangle(ring + 2, ring, IconSlot, Height - ring * 2);
        else
            _actionHit = Rectangle.Empty;

        ApplyEditMargins();
        Invalidate();
    }

    private void ApplyEditMargins()
    {
        if (!_input.IsHandleCreated)
            return;
        // Breathing room before the leading icon (physical right in RTL).
        const int left = 4;
        const int right = 10;
        var margins = (IntPtr)((right << 16) | (left & 0xFFFF));
        NativeMethods.SendMessage(
            _input.Handle,
            EmSetMargins,
            (IntPtr)(EcLeftMargin | EcRightMargin),
            margins);
    }

    public void SetActionGlyph(string glyph)
    {
        _actionGlyph = glyph;
        LayoutShell();
    }

    private void SetFocus(bool focused)
    {
        _focused = focused;
        var fill = focused ? Color.FromArgb(240, 253, 250) : Color.FromArgb(248, 250, 252);
        _input.BackColor = fill;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // White card behind the rounded field.
        e.Graphics.Clear(Color.White);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var fillColor = _focused ? Color.FromArgb(240, 253, 250) : Color.FromArgb(248, 250, 252);
        var borderColor = _focused
            ? AppTheme.Primary
            : (_hover ? Color.FromArgb(148, 163, 184) : AppTheme.InputBorder);
        var borderW = _focused ? 2f : 1.5f;

        // Inset stroke so anti-alias pixels stay inside the control bounds.
        var inset = borderW / 2f;
        var rect = new RectangleF(inset, inset, Width - borderW - 0.5f, Height - borderW - 0.5f);
        using var path = RoundedF(rect, CornerRadius);
        using var fill = new SolidBrush(fillColor);
        using var border = new Pen(borderColor, borderW);
        g.FillPath(fill, path);
        g.DrawPath(border, path);

        using var iconFont = new Font("Segoe MDL2 Assets", 12f);
        var iconColor = _focused ? AppTheme.Primary : AppTheme.TextMuted;
        using var iconBrush = new SolidBrush(iconColor);
        using var center = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };

        var iconRect = new RectangleF(Width - SidePad - IconSlot, 0, IconSlot, Height);
        g.DrawString(_glyph, iconFont, iconBrush, iconRect, center);

        if (!string.IsNullOrEmpty(_actionGlyph))
        {
            using var actionBrush = new SolidBrush(_actionHot ? AppTheme.PrimaryDark : AppTheme.TextMuted);
            var actionRect = new RectangleF(_actionHit.X, _actionHit.Y, _actionHit.Width, _actionHit.Height);
            g.DrawString(_actionGlyph, iconFont, actionBrush, actionRect, center);
        }
    }

    private static GraphicsPath RoundedF(RectangleF bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}

/// <summary>Pill-style status/hint strip for the login card footer.</summary>
public sealed class LoginHintStrip : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Message
    {
        get => _message;
        set { _message = value; Invalidate(); }
    }

    private string _message = "";

    public LoginHintStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 86;
        MinimumSize = new Size(80, 80);
        Margin = new Padding(1, 4, 1, 6);
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
    }

    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Color.White);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (Width < 8 || Height < 8) return;

        const float penW = 1.5f;
        var inset = penW / 2f;
        var rect = new RectangleF(inset, inset, Width - penW - 0.5f, Height - penW - 0.5f);
        using var path = RoundedF(rect, 8);
        using var fill = new SolidBrush(Color.FromArgb(240, 253, 250));
        using var border = new Pen(Color.FromArgb(153, 246, 228), penW);
        g.FillPath(fill, path);
        g.DrawPath(border, path);

        using var font = AppTheme.FontRegular(10.5f);
        var textRect = Rectangle.Round(RectangleF.Inflate(rect, -16, -14));
        var flags = TextFormatFlags.HorizontalCenter
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.WordBreak
                    | TextFormatFlags.TextBoxControl
                    | TextFormatFlags.NoPrefix
                    | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, _message, font, textRect, AppTheme.PrimaryDark, flags);
    }

    private static GraphicsPath RoundedF(RectangleF bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
