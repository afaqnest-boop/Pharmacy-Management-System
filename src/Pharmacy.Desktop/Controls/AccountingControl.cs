using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class AccountingControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonComboBox _cmb = new();
    private readonly WesternDateField _dtFrom = new();
    private readonly WesternDateField _dtTo = new();
    private readonly WesternTimeField _tmFrom = new() { Value = DateTime.Today };
    private readonly WesternTimeField _tmTo = new() { Value = DateTime.Today.AddDays(1).AddMinutes(-1) };
    private readonly KryptonButton _btnShow = new() { Text = "عرض" };
    private readonly KryptonButton _btnExportReport = new() { Text = "تصدير التقرير" };
    private readonly KryptonButton _btnPrintReport = new() { Text = "طباعة التقرير" };
    private readonly KryptonDataGridView _grid = new();
    private readonly Label _summary = new();
    private readonly Label _reportEmpty = new();
    private readonly KryptonComboBox _cmbLedgerAccount = new();
    private readonly KryptonComboBox _cmbLedgerSource = new();
    private readonly KryptonTextBox _txtLedgerSearch = new();
    private readonly KryptonButton _btnExportLedger = new() { Text = "تصدير السجل" };
    private readonly KryptonButton _btnPrintLedger = new() { Text = "طباعة السجل" };
    private readonly KryptonButton _btnExportPeriod = new() { Text = "تصدير كشف الفترة" };
    private readonly KryptonButton _btnPrintPeriod = new() { Text = "طباعة كشف الفترة" };
    private readonly KryptonDataGridView _ledgerGrid = new();
    private readonly KryptonDataGridView _periodGrid = new();
    private readonly Label _periodEmpty = new();
    private readonly Label _ledgerEmpty = new();
    private readonly Label _sumOpening = new();
    private readonly Label _sumIn = new();
    private readonly Label _sumOut = new();
    private readonly Label _sumTransfers = new();
    private readonly Label _sumClosing = new();
    private readonly FinancialAccountsPanel _financialAccounts;
    private readonly FinancialTransfersPanel _transfers;
    private CapturedGridPager _pager = null!;
    private CapturedGridPager _ledgerPager = null!;
    private CapturedGridPager _periodPager = null!;
    private UnifiedLedgerResult _ledger = new();
    private string _reportSummaryLine = "";
    private string _ledgerSummaryLine = "";
    private string _periodSummaryLine = "";
    private bool _loadingAccounts;

    public const int LedgerTab = 1;
    public const int AccountsTab = 2;
    public const int TransfersTab = 3;
    public static readonly string[] TabTitles = ["التقارير المحاسبية", "السجل الموحد", "الحسابات المالية", "التحويلات"];
    public static readonly string[] ReportTitles =
    [
        "قائمة الدخل", "ميزان المراجعة", "كشف الصندوق", "المصروفات", "فحص السلامة",
        "دفتر الأستاذ", "ملخص الصندوق اليومي", "القنوات غير النقدية", "مسؤولية الموظفين", "فحص الأرصدة التشغيلي",
        "العملات وفروق الصرف"
    ];
    private readonly PharmacyTabHost _tabs;

    public void ShowTab(int index) => _tabs.SelectPage(index);

    public void ShowReport(int index)
    {
        _tabs.SelectPage(0);
        _cmb.SelectedIndex = index;
    }

    public bool ShowAccount(string accountId)
    {
        _tabs.SelectPage(AccountsTab);
        return _financialAccounts.ShowAccount(accountId);
    }

    /// <summary>False when the transfer is outside the period of the screen.</summary>
    public bool ShowTransfer(string transferId)
    {
        _tabs.SelectPage(TransfersTab);
        return _transfers.ShowTransfer(transferId);
    }

    public int SelectedReportForTests => _cmb.SelectedIndex;
    public string? SelectedAccountIdForTests => _financialAccounts.SelectedAccountIdForTests;

    public AccountingControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        Padding = new Padding(12);
        RightToLeft = RightToLeft.No;

        var periodBar = BuildPeriodBar();
        var reportsPage = BuildReportsPage();
        var ledgerPage = BuildLedgerPage();

        _financialAccounts = new FinancialAccountsPanel(services);
        _transfers = new FinancialTransfersPanel(services);
        _financialAccounts.TransferPosted += (_, _) =>
        {
            _transfers.RefreshData();
            RefreshLedger();
        };
        _transfers.TransfersChanged += (_, _) =>
        {
            _financialAccounts.RefreshData();
            RefreshLedger();
        };

        _tabs = new PharmacyTabHost();
        Control[] pages = [reportsPage, ledgerPage, _financialAccounts, _transfers];
        for (var i = 0; i < pages.Length; i++)
            _tabs.AddPage(TabTitles[i], pages[i]);
        _tabs.AlignTabsForArabic();
        Controls.Add(_tabs);
        Controls.Add(periodBar);
    }

    public void RefreshData()
    {
        if (_services.CurrentUser is not null)
            Pharmacy.Core.Security.OperationAuthorization.Require(_services.CurrentUser, Pharmacy.Core.Security.PharmacyOperation.AccountingReports);
        ReloadLedgerAccounts();
        RefreshPeriodViews();
        _financialAccounts.RefreshData();
    }

    private Panel BuildPeriodBar()
    {
        var periodBar = AppTheme.CreateCardPanel(new Padding(12, 10, 12, 10));
        periodBar.Dock = DockStyle.Top;
        periodBar.AutoSize = true;
        periodBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        periodBar.MinimumSize = new Size(0, AppTheme.InputHeight(10.5f) + 28);

        foreach (var picker in new[] { _dtFrom, _dtTo })
        {
            picker.Margin = new Padding(6, 3, 6, 3);
        }
        _dtTo.Value = DateTime.Today;
        _dtFrom.Value = DateTime.Today.AddDays(-30);
        _dtFrom.ValueChanged += (_, _) => RefreshPeriodViews();
        _dtTo.ValueChanged += (_, _) => RefreshPeriodViews();
        foreach (var time in new[] { _tmFrom, _tmTo })
        {
            time.Margin = new Padding(6, 3, 6, 3);
            time.ValueChanged += (_, _) => RefreshPeriodViews();
        }
        AppTheme.StyleToolbarButton(_btnShow, emphasize: true);
        _btnShow.Margin = new Padding(6, 4, 6, 4);
        _btnShow.Click += (_, _) => RefreshPeriodViews();

        var dates = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, 2, 0, 2)
        };
        // Each date stays beside its time when the bar wraps.
        dates.Controls.AddRange([
            PeriodGroup(Caption("من"), _dtFrom, Caption("ساعة"), _tmFrom),
            PeriodGroup(Caption("إلى"), _dtTo, Caption("ساعة"), _tmTo),
            _btnShow
        ]);
        periodBar.Controls.Add(dates);
        // Rounded cards ignore AutoSize, so the bar follows the wrapped rows.
        void FitBar()
        {
            var width = periodBar.ClientSize.Width - periodBar.Padding.Horizontal;
            if (width <= 0)
                return;
            var height = dates.GetPreferredSize(new Size(width, 0)).Height + periodBar.Padding.Vertical;
            if (periodBar.MinimumSize.Height != height)
                periodBar.MinimumSize = new Size(0, height);
            if (periodBar.Height != height)
                periodBar.Height = height;
        }
        periodBar.SizeChanged += (_, _) => FitBar();
        dates.Layout += (_, _) => FitBar();
        return periodBar;
    }

    private static FlowLayoutPanel PeriodGroup(params Control[] controls)
    {
        var group = CreateWrapBar();
        group.Dock = DockStyle.None;
        group.WrapContents = false;
        group.Margin = Padding.Empty;
        group.Padding = Padding.Empty;
        group.Controls.AddRange(controls);
        return group;
    }

    private Panel BuildReportsPage()
    {
        var reportsPage = new Panel { BackColor = AppTheme.CanvasBg, Padding = new Padding(0, 0, 0, 8) };
        var filter = AppTheme.CreateCardPanel(new Padding(12, 10, 12, 10));
        filter.Dock = DockStyle.Top;
        filter.AutoSize = true;
        filter.AutoSizeMode = AutoSizeMode.GrowAndShrink;

        AppTheme.StyleCombo(_cmb);
        _cmb.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmb.Items.AddRange([.. ReportTitles]);
        _cmb.SelectedIndex = 0;
        _cmb.SelectedIndexChanged += (_, _) => RefreshReport();
        _cmb.Width = 290;
        _cmb.Margin = new Padding(6, 4, 6, 4);

        AppTheme.StyleToolbarButton(_btnExportReport);
        AppTheme.StyleToolbarButton(_btnPrintReport);
        _btnExportReport.Margin = new Padding(6, 4, 6, 4);
        _btnPrintReport.Margin = new Padding(6, 4, 6, 4);
        _btnExportReport.Click += (_, _) => ExportGrid(_grid, _pager, "accounting_report", "تقرير محاسبي");
        _btnPrintReport.Click += (_, _) => PrintGrid(_grid, _pager, _cmb.SelectedItem?.ToString() ?? "تقرير محاسبي", _reportSummaryLine);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        actions.Controls.AddRange([_cmb, _btnPrintReport, _btnExportReport]);

        _summary.Dock = DockStyle.Top;
        _summary.AutoSize = false;
        _summary.Height = Math.Max(32, AppTheme.CaptionHeight(10.5f) - 6);
        _summary.TextAlign = ContentAlignment.MiddleRight;
        _summary.Font = AppTheme.FontRegular(10.5f);
        _summary.RightToLeft = RightToLeft.Yes;
        filter.Controls.Add(_summary);
        filter.Controls.Add(actions);

        PrepareGrid(_grid);
        PrepareEmpty(_reportEmpty, "لا توجد بيانات في هذا التقرير");
        var card = AppTheme.CreateCardPanel(new Padding(8));
        card.Dock = DockStyle.Fill;
        card.Controls.Add(_reportEmpty);
        card.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(card, _grid);

        reportsPage.Controls.Add(card);
        reportsPage.Controls.Add(filter);
        return reportsPage;
    }

    private Control BuildLedgerPage()
    {
        var scroll = new PageScrollPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 0, 0, 4),
            Margin = Padding.Empty,
            RightToLeft = RightToLeft.No
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var filter = AppTheme.CreateCardPanel(new Padding(12, 8, 12, 8));
        filter.Dock = DockStyle.Top;
        filter.AutoSize = true;
        filter.AutoSizeMode = AutoSizeMode.GrowAndShrink;

        AppTheme.StyleCombo(_cmbLedgerAccount);
        AppTheme.StyleCombo(_cmbLedgerSource);
        AppTheme.StyleTextBox(_txtLedgerSearch, 10f);
        _cmbLedgerAccount.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbLedgerSource.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbLedgerAccount.Width = 220;
        _cmbLedgerSource.Width = 180;
        _txtLedgerSearch.Width = 180;
        foreach (var control in new Control[] { _cmbLedgerAccount, _cmbLedgerSource, _txtLedgerSearch })
            control.Margin = new Padding(6, 4, 6, 4);

        _cmbLedgerSource.Items.Add(new SourceItem(null, "كل المصادر"));
        foreach (var source in new[]
        {
            JournalSourceTypes.Sale, JournalSourceTypes.SalePayment, JournalSourceTypes.SaleVoid,
            JournalSourceTypes.SaleReturn, JournalSourceTypes.QuickSaleReturn, JournalSourceTypes.Purchase,
            JournalSourceTypes.PurchasePayment, JournalSourceTypes.PurchaseReturn, JournalSourceTypes.SupplierCreditReceipt, JournalSourceTypes.CashVoucher,
            JournalSourceTypes.FinancialTransfer, JournalSourceTypes.CashReconciliation, JournalSourceTypes.Opening,
            JournalSourceTypes.FinancialAccountOpening, JournalSourceTypes.StockMovement
        })
            _cmbLedgerSource.Items.Add(new SourceItem(source, JournalSourceLabels.DisplayName(source)));
        _cmbLedgerSource.SelectedIndex = 0;

        foreach (var btn in new[] { _btnExportLedger, _btnPrintLedger, _btnExportPeriod, _btnPrintPeriod })
        {
            AppTheme.StyleToolbarButton(btn);
            btn.Margin = new Padding(6, 4, 6, 4);
        }
        _btnExportLedger.Click += (_, _) => ExportGrid(_ledgerGrid, _ledgerPager, "unified_ledger", "دفتر الحركة الموحد");
        _btnPrintLedger.Click += (_, _) => PrintGrid(_ledgerGrid, _ledgerPager, "السجل الموحد", _ledgerSummaryLine);
        _btnExportPeriod.Click += (_, _) => ExportGrid(_periodGrid, _periodPager, "period_statement", "كشف الفترة");
        _btnPrintPeriod.Click += (_, _) => PrintGrid(_periodGrid, _periodPager, "كشف الفترة", _periodSummaryLine);

        var filters = CreateWrapBar();
        filters.Controls.AddRange([
            Caption("الحساب"), _cmbLedgerAccount,
            Caption("المصدر"), _cmbLedgerSource,
            Caption("بحث"), _txtLedgerSearch
        ]);

        var ledgerActions = CreateWrapBar();
        ledgerActions.Dock = DockStyle.None;
        ledgerActions.WrapContents = false;
        ledgerActions.Controls.AddRange([_btnExportLedger, _btnPrintLedger]);
        var periodActions = CreateWrapBar();
        periodActions.Dock = DockStyle.None;
        periodActions.WrapContents = false;
        periodActions.Margin = new Padding(18, 0, 0, 0);
        periodActions.Controls.AddRange([_btnExportPeriod, _btnPrintPeriod]);
        var actions = CreateWrapBar();
        actions.Controls.Add(ledgerActions);
        actions.Controls.Add(periodActions);

        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 6, 0, 8),
            Margin = new Padding(0)
        };
        for (var i = 0; i < 5; i++)
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cards.Controls.Add(SummaryCard("افتتاحي", _sumOpening), 0, 0);
        cards.Controls.Add(SummaryCard("وارد", _sumIn), 1, 0);
        cards.Controls.Add(SummaryCard("صادر", _sumOut), 2, 0);
        cards.Controls.Add(SummaryCard("تحويلات داخلية", _sumTransfers), 3, 0);
        cards.Controls.Add(SummaryCard("ختامي", _sumClosing), 4, 0);

        filter.Controls.Add(actions);
        filter.Controls.Add(filters);

        cards.Dock = DockStyle.Top;
        cards.Padding = new Padding(0, 2, 0, 4);
        cards.Margin = new Padding(0, 4, 0, 4);

        PrepareGrid(_periodGrid);
        PrepareGrid(_ledgerGrid);
        // The page scrolls. Tables show their ten rows without a vertical scrollbar of their own.
        AppTheme.UseHorizontalGridScroll(_periodGrid);
        AppTheme.UseHorizontalGridScroll(_ledgerGrid);
        scroll.ForwardGridWheel(_periodGrid);
        scroll.ForwardGridWheel(_ledgerGrid);
        PrepareEmpty(_periodEmpty, "لا توجد حسابات في الفترة");
        PrepareEmpty(_ledgerEmpty, "لا توجد حركات في الفترة");

        _periodSection = BuildPagedGridSection(_periodGrid, _periodEmpty, minimumHeight: 200, out var periodPagerHost);
        _periodPager = CapturedGridPager.Attach(periodPagerHost, _periodGrid);
        FitPagerHost(periodPagerHost, _periodPager.Bar);
        _periodPager.PageChanged += (_, _) =>
        {
            RenamePeriodHeaders();
            StabilizeGrid(_periodGrid);
            FitLedgerSections();
        };

        _ledgerSection = BuildPagedGridSection(_ledgerGrid, _ledgerEmpty, minimumHeight: 180, out var ledgerPagerHost);
        _ledgerPager = CapturedGridPager.Attach(ledgerPagerHost, _ledgerGrid);
        FitPagerHost(ledgerPagerHost, _ledgerPager.Bar);
        _ledgerPager.PageChanged += (_, _) =>
        {
            StabilizeGrid(_ledgerGrid);
            FitLedgerSections();
        };

        var grids = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.CanvasBg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RightToLeft = RightToLeft.No
        };
        grids.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        grids.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grids.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _periodSection.Dock = DockStyle.Top;
        _ledgerSection.Dock = DockStyle.Top;
        _ledgerSection.Margin = new Padding(0, 8, 0, 0);
        grids.Controls.Add(_periodSection, 0, 0);
        grids.Controls.Add(_ledgerSection, 0, 1);

        page.Controls.Add(filter, 0, 0);
        page.Controls.Add(cards, 0, 1);
        page.Controls.Add(grids, 0, 2);
        _ledgerScroll = scroll;
        scroll.Controls.Add(page);
        scroll.Resize += (_, _) => FitLedgerSections();
        scroll.HandleCreated += (_, _) => FitLedgerSections();
        // Rounded cards ignore AutoSize inside a TableLayoutPanel row, so the row is sized from the stacked bars.
        void FitFilterRow()
        {
            var height = filter.Padding.Vertical;
            foreach (Control child in filter.Controls)
            {
                if (child.Visible)
                    height += child.PreferredSize.Height + child.Margin.Vertical;
            }

            height = Math.Max(height, filter.Padding.Vertical + 40);
            if (page.RowStyles[0].SizeType != SizeType.Absolute || Math.Abs(page.RowStyles[0].Height - height) > 0.5f)
                page.RowStyles[0] = new RowStyle(SizeType.Absolute, height);
            if (filter.Height != height)
                filter.Height = height;
        }
        page.Layout += (_, _) => FitFilterRow();
        filter.Layout += (_, _) => FitFilterRow();
        page.VisibleChanged += (_, _) =>
        {
            if (!page.Visible)
                return;
            RefreshLedger();
            FitFilterRow();
            FitLedgerSections();
        };
        _cmbLedgerAccount.SelectedIndexChanged += (_, _) => { if (!_loadingAccounts) RefreshLedger(); };
        _cmbLedgerSource.SelectedIndexChanged += (_, _) => RefreshLedger();
        _txtLedgerSearch.TextChanged += (_, _) => RefreshLedger();
        return scroll;
    }

    /// <summary>Grid fills the section; its pager sits in a separate row underneath and cannot cover the grid.</summary>
    private static TableLayoutPanel BuildPagedGridSection(
        KryptonDataGridView grid, Label empty, int minimumHeight, out Panel pagerHost)
    {
        var section = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.White,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            // Preferred floor; the percent rows may shrink it so the second pager stays on screen.
            MinimumSize = new Size(0, Math.Min(minimumHeight, 120)),
            RightToLeft = RightToLeft.No
        };
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        section.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        section.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var card = AppTheme.CreateCardPanel(new Padding(4));
        card.Dock = DockStyle.Fill;
        card.Margin = Padding.Empty;
        card.Controls.Add(empty);
        card.Controls.Add(grid);

        pagerHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.White,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            MinimumSize = new Size(0, 44)
        };

        section.Controls.Add(card, 0, 0);
        section.Controls.Add(pagerHost, 0, 1);
        return section;
    }

    private static void FitPagerHost(Panel host, GridPagerBar bar)
    {
        bar.Dock = DockStyle.Top;
        host.Height = bar.Height;
        host.MinimumSize = new Size(0, bar.Height);
    }

    private TableLayoutPanel _periodSection = null!;
    private TableLayoutPanel _ledgerSection = null!;
    private PageScrollPanel _ledgerScroll = null!;

    /// <summary>Each grid keeps room for a full page of 10 rows; the screen scrolls instead of the tables.</summary>
    private void FitLedgerSections()
    {
        if (_ledgerScroll is null || _periodPager is null || _ledgerPager is null)
            return;
        if (_ledgerScroll.Controls.Count == 0 || _ledgerScroll.Controls[0] is not TableLayoutPanel page)
            return;

        var width = Math.Max(200, _ledgerScroll.ClientSize.Width);
        page.Width = width;
        SizeLedgerSection(_periodSection, _periodGrid, _periodPager.Bar, width);
        SizeLedgerSection(_ledgerSection, _ledgerGrid, _ledgerPager.Bar, width);

        var filterH = page.GetControlFromPosition(0, 0)?.Height ?? 0;
        var cardsH = page.GetControlFromPosition(0, 1)?.Height ?? 0;
        var gridsH = _periodSection.Height + _ledgerSection.Height + _ledgerSection.Margin.Vertical;
        page.Height = page.Padding.Vertical + filterH + cardsH + gridsH + 8;
        _ledgerScroll.AutoScrollMinSize = new Size(0, page.Height);
    }

    private static void SizeLedgerSection(TableLayoutPanel section, DataGridView grid, GridPagerBar bar, int width)
    {
        var rowH = Math.Max(grid.RowTemplate.Height, 54);
        var gridH = grid.ColumnHeadersHeight + GridPaging.PageSize * rowH + 2;
        var cardPad = 8;
        section.Width = width;
        section.MinimumSize = new Size(0, gridH + cardPad + bar.Height);
        section.Height = section.MinimumSize.Height;
    }

    private void RefreshPeriodViews()
    {
        _transfers.SetPeriod(SelectedPeriod());
        _financialAccounts.SetPeriod(SelectedPeriod());
        RefreshReport();
        RefreshLedger();
        _transfers.RefreshData();
    }

    private void ReloadLedgerAccounts()
    {
        var user = _services.CurrentUser;
        if (user is null)
            return;

        var selected = SelectedLedgerAccountId();
        _loadingAccounts = true;
        try
        {
            _cmbLedgerAccount.Items.Clear();
            _cmbLedgerAccount.Items.Add(new AccountItem(null, "الكل"));
            _cmbLedgerAccount.Items.Add(new AccountItem(AccountCodes.Cash, "1110 الصندوق"));
            foreach (var account in _services.FinancialAccounts.List(user, includeInactive: true)
                .Where(a => a.AccountCode != AccountCodes.Cash))
            {
                _cmbLedgerAccount.Items.Add(new AccountItem(account.Id, account.NameAr + " (" + account.AccountCode + ")"));
            }

            var index = 0;
            for (var i = 0; i < _cmbLedgerAccount.Items.Count; i++)
            {
                if (_cmbLedgerAccount.Items[i] is AccountItem item && item.Id == selected)
                    index = i;
            }
            _cmbLedgerAccount.SelectedIndex = index;
        }
        finally
        {
            _loadingAccounts = false;
        }
    }

    private void RefreshLedger()
    {
        if (_services.CurrentUser is null || _periodPager is null || _ledgerPager is null)
            return;

        var cur = _services.CurrentSettings.CurrencySymbol;
        _ledger = _services.Cashbox.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            Period = SelectedPeriod(),
            FinancialAccountId = SelectedLedgerAccountId(),
            SourceType = (_cmbLedgerSource.SelectedItem as SourceItem)?.Id,
            Search = _txtLedgerSearch.Text
        });

        BindGrid(_periodGrid, _ledger.PeriodRows.Select(r => new
        {
            الحساب = r.AccountNameAr,
            الرمز = r.AccountCode,
            افتتاحي = Money.Format(r.OpeningMinor, cur),
            وارد = Money.Format(r.InMinor, cur),
            صادر = Money.Format(r.OutMinor, cur),
            تحويل_وارد = Money.Format(r.TransferInMinor, cur),
            تحويل_صادر = Money.Format(r.TransferOutMinor, cur),
            ختامي = Money.Format(r.ClosingMinor, cur)
        }).ToList());
        _periodPager.Capture(resetPage: true);
        RenamePeriodHeaders();
        StabilizeGrid(_periodGrid);

        BindGrid(_ledgerGrid, _ledger.Rows.Select(r => new
        {
            التاريخ = "\u202A" + UtcClock.FormatLocalDateTime(r.EntryDateUtc) + "\u202C",
            الحساب = r.AccountNameAr,
            المصدر = JournalSourceLabels.DisplayName(r.SourceType),
            المرجع = "\u202A" + (string.IsNullOrWhiteSpace(r.ReferenceNumber) ? "—" : r.ReferenceNumber) + "\u202C",
            البيان = r.Description,
            مدين = Money.Format(r.DebitMinor, cur),
            دائن = Money.Format(r.CreditMinor, cur),
            الرصيد = Money.Format(r.RunningBalanceMinor, cur),
            الموظف = r.ResponsibleName
        }).ToList());
        _ledgerPager.Capture(resetPage: true);
        StabilizeGrid(_ledgerGrid);

        _sumOpening.Text = IsolatedMoney(_ledger.OpeningMinor, cur);
        _sumIn.Text = IsolatedMoney(_ledger.InMinor, cur);
        _sumOut.Text = IsolatedMoney(_ledger.OutMinor, cur);
        _sumTransfers.Text = IsolatedMoney(_ledger.InternalTransferTotalMinor, cur);
        _sumClosing.Text = IsolatedMoney(_ledger.ClosingMinor, cur);
        _sumClosing.ForeColor = _ledger.ClosingMinor < 0 ? AppTheme.PrimaryDark : AppTheme.TextPrimary;

        _ledgerSummaryLine = "افتتاحي " + Money.Format(_ledger.OpeningMinor, cur)
            + " · وارد " + Money.Format(_ledger.InMinor, cur)
            + " · صادر " + Money.Format(_ledger.OutMinor, cur)
            + " · تحويلات داخلية " + Money.Format(_ledger.InternalTransferTotalMinor, cur)
            + " · ختامي " + Money.Format(_ledger.ClosingMinor, cur);
        _periodSummaryLine = _ledgerSummaryLine;

        ShowEmpty(_periodGrid, _periodEmpty, _periodPager, _ledger.PeriodRows.Count == 0);
        ShowEmpty(_ledgerGrid, _ledgerEmpty, _ledgerPager, _ledger.Rows.Count == 0);
        FitLedgerSections();
    }

    /// <summary>Each foreign currency on its own: what is held, what is owed, and an estimate at the last used rate.</summary>
    private void ShowCurrencies(ReportPeriod period, string cur)
    {
        var user = _services.CurrentUser;
        if (user is null)
            return;
        var accounts = _services.FinancialAccounts.List(user, includeInactive: true);
        var overview = _services.SupplierAccounts.GetOverview();
        // Without a usable rate the book value is the best estimate there is.
        long Estimate(string currency, long foreign, long book) =>
            foreign > 0 && _services.FinancialAccounts.LastRate(currency) is { } rate ? ExchangeRules.ToBase(foreign, rate) : book;
        var rows = accounts.Where(a => a.IsForeign && a.ForeignBalanceMinor != 0)
            .Select(a => (Name: a.NameAr, Currency: a.CurrencyCode!, Foreign: a.ForeignBalanceMinor, Book: a.BalanceMinor))
            .Concat(overview.ForeignDebts.Select(d => (Name: "ديون الموردين", Currency: d.CurrencyCode, Foreign: d.ForeignMinor, Book: d.BaseMinor)))
            .ToList();
        BindGrid(_grid, rows.Select(r => new
        {
            البند = r.Name,
            الرصيد = Money.Format(r.Foreign, r.Currency),
            آخر_سعر_صرف = _services.FinancialAccounts.LastRate(r.Currency) is { } rate ? ExchangeRules.RateText(rate) : "—",
            القيمة_الدفترية = Money.Format(r.Book, cur),
            القيمة_التقديرية = Money.Format(Estimate(r.Currency, r.Foreign, r.Book), cur)
        }).ToList());
        foreach (DataGridViewColumn column in _grid.Columns)
            column.HeaderText = column.HeaderText.Replace('_', ' ');

        long Movement(string code) => _services.Cashbox.GetAccountLedger(code, period).Sum(l => l.CreditMinor - l.DebitMinor);
        var held = accounts.Sum(a => a.IsForeign ? Estimate(a.CurrencyCode!, a.ForeignBalanceMinor, a.BalanceMinor) : a.BalanceMinor);
        var owed = overview.TotalOutstandingMinor + overview.ForeignDebts.Sum(d => Estimate(d.CurrencyCode, d.ForeignMinor, d.BaseMinor) - d.BaseMinor);
        _reportSummaryLine = "أرباح الصرف في الفترة: " + Money.Format(Movement(AccountCodes.ExchangeGain), cur)
            + " · خسائر الصرف: " + Money.Format(-Movement(AccountCodes.ExchangeLoss), cur)
            + " · إجمالي الأرصدة تقديراً: " + Money.Format(held, cur)
            + " · ديون الموردين تقديراً: " + Money.Format(owed, cur);
    }

    private void RefreshReport()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var period = SelectedPeriod();
        switch (_cmb.SelectedIndex)
        {
            case 1:
                var trial = _services.Cashbox.GetTrialBalance();
                BindGrid(_grid, trial.Select(r => new
                {
                    الرمز = r.AccountCode,
                    الحساب = r.AccountNameAr,
                    مدين = Money.Format(r.DebitMinor, cur),
                    دائن = Money.Format(r.CreditMinor, cur),
                    الرصيد = Money.Format(r.BalanceMinor, cur)
                }).ToList());
                _reportSummaryLine = "ميزان المراجعة من دفتر اليومية";
                break;
            case 2:
                var statement = _services.Cashbox.GetStatement(period);
                BindGrid(_grid, statement.Rows.Select(r => new
                {
                    التاريخ = UtcClock.FormatLocalDateTime(r.EntryDateUtc),
                    المرجع = string.IsNullOrWhiteSpace(r.ReferenceNumber) ? "—" : r.ReferenceNumber,
                    الاتجاه = r.Direction,
                    المبلغ = Money.Format(r.AmountMinor, cur),
                    السبب = r.Reason,
                    الموظف = r.ResponsibleName
                }).ToList());
                _reportSummaryLine = "افتتاحي " + Money.Format(statement.OpeningMinor, cur) + " · ختامي " + Money.Format(statement.ClosingMinor, cur);
                break;
            case 3:
                var income = _services.Cashbox.GetIncomeStatement(period);
                BindGrid(_grid, income.ExpenseRows.Select(r => new
                {
                    الرمز = r.AccountCode,
                    الحساب = r.AccountNameAr,
                    المبلغ = Money.Format(r.BalanceMinor, cur)
                }).ToList());
                _reportSummaryLine = "المصروفات: " + Money.Format(income.ExpensesMinor, cur);
                break;
            case 4:
                var integrity = _services.Cashbox.CheckIntegrity();
                BindGrid(_grid, integrity.Findings.Select(f => new { الرمز = f.Code, البيان = f.Message, خطأ = f.IsError ? "نعم" : "لا" }).ToList());
                _reportSummaryLine = integrity.Ok ? "الفحص سليم" : "توجد ملاحظات";
                break;
            case 5:
                var ledger = _services.Cashbox.GetAccountLedger(AccountCodes.Cash, period);
                var opening = _services.Cashbox.GetAccountOpeningMinor(AccountCodes.Cash, period);
                var closing = ledger.Count == 0 ? opening : ledger[^1].RunningBalanceMinor;
                BindGrid(_grid, ledger.Select(r => new
                {
                    التاريخ = UtcClock.FormatLocalDateTime(r.EntryDateUtc),
                    القيد = r.EntryNumber,
                    البيان = r.Description,
                    مدين = Money.Format(r.DebitMinor, cur),
                    دائن = Money.Format(r.CreditMinor, cur),
                    الرصيد = Money.Format(r.RunningBalanceMinor, cur),
                    الموظف = r.ResponsibleName
                }).ToList());
                _reportSummaryLine = "دفتر أستاذ الصندوق · افتتاحي " + Money.Format(opening, cur) + " · ختامي " + Money.Format(closing, cur);
                break;
            case 6:
                var z = _services.Cashbox.GetDailyCashSummary(period);
                BindGrid(_grid, z.InBySource.Select(r => new { الاتجاه = "وارد", المصدر = r.AccountNameAr, المبلغ = Money.Format(r.BalanceMinor, cur) })
                    .Concat(z.OutBySource.Select(r => new { الاتجاه = "صادر", المصدر = r.AccountNameAr, المبلغ = Money.Format(r.BalanceMinor, cur) }))
                    .ToList());
                _reportSummaryLine = "افتتاحي " + Money.Format(z.OpeningMinor, cur)
                    + " · متوقع " + Money.Format(z.ExpectedMinor, cur)
                    + (z.CountedMinor is null ? "" : " · معدود " + Money.Format(z.CountedMinor.Value, cur));
                break;
            case 7:
                var channels = _services.Cashbox.GetNonCashSummary(period);
                BindGrid(_grid, channels.Select(r => new
                {
                    رمز_الحساب = string.IsNullOrWhiteSpace(r.FinancialAccountCode) ? "—" : r.FinancialAccountCode,
                    الحساب = r.AccountNameAr,
                    وارد = Money.Format(r.InMinor, cur),
                    صادر = Money.Format(r.OutMinor, cur),
                    الصافي = Money.Format(r.NetMinor, cur)
                }).ToList());
                _reportSummaryLine = "حسابات غير الصندوق: بطاقة وبنك ومحافظ وأخرى";
                break;
            case 8:
                var staff = _services.Cashbox.GetEmployeeCashAccountability(period);
                BindGrid(_grid, staff.Select(r => new
                {
                    الرمز = string.IsNullOrWhiteSpace(r.EmployeeCode) ? "—" : r.EmployeeCode,
                    الموظف = r.FullName,
                    وارد = Money.Format(r.CashInMinor, cur),
                    صادر = Money.Format(r.CashOutMinor, cur),
                    الحركات = r.MovementCount,
                    فرق_العد = Money.Format(r.CountDifferenceMinor, cur)
                }).ToList());
                _reportSummaryLine = "حركات الصندوق حسب الموظف المسؤول";
                break;
            case 9:
                var health = _services.Cashbox.GetFinancialHealth();
                BindGrid(_grid, health.Select(f => new { الرمز = f.Code, البيان = f.Message }).ToList());
                _reportSummaryLine = "فحص تشغيلي للقراءة فقط دون تصحيح تلقائي";
                break;
            case 10:
                ShowCurrencies(period, cur);
                break;
            default:
                var pl = _services.Cashbox.GetIncomeStatement(period);
                BindGrid(_grid, new[]
                {
                    new { البند = "المبيعات", المبلغ = Money.Format(pl.SalesMinor, cur) },
                    new { البند = "الخصم المسموح", المبلغ = Money.Format(pl.SalesDiscountMinor, cur) },
                    new { البند = "المردودات", المبلغ = Money.Format(pl.SalesReturnsMinor, cur) },
                    new { البند = "صافي المبيعات", المبلغ = Money.Format(pl.NetSalesMinor, cur) },
                    new { البند = "تكلفة البضاعة", المبلغ = Money.Format(pl.CogsMinor, cur) },
                    new { البند = "مجمل الربح", المبلغ = Money.Format(pl.GrossProfitMinor, cur) },
                    new { البند = "إيراد الخدمات", المبلغ = Money.Format(pl.ServiceIncomeMinor, cur) },
                    new { البند = "صافي الربح", المبلغ = Money.Format(pl.NetProfitMinor, cur) }
                }.ToList());
                _reportSummaryLine = "قائمة الدخل من دفتر اليومية بعد تاريخ القطع";
                break;
        }

        // Trial balance, integrity and operational checks describe the books as they are now.
        if (_cmb.SelectedIndex is 1 or 4 or 9)
            _reportSummaryLine += " · لا يتأثر بالفترة المحددة";
        _summary.Text = PopupStyle.Rtl(_reportSummaryLine);
        if (_pager is not null)
        {
            _pager.Capture(resetPage: true);
            ShowEmpty(_grid, _reportEmpty, _pager, _pager.TotalCount == 0);
            _pager.Bar.BringToFront();
        }
    }

    private ReportPeriod SelectedPeriod()
    {
        // Reversed dates are swapped on their own, so 00:00 stays the start and 23:59 the end.
        var (first, last) = _dtFrom.Value.Date <= _dtTo.Value.Date
            ? (_dtFrom.Value.Date, _dtTo.Value.Date)
            : (_dtTo.Value.Date, _dtFrom.Value.Date);
        return ReportPeriod.Exact(first + _tmFrom.Value.TimeOfDay, last + _tmTo.Value.TimeOfDay);
    }

    private string? SelectedLedgerAccountId() => (_cmbLedgerAccount.SelectedItem as AccountItem)?.Id;

    private void ExportGrid(DataGridView grid, CapturedGridPager pager, string fileName, string listName)
    {
        pager.ShowAll();
        try
        {
            if (ReportExportHelper.ExportGridToCsv(grid, fileName, FindForm()))
                _services.LogExport(listName, grid.Rows.Count);
        }
        finally { pager.ShowPage(); }
    }

    private void PrintGrid(DataGridView grid, CapturedGridPager pager, string title, string summary)
    {
        var subtitle = $"الفترة {SelectedPeriod().Describe()} - {_services.CurrentSettings.PharmacyName}";
        pager.ShowAll();
        try { ReportExportHelper.PrintGridPreview(grid, title, subtitle, summary, _services.PrintContext, FindForm()); }
        finally { pager.ShowPage(); }
    }

    private void RenamePeriodHeaders()
    {
        if (_periodGrid.Columns["تحويل_وارد"] is { } transferIn)
            transferIn.HeaderText = "تحويل وارد";
        if (_periodGrid.Columns["تحويل_صادر"] is { } transferOut)
            transferOut.HeaderText = "تحويل صادر";
    }

    private static void BindGrid(DataGridView grid, object data)
    {
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        grid.DataSource = null;
        grid.AutoGenerateColumns = true;
        grid.Rows.Clear();
        grid.Columns.Clear();
        grid.DataSource = data;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
    }

    private static void PrepareGrid(KryptonDataGridView grid)
    {
        AppTheme.StyleDataGrid(grid);
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.RowHeadersVisible = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ScrollBars = ScrollBars.Both;
        grid.RowTemplate.Height = 54;
        GridCopyHelper.Attach(grid, openOnDoubleClick: true);
    }

    private static void StabilizeGrid(KryptonDataGridView grid)
    {
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.RowHeadersVisible = false;
        grid.RowTemplate.Height = 54;
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (!row.IsNewRow)
                row.Height = 54;
        }

        if (grid.Columns.Count > 0)
            AppTheme.FitArabicGridColumns(grid);
        grid.Invalidate();
    }

    private static void PrepareEmpty(Label empty, string text)
    {
        empty.Text = text;
        empty.Font = AppTheme.FontRegular(11f);
        empty.ForeColor = AppTheme.TextMuted;
        empty.BackColor = Color.White;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.RightToLeft = RightToLeft.Yes;
        empty.Dock = DockStyle.Fill;
        empty.Visible = false;
    }

    private static void ShowEmpty(DataGridView grid, Label empty, CapturedGridPager pager, bool isEmpty)
    {
        empty.Visible = isEmpty;
        if (isEmpty)
        {
            grid.ClearSelection();
            grid.CurrentCell = null;
            empty.BringToFront();
        }
        else
        {
            grid.BringToFront();
        }

        pager.Bar.BringToFront();
    }

    private static FlowLayoutPanel CreateWrapBar() => new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        FlowDirection = FlowDirection.RightToLeft,
        WrapContents = true,
        BackColor = Color.White,
        RightToLeft = RightToLeft.No,
        Padding = new Padding(0, 2, 0, 4)
    };

    private static Panel SummaryCard(string title, Label value)
    {
        var captionHeight = Math.Max(28, AppTheme.CaptionHeight(9.5f));
        var valueHeight = Math.Max(36, AppTheme.CaptionHeight(12f) + 8);
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            MinimumSize = new Size(148, captionHeight + valueHeight + 24),
            Height = captionHeight + valueHeight + 24,
            Margin = new Padding(6, 4, 6, 4),
            Padding = new Padding(12, 10, 12, 12),
            BackColor = Color.FromArgb(248, 250, 252),
            RightToLeft = RightToLeft.Yes
        };
        var caption = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = captionHeight,
            Font = AppTheme.FontRegular(9.5f),
            ForeColor = AppTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 2, 0, 2)
        };
        value.Dock = DockStyle.Top;
        value.AutoSize = false;
        value.Height = valueHeight;
        value.MinimumSize = new Size(0, valueHeight);
        value.Font = AppTheme.FontBold(12f);
        value.ForeColor = AppTheme.TextPrimary;
        value.TextAlign = ContentAlignment.MiddleRight;
        value.RightToLeft = RightToLeft.No;
        value.Padding = new Padding(0, 4, 0, 6);
        value.UseMnemonic = false;
        card.Controls.Add(value);
        card.Controls.Add(caption);
        return card;
    }

    private static string IsolatedMoney(long minor, string currency) =>
        "\u202D" + Money.Format(minor, currency) + "\u202C";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var grid in Flatten(this).OfType<DataGridView>())
            {
                try
                {
                    grid.DataSource = null;
                    grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
                    grid.Rows.Clear();
                    grid.Columns.Clear();
                }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
                {
                    // Fill-mode grids can throw while the parent form is closing.
                }
            }
        }

        base.Dispose(disposing);
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private static Label Caption(string text) => new()
    {
        Text = "\u200F" + text + ":",
        AutoSize = true,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextMuted,
        Margin = new Padding(8, 12, 2, 4),
        RightToLeft = RightToLeft.No
    };

    private sealed record AccountItem(string? Id, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record SourceItem(string? Id, string Text)
    {
        public override string ToString() => Text;
    }
}
