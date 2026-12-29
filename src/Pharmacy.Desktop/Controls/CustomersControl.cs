using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class CustomersControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonComboBox _cmbSort;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnEdit;
    private readonly KryptonButton _btnDetails;
    private readonly Label _kpiTotalVal;
    private readonly Label _kpiDebtorsVal;
    private readonly Label _kpiDebtVal;
    private List<Customer> _customers = [];
    private CapturedGridPager _pager = null!;
    private string _lastQuery = "";
    private string _lastSortKey = "Name";

    private static readonly (string Key, string Label)[] SortOptions =
    [
        ("Name", "الاسم"),
        ("DueFirst", "عليه مستحقات أولاً"),
        ("SettledFirst", "مسدد أولاً"),
        ("BalanceDesc", "المستحقات من الأعلى"),
        ("BalanceAsc", "المستحقات من الأقل")
    ];

    public CustomersControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        const int actionGap = 10;
        var actionsTitleH = AppTheme.CaptionHeight(10.5f);

        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 0, 0, 0),
            RightToLeft = RightToLeft.Yes
        };
        for (var i = 0; i < 3; i++)
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

        var (card1, v1, _) = AppTheme.CreateKpiCard("إجمالي العملاء", "0", "مسجّلون في النظام", AppTheme.Primary);
        var (card2, v2, _) = AppTheme.CreateKpiCard("عملاء لديهم مستحقات", "0", "أرصدة غير مسددة", AppTheme.Warning);
        var (card3, v3, _) = AppTheme.CreateKpiCard("إجمالي الديون", "0", "مجموع الأرصدة المستحقة", AppTheme.Danger);
        _kpiTotalVal = v1;
        _kpiDebtorsVal = v2;
        _kpiDebtVal = v3;
        PolishKpiLabels(card1, card2, card3);

        kpiRow.Height = card1.Height + 8;
        card1.Dock = DockStyle.Fill;
        card1.Margin = new Padding(0, 0, 8, 0);
        card2.Dock = DockStyle.Fill;
        card2.Margin = new Padding(4, 0, 4, 0);
        card3.Dock = DockStyle.Fill;
        card3.Margin = new Padding(8, 0, 0, 0);
        kpiRow.Controls.Add(card1, 0, 0);
        kpiRow.Controls.Add(card2, 1, 0);
        kpiRow.Controls.Add(card3, 2, 0);

        var toolbar = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 12));
        toolbar.Dock = DockStyle.Top;
        toolbar.RightToLeft = RightToLeft.No;
        toolbar.Margin = new Padding(0, 12, 0, 0);

        var actionsTitle = new Label
        {
            Text = "\u200Fالإجراءات",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = actionsTitleH,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            BackColor = Color.White
        };

        var btnMargin = new Padding(actionGap, 0, 0, 0);

        var btnAdd = new KryptonButton { Text = "إضافة عميل", Margin = btnMargin };
        AppTheme.StylePrimaryButton(btnAdd, 10f);
        FitActionButton(btnAdd, actionBtnH);
        btnAdd.Click += (_, _) => EditCustomer(null);

        _btnEdit = new KryptonButton { Text = "تعديل", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnEdit, 10f);
        FitActionButton(_btnEdit, actionBtnH);
        _btnEdit.Click += (_, _) =>
        {
            var c = SelectedCustomer();
            if (c is null) return;
            EditCustomer(c);
        };

        _btnDetails = new KryptonButton { Text = "عرض التفاصيل", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnDetails, 10f);
        FitActionButton(_btnDetails, actionBtnH);
        _btnDetails.Click += (_, _) =>
        {
            var c = SelectedCustomer();
            if (c is null) return;
            OpenDetails(c);
        };

        var btnDebtReports = new KryptonButton { Text = "أعمار الديون والتحصيل", Margin = btnMargin };
        AppTheme.StyleSecondaryButton(btnDebtReports, 10f);
        FitActionButton(btnDebtReports, actionBtnH);
        btnDebtReports.Click += (_, _) =>
        {
            using var dlg = new CustomerDebtReportsForm(_services);
            AppTheme.PolishText(dlg);
            dlg.ShowDialog(FindForm());
        };

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RightToLeft = RightToLeft.No
        };
        // LTR + Dock.Right: last added = rightmost (إضافة عميل)
        actionsFlow.Controls.Add(_btnDetails);
        actionsFlow.Controls.Add(btnDebtReports);
        actionsFlow.Controls.Add(_btnEdit);
        actionsFlow.Controls.Add(btnAdd);

        var btnExport = new KryptonButton { Text = "تصدير CSV", Margin = btnMargin };
        AppTheme.StyleSecondaryButton(btnExport, 10f);
        FitActionButton(btnExport, actionBtnH);
        btnExport.Click += (_, _) => ExportCurrentList();

        var btnPrint = new KryptonButton { Text = "طباعة", Margin = btnMargin };
        AppTheme.StyleSecondaryButton(btnPrint, 10f);
        FitActionButton(btnPrint, actionBtnH);
        btnPrint.Click += (_, _) => PrintCurrentList();

        var exportFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RightToLeft = RightToLeft.No
        };
        exportFlow.Controls.Add(btnExport);
        exportFlow.Controls.Add(btnPrint);

        var buttonsRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 6,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        buttonsRow.Controls.Add(actionsFlow);
        buttonsRow.Controls.Add(exportFlow);

        _txtSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.TextChanged += (_, _) => RefreshData();
        _txtSearch.Height = AppTheme.InputHeight();

        _cmbSort = CreateSortCombo(SortOptions.Select(o => o.Label).ToArray());
        _cmbSort.SelectedIndex = 0;
        _cmbSort.SelectedIndexChanged += (_, _) => RefreshData();

        var searchHost = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            Height = AppTheme.CaptionHeight(10f) + AppTheme.InputHeight() + 10,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 4, 0, 0)
        };
        searchHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        searchHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        searchHost.RowStyles.Add(new RowStyle(SizeType.Absolute, AppTheme.CaptionHeight(10f)));
        searchHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        searchHost.Controls.Add(MakeFilterCaption("بحث بالاسم أو الهاتف أو رمز العميل"), 0, 0);
        searchHost.Controls.Add(MakeFilterCaption("فرز حسب"), 1, 0);
        searchHost.Controls.Add(_txtSearch, 0, 1);
        searchHost.Controls.Add(_cmbSort, 1, 1);
        _txtSearch.Margin = new Padding(0, 0, 8, 0);
        _cmbSort.Margin = Padding.Empty;

        toolbar.Controls.Add(searchHost);
        toolbar.Controls.Add(buttonsRow);
        toolbar.Controls.Add(actionsTitle);
        toolbar.Height = actionsTitle.Height + buttonsRow.Height + searchHost.Height + toolbar.Padding.Vertical + 4;

        var gridCard = AppTheme.CreateCardPanel(new Padding(12));
        gridCard.Dock = DockStyle.Fill;
        gridCard.RightToLeft = RightToLeft.No;

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        ApplyGridRtlAlignment();
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.Columns.Add("Id", "Id");
        _grid.Columns["Id"]!.Visible = false;
        _grid.Columns.Add("Code", "الرمز");
        _grid.Columns.Add("Name", "اسم العميل");
        _grid.Columns.Add("Phone", "الهاتف");
        _grid.Columns.Add("Sales", "إجمالي المبيعات");
        _grid.Columns.Add("Paid", "المدفوع");
        _grid.Columns.Add("Balance", "الرصيد المستحق");
        _grid.Columns.Add("Status", "حالة الحساب");
        foreach (DataGridViewColumn col in _grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.SortMode = DataGridViewColumnSortMode.NotSortable;
        }

        _grid.SelectionChanged += (_, _) => UpdateActionButtons();
        _grid.CellDoubleClick += (_, _) =>
        {
            var c = SelectedCustomer();
            if (c is not null)
                OpenDetails(c);
        };
        GridCopyHelper.Attach(_grid);
        gridCard.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(gridCard, _grid);
        _pager.PageChanged += (_, _) => ReselectCustomer();

        Controls.Add(gridCard);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(toolbar);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(kpiRow);
        GridPageScrollHost.Wrap(this, null, _grid);
    }

    public void RefreshData()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var overview = _services.CustomerAccounts.GetOverview();
        SetKpi(_kpiTotalVal, overview.TotalCustomers.ToString());
        SetKpi(_kpiDebtorsVal, overview.CustomersWithDebt.ToString());
        SetKpi(_kpiDebtVal, Money.Format(overview.TotalOutstandingMinor, cur));

        var selectedId = SelectedCustomer()?.Id;
        var query = _txtSearch.Text ?? "";
        var sortKey = CurrentSortKey();
        var resetPage = !string.Equals(query, _lastQuery, StringComparison.Ordinal)
            || !string.Equals(sortKey, _lastSortKey, StringComparison.Ordinal);
        _lastQuery = query;
        _lastSortKey = sortKey;
        _customers = SortCustomers(_services.CustomerAccounts.Search(query), sortKey).ToList();
        _grid.Rows.Clear();
        foreach (var c in _customers)
        {
            _grid.Rows.Add(
                c.Id,
                string.IsNullOrWhiteSpace(c.Code) ? "-" : c.Code,
                c.Name,
                c.Phone ?? "-",
                Money.Format(c.TotalSalesMinor, cur),
                Money.Format(c.TotalPaidMinor, cur),
                Money.Format(c.BalanceMinor, cur),
                c.BalanceMinor > 0 ? "عليه مستحقات" : "مسدد");
        }

        _pager.Capture(resetPage);
        if (selectedId is not null)
        {
            var index = _customers.FindIndex(c => c.Id == selectedId);
            if (index >= 0)
                _pager.GoToIndex(index);
        }
        ReselectCustomer(selectedId);
        UpdateActionButtons();
    }

    private void ReselectCustomer(string? selectedId = null)
    {
        selectedId ??= SelectedCustomer()?.Id;
        if (selectedId is null)
            return;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Cells["Id"].Value?.ToString() == selectedId)
            {
                row.Selected = true;
                _grid.CurrentCell = row.Cells["Name"];
                break;
            }
        }
    }

    private void UpdateActionButtons()
    {
        var hasSelection = SelectedCustomer() is not null;
        _btnEdit.Enabled = hasSelection;
        _btnDetails.Enabled = hasSelection;
    }

    private void ExportCurrentList()
    {
        _pager.ShowAll();
        try
        {
            if (ReportExportHelper.ExportGridToCsv(_grid, "customers", FindForm()))
                _services.LogExport("قائمة العملاء", _grid.Rows.Count);
        }
        finally { _pager.ShowPage(); }
    }

    private void PrintCurrentList()
    {
        _pager.ShowAll();
        try
        {
            ReportExportHelper.PrintGridPreview(
                _grid,
                "قائمة العملاء",
                ListSubtitle(),
                ListSummary(),
                _services.PrintContext,
                FindForm());
        }
        finally { _pager.ShowPage(); }
    }

    private string ListSubtitle() =>
        $"{_services.CurrentSettings.PharmacyName} · القائمة الحالية بعد البحث والفرز";

    private string ListSummary()
    {
        var query = (_txtSearch.Text ?? "").Trim();
        var sort = _cmbSort.SelectedItem?.ToString() ?? "الاسم";
        var search = string.IsNullOrWhiteSpace(query) ? "بدون بحث" : "بحث: " + query;
        return $"{search}  ·  فرز: {sort}  ·  العدد: {_customers.Count}";
    }

    public void SearchForTests(string query) => _txtSearch.Text = query;

    public void SelectSortForTests(int index) => _cmbSort.SelectedIndex = index;

    public IReadOnlyList<string> VisibleCustomerNamesForTests() =>
        _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => !r.IsNewRow)
            .Select(r => r.Cells["Name"].Value?.ToString() ?? "")
            .ToList();

    public IReadOnlyList<string> AllFilteredCustomerNamesForTests()
    {
        _pager.ShowAll();
        try { return VisibleCustomerNamesForTests(); }
        finally { _pager.ShowPage(); }
    }

    public bool HasExportAndPrintButtonsForTests() =>
        Flatten(this).OfType<KryptonButton>().Any(b => b.Text == "تصدير CSV")
        && Flatten(this).OfType<KryptonButton>().Any(b => b.Text == "طباعة");

    private static IEnumerable<Control> Flatten(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private string CurrentSortKey()
    {
        var index = Math.Max(0, _cmbSort.SelectedIndex);
        return index < SortOptions.Length ? SortOptions[index].Key : "Name";
    }

    private static IEnumerable<Customer> SortCustomers(IEnumerable<Customer> source, string sortKey)
    {
        var text = StringComparer.CurrentCultureIgnoreCase;
        return sortKey switch
        {
            "DueFirst" => source.OrderByDescending(c => c.BalanceMinor > 0).ThenByDescending(c => c.BalanceMinor).ThenBy(c => c.Name, text),
            "SettledFirst" => source.OrderBy(c => c.BalanceMinor > 0).ThenBy(c => c.Name, text),
            "BalanceDesc" => source.OrderByDescending(c => c.BalanceMinor).ThenBy(c => c.Name, text),
            "BalanceAsc" => source.OrderBy(c => c.BalanceMinor).ThenBy(c => c.Name, text),
            _ => source.OrderBy(c => c.Name, text)
        };
    }

    private static KryptonComboBox CreateSortCombo(string[] items)
    {
        var combo = new KryptonComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        combo.Items.AddRange(items);
        AppTheme.StyleCombo(combo);
        combo.RightToLeft = RightToLeft.Yes;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Near;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
        return combo;
    }

    private static Label MakeFilterCaption(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextMuted,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        AutoEllipsis = false,
        BackColor = Color.White
    };

    private void ApplyGridRtlAlignment()
    {
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0)
                e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        };
    }

    private static void PolishKpiLabels(params Panel[] cards)
    {
        foreach (var card in cards)
        {
            foreach (Control c in card.Controls)
            {
                if (c is not Label lbl)
                    continue;
                lbl.RightToLeft = RightToLeft.No;
                lbl.TextAlign = ContentAlignment.MiddleRight;
                lbl.AutoEllipsis = false;
                if (!string.IsNullOrEmpty(lbl.Text) && !lbl.Text.StartsWith('\u200F'))
                    lbl.Text = "\u200F" + lbl.Text;
            }
        }
    }

    private static void SetKpi(Label lbl, string text)
    {
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.AutoEllipsis = false;
        lbl.Text = "\u200F" + text;
    }

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        void Apply()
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

        Apply();
        btn.HandleCreated += (_, _) => Apply();
    }

    private Customer? SelectedCustomer()
    {
        if (_grid.SelectedRows.Count == 0)
            return null;
        var id = _grid.SelectedRows[0].Cells["Id"].Value?.ToString();
        return _customers.FirstOrDefault(c => c.Id == id);
    }

    private void EditCustomer(Customer? existing)
    {
        using var dlg = new CustomerEditorForm(_services, existing);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    /// <summary>Opens the account of one customer, whatever the list shows at the moment.</summary>
    public void HighlightList() => AttentionFlash.List(_grid);

    /// <param name="paymentId">One payment of the customer to point at.</param>
    public bool OpenCustomer(string customerId, string? paymentId = null)
    {
        if (_services.Customers.GetById(customerId) is not { DeletedAtUtc: null } customer)
            return false;
        OpenDetails(customer, paymentId);
        return true;
    }

    private void OpenDetails(Customer customer, string? paymentId = null)
    {
        using var dlg = new CustomerAccountForm(_services, customer.Id);
        if (paymentId is not null)
            dlg.HighlightPayment(paymentId);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }
}
