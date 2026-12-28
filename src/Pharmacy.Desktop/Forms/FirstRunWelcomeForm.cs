using Pharmacy.Desktop.Controls;
using Pharmacy.Core.Security;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Optional first-launch card — same chrome/layout language as other light dialogs (editors / settings).
/// </summary>
public sealed class FirstRunWelcomeForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblName = new();
    private readonly Label _lblPhone = new();
    private readonly Label _lblAddress = new();
    private readonly Label _lblCurrency = new();
    private readonly KryptonTextBox _txtName = new();
    private readonly KryptonTextBox _txtPhone = new();
    private readonly KryptonTextBox _txtAddress = new();
    private readonly CurrencyPicker _currency;
    private readonly KryptonButton _btnSave = new() { Text = "حفظ والبدء الآن" };
    private readonly KryptonButton _btnSkip = new() { Text = "تخطي الآن" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();

    public FirstRunWelcomeForm(AppServices services)
    {
        _services = services;
        var s = _services.CurrentSettings;
        _currency = new CurrencyPicker(AccessPolicy.IsAdmin(_services.CurrentUser));

        Text = "مرحباً بك - الإعداد السريع للصيدلية";
        Size = PopupStyle.FormSize(520, 800);
        MinimumSize = new Size(500, 600);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 18, 28, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.AutoScroll = true;

        StyleFieldLabel(_lblSubtitle,
            "أدخل بيانات صيدليتك لتظهر على الفواتير (يمكنك التعديل لاحقاً من الإعدادات)",
            muted: true);
        StyleFieldLabel(_lblName, "اسم الصيدلية");
        StyleFieldLabel(_lblPhone, "رقم الهاتف (اختياري)");
        StyleFieldLabel(_lblAddress, "العنوان (اختياري)");
        StyleFieldLabel(_lblCurrency, "العملة");

        AppTheme.StyleTextBox(_txtName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        foreach (var txt in new[] { _txtName, _txtPhone, _txtAddress })
        {
            txt.RightToLeft = RightToLeft.Yes;
            AppTheme.ProtectInputBorders(txt);
        }

        _txtName.Text = string.IsNullOrWhiteSpace(s.PharmacyName) ? "صيدلية الشفاء" : s.PharmacyName;
        _txtPhone.Text = s.Phone ?? "";
        _txtAddress.Text = s.Address ?? "";
        _currency.Load(s.CustomCurrencies, s.CurrencySymbol);
        _txtPhone.CueHint.CueHintText = "07xxxxxxxx";
        _txtAddress.CueHint.CueHintText = "حي…، المدينة";

        _body.Controls.Add(_lblSubtitle);
        _body.Controls.Add(_lblName);
        _body.Controls.Add(_txtName);
        _body.Controls.Add(_lblPhone);
        _body.Controls.Add(_txtPhone);
        _body.Controls.Add(_lblAddress);
        _body.Controls.Add(_txtAddress);
        _body.Controls.Add(_lblCurrency);
        _body.Controls.Add(_currency);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StylePrimaryButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnSkip, 10f);
        PolishDialogButton(_btnSave, btnH, 160);
        PolishDialogButton(_btnSkip, btnH, 120);
        _btnSave.Click += (_, _) => SaveAndClose();
        _btnSkip.Click += (_, _) => SkipAndClose();
        _footer.Controls.Add(_btnSkip);
        _footer.Controls.Add(_btnSave);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _btnSave;
        CancelButton = _btnSkip;

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 160);
            PolishDialogButton(_btnSkip, btnH, 120);
            LayoutBody();
            LayoutFooter(btnH);
        };
    }

    public CurrencyPicker CurrencyForTests => _currency;

    public void SaveForTests() => SaveAndClose();

    private static void StyleFieldLabel(Label lbl, string text, bool muted = false)
    {
        lbl.Text = "\u200F" + text;
        lbl.Font = muted ? AppTheme.FontRegular(10f) : AppTheme.FontBold(10f);
        lbl.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 0, 4, 0);
        lbl.UseCompatibleTextRendering = false;
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var viewW = _body.ClientSize.Width;
        if (_body.VerticalScroll.Visible)
            viewW += SystemInformation.VerticalScrollBarWidth;
        var w = Math.Max(40, viewW - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        var labelH = Math.Max(28, AppTheme.CaptionHeight(10f));
        const int gapLabelField = 8;
        const int gapFields = 16;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        foreach (Control c in new Control[]
                 {
                     _lblSubtitle, _lblName, _txtName, _lblPhone, _txtPhone,
                     _lblAddress, _txtAddress, _lblCurrency, _currency
                 })
        {
            c.Visible = true;
            c.BringToFront();
        }

        var subtitleH = Math.Max(labelH + 8, 40);
        _lblSubtitle.SetBounds(x, y, w, subtitleH);
        y += subtitleH + 12;

        void Place(Label label, Control field)
        {
            label.SetBounds(x, y, w, labelH);
            y += labelH + gapLabelField;
            field.SetBounds(x, y, w, inputH);
            y += inputH + gapFields;
        }

        Place(_lblName, _txtName);
        Place(_lblPhone, _txtPhone);
        Place(_lblAddress, _txtAddress);
        Place(_lblCurrency, _currency);

        _body.AutoScrollMinSize = new Size(0, y + pad.Bottom);
    }

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(160, _btnSave.Width), btnH);
        _btnSkip.Size = new Size(Math.Max(120, _btnSkip.Width), btnH);
        _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
        _btnSkip.Location = new Point(_btnSave.Left - gap - _btnSkip.Width, _footer.Padding.Top);
    }

    private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var pad = new Padding(20, 8, 20, 8);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Character;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    private void SaveAndClose()
    {
        var s = _services.Settings.GetSettings();
        ApplyUsualDefaults(s);

        if (!string.IsNullOrWhiteSpace(_txtName.Text))
            s.PharmacyName = _txtName.Text.Trim();
        s.Phone = _txtPhone.Text.Trim();
        s.Address = _txtAddress.Text.Trim();
        s.CurrencySymbol = _currency.SelectedSymbol;
        s.CustomCurrencies = _currency.CustomCurrencies;
        s.FirstRunCompleted = true;

        _services.Settings.SaveSettings(s, actingUserId: _services.RequireUserId());
        _services.RefreshSettings();
        _services.SyncCoordinator.NotifyLocalChange();
        DialogResult = DialogResult.OK;
        Close();
    }

    private void SkipAndClose()
    {
        var s = _services.Settings.GetSettings();
        ApplyUsualDefaults(s);
        s.FirstRunCompleted = true;
        _services.Settings.SaveSettings(s, enqueueSync: false, actingUserId: _services.RequireUserId());
        _services.RefreshSettings();
        DialogResult = DialogResult.Cancel;
        Close();
    }

    /// <summary>Fill missing profile fields with the same defaults used by settings / seed.</summary>
    private static void ApplyUsualDefaults(PharmacySettings s)
    {
        if (string.IsNullOrWhiteSpace(s.PharmacyName))
            s.PharmacyName = "صيدلية الشفاء";
        if (string.IsNullOrWhiteSpace(s.CurrencySymbol))
            s.CurrencySymbol = Money.DefaultSymbol;
        if (string.IsNullOrWhiteSpace(s.ReceiptFooter))
            s.ReceiptFooter = "نتمنى لكم دوام الصحة والعافية";
        if (string.IsNullOrWhiteSpace(s.PrinterFormat))
            s.PrinterFormat = PrinterFormats.Thermal80mm;
    }
}
