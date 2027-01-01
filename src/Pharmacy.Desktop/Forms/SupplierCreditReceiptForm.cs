using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Records money the supplier hands over from the credit held for the pharmacy.</summary>
public sealed class SupplierCreditReceiptForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Supplier _supplier;
    private readonly KryptonComboBox _cmbCredit = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly KryptonNumericUpDown _numAmount = ExchangeUi.AmountBox();
    private readonly KryptonComboBox _cmbMethod = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly KryptonComboBox _cmbAccount = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly Label _lblIssue = PaymentAccountUi.CreateIssueLabel();
    private readonly ExchangeFields _exchange;
    private readonly KryptonTextBox _txtNotes = new();
    private readonly KryptonButton _btnSave = new() { Text = "تأكيد الاستلام" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly TableLayoutPanel _body;
    private readonly Label _lblAmount;
    private readonly TableLayoutPanel _exchangeRow;
    private readonly Label _lblRate;
    private readonly Label _lblReceived;
    private readonly Panel _footer;
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");

    public SupplierCreditMovement? Saved { get; private set; }

    public SupplierCreditReceiptForm(AppServices services, Supplier supplier)
    {
        _services = services;
        _supplier = supplier;
        var baseSymbol = services.CurrentSettings.CurrencySymbol;

        Text = "استلام رصيد من المورد";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _exchange = new ExchangeFields(baseSymbol, services.FinancialAccounts.LastRate);
        _body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            BackColor = Color.White,
            Padding = new Padding(28, 16, 28, 8),
            RightToLeft = RightToLeft.No
        };
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        foreach (var credit in supplier.Credits)
            _cmbCredit.Items.Add(Money.Format(credit.NativeMinor, credit.CurrencyCode ?? baseSymbol) + "\u200F");
        AppTheme.StyleCombo(_cmbCredit);
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        AppTheme.StyleCombo(_cmbAccount);
        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtNotes);

        AddRow(Caption($"المورد: {HumanIdRules.FormatNameWithCode(supplier.Name, supplier.Code)}\nلك عنده: {SupplierCreditRules.Describe(supplier.Credits, baseSymbol)}"));
        if (supplier.Credits.Count > 1)
            Field("الرصيد", _cmbCredit);
        _lblAmount = Field("المبلغ المستلم", _numAmount);
        Field("طريقة الاستلام", _cmbMethod);
        Field("الحساب الذي يدخله المبلغ", _cmbAccount);
        AddRow(_lblIssue);
        // Side by side, so the window still fits a small screen.
        (_lblRate, _lblReceived) = (Caption(""), Caption(""));
        _exchangeRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            BackColor = Color.White,
            Margin = Padding.Empty,
            RightToLeft = RightToLeft.No,
            Visible = false
        };
        _exchangeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        _exchangeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        _exchangeRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _exchangeRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach (var (label, box, column) in new[] { (_lblRate, _exchange.Rate, 1), (_lblReceived, _exchange.Converted, 0) })
        {
            var gap = column == 1 ? 12 : 0;
            StyleInput(box);
            label.Margin = new Padding(gap, 0, 0, 0);
            box.Margin = new Padding(gap, 4, 0, 10);
            _exchangeRow.Controls.Add(label, column, 0);
            _exchangeRow.Controls.Add(box, column, 1);
        }
        AddRow(_exchangeRow);
        Field("ملاحظات (اختياري)", _txtNotes);
        // Takes the spare height, which the last box would otherwise stretch into.
        AddRow(new Panel { Height = 1, Margin = Padding.Empty, BackColor = Color.White });

        AppTheme.StyleSuccessButton(_btnSave, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);
        _btnCancel.DialogResult = DialogResult.Cancel;
        _btnSave.Click += (_, _) => Save();
        _footer = new Panel { Dock = DockStyle.Bottom, Height = 74, BackColor = Color.White, Padding = new Padding(28, 14, 28, 14), RightToLeft = RightToLeft.No };
        _btnSave.Size = new Size(170, 46);
        _btnCancel.Size = new Size(120, 46);
        _footer.Controls.Add(_btnSave);
        _footer.Controls.Add(_btnCancel);
        _footer.Resize += (_, _) =>
        {
            _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
            _btnCancel.Location = new Point(_footer.Padding.Left, _footer.Padding.Top);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        _cmbCredit.SelectedIndexChanged += (_, _) => ApplyCredit();
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshAccounts();
        _cmbAccount.SelectedIndexChanged += (_, _) => ApplyAccount();
        _numAmount.ValueChanged += (_, _) => _exchange.SetAmount(Money.FromDecimal(_numAmount.Value));
        _cmbCredit.SelectedIndex = supplier.Credits.Count > 0 ? 0 : -1;
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            FitHeight();
        };
    }

    public string? FinancialAccountId => PaymentAccountUi.SelectedId(_cmbAccount, _accounts);

    public void SetForTests(decimal amount, string? financialAccountId = null, decimal? rate = null)
    {
        _numAmount.Value = amount;
        if (_accounts.FindIndex(a => a.Id == financialAccountId) is >= 0 and var index)
            _cmbAccount.SelectedIndex = index;
        if (rate is { } value)
            _exchange.Rate.Value = value;
    }

    public void SaveForTests() => Post();

    private SupplierCreditBalance? Credit =>
        _cmbCredit.SelectedIndex >= 0 && _cmbCredit.SelectedIndex < _supplier.Credits.Count ? _supplier.Credits[_cmbCredit.SelectedIndex] : null;

    private string MethodCode() => _cmbMethod.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        _ => PaymentMethods.Cash
    };

    private void ApplyCredit()
    {
        if (Credit is not { } credit)
            return;
        var most = Money.ToDecimal(credit.NativeMinor);
        _numAmount.Minimum = 0;
        _numAmount.Maximum = most;
        _numAmount.Value = most;
        _numAmount.Minimum = 0.01m;
        _lblAmount.Text = PopupStyle.Rtl($"المبلغ المستلم ({credit.CurrencyCode ?? _services.CurrentSettings.CurrencySymbol})");
        RefreshAccounts();
        // Money in the currency of the credit needs no exchange, so it is the first suggestion.
        var same = _accounts.FindIndex(a => ExchangeRules.SameCurrency(a.CurrencyCode, credit.CurrencyCode));
        if (same >= 0 && !ExchangeRules.SameCurrency(PaymentAccountUi.Selected(_cmbAccount, _accounts)?.CurrencyCode, credit.CurrencyCode))
            _cmbAccount.SelectedIndex = same;
    }

    private void RefreshAccounts()
    {
        PaymentAccountUi.Reload(_services, _cmbAccount, _accounts, _lblIssue, MethodCode(), enabled: true);
        _btnSave.Enabled = _accounts.Count > 0;
        ApplyAccount();
    }

    /// <summary>Asks for the rate only when the account is not in the currency of the credit.</summary>
    private void ApplyAccount()
    {
        var account = PaymentAccountUi.Selected(_cmbAccount, _accounts);
        _exchange.Bind(Credit?.CurrencyCode, account is null ? Credit?.CurrencyCode : account.CurrencyCode);
        _exchange.SetAmount(Money.FromDecimal(_numAmount.Value));
        var needed = _exchange.Needed;
        _exchangeRow.Visible = needed;
        if (needed)
        {
            _lblRate.Text = PopupStyle.Rtl($"سعر 1 {_exchange.RateUnit}");
            _lblReceived.Text = PopupStyle.Rtl($"يدخل إلى الحساب ({_exchange.ToSymbol})");
        }
        FitHeight();
    }

    private void FitHeight()
    {
        if (_footer is null)
            return;
        var wanted = _body.GetPreferredSize(new Size(500, 0)).Height + _footer.Height + 60;
        ClientSize = new Size(500, Math.Min(wanted, Screen.FromControl(this).WorkingArea.Height - 60));
    }

    private void Save()
    {
        try
        {
            Post();
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تسجيل الاستلام", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Post()
    {
        if (FinancialAccountId is not { } accountId)
            throw new InvalidOperationException(FinancialAccountPaymentRules.NoEligibleAccountMessage);
        if (_exchange.ConvertedMinor is <= 0)
            throw new InvalidOperationException(ExchangeUi.RateMissing);
        Saved = _services.SupplierAccounts.ReceiveCredit(new SupplierCreditReceiptRequest
        {
            SupplierId = _supplier.Id,
            CurrencyCode = Credit?.CurrencyCode,
            AmountMinor = Money.FromDecimal(_numAmount.Value),
            ReceivedMinor = _exchange.ConvertedMinor,
            PaymentMethod = MethodCode(),
            FinancialAccountId = accountId,
            RecordedByUserId = _services.RequireUserId(),
            Notes = _txtNotes.Text,
            ClientRequestId = _clientRequestId
        });
    }

    private void AddRow(Control control)
    {
        _body.RowCount++;
        _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _body.Controls.Add(control, 0, _body.RowCount - 1);
    }

    private Label Field(string caption, Control input)
    {
        var label = Caption(caption);
        AddRow(label);
        StyleInput(input);
        AddRow(input);
        return label;
    }

    private static void StyleInput(Control input)
    {
        input.Dock = DockStyle.Fill;
        input.Height = AppTheme.InputHeight();
        input.MinimumSize = new Size(0, AppTheme.InputHeight());
        input.Margin = new Padding(0, 4, 0, 10);
    }

    private static Label Caption(string text)
    {
        var font = AppTheme.FontBold(10f);
        return new Label
        {
            Text = PopupStyle.Rtl(text),
            Font = font,
            ForeColor = AppTheme.TextPrimary,
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = (font.Height + 4) * (text.Count(c => c == '\n') + 1),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Margin = Padding.Empty,
            BackColor = Color.White
        };
    }
}
