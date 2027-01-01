using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Accounting;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CashVoucherForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _type;
    private readonly KryptonNumericUpDown _amount = new();
    private readonly KryptonComboBox _category = new();
    private readonly KryptonComboBox _method = new();
    private readonly KryptonComboBox _account = new();
    private readonly Label _accountIssue = PaymentAccountUi.CreateIssueLabel();
    private readonly List<PaymentAccountOption> _accounts = [];
    /// <summary>Shown beside the amount when the account is in a foreign currency.</summary>
    private readonly KryptonNumericUpDown _rate = ExchangeUi.RateBox();
    private readonly Label _rateCap = new();
    private readonly Label _baseValue = new();
    private string? _currency;
    private readonly KryptonTextBox _party = new();
    private readonly KryptonTextBox _description = new();
    private readonly KryptonComboBox _direction = new();
    private readonly KryptonButton _save = new() { Text = "حفظ السند" };
    private readonly KryptonButton _cancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly List<(Label Caption, Control Input)> _fields = [];
    /// <summary>Fields side by side, the first one on the right.</summary>
    private Control[][] _rows = [];
    private readonly int _capH;
    private readonly int _inputH;
    private List<VoucherCategory> _categories = [];

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CashVoucher? PostedVoucher { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AccountSelectorVisible => _type is CashVoucherTypes.Receipt or CashVoucherTypes.Payment;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? FinancialAccountId => PaymentAccountUi.SelectedId(_account, _accounts);
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? StatusMessage { get; private set; }
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool SuppressDialogsForTests { get; set; }

    /// <param name="financialAccountId">Account to start on, when it can take a cash voucher.</param>
    public CashVoucherForm(AppServices services, string type, string? financialAccountId = null)
    {
        _services = services;
        _type = type;
        Text = type switch
        {
            CashVoucherTypes.Payment => "سند صرف",
            CashVoucherTypes.Transfer => "تحويل صندوق وبنك",
            _ => "سند قبض"
        };
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _capH = Math.Max(36, AppTheme.CaptionHeight(11f));
        _inputH = Math.Max(44, AppTheme.InputHeight(11f));

        _amount.DecimalPlaces = 2;
        _amount.Maximum = 100000000;
        AppTheme.StyleNumeric(_amount, 11f);
        AppTheme.StyleCombo(_category);
        AppTheme.StyleCombo(_method);
        AppTheme.StyleCombo(_account);
        AppTheme.StyleCombo(_direction);
        AppTheme.StyleTextBox(_party, 11f);
        AppTheme.StyleTextBox(_description, 11f);
        _party.RightToLeft = RightToLeft.Yes;
        _description.RightToLeft = RightToLeft.Yes;
        // A category that is not in the list can be typed; saving the voucher adds it.
        _category.DropDownStyle = ComboBoxStyle.DropDown;
        _category.RightToLeft = RightToLeft.Yes;
        _category.MaxLength = CashVoucherRules.MaxCategoryLength;
        _category.AutoCompleteSource = AutoCompleteSource.ListItems;
        _category.AutoCompleteMode = AutoCompleteMode.Suggest;
        _method.DropDownStyle = ComboBoxStyle.DropDownList;
        _account.DropDownStyle = ComboBoxStyle.DropDownList;
        _method.SelectedIndexChanged += (_, _) => RefreshAccounts();
        _account.SelectedIndexChanged += (_, _) => FollowAccount();
        _amount.ValueChanged += (_, _) => ShowBaseValue();
        _rate.ValueChanged += (_, _) => ShowBaseValue();
        // Only the manager chooses a rate; the cashier reads the one the manager set.
        _rate.Enabled = IsAdmin;
        _direction.DropDownStyle = ComboBoxStyle.DropDownList;
        _direction.Items.AddRange(["من الصندوق إلى البنك", "من البنك إلى الصندوق"]);
        _direction.SelectedIndex = 0;
        _method.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _method.SelectedIndex = 0;
        _categories = type == CashVoucherTypes.Transfer
            ? _services.Cashbox.ListCategories(VoucherCategoryKinds.Transfer)
            : _services.Cashbox.ListCategories(type);
        foreach (var category in _categories)
            _category.Items.Add(category.NameAr);
        if (_category.Items.Count > 0)
            _category.SelectedIndex = 0;

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(24, 16, 24, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.AutoScroll = true;
        if (AccountSelectorVisible)
        {
            AddField("طريقة الدفع", _method);
            AddField("الحساب المالي", _account);
            _body.Controls.Add(_accountIssue);
        }
        AddField("المبلغ", _amount);
        StyleCaption(_rateCap, "سعر الصرف");
        StyleCaption(_baseValue, "");
        _baseValue.Font = AppTheme.FontBold(10f);
        _baseValue.ForeColor = AppTheme.TextMuted;
        _rateCap.Visible = _rate.Visible = _baseValue.Visible = false;
        _body.Controls.Add(_rateCap);
        _body.Controls.Add(_rate);
        _body.Controls.Add(_baseValue);
        if (type != CashVoucherTypes.Transfer)
            AddField("التصنيف (اختر أو اكتب)", _category);
        else
            AddField("اتجاه التحويل", _direction);
        AddField("الطرف", _party);
        AddField("البيان", _description);
        _rows = type != CashVoucherTypes.Transfer
            ? [[_method, _account], [_amount], [_category, _party], [_description]]
            : [[_amount, _direction], [_party], [_description]];
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(24, 14, 24, 14);
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_save, 10.5f);
        SizeButton(_save, btnH, 140);
        _save.Click += (_, _) => Save();
        _footer.Controls.Add(_save);
        AppTheme.StyleSecondaryButton(_cancel, 10.5f);
        SizeButton(_cancel, btnH, 110);
        _cancel.DialogResult = DialogResult.Cancel;
        _footer.Controls.Add(_cancel);
        _footer.Resize += (_, _) => LayoutFooter(btnH);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _save;
        CancelButton = _cancel;

        RefreshAccounts();
        if (financialAccountId is not null)
            SelectAccount(financialAccountId);
        var needed = _body.Padding.Vertical + (_rows.Length * RowHeight) + (AccountSelectorVisible ? _capH + 8 : 0)
            + _footer.Height + AppTheme.CaptionHeight(11f) + 24;
        ClientSize = PopupStyle.FormSize(720, needed);

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            SizeButton(_save, btnH, 140);
            SizeButton(_cancel, btnH, 110);
            LayoutBody();
            LayoutFooter(btnH);
            RefreshAccounts();
            PopupStyle.KeepOnScreen(this);
            LayoutBody();
            _amount.Focus();
        };
    }

    public void SetAmountForTests(decimal amount) => _amount.Value = amount;
    public void SetDescriptionForTests(string text) => _description.Text = text;
    public void SaveForTests() => Save();
    public void SetMethodForTests(string method)
    {
        _method.SelectedIndex = method switch
        {
            PaymentMethods.Card => 1,
            PaymentMethods.BankTransfer => 2,
            PaymentMethods.Other => 3,
            _ => 0
        };
    }
    public void SetRateForTests(decimal rate) => _rate.Value = rate;
    public (decimal Rate, bool Editable) RateForTests => (_rate.Value, _rate.Enabled);
    public string BaseValueTextForTests => _baseValue.Text;
    public void SetAccountForTests(string financialAccountId) => SelectAccount(financialAccountId);

    private void SelectAccount(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _account.SelectedIndex = index;
    }
    public void TypeCategoryForTests(string text) => _category.Text = text;
    public IReadOnlyList<string> CategoryNamesForTests => _categories.Select(c => c.NameAr).ToList();
    private string TypedCategory => CashVoucherRules.CleanCategoryName(_category.Text);

    public void SetCategoryForTests(string nameAr)
    {
        var index = _categories.FindIndex(c => c.NameAr == nameAr);
        if (index >= 0)
            _category.SelectedIndex = index;
    }

    private void AddField(string title, Control input)
    {
        var caption = new Label();
        StyleCaption(caption, title);
        _fields.Add((caption, input));
        _body.Controls.Add(caption);
        _body.Controls.Add(input);
    }

    private int RowHeight => _capH + 6 + _inputH + 14;

    private Label CaptionOf(Control input) => input == _rate ? _rateCap : _fields.First(f => f.Input == input).Caption;

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var x = pad.Left;
        var w = Math.Max(200, _body.ClientSize.Width - pad.Horizontal);
        var y = pad.Top + _body.AutoScrollPosition.Y;
        foreach (var row in _rows)
        {
            var foreign = row[0] == _amount && _currency is not null;
            Control[] cells = foreign ? [_amount, _rate] : row;
            var cellW = (w - (12 * (cells.Length - 1))) / cells.Length;
            for (var i = 0; i < cells.Length; i++)
            {
                var left = x + w - cellW - (i * (cellW + 12));
                // A long item widens its combo, which would cover the field beside it.
                cells[i].MinimumSize = new Size(0, cells[i].MinimumSize.Height);
                CaptionOf(cells[i]).SetBounds(left, y, cellW, _capH);
                cells[i].SetBounds(left, y + _capH + 6, cellW, _inputH);
            }
            y += RowHeight;
            if (foreign)
            {
                _baseValue.SetBounds(x, y - 10, w, _capH);
                y += _capH + 8;
            }
        }
        if (_accountIssue.Visible)
        {
            _accountIssue.SetBounds(x, y, w, 28);
            y += 32;
        }
    }

    private void RefreshAccounts()
    {
        if (!AccountSelectorVisible)
            return;
        var method = _method.SelectedIndex switch
        {
            1 => PaymentMethods.Card,
            2 => PaymentMethods.BankTransfer,
            3 => PaymentMethods.Other,
            _ => PaymentMethods.Cash
        };
        PaymentAccountUi.Reload(_services, _account, _accounts, _accountIssue, method, enabled: true);
        _save.Enabled = _accounts.Count > 0;
        FollowAccount();
        LayoutBody();
    }

    private bool IsAdmin => _services.CurrentUser?.Role == UserRoles.Admin;

    /// <summary>The amount is entered in the currency of the chosen account.</summary>
    private void FollowAccount()
    {
        var currency = PaymentAccountUi.Selected(_account, _accounts)?.CurrencyCode;
        if (ExchangeRules.SameCurrency(_currency, currency))
            return;
        _currency = currency;
        var foreign = currency is not null;
        _rateCap.Visible = _rate.Visible = _baseValue.Visible = foreign;
        CaptionOf(_amount).Text = PopupStyle.Rtl(foreign ? $"المبلغ ({currency})" : "المبلغ");
        if (foreign)
        {
            _rateCap.Text = PopupStyle.Rtl($"سعر 1 {currency} ({_services.CurrentSettings.CurrencySymbol})");
            var set = _services.FinancialAccounts.SaleRate(currency!);
            ExchangeUi.Set(_rate, (IsAdmin ? ExchangeUi.LastRate(_services, currency) ?? set : set) ?? 0);
        }
        ShowBaseValue();
        LayoutBody();
    }

    private void ShowBaseValue()
    {
        if (_currency is null)
            return;
        if (_rate.Value <= 0)
        {
            _baseValue.Text = PopupStyle.Rtl(IsAdmin ? ExchangeUi.RateMissing : SaleRateStore.MissingMessage(_currency));
            return;
        }
        var value = Math.Round(_amount.Value * _rate.Value, 2, MidpointRounding.AwayFromZero);
        _baseValue.Text = PopupStyle.Rtl("القيمة: " + Money.Format(Money.FromDecimal(value), _services.CurrentSettings.CurrencySymbol));
    }

    private void LayoutFooter(int btnH)
    {
        var y = _footer.Padding.Top;
        var right = _footer.ClientSize.Width - _footer.Padding.Right;
        _save.SetBounds(right - _save.Width, y, _save.Width, btnH);
        _cancel.SetBounds(_save.Left - 12 - _cancel.Width, y, _cancel.Width, btnH);
    }

    private static void StyleCaption(Label label, string title)
    {
        label.Text = "\u200F" + title;
        label.Font = AppTheme.FontBold(11f);
        label.ForeColor = AppTheme.TextPrimary;
        label.AutoSize = false;
        label.AutoEllipsis = false;
        label.TextAlign = ContentAlignment.MiddleRight;
        label.UseCompatibleTextRendering = false;
        label.RightToLeft = RightToLeft.No;
        label.BackColor = Color.White;
        label.Padding = new Padding(4, 2, 4, 4);
    }

    private static void SizeButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var width = Math.Max(minWidth, TextRenderer.MeasureText(btn.Text, font).Width + 36);
        btn.Size = new Size(width, height);
    }

    private void Save()
    {
        try
        {
            var method = _method.SelectedIndex switch
            {
                1 => PaymentMethods.Card,
                2 => PaymentMethods.BankTransfer,
                3 => PaymentMethods.Other,
                _ => PaymentMethods.Cash
            };
            var categoryId = _type == CashVoucherTypes.Transfer
                ? "cat-xfer"
                : _categories.FirstOrDefault(c => string.Equals(c.NameAr, TypedCategory, StringComparison.OrdinalIgnoreCase))?.Id ?? "";
            string? accountId = null;
            if (AccountSelectorVisible)
            {
                accountId = FinancialAccountId;
                if (string.IsNullOrWhiteSpace(accountId))
                    throw new InvalidOperationException(FinancialAccountPaymentRules.NoEligibleAccountMessage);
            }

            PostedVoucher = _services.Cashbox.PostVoucher(new CashVoucherRequest
            {
                VoucherType = _type,
                AmountMinor = _currency is null ? Money.FromDecimal(_amount.Value) : 0,
                ForeignMinor = _currency is null ? null : Money.FromDecimal(_amount.Value),
                ExchangeRate = _currency is null ? 0 : _rate.Value,
                PaymentMethod = method,
                FinancialAccountId = accountId,
                CategoryId = categoryId,
                CategoryName = TypedCategory,
                PartyName = _party.Text,
                Description = string.IsNullOrWhiteSpace(_description.Text) ? Text : _description.Text,
                ActingUserId = _services.RequireUserId(),
                ClientRequestId = Guid.NewGuid().ToString("D"),
                CashToBank = _direction.SelectedIndex != 1
            });
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            if (!SuppressDialogsForTests)
                AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ السند", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
