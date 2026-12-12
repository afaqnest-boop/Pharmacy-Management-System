using System.ComponentModel;
using System.Drawing.Drawing2D;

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
        RightToLeft = RightToLeft.Yes;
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

/// <summary>Single-line input shell with leading icon and optional trailing action.</summary>
public sealed class LoginFieldShell : Panel
{
    private readonly Label _icon;
    private readonly TextBox _input;
    private readonly Label? _action;
    private bool _focused;
    private bool _hover;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TextBox Input => _input;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public event EventHandler? ActionClick;

    public LoginFieldShell(string glyph, bool password = false, string? actionGlyph = null)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        var height = Math.Max(52, AppTheme.InputHeight(11f));
        Height = height;
        MinimumSize = new Size(120, height);
        MaximumSize = new Size(10000, height);
        BackColor = Color.White;
        DoubleBuffered = true;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(1);
        Cursor = Cursors.IBeam;

        _icon = new Label
        {
            Text = glyph,
            Font = new Font("Segoe MDL2 Assets", 11.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Right,
            Width = 44,
            TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(0, 4, 0, 0),
            BackColor = Color.FromArgb(248, 250, 252)
        };

        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = AppTheme.FontRegular(11f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.FromArgb(248, 250, 252),
            RightToLeft = RightToLeft.Yes,
            Margin = new Padding(0)
        };
        if (password)
            _input.UseSystemPasswordChar = true;

        _input.GotFocus += (_, _) => SetFocus(true);
        _input.LostFocus += (_, _) => SetFocus(false);

        if (!string.IsNullOrEmpty(actionGlyph))
        {
            _action = new Label
            {
                Text = actionGlyph,
                Font = new Font("Segoe MDL2 Assets", 11.5f),
                ForeColor = AppTheme.TextMuted,
                Dock = DockStyle.Left,
                Width = 44,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(0, 4, 0, 0),
                Cursor = Cursors.Hand,
                BackColor = Color.FromArgb(248, 250, 252)
            };
            _action.Click += (_, _) => ActionClick?.Invoke(this, EventArgs.Empty);
            _action.MouseEnter += (_, _) => { _action.ForeColor = AppTheme.PrimaryDark; };
            _action.MouseLeave += (_, _) => { _action.ForeColor = AppTheme.TextMuted; };
        }

        // Vertically centered borderless textbox inside the painted shell.
        var inputHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(2, 0, 2, 0)
        };
        inputHost.Controls.Add(_input);
        inputHost.Resize += (_, _) => PlaceInput(inputHost);
        inputHost.HandleCreated += (_, _) => PlaceInput(inputHost);

        Controls.Add(inputHost);
        if (_action is not null)
            Controls.Add(_action);
        Controls.Add(_icon);

        MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        Click += (_, _) => _input.Focus();
        _icon.Click += (_, _) => _input.Focus();
        inputHost.Click += (_, _) => _input.Focus();
    }

    private void PlaceInput(Control host)
    {
        var line = Math.Max(_input.PreferredHeight, _input.Height);
        _input.Width = Math.Max(40, host.ClientSize.Width - 8);
        _input.Left = 4;
        var top = (host.ClientSize.Height - line) / 2;
        // The caret sits in the upper half of Cairo's line box, so drop it to the icon center.
        _input.Top = Math.Max(0, top + 4);
    }

    public void SetActionGlyph(string glyph)
    {
        if (_action is null) return;
        _action.Text = glyph;
    }

    private void SetFocus(bool focused)
    {
        _focused = focused;
        var fill = focused ? Color.FromArgb(240, 253, 250) : Color.FromArgb(248, 250, 252);
        _icon.ForeColor = focused ? AppTheme.Primary : AppTheme.TextMuted;
        _icon.BackColor = fill;
        if (_action is not null)
            _action.BackColor = fill;
        _input.BackColor = fill;
        if (_input.Parent is not null)
            _input.Parent.BackColor = fill;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = SidebarNavItem.Rounded(rect, 10);
        var fillColor = _focused ? Color.FromArgb(240, 253, 250) : Color.FromArgb(248, 250, 252);
        using var fill = new SolidBrush(fillColor);
        var borderColor = _focused ? AppTheme.Primary : (_hover ? Color.FromArgb(148, 163, 184) : AppTheme.BorderColor);
        using var border = new Pen(borderColor, _focused ? 1.8f : 1f);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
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
        Height = 34;
        BackColor = Color.White;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (Width < 8 || Height < 8) return;

        var rect = new Rectangle(0, 1, Width - 1, Height - 3);
        using var path = SidebarNavItem.Rounded(rect, 8);
        using var fill = new SolidBrush(Color.FromArgb(240, 253, 250));
        using var border = new Pen(Color.FromArgb(153, 246, 228));
        g.FillPath(fill, path);
        g.DrawPath(border, path);

        using var font = AppTheme.FontRegular(10.5f);
        using var brush = new SolidBrush(AppTheme.PrimaryDark);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.DirectionRightToLeft
        };
        g.DrawString(_message, font, brush, rect, format);
    }
}
