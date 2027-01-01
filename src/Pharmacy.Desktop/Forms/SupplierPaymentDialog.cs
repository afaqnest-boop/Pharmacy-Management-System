using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SupplierPaymentDialog : KryptonForm
{
    private readonly AppServices _services;
    private readonly Supplier _supplier;
    private readonly Purchase _purchase;
    private readonly Label _lblSummary = new();
    private readonly Label _lblAmount = new();
    private readonly Label _lblMethod = new();
    private readonly Label _lblAccount = new();
    private readonly Label _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
    private readonly Label _lblNotes = new();
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly ExchangeFields _exchange;
    private readonly Label _lblRate = new();
    private readonly Label _lblPaid = new();
    private readonly Label _lblResult = new();
    private bool _resultShown;
    private readonly KryptonComboBox _cmbMethod = new();
    private readonly KryptonComboBox _cmbAccount = new();
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly KryptonTextBox _txtNotes = new();
    private readonly KryptonButton _btnSave = new() { Text = "تأكيد الدفعة" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private readonly string? _openingBalanceId;
    private readonly long _creditMinor;
    private const int CreditMethodIndex = 4;

    private bool UsesCredit => _cmbMethod.SelectedIndex == CreditMethodIndex;

    /// <summary>Pays down the supplier opening balance instead of a purchase invoice.</summary>
    public SupplierPaymentDialog(AppServices services, Supplier supplier, SupplierOpeningBalance opening)
        : this(services, supplier, new Purchase
        {
            Id = opening.Id,
            InvoiceNumber = SupplierOpeningBalance.DisplayName,
            TotalCostMinor = opening.AmountMinor,
            PaidAmountMinor = opening.PaidAmountMinor,
            CurrencyCode = opening.CurrencyCode,
            ExchangeRate = opening.ExchangeRate,
            ForeignTotalMinor = opening.ForeignAmountMinor,
            ForeignPaidMinor = opening.ForeignPaidMinor
        })
    {
        _openingBalanceId = opening.Id;
        _lblSummary.Text = PopupStyle.Rtl(
            $"المورد: {HumanIdRules.FormatNameWithCode(supplier.Name, supplier.Code)}\nالمتبقي من الرصيد الافتتاحي: {Money.Format(opening.NativeRemainingMinor, opening.CurrencyCode ?? services.CurrentSettings.CurrencySymbol)}");
    }

    public void SetAmountForTests(decimal amount) => _numAmount.Value = amount;

    public void SetRateForTests(decimal rate) => _exchange.Rate.Value = rate;

    public long? PaidMinorForTests => _exchange.ConvertedMinor;

    public string ResultTextForTests => _lblResult.Text;

    public void SaveForTests() => Save();

    public string? FinancialAccountId => PaymentAccountUi.SelectedId(_cmbAccount, _accounts);

    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();

    public bool AccountSelectorEnabled => _cmbAccount.Enabled;

    public void SetMethodForTests(string method)
    {
        _cmbMethod.SelectedIndex = method switch
        {
            PaymentMethods.Card => 1,
            PaymentMethods.BankTransfer => 2,
            PaymentMethods.Other => 3,
            PaymentMethods.SupplierCredit when _creditMinor > 0 => CreditMethodIndex,
            _ => 0
        };
    }

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }

    public SupplierPaymentDialog(AppServices services, Supplier supplier, Purchase purchase)
    {
        _services = services;
        _supplier = supplier;
        _purchase = purchase;

        Text = "تسجيل دفعة للمورد";
        Size = new Size(500, 680);
        MinimumSize = new Size(460, 540);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var cur = purchase.CurrencyCode ?? services.CurrentSettings.CurrencySymbol;
        _exchange = new ExchangeFields(services.CurrentSettings.CurrencySymbol, services.FinancialAccounts.LastRate);
        _exchange.Changed += (_, _) => ShowResult();

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 16, 28, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.AutoScroll = true;

        _lblSummary.Text = PopupStyle.Rtl(
            $"المورد: {HumanIdRules.FormatNameWithCode(supplier.Name, supplier.Code)}\nالمتبقي على الفاتورة {purchase.InvoiceNumber}: {Money.Format(purchase.NativeRemainingMinor, cur)}");
        _lblSummary.Font = AppTheme.FontBold(10f);
        _lblSummary.ForeColor = AppTheme.TextPrimary;
        _lblSummary.AutoSize = false;
        _lblSummary.AutoEllipsis = false;
        _lblSummary.RightToLeft = RightToLeft.No;
        _lblSummary.TextAlign = ContentAlignment.TopRight;
        _lblSummary.Padding = new Padding(4, 0, 4, 0);

        StyleFieldLabel(_lblAmount, PopupStyle.Rtl(purchase.IsForeign ? $"المبلغ المسدد من الدين ({cur})" : $"مبلغ الدفعة ({cur})"));
        StyleFieldLabel(_lblRate, "");
        StyleFieldLabel(_lblPaid, "");
        StyleFieldLabel(_lblResult, "");
        _lblResult.ForeColor = AppTheme.PrimaryDark;
        StyleFieldLabel(_lblMethod, "\u200Fطريقة الدفع");
        StyleFieldLabel(_lblAccount, "\u200Fالحساب المالي");
        StyleFieldLabel(_lblNotes, PopupStyle.Rtl("مرجع / ملاحظات (اختياري)"));

        _numAmount.DecimalPlaces = 2;
        var due = Money.ToDecimal(purchase.NativeRemainingMinor);
        if (due <= 0)
        {
            _numAmount.Minimum = 0;
            _numAmount.Maximum = 0;
            _numAmount.Value = 0;
            _numAmount.Enabled = false;
        }
        else
        {
            _numAmount.Maximum = due;
            _numAmount.Minimum = 0.01m;
            _numAmount.Value = due;
        }
        AppTheme.StyleNumeric(_numAmount, 12f);

        _cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _creditMinor = services.Suppliers.GetById(supplier.Id)?.Credits
            .FirstOrDefault(c => ExchangeRules.SameCurrency(c.CurrencyCode, purchase.CurrencyCode))?.NativeMinor ?? 0;
        if (_creditMinor > 0)
            _cmbMethod.Items.Add($"من رصيدي عند المورد (المتاح {Money.Format(_creditMinor, cur)})\u200F");
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        _cmbMethod.SelectedIndexChanged += (_, _) =>
        {
            if (due > 0)
                _numAmount.Maximum = UsesCredit ? Math.Min(due, Money.ToDecimal(_creditMinor)) : due;
            RefreshAccounts();
        };

        _cmbAccount.DropDownStyle = ComboBoxStyle.DropDownList;
        AppTheme.StyleCombo(_cmbAccount);
        _cmbAccount.SelectedIndexChanged += (_, _) => ApplyAccountCurrency();
        _numAmount.ValueChanged += (_, _) => ApplyAccountCurrency();

        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtNotes);

        _body.Controls.Add(_lblSummary);
        _body.Controls.Add(_lblAmount);
        _body.Controls.Add(_numAmount);
        _body.Controls.Add(_lblMethod);
        _body.Controls.Add(_cmbMethod);
        _body.Controls.Add(_lblAccount);
        _body.Controls.Add(_cmbAccount);
        _body.Controls.Add(_lblAccountIssue);
        _body.Controls.Add(_lblRate);
        _body.Controls.Add(_exchange.Rate);
        _body.Controls.Add(_lblPaid);
        _body.Controls.Add(_exchange.Converted);
        _body.Controls.Add(_lblResult);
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
        lbl.Font = AppTheme.FontBold(10f);
        lbl.ForeColor = AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 0, 4, 0);
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var w = Math.Max(40, _body.ClientSize.Width - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        const int labelH = 28;
        const int gapLabelField = 8;
        const int gapFields = 14;
        var inputH = AppTheme.InputHeight();

        // Scrolled content keeps its offset when it is laid out again.
        y += _body.AutoScrollPosition.Y;
        var top = y - pad.Top;
        var twoLines = TextRenderer.MeasureText("أبجد\nأبجد", _lblSummary.Font).Height + 6;
        _lblSummary.SetBounds(x, y, w, twoLines);
        y += twoLines + 8;

        void Place(Label label, Control field)
        {
            label.SetBounds(x, y, w, labelH);
            y += labelH + gapLabelField;
            field.SetBounds(x, y, w, inputH);
            y += inputH + gapFields;
        }

        Place(_lblAmount, _numAmount);
        Place(_lblMethod, _cmbMethod);
        if (!UsesCredit)
            Place(_lblAccount, _cmbAccount);
        if (_lblAccountIssue.Visible)
        {
            _lblAccountIssue.SetBounds(x, y, w, 28);
            y += 32;
        }
        if (_exchange.Needed)
        {
            Place(_lblRate, _exchange.Rate);
            Place(_lblPaid, _exchange.Converted);
        }
        if (_resultShown)
        {
            _lblResult.SetBounds(x, y - 6, w, twoLines);
            y += twoLines;
        }
        Place(_lblNotes, _txtNotes);
        _body.AutoScrollMinSize = new Size(0, y - top);
    }

    private void RefreshAccounts()
    {
        _lblAccount.Visible = _cmbAccount.Visible = !UsesCredit;
        PaymentAccountUi.Reload(_services, _cmbAccount, _accounts, _lblAccountIssue, MethodCode(), enabled: !UsesCredit);
        // Money in the currency of the debt needs no exchange, so it is the first suggestion.
        if (_purchase.IsForeign && !_accountSuggested && !UsesCredit)
        {
            _accountSuggested = true;
            var same = _accounts.FindIndex(a => ExchangeRules.SameCurrency(a.CurrencyCode, _purchase.CurrencyCode));
            if (same >= 0)
                _cmbAccount.SelectedIndex = same;
        }
        ApplyAccountCurrency();
        _btnSave.Enabled = UsesCredit || _accounts.Count > 0;
        LayoutBody();
    }

    private bool _accountSuggested;

    /// <summary>Asks for the rate and the amount leaving the account only when its currency is not the debt currency.</summary>
    private void ApplyAccountCurrency()
    {
        var account = PaymentAccountUi.Selected(_cmbAccount, _accounts);
        _exchange.Bind(_purchase.CurrencyCode, account is null ? _purchase.CurrencyCode : account.CurrencyCode);
        _exchange.SetAmount(Money.FromDecimal(_numAmount.Value));
        var needed = _exchange.Needed;
        _lblRate.Visible = _exchange.Rate.Visible = _lblPaid.Visible = _exchange.Converted.Visible = needed;
        if (needed)
        {
            _lblRate.Text = _exchange.RateCaption;
            _lblPaid.Text = PopupStyle.Rtl($"المبلغ الخارج من الحساب ({_exchange.ToSymbol})");
        }
        _resultShown = _lblResult.Visible = needed || (_purchase.IsForeign && !UsesCredit);
        var extra = (needed ? 2 * (28 + 8 + 14 + AppTheme.InputHeight()) : 0) + (_resultShown ? 72 : 0);
        if (extra != _extraHeight)
        {
            _extraHeight = extra;
            Height = Math.Min(680 + extra, Screen.FromControl(this).WorkingArea.Height - 24);
        }
        ShowResult();
        LayoutBody();
    }

    private int _extraHeight;

    /// <summary>What the payment clears and the gain or loss against the rate the debt was recorded at.</summary>
    private void ShowResult()
    {
        var baseSymbol = _services.CurrentSettings.CurrencySymbol;
        var account = PaymentAccountUi.Selected(_cmbAccount, _accounts);
        var amount = Money.FromDecimal(_numAmount.Value);
        if (!_resultShown || account is null || amount <= 0)
        {
            _lblResult.Text = "";
            return;
        }
        var paid = _exchange.ConvertedMinor ?? amount;
        if (paid <= 0)
        {
            _lblResult.Text = PopupStyle.Rtl(ExchangeUi.RateMissing);
            return;
        }
        var text = $"يُخصم من الدين: {Money.Format(amount, _purchase.CurrencyCode ?? baseSymbol)}";
        if (account.CurrencyCode is not null && paid > account.ForeignBalanceMinor)
        {
            _lblResult.Text = PopupStyle.Rtl(text + $"\nالمتاح في الحساب: {Money.Format(account.ForeignBalanceMinor, account.CurrencyCode)}");
            return;
        }
        try
        {
            var released = _purchase.IsForeign
                ? ExchangeRules.CarryingValue(_purchase.CollectibleRemainingMinor, _purchase.NativeRemainingMinor, amount)
                : amount;
            var cost = account.CurrencyCode is null
                ? paid
                : ExchangeRules.CarryingValue(account.BalanceMinor, account.ForeignBalanceMinor, paid);
            var gain = released - cost;
            text += gain == 0
                ? "\nبدون فرق صرف"
                : $"\n{(gain > 0 ? "ربح" : "خسارة")} فرق الصرف: {Money.Format(Math.Abs(gain), baseSymbol)}";
        }
        catch (ArgumentException)
        {
            // Too small to value here; saving reports it.
        }
        _lblResult.Text = PopupStyle.Rtl(text);
    }

    private string MethodCode() => _cmbMethod.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        CreditMethodIndex => PaymentMethods.SupplierCredit,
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

    private void Save()
    {
        try
        {
            var method = MethodCode();
            var accountId = UsesCredit ? null : FinancialAccountId;
            if (!UsesCredit && string.IsNullOrWhiteSpace(accountId))
                throw new InvalidOperationException(FinancialAccountPaymentRules.NoEligibleAccountMessage);

            if (_exchange.ConvertedMinor is <= 0)
                throw new InvalidOperationException(ExchangeUi.RateMissing);
            var notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim();
            if (_openingBalanceId is not null)
            {
                _services.SupplierAccounts.CollectPaymentForOpeningBalance(
                    _supplier.Id, _openingBalanceId, Money.FromDecimal(_numAmount.Value), method,
                    _services.RequireUserId(), notes, _clientRequestId, accountId, _purchase.CurrencyCode, _exchange.ConvertedMinor);
            }
            else
            {
                _services.SupplierAccounts.CollectPaymentForPurchase(
                    _supplier.Id, _purchase.Id, Money.FromDecimal(_numAmount.Value), method,
                    _services.RequireUserId(), notes, _clientRequestId, accountId, _purchase.CurrencyCode, _exchange.ConvertedMinor);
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
