using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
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
    private readonly KryptonTextBox _party = new();
    private readonly KryptonTextBox _description = new();
    private readonly KryptonComboBox _direction = new();
    private readonly KryptonButton _save = new() { Text = "حفظ السند" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly List<(Label Caption, Control Input)> _fields = [];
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

    public CashVoucherForm(AppServices services, string type)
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
        _category.DropDownStyle = ComboBoxStyle.DropDownList;
        _method.DropDownStyle = ComboBoxStyle.DropDownList;
        _account.DropDownStyle = ComboBoxStyle.DropDownList;
        _method.SelectedIndexChanged += (_, _) => RefreshAccounts();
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
        AddField("المبلغ", _amount);
        if (type != CashVoucherTypes.Transfer)
        {
            AddField("التصنيف", _category);
            AddField("طريقة الدفع", _method);
            if (AccountSelectorVisible)
            {
                AddField("الحساب المالي", _account);
                _body.Controls.Add(_accountIssue);
            }
        }
        else
        {
            AddField("اتجاه التحويل", _direction);
        }
        AddField("الطرف", _party);
        AddField("البيان", _description);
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

        RefreshAccounts();
        var needed = 16 + (_fields.Count * (_capH + 6 + _inputH + 14)) + 12 + _footer.Height + 56;
        ClientSize = new Size(540, Math.Max(480, needed));

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            foreach (var (caption, _) in _fields)
                caption.UseCompatibleTextRendering = true;
            SizeButton(_save, btnH, 140);
            LayoutBody();
            LayoutFooter(btnH);
            RefreshAccounts();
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
    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _account.SelectedIndex = index;
    }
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

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var x = pad.Left;
        var w = Math.Max(200, _body.ClientSize.Width - pad.Horizontal);
        var y = pad.Top;
        foreach (var (caption, input) in _fields)
        {
            caption.SetBounds(x, y, w, _capH);
            y += _capH + 6;
            input.SetBounds(x, y, w, _inputH);
            y += _inputH + 14;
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
        _accounts.Clear();
        _accounts.AddRange(PaymentAccountUi.Load(_services, method));
        PaymentAccountUi.Fill(_account, _accounts, _accountIssue, enabled: true);
        _save.Enabled = _accounts.Count > 0;
        LayoutBody();
    }

    private void LayoutFooter(int btnH)
    {
        var y = _footer.Padding.Top;
        var right = _footer.ClientSize.Width - _footer.Padding.Right;
        _save.SetBounds(right - _save.Width, y, _save.Width, btnH);
    }

    private static void StyleCaption(Label label, string title)
    {
        label.Text = "\u200F" + title;
        label.Font = AppTheme.FontBold(11f);
        label.ForeColor = AppTheme.TextPrimary;
        label.AutoSize = false;
        label.AutoEllipsis = false;
        label.TextAlign = ContentAlignment.MiddleRight;
        label.UseCompatibleTextRendering = true;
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
                : _categories[Math.Max(0, _category.SelectedIndex)].Id;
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
                AmountMinor = Money.FromDecimal(_amount.Value),
                PaymentMethod = method,
                FinancialAccountId = accountId,
                CategoryId = categoryId,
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
