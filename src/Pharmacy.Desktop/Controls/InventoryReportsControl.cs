using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Search;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>«تقارير المخزون»: every report about quantities, in groups, over one table.</summary>
public sealed class InventoryReportsControl : UserControl, IRefreshableScreen
{
    private sealed record Choice(string Label, object? Value)
    {
        public override string ToString() => Label;
    }

    private readonly AppServices _services;
    private readonly InventoryReportBuilder _builder;
    private readonly ReportTypeChooser _section = new(InventoryReportCatalog.Sections, columns: 6, tileMinWidth: 180) { Dock = DockStyle.Top, AccessibleName = "مجموعة التقارير", Name = "inventoryReportSection" };
    private readonly ReportTypeChooser _reports = new(ReportsOf(0).Select(r => r.Title).ToList(), columns: 4) { Dock = DockStyle.Top, Name = "inventoryReportType" };
    private readonly Panel _filterCard = AppTheme.CreateCardPanel(new Padding(12, 8, 12, 10));
    private readonly FlowLayoutPanel _filters = new()
    {
        Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft,
        WrapContents = true, BackColor = Color.White, RightToLeft = RightToLeft.No, Padding = new Padding(0, 4, 0, 0)
    };
    private readonly DateRangeFilter _period;
    private readonly KryptonTextBox _txtSearch = new() { Width = 380 };
    private readonly KryptonComboBox _medicine = Combo("الدواء");
    private readonly KryptonComboBox _view = Combo("العرض");
    private readonly KryptonComboBox _category = Combo("الفئة");
    private readonly KryptonComboBox _supplier = Combo("المورد");
    private readonly KryptonComboBox _status = Combo("حالة المخزون");
    private readonly KryptonComboBox _expiry = Combo("فترة الصلاحية");
    private readonly KryptonComboBox _movementType = Combo("نوع الحركة");
    private readonly KryptonComboBox _employee = Combo("الموظف");
    private readonly KryptonComboBox _days = Combo("المدة");
    private readonly KryptonComboBox _cover = Combo("مدة التغطية");
    private readonly KryptonComboBox _difference = Combo("الفروقات");
    private readonly List<(InventoryFilters Filter, Control Group)> _groups = [];
    private readonly KryptonButton _btnPrint;
    private readonly KryptonButton _btnExport;
    private readonly KryptonButton _btnOpen;
    private readonly KryptonButton _btnStatement;
    private readonly KryptonButton _btnMedicine;
    private readonly Label _lblTitle;
    private readonly Label _lblHint;
    private readonly Label _lblTotals;
    private readonly KryptonDataGridView _grid = new() { Dock = DockStyle.Fill };
    private readonly GridPagerBar _pager = new();
    private readonly System.Windows.Forms.Timer _typing = new() { Interval = 300 };

    private IReadOnlyList<(StockItem Item, string Text)> _items = [];
    private InventoryReport _report = InventoryReportCatalog.All[0];
    private InventoryReportRequest? _shown;
    private InventoryReportResult? _result;
    private (string Key, bool Descending)? _sort;
    private int _version;
    private bool _filling;

    /// <summary>The user asked for the record behind a row; the main window opens it on its own screen.</summary>
    public event Action<InventoryReportLine>? OpenRequested;

    public InventoryReportsControl(AppServices services)
    {
        services.RequireScreen(AppNavKeys.InventoryReports);
        _services = services;
        _builder = new InventoryReportBuilder(services.Reports);
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        AppTheme.StyleTextBox(_txtSearch);
        AppShortcuts.MarkSearch(_txtSearch);
        _txtSearch.CueHint.CueHintText = "الاسم أو الرمز أو الباركود أو التشغيلة أو رقم المستند";
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.AccessibleName = "بحث";
        _typing.Tick += (_, _) =>
        {
            _typing.Stop();
            SearchChanged();
        };
        _txtSearch.TextChanged += (_, _) =>
        {
            _typing.Stop();
            if (!_filling)
                _typing.Start();
        };

        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _period = new DateRangeFilter("هذا الشهر",
            PopupStyle.Button("اليوم", () => _period!.Choose(DateTime.Today, DateTime.Today)),
            PopupStyle.Button("الشهر الماضي", () => _period!.Choose(month.AddMonths(-1), month.AddDays(-1))),
            PopupStyle.Button("آخر 90 يوماً", () => _period!.Choose(DateTime.Today.AddDays(-89), DateTime.Today)),
            PopupStyle.Button("هذا العام", () => _period!.Choose(new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today)));
        _period.SetStart(month, DateTime.Today);
        _period.RangeChanged += (_, _) => Run();

        AddGroup(InventoryFilters.None, "بحث", _txtSearch);
        AddGroup(InventoryFilters.Medicine, "الدواء", _medicine);
        AddGroup(InventoryFilters.View, "العرض", _view);
        AddGroup(InventoryFilters.Status, "حالة المخزون", _status);
        AddGroup(InventoryFilters.Expiry, "الصلاحية", _expiry);
        AddGroup(InventoryFilters.Days, "المبيعات خلال", _days);
        AddGroup(InventoryFilters.CoverDays, "الطلب يكفي", _cover);
        AddGroup(InventoryFilters.MovementType, "نوع الحركة", _movementType);
        AddGroup(InventoryFilters.Difference, "الأصناف", _difference);
        AddGroup(InventoryFilters.Category, "الفئة", _category);
        AddGroup(InventoryFilters.Supplier, "المورد", _supplier);
        AddGroup(InventoryFilters.Employee, "الموظف", _employee);

        Fill(_status, new Choice("الكل", null), new Choice("متوفر", StockLevel.Available), new Choice("ناقص", StockLevel.Low),
            new Choice("نفد", StockLevel.Out), new Choice("عليه كمية منتهية", "expired"));
        Fill(_expiry, [new Choice("كل التواريخ", 0), new Choice("منتهي الصلاحية", -1),
            .. InventoryReportRules.ExpiryPeriods.Select(d => new Choice($"خلال {d} يوماً", d)), new Choice("أكثر من 180 يوماً", 181)]);
        Fill(_days, [.. new[] { 30, 60, 90, 180, 365 }.Select(d => new Choice($"آخر {d} يوماً", d))]);
        Fill(_cover, [.. new[] { 15, 30, 45, 60, 90 }.Select(d => new Choice($"{d} يوماً", d))]);
        Fill(_difference, new Choice("كل المعدود", false), new Choice("الفروقات فقط", true));
        Select(_days, InventoryReportRules.DefaultAnalysisDays);
        Select(_cover, InventoryReportRules.DefaultCoverDays);

        _section.SelectedIndexChanged += (_, _) => ChooseReport(ReportsOf(_section.SelectedIndex)[0]);
        _reports.SelectedIndexChanged += (_, _) => ChooseReport(ReportsOf(_section.SelectedIndex)[_reports.SelectedIndex]);

        _filterCard.Dock = DockStyle.Top;
        _filterCard.RightToLeft = RightToLeft.No;
        // Docked to the top, the last one added is the highest.
        _filterCard.Controls.AddRange([_filters, _period, _reports, Gap(6), _section]);
        foreach (Control part in _filterCard.Controls)
        {
            part.SizeChanged += (_, _) => FitFilterCard();
            part.VisibleChanged += (_, _) => FitFilterCard();
        }

        _btnPrint = PopupStyle.PrintButton("طباعة التقرير", Print);
        _btnExport = PopupStyle.Button("تصدير جدول", Export);
        _btnOpen = PopupStyle.Button("فتح السجل", OpenSelected);
        _btnMedicine = PopupStyle.Button("الدواء في المخزون", () => Open(medicine: true));
        _btnStatement = PopupStyle.Button("كشف حركة الدواء", () =>
        {
            if (SelectedLine()?.MedicineId is { } id)
                ShowStatement(id);
        });
        var actions = PopupStyle.FilterBar([_btnOpen, _btnMedicine, _btnStatement], [_btnPrint, _btnExport]);

        _lblTitle = Line(AppTheme.FontBold(12f), AppTheme.TextPrimary);
        _lblHint = Line(AppTheme.FontRegular(10.5f), AppTheme.TextMuted);
        _lblTotals = Line(AppTheme.FontBold(10.5f), AppTheme.PrimaryDark);
        PopupStyle.AutoHeight(_lblHint);
        PopupStyle.AutoHeight(_lblTotals);

        AppTheme.StyleDataGrid(_grid);
        PurchasesControl.ApplyGridRtlAlignment(_grid);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                OpenSelected();
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.ColumnIndex >= 0)
                SortBy(_grid.Columns[e.ColumnIndex].Name);
        };
        _pager.PageChanged += (_, _) => ShowPage();

        var card = AppTheme.CreateCardPanel(new Padding(14, 12, 14, 12));
        card.Dock = DockStyle.Fill;
        card.RightToLeft = RightToLeft.No;
        card.Controls.Add(_grid);
        card.Controls.Add(_pager);
        card.Controls.Add(actions);
        card.Controls.Add(_lblTotals);
        card.Controls.Add(_lblHint);
        card.Controls.Add(_lblTitle);
        Controls.Add(card);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10, BackColor = AppTheme.CanvasBg });
        Controls.Add(_filterCard);
        GridPageScrollHost.Wrap(this, null, _grid);
        ShowFilters();
        UpdateButtons();
    }

    private static List<InventoryReport> ReportsOf(int section) => InventoryReportCatalog.All.Where(r => r.Section == section).ToList();

    // ── What to show ────────────────────────────────────────────────────────

    public void RefreshData()
    {
        var items = _services.Reports.GetStockItems().Values.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _items = items.Select(i => (i, SearchText.Document(i.Name, i.ScientificName, i.Code, i.Barcode))).ToList();
        Refill(_category, "كل الفئات", items.Select(InventoryReportBuilder.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).Select(c => new Choice(c, c)));
        Refill(_supplier, "كل الموردين", _services.Suppliers.GetAll().Select(s => new Choice(HumanIdRules.FormatNameWithCode(s.Name, s.Code), s.Id)));
        Refill(_employee, "كل الموظفين", _services.Users.GetAll(includeInactive: true).OrderBy(u => u.FullName, StringComparer.CurrentCultureIgnoreCase)
            .Select(u => new Choice(HumanIdRules.FormatNameWithCode(u.FullName, u.Code), u.Id)));
        FillMedicines();
        Run(keepPage: true);
    }

    /// <summary>Opens a report by its place in <see cref="InventoryReportCatalog.All"/>.</summary>
    public void ShowReport(int index) => ShowReport(InventoryReportCatalog.All[index]);

    /// <summary>The whole history of one medicine, from its first movement.</summary>
    public void ShowStatement(string medicineId)
    {
        var first = _services.Reports.GetStockMovements(new DateTime(2000, 1, 1), DateTime.Today, medicineId).Select(m => m.OccurredAtUtc).Min(StringComparer.Ordinal);
        _filling = true;
        try
        {
            _txtSearch.Text = "";
            FillMedicines(medicineId);
            Select(_movementType, null);
            // Only ever wider, so the next report still shows at least the period chosen before.
            var start = first is null ? DateTime.Today : UtcClock.ParseUtc(first).ToLocalTime().Date;
            _period.Choose(start < _period.Period.From.Date ? start : _period.Period.From.Date, DateTime.Today);
        }
        finally { _filling = false; }
        ShowReport(InventoryReportCatalog.All.First(r => r.Kind == InventoryReportKind.Statement));
    }

    private void ShowReport(InventoryReport report)
    {
        _filling = true;
        try
        {
            _section.SelectIndex(report.Section);
            _reports.SetTitles(ReportsOf(report.Section).Select(r => r.Title).ToList(), ReportsOf(report.Section).IndexOf(report));
        }
        finally { _filling = false; }
        ChooseReport(report);
    }

    private void ChooseReport(InventoryReport report)
    {
        if (_filling)
            return;
        if (report.Section != _report.Section)
            _reports.SetTitles(ReportsOf(report.Section).Select(r => r.Title).ToList(), ReportsOf(report.Section).IndexOf(report));
        _report = report;
        _sort = null;
        ShowFilters();
        Run();
    }

    private void ShowFilters()
    {
        _filling = true;
        try
        {
            if (_report.Views.Length > 0)
                Fill(_view, [.. _report.Views.Select((v, i) => new Choice(v, i))]);
            var types = _report.Kind == InventoryReportKind.Adjustments ? InventoryReportRules.AdjustmentTypes : InventoryReportRules.MovementTypes;
            Refill(_movementType, "كل الحركات", types.Select(t => new Choice(InventoryReportRules.MovementLabel(t), t)));
        }
        finally { _filling = false; }
        _period.Visible = _report.Filters.HasFlag(InventoryFilters.Period);
        foreach (var (filter, group) in _groups)
            group.Visible = _report.Filters.HasFlag(filter);
        FitFilterCard();
    }

    private void SearchChanged()
    {
        if (_report.Kind == InventoryReportKind.Statement)
            FillMedicines();
        Run();
    }

    /// <summary>Medicines that match the search box, the closest first. One already chosen stays until something else is typed.</summary>
    private void FillMedicines(string? chosen = null)
    {
        chosen ??= Value(_medicine) as string;
        var text = _txtSearch.Text;
        var found = SearchText.Terms(text).Count == 0
            ? _items.Where(i => i.Item.MedicineId == chosen || i.Item.IsListed).Select(i => i.Item).ToList()
            : _items.Select(i => (i.Item, Tier: SearchText.MatchTier(text, i.Text))).Where(i => i.Tier is not null).OrderBy(i => i.Tier).Select(i => i.Item).ToList();
        var before = _filling;
        _filling = true;
        try
        {
            Fill(_medicine, [new Choice(found.Count == 0 ? "لا يوجد دواء بهذا الاسم" : "اختر الدواء", null),
                .. found.Select(i => new Choice(HumanIdRules.FormatNameWithCode(i.Name, i.Code), i.MedicineId))]);
            _medicine.SelectedIndex = found.FindIndex(i => i.MedicineId == chosen) is >= 0 and var at ? at + 1
                : found.Count > 0 && SearchText.Terms(text).Count > 0 ? 1 : 0;
        }
        finally { _filling = before; }
    }

    private InventoryReportRequest Request()
    {
        bool Uses(InventoryFilters filter) => _report.Filters.HasFlag(filter);
        return new InventoryReportRequest(_report)
        {
            From = _period.Period.From.Date,
            To = _period.Period.To.Date,
            // In the statement the box only finds the medicine.
            Search = Uses(InventoryFilters.Medicine) ? "" : _txtSearch.Text.Trim(),
            MedicineId = Uses(InventoryFilters.Medicine) ? Value(_medicine) as string : null,
            Category = Uses(InventoryFilters.Category) ? Value(_category) as string : null,
            SupplierId = Uses(InventoryFilters.Supplier) ? Value(_supplier) as string : null,
            EmployeeId = Uses(InventoryFilters.Employee) ? Value(_employee) as string : null,
            MovementType = Uses(InventoryFilters.MovementType) ? Value(_movementType) as string : null,
            Level = Uses(InventoryFilters.Status) ? Value(_status) as StockLevel? : null,
            WithExpiredOnly = Uses(InventoryFilters.Status) && Value(_status) is "expired",
            View = Uses(InventoryFilters.View) ? (int)Value(_view)! : 0,
            ExpiryDays = Uses(InventoryFilters.Expiry) ? (int)Value(_expiry)! : 0,
            Days = (int)Value(_days)!,
            CoverDays = (int)Value(_cover)!,
            DifferencesOnly = Uses(InventoryFilters.Difference) && Value(_difference) is true
        };
    }

    /// <summary>Reads the report away from the window, which stays usable. Only the last request is shown.</summary>
    private void Run(bool keepPage = false)
    {
        if (_filling)
            return;
        _typing.Stop();
        var request = Request();
        var version = ++_version;
        var page = keepPage ? _pager.PageIndex : 0;
        Loading = true;
        _lblTitle.Text = PopupStyle.Rtl(request.Report.Title);
        _lblHint.Text = PopupStyle.Rtl(request.Report.Hint);
        _lblTotals.Text = PopupStyle.Rtl("جارٍ تحميل التقرير…");
        UpdateButtons();
        // The handle has to exist before another thread can hand the result back to this one.
        _ = Handle;
        Task.Run(() =>
        {
            InventoryReportResult? result = null;
            string? failure = null;
            try { result = _builder.Build(request); }
            catch (Exception ex) { failure = ex.Message; }
            try { BeginInvoke(() => Show(request, version, page, result, failure)); }
            catch (InvalidOperationException) { /* The screen was closed while the report was being read. */ }
        });
    }

    private void Show(InventoryReportRequest request, int version, int page, InventoryReportResult? result, string? failure)
    {
        if (version != _version || IsDisposed)
            return;
        Loading = false;
        _shown = request;
        _result = result;
        if (failure is not null)
        {
            _grid.Rows.Clear();
            _pager.Bind(0, resetToFirstPage: true);
            _lblTotals.Text = PopupStyle.Rtl("تعذر تحميل التقرير: " + failure);
            UpdateButtons();
            return;
        }
        if (_sort is { } sort && ColumnIndex(sort.Key) is >= 0 and var column)
            _result = result!.SortedBy(column, sort.Descending);
        else
            _sort = null;
        ShowColumns();
        _pager.Bind(_result!.Lines.Count, resetToFirstPage: true);
        _pager.GoToPage(page);
        ShowPage();
        _lblTotals.Text = PopupStyle.Rtl(Totals(_result));
    }

    // ── Table ───────────────────────────────────────────────────────────────

    public bool Loading { get; private set; }

    private string? Currency => _services.CurrentSettings.CurrencySymbol;

    private int ColumnIndex(string key) => _result?.Columns.ToList().FindIndex(c => c.Key == key) ?? -1;

    private void ShowColumns()
    {
        _grid.Rows.Clear();
        var columns = _result!.Columns;
        if (!_grid.Columns.Cast<DataGridViewColumn>().Select(c => (c.Name, c.HeaderText)).SequenceEqual(columns.Select(c => (c.Key, c.Header))))
        {
            _grid.Columns.Clear();
            foreach (var column in columns)
                _grid.Columns[_grid.Columns.Add(column.Key, column.Header)].SortMode = DataGridViewColumnSortMode.Programmatic;
        }
        foreach (DataGridViewColumn column in _grid.Columns)
            column.HeaderCell.SortGlyphDirection = _sort?.Key != column.Name ? SortOrder.None : _sort.Value.Descending ? SortOrder.Descending : SortOrder.Ascending;
    }

    /// <summary>Only the page on show is ever put in the grid, however long the report is.</summary>
    private void ShowPage()
    {
        if (_result is null)
            return;
        _grid.Rows.Clear();
        foreach (var line in _pager.CurrentSlice(_result.Lines))
        {
            var row = _grid.Rows[_grid.Rows.Add(_result.Columns.Select((c, i) => Screen(i, line.Values[i])).ToArray<object>())];
            row.Tag = line;
            if (line.Dimmed)
                row.DefaultCellStyle.ForeColor = AppTheme.TextMuted;
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = cell.Value?.ToString() ?? "";
        }
        PopupStyle.FitColumns(_grid, "Medicine", "Supplier", "Notes", "Reason", "Employee");
        // A name must stay recognisable; a wide table scrolls sideways instead.
        if (_grid.Columns["Medicine"] is { } name)
            name.MinimumWidth = Math.Max(name.MinimumWidth, Math.Min((int)name.FillWeight, 230));
        if (_grid.Rows.Count > 0)
            _grid.Rows[0].Selected = true;
        UpdateButtons();
    }

    private string Screen(int column, object? value)
    {
        var text = _result!.Cell(column, value, Currency, isolate: true);
        // Dates, codes and negative figures would be turned around inside a right-to-left cell.
        var reversed = value is < 0L || value is string { Length: > 0 } && _result.Columns[column] is { Kind: ReportCellKind.DateTime } or { Key: "Batch" or "Document" or "Expiry" or "Code" or "Barcode" };
        return reversed && _result.Columns[column].Kind != ReportCellKind.Money ? PopupStyle.Ltr(text) : text;
    }

    private string Totals(InventoryReportResult result)
    {
        if (result.Lines.Count == 0)
            return result.EmptyMessage ?? "لا توجد نتائج.";
        var parts = result.Columns.Select((c, i) => (c, i)).Where(x => result.Totals[x.i] is not null)
            .Select(x => $"{x.c.Header}: {Screen(x.i, result.Totals[x.i])}");
        return string.Join("   |   ", parts.Prepend($"عدد السجلات: {result.Lines.Count}"));
    }

    /// <summary>First click sorts upwards, the next one downwards.</summary>
    private void SortBy(string key)
    {
        if (_result is null || Loading || ColumnIndex(key) is not (>= 0 and var column))
            return;
        _sort = (key, _sort?.Key == key && !_sort.Value.Descending);
        _result = _result.SortedBy(column, _sort.Value.Descending);
        ShowColumns();
        _pager.Bind(_result.Lines.Count, resetToFirstPage: true);
        ShowPage();
    }

    // ── Actions ─────────────────────────────────────────────────────────────

    private InventoryReportLine? SelectedLine() => _grid.SelectedRows.Count == 0 ? null : _grid.SelectedRows[0].Tag as InventoryReportLine;

    private void UpdateButtons()
    {
        var line = Loading ? null : SelectedLine();
        _btnPrint.Enabled = _btnExport.Enabled = !Loading && _result is { Lines.Count: > 0 };
        _btnOpen.Enabled = line?.MedicineId is not null || line?.DocumentId is not null;
        _btnMedicine.Enabled = line?.MedicineId is not null;
        _btnStatement.Enabled = line?.MedicineId is not null && _report.Kind != InventoryReportKind.Statement;
    }

    private void OpenSelected() => Open(medicine: false);

    private void Open(bool medicine)
    {
        if (Loading || SelectedLine() is not { } line || (line.MedicineId is null && line.DocumentId is null))
            return;
        OpenRequested?.Invoke(medicine ? line with { DocumentType = null, DocumentId = null } : line);
    }

    private void Print()
    {
        if (_result is null || _shown is null)
            return;
        try
        {
            ReportExportHelper.PrintTablePreview(_result.ToPrint(_shown.Report.Title, Subtitle(), Currency), _services.PrintContext, FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(FindForm(), ex.Message, "تعذرت الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Export()
    {
        if (_result is null || _shown is null)
            return;
        if (ReportExportHelper.ExportTableToCsv(_result.ToExport(_shown.Report.Title, Currency), "inventory_report", FindForm()))
            _services.LogExport(_shown.Report.Title, _result.Lines.Count);
    }

    /// <summary>The period and every filter in use, so a printed page can be understood on its own.</summary>
    private string Subtitle()
    {
        var uses = _shown!.Report.Filters;
        var parts = new List<string>
        {
            uses.HasFlag(InventoryFilters.Period)
                ? "الفترة " + ReportPeriod.Days(_shown.From, _shown.To).Describe()
                : "المخزون بتاريخ " + DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
        };
        if (_shown.Search.Length > 0)
            parts.Add("بحث: " + _shown.Search);
        foreach (var (filter, combo, caption) in new[]
                 {
                     (InventoryFilters.Medicine, _medicine, "الدواء"), (InventoryFilters.View, _view, "العرض"), (InventoryFilters.Status, _status, "الحالة"),
                     (InventoryFilters.Expiry, _expiry, "الصلاحية"), (InventoryFilters.Days, _days, "المبيعات"), (InventoryFilters.CoverDays, _cover, "الطلب يكفي"),
                     (InventoryFilters.MovementType, _movementType, "النوع"), (InventoryFilters.Difference, _difference, "العرض"),
                     (InventoryFilters.Category, _category, "الفئة"), (InventoryFilters.Supplier, _supplier, "المورد"), (InventoryFilters.Employee, _employee, "الموظف")
                 })
        {
            // «الكل» limits nothing, so it is not worth a line.
            var always = filter is InventoryFilters.Medicine or InventoryFilters.View or InventoryFilters.Days or InventoryFilters.CoverDays;
            if (uses.HasFlag(filter) && (always || combo.SelectedIndex > 0))
                parts.Add($"{caption}: {combo.SelectedItem}");
        }
        if (_shown.Report.Kind == InventoryReportKind.Value)
            parts.Add("القيمة بتكلفة الشراء، والإيراد المتوقع ليس جزءاً منها");
        return string.Join(" · ", parts) + " - " + _services.CurrentSettings.PharmacyName;
    }

    // ── Layout ──────────────────────────────────────────────────────────────

    private void FitFilterCard()
    {
        // Visible is false for everything until the screen itself is on show, so the period is asked for by its report.
        var height = _filterCard.Padding.Vertical + _filterCard.Controls.Cast<Control>()
            .Where(c => c != _period || _report.Filters.HasFlag(InventoryFilters.Period)).Sum(c => c.Height);
        if (_filterCard.Height != height)
            _filterCard.Height = height;
    }


    private static Panel Gap(int height) => new() { Dock = DockStyle.Top, Height = height, BackColor = Color.White };

    private static Label Line(Font font, Color color) => new()
    {
        Dock = DockStyle.Top, Font = font, ForeColor = color, BackColor = Color.White, Height = font.Height + 10,
        TextAlign = ContentAlignment.MiddleRight, RightToLeft = RightToLeft.No, Padding = new Padding(4, 0, 4, 4)
    };

    private static KryptonComboBox Combo(string name) => new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = name };

    private void AddGroup(InventoryFilters filter, string text, Control field)
    {
        if (field is KryptonComboBox combo)
        {
            AppTheme.StyleCombo(combo);
            combo.MaxDropDownItems = 14;
            combo.SelectedIndexChanged += (_, _) => Run();
        }
        var caption = PopupStyle.Caption(text);
        caption.Size = new Size(TextRenderer.MeasureText(text, caption.Font).Width + 24, Math.Max(AppTheme.InputHeight(), field.Height));
        caption.Margin = Padding.Empty;
        field.Margin = Padding.Empty;
        var group = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            BackColor = Color.White, RightToLeft = RightToLeft.No, Margin = new Padding(8, 3, 0, 3)
        };
        group.Controls.AddRange([caption, field]);
        _groups.Add((filter, group));
        _filters.Controls.Add(group);
    }

    private void Fill(KryptonComboBox combo, params Choice[] choices)
    {
        var before = _filling;
        _filling = true;
        try
        {
            combo.Items.Clear();
            combo.Items.AddRange(choices);
            combo.SelectedIndex = 0;
            // Long supplier and medicine names stay whole in the list and shorten in the box.
            var widest = choices.Take(400).Max(c => TextRenderer.MeasureText(c.Label, AppTheme.FontRegular(10.5f)).Width);
            combo.Width = Math.Clamp(widest + 56, 130, 300);
            combo.DropDownWidth = Math.Max(combo.Width, Math.Min(widest + 40, 620));
        }
        finally { _filling = before; }
    }

    /// <summary>New entries behind "all", keeping what was chosen when it is still there.</summary>
    private void Refill(KryptonComboBox combo, string all, IEnumerable<Choice> choices)
    {
        var chosen = Value(combo);
        Fill(combo, [new Choice(all, null), .. choices]);
        Select(combo, chosen);
    }

    private void Select(KryptonComboBox combo, object? value)
    {
        var before = _filling;
        _filling = true;
        try { combo.SelectedIndex = Math.Max(0, combo.Items.Cast<Choice>().ToList().FindIndex(c => Equals(c.Value, value))); }
        finally { _filling = before; }
    }

    private static object? Value(KryptonComboBox combo) => (combo.SelectedItem as Choice)?.Value;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _typing.Dispose();
        base.Dispose(disposing);
    }

    // ── For tests ───────────────────────────────────────────────────────────

    public InventoryReportResult? ResultForTests => _result;
    public InventoryReportRequest? ShownForTests => _shown;
    public void SearchForTests(string text)
    {
        _txtSearch.Text = text;
        _typing.Stop();
        SearchChanged();
    }
    public void ChooseForTests(string filter, object? value)
    {
        Select(_groups.SelectMany(g => g.Group.Controls.OfType<KryptonComboBox>()).First(c => c.AccessibleName == filter), value);
        Run();
    }
    public void SetPeriodForTests(DateTime from, DateTime to) => _period.Choose(from, to);
    public void SortForTests(string key) => SortBy(key);
    public ReportTable ExportForTests() => _result!.ToExport(_shown!.Report.Title, Currency);
}
