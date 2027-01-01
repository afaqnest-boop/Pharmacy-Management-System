using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class ReturnsLogControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly WesternDateField _dtFrom;
    private readonly WesternDateField _dtTo;
    private readonly KryptonComboBox _cmbKind;
    private readonly KryptonComboBox _cmbAccount;
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnDetails;
    private readonly Label _lblSummary;
    private CapturedGridPager _pager = null!;
    private readonly GridSorter<ReturnsLogRow> _sorter;
    private ReturnsLogReport _report = new();

    private static readonly (string? Key, string Label)[] KindOptions =
    [
        (null, "كل الأنواع"),
        (ReturnsLogKinds.SaleReturn, "مرتجع فاتورة"),
        (ReturnsLogKinds.QuickSaleReturn, "مرتجع سريع"),
        (ReturnsLogKinds.PurchaseReturn, "مرتجع مشتريات")
    ];

    public ReturnsLogControl(AppServices services)
    {
        services.RequireScreen(AppNavKeys.ReturnsLog);
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        const int actionGap = 10;
        var inputH = AppTheme.InputHeight();
        var captionH = AppTheme.CaptionHeight(10f);
        var btnMargin = new Padding(actionGap, 0, 0, 0);

        var toolbar = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 12));
        toolbar.Dock = DockStyle.Top;
        toolbar.RightToLeft = RightToLeft.No;

        var actionsTitle = new Label
        {
            Text = "\u200Fسجل المرتجعات",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(10.5f),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };

        _btnDetails = new KryptonButton { Text = "عرض التفاصيل", Margin = btnMargin, Enabled = false };
        AppTheme.StylePrimaryButton(_btnDetails, 10f);
        FitActionButton(_btnDetails, actionBtnH);
        _btnDetails.Click += (_, _) => OpenSelected();

        var btnExport = new KryptonButton { Text = "تصدير CSV", Margin = btnMargin };
        AppTheme.StyleSecondaryButton(btnExport, 10f);
        FitActionButton(btnExport, actionBtnH);
        btnExport.Click += (_, _) => ExportCurrentList();

        var btnPrint = new KryptonButton { Text = "طباعة", Margin = btnMargin }.AsPrint();
        AppTheme.StyleSecondaryButton(btnPrint, 10f);
        FitActionButton(btnPrint, actionBtnH);
        btnPrint.Click += (_, _) => PrintCurrentList();

        var btnShow = new KryptonButton { Text = "عرض", Margin = btnMargin };
        AppTheme.StyleSecondaryButton(btnShow, 10f);
        FitActionButton(btnShow, actionBtnH, 90);
        btnShow.Click += (_, _) => Reload();

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        actionsFlow.Controls.Add(btnShow);
        actionsFlow.Controls.Add(_btnDetails);

        var exportFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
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

        var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _dtFrom = CreateDatePicker(monthStart);
        _dtTo = CreateDatePicker(DateTime.Today);
        _cmbKind = CreateCombo(KindOptions.Select(o => o.Label).ToArray());
        _cmbKind.SelectedIndex = 0;
        _cmbKind.SelectedIndexChanged += (_, _) => Reload();
        _cmbAccount = CreateCombo(["كل الحسابات"]);
        _cmbAccount.SelectedIndexChanged += (_, _) =>
        {
            if (_cmbAccount.SelectedIndex >= 0 && _pager is not null)
                Reload();
        };
        _txtSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtSearch);
        AppShortcuts.MarkSearch(_txtSearch);
        _txtSearch.CueHint.CueHintText = "المستند، الطرف، أو الموظف";
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.Height = inputH;
        _txtSearch.TextChanged += (_, _) => Reload();

        // One shared height so every filter box lines up on the same top and bottom edges.
        inputH = _txtSearch.PreferredSize.Height; // the text box sizes itself; the others stretch to match
        foreach (Control field in new Control[] { _cmbKind, _dtFrom, _dtTo, _cmbAccount, _txtSearch })
        {
            field.MinimumSize = new Size(field.MinimumSize.Width, 0);
            field.Height = inputH;
        }

        var filterHost = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 5,
            RowCount = 2,
            Height = captionH + inputH + 4,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 4, 0, 0)
        };
        filterHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26f));
        var dateColumnW = _dtFrom.RequiredWidth + 28;
        filterHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateColumnW));
        filterHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateColumnW));
        filterHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
        filterHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        filterHost.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));
        filterHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        filterHost.Controls.Add(Caption("النوع"), 0, 0);
        filterHost.Controls.Add(Caption("من"), 1, 0);
        filterHost.Controls.Add(Caption("إلى"), 2, 0);
        filterHost.Controls.Add(Caption("الحساب المالي"), 3, 0);
        filterHost.Controls.Add(Caption("بحث"), 4, 0);
        filterHost.Controls.Add(_cmbKind, 0, 1);
        filterHost.Controls.Add(_dtFrom, 1, 1);
        filterHost.Controls.Add(_dtTo, 2, 1);
        filterHost.Controls.Add(_cmbAccount, 3, 1);
        filterHost.Controls.Add(_txtSearch, 4, 1);
        foreach (Control child in filterHost.Controls)
            child.Margin = new Padding(0, 0, 8, 0);

        toolbar.Controls.Add(filterHost);
        toolbar.Controls.Add(buttonsRow);
        toolbar.Controls.Add(actionsTitle);
        toolbar.Height = actionsTitle.Height + buttonsRow.Height + filterHost.Height + toolbar.Padding.Vertical + 4;

        _lblSummary = new Label
        {
            Dock = DockStyle.Fill,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };

        var gridCard = AppTheme.CreateCardPanel(new Padding(12));
        gridCard.Dock = DockStyle.Fill;
        gridCard.RightToLeft = RightToLeft.No;

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_grid);
        AppTheme.UseHorizontalGridScroll(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.Columns.Add("Id", "Id");
        _grid.Columns["Id"]!.Visible = false;
        _grid.Columns.Add("Kind", "Kind");
        _grid.Columns["Kind"]!.Visible = false;
        _grid.Columns.Add("KindLabel", "النوع");
        _grid.Columns.Add("Number", "رقم المستند");
        _grid.Columns.Add("Date", "التاريخ");
        _grid.Columns.Add("Party", "الطرف");
        _grid.Columns.Add("Account", "الحساب المالي");
        _grid.Columns.Add("Merchandise", "قيمة البضاعة");
        _grid.Columns.Add("Debt", "إلغاء الدين");
        _grid.Columns.Add("Refund", "المردود النقدي");
        _grid.Columns.Add("Employee", "الموظف");
        foreach (DataGridViewColumn col in _grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }
        _sorter = new GridSorter<ReturnsLogRow>(_grid, SortOptions.Returns, BindGrid);
        // Keep date then time in reading order inside the RTL grid; the stored value stays plain.
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == _grid.Columns["Date"]!.Index && e.Value is string stamp && stamp.Length > 0)
            {
                e.Value = "\u202A" + stamp + "\u202C";
                e.FormattingApplied = true;
            }
        };

        _grid.SelectionChanged += (_, _) => _btnDetails.Enabled = SelectedRow() is not null;
        _grid.CellDoubleClick += (_, _) => OpenSelected();
        GridCopyHelper.Attach(_grid);
        gridCard.Controls.Add(_grid);
        var summaryRow = new Panel { Dock = DockStyle.Top, Height = inputH + 10, Padding = new Padding(0, 0, 0, 10), BackColor = Color.White, RightToLeft = RightToLeft.No };
        summaryRow.Controls.Add(_lblSummary);
        summaryRow.Controls.Add(PurchaseLogPanel.SortBox(_sorter.Combo));
        gridCard.Controls.Add(summaryRow);
        _pager = CapturedGridPager.Attach(gridCard, _grid);

        Controls.Add(gridCard);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(toolbar);
        GridPageScrollHost.Wrap(this, null, _grid);

        LoadAccountFilter();
    }

    public void RefreshData() => Reload();

    public void Reload()
    {
        _report = _services.ReturnsLog.GetLog(CurrentQuery());
        BindGrid();
    }

    public ReturnsLogQuery CurrentQuery()
    {
        var kindIndex = Math.Max(0, _cmbKind.SelectedIndex);
        var kind = kindIndex < KindOptions.Length ? KindOptions[kindIndex].Key : null;
        var account = _cmbAccount.SelectedItem as AccountComboItem;
        return new ReturnsLogQuery
        {
            LocalFrom = _dtFrom.Value.Date,
            LocalTo = _dtTo.Value.Date,
            Kind = kind,
            FinancialAccountId = string.IsNullOrWhiteSpace(account?.Id) ? null : account.Id,
            Search = _txtSearch.Text
        };
    }

    public void SelectKindForTests(int index) => _cmbKind.SelectedIndex = index;

    public void SelectAccountForTests(string? accountId)
    {
        for (var i = 0; i < _cmbAccount.Items.Count; i++)
        {
            if (_cmbAccount.Items[i] is AccountComboItem item
                && string.Equals(item.Id ?? "", accountId ?? "", StringComparison.Ordinal))
            {
                _cmbAccount.SelectedIndex = i;
                return;
            }
        }
    }

    public void SearchForTests(string query) => _txtSearch.Text = query;

    public void ClickColumnForTests(string column) => _sorter.ClickColumn(column);

    public void SetPeriodForTests(DateTime from, DateTime to)
    {
        _dtFrom.Value = from.Date;
        _dtTo.Value = to.Date;
    }

    public IReadOnlyList<string> VisibleReturnNumbersForTests() =>
        _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => !r.IsNewRow)
            .Select(r => r.Cells["Number"].Value?.ToString() ?? "")
            .ToList();

    public IReadOnlyList<string> AllFilteredReturnNumbersForTests()
    {
        _pager.ShowAll();
        try { return VisibleReturnNumbersForTests(); }
        finally { _pager.ShowPage(); }
    }

    public IReadOnlyList<string> AllFilteredKindsForTests()
    {
        _pager.ShowAll();
        try
        {
            return _grid.Rows.Cast<DataGridViewRow>()
                .Where(r => !r.IsNewRow)
                .Select(r => r.Cells["Kind"].Value?.ToString() ?? "")
                .ToList();
        }
        finally { _pager.ShowPage(); }
    }

    public bool HasExportAndPrintButtonsForTests() =>
        Flatten(this).OfType<KryptonButton>().Any(b => b.Text == "تصدير CSV")
        && Flatten(this).OfType<KryptonButton>().Any(b => b.Text == "طباعة");

    public string? OpenSelectedDetailSummaryForTests()
    {
        var row = SelectedRow() ?? _report.Rows.FirstOrDefault();
        if (row is null)
            return null;
        using var dialog = BuildDetailForm(row);
        return dialog?.SummaryText;
    }

    public int SelectedDetailLineCountForTests()
    {
        var row = SelectedRow() ?? _report.Rows.FirstOrDefault();
        if (row is null)
            return 0;
        using var dialog = BuildDetailForm(row);
        return dialog?.LineTexts.Count ?? 0;
    }

    private void BindGrid()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _lblSummary.Text =
            // The embedding marks keep RTL order: AppTheme.PolishText resets every label to left-to-right.
            $"\u202Bالعدد: {_report.ReturnCount}  ·  قيمة البضاعة: {Money.Format(_report.MerchandiseValueMinor, cur)}" +
            $"  ·  إلغاء الدين: {Money.Format(_report.DebtCancelledMinor, cur)}" +
            $"  ·  المردود النقدي: {Money.Format(_report.RefundMinor - _report.SupplierCreditMinor, cur)}" +
            (_report.SupplierCreditMinor > 0 ? $"  ·  بقي رصيداً لي عند الموردين: {Money.Format(_report.SupplierCreditMinor, cur)}" : "") + "\u202C";
        _grid.Rows.Clear();
        foreach (var row in _sorter.Apply(_report.Rows))
        {
            _grid.Rows.Add(
                row.Id,
                row.Kind,
                row.KindLabel,
                row.ReturnNumber,
                UtcClock.FormatLocalDateTime(row.ReturnDateUtc),
                HumanIdRules.FormatNameWithCode(row.PartyName, row.PartyCode),
                FinancialAccountDisplay.AccountColumn(row.FinancialAccountId, row.FinancialAccountNameAr, row.FinancialAccountIsActive),
                Money.Format(row.MerchandiseValueMinor, cur),
                Money.Format(row.DebtCancelledMinor, cur),
                Money.Format(row.RefundMinor, cur),
                HumanIdRules.FormatNameWithCode(row.EmployeeName, row.EmployeeCode));
        }

        AppTheme.FitArabicGridColumns(_grid, maxColWidth: 320);
        _pager.Capture(resetPage: true);
        _btnDetails.Enabled = SelectedRow() is not null;
    }

    private void LoadAccountFilter()
    {
        _cmbAccount.Items.Clear();
        _cmbAccount.Items.Add(new AccountComboItem(null, "كل الحسابات"));
        _cmbAccount.Items.Add(new AccountComboItem(ReturnsLogKinds.UnspecifiedAccount, FinancialAccountDisplay.UnspecifiedAr));
        foreach (var account in _services.ReturnsLog.ListAccounts())
        {
            var status = account.IsActive ? "" : FinancialAccountDisplay.InactiveSuffixAr;
            _cmbAccount.Items.Add(new AccountComboItem(account.Id, account.NameAr + status));
        }

        _cmbAccount.SelectedIndex = 0;
        _cmbAccount.DisplayMember = nameof(AccountComboItem.Label);
    }

    private void ExportCurrentList()
    {
        _pager.ShowAll();
        try
        {
            if (ReportExportHelper.ExportGridToCsv(_grid, "returns-log", FindForm()))
                _services.LogExport("سجل المرتجعات", _grid.Rows.Count);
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
                "سجل المرتجعات",
                ListSubtitle(),
                _services.PrintContext,
                FindForm());
        }
        finally { _pager.ShowPage(); }
    }

    private string ListSubtitle()
    {
        var query = CurrentQuery();
        var kind = string.IsNullOrWhiteSpace(query.Kind) ? "كل الأنواع" : ReturnsLogKinds.Label(query.Kind);
        var search = string.IsNullOrWhiteSpace(query.Search) ? "بدون بحث" : "بحث: " + query.Search.Trim();
        var account = (_cmbAccount.SelectedItem as AccountComboItem)?.Label ?? "كل الحسابات";
        return $"{_services.CurrentSettings.PharmacyName} · الفترة من {query.LocalFrom:yyyy/MM/dd} إلى {query.LocalTo:yyyy/MM/dd} · {kind} · {account} · {search} · فرز: {_sorter.Current.Label}";
    }

    private void OpenSelected()
    {
        var row = SelectedRow();
        if (row is not null)
            OpenReturn(row);
    }

    /// <summary>Opens one return by its id; the kind of return is found from the stored records.</summary>
    /// <param name="medicineId">Marks the line of this medicine and batch.</param>
    public void OpenReturn(string returnId, string? medicineId = null, string? batchId = null)
    {
        var kind = _services.SalesCheckout.GetSaleReturn(returnId) is not null ? ReturnsLogKinds.SaleReturn
            : _services.SalesCheckout.GetQuickSaleReturn(returnId) is not null ? ReturnsLogKinds.QuickSaleReturn
            : ReturnsLogKinds.PurchaseReturn;
        OpenReturn(new ReturnsLogRow { Id = returnId, Kind = kind }, line: medicineId is null ? null : (medicineId, batchId));
    }

    /// <summary>Opens a purchase return with its figures marked, over its row in the log. False when it no longer exists.</summary>
    public bool ShowPurchaseReturn(string returnId)
    {
        if (_services.SupplierAccounts.GetPurchaseReturn(returnId) is not { } record)
            return false;
        bool Listed() => _report.Rows.Any(r => r.Id == returnId && r.Kind == ReturnsLogKinds.PurchaseReturn);
        Reload();
        if (!Listed())
        {
            // Drops the filters that hide it, and widens the period only as far as its day.
            _txtSearch.Text = "";
            _cmbKind.SelectedIndex = 0;
            _cmbAccount.SelectedIndex = 0;
            var day = UtcClock.ParseUtc(record.ReturnDateUtc).ToLocalTime().Date;
            if (day < _dtFrom.Value.Date)
                _dtFrom.Value = day;
            if (day > _dtTo.Value.Date)
                _dtTo.Value = day;
            Reload();
        }
        MarkRow(returnId);
        OpenReturn(new ReturnsLogRow { Id = returnId, Kind = ReturnsLogKinds.PurchaseReturn }, mark: true);
        MarkRow(returnId);
        return true;
    }

    private void MarkRow(string returnId) => AttentionFlash.Row(_grid, _pager, _sorter.Apply(_report.Rows).ToList()
        .FindIndex(r => r.Id == returnId && r.Kind == ReturnsLogKinds.PurchaseReturn));

    private void OpenReturn(ReturnsLogRow row, bool mark = false, (string MedicineId, string? BatchId)? line = null)
    {
        using var dialog = BuildDetailForm(row);
        if (dialog is null)
        {
            KryptonMessageBox.Show(FindForm() ?? (IWin32Window)this, "تعذر فتح تفاصيل المرتجع.", "سجل المرتجعات",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }

        if (mark)
            dialog.HighlightHeader();
        if (line is { } wanted)
            dialog.HighlightLine(wanted.MedicineId, wanted.BatchId);
        AppTheme.PolishText(dialog);
        dialog.ShowDialog(FindForm());
    }

    private ReturnsLogDetailForm? BuildDetailForm(ReturnsLogRow row)
    {
        var currency = _services.CurrentSettings.CurrencySymbol;
        return row.Kind switch
        {
            ReturnsLogKinds.SaleReturn => BuildSaleReturnDetail(row, currency),
            ReturnsLogKinds.QuickSaleReturn => BuildQuickReturnDetail(row, currency),
            ReturnsLogKinds.PurchaseReturn => BuildPurchaseReturnDetail(row, currency),
            _ => null
        };
    }

    private ReturnsLogDetailForm? BuildSaleReturnDetail(ReturnsLogRow row, string? currency)
    {
        var record = _services.SalesCheckout.GetSaleReturn(row.Id);
        if (record is null)
            return null;
        var sale = _services.SalesCheckout.GetById(record.SaleId);
        var recorder = FindUser(record.RecordedByUserId);
        var receipt = ReturnReceiptDocument.From(
            record,
            sale?.InvoiceNumber ?? row.SourceDocumentNumber ?? "—",
            sale?.CustomerName ?? row.PartyName,
            recorder?.FullName,
            sale?.CustomerCode ?? row.PartyCode,
            recorder?.Code);
        var summary =
            $"مرتجع فاتورة {record.ReturnNumber} · {UtcClock.FormatLocalDateTime(record.ReturnDateUtc)}\n" +
            ReturnsLogDetailForm.MoneyLine(
                record.MerchandiseValueMinor, record.DebtCancelledMinor, record.RefundMinor,
                record.RefundMethod, record.FinancialAccountId, record.FinancialAccountNameAr,
                record.FinancialAccountIsActive, currency);
        var lines = record.Items.Select(item => (
            item.MedicineArabicName,
            item.BatchNumber ?? "",
            item.ExpiryDate ?? "",
            $"{item.Quantity} حبة",
            ReturnsLogDetailForm.DispositionLabel(item.Disposition) + " · " + ReturnsLogDetailForm.WriteOffLabel(item.WriteOffReason)
        )).ToList();
        return new ReturnsLogDetailForm(
            "تفاصيل مرتجع الفاتورة",
            summary,
            lines,
            () => ReceiptPrinter.PreviewReturn(receipt, _services.CurrentSettings, owner: FindForm()))
        {
            LineRecords = record.Items.Select(i => (i.MedicineId, i.BatchId)).ToList()
        };
    }

    private ReturnsLogDetailForm? BuildQuickReturnDetail(ReturnsLogRow row, string? currency)
    {
        var record = _services.SalesCheckout.GetQuickSaleReturn(row.Id);
        if (record is null)
            return null;
        var recorder = FindUser(record.RecordedByUserId);
        string? customerName = row.PartyName;
        if (!string.IsNullOrWhiteSpace(record.CustomerId))
            customerName = _services.Customers.GetById(record.CustomerId)?.Name ?? customerName;
        var invoices = record.Allocations
            .Select(a => a.SaleId)
            .Distinct(StringComparer.Ordinal)
            .Select(id => _services.SalesCheckout.GetById(id)?.InvoiceNumber)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .ToList();
        var receipt = ReturnReceiptDocument.FromQuick(
            record,
            recorder?.FullName,
            customerName,
            remainingDebtMinor: 0,
            boundInvoices: [],
            autoInvoices: invoices,
            customerCode: record.CustomerCode ?? row.PartyCode,
            recordedByCode: recorder?.Code);
        var summary =
            $"مرتجع سريع {record.ReturnNumber} · {UtcClock.FormatLocalDateTime(record.ReturnDateUtc)}\n" +
            ReturnsLogDetailForm.MoneyLine(
                record.MerchandiseValueMinor, record.DebtCancelledMinor, record.RefundMinor,
                record.RefundMethod, record.FinancialAccountId, record.FinancialAccountNameAr,
                record.FinancialAccountIsActive, currency);
        var lines = record.Items.Select(item => (
            item.MedicineArabicName,
            item.BatchNumber ?? "",
            item.ExpiryDate ?? "",
            $"{item.Quantity} حبة",
            ReturnsLogDetailForm.DispositionLabel(item.Disposition) + " · " + ReturnsLogDetailForm.WriteOffLabel(item.WriteOffReason)
        )).ToList();
        return new ReturnsLogDetailForm(
            "تفاصيل المرتجع السريع",
            summary,
            lines,
            () => ReceiptPrinter.PreviewReturn(receipt, _services.CurrentSettings, owner: FindForm()))
        {
            LineRecords = record.Items.Select(i => (i.MedicineId, i.BatchId)).ToList()
        };
    }

    private ReturnsLogDetailForm? BuildPurchaseReturnDetail(ReturnsLogRow row, string? currency)
    {
        var record = _services.SupplierAccounts.GetPurchaseReturn(row.Id);
        if (record is null)
            return null;
        var purchase = string.IsNullOrWhiteSpace(record.PurchaseId) ? null : _services.Purchases.GetById(record.PurchaseId);
        var receipt = PurchaseReturnReceiptDocument.From(
            record,
            purchase?.InvoiceNumber ?? row.SourceDocumentNumber ?? "—",
            purchase?.SupplierName ?? row.PartyName,
            purchase?.SupplierCode ?? row.PartyCode);
        var summary =
            $"مرتجع مشتريات {record.ReturnNumber} · {UtcClock.FormatLocalDateTime(record.ReturnDateUtc)}\n" +
            ReturnsLogDetailForm.MoneyLine(
                record.MerchandiseValueMinor, record.DebtCancelledMinor, record.RefundMinor,
                record.RefundMethod, record.FinancialAccountId, record.FinancialAccountNameAr,
                record.FinancialAccountIsActive, currency);
        var lines = record.Items.Zip(receipt.Lines, (item, printed) => (
            item.MedicineArabicName,
            item.BatchNumber ?? "",
            item.ExpiryDate ?? "",
            printed.QuantityText,
            Money.Format(item.ValueMinor, currency)
        )).ToList();
        return new ReturnsLogDetailForm(
            "تفاصيل مرتجع المشتريات",
            summary,
            lines,
            () => ReceiptPrinter.PreviewPurchaseReturn(receipt, _services.CurrentSettings, owner: FindForm()))
        {
            LineRecords = record.Items.Select(i => (i.MedicineId, i.BatchId)).ToList()
        };
    }

    private User? FindUser(string userId) =>
        _services.Users.GetAll(includeInactive: true).FirstOrDefault(user => user.Id == userId);

    private ReturnsLogRow? SelectedRow()
    {
        if (_grid.SelectedRows.Count == 0)
            return null;
        var id = _grid.SelectedRows[0].Cells["Id"].Value?.ToString();
        var kind = _grid.SelectedRows[0].Cells["Kind"].Value?.ToString();
        return _report.Rows.FirstOrDefault(r => r.Id == id && r.Kind == kind);
    }

    private static WesternDateField CreateDatePicker(DateTime value)
    {
        var field = new WesternDateField { Value = value.Date, Dock = DockStyle.Fill };
        field.MinimumSize = new Size(field.RequiredWidth, 0);
        return field;
    }

    private static KryptonComboBox CreateCombo(string[] items)
    {
        var combo = new KryptonComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        combo.Items.AddRange(items);
        AppTheme.StyleCombo(combo);
        combo.RightToLeft = RightToLeft.Yes;
        return combo;
    }

    private static Label Caption(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextMuted,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White
    };

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var width = Math.Max(minWidth, textW + 56);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private sealed class AccountComboItem(string? id, string label)
    {
        public string? Id { get; } = id;
        public string Label { get; } = label;
        public override string ToString() => Label;
    }
}
