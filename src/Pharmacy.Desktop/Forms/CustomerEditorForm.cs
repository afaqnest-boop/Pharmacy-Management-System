using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CustomerEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Customer? _existing;
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblName = new();
    private readonly Label _lblPhone = new();
    private readonly Label _lblAddress = new();
    private readonly Label _lblNotes = new();
    private readonly KryptonTextBox _txtName = new();
    private readonly KryptonTextBox _txtPhone = new();
    private readonly KryptonTextBox _txtAddress = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly Label _lblOpeningDebt = new();
    private readonly KryptonNumericUpDown _numOpeningDebt = new();
    private readonly Label _lblCreditLimit = new();
    private readonly KryptonNumericUpDown _numCreditLimit = new();
    private readonly KryptonButton _btnSave = new() { Text = "حفظ" };
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();

    public Customer? SavedCustomer { get; private set; }
    public bool OpeningDebtVisible => _lblOpeningDebt.Visible && _numOpeningDebt.Visible;
    public long OpeningDebtMinor => Money.FromDecimal(_numOpeningDebt.Value);
    public bool CreditLimitVisible => _lblCreditLimit.Visible && _numCreditLimit.Visible;
    public long CreditLimitMinor => Money.FromDecimal(_numCreditLimit.Value);
    public string SubtitleForTests => _lblSubtitle.Text.Trim('\u200F');

    public void FillForTests(string name, decimal openingDebt)
    {
        _txtName.Text = name;
        if (_numOpeningDebt.Enabled)
            _numOpeningDebt.Value = openingDebt;
    }

    public void SetCreditLimitForTests(decimal limit) => _numCreditLimit.Value = limit;

    public void SaveForTests() => Save();

    public CustomerEditorForm(AppServices services, Customer? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة عميل جديد" : "تعديل العميل";
        Size = new Size(520, 800);
        MinimumSize = new Size(500, 700);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 18, 28, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.AutoScroll = true;

        StyleFieldLabel(
            _lblSubtitle,
            existing is null
                ? "\u200Fأدخل بيانات العميل · الرمز: يُولَّد تلقائياً عند الحفظ"
                : $"\u200Fتعديل: {existing.Name} · الرمز: {existing.Code}",
            muted: true);
        StyleFieldLabel(_lblName, "\u200Fاسم العميل\u200E *");
        StyleFieldLabel(_lblPhone, "\u200Fرقم الهاتف — اختياري");
        StyleFieldLabel(_lblAddress, "\u200Fالعنوان — اختياري");
        StyleFieldLabel(_lblNotes, "\u200Fملاحظات — اختياري");
        StyleFieldLabel(_lblOpeningDebt, $"\u200Fالدين الافتتاحي ({_services.CurrentSettings.CurrencySymbol}) — اختياري");
        StyleFieldLabel(_lblCreditLimit, $"\u200Fحد الائتمان ({_services.CurrentSettings.CurrencySymbol}) — اختياري، 0 = بلا حد");
        _txtName.AccessibleName = "اسم العميل (إلزامي)";
        _txtName.CueHint.CueHintText = "إلزامي";
        _numOpeningDebt.AccessibleName = "الدين الافتتاحي";
        _numCreditLimit.AccessibleName = "حد الائتمان";
        _numCreditLimit.AccessibleDescription = "صفر يعني بلا حد. يُفحص عند البيع الآجل أو الجزئي.";

        AppTheme.StyleTextBox(_txtName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        AppTheme.StyleTextBox(_txtNotes);
        foreach (var txt in new[] { _txtName, _txtPhone, _txtAddress, _txtNotes })
        {
            txt.RightToLeft = RightToLeft.Yes;
            AppTheme.ProtectInputBorders(txt);
        }

        _numOpeningDebt.DecimalPlaces = 2;
        _numOpeningDebt.Minimum = 0;
        _numOpeningDebt.Maximum = 1_000_000_000m;
        _numOpeningDebt.Value = 0;
        AppTheme.StyleNumeric(_numOpeningDebt);

        _numCreditLimit.DecimalPlaces = 2;
        _numCreditLimit.Minimum = 0;
        _numCreditLimit.Maximum = 1_000_000_000m;
        _numCreditLimit.Value = existing is null ? 0 : Money.ToDecimal(existing.CreditLimitMinor);
        AppTheme.StyleNumeric(_numCreditLimit);

        if (existing is not null)
        {
            _txtName.Text = existing.Name;
            _txtPhone.Text = existing.Phone ?? "";
            _txtAddress.Text = existing.Address ?? "";
            _txtNotes.Text = existing.Notes ?? "";
            var opening = _services.CustomerAccounts.GetAccount(existing.Id).OpeningDebt;
            if (opening is not null)
            {
                _numOpeningDebt.Value = Money.ToDecimal(opening.AmountMinor);
                _numOpeningDebt.Enabled = false;
            }
        }

        _body.Controls.Add(_lblSubtitle);
        _body.Controls.Add(_lblName);
        _body.Controls.Add(_txtName);
        _body.Controls.Add(_lblPhone);
        _body.Controls.Add(_txtPhone);
        _body.Controls.Add(_lblAddress);
        _body.Controls.Add(_txtAddress);
        _body.Controls.Add(_lblNotes);
        _body.Controls.Add(_txtNotes);
        _body.Controls.Add(_lblOpeningDebt);
        _body.Controls.Add(_numOpeningDebt);
        _body.Controls.Add(_lblCreditLimit);
        _body.Controls.Add(_numCreditLimit);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StylePrimaryButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 128);
        PolishDialogButton(_btnCancel, btnH, 120);
        _btnSave.Click += (_, _) => Save();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnSave);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 128);
            PolishDialogButton(_btnCancel, btnH, 120);
            LayoutBody();
            LayoutFooter(btnH);
        };
    }

    private static void StyleFieldLabel(Label lbl, string text, bool muted = false)
    {
        lbl.Text = text;
        lbl.Font = muted ? AppTheme.FontRegular(10.5f) : AppTheme.FontBold(10.5f);
        lbl.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 4, 4, 4);
        lbl.BackColor = Color.White;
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
        var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
        const int gapLabelField = 8;
        const int gapFields = 16;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        foreach (Control c in new Control[]
                 {
                     _lblSubtitle, _lblName, _txtName, _lblPhone, _txtPhone,
                     _lblAddress, _txtAddress, _lblNotes, _txtNotes,
                     _lblOpeningDebt, _numOpeningDebt, _lblCreditLimit, _numCreditLimit
                 })
        {
            c.Visible = true;
            c.BringToFront();
        }

        _lblSubtitle.SetBounds(x, y, w, labelH);
        y += labelH + 12;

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
        Place(_lblNotes, _txtNotes);
        Place(_lblOpeningDebt, _numOpeningDebt);
        Place(_lblCreditLimit, _numCreditLimit);

        _body.AutoScrollMinSize = new Size(0, y + pad.Bottom);
    }

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(128, _btnSave.Width), btnH);
        _btnCancel.Size = new Size(Math.Max(120, _btnCancel.Width), btnH);
        _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
        _btnCancel.Location = new Point(_btnSave.Left - gap - _btnCancel.Width, _footer.Padding.Top);
    }

    private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var pad = new Padding(20, 8, 20, 8);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 16);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content,
                     btn.StateDisabled.Content,
                     btn.OverrideDefault.Content,
                     btn.OverrideFocus.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    private void Save()
    {
        try
        {
            var cust = _existing ?? new Customer();
            cust.Name = _txtName.Text.Trim();
            cust.Phone = string.IsNullOrWhiteSpace(_txtPhone.Text) ? null : _txtPhone.Text.Trim();
            cust.Address = string.IsNullOrWhiteSpace(_txtAddress.Text) ? null : _txtAddress.Text.Trim();
            cust.Notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim();
            cust.OpeningDebtMinor = Money.FromDecimal(_numOpeningDebt.Value);
            cust.CreditLimitMinor = Money.FromDecimal(_numCreditLimit.Value);
            cust.ClientRequestId = _clientRequestId;
            SavedCustomer = _services.CustomerAccounts.RegisterOrUpdate(cust, _services.RequireUserId());
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ العميل");
        }
    }
}
