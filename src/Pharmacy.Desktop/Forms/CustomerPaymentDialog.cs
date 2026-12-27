using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CustomerPaymentDialog : KryptonForm
{
    private readonly AppServices _services;
    private readonly Customer _customer;
    private readonly Sale? _sale;
    private readonly CustomerOpeningDebt? _openingDebt;
    private readonly Label _lblSummary = new();
    private readonly Label _lblAmount = new();
    private readonly Label _lblMethod = new();
    private readonly Label _lblAccount = new();
    private readonly Label _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
    private readonly Label _lblNotes = new();
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly Label _lblRate = new();
    private readonly Label _lblForeign = new();
    private ForeignTender _tender = null!;
    private long _due;
    private readonly KryptonComboBox _cmbMethod = new();
    private readonly KryptonComboBox _cmbAccount = new();
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly KryptonTextBox _txtNotes = new();
    private readonly KryptonButton _btnSave = new() { Text = "تأكيد الدفعة" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");

    /// <summary>Amount the dialog offers to collect. This is collectible debt, not the original unpaid total.</summary>
    public long SuggestedAmountMinor => AppliedMinor;

    /// <summary>Debt cleared in the base currency. Foreign money above the debt comes back as change.</summary>
    private long AppliedMinor => Math.Min(_due, _tender.ValueOf(Money.FromDecimal(_numAmount.Value), _due));

    public void SetAmountForTests(decimal amount) => _numAmount.Value = amount;

    public string? FinancialAccountId => PaymentAccountUi.SelectedId(_cmbAccount, _accounts);

    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();

    public void SetMethodForTests(string method)
    {
        _cmbMethod.SelectedIndex = method switch
        {
            PaymentMethods.Card => 1,
            PaymentMethods.BankTransfer => 2,
            PaymentMethods.Other => 3,
            _ => 0
        };
    }

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }

    public void SaveForTests() => Save();

    public CustomerPaymentDialog(AppServices services, Customer customer, Sale sale)
    {
        _services = services;
        _customer = customer;
        _sale = sale;
        Build(services, sale.CollectibleRemainingMinor, $"المتبقي على الفاتورة {sale.InvoiceNumber}");
    }

    public CustomerPaymentDialog(AppServices services, Customer customer, CustomerOpeningDebt openingDebt)
    {
        _services = services;
        _customer = customer;
        _openingDebt = openingDebt;
        Build(services, openingDebt.RemainingMinor, "المتبقي من الدين الافتتاحي");
    }

    private void Build(AppServices services, long due, string dueCaption)
    {
        Text = "تسجيل دفعة من العميل";
        Size = new Size(480, 600);
        MinimumSize = new Size(460, 540);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var cur = services.CurrentSettings.CurrencySymbol;
        _due = Math.Max(0, due);
        _tender = new ForeignTender(services);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 16, 28, 12);
        _body.RightToLeft = RightToLeft.No;

        _lblSummary.Text =
            $"\u200Fالعميل: {HumanIdRules.FormatNameWithCode(_customer.Name, _customer.Code)}\n{dueCaption}: {Money.Format(due, cur)}";
        _lblSummary.Font = AppTheme.FontBold(10f);
        _lblSummary.ForeColor = AppTheme.TextPrimary;
        _lblSummary.AutoSize = false;
        _lblSummary.AutoEllipsis = false;
        _lblSummary.RightToLeft = RightToLeft.No;
        _lblSummary.TextAlign = ContentAlignment.TopRight;
        _lblSummary.Padding = new Padding(4, 4, 4, 4);
        _lblSummary.BackColor = Color.White;

        StyleFieldLabel(_lblAmount, $"\u200Fمبلغ الدفعة ({cur})");
        StyleFieldLabel(_lblRate, "");
        StyleFieldLabel(_lblForeign, "");
        _lblForeign.ForeColor = AppTheme.PrimaryDark;
        _lblRate.Visible = _lblForeign.Visible = _tender.Rate.Visible = false;
        StyleFieldLabel(_lblMethod, "\u200Fطريقة الدفع");
        StyleFieldLabel(_lblAccount, "\u200Fالحساب المالي");
        StyleFieldLabel(_lblNotes, "\u200Fمرجع / ملاحظات — اختياري");

        _numAmount.DecimalPlaces = 2;
        if (due <= 0)
        {
            _numAmount.Minimum = 0;
            _numAmount.Maximum = 0;
            _numAmount.Value = 0;
        }
        else
        {
            var payable = Money.ToDecimal(due);
            _numAmount.Maximum = payable;
            _numAmount.Minimum = 0.01m;
            _numAmount.Value = payable;
        }
        AppTheme.StyleNumeric(_numAmount, 12f);

        _cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        StyleArabicCombo(_cmbMethod);
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshAccounts();

        _cmbAccount.DropDownStyle = ComboBoxStyle.DropDownList;
        AppTheme.StyleCombo(_cmbAccount);
        StyleArabicCombo(_cmbAccount);
        _cmbAccount.SelectedIndexChanged += (_, _) => ApplyAccountCurrency();
        _numAmount.ValueChanged += (_, _) => DescribeForeign();
        _tender.Rate.ValueChanged += (_, _) =>
        {
            if (_numAmount.Value <= 0.01m)
                ExchangeUi.Set(_numAmount, Money.ToDecimal(_tender.AmountFor(_due)));
            DescribeForeign();
        };

        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtNotes);

        _body.Controls.Add(_lblSummary);
        _body.Controls.Add(_lblAmount);
        _body.Controls.Add(_numAmount);
        _body.Controls.Add(_lblRate);
        _body.Controls.Add(_tender.Rate);
        _body.Controls.Add(_lblForeign);
        _body.Controls.Add(_lblMethod);
        _body.Controls.Add(_cmbMethod);
        _body.Controls.Add(_lblAccount);
        _body.Controls.Add(_cmbAccount);
        _body.Controls.Add(_lblAccountIssue);
        _body.Controls.Add(_lblNotes);
        _body.Controls.Add(_txtNotes);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StyleSuccessButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 140);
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
            PolishDialogButton(_btnSave, btnH, 140);
            PolishDialogButton(_btnCancel, btnH, 120);
            LayoutBody();
            LayoutFooter(btnH);
            RefreshAccounts();
        };
        RefreshAccounts();
    }

    private static void StyleFieldLabel(Label lbl, string text)
    {
        lbl.Text = text;
        lbl.Font = AppTheme.FontBold(10.5f);
        lbl.ForeColor = AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 4, 4, 4);
        lbl.BackColor = Color.White;
    }

    private static void StyleArabicCombo(KryptonComboBox combo)
    {
        combo.RightToLeft = RightToLeft.No;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateCommon.ComboBox.Content.Padding = new Padding(12, 6, 36, 6);
        combo.StateNormal.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateActive.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Far;
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var w = Math.Max(40, _body.ClientSize.Width - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
        const int gapLabelField = 8;
        const int gapFields = 14;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        _lblSummary.SetBounds(x, y, w, 56);
        y += 56 + 12;

        void Place(Label label, Control field)
        {
            label.SetBounds(x, y, w, labelH);
            y += labelH + gapLabelField;
            field.SetBounds(x, y, w, inputH);
            y += inputH + gapFields;
        }

        Place(_lblMethod, _cmbMethod);
        Place(_lblAccount, _cmbAccount);
        if (_lblAccountIssue.Visible)
        {
            _lblAccountIssue.SetBounds(x, y, w, 28);
            y += 32;
        }
        if (_tender.Active)
            Place(_lblRate, _tender.Rate);
        Place(_lblAmount, _numAmount);
        if (_tender.Active)
        {
            _lblForeign.SetBounds(x, y - 8, w, 58);
            y += 58;
        }
        Place(_lblNotes, _txtNotes);
    }

    /// <summary>A foreign account asks for the rate and takes the amount in its own currency.</summary>
    private void ApplyAccountCurrency()
    {
        if (_due <= 0 || !_tender.Bind(PaymentAccountUi.Selected(_cmbAccount, _accounts)))
            return;
        var active = _tender.Active;
        _lblRate.Visible = _lblForeign.Visible = _tender.Rate.Visible = active;
        _lblRate.Text = _tender.RateCaption;
        _lblAmount.Text = _tender.AmountCaption(active ? "المبلغ المستلم" : "مبلغ الدفعة");
        _numAmount.Maximum = active ? 9_999_999_999m : Money.ToDecimal(_due);
        ExchangeUi.Set(_numAmount, Money.ToDecimal(_tender.AmountFor(_due)));
        Height += active ? ForeignRowsHeight : -ForeignRowsHeight;
        DescribeForeign();
        LayoutBody();
    }

    private const int ForeignRowsHeight = 160;

    private void DescribeForeign() => _lblForeign.Text = _tender.Describe(Money.FromDecimal(_numAmount.Value), _due);

    private void RefreshAccounts()
    {
        _accounts.Clear();
        _accounts.AddRange(PaymentAccountUi.Load(_services, MethodCode(), allowForeign: true));
        PaymentAccountUi.Fill(_cmbAccount, _accounts, _lblAccountIssue, enabled: true);
        _btnSave.Enabled = _accounts.Count > 0;
        LayoutBody();
    }

    private string MethodCode() => _cmbMethod.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        _ => PaymentMethods.Cash
    };

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(140, _btnSave.Width), btnH);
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
            var method = MethodCode();
            var accountId = FinancialAccountId;
            if (string.IsNullOrWhiteSpace(accountId))
                throw new InvalidOperationException(FinancialAccountPaymentRules.NoEligibleAccountMessage);

            var notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim();
            if (_tender.Active && _tender.Rate.Value <= 0)
                throw new InvalidOperationException(_tender.RateMissing);
            var amount = AppliedMinor;
            long? foreign = _tender.Active ? Money.FromDecimal(_numAmount.Value) : null;
            if (_openingDebt is not null)
            {
                _services.CustomerAccounts.CollectPaymentForOpeningDebt(
                    _customer.Id,
                    _openingDebt.Id,
                    amount,
                    method,
                    _services.RequireUserId(),
                    notes,
                    _clientRequestId,
                    accountId,
                    foreign,
                    _tender.ExchangeRate);
            }
            else
            {
                _services.CustomerAccounts.CollectPaymentForSale(
                    _customer.Id,
                    _sale!.Id,
                    amount,
                    method,
                    _services.RequireUserId(),
                    notes,
                    _clientRequestId,
                    accountId,
                    foreign,
                    _tender.ExchangeRate);
            }

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تسجيل الدفعة");
        }
    }
}
