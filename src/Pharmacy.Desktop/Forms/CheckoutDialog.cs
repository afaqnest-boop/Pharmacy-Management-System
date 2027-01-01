using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CheckoutDialog : KryptonForm
{
    private readonly AppServices _services;
    private readonly long _netTotalMinor;
    private readonly string _currency;
    private readonly List<Customer> _customerMatches = [];
    private Customer? _selectedCustomer;
    private bool _loadingCustomer;
    private readonly KryptonTextBox _txtCustomerSearch;
    private readonly Label _lblSelectedCustomer;
    private readonly KryptonButton _btnWalkIn = new() { Text = "بدون حساب" };
    private readonly KryptonDataGridView _gridCustomerResults;
    private readonly Panel _customerResultsHost;
    private CapturedGridPager _customerPager = null!;
    private readonly KryptonComboBox _cmbPayment;
    private readonly KryptonComboBox _cmbAccount;
    private readonly Label _lblAccountIssue;
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly KryptonNumericUpDown _numPaid;
    private readonly ForeignTender _tender;
    private readonly Label _lblPaidCaption;
    private readonly Label _lblRateCaption;
    private readonly Panel _rateRow;
    private readonly Label _lblBalanceVal;
    private readonly Label _lblCreditWarning;
    private readonly KryptonCheckBox _chkDue = new() { Text = "\u200F\u00A0\u00A0تحديد موعد السداد (اختياري)", AutoSize = false };
    private readonly WesternDateField _dtDue = new() { Visible = false };
    private readonly Panel _dueRow;
    private readonly PageScrollPanel _body;
    private bool _owes;
    private readonly KryptonCheckBox _chkPrintReceipt;
    private readonly KryptonCheckBox _chkPreviewReceipt;
    private readonly KryptonButton _btnConfirm = new() { Text = "تأكيد البيع وحفظ الفاتورة" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly KryptonButton _btnQuickCustomer = new() { Text = "+ عميل" };

    public string? CustomerId => _selectedCustomer?.Id;

    public string CustomerName => _selectedCustomer?.Name ?? "";

    public int CustomerMatchCount => _customerMatches.Count;

    public void SearchCustomersForTests(string query)
    {
        _txtCustomerSearch.Text = query ?? "";
    }

    public void SelectCustomerMatchForTests(int index) => SelectCustomerMatch(index);

    public void ClearCustomerForTests() => ClearSelectedCustomer();

    public string PaymentMethod => _cmbPayment.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        _ => PaymentMethods.Cash
    };

    /// <summary>Amount received, valued in the base currency.</summary>
    public long PaidAmountMinor => _tender.ValueOf(Money.FromDecimal(_numPaid.Value), _netTotalMinor);

    /// <summary>Amount received in the account currency, when it is a foreign one.</summary>
    public long? ForeignTenderedMinor => _tender.Active && PaidAmountMinor > 0 ? Money.FromDecimal(_numPaid.Value) : null;

    public decimal ExchangeRate => _tender.ExchangeRate;

    /// <summary>Day the customer agreed to pay the rest. Null unless ticked and something is left.</summary>
    public DateTime? DueDate => _owes && _chkDue.Checked ? _dtDue.Value.Date : null;

    public bool OffersDueDateForTests => _owes;

    public void SetDueDateForTests(DateTime date)
    {
        _chkDue.Checked = true;
        _dtDue.Value = date;
    }

    public decimal PaidValueForTests => _numPaid.Value;

    public string BalanceTextForTests => _lblBalanceVal.Text;

    public (decimal Rate, bool Editable) RateForTests => (_tender.Rate.Value, _tender.Rate.Enabled);

    public string? FinancialAccountId => AppliedPaidMinor() > 0
        ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
        : null;

    public bool AccountSelectorEnabled => _cmbAccount.Enabled;

    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();

    public void SetPaymentMethodForTests(string method)
    {
        _cmbPayment.SelectedIndex = method switch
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

    public void SetPaidForTests(decimal amount) => _numPaid.Value = amount;

    public void ConfirmForTests() => ConfirmCheckout();

    /// <summary>Answers the over-limit confirmation in tests instead of showing a message box.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, DialogResult>? CreditConfirmHandlerForTests { get; set; }

    /// <summary>Answers the yes/no sale confirmation in tests instead of showing a message box.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, DialogResult>? SaleConfirmHandlerForTests { get; set; }

    public bool CreditWarningVisible => _lblCreditWarning.Visible;

    public string CreditWarningText => _lblCreditWarning.Text.TrimStart('\u200F');

    private CreditLimitCheck CurrentCreditCheck()
    {
        if (_selectedCustomer is null)
            return default;
        long remaining;
        try
        {
            remaining = SalePaymentRules.ComputeCheckoutPayment(_netTotalMinor, PaidAmountMinor, true, PaymentMethod).RemainingMinor;
        }
        catch (ArgumentException)
        {
            return default;
        }
        return CustomerCreditRules.Evaluate(_selectedCustomer.CreditLimitMinor, _selectedCustomer.BalanceMinor, remaining);
    }

    private bool CreditLimitBlocks =>
        CustomerCreditRules.NormalizeMode(_services.CurrentSettings.CreditLimitMode) == CustomerCreditRules.ModeBlock;

    private void UpdateCreditWarning()
    {
        var check = CurrentCreditCheck();
        _lblCreditWarning.Visible = check.Exceeds;
        _lblCreditWarning.Height = check.Exceeds ? 64 : 0;
        _lblCreditWarning.Text = check.Exceeds
            ? "\u200F" + (CreditLimitBlocks
                ? CustomerCreditRules.BlockedMessage(check, _currency)
                : CustomerCreditRules.WarningMessage(check, _currency))
            : "";
    }
    public bool ShouldPrintReceipt => _chkPrintReceipt.Checked;
    public bool ShouldPreviewOnly => _chkPreviewReceipt.Checked;

    public CheckoutDialog(AppServices services, long subtotalMinor, long discountMinor, long netTotalMinor, string currency)
    {
        _services = services;
        _netTotalMinor = netTotalMinor;
        _currency = currency;
        _tender = new ForeignTender(services);

        Text = "إتمام عملية البيع";
        Size = new Size(540, 840);
        MinimumSize = new Size(520, 740);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        using var amountFont = AppTheme.FontHeading(22f);
        using var captionFont = AppTheme.FontRegular(10.5f);
        var amountH = TextRenderer.MeasureText("100.00 ر.ي", amountFont).Height + 18;
        var captionH = TextRenderer.MeasureText("الصافي المطلوب دفعه", captionFont).Height + 12;

        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = captionH + amountH + 28,
            BackColor = AppTheme.Primary,
            Padding = new Padding(24, 12, 24, 16),
            RightToLeft = RightToLeft.No
        };
        // Absolute layout avoids Dock.Fill shrinking the amount line under the caption.
        var lblAmount = new Label
        {
            Text = "\u200F" + Money.Format(netTotalMinor, currency),
            Font = AppTheme.FontHeading(22f),
            ForeColor = Color.White,
            AutoSize = false,
            AutoEllipsis = false,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.No,
            BackColor = AppTheme.Primary
        };
        var lblCaption = new Label
        {
            Text = discountMinor > 0
                ? $"\u200Fالصافي بعد خصم {Money.Format(discountMinor, currency)} من {Money.Format(subtotalMinor, currency)}"
                : "\u200Fالصافي المطلوب دفعه",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.PrimaryLight,
            AutoSize = false,
            AutoEllipsis = false,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.No,
            BackColor = AppTheme.Primary
        };
        header.Controls.Add(lblCaption);
        header.Controls.Add(lblAmount);
        void LayoutHeader()
        {
            var w = Math.Max(40, header.ClientSize.Width - header.Padding.Horizontal);
            var x = header.Padding.Left;
            var y = header.Padding.Top;
            lblCaption.SetBounds(x, y, w, captionH);
            y += captionH + 4;
            lblAmount.SetBounds(x, y, w, amountH);
        }
        header.Resize += (_, _) => LayoutHeader();
        LayoutHeader();

        var body = new PageScrollPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(26, 16, 26, 12),
            RightToLeft = RightToLeft.No
        };

        _body = body;

        var customerRow = new Panel { Dock = DockStyle.Top, Height = AppTheme.InputHeight() + 8, Padding = new Padding(0, 0, 0, 0), RightToLeft = RightToLeft.No };
        _txtCustomerSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtCustomerSearch, 10.5f);
        _txtCustomerSearch.CueHint.CueHintText = "ابحث بالاسم أو الهاتف أو رمز العميل";
        AppShortcuts.MarkSearch(_txtCustomerSearch);
        _txtCustomerSearch.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtCustomerSearch);
        _txtCustomerSearch.TextChanged += (_, _) =>
        {
            if (_loadingCustomer)
                return;
            if (_selectedCustomer is not null
                && !string.Equals(_txtCustomerSearch.Text.Trim(), _selectedCustomer.Name, StringComparison.Ordinal))
            {
                _selectedCustomer = null;
                ShowSelectedCustomer();
                UpdateBalance();
            }
            SearchCustomers();
        };
        _txtCustomerSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_customerMatches.Count > 0)
                SelectCustomerMatch(0);
        };
        AppTheme.StyleSecondaryButton(_btnQuickCustomer, 9f);
        FitActionButton(_btnQuickCustomer, 40, 90);
        _btnQuickCustomer.Dock = DockStyle.Left;
        _btnQuickCustomer.Click += (_, _) => QuickAddCustomer();
        customerRow.Controls.Add(_txtCustomerSearch);
        customerRow.Controls.Add(_btnQuickCustomer);
        AddLabeledPanel(body, "\u200Fالعميل — ابحث بالاسم أو الرمز. إلزامي للدفع الجزئي أو الآجل", customerRow, AppTheme.CaptionHeight() + AppTheme.InputHeight() + 20);

        var selectedRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40,
            Padding = new Padding(0, 0, 0, 4),
            RightToLeft = RightToLeft.No
        };
        _lblSelectedCustomer = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextMuted,
            AutoEllipsis = false,
            BackColor = Color.White
        };
        AppTheme.StyleSecondaryButton(_btnWalkIn, 9f);
        FitActionButton(_btnWalkIn, 32, 100);
        _btnWalkIn.Dock = DockStyle.Left;
        _btnWalkIn.Click += (_, _) => ClearSelectedCustomer();
        selectedRow.Controls.Add(_lblSelectedCustomer);
        selectedRow.Controls.Add(_btnWalkIn);
        body.Controls.Add(selectedRow);
        selectedRow.BringToFront();

        _gridCustomerResults = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_gridCustomerResults);
        AppTheme.UseHorizontalGridScroll(_gridCustomerResults);
        body.ForwardGridWheel(_gridCustomerResults);
        _gridCustomerResults.RightToLeft = RightToLeft.Yes;
        _gridCustomerResults.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCustomerResults.MultiSelect = false;
        AddCustomerResultColumn("Code", "الرمز", 22);
        AddCustomerResultColumn("Name", "العميل", 38);
        AddCustomerResultColumn("Phone", "الهاتف", 22);
        AddCustomerResultColumn("Balance", "الدين", 18);
        PopupStyle.PrepareGrid(_gridCustomerResults, openOnDoubleClick: false);
        _gridCustomerResults.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                SelectCustomerMatch(_customerPager.AbsoluteIndex(e.RowIndex));
        };
        _gridCustomerResults.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _gridCustomerResults.CurrentRow is not null)
            {
                e.Handled = true;
                SelectCustomerMatch(_customerPager.AbsoluteIndex(_gridCustomerResults.CurrentRow.Index));
            }
        };
        _customerResultsHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = 0,
            Visible = false,
            Padding = new Padding(0, 0, 0, 8),
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };
        _customerResultsHost.Controls.Add(_gridCustomerResults);
        _customerPager = CapturedGridPager.Attach(_customerResultsHost, _gridCustomerResults);
        _customerPager.PageChanged += (_, _) =>
        {
            _customerResultsHost.Height = CustomerResultsHeight(Math.Max(1, _gridCustomerResults.Rows.Count));
        };
        body.Controls.Add(_customerResultsHost);
        _customerResultsHost.BringToFront();
        ShowSelectedCustomer();

        _cmbPayment = new KryptonComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbPayment.Items.Add("نقدي (كاش)");
        _cmbPayment.Items.Add("بطاقة / دفع إلكتروني");
        _cmbPayment.Items.Add("تحويل بنكي");
        _cmbPayment.Items.Add("أخرى");
        AppTheme.StyleCombo(_cmbPayment);
        _cmbPayment.SelectedIndex = 0;
        _cmbPayment.SelectedIndexChanged += (_, _) => RefreshAccounts();
        AddLabeledControl(body, "\u200Fطريقة الدفع", _cmbPayment, AppTheme.CaptionHeight() + AppTheme.InputHeight() + 18);

        _cmbAccount = new KryptonComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        AppTheme.StyleCombo(_cmbAccount);
        AddLabeledControl(body, "\u200Fالحساب المالي", _cmbAccount, AppTheme.CaptionHeight() + AppTheme.InputHeight() + 18);
        _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
        _lblAccountIssue.Dock = DockStyle.Top;
        body.Controls.Add(_lblAccountIssue);
        _lblAccountIssue.BringToFront();

        _numPaid = new KryptonNumericUpDown
        {
            Dock = DockStyle.Top,
            DecimalPlaces = 2,
            Maximum = 10_000_000m,
            Minimum = 0m,
            Value = Money.ToDecimal(netTotalMinor)
        };
        AppTheme.StyleNumeric(_numPaid, 12f);
        _numPaid.StateCommon.Content.Font = AppTheme.FontBold(12f);
        _tender.Rate.Dock = DockStyle.Top;
        (_rateRow, _lblRateCaption) = AddLabeledControl(body, "", _tender.Rate, AppTheme.CaptionHeight() + AppTheme.InputHeight() + 18);
        _rateRow.Visible = false;
        (_, _lblPaidCaption) = AddLabeledControl(body, $"\u200Fالمبلغ المستلم ({currency})", _numPaid, AppTheme.CaptionHeight() + AppTheme.InputHeight() + 18);

        var balancePanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 56,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(12, 10, 12, 10),
            RightToLeft = RightToLeft.No
        };
        // One label — split Dock.Right/Fill was clipping the amount.
        _lblBalanceVal = new Label
        {
            Text = "\u200Fمدفوعة بالكامل",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.Success,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            Padding = new Padding(4, 2, 4, 2)
        };
        balancePanel.Controls.Add(_lblBalanceVal);
        body.Controls.Add(balancePanel);
        balancePanel.BringToFront();

        // Shown only while the customer still owes something.
        _dtDue.MinDate = DateTime.Today;
        _dtDue.Value = DateTime.Today.AddDays(30);
        AppTheme.StyleCheck(_chkDue, 10.5f);
        _chkDue.RightToLeft = RightToLeft.No;
        _chkDue.CheckPosition = VisualOrientation.Right;
        _chkDue.CheckedChanged += (_, _) => _dtDue.Visible = _chkDue.Checked;
        _chkDue.Dock = DockStyle.Fill;
        _dtDue.Dock = DockStyle.Left;
        _dtDue.Width += 24;
        _dueRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = _dtDue.Height + 12,
            Padding = new Padding(0, 8, 0, 4),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Visible = false
        };
        _dueRow.Controls.Add(_chkDue);
        _dueRow.Controls.Add(_dtDue);
        new ToolTip().SetToolTip(_chkDue, "\u200Fيصل إشعار قبل الموعد بيوم وفي يوم السداد.");
        body.Controls.Add(_dueRow);
        _dueRow.BringToFront();

        _lblCreditWarning = new Label
        {
            Dock = DockStyle.Top,
            Height = 0,
            Visible = false,
            Font = AppTheme.FontBold(10f),
            ForeColor = Color.White,
            BackColor = AppTheme.SidebarBg,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            Padding = new Padding(10, 4, 10, 4),
            AccessibleRole = AccessibleRole.Alert,
            AccessibleName = "تنبيه حد الائتمان"
        };
        body.Controls.Add(_lblCreditWarning);
        _lblCreditWarning.BringToFront();

        var checkH = Math.Max(AppTheme.CaptionHeight(10.5f), 36);
        var printWrap = new Panel
        {
            Dock = DockStyle.Top,
            Height = (checkH * 2) + 24,
            Padding = new Padding(0, 12, 0, 4),
            RightToLeft = RightToLeft.No
        };
        _chkPrintReceipt = new KryptonCheckBox
        {
            Text = "إصدار الفاتورة المختصرة بعد الحفظ",
            Checked = true,
            Dock = DockStyle.Top,
            Height = checkH,
            RightToLeft = RightToLeft.No
        };
        _chkPreviewReceipt = new KryptonCheckBox
        {
            Text = "معاينة الفاتورة على الشاشة قبل الطباعة",
            Checked = true,
            Dock = DockStyle.Top,
            Height = checkH,
            RightToLeft = RightToLeft.No
        };
        AppTheme.StyleCheck(_chkPrintReceipt);
        AppTheme.StyleCheck(_chkPreviewReceipt);
        PolishCheck(_chkPrintReceipt);
        PolishCheck(_chkPreviewReceipt);
        printWrap.Controls.Add(_chkPreviewReceipt);
        printWrap.Controls.Add(_chkPrintReceipt);
        body.Controls.Add(printWrap);
        printWrap.BringToFront();

        const int btnH = 46;
        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = btnH + 32,
            BackColor = Color.White,
            Padding = new Padding(26, 14, 26, 14),
            RightToLeft = RightToLeft.No
        };

        AppTheme.StyleSuccessButton(_btnConfirm, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        FitActionButton(_btnConfirm, btnH, 220);
        FitActionButton(_btnCancel, btnH, 110);
        _btnConfirm.Click += (_, _) => ConfirmCheckout();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(_btnCancel);
        footer.Controls.Add(_btnConfirm);
        footer.Resize += (_, _) =>
        {
            _btnConfirm.Location = new Point(footer.ClientSize.Width - footer.Padding.Right - _btnConfirm.Width, footer.Padding.Top);
            _btnCancel.Location = new Point(_btnConfirm.Left - 10 - _btnCancel.Width, footer.Padding.Top);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        host.Controls.Add(header);

        _numPaid.ValueChanged += (_, _) => UpdateBalance();
        _cmbAccount.SelectedIndexChanged += (_, _) => ApplyAccountCurrency();
        _tender.Rate.ValueChanged += (_, _) =>
        {
            // Nothing could be suggested before the rate was known.
            if (_numPaid.Value == 0)
                _numPaid.Value = Money.ToDecimal(_tender.AmountFor(_netTotalMinor));
            UpdateBalance();
        };
        UpdateBalance();
        RefreshAccounts();

        AcceptButton = _btnConfirm;
        CancelButton = _btnCancel;
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            FitActionButton(_btnConfirm, btnH, 220);
            FitActionButton(_btnCancel, btnH, 110);
            FitActionButton(_btnQuickCustomer, 40, 90);
            FitActionButton(_btnWalkIn, 32, 100);
            UpdateBalance();
            RefreshAccounts();
            _numPaid.Focus();
        };
    }

    private void SearchCustomers()
    {
        _customerMatches.Clear();
        _gridCustomerResults.Rows.Clear();
        var query = _txtCustomerSearch.Text.Trim();
        if (string.IsNullOrWhiteSpace(query) || _selectedCustomer is not null)
        {
            HideCustomerResults();
            return;
        }

        var normalizedQuery = HumanIdRules.NormalizeSearchQuery(query);
        _customerMatches.AddRange(
            _services.CustomerAccounts.Search(query)
                .Where(c =>
                    c.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    HumanIdRules.MatchesCode(c.Code, query, HumanIdRules.CustomerPrefix) ||
                    (!string.IsNullOrWhiteSpace(c.Phone) && (
                        c.Phone.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Phone.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)))));
        foreach (var customer in _customerMatches)
        {
            _gridCustomerResults.Rows.Add(
                string.IsNullOrWhiteSpace(customer.Code) ? "—" : customer.Code,
                customer.Name,
                string.IsNullOrWhiteSpace(customer.Phone) ? "—" : customer.Phone,
                Money.Format(customer.BalanceMinor, _currency));
        }

        _customerPager.Capture(resetPage: true);
        var hasMatches = _customerMatches.Count > 0;
        _customerResultsHost.Visible = hasMatches;
        var rows = Math.Clamp(_gridCustomerResults.Rows.Count, 1, GridPaging.PageSize);
        _customerResultsHost.Height = hasMatches ? CustomerResultsHeight(rows) : 0;
    }

    /// <summary>Results list showing <paramref name="rows"/> complete rows plus its pager, with no vertical grid scrollbar.</summary>
    private int CustomerResultsHeight(int rows) =>
        AppTheme.GridHeightForRows(_gridCustomerResults, rows, _customerPager.Bar.Height) + _customerResultsHost.Padding.Vertical;

    private void SelectCustomerMatch(int index)
    {
        if (index < 0 || index >= _customerMatches.Count)
            return;
        ApplySelectedCustomer(_customerMatches[index]);
        UpdateBalance();
    }

    private void ApplySelectedCustomer(Customer customer)
    {
        _selectedCustomer = customer;
        _loadingCustomer = true;
        _txtCustomerSearch.Text = customer.Name;
        _loadingCustomer = false;
        HideCustomerResults();
        ShowSelectedCustomer();
    }

    private void ClearSelectedCustomer()
    {
        _selectedCustomer = null;
        _loadingCustomer = true;
        _txtCustomerSearch.Clear();
        _loadingCustomer = false;
        HideCustomerResults();
        ShowSelectedCustomer();
        UpdateBalance();
    }

    private void ShowSelectedCustomer()
    {
        _lblSelectedCustomer.Text = _selectedCustomer is null
            ? "\u200Fزبون نقدي بدون حساب"
            : $"\u200Fالعميل المحدد: {HumanIdRules.FormatNameWithCode(_selectedCustomer.Name, _selectedCustomer.Code)}"
              + (_selectedCustomer.CreditLimitMinor > 0
                  ? $" · حد الائتمان {Money.Format(_selectedCustomer.CreditLimitMinor, _currency)}"
                  : "");
    }

    private void HideCustomerResults()
    {
        _customerMatches.Clear();
        _gridCustomerResults.Rows.Clear();
        _customerResultsHost.Visible = false;
        _customerResultsHost.Height = 0;
    }

    private void AddCustomerResultColumn(string name, string header, float weight)
    {
        var index = _gridCustomerResults.Columns.Add(name, header);
        _gridCustomerResults.Columns[index].FillWeight = weight;
        _gridCustomerResults.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void QuickAddCustomer()
    {
        using var dlg = new CustomerEditorForm(_services);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SavedCustomer is null)
            return;
        ApplySelectedCustomer(dlg.SavedCustomer);
        UpdateBalance();
    }

    private static (Panel Row, Label Caption) AddLabeledControl(Panel parent, string label, Control control, int height)
    {
        var wrap = new Panel { Dock = DockStyle.Top, Height = height, Padding = new Padding(0, 0, 0, 8), RightToLeft = RightToLeft.No };
        var lbl = new Label
        {
            Text = label,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = Math.Max(AppTheme.CaptionHeight(10.5f), 30),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            Padding = new Padding(2, 2, 2, 2),
            BackColor = Color.White
        };
        wrap.Controls.Add(control);
        wrap.Controls.Add(lbl);
        parent.Controls.Add(wrap);
        wrap.BringToFront();
        return (wrap, lbl);
    }

    /// <summary>A foreign account asks for the rate and takes the amount in its own currency.</summary>
    private void ApplyAccountCurrency()
    {
        if (!_tender.Bind(PaymentAccountUi.Selected(_cmbAccount, _accounts)))
            return;
        _rateRow.Visible = _tender.Active;
        _lblRateCaption.Text = _tender.RateCaption;
        _lblPaidCaption.Text = _tender.AmountCaption("المبلغ المستلم");
        _numPaid.Value = Money.ToDecimal(_tender.AmountFor(_netTotalMinor));
        UpdateBalance();
    }

    private static void AddLabeledPanel(Panel parent, string label, Control control, int height)
    {
        var wrap = new Panel { Dock = DockStyle.Top, Height = height, Padding = new Padding(0, 0, 0, 8), RightToLeft = RightToLeft.No };
        var lbl = new Label
        {
            Text = label,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = Math.Max(AppTheme.CaptionHeight(10.5f), 30),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            Padding = new Padding(2, 2, 2, 2),
            BackColor = Color.White
        };
        control.Dock = DockStyle.Fill;
        wrap.Controls.Add(control);
        wrap.Controls.Add(lbl);
        parent.Controls.Add(wrap);
        wrap.BringToFront();
    }

    private static void PolishCheck(KryptonCheckBox check)
    {
        foreach (var state in new[] { check.StateCommon, check.StateNormal })
        {
            state.ShortText.Trim = PaletteTextTrim.Hide;
            state.ShortText.TextH = PaletteRelativeAlign.Far;
            state.ShortText.TextV = PaletteRelativeAlign.Center;
        }
        check.Padding = new Padding(6, 6, 6, 6);
        check.MinimumSize = new Size(0, Math.Max(AppTheme.CaptionHeight(10.5f), 36));
    }

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(
            btn.Text,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        var pad = new Padding(18, 6, 18, 6);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 28);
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

    private void UpdateBalance()
    {
        _owes = false;
        try
        {
            var totals = SalePaymentRules.ComputeCheckoutPayment(_netTotalMinor, PaidAmountMinor, CustomerId is not null, PaymentMethod);
            _owes = CustomerId is not null && totals.RemainingMinor > 0;
            if (totals.ChangeMinor > 0)
            {
                _lblBalanceVal.Text = $"\u200Fالباقي للعميل: {Money.Format(totals.ChangeMinor, _currency)}";
                _lblBalanceVal.ForeColor = AppTheme.Success;
            }
            else if (totals.RemainingMinor > 0)
            {
                _lblBalanceVal.Text =
                    $"\u200Fمستحق على العميل: {Money.Format(totals.RemainingMinor, _currency)}" +
                    $"  —  {SalePaymentRules.DescribePaymentStatus(totals.PaymentStatus)}";
                _lblBalanceVal.ForeColor = AppTheme.Danger;
            }
            else
            {
                _lblBalanceVal.Text = "\u200Fمدفوعة بالكامل";
                _lblBalanceVal.ForeColor = AppTheme.Success;
            }
        }
        catch (ArgumentException ex)
        {
            _lblBalanceVal.Text = "\u200F" + ex.Message;
            _lblBalanceVal.ForeColor = AppTheme.Danger;
        }
        if (_tender.Active && _tender.Rate.Value <= 0)
        {
            _lblBalanceVal.Text = PopupStyle.Rtl(_tender.RateMissing);
            _lblBalanceVal.ForeColor = AppTheme.Danger;
        }

        var newDebt = _owes && !_dueRow.Visible;
        _dueRow.Visible = _owes;
        UpdateCreditWarning();
        UpdateAccountAvailability();
        // After this change is laid out, when the new rows have their places.
        if (newDebt && IsHandleCreated)
            BeginInvoke(ShowDebtFields);
    }

    /// <summary>What a debt adds sits under the amount, below the edge of the page until it is scrolled.</summary>
    private void ShowDebtFields()
    {
        var last = _lblCreditWarning.Visible ? _lblCreditWarning : (Control)_dueRow;
        var hidden = last.Bottom + 8 - _body.ClientSize.Height;
        if (hidden > 0)
            _body.ScrollBy(hidden);
    }

    private long AppliedPaidMinor()
    {
        try
        {
            return SalePaymentRules.ComputeCheckoutPayment(_netTotalMinor, PaidAmountMinor, CustomerId is not null, PaymentMethod).AppliedPaidMinor;
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }

    private void RefreshAccounts()
    {
        if (_cmbAccount is null)
            return;
        var needsAccount = AppliedPaidMinor() > 0 || _tender.Active;
        _accounts.Clear();
        if (needsAccount)
            _accounts.AddRange(PaymentAccountUi.Load(_services, PaymentMethod, allowForeign: true));
        PaymentAccountUi.Fill(_cmbAccount, _accounts, _lblAccountIssue, needsAccount);
    }

    private void UpdateAccountAvailability()
    {
        if (_cmbAccount is null)
            return;
        var needsAccount = AppliedPaidMinor() > 0 || _tender.Active;
        if (!needsAccount)
        {
            _cmbAccount.Enabled = false;
            _lblAccountIssue.Visible = false;
            _lblAccountIssue.Height = 0;
            return;
        }

        if (_accounts.Count == 0)
            RefreshAccounts();
        else
            _cmbAccount.Enabled = true;
    }

    private void ConfirmCheckout()
    {
        if (_tender.Active && _tender.Rate.Value <= 0 && (_numPaid.Value > 0 || CustomerId is null))
        {
            AppTheme.ShowRtlMessage(this, _tender.RateMissing, "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            _ = SalePaymentRules.ComputeCheckoutPayment(_netTotalMinor, PaidAmountMinor, CustomerId is not null, PaymentMethod);
        }
        catch (ArgumentException ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (CustomerId is null) _txtCustomerSearch.Focus();
            else _numPaid.Focus();
            return;
        }

        if (AppliedPaidMinor() > 0 && string.IsNullOrWhiteSpace(FinancialAccountId))
        {
            AppTheme.ShowRtlMessage(this, FinancialAccountPaymentRules.NoEligibleAccountMessage, "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _cmbAccount.Focus();
            return;
        }

        var credit = CurrentCreditCheck();
        if (credit.Exceeds)
        {
            if (CreditLimitBlocks)
            {
                var blocked = CustomerCreditRules.BlockedMessage(credit, _currency);
                if (CreditConfirmHandlerForTests is { } notify)
                    notify(blocked);
                else
                    AppTheme.ShowRtlMessage(this, blocked, "تجاوز حد الائتمان", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _numPaid.Focus();
                return;
            }

            var question = CustomerCreditRules.WarningMessage(credit, _currency) + "\nهل تريد إتمام البيع رغم ذلك؟";
            var answer = CreditConfirmHandlerForTests?.Invoke(question)
                ?? AppTheme.ShowRtlMessage(this, question, "تجاوز حد الائتمان", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
            {
                _numPaid.Focus();
                return;
            }
        }
        // The over-limit question above already asks whether to complete the sale.
        else if (!AskToCompleteSale())
        {
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    private bool AskToCompleteSale()
    {
        var received = Money.Format(Money.FromDecimal(_numPaid.Value), _tender.Currency ?? _currency);
        var question = "هل تريد إتمام البيع وحفظ الفاتورة؟\n\n"
            + $"صافي الفاتورة: {Money.Format(_netTotalMinor, _currency)}\n"
            + $"طريقة الدفع: {SalePaymentRules.DescribePaymentMethod(PaymentMethod)}\n"
            + $"المبلغ المستلم: {received}\n"
            + _lblBalanceVal.Text
            + (DueDate is { } due ? $"\nموعد السداد: {PopupStyle.Ltr(due.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture))}" : "");
        var answer = SaleConfirmHandlerForTests?.Invoke(question)
            ?? AppTheme.ShowRtlMessage(this, question, "تأكيد البيع", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        return answer == DialogResult.Yes;
    }
}
