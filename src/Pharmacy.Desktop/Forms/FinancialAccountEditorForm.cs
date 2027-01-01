using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Creates a financial account (with its opening entry preview) or edits its descriptive details.
/// The request ID is fixed per dialog so a retry after a failure cannot create a second account.
/// </summary>
public sealed class FinancialAccountEditorForm : KryptonForm
{
    private readonly KryptonTextBox _txtName = new();
    private readonly KryptonComboBox _cmbKind = new();
    private readonly KryptonComboBox _cmbCurrency = new();
    private readonly KryptonNumericUpDown _numRate = ExchangeUi.RateBox();
    private readonly Label _lblRate = Caption("سعر الصرف");
    private readonly KryptonTextBox _txtBank = new();
    private readonly KryptonTextBox _txtNumber = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly KryptonComboBox _cmbDefault = new();
    private readonly KryptonCheckBox _chkNegative = new() { Text = "السماح برصيد سالب" };
    private readonly KryptonNumericUpDown _numOpening = new();
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblPreview = new();
    private readonly Label _lblReserved = new();
    private readonly Label _lblError = new();
    private readonly KryptonButton _btnSave = new();
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    private readonly FinancialAccount? _editing;
    private readonly string _currency;
    private readonly string _actingUserId;
    private readonly Func<FinancialAccountCreateRequest, FinancialAccount>? _create;
    private readonly Func<FinancialAccountUpdateRequest, FinancialAccount>? _update;
    private readonly IReadOnlyList<CurrencyOption> _currencies;
    private readonly Func<string, decimal?> _lastRate;
    private IReadOnlyList<string> _kindChoices;

    public string ClientRequestId { get; } = Guid.NewGuid().ToString("D");
    public FinancialAccount? Result { get; private set; }
    public int SubmitCount { get; private set; }
    public bool IsCreateMode => _editing is null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string AccountName { get => _txtName.Text; set => _txtName.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string BankName { get => _txtBank.Text; set => _txtBank.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string AccountNumber { get => _txtNumber.Text; set => _txtNumber.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Notes { get => _txtNotes.Text; set => _txtNotes.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllowNegativeBalance { get => _chkNegative.Checked; set => _chkNegative.Checked = value; }
    public bool BankDetailsEnabled => _txtBank.Enabled && _txtNumber.Enabled;
    public bool KindEditable => _cmbKind.Enabled;
    public bool OpeningEditable => _numOpening.Enabled;
    public bool DefaultMethodSelectable => _cmbDefault.Enabled;
    public string PreviewText => _lblPreview.Text.TrimStart('\u200F');
    public bool PreviewValid { get; private set; } = true;
    public string ReservedDefaultsText => _lblReserved.Text.TrimStart('\u200F');
    public string ErrorText => _lblError.Text.TrimStart('\u200F');
    public string CodeSubtitleText => _lblSubtitle.Text.TrimStart('\u200F');

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> KindChoices => _kindChoices;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedKind
    {
        get => _cmbKind.SelectedIndex >= 0 && _cmbKind.SelectedIndex < _kindChoices.Count
            ? _kindChoices[_cmbKind.SelectedIndex]
            : FinancialAccountKinds.Other;
        set
        {
            var index = _kindChoices.ToList().IndexOf(value);
            _cmbKind.SelectedIndex = index >= 0 ? index : 0;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long OpeningBalanceMinor
    {
        get => Money.FromDecimal(_numOpening.Value);
        set => _numOpening.Value = Math.Clamp(Money.ToDecimal(value), _numOpening.Minimum, _numOpening.Maximum);
    }

    public static FinancialAccountEditorForm ForCreate(
        IReadOnlyList<FinancialAccount> existing,
        string currency,
        string actingUserId,
        Func<FinancialAccountCreateRequest, FinancialAccount> create,
        IReadOnlyList<CurrencyOption>? foreignCurrencies = null,
        Func<string, decimal?>? lastRate = null) =>
        new(null, existing, currency, actingUserId, create, null, foreignCurrencies, lastRate);

    public static FinancialAccountEditorForm ForEdit(
        FinancialAccount account,
        IReadOnlyList<FinancialAccount> existing,
        string currency,
        string actingUserId,
        Func<FinancialAccountUpdateRequest, FinancialAccount> update) =>
        new(account, existing, currency, actingUserId, null, update);

    private FinancialAccountEditorForm(
        FinancialAccount? editing,
        IReadOnlyList<FinancialAccount> existing,
        string currency,
        string actingUserId,
        Func<FinancialAccountCreateRequest, FinancialAccount>? create,
        Func<FinancialAccountUpdateRequest, FinancialAccount>? update,
        IReadOnlyList<CurrencyOption>? foreignCurrencies = null,
        Func<string, decimal?>? lastRate = null)
    {
        _currencies = editing?.CurrencyCode is { } own ? [new CurrencyOption(own, own)] : foreignCurrencies ?? [];
        _lastRate = lastRate ?? (_ => null);
        _editing = editing;
        _currency = currency;
        _actingUserId = actingUserId;
        _create = create;
        _update = update;
        _kindChoices = editing is null ? FinancialAccountRules.CreatableKinds : FinancialAccountRules.Kinds;

        Text = editing is null ? "حساب مالي جديد" : "تعديل الحساب المالي";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        foreach (var box in new[] { _txtName, _txtBank, _txtNumber, _txtNotes })
        {
            AppTheme.StyleTextBox(box, 10.5f);
            box.RightToLeft = RightToLeft.Yes;
            box.Dock = DockStyle.Fill;
        }
        _txtName.MaxLength = FinancialAccountRules.MaxNameLength;
        _txtBank.MaxLength = FinancialAccountRules.MaxDetailLength;
        _txtNumber.MaxLength = FinancialAccountRules.MaxDetailLength;
        _txtNotes.MaxLength = FinancialAccountRules.MaxNotesLength;
        _txtNotes.Multiline = true;
        _txtNotes.Height = 64;

        AppTheme.StyleCombo(_cmbKind, 10.5f);
        _cmbKind.DropDownStyle = ComboBoxStyle.DropDownList;
        FillKinds();
        _cmbKind.Dock = DockStyle.Fill;

        AppTheme.StyleCombo(_cmbCurrency, 10.5f);
        ExchangeUi.FillCurrencies(_cmbCurrency, _currencies, currency);
        _cmbCurrency.Dock = DockStyle.Fill;
        _numRate.Dock = DockStyle.Fill;

        AppTheme.StyleCombo(_cmbDefault, 10.5f);
        _cmbDefault.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbDefault.Dock = DockStyle.Fill;

        AppTheme.StyleNumeric(_numOpening, 10.5f);
        _numOpening.DecimalPlaces = 2;
        _numOpening.ThousandsSeparator = true;
        _numOpening.Minimum = -999_999_999m;
        _numOpening.Maximum = 999_999_999m;
        _numOpening.Dock = DockStyle.Fill;

        AppTheme.StyleCheck(_chkNegative, 10f);
        _chkNegative.Dock = DockStyle.Fill;

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 8),
            RightToLeft = RightToLeft.No,
            AutoScroll = true
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 185f));

        void AddField(string caption, Control input)
        {
            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            input.Margin = new Padding(0, 4, 8, 4);
            body.Controls.Add(input, 0, body.RowCount - 1);
            body.Controls.Add(Caption(caption), 1, body.RowCount - 1);
        }

        void AddWide(Control c)
        {
            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(c, 0, body.RowCount - 1);
            body.SetColumnSpan(c, 2);
        }

        _lblSubtitle.Text = editing is null
            ? "\u200Fرمز الحساب القصير: يُولَّد تلقائياً عند الإنشاء"
            : $"\u200Fرمز الحساب: {editing.Code}  ·  رمز الدفتر المحاسبي: {FinancialAccountRules.DisplayCode(editing.AccountCode)}";
        AddWide(Note(_lblSubtitle, AppTheme.TextMuted, 10f));
        AddField("اسم الحساب", _txtName);
        AddField("العملة", _cmbCurrency);
        AddField("النوع", _cmbKind);
        AddField("الرصيد الافتتاحي", _numOpening);
        body.RowCount++;
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _numRate.Margin = new Padding(0, 4, 8, 4);
        body.Controls.Add(_numRate, 0, body.RowCount - 1);
        body.Controls.Add(_lblRate, 1, body.RowCount - 1);
        AddField("اسم البنك / المزوّد", _txtBank);
        AddField("رقم الحساب", _txtNumber);
        AddField("ملاحظات", _txtNotes);
        AddField("الرصيد السالب", _chkNegative);
        AddWide(SectionTitle("معاينة القيد الافتتاحي"));
        AddWide(Note(_lblPreview, AppTheme.PrimaryDark, 10.5f));
        AddWide(Note(_lblError, AppTheme.Danger, 10f));

        AddField("الافتراضي لطريقة", _cmbDefault);
        AddWide(Note(_lblReserved, AppTheme.TextMuted, 9.5f));

        ConfigureDefaults(existing);

        if (editing is null)
        {
            SelectedKind = FinancialAccountKinds.Bank;
            _btnSave.Text = "إنشاء الحساب";
        }
        else
        {
            _txtName.Text = editing.NameAr;
            SelectedKind = editing.Kind;
            _txtBank.Text = editing.BankName ?? string.Empty;
            _txtNumber.Text = editing.AccountNumber ?? string.Empty;
            _txtNotes.Text = editing.Notes ?? string.Empty;
            _chkNegative.Checked = editing.AllowNegativeBalance;
            _cmbCurrency.SelectedIndex = editing.IsForeign ? 1 : 0;
            _cmbCurrency.Enabled = false;
            _cmbKind.Enabled = false;
            _numOpening.Enabled = false;
            _chkNegative.Enabled = false;
            _btnSave.Text = "حفظ التعديلات";
        }

        _cmbCurrency.SelectedIndexChanged += (_, _) => ApplyCurrency();
        _numRate.ValueChanged += (_, _) => UpdatePreview();
        _cmbKind.SelectedIndexChanged += (_, _) => { ApplyKindRules(); UpdatePreview(); };
        _txtName.TextChanged += (_, _) => UpdatePreview();
        _numOpening.ValueChanged += (_, _) => UpdatePreview();
        _chkNegative.CheckedChanged += (_, _) => UpdatePreview();
        _numRate.Visible = _lblRate.Visible = editing is null && CurrencyCode is not null;
        ApplyKindRules();
        UpdatePreview();

        AppTheme.StylePrimaryButton(_btnSave, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);
        _btnSave.Click += (_, _) => Submit(askConfirmation: true);
        _btnCancel.DialogResult = DialogResult.Cancel;

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 60,
            BackColor = Color.White,
            Padding = new Padding(20, 8, 20, 12),
            RightToLeft = RightToLeft.No
        };
        _btnCancel.Size = new Size(120, 40);
        _btnCancel.Location = new Point(footer.Padding.Left, footer.Padding.Top);
        _btnSave.Size = new Size(160, 40);
        _btnSave.Location = new Point(footer.Padding.Left + 130, footer.Padding.Top);
        footer.Controls.Add(_btnCancel);
        footer.Controls.Add(_btnSave);
        // Display scaling widens the buttons, so the gap follows the real width.
        footer.Layout += (_, _) => _btnSave.Left = _btnCancel.Right + 10;

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        CancelButton = _btnCancel;
        AcceptButton = null;
        AppShortcuts.MarkSave(_btnSave);

        ClientSize = new Size(640, 760);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _txtName.Focus();
        };
    }

    /// <summary>Validates, optionally confirms, then submits. Returns true when the dialog closed with OK.</summary>
    public bool Submit(bool askConfirmation)
    {
        _lblError.Text = string.Empty;
        string summary;
        try
        {
            summary = BuildConfirmationSummary();
        }
        catch (ArgumentException ex)
        {
            ShowError(ex.Message);
            return false;
        }

        if (askConfirmation)
        {
            var answer = AppTheme.ShowRtlMessage(this, summary, "تأكيد", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return false;
        }

        try
        {
            SubmitCount++;
            if (_editing is null)
            {
                var created = BuildCreateRequest();
                if (created.CurrencyCode is null && string.Equals(created.Kind, FinancialAccountKinds.Cash, StringComparison.Ordinal))
                    throw new ArgumentException(FinancialAccountRules.ExtraCashAccountMessage);
                Result = _create!(created);
            }
            else
            {
                Result = _update!(BuildUpdateRequest());
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ShowError(ex.Message);
            return false;
        }

        DialogResult = DialogResult.OK;
        Close();
        return true;
    }

    /// <summary>Throws <see cref="ArgumentException"/> with the Arabic reason when the input is invalid.</summary>
    public string BuildConfirmationSummary()
    {
        if (_editing is null)
        {
            var request = BuildCreateRequest();
            if (request.CurrencyCode is null && string.Equals(request.Kind, FinancialAccountKinds.Cash, StringComparison.Ordinal))
                throw new ArgumentException(FinancialAccountRules.ExtraCashAccountMessage);
            FinancialAccountRules.NormalizeAndValidate(request);
            var lines = new List<string>
            {
                "إنشاء حساب مالي جديد:",
                "الاسم: " + request.NameAr,
                "النوع: " + FinancialAccountKinds.DisplayName(request.Kind),
                "العملة: " + (request.CurrencyCode ?? _currency)
            };
            if (request.BankName is not null) lines.Add("البنك: " + request.BankName);
            if (request.AccountNumber is not null) lines.Add("رقم الحساب: " + request.AccountNumber);
            lines.Add("الرصيد الافتتاحي: " + Money.Format(request.OpeningBalanceMinor, request.CurrencyCode ?? _currency));
            if (request.CurrencyCode is not null && request.OpeningBalanceMinor > 0)
                lines.Add("سعر الصرف: " + ExchangeRules.RateText(request.ExchangeRate));
            lines.Add("الرصيد السالب: " + (request.AllowNegativeBalance ? "مسموح" : "غير مسموح"));
            lines.Add(string.Empty);
            lines.Add(FinancialAccountRules.DescribeOpeningEntry(request.NameAr, OpeningBaseMinor(), request.AllowNegativeBalance, _currency).Text);
            lines.Add(string.Empty);
            lines.Add("لا يمكن تعديل الرصيد الافتتاحي أو النوع أو العملة بعد الإنشاء.");
            return string.Join(Environment.NewLine, lines);
        }

        var update = BuildUpdateRequest();
        FinancialAccountRules.NormalizeAndValidate(update, _editing.Kind);
        var summary = new List<string>
        {
            "حفظ تعديلات الحساب " + _editing.NameAr + ":",
            "الاسم: " + update.NameAr,
            "البنك: " + (update.BankName ?? "—"),
            "رقم الحساب: " + (update.AccountNumber ?? "—"),
            string.Empty,
            "لا تتغير القيود السابقة ولا الرمز ولا النوع ولا الرصيد."
        };
        if (_editing.IsSystem)
            summary.Add("حساب نظام: اسمه في دفتر اليومية يبقى كما هو.");
        return string.Join(Environment.NewLine, summary);
    }

    public FinancialAccountCreateRequest BuildCreateRequest() => new()
    {
        NameAr = _txtName.Text,
        Kind = SelectedKind,
        BankName = _txtBank.Enabled ? _txtBank.Text : null,
        AccountNumber = _txtNumber.Enabled ? _txtNumber.Text : null,
        Notes = _txtNotes.Text,
        OpeningBalanceMinor = OpeningBalanceMinor,
        CurrencyCode = CurrencyCode,
        ExchangeRate = _numRate.Value,
        AllowNegativeBalance = _chkNegative.Checked,
        ClientRequestId = ClientRequestId,
        ActingUserId = _actingUserId
    };

    public FinancialAccountUpdateRequest BuildUpdateRequest() => new()
    {
        Id = _editing?.Id ?? string.Empty,
        NameAr = _txtName.Text,
        BankName = _txtBank.Enabled ? _txtBank.Text : null,
        AccountNumber = _txtNumber.Enabled ? _txtNumber.Text : null,
        Notes = _txtNotes.Text,
        ExpectedRowVersion = _editing?.RowVersion ?? 0,
        ActingUserId = _actingUserId
    };

    private void ConfigureDefaults(IReadOnlyList<FinancialAccount> existing)
    {
        var current = _editing?.DefaultPaymentMethod;
        _cmbDefault.Items.Add(current is null ? "بدون" : SalePaymentRules.DescribePaymentMethod(current));
        _cmbDefault.SelectedIndex = 0;
        _cmbDefault.Enabled = false;

        var reserved = existing
            .Where(a => a.IsActive && a.DefaultPaymentMethod is not null)
            .Select(a => $"• {SalePaymentRules.DescribePaymentMethod(a.DefaultPaymentMethod!)} ← {a.NameAr} ({a.AccountCode})")
            .ToList();
        var header = _editing is null
            ? "تعيين طريقة دفع افتراضية غير متاح للحسابات الجديدة في هذه المرحلة. الطرق محجوزة لحسابات النظام:"
            : "تغيير طريقة الدفع الافتراضية غير متاح في هذه المرحلة. الطرق المحجوزة:";
        _lblReserved.Text = "\u200F" + header + (reserved.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, reserved));
    }

    /// <summary>Foreign currency chosen for the account, or null for the base one.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? CurrencyCode
    {
        get => ExchangeUi.Selected(_cmbCurrency, _currencies);
        set => _cmbCurrency.SelectedIndex = value is null ? 0 : _currencies.ToList().FindIndex(c => CurrencyCatalog.Same(c.Symbol, value)) + 1;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal ExchangeRate { get => _numRate.Value; set => _numRate.Value = value; }

    private void FillKinds()
    {
        _cmbKind.Items.Clear();
        _cmbKind.Items.AddRange(_kindChoices.Select(k => (object)FinancialAccountKinds.DisplayName(k)).ToArray());
    }

    /// <summary>A foreign account can be a cashbox, needs a rate for its opening balance and never goes below zero.</summary>
    private void ApplyCurrency()
    {
        var foreign = CurrencyCode;
        var kind = SelectedKind;
        _kindChoices = foreign is null ? FinancialAccountRules.CreatableKinds : FinancialAccountRules.ForeignCreatableKinds;
        FillKinds();
        // Cash is offered only for foreign accounts; any other choice stays as it was.
        SelectedKind = _kindChoices.Contains(kind) ? kind : FinancialAccountKinds.Bank;
        _numRate.Visible = _lblRate.Visible = foreign is not null;
        if (foreign is not null)
        {
            _lblRate.Text = PopupStyle.Rtl($"سعر 1 {foreign} ({_currency}):");
            ExchangeUi.Set(_numRate, _lastRate(foreign) ?? 0);
            _chkNegative.Checked = false;
        }
        _chkNegative.Enabled = foreign is null;
        ApplyKindRules();
        UpdatePreview();
    }

    private long OpeningBaseMinor() =>
        CurrencyCode is null || OpeningBalanceMinor <= 0 ? OpeningBalanceMinor : ExchangeRules.ToBase(OpeningBalanceMinor, _numRate.Value);

    private void ApplyKindRules()
    {
        var supports = FinancialAccountRules.SupportsBankDetails(SelectedKind);
        _txtBank.Enabled = supports;
        _txtNumber.Enabled = supports;
        _txtBank.CueHint.CueHintText = supports ? string.Empty : "لا ينطبق على هذا النوع";
        _txtNumber.CueHint.CueHintText = supports ? string.Empty : "لا ينطبق على هذا النوع";
    }

    private void UpdatePreview()
    {
        if (_editing is not null)
        {
            PreviewValid = true;
            _lblPreview.Text = "\u200F" + (_editing.OpeningJournalEntryId is null
                ? "لا يوجد قيد افتتاحي لهذا الحساب، والتعديل لا يُنشئ قيوداً."
                : "القيد الافتتاحي مُرحَّل مسبقاً ولا يتغير بالتعديل.");
            return;
        }

        bool valid;
        string text;
        try
        {
            (valid, text) = FinancialAccountRules.DescribeOpeningEntry(_txtName.Text, OpeningBaseMinor(), _chkNegative.Checked, _currency);
        }
        catch (ArgumentException ex)
        {
            (valid, text) = (false, ex.Message);
        }
        PreviewValid = valid;
        _lblPreview.Text = "\u200F" + text;
        _lblPreview.ForeColor = valid ? AppTheme.PrimaryDark : AppTheme.Danger;
    }

    private void ShowError(string message) => _lblError.Text = "\u200F" + message;

    private static Label Caption(string text) => new()
    {
        Text = PopupStyle.Rtl(text + ":"),
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextMuted,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        Margin = new Padding(0, 4, 0, 4)
    };

    private static Label SectionTitle(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextPrimary,
        Dock = DockStyle.Fill,
        AutoSize = false,
        Height = AppTheme.FontBold(10.5f).Height + 10,
        TextAlign = ContentAlignment.BottomRight,
        RightToLeft = RightToLeft.No
    };

    private static Label Note(Label label, Color color, float size)
    {
        label.Font = AppTheme.FontRegular(size);
        label.ForeColor = color;
        label.AutoSize = true;
        label.MaximumSize = new Size(580, 0);
        label.Dock = DockStyle.Right;
        label.TextAlign = ContentAlignment.TopRight;
        label.RightToLeft = RightToLeft.No;
        label.Margin = new Padding(0, 2, 0, 6);
        label.BackColor = Color.White;
        return label;
    }
}
