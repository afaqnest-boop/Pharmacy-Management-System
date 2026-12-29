using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class CustomerDebtCollectionControl : UserControl, IRefreshableScreen
{
    private bool _restoringRtl;
    private bool _layingOut;
    private const int SectionGap = 10;

    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch = new();
    private readonly KryptonDataGridView _gridMatches = new();
    private readonly Label _lblCustomer = new();
    private readonly Label _lblOutstanding = new();
    private readonly Label _lblRemaining = new();
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly ForeignTender _tender;
    private readonly Label _amountCaption;
    private readonly Label _rateCaption;
    private readonly Panel _rateRow;
    private readonly KryptonComboBox _cmbMethod = new();
    private readonly KryptonComboBox _cmbAccount = new();
    private readonly Label _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
    private readonly List<PaymentAccountOption> _accounts = [];
    private CapturedGridPager _matchesPager = null!;
    private Panel _matchesHost = null!;
    private readonly KryptonButton _btnCollect = new() { Text = "تسجيل التحصيل" };
    private readonly List<Customer> _matches = [];
    private readonly Panel _stage;
    private readonly Panel _card;
    private readonly SummaryCard _summary;
    private readonly TableLayoutPanel _payment;
    private readonly Panel _accountRow;
    private readonly Panel _buttonRow;
    private readonly List<Label> _captions = [];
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

    /// <summary>Debt cleared in the base currency. Foreign money above the debt comes back as change.</summary>
    private long AppliedMinor
    {
        get
        {
            var value = _tender.ValueOf(Money.FromDecimal(_numAmount.Value), OutstandingMinor);
            return _tender.Active ? Math.Min(OutstandingMinor, value) : value;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? LastConfirmation { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? LastProceedPrompt { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SuppressDialogsForTests { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, bool>? ConfirmForTests { get; set; }

    // ---- layout probes for UI tests (all rectangles are in the control's coordinates) ----
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle CardBounds => RectOf(_card);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle AmountBounds => RectOf(_numAmount);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle MethodBounds => RectOf(_cmbMethod);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle AccountBounds => RectOf(_cmbAccount);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? FinancialAccountId => PaymentAccountUi.SelectedId(_cmbAccount, _accounts);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> AccountNames => _accounts.Select(a => a.NameAr).ToList();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle CollectButtonBounds => RectOf(_btnCollect);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle SummaryBounds => RectOf(_summary);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SummaryIsRtl => _summary.IsRtl && _lblRemaining.RightToLeft == RightToLeft.Yes;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SummaryFullyVisible => _summary.FullyVisible;
    /// <summary>Each caption sits to the right of its value (Arabic reading order), in both rows.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SummaryCaptionsRightOfValues => _summary.CaptionsRightOfValues;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string CustomerValueText => Clean(_lblCustomer.Text);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string OutstandingValueText => Clean(_lblOutstanding.Text);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> SummaryCaptionTexts => _summary.CaptionTexts;

    private static string Clean(string text) =>
        text.Replace("\u200F", "", StringComparison.Ordinal).Replace("\u202A", "", StringComparison.Ordinal).Replace("\u202C", "", StringComparison.Ordinal);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CaptionsAreRtl => _captions.All(label => label.RightToLeft == RightToLeft.Yes);
    /// <summary>Horizontal room between the search box edge and its placeholder text on each side.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Padding SearchTextPadding => _txtSearch.StateCommon.Content.Padding;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float SearchCueFontSize => _txtSearch.CueHint.Font.Size;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SearchCueFits =>
        TextRenderer.MeasureText(_txtSearch.CueHint.CueHintText, _txtSearch.CueHint.Font).Width
        + _txtSearch.StateCommon.Content.Padding.Horizontal + 8 <= _txtSearch.Width;

    private Rectangle RectOf(Control control) => RectangleToClient(control.RectangleToScreen(control.ClientRectangle));

    public CustomerDebtCollectionControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        // Side margins are applied by LayoutCard so they can respond to the available width.
        Padding = Padding.Empty;

        var stage = new PageScrollPanel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, RightToLeft = RightToLeft.No };
        _stage = stage;
        _card = new Panel
        {
            BackColor = Color.White,
            Padding = new Padding(24, 12, 24, 12),
            RightToLeft = RightToLeft.No
        };
        _stage.Controls.Add(_card);

        // ---- search ----
        var searchCaption = MakeCaption("ابحث باسم العميل أو الهاتف أو الرمز");
        searchCaption.Dock = DockStyle.Top;
        AppTheme.StyleTextBox(_txtSearch, 10.5f);
        _txtSearch.Dock = DockStyle.Top;
        _txtSearch.RightToLeft = RightToLeft.Yes;
        // Placeholder: regular weight, muted, reading edge on the right, clear of the rounded border.
        _txtSearch.CueHint.CueHintText = "ابحث باسم العميل أو الهاتف أو الرمز";
        _txtSearch.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtSearch.CueHint.Color1 = AppTheme.TextMuted;
        _txtSearch.CueHint.TextH = PaletteRelativeAlign.Near;
        _txtSearch.CueHint.Padding = new Padding(6, 0, 6, 0);
        _txtSearch.StateCommon.Content.Padding = new Padding(12, 6, 12, 6);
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
        _gridMatches.ReadOnly = true;
        AppTheme.StyleDataGrid(_gridMatches);
        AppTheme.UseHorizontalGridScroll(_gridMatches);
        stage.ForwardGridWheel(_gridMatches);
        _gridMatches.RowsAdded += (_, _) => RequestLayoutCard();
        _gridMatches.RowsRemoved += (_, _) => RequestLayoutCard();
        _gridMatches.RightToLeft = RightToLeft.Yes;
        _gridMatches.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridMatches.MultiSelect = false;
        AddColumn("Code", "الرمز", 20);
        AddColumn("Name", "العميل", 38);
        AddColumn("Phone", "الهاتف", 21);
        AddColumn("Debt", "الدين المستحق", 21);
        PopupStyle.PrepareGrid(_gridMatches, openOnDoubleClick: false);
        _gridMatches.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                SelectMatch(_matchesPager.AbsoluteIndex(e.RowIndex));
        };
        _gridMatches.VisibleChanged += (_, _) => LayoutCard();

        // ---- selected customer: a small card instead of free-floating labels ----
        StyleSummaryLabel(_lblCustomer, AppTheme.FontBold(11f), AppTheme.TextPrimary);
        StyleSummaryLabel(_lblOutstanding, AppTheme.FontBold(11.5f), AppTheme.PrimaryDark);
        _summary = new SummaryCard(_lblCustomer, _lblOutstanding) { Dock = DockStyle.Top };

        // ---- payment: amount and method share one row (RTL table: column 0 is the right edge) ----
        _tender = new ForeignTender(services);
        var amountCaption = _amountCaption = MakeCaption($"المبلغ المستلم ({_services.CurrentSettings.CurrencySymbol})");
        var methodCaption = MakeCaption("طريقة الدفع");
        _numAmount.DecimalPlaces = 2;
        _numAmount.Minimum = 0;
        _numAmount.Maximum = 1_000_000_000m;
        AppTheme.StyleNumeric(_numAmount, 12f);
        _cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        // Base size: a larger font gives the combo an intrinsic height taller than the amount field beside it.
        AppTheme.StyleCombo(_cmbMethod, 10.5f);
        _cmbMethod.RightToLeft = RightToLeft.No;
        _cmbMethod.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbMethod.MinimumSize = new Size(0, _cmbMethod.MinimumSize.Height);

        var fieldH = Math.Max(AppTheme.InputHeight(12f), 44);
        // Pin both heights: the combo otherwise picks its own taller height from the font after layout.
        _numAmount.MinimumSize = new Size(0, fieldH);
        _numAmount.MaximumSize = new Size(4096, fieldH);
        _cmbMethod.MinimumSize = new Size(0, fieldH);
        _cmbMethod.MaximumSize = new Size(4096, fieldH);
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshAccounts();
        _payment = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Height = amountCaption.Height + fieldH + 6
        };
        _payment.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        _payment.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        _payment.RowStyles.Add(new RowStyle(SizeType.Absolute, amountCaption.Height));
        _payment.RowStyles.Add(new RowStyle(SizeType.Absolute, fieldH + 6));
        foreach (var (control, column, row) in new (Control, int, int)[]
                 { (amountCaption, 0, 0), (_numAmount, 0, 1), (methodCaption, 1, 0), (_cmbMethod, 1, 1) })
        {
            control.Dock = DockStyle.Fill;
            control.Margin = column == 0 ? new Padding(0, 0, 8, 0) : new Padding(8, 0, 0, 0);
            _payment.Controls.Add(control, column, row);
        }

        var accountCaption = MakeCaption("الحساب المالي");
        AppTheme.StyleCombo(_cmbAccount, 10.5f);
        _cmbAccount.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbAccount.RightToLeft = RightToLeft.No;
        _cmbAccount.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbAccount.MinimumSize = new Size(0, fieldH);
        _cmbAccount.MaximumSize = new Size(4096, fieldH);
        _lblAccountIssue.Dock = DockStyle.Top;
        _accountRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = accountCaption.Height + fieldH + 6,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        accountCaption.Dock = DockStyle.Top;
        _cmbAccount.Dock = DockStyle.Top;
        _accountRow.Controls.Add(_cmbAccount);
        _accountRow.Controls.Add(accountCaption);

        _rateCaption = MakeCaption("سعر الصرف");
        _rateCaption.Dock = DockStyle.Top;
        _tender.Rate.Dock = DockStyle.Top;
        _tender.Rate.MinimumSize = new Size(0, fieldH);
        _tender.Rate.MaximumSize = new Size(4096, fieldH);
        _rateRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = _rateCaption.Height + fieldH + 6 + SectionGap,
            Padding = new Padding(0, SectionGap, 0, 0),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Visible = false
        };
        _rateRow.Controls.Add(_tender.Rate);
        _rateRow.Controls.Add(_rateCaption);
        _cmbAccount.SelectedIndexChanged += (_, _) => ApplyAccountCurrency();
        _numAmount.ValueChanged += (_, _) => DescribeForeign();
        _tender.Rate.ValueChanged += (_, _) =>
        {
            if (_numAmount.Value == 0)
                ExchangeUi.Set(_numAmount, Money.ToDecimal(_tender.AmountFor(OutstandingMinor)));
            DescribeForeign();
        };

        // ---- action: sized to its label, at the reading start, not stretched over the card ----
        AppTheme.StyleSuccessButton(_btnCollect, 10.5f);
        _btnCollect.Click += (_, _) => Collect();
        _buttonRow = new Panel { Dock = DockStyle.Top, Height = 46 + SectionGap * 2, BackColor = Color.White };
        _buttonRow.Padding = new Padding(0, SectionGap, 0, SectionGap);
        _buttonRow.Controls.Add(_btnCollect);
        _buttonRow.Resize += (_, _) => PlaceCollectButton();

        _lblRemaining.Dock = DockStyle.Top;
        _lblRemaining.Height = 36;
        _lblRemaining.Font = AppTheme.FontBold(11f);
        _lblRemaining.ForeColor = AppTheme.TextMuted;
        _lblRemaining.BackColor = Color.White;
        _lblRemaining.TextAlign = ContentAlignment.MiddleLeft;
        _lblRemaining.RightToLeft = RightToLeft.Yes;
        _lblRemaining.UseCompatibleTextRendering = false;
        KeepRtl(_lblRemaining);

        // Dock.Top stacks in reverse add order.
        _card.Controls.Add(_lblRemaining);
        _card.Controls.Add(_buttonRow);
        _card.Controls.Add(Spacer());
        _card.Controls.Add(_lblAccountIssue);
        _card.Controls.Add(_rateRow);
        _card.Controls.Add(_accountRow);
        _card.Controls.Add(Spacer());
        _card.Controls.Add(_payment);
        _card.Controls.Add(Spacer());
        _card.Controls.Add(_summary);
        _card.Controls.Add(Spacer());
        var matchesHost = new Panel { Dock = DockStyle.Top, BackColor = Color.White };
        _gridMatches.Dock = DockStyle.Fill;
        matchesHost.Controls.Add(_gridMatches);
        _matchesPager = CapturedGridPager.Attach(matchesHost, _gridMatches);
        _matchesHost = matchesHost;
        _card.Controls.Add(matchesHost);
        _card.Controls.Add(_txtSearch);
        _card.Controls.Add(searchCaption);
        Controls.Add(_stage);

        ClearSelection();
        RefreshAccounts();

        // PolishText and some resize paths flip labels back to LTR, which moves the colon and full stop to the wrong end.
        _stage.Resize += (_, _) => { RestoreRtl(); LayoutCard(); };
        HandleCreated += (_, _) => { RestoreRtl(); LayoutCard(); };
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
                return;
            RestoreRtl();
            LayoutCard();
        };
    }

    public void RefreshData()
    {
        if (_selected is not null)
            SelectCustomer(_selected.Id);
        else
            Search();
    }

    public bool ShowCustomer(string customerId)
    {
        if (_services.Customers.GetById(customerId) is not { DeletedAtUtc: null })
            return false;
        SelectCustomer(customerId);
        AttentionFlash.Figure(_lblOutstanding);
        return true;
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

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }

    public void CollectForTests()
    {
        SuppressDialogsForTests = true;
        ConfirmForTests ??= _ => true;
        Collect();
    }

    private static Panel Spacer() => new() { Dock = DockStyle.Top, Height = SectionGap, BackColor = Color.White };

    // AppTheme.PolishText forces labels to LTR; the Arabic phrases here need an RTL base direction.
    private void RestoreRtl()
    {
        if (_restoringRtl)
            return;
        _restoringRtl = true;
        try
        {
            foreach (var label in new[] { _lblRemaining }.Concat(_captions))
            {
                if (label.RightToLeft != RightToLeft.Yes)
                    label.RightToLeft = RightToLeft.Yes;
                if (label.TextAlign != ContentAlignment.MiddleLeft)
                    label.TextAlign = ContentAlignment.MiddleLeft;
                label.UseCompatibleTextRendering = false;
            }
            if (_payment.RightToLeft != RightToLeft.Yes)
                _payment.RightToLeft = RightToLeft.Yes;
            _summary?.RestoreRtl();
        }
        finally
        {
            _restoringRtl = false;
        }
    }

    private void KeepRtl(Label label)
    {
        label.RightToLeftChanged += (_, _) => RestoreRtl();
        label.TextAlignChanged += (_, _) => RestoreRtl();
    }

    /// <summary>Side margin for the available width: 16px on narrow screens, 24px from medium widths up.</summary>
    public static int SideMargin(int availableWidth) => availableWidth < 960 ? 16 : 24;

    /// <summary>The card fills the workspace width minus the balanced side margins.</summary>
    public static int CardWidth(int availableWidth) =>
        Math.Max(320, availableWidth - 2 * SideMargin(availableWidth));

    private void LayoutCard()
    {
        if (_stage is null || _card is null || _layingOut)
            return;
        _layingOut = true;
        try
        {
            // A scrollbar can appear or vanish while the card is resized, which changes the width; settle in a few passes.
            for (var pass = 0; pass < 3; pass++)
            {
                var available = _stage.ClientSize.Width;
                var availableHeight = _stage.ClientSize.Height;
                var margin = SideMargin(available);
                // Same breathing room on every side of the card (the bottom one also holds when the stage scrolls).
                if (_stage.AutoScrollMargin.Height != margin)
                    _stage.AutoScrollMargin = new Size(0, margin);
                var width = CardWidth(available);

                // Content height with the matches list showing every row of its page; any spare workspace height goes to that list.
                var matchesH = MatchesHostHeight();
                if (_matchesHost.Height != matchesH)
                    _matchesHost.Height = matchesH;
                var content = _card.Padding.Vertical + _card.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.Height);
                var workspace = availableHeight - 2 * margin;
                var height = Math.Max(content, workspace);
                if (_matchesHost.Visible && height > content)
                    _matchesHost.Height = matchesH + (height - content);
                _card.SetBounds(Math.Max(0, (available - width) / 2), margin, width, height);
                PlaceCollectButton();
                // AutoScroll only retires a stale scrollbar once it re-lays out.
                _stage.PerformLayout();
                if (_stage.ClientSize.Width == available && _stage.ClientSize.Height == availableHeight)
                    break;
            }
        }
        finally
        {
            _layingOut = false;
        }
    }

    /// <summary>Matches list height for the rows on the current page (up to ten) plus its pager.</summary>
    private int MatchesHostHeight() =>
        AppTheme.GridHeightForRows(_gridMatches, Math.Max(1, _gridMatches.Rows.GetRowCount(DataGridViewElementStates.Visible)), _matchesPager.Bar.Height);

    private bool _layoutCardQueued;

    private void RequestLayoutCard()
    {
        if (_layoutCardQueued || !IsHandleCreated)
            return;
        _layoutCardQueued = true;
        BeginInvoke(() =>
        {
            _layoutCardQueued = false;
            LayoutCard();
        });
    }

    private void PlaceCollectButton()
    {
        var font = _btnCollect.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        // Krypton renders Cairo wider than TextRenderer measures.
        var width = Math.Max(200, TextRenderer.MeasureText(_btnCollect.Text, font).Width + 72);
        width = Math.Min(width, Math.Max(120, _buttonRow.ClientSize.Width));
        var size = new Size(width, 46);
        _btnCollect.MinimumSize = _btnCollect.MaximumSize = Size.Empty;
        _btnCollect.Size = size;
        _btnCollect.MinimumSize = _btnCollect.MaximumSize = size;
        // Reading start in Arabic is the right edge.
        _btnCollect.Location = new Point(_buttonRow.ClientSize.Width - _buttonRow.Padding.Right - size.Width, _buttonRow.Padding.Top);
    }

    private void Search()
    {
        _matches.Clear();
        _gridMatches.Rows.Clear();
        var query = _txtSearch.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _matchesHost.Visible = false;
            _gridMatches.Visible = false;
            return;
        }

        _matches.AddRange(_services.CustomerAccounts.Search(query));
        var cur = _services.CurrentSettings.CurrencySymbol;
        foreach (var customer in _matches)
        {
            _gridMatches.Rows.Add(
                string.IsNullOrWhiteSpace(customer.Code) ? "—" : customer.Code,
                customer.Name,
                string.IsNullOrWhiteSpace(customer.Phone) ? "—" : customer.Phone,
                Money.Format(customer.BalanceMinor, cur));
        }
        _matchesPager.Capture(resetPage: true);
        _matchesHost.Visible = _matches.Count > 0;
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
        _lblCustomer.Text = "\u200F" + _selected.Name;
        _lblOutstanding.Text = Isolated(Money.Format(OutstandingMinor, cur));
        _lblRemaining.Text = OutstandingMinor > 0
            ? "\u200Fأدخل المبلغ المستلم ثم سجّل التحصيل."
            : "\u200Fلا يوجد دين مستحق على هذا العميل.";
        _lblRemaining.ForeColor = AppTheme.TextMuted;
        FillAmount();
        _btnCollect.Enabled = OutstandingMinor > 0;
        _matchesHost.Visible = false;
        _gridMatches.Visible = false;
        _summary.Selected = true;
    }

    private void FillAmount()
    {
        _numAmount.Maximum = _tender.Active ? 9_999_999_999m : Math.Max(0.01m, Money.ToDecimal(Math.Max(OutstandingMinor, 1)));
        ExchangeUi.Set(_numAmount, OutstandingMinor > 0 ? Money.ToDecimal(_tender.AmountFor(OutstandingMinor)) : 0);
        DescribeForeign();
    }

    /// <summary>A foreign account asks for the rate and takes the amount in its own currency.</summary>
    private void ApplyAccountCurrency()
    {
        if (!_tender.Bind(PaymentAccountUi.Selected(_cmbAccount, _accounts)))
            return;
        _rateRow.Visible = _tender.Active;
        _rateCaption.Text = _tender.RateCaption;
        _amountCaption.Text = _tender.AmountCaption("المبلغ المستلم");
        FillAmount();
        LayoutCard();
    }

    private void DescribeForeign()
    {
        if (!_tender.Active || _selected is null || OutstandingMinor <= 0)
            return;
        _lblRemaining.Text = _tender.Describe(Money.FromDecimal(_numAmount.Value), OutstandingMinor);
        _lblRemaining.Height = 60;
        _lblRemaining.ForeColor = AppTheme.PrimaryDark;
    }


    private void ClearSelection()
    {
        _selected = null;
        OutstandingMinor = 0;
        RemainingMinor = 0;
        _lblCustomer.Text = "\u200Fلم يتم اختيار عميل.";
        _lblOutstanding.Text = "—";
        _lblRemaining.Text = "";
        _btnCollect.Enabled = false;
        _matchesHost.Visible = false;
        _gridMatches.Visible = false;
        _summary.Selected = false;
    }

    private void Collect()
    {
        if (_busy || _selected is null)
            return;

        if (_tender.Active && _tender.Rate.Value <= 0)
        {
            Notify(_tender.RateMissing);
            return;
        }
        var amount = AppliedMinor;
        long? foreign = _tender.Active ? Money.FromDecimal(_numAmount.Value) : null;
        // The amount box refills after posting, so the text is taken now.
        var received = foreign is { } money
            ? $"{Money.Format(money, _tender.Currency)} (سعر الصرف {ExchangeRules.RateText(_tender.ExchangeRate)})"
            : Money.Format(amount, _services.CurrentSettings.CurrencySymbol);
        var change = foreign is { } tendered ? _tender.ValueOf(tendered, OutstandingMinor) - amount : 0;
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
        if (string.IsNullOrWhiteSpace(FinancialAccountId))
        {
            Notify(FinancialAccountPaymentRules.NoEligibleAccountMessage);
            return;
        }

        var cur = _services.CurrentSettings.CurrencySymbol;
        var remainingAfter = OutstandingMinor - amount;
        LastProceedPrompt =
            $"هل تريد تسجيل التحصيل؟\n" +
            $"العميل: {HumanIdRules.FormatNameWithCode(_selected.Name, _selected.Code)}\n" +
            $"المبلغ المستلم: {received}\n" +
            (foreign is null ? "" : $"يُخصم من الدين: {Money.Format(amount, cur)}\n") +
            (change > 0 ? $"الباقي للعميل: {Money.Format(change, cur)}\n" : "") +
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
            var accountId = FinancialAccountId;
            if (string.IsNullOrWhiteSpace(accountId))
            {
                Notify(FinancialAccountPaymentRules.NoEligibleAccountMessage);
                return;
            }

            _services.CustomerAccounts.CollectOutstandingDebt(
                _selected.Id,
                amount,
                MethodCode(),
                _services.RequireUserId(),
                clientRequestId: _clientRequestId,
                financialAccountId: accountId,
                foreignMinor: foreign,
                exchangeRate: _tender.ExchangeRate);
            _services.SyncCoordinator.NotifyLocalChange();
            _clientRequestId = Guid.NewGuid().ToString("D");
            SelectCustomer(_selected.Id);
            RemainingMinor = OutstandingMinor;
            _numAmount.Value = 0;
            cur = _services.CurrentSettings.CurrencySymbol;
            _lblRemaining.Text = $"\u200Fالدين المتبقي: {Money.Format(RemainingMinor, cur)}";
            _lblRemaining.ForeColor = RemainingMinor > 0 ? AppTheme.TextPrimary : AppTheme.Success;
            LastConfirmation =
                $"تم تسجيل التحصيل.\nالمبلغ المستلم: {received}\nالدين المتبقي: {Money.Format(RemainingMinor, cur)}";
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

    private void RefreshAccounts()
    {
        _accounts.Clear();
        _accounts.AddRange(PaymentAccountUi.Load(_services, MethodCode(), allowForeign: true));
        PaymentAccountUi.Fill(_cmbAccount, _accounts, _lblAccountIssue, enabled: true);
        if (_accountRow is not null)
            _accountRow.Height = Math.Max(_accountRow.Height, _cmbAccount.Height + 36);
        LayoutCard();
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

    private Label MakeCaption(string text)
    {
        var label = new Label
        {
            Text = "\u200F" + text,
            Height = Math.Max(AppTheme.CaptionHeight(10.5f), 30),
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft,
            RightToLeft = RightToLeft.Yes,
            UseCompatibleTextRendering = false,
            BackColor = Color.White
        };
        _captions.Add(label);
        KeepRtl(label);
        return label;
    }

    /// <summary>RLM on both sides keeps an amount such as "50.00 ر.ي" as one RTL unit next to its caption.</summary>
    private static string Isolated(string value) => "\u200F" + value + "\u200F";

    private static void StyleSummaryLabel(Label label, Font font, Color color)
    {
        label.Font = font;
        label.ForeColor = color;
        label.BackColor = Color.FromArgb(248, 250, 252);
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.RightToLeft = RightToLeft.Yes;
        label.UseCompatibleTextRendering = false;
        label.AutoSize = false;
    }

    private void AddColumn(string name, string header, float weight)
    {
        var index = _gridMatches.Columns.Add(name, header);
        _gridMatches.Columns[index].FillWeight = weight;
        _gridMatches.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    /// <summary>
    /// Selected-customer summary: compact two-column card (RTL caption on the right, value on the left) with a side
    /// accent that turns teal once a customer is chosen. Its height depends only on the fonts, never on the width.
    /// </summary>
    private sealed class SummaryCard : Panel
    {
        private static readonly string[] Captions = ["العميل", "الدين المستحق"];
        private readonly Label _customer;
        private readonly Label _outstanding;
        private readonly Label[] _captions;
        private readonly TableLayoutPanel _table;
        private bool _selected;
        private bool _restoring;

        public SummaryCard(Label customer, Label outstanding)
        {
            _customer = customer;
            _outstanding = outstanding;
            BackColor = Color.FromArgb(248, 250, 252);
            Padding = new Padding(14, 4, 18, 4);
            _captions = Captions.Select(text =>
            {
                var label = new Label { Text = "\u200F" + text + ":", AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
                StyleSummaryLabel(label, AppTheme.FontRegular(10.5f), AppTheme.TextMuted);
                return label;
            }).ToArray();
            customer.Dock = outstanding.Dock = DockStyle.Fill;
            customer.Margin = outstanding.Margin = new Padding(0);
            customer.AutoEllipsis = true;

            // RTL table: column 0 is the right edge.
            _table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                BackColor = BackColor,
                RightToLeft = RightToLeft.Yes,
                Margin = new Padding(0)
            };
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,
                _captions.Max(label => TextRenderer.MeasureText(label.Text, label.Font).Width) + 16));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            var rowH = new[] { customer, outstanding, _captions[0] }
                .Max(label => TextRenderer.MeasureText("أبجد 0.00", label.Font).Height) + 6;
            _table.RowStyles.Add(new RowStyle(SizeType.Absolute, rowH));
            _table.RowStyles.Add(new RowStyle(SizeType.Absolute, rowH));
            _table.Controls.Add(_captions[0], 0, 0);
            _table.Controls.Add(customer, 1, 0);
            _table.Controls.Add(_captions[1], 0, 1);
            _table.Controls.Add(outstanding, 1, 1);
            Controls.Add(_table);
            Height = Padding.Vertical + 2 * rowH;
            RestoreRtl();
            foreach (var label in _captions.Append(customer).Append(outstanding))
                KeepRtl(label);
        }

        public bool IsRtl => _table.RightToLeft == RightToLeft.Yes
            && _captions.Append(_customer).Append(_outstanding).All(label => label.RightToLeft == RightToLeft.Yes);

        public bool CaptionsRightOfValues =>
            _captions[0].Left > _customer.Left && _captions[1].Left > _outstanding.Left;

        public IReadOnlyList<string> CaptionTexts => _captions.Select(label => label.Text.Replace("\u200F", "", StringComparison.Ordinal)).ToList();

        public void RestoreRtl()
        {
            if (_restoring)
                return;
            _restoring = true;
            try
            {
                if (_table.RightToLeft != RightToLeft.Yes)
                    _table.RightToLeft = RightToLeft.Yes;
                // Under RTL, MiddleLeft draws at the right edge (captions) and MiddleRight at the left edge (values).
                foreach (var (label, align) in _captions.Select(c => (c, ContentAlignment.MiddleLeft))
                             .Append((_customer, ContentAlignment.MiddleRight))
                             .Append((_outstanding, ContentAlignment.MiddleRight)))
                {
                    if (label.RightToLeft != RightToLeft.Yes)
                        label.RightToLeft = RightToLeft.Yes;
                    if (label.TextAlign != align)
                        label.TextAlign = align;
                    label.UseCompatibleTextRendering = false;
                }
            }
            finally
            {
                _restoring = false;
            }
        }

        // AppTheme.PolishText can run after the screen is built (e.g. when MainForm re-polishes its pages); undo it at once.
        private void KeepRtl(Label label)
        {
            label.RightToLeftChanged += (_, _) => RestoreRtl();
            label.TextAlignChanged += (_, _) => RestoreRtl();
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get => _selected;
            set
            {
                _selected = value;
                _customer.ForeColor = value ? AppTheme.TextPrimary : AppTheme.TextMuted;
                _outstanding.ForeColor = value ? AppTheme.PrimaryDark : AppTheme.TextMuted;
                Invalidate();
            }
        }

        public bool FullyVisible =>
            _captions.All(Fits) && Fits(_customer) && Fits(_outstanding);

        private static bool Fits(Label label)
        {
            var size = TextRenderer.MeasureText(label.Text.Replace("\u200F", "", StringComparison.Ordinal), label.Font);
            return size.Width <= label.Width && size.Height <= label.Height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            using var accent = new SolidBrush(_selected ? AppTheme.Primary : AppTheme.InputBorder);
            e.Graphics.FillRectangle(accent, Width - 5, 0, 5, Height);
        }
    }
}
