using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class CustomerDebtCollectionControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch = new();
    private readonly KryptonDataGridView _gridMatches = new();
    private readonly Label _lblCustomer = new();
    private readonly Label _lblOutstanding = new();
    private readonly Label _lblRemaining = new();
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly KryptonComboBox _cmbMethod = new();
    private readonly KryptonButton _btnCollect = new() { Text = "تسجيل التحصيل" };
    private readonly List<Customer> _matches = [];
    private Customer? _selected;
    private string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _busy;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int MatchCount => _matches.Count;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedCustomerId => _selected?.Id;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long OutstandingMinor { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long RemainingMinor { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StatusText => _lblRemaining.Text;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public decimal AmountValue => _numAmount.Value;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? LastConfirmation { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? LastProceedPrompt { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SuppressDialogsForTests { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, bool>? ConfirmForTests { get; set; }

    public CustomerDebtCollectionControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(24, 18, 24, 18),
            RightToLeft = RightToLeft.No
        };

        var caption = MakeCaption("\u200Fابحث باسم العميل أو الهاتف");
        caption.Dock = DockStyle.Top;
        _txtSearch.Dock = DockStyle.Top;
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.CueHint.CueHintText = "ابحث باسم العميل أو الهاتف";
        AppTheme.ProtectInputBorders(_txtSearch);
        _txtSearch.TextChanged += (_, _) => Search();
        _txtSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_matches.Count > 0)
                SelectMatch(0);
        };

        _gridMatches.Dock = DockStyle.Top;
        _gridMatches.Height = 160;
        _gridMatches.ReadOnly = true;
        AppTheme.StyleDataGrid(_gridMatches);
        _gridMatches.RightToLeft = RightToLeft.Yes;
        _gridMatches.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridMatches.MultiSelect = false;
        AddColumn("Name", "العميل", 50);
        AddColumn("Phone", "الهاتف", 25);
        AddColumn("Debt", "الدين المستحق", 25);
        _gridMatches.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                SelectMatch(e.RowIndex);
        };

        _lblCustomer.Dock = DockStyle.Top;
        _lblCustomer.Height = 36;
        _lblCustomer.TextAlign = ContentAlignment.MiddleRight;
        _lblCustomer.Font = AppTheme.FontBold(11f);
        _lblCustomer.ForeColor = AppTheme.TextPrimary;
        _lblCustomer.RightToLeft = RightToLeft.No;

        _lblOutstanding.Dock = DockStyle.Top;
        _lblOutstanding.Height = 36;
        _lblOutstanding.TextAlign = ContentAlignment.MiddleRight;
        _lblOutstanding.Font = AppTheme.FontBold(12f);
        _lblOutstanding.ForeColor = AppTheme.TextPrimary;
        _lblOutstanding.RightToLeft = RightToLeft.No;

        var amountCaption = MakeCaption($"\u200Fالمبلغ المستلم ({_services.CurrentSettings.CurrencySymbol})");
        amountCaption.Dock = DockStyle.Top;
        _numAmount.Dock = DockStyle.Top;
        _numAmount.DecimalPlaces = 2;
        _numAmount.Minimum = 0;
        _numAmount.Maximum = 1_000_000_000m;
        AppTheme.StyleNumeric(_numAmount, 12f);

        var methodCaption = MakeCaption("\u200Fطريقة الدفع");
        methodCaption.Dock = DockStyle.Top;
        _cmbMethod.Dock = DockStyle.Top;
        _cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        _cmbMethod.RightToLeft = RightToLeft.No;
        _cmbMethod.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;

        AppTheme.StyleSuccessButton(_btnCollect, 10.5f);
        _btnCollect.Dock = DockStyle.Top;
        _btnCollect.Height = 46;
        _btnCollect.Click += (_, _) => Collect();

        _lblRemaining.Dock = DockStyle.Top;
        _lblRemaining.Height = 40;
        _lblRemaining.TextAlign = ContentAlignment.MiddleRight;
        _lblRemaining.Font = AppTheme.FontBold(11f);
        _lblRemaining.ForeColor = AppTheme.TextMuted;
        _lblRemaining.RightToLeft = RightToLeft.No;

        // Dock.Top stacks in reverse add order.
        card.Controls.Add(_lblRemaining);
        card.Controls.Add(_btnCollect);
        card.Controls.Add(_cmbMethod);
        card.Controls.Add(methodCaption);
        card.Controls.Add(_numAmount);
        card.Controls.Add(amountCaption);
        card.Controls.Add(_lblOutstanding);
        card.Controls.Add(_lblCustomer);
        card.Controls.Add(_gridMatches);
        card.Controls.Add(_txtSearch);
        card.Controls.Add(caption);
        Controls.Add(card);

        ClearSelection();
    }

    public void RefreshData()
    {
        if (_selected is not null)
            SelectCustomer(_selected.Id);
        else
            Search();
    }

    public void SearchForTests(string query) => _txtSearch.Text = query ?? "";

    public void SelectMatchForTests(int index) => SelectMatch(index);

    public void SetAmountForTests(decimal amount) => _numAmount.Value = amount;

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

    public void CollectForTests()
    {
        SuppressDialogsForTests = true;
        ConfirmForTests ??= _ => true;
        Collect();
    }

    private void Search()
    {
        _matches.Clear();
        _gridMatches.Rows.Clear();
        var query = _txtSearch.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _gridMatches.Visible = false;
            return;
        }

        _matches.AddRange(_services.CustomerAccounts.Search(query));
        var cur = _services.CurrentSettings.CurrencySymbol;
        foreach (var customer in _matches)
        {
            _gridMatches.Rows.Add(
                customer.Name,
                string.IsNullOrWhiteSpace(customer.Phone) ? "—" : customer.Phone,
                Money.Format(customer.BalanceMinor, cur));
        }
        _gridMatches.Visible = _matches.Count > 0;
    }

    private void SelectMatch(int index)
    {
        if (index < 0 || index >= _matches.Count)
            return;
        SelectCustomer(_matches[index].Id);
    }

    private void SelectCustomer(string customerId)
    {
        var account = _services.CustomerAccounts.GetAccount(customerId);
        _selected = account.Customer;
        OutstandingMinor = CollectibleTotal(account);
        RemainingMinor = OutstandingMinor;
        var cur = _services.CurrentSettings.CurrencySymbol;
        _lblCustomer.Text = $"\u200Fالعميل: {_selected.Name}";
        _lblOutstanding.Text = $"\u200Fالدين المستحق: {Money.Format(OutstandingMinor, cur)}";
        _lblRemaining.Text = OutstandingMinor > 0
            ? "\u200Fأدخل المبلغ المستلم ثم سجّل التحصيل."
            : "\u200Fلا يوجد دين مستحق على هذا العميل.";
        _lblRemaining.ForeColor = AppTheme.TextMuted;
        _numAmount.Maximum = Math.Max(0.01m, Money.ToDecimal(Math.Max(OutstandingMinor, 1)));
        _numAmount.Value = OutstandingMinor > 0 ? Money.ToDecimal(OutstandingMinor) : 0;
        _btnCollect.Enabled = OutstandingMinor > 0;
        _gridMatches.Visible = false;
    }

    private void ClearSelection()
    {
        _selected = null;
        OutstandingMinor = 0;
        RemainingMinor = 0;
        _lblCustomer.Text = "\u200Fلم يتم اختيار عميل.";
        _lblOutstanding.Text = "\u200Fالدين المستحق: —";
        _lblRemaining.Text = "";
        _btnCollect.Enabled = false;
        _gridMatches.Visible = false;
    }

    private void Collect()
    {
        if (_busy || _selected is null)
            return;

        var amount = Money.FromDecimal(_numAmount.Value);
        if (amount <= 0)
        {
            Notify("مبلغ الدفعة يجب أن يكون أكبر من صفر.");
            return;
        }
        if (amount > OutstandingMinor)
        {
            Notify("مبلغ الدفعة أكبر من الدين المستحق.");
            return;
        }

        var cur = _services.CurrentSettings.CurrencySymbol;
        var remainingAfter = OutstandingMinor - amount;
        LastProceedPrompt =
            $"هل تريد تسجيل التحصيل؟\n" +
            $"العميل: {_selected.Name}\n" +
            $"المبلغ المستلم: {Money.Format(amount, cur)}\n" +
            $"طريقة الدفع: {SalePaymentRules.DescribePaymentMethod(MethodCode())}\n" +
            $"الدين المتبقي بعد التحصيل: {Money.Format(remainingAfter, cur)}";
        var accepted = ConfirmForTests?.Invoke(LastProceedPrompt)
            ?? AppTheme.ShowRtlMessage(
                this,
                LastProceedPrompt,
                "تأكيد التحصيل",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) == DialogResult.Yes;
        if (!accepted)
            return;

        _busy = true;
        try
        {
            _services.CustomerAccounts.CollectOutstandingDebt(
                _selected.Id,
                amount,
                MethodCode(),
                _services.RequireUserId(),
                clientRequestId: _clientRequestId);
            _services.SyncCoordinator.NotifyLocalChange();
            _clientRequestId = Guid.NewGuid().ToString("D");
            SelectCustomer(_selected.Id);
            RemainingMinor = OutstandingMinor;
            _numAmount.Value = 0;
            cur = _services.CurrentSettings.CurrencySymbol;
            _lblRemaining.Text = $"\u200Fالدين المتبقي: {Money.Format(RemainingMinor, cur)}";
            _lblRemaining.ForeColor = RemainingMinor > 0 ? AppTheme.TextPrimary : AppTheme.Success;
            LastConfirmation =
                $"تم تسجيل التحصيل.\nالمبلغ المستلم: {Money.Format(amount, cur)}\nالدين المتبقي: {Money.Format(RemainingMinor, cur)}";
            if (!SuppressDialogsForTests)
            {
                AppTheme.ShowRtlMessage(
                    this,
                    LastConfirmation,
                    "تحصيل ديون العملاء",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            Notify(ex.Message, "تعذر تسجيل التحصيل");
        }
        finally
        {
            _busy = false;
        }
    }

    private void Notify(string message, string caption = "تحصيل ديون العملاء")
    {
        if (SuppressDialogsForTests)
            return;
        AppTheme.ShowRtlMessage(this, message, caption);
    }

    private string MethodCode() => _cmbMethod.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        _ => PaymentMethods.Cash
    };

    private static long CollectibleTotal(CustomerAccount account)
    {
        var sales = account.OutstandingSales.Sum(sale => sale.CollectibleRemainingMinor);
        var opening = account.OpeningDebt?.RemainingMinor ?? 0;
        return sales + opening;
    }

    private static Label MakeCaption(string text) => new()
    {
        Text = text,
        Height = Math.Max(AppTheme.CaptionHeight(10.5f), 30),
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextPrimary,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White
    };

    private void AddColumn(string name, string header, float weight)
    {
        var index = _gridMatches.Columns.Add(name, header);
        _gridMatches.Columns[index].FillWeight = weight;
        _gridMatches.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
    }
}
