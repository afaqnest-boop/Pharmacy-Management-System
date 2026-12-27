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
        Size = new Size(760, 960);
        MinimumSize = new Size(720, 900);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this);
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
            RightToLeft = RightToLeft.No
        };
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 520));
        stage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        stage.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        stage.RowStyles.Add(new RowStyle(SizeType.Absolute, 780));
        stage.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        backdrop.Controls.Add(stage);

        var card = new LoginCardSurface { Dock = DockStyle.Fill, Margin = new Padding(0) };
        stage.Controls.Add(card, 1, 1);

        _cardInner = new Panel { BackColor = Color.White, RightToLeft = RightToLeft.No };
        card.Controls.Add(_cardInner);
        card.Resize += (_, _) => LayoutCardInner();
        LayoutCardInner();

        _stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 16,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(12, 10, 12, 16),
            AutoScroll = true
        };
        _stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var nameFont = AppTheme.FontHeading(14f);
        var subFont = AppTheme.FontRegular(10.5f);
        var welcomeFont = AppTheme.FontHeading(16f);
        var bodyFont = AppTheme.FontRegular(11f);
        var captionFont = AppTheme.FontBold(10.5f);

        var nameH = MeasureLine(nameFont) + 6;
        var subH = MeasureLine(subFont) + 4;
        var welcomeH = MeasureLine(welcomeFont) + 10;
        var subtitleH = MeasureMultiline("سجّل الدخول للمتابعة إلى نظام إدارة الصيدلية.", bodyFont, 420) + 8;
        var captionH = Math.Max(AppTheme.CaptionHeight(10.5f), MeasureLine(captionFont) + 8);
        var fieldH = Math.Max(56, AppTheme.InputHeight(11f) + 4) + 8; // control + Margin
        const int btnH = 52;
        const int gap = 12;
        const int hintH = 96;

        float[] heights =
        [
            nameH + subH + 10, // brand
            gap,
            welcomeH,
            subtitleH,
            gap,
            captionH,
            fieldH,
            gap,
            captionH,
            fieldH,
            gap,
            0, // error (shown on demand)
            gap,
            btnH,
            gap,
            hintH
        ];
        for (var i = 0; i < heights.Length; i++)
            _stack.RowStyles.Add(new RowStyle(SizeType.Absolute, heights[i]));

        // Brand: [name + subtitle][mark] flush to the physical right.
        var brandRow = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, RightToLeft = RightToLeft.No };
        var brandCluster = new Panel
        {
            Dock = DockStyle.Right,
            Width = 300,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var markHost = new Panel { Dock = DockStyle.Right, Width = 52, BackColor = Color.White };
        markHost.Controls.Add(new PharmacyMark { Size = new Size(42, 42), Location = new Point(5, Math.Max(0, (nameH + subH - 42) / 2)) });
        var brandText = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(4, 2, 10, 2),
            RightToLeft = RightToLeft.No
        };
        var lblPharmacy = MakeLabel("\u200F" + pharmacyName, nameFont, AppTheme.TextPrimary, ContentAlignment.MiddleRight, nameH);
        var lblApp = MakeLabel("\u200Fنظام إدارة الصيدلية", subFont, AppTheme.TextMuted, ContentAlignment.MiddleRight, subH);
        brandText.Controls.Add(lblApp);
        brandText.Controls.Add(lblPharmacy);
        brandCluster.Controls.Add(brandText);
        brandCluster.Controls.Add(markHost);
        brandRow.Controls.Add(brandCluster);
        _stack.Controls.Add(brandRow, 0, 0);
        _stack.Controls.Add(Spacer(), 0, 1);

        _stack.Controls.Add(
            MakeLabel("\u200Fمرحباً بعودتك", welcomeFont, AppTheme.TextPrimary, ContentAlignment.MiddleRight, welcomeH),
            0, 2);
        _stack.Controls.Add(
            MakeLabel(
                "\u200Fسجّل الدخول للمتابعة إلى نظام إدارة الصيدلية.",
                bodyFont,
                AppTheme.TextMuted,
                ContentAlignment.TopRight,
                subtitleH),
            0, 3);

        _stack.Controls.Add(Spacer(), 0, 4);
        _stack.Controls.Add(FieldLabel("اسم المستخدم"), 0, 5);

        _usernameField = new LoginFieldShell("\uE77B") { Dock = DockStyle.Fill };
        _stack.Controls.Add(_usernameField, 0, 6);
        _stack.Controls.Add(Spacer(), 0, 7);
        _stack.Controls.Add(FieldLabel("كلمة المرور"), 0, 8);

        _passwordField = new LoginFieldShell("\uE72E", password: true, actionGlyph: "\uE7B3") { Dock = DockStyle.Fill };
        _passwordField.ActionClick += (_, _) => TogglePassword();
        _stack.Controls.Add(_passwordField, 0, 9);
        _stack.RowStyles[6].Height = _usernameField.Height + _usernameField.Margin.Vertical + 4;
        _stack.RowStyles[9].Height = _passwordField.Height + _passwordField.Margin.Vertical + 4;
        _stack.Controls.Add(Spacer(), 0, 10);

        _errorHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Visible = false,
            RightToLeft = RightToLeft.No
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
        _lblError = MakeLabel("", AppTheme.FontRegular(10.5f), AppTheme.SidebarBg, ContentAlignment.MiddleRight, 40);
        _lblError.Dock = DockStyle.Fill;
        _lblError.BackColor = AppTheme.PrimaryLight;
        _lblError.Padding = new Padding(12, 4, 12, 4);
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
        PolishLoginButton(_btnLogin, btnH);
        _btnLogin.Click += (_, _) => AttemptLogin();
        _stack.Controls.Add(_btnLogin, 0, 13);
        _stack.Controls.Add(Spacer(), 0, 14);

        var hintMessage = _services.CurrentSettings.FirstRunCompleted
            ? "البيانات محفوظة محلياً على هذا الجهاز\nيعمل دون إنترنت"
            : "الدخول الأول: admin / 1234\nالبيانات تُحفظ محلياً على هذا الجهاز";
        var hint = new LoginHintStrip
        {
            Dock = DockStyle.Fill,
            Message = hintMessage
        };
        _stack.RowStyles[15].Height = Math.Max(hintH, MeasureMultiline(hintMessage, AppTheme.FontRegular(10.5f), 400) + 44);
        _stack.Controls.Add(hint, 0, 15);

        _cardInner.Controls.Add(_stack);
        AppTheme.PolishText(this);
        AcceptButton = _btnLogin;
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this);
            PolishLoginButton(_btnLogin, btnH);
            _usernameField.Input.Focus();
        };
    }

    private void LayoutCardInner()
    {
        if (_cardInner.Parent is not Control parent) return;
        _cardInner.Bounds = new Rectangle(
            36,
            34,
            Math.Max(0, parent.Width - 70),
            Math.Max(0, parent.Height - 68));
    }

    private static Panel Spacer() => new() { Dock = DockStyle.Fill, BackColor = Color.White };

    private static Label FieldLabel(string text)
    {
        var lbl = MakeLabel(
            "\u200F" + text,
            AppTheme.FontBold(10.5f),
            AppTheme.TextPrimary,
            ContentAlignment.BottomRight,
            0);
        lbl.Dock = DockStyle.Fill;
        return lbl;
    }

    private static Label MakeLabel(string text, Font font, Color color, ContentAlignment align, int height)
    {
        var lbl = new Label
        {
            Text = text,
            Font = font,
            ForeColor = color,
            AutoSize = false,
            AutoEllipsis = false,
            RightToLeft = RightToLeft.No,
            TextAlign = align,
            BackColor = Color.White,
            Padding = new Padding(2, 0, 2, 0),
            Dock = DockStyle.Fill
        };
        if (height > 0)
            lbl.Height = height;
        return lbl;
    }

    private static int MeasureLine(Font font) =>
        TextRenderer.MeasureText(
            "أبجد 2026",
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height;

    private static int MeasureMultiline(string text, Font font, int maxWidth)
    {
        var size = TextRenderer.MeasureText(
            text,
            font,
            new Size(maxWidth, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
        return Math.Max(font.Height + 8, size.Height);
    }

    private static void PolishLoginButton(KryptonButton btn, int height)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(11f);
        var textW = TextRenderer.MeasureText(
            btn.Text,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        var pad = new Padding(20, 8, 20, 8);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content,
                     btn.OverrideDefault.Content,
                     btn.OverrideFocus.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Character;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }

        btn.StateCommon.Border.Rounding = 10;
        btn.MinimumSize = new Size(Math.Max(160, textW + pad.Horizontal + 12), height);
        btn.Height = height;
    }

    private void TogglePassword()
    {
        _passwordVisible = !_passwordVisible;
        _passwordField.Input.UseSystemPasswordChar = false;
        _passwordField.Input.PasswordChar = _passwordVisible ? '\0' : '\u2022';
        _passwordField.SetActionGlyph(_passwordVisible ? "\uE7B5" : "\uE7B3");
        _passwordField.Input.Focus();
    }

    private void ShowError(string message)
    {
        _lblError.Text = "\u200F" + message;
        _errorHost.Visible = true;
        _stack.RowStyles[11].Height = Math.Max(44, MeasureLine(AppTheme.FontRegular(10.5f)) + 18);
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
            _services.UserActivity.LogFailedLogin(_usernameField.Input.Text);
            ShowError("اسم المستخدم أو كلمة المرور غير صحيحة.");
            _passwordField.Input.SelectAll();
            _passwordField.Input.Focus();
            return;
        }

        AuthenticatedUser = user;
        _services.UserActivity.Log(user.Id, UserActivityActions.Login, $"دخول ناجح للمستخدم «{user.Username}»");
        DialogResult = DialogResult.OK;
        Close();
    }
}
