using Krypton.Toolkit;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Single optional welcome card on first launch so the client can set their pharmacy name & currency
/// for receipts in 10 seconds (or skip immediately for zero-config operation).
/// </summary>
public sealed class FirstRunWelcomeForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtName;
    private readonly KryptonTextBox _txtPhone;
    private readonly KryptonTextBox _txtAddress;
    private readonly KryptonTextBox _txtCurrency;

    public FirstRunWelcomeForm(AppServices services)
    {
        _services = services;
        var s = _services.CurrentSettings;

        Text = "مرحباً بك - الإعداد السريع للصيدلية";
        Size = new Size(490, 470);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AppTheme.ConfigureRtlForm(this);

        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 92,
            BackColor = AppTheme.Primary,
            Padding = new Padding(20)
        };
        header.Controls.Add(new Label
        {
            Text = "النظام جاهز للعمل فوراً! أدخل بيانات صيدليتك لتظهر على الفواتير (يمكنك التعديل لاحقاً)",
            Font = AppTheme.FontRegular(9.5f),
            ForeColor = Color.White,
            Dock = DockStyle.Bottom,
            Height = 28,
            TextAlign = ContentAlignment.MiddleRight
        });
        header.Controls.Add(new Label
        {
            Text = "إعداد سريع لمرة واحدة",
            Font = AppTheme.FontHeading(15f),
            ForeColor = Color.White,
            Dock = DockStyle.Top,
            Height = 36,
            TextAlign = ContentAlignment.MiddleRight
        });

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(28, 18, 28, 18)
        };

        _txtName = AddField(body, "اسم الصيدلية", s.PharmacyName);
        _txtPhone = AddField(body, "رقم الهاتف (اختياري)", s.Phone);
        _txtAddress = AddField(body, "العنوان (اختياري)", s.Address);
        _txtCurrency = AddField(body, "رمز العملة", s.CurrencySymbol);

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(28, 10, 28, 12)
        };

        var btnSave = new KryptonButton { Text = "حفظ والبدء الآن", Dock = DockStyle.Right, Width = 170 };
        AppTheme.StylePrimaryButton(btnSave, 10.5f);
        btnSave.Click += (_, _) => SaveAndClose();

        var btnSkip = new KryptonButton { Text = "تخطي الآن", Dock = DockStyle.Left, Width = 120 };
        AppTheme.StyleSecondaryButton(btnSkip, 10f);
        btnSkip.Click += (_, _) => SkipAndClose();

        footer.Controls.Add(btnSkip);
        footer.Controls.Add(btnSave);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        host.Controls.Add(header);

        AppTheme.PolishText(this);
        AcceptButton = btnSave;
    }

    private static KryptonTextBox AddField(Panel parent, string label, string value)
    {
        var wrap = new Panel { Dock = DockStyle.Top, Height = 68, Padding = new Padding(0, 0, 0, 8) };
        var lbl = new Label
        {
            Text = label,
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleRight
        };
        var txt = new KryptonTextBox { Dock = DockStyle.Top, Height = 34, Text = value };
        AppTheme.StyleTextBox(txt, 10f);
        wrap.Controls.Add(txt);
        wrap.Controls.Add(lbl);
        parent.Controls.Add(wrap);
        wrap.BringToFront();
        return txt;
    }

    private void SaveAndClose()
    {
        var s = _services.Settings.GetSettings();
        if (!string.IsNullOrWhiteSpace(_txtName.Text))
            s.PharmacyName = _txtName.Text.Trim();
        s.Phone = _txtPhone.Text.Trim();
        s.Address = _txtAddress.Text.Trim();
        if (!string.IsNullOrWhiteSpace(_txtCurrency.Text))
            s.CurrencySymbol = _txtCurrency.Text.Trim();
        s.FirstRunCompleted = true;

        _services.Settings.SaveSettings(s);
        _services.RefreshSettings();
        _services.SyncCoordinator.NotifyLocalChange();
        DialogResult = DialogResult.OK;
        Close();
    }

    private void SkipAndClose()
    {
        var s = _services.Settings.GetSettings();
        s.FirstRunCompleted = true;
        _services.Settings.SaveSettings(s, enqueueSync: false);
        _services.RefreshSettings();
        DialogResult = DialogResult.Cancel;
        Close();
    }
}
