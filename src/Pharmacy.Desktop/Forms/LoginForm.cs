using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class LoginForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly LoginFieldShell _usernameField;
    private readonly LoginFieldShell _passwordField;
    private readonly Panel _errorHost;
    private readonly Label _lblError;
    private readonly Panel _cardInner;
    private readonly TableLayoutPanel _stack;
    private readonly KryptonButton _btnLogin;
    private bool _passwordVisible;

    public User? AuthenticatedUser { get; private set; }

    public LoginForm(AppServices services)
    {
        _services = services;
        var pharmacyName = string.IsNullOrWhiteSpace(services.CurrentSettings.PharmacyName)
            ? "صيدلية الشفاء"
            : services.CurrentSettings.PharmacyName;

        Text = "تسجيل الدخول - نظام إدارة الصيدلية";
        Size = new Size(720, 860);
        MinimumSize = new Size(680, 800);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        // Keep Arabic text RTL, but avoid WinForms docking mirroring so brand/card
        // chrome can use predictable physical Left/Right docks.
        RightToLeftLayout = false;
        BackColor = AppTheme.SidebarBg;
        if (StateCommon is not null)
        {
            StateCommon.Back.Color1 = AppTheme.SidebarBg;
            StateCommon.Border.Color1 = AppTheme.SidebarBg;
        }

        var backdrop = new LoginBackdrop();
        Controls.Add(backdrop);

        var stage = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 3,
            BackColor = AppTheme.SidebarBg,
            RightToLeft = RightToLeft.Yes
        };
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 500));
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        stage.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        stage.RowStyles.Add(new RowStyle(SizeType.Absolute, 680));
        stage.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        backdrop.Controls.Add(stage);

        var card = new LoginCardSurface { Dock = DockStyle.Fill, Margin = new Padding(0) };
        stage.Controls.Add(card, 1, 1);

        _cardInner = new Panel { BackColor = Color.White, RightToLeft = RightToLeft.Yes };
        card.Controls.Add(_cardInner);
        card.Resize += (_, _) => LayoutCardInner();
        LayoutCardInner();

        _stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 15,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(2, 2, 2, 2)
        };
        _stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // Compact vertical rhythm — no large empty stretch between button and hint.
        // brand, gap, welcome, subtitle, gap, userLbl, user, gap, passLbl, pass, gap, error, gap, button, gap, hint
        float[] heights = [76, 8, 48, 64, 6, 32, 52, 6, 32, 52, 6, 0, 6, 52, 8, 76];
        _stack.RowCount = 16;
        for (var i = 0; i < heights.Length; i++)
            _stack.RowStyles.Add(new RowStyle(SizeType.Absolute, heights[i]));

        // Compact brand cluster on the physical right: [name + subtitle][mark]
        var brandRow = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var brandCluster = new Panel
        {
            Dock = DockStyle.Right,
            Width = 280,
            BackColor = Color.White
        };
        var markHost = new Panel { Dock = DockStyle.Right, Width = 50, BackColor = Color.White };
        markHost.Controls.Add(new PharmacyMark { Size = new Size(42, 42), Location = new Point(4, 7) });
        var brandText = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(4, 2, 10, 2) };
        var lblPharmacy = new Label
        {
            Text = pharmacyName,
            Font = AppTheme.FontHeading(14f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            TextAlign = ContentAlignment.BottomRight
        };
        lblPharmacy.Height = lblPharmacy.Font.Height + 6;
        var lblApp = new Label
        {
            Text = "نظام إدارة الصيدلية",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            TextAlign = ContentAlignment.TopRight
        };
        lblApp.Height = lblApp.Font.Height + 4;
        // Top-docked: add app line first, then pharmacy name last so name sits above.
        brandText.Controls.Add(lblApp);
        brandText.Controls.Add(lblPharmacy);
        brandCluster.Controls.Add(brandText);
        brandCluster.Controls.Add(markHost);
        brandRow.Controls.Add(brandCluster);
        _stack.RowStyles[0].Height = lblPharmacy.Height + lblApp.Height + 8;
        _stack.Controls.Add(brandRow, 0, 0);
        _stack.Controls.Add(Spacer(), 0, 1);

        _stack.Controls.Add(new Label
        {
            Text = "مرحباً بعودتك",
            Font = AppTheme.FontHeading(16f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true
        }, 0, 2);

        _stack.Controls.Add(new Label
        {
            Text = "سجّل الدخول للمتابعة إلى نظام إدارة الصيدلية.",
            Font = AppTheme.FontRegular(11f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopRight
        }, 0, 3);

        _stack.Controls.Add(Spacer(), 0, 4);
        _stack.Controls.Add(FieldLabel("اسم المستخدم"), 0, 5);

        _usernameField = new LoginFieldShell("\uE77B") { Dock = DockStyle.Fill };
        _stack.Controls.Add(_usernameField, 0, 6);
        _stack.Controls.Add(Spacer(), 0, 7);
        _stack.Controls.Add(FieldLabel("كلمة المرور"), 0, 8);

        _passwordField = new LoginFieldShell("\uE72E", password: true, actionGlyph: "\uE7B3") { Dock = DockStyle.Fill };
        _passwordField.ActionClick += (_, _) => TogglePassword();
        _stack.Controls.Add(_passwordField, 0, 9);
        _stack.RowStyles[6].Height = _usernameField.Height + 4;
        _stack.RowStyles[9].Height = _passwordField.Height + 4;
        _stack.Controls.Add(Spacer(), 0, 10);

        _errorHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Visible = false
        };
        _errorHost.Paint += (_, e) =>
        {
            if (!_errorHost.Visible || _errorHost.Width < 8 || _errorHost.Height < 8) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, _errorHost.Width - 1, _errorHost.Height - 1);
            using var path = SidebarNavItem.Rounded(rect, 8);
            using var fill = new SolidBrush(AppTheme.PrimaryLight);
            using var border = new Pen(AppTheme.Primary);
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(border, path);
        };
        _lblError = new Label
        {
            Dock = DockStyle.Fill,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.SidebarBg,
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = AppTheme.PrimaryLight,
            Padding = new Padding(10, 0, 10, 0)
        };
        _errorHost.Controls.Add(_lblError);
        _stack.Controls.Add(_errorHost, 0, 11);
        _stack.Controls.Add(Spacer(), 0, 12);

        _btnLogin = new KryptonButton
        {
            Text = "تسجيل الدخول",
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        AppTheme.StylePrimaryButton(_btnLogin, 11f);
        _btnLogin.StateCommon.Border.Rounding = 10;
        _btnLogin.Click += (_, _) => AttemptLogin();
        _stack.Controls.Add(_btnLogin, 0, 13);
        _stack.Controls.Add(Spacer(), 0, 14);

        var hint = new LoginHintStrip
        {
            Dock = DockStyle.Fill,
            Message = _services.CurrentSettings.FirstRunCompleted
                ? "البيانات محفوظة محلياً على هذا الجهاز\nيعمل دون إنترنت"
                : "الدخول الأول: admin / 1234\nالبيانات تُحفظ محلياً على هذا الجهاز"
        };
        _stack.Controls.Add(hint, 0, 15);

        _cardInner.Controls.Add(_stack);
        AppTheme.PolishText(this);
        AcceptButton = _btnLogin;
        Shown += (_, _) => _usernameField.Input.Focus();
    }

    private void LayoutCardInner()
    {
        if (_cardInner.Parent is not Control parent) return;
        _cardInner.Bounds = new Rectangle(
            30,
            28,
            Math.Max(0, parent.Width - 58),
            Math.Max(0, parent.Height - 52));
    }

    private static Panel Spacer() => new() { Dock = DockStyle.Fill, BackColor = Color.White };

    private static Label FieldLabel(string text) => new()
    {
        Text = text,
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextPrimary,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.BottomRight
    };

    private void TogglePassword()
    {
        _passwordVisible = !_passwordVisible;
        _passwordField.Input.UseSystemPasswordChar = !_passwordVisible;
        _passwordField.SetActionGlyph(_passwordVisible ? "\uE7B5" : "\uE7B3");
        _passwordField.Input.Focus();
    }

    private void ShowError(string message)
    {
        _lblError.Text = message;
        _errorHost.Visible = true;
        _stack.RowStyles[11].Height = 42;
        _errorHost.Invalidate();
    }

    private void AttemptLogin()
    {
        _errorHost.Visible = false;
        _lblError.Text = string.Empty;
        _stack.RowStyles[11].Height = 0;

        if (string.IsNullOrWhiteSpace(_usernameField.Input.Text))
        {
            ShowError("يرجى إدخال اسم المستخدم.");
            _usernameField.Input.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(_passwordField.Input.Text))
        {
            ShowError("يرجى إدخال كلمة المرور.");
            _passwordField.Input.Focus();
            return;
        }

        var user = _services.Users.Authenticate(_usernameField.Input.Text, _passwordField.Input.Text);
        if (user is null)
        {
            ShowError("اسم المستخدم أو كلمة المرور غير صحيحة.");
            _passwordField.Input.SelectAll();
            _passwordField.Input.Focus();
            return;
        }

        AuthenticatedUser = user;
        DialogResult = DialogResult.OK;
        Close();
    }
}
