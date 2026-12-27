using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Records a transfer between two active financial accounts with a live preview of the source balance.
/// The request ID is fixed per dialog so a retry after a failure cannot post a second transfer.
/// </summary>
public sealed class FinancialTransferForm : KryptonForm
{
    private readonly KryptonComboBox _cmbSource = new();
    private readonly KryptonComboBox _cmbDestination = new();
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly ExchangeFields _exchange;
    private readonly Label _capAmount = Caption("المبلغ");
    private readonly Label _capRate = Caption("سعر الصرف");
    private readonly Label _capReceived = Caption("المبلغ الداخل");
    private readonly KryptonDateTimePicker _dtDate = new();
    private readonly KryptonTextBox _txtReference = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly Label _lblPreview = new();
    private readonly Label _lblWarning = new();
    private readonly Label _lblError = new();
    private readonly KryptonButton _btnSave = new() { Text = "تنفيذ التحويل" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    private readonly List<FinancialAccount> _sources;
    private List<FinancialAccount> _destinations = [];
    private readonly FinancialTransferDateBounds _bounds;
    private readonly bool _cashboxOpened;
    private readonly string _currency;
    private readonly string _actingUserId;
    private readonly Func<FinancialTransferRequest, FinancialTransfer> _submit;

    public string ClientRequestId { get; } = Guid.NewGuid().ToString("D");
    public FinancialTransfer? Result { get; private set; }
    public int SubmitCount { get; private set; }
    public bool CanPost { get; private set; }
    public IReadOnlyList<string> SourceIds => _sources.Select(a => a.Id).ToList();
    public IReadOnlyList<string> DestinationIds => _destinations.Select(a => a.Id).ToList();
    public string PreviewText => _lblPreview.Text.TrimStart('\u200F');
    public string WarningText => _lblWarning.Text.TrimStart('\u200F');
    public string ErrorText => _lblError.Text.TrimStart('\u200F');
    public DateTime MinDate => _dtDate.MinDate;
    public DateTime MaxDate => _dtDate.MaxDate;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedSourceId
    {
        get => Source()?.Id;
        set => _cmbSource.SelectedIndex = _sources.FindIndex(a => a.Id == value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedDestinationId
    {
        get => Destination()?.Id;
        set => _cmbDestination.SelectedIndex = _destinations.FindIndex(a => a.Id == value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long AmountMinor
    {
        get => Money.FromDecimal(_numAmount.Value);
        set => _numAmount.Value = Math.Clamp(Money.ToDecimal(value), _numAmount.Minimum, _numAmount.Maximum);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DateTime TransferDate { get => _dtDate.Value.Date; set => _dtDate.Value = value.Date; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Reference { get => _txtReference.Text; set => _txtReference.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Notes { get => _txtNotes.Text; set => _txtNotes.Text = value; }

    public FinancialTransferForm(
        IReadOnlyList<FinancialAccount> accounts,
        string? preselectedSourceId,
        FinancialTransferDateBounds bounds,
        bool cashboxOpened,
        string currency,
        string actingUserId,
        Func<FinancialTransferRequest, FinancialTransfer> submit,
        Func<string, decimal?>? lastRate = null)
    {
        _exchange = new ExchangeFields(currency, lastRate ?? (_ => null));
        _sources = accounts.Where(a => a.IsActive).ToList();
        _bounds = bounds;
        _cashboxOpened = cashboxOpened;
        _currency = currency;
        _actingUserId = actingUserId;
        _submit = submit;

        Text = "تحويل بين الحسابات";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        foreach (var combo in new[] { _cmbSource, _cmbDestination })
        {
            AppTheme.StyleCombo(combo, 10.5f);
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            combo.Dock = DockStyle.Fill;
        }

        AppTheme.StyleNumeric(_numAmount, 10.5f);
        _numAmount.DecimalPlaces = 2;
        _numAmount.ThousandsSeparator = true;
        _numAmount.Minimum = 0m;
        _numAmount.Maximum = 999_999_999m;
        _numAmount.Dock = DockStyle.Fill;

        AppTheme.StyleDate(_dtDate, 10.5f);
        _dtDate.MaxDate = bounds.MaxDate.Date;
        _dtDate.MinDate = bounds.MinDate.Date <= bounds.MaxDate.Date ? bounds.MinDate.Date : bounds.MaxDate.Date;
        _dtDate.Value = bounds.MaxDate.Date;
        _dtDate.Dock = DockStyle.Fill;

        foreach (var box in new[] { _txtReference, _txtNotes })
        {
            AppTheme.StyleTextBox(box, 10.5f);
            box.RightToLeft = RightToLeft.Yes;
            box.Dock = DockStyle.Fill;
        }
        _txtReference.MaxLength = FinancialTransferRules.MaxReferenceLength;
        _txtNotes.MaxLength = FinancialTransferRules.MaxNotesLength;
        _txtNotes.Multiline = true;
        _txtNotes.Height = 64;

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
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150f));

        void AddField(string caption, Control input) => AddRow(Caption(caption), input);

        void AddRow(Label caption, Control input)
        {
            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            input.Margin = new Padding(0, 4, 8, 4);
            body.Controls.Add(input, 0, body.RowCount - 1);
            body.Controls.Add(caption, 1, body.RowCount - 1);
        }

        void AddWide(Control c)
        {
            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(c, 0, body.RowCount - 1);
            body.SetColumnSpan(c, 2);
        }

        AddField("من حساب", _cmbSource);
        AddField("إلى حساب", _cmbDestination);
        _exchange.Rate.Dock = _exchange.Converted.Dock = DockStyle.Fill;
        AddRow(_capAmount, _numAmount);
        AddRow(_capRate, _exchange.Rate);
        AddRow(_capReceived, _exchange.Converted);
        AddField("التاريخ", _dtDate);
        AddField("المرجع", _txtReference);
        AddField("ملاحظات", _txtNotes);
        AddWide(SectionTitle("معاينة القيد"));
        AddWide(Note(_lblPreview, AppTheme.PrimaryDark, 10.5f));
        AddWide(Note(_lblWarning, AppTheme.Danger, 10f));
        AddWide(Note(_lblError, AppTheme.Danger, 10f));

        _cmbSource.Items.AddRange(_sources.Select(a => (object)Describe(a)).ToArray());
        _cmbSource.SelectedIndexChanged += (_, _) => { FillDestinations(); UpdatePreview(); };
        _cmbDestination.SelectedIndexChanged += (_, _) => UpdatePreview();
        _numAmount.ValueChanged += (_, _) => UpdatePreview();
        _exchange.Changed += (_, _) => UpdatePreview();
        _dtDate.ValueChanged += (_, _) => UpdatePreview();

        var initial = _sources.FindIndex(a => a.Id == preselectedSourceId);
        _cmbSource.SelectedIndex = _sources.Count == 0 ? -1 : Math.Max(0, initial);
        FillDestinations();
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
        footer.Layout += (_, _) => _btnSave.Left = _btnCancel.Right + 10;

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        CancelButton = _btnCancel;
        AcceptButton = null;

        ClientSize = new Size(640, 720);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _numAmount.Focus();
        };
    }

    /// <summary>Validates, optionally confirms, then posts. Returns true when the dialog closed with OK.</summary>
    public bool Submit(bool askConfirmation)
    {
        _lblError.Text = string.Empty;
        UpdatePreview();
        if (!CanPost)
        {
            ShowError(WarningText.Length > 0 ? WarningText : FinancialTransferRules.AccountRequiredMessage);
            return false;
        }

        var request = BuildRequest();
        try
        {
            FinancialTransferRules.Validate(request, DateTime.Today);
        }
        catch (ArgumentException ex)
        {
            ShowError(ex.Message);
            return false;
        }

        if (askConfirmation)
        {
            var summary = string.Join(Environment.NewLine,
                "تأكيد التحويل:",
                $"من: {Source()!.NameAr}",
                $"إلى: {Destination()!.NameAr}",
                $"المبلغ: {Money.Format(request.AmountMinor, SourceSymbol)}"
                    + (request.ReceivedMinor is { } received ? $" ← {Money.Format(received, _exchange.ToSymbol)}" : ""),
                $"التاريخ: {TransferDate:yyyy-MM-dd}",
                string.Empty,
                EntryText(Source()!, Destination()!, request.AmountMinor),
                string.Empty,
                "لا يمكن تعديل التحويل بعد ترحيله، ويمكن عكسه فقط.");
            var answer = AppTheme.ShowRtlMessage(this, summary, "تأكيد", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return false;
        }

        try
        {
            SubmitCount++;
            Result = _submit(request);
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

    public FinancialTransferRequest BuildRequest() => new()
    {
        FromFinancialAccountId = Source()?.Id ?? string.Empty,
        ToFinancialAccountId = Destination()?.Id ?? string.Empty,
        AmountMinor = AmountMinor,
        ReceivedMinor = _exchange.ConvertedMinor,
        TransferDate = TransferDate,
        Reference = _txtReference.Text,
        Notes = _txtNotes.Text,
        ClientRequestId = ClientRequestId,
        ActingUserId = _actingUserId
    };

    private void FillDestinations()
    {
        var previous = Destination()?.Id;
        var source = Source();
        _destinations = _sources.Where(a => a.Id != source?.Id).ToList();
        _cmbDestination.Items.Clear();
        _cmbDestination.Items.AddRange(_destinations.Select(a => (object)Describe(a)).ToArray());
        var index = _destinations.FindIndex(a => a.Id == previous);
        _cmbDestination.SelectedIndex = index >= 0 ? index : -1;
    }

    private void UpdatePreview()
    {
        var source = Source();
        var destination = Destination();
        var amount = AmountMinor;
        BindExchange(source, destination, amount);
        string? warning;
        if (!_bounds.AccountingEnabled)
            warning = FinancialTransferRules.AccountingDisabledMessage;
        else if (source is null || destination is null)
            warning = FinancialTransferRules.AccountRequiredMessage;
        else if (amount <= 0)
            warning = FinancialTransferRules.AmountRequiredMessage;
        else if (!_cashboxOpened && (source.AccountCode == AccountCodes.Cash || destination.AccountCode == AccountCodes.Cash))
            warning = FinancialTransferRules.CashboxNotOpenedMessage;
        else if (_exchange.ConvertedMinor is <= 0)
            warning = ExchangeRules.RateRequiredMessage;
        else
            warning = FinancialTransferRules.NegativeBalanceError(source, amount, _currency);

        if (source is null)
        {
            _lblPreview.Text = string.Empty;
        }
        else
        {
            var lines = new List<string>
            {
                $"رصيد «{source.NameAr}» الحالي: {Money.Format(source.NativeBalanceMinor, SourceSymbol)}",
                $"الرصيد بعد التحويل: {Money.Format(source.NativeBalanceMinor - amount, SourceSymbol)}"
                    + (source.AllowNegativeBalance ? " (يسمح بالسالب)" : "")
            };
            if (destination is not null && amount > 0)
            {
                lines.Add(string.Empty);
                lines.Add(EntryText(source, destination, amount));
                if (ExchangeResult(source, destination, amount) is { Length: > 0 } result)
                    lines.Add(result);
            }
            _lblPreview.Text = "\u200F" + string.Join(Environment.NewLine, lines);
        }

        CanPost = warning is null;
        _lblWarning.Text = warning is null ? string.Empty : "\u200F" + warning;
        _btnSave.Enabled = CanPost;
    }

    private FinancialAccount? Source() =>
        _cmbSource.SelectedIndex >= 0 && _cmbSource.SelectedIndex < _sources.Count ? _sources[_cmbSource.SelectedIndex] : null;

    private FinancialAccount? Destination() =>
        _cmbDestination.SelectedIndex >= 0 && _cmbDestination.SelectedIndex < _destinations.Count ? _destinations[_cmbDestination.SelectedIndex] : null;

    private string Describe(FinancialAccount a) =>
        // The code of an added account is long and would push its balance out of the list.
        (a.IsForeign ? a.NameAr : $"{a.NameAr} ({FinancialAccountRules.DisplayCode(a.AccountCode)})")
            + $" — {Money.Format(a.NativeBalanceMinor, a.CurrencyCode ?? _currency)}";

    private string SourceSymbol => Source()?.CurrencyCode ?? _currency;

    /// <summary>Shows the rate and the received amount only when the two accounts differ in currency.</summary>
    private void BindExchange(FinancialAccount? source, FinancialAccount? destination, long amount)
    {
        _exchange.Bind(source?.CurrencyCode, destination is null ? source?.CurrencyCode : destination.CurrencyCode);
        _exchange.SetAmount(amount);
        var needed = _exchange.Needed;
        foreach (var control in new Control[] { _capRate, _exchange.Rate, _capReceived, _exchange.Converted })
            control.Visible = needed;
        _capAmount.Text = needed || source?.IsForeign == true ? PopupStyle.Rtl($"الخارج ({SourceSymbol}):") : "\u200Fالمبلغ:";
        if (!needed)
            return;
        _capRate.Text = PopupStyle.Rtl($"سعر 1 {_exchange.RateUnit}:");
        _capReceived.Text = PopupStyle.Rtl($"الداخل ({_exchange.ToSymbol}):");
    }

    private string EntryText(FinancialAccount source, FinancialAccount destination, long amount) => _exchange.ConvertedMinor is { } received
        ? $"مدين: {destination.NameAr} {Money.Format(received, _exchange.ToSymbol)}\nدائن: {source.NameAr} {Money.Format(amount, SourceSymbol)}"
        : FinancialTransferRules.DescribeEntry(source.NameAr, destination.NameAr, amount, SourceSymbol);

    /// <summary>Gain or loss against what the foreign money cost, known only when it turns into base money.</summary>
    private string? ExchangeResult(FinancialAccount source, FinancialAccount destination, long amount)
    {
        if (!source.IsForeign || destination.IsForeign || amount <= 0 || amount > source.ForeignBalanceMinor
            || _exchange.ConvertedMinor is not { } received || received <= 0)
            return null;
        var gain = received - ExchangeRules.CarryingValue(source.BalanceMinor, source.ForeignBalanceMinor, amount);
        return gain == 0 ? "بدون فرق صرف" : $"{(gain > 0 ? "ربح" : "خسارة")} فرق الصرف: {Money.Format(Math.Abs(gain), _currency)}";
    }

    public void SetRateForTests(decimal rate) => _exchange.Rate.Value = rate;
    public void SetReceivedForTests(decimal amount) => _exchange.Converted.Value = amount;

    private void ShowError(string message) => _lblError.Text = "\u200F" + message;

    private static Label Caption(string text) => new()
    {
        Text = "\u200F" + text + ":",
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

    internal static Label Note(Label label, Color color, float size)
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
