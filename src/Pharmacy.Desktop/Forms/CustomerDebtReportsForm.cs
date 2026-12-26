using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CustomerDebtReportsForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly KryptonDateTimePicker _dtFrom;
    private readonly KryptonDateTimePicker _dtTo;
    private readonly KryptonDataGridView _agingGrid;
    private readonly KryptonDataGridView _collectionGrid;
    private readonly Label _agingSummary;
    private readonly Label _collectionSummary;
    private readonly PharmacyTabHost _tabs;
    private CapturedGridPager _agingPager = null!;
    private CapturedGridPager _collectionPager = null!;
    private int _selectedTab;
    private CustomerAgingReport _aging = new();
    private CustomerCollectionLog _collections = new();

    public int AgingRowCount => _aging.Rows.Count;
    public int CollectionRowCount => _collections.Rows.Count;
    public CustomerAgingReport Aging => _aging;
    public CustomerCollectionLog Collections => _collections;

    public CustomerDebtReportsForm(AppServices services)
    {
        _services = services;
        Text = "أعمار الديون وسجل التحصيل";
        Size = new Size(1100, 720);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _dtFrom = CreateDatePicker(monthStart);
        _dtTo = CreateDatePicker(DateTime.Today);

        var btnShow = new KryptonButton { Text = "عرض", Size = new Size(90, 36) };
        AppTheme.StylePrimaryButton(btnShow, 10f);
        btnShow.Click += (_, _) => Reload();
        var btnExport = new KryptonButton { Text = "تصدير CSV", Size = new Size(120, 36) };
        AppTheme.StyleSecondaryButton(btnExport, 10f);
        btnExport.Click += (_, _) => Export();
        var btnPrint = new KryptonButton { Text = "طباعة", Size = new Size(100, 36) };
        AppTheme.StyleSecondaryButton(btnPrint, 10f);
        btnPrint.Click += (_, _) => Print();
        var btnClose = new KryptonButton { Text = "إغلاق", Size = new Size(90, 36) };
        AppTheme.StyleSecondaryButton(btnClose, 10f);
        btnClose.Click += (_, _) => Close();

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(12, 6, 12, 6),
            BackColor = Color.White
        };
        toolbar.Controls.Add(btnClose);
        toolbar.Controls.Add(btnPrint);
        toolbar.Controls.Add(btnExport);
        toolbar.Controls.Add(btnShow);
        toolbar.Controls.Add(_dtTo);
        toolbar.Controls.Add(Caption("إلى"));
        toolbar.Controls.Add(_dtFrom);
        toolbar.Controls.Add(Caption("من"));

        _agingSummary = SummaryLabel();
        _collectionSummary = SummaryLabel();
        _agingGrid = CreateGrid(
            ("Code", "الرمز"), ("Name", "العميل"), ("Phone", "الهاتف"),
            ("D0", "0-30"), ("D31", "31-60"), ("D61", "61-90"), ("D90", "+90"), ("Total", "الإجمالي"));
        _collectionGrid = CreateGrid(
            ("Number", "رقم السند"), ("Date", "التاريخ"), ("Customer", "العميل"),
            ("Account", "الحساب المالي"), ("Employee", "الموظف"), ("Amount", "المبلغ"),
            ("Alloc", "التوزيع / الملاحظة"));

        var agingHost = Wrap(_agingGrid, _agingSummary, out _agingPager);
        var collectionHost = Wrap(_collectionGrid, _collectionSummary, out _collectionPager);
        _tabs = new PharmacyTabHost { Dock = DockStyle.Fill };
        _tabs.AddPage("أعمار ديون العملاء", agingHost);
        _tabs.AddPage("سجل التحصيل", collectionHost);
        _tabs.UseDialogLayout();
        _tabs.SetBeforeSelect((_, next) =>
        {
            _selectedTab = next;
            return true;
        });

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_tabs);
        host.Controls.Add(toolbar);
        Reload();
    }

    public void Reload()
    {
        var from = _dtFrom.Value.Date;
        var to = _dtTo.Value.Date;
        _aging = _services.PartyStatements.GetCustomerAging(to);
        _collections = _services.PartyStatements.GetCustomerCollectionLog(from, to);
        BindAging();
        BindCollections();
    }

    public void SetPeriodForTests(DateTime from, DateTime to)
    {
        _dtFrom.Value = from.Date;
        _dtTo.Value = to.Date;
        Reload();
    }

    private void BindAging()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _agingSummary.Text =
            $"\u200Fحتى {_aging.AsOfLocalDate:yyyy/MM/dd}  ·  0-30: {Money.Format(_aging.TotalCurrentMinor, cur)}" +
            $"  ·  31-60: {Money.Format(_aging.TotalDays31To60Minor, cur)}" +
            $"  ·  61-90: {Money.Format(_aging.TotalDays61To90Minor, cur)}" +
            $"  ·  +90: {Money.Format(_aging.TotalOver90Minor, cur)}" +
            $"  ·  الإجمالي: {Money.Format(_aging.TotalMinor, cur)}";
        _agingGrid.Rows.Clear();
        foreach (var row in _aging.Rows)
        {
            _agingGrid.Rows.Add(
                string.IsNullOrWhiteSpace(row.CustomerCode) ? "—" : row.CustomerCode,
                row.CustomerName,
                string.IsNullOrWhiteSpace(row.Phone) ? "—" : row.Phone,
                Money.Format(row.CurrentMinor, cur),
                Money.Format(row.Days31To60Minor, cur),
                Money.Format(row.Days61To90Minor, cur),
                Money.Format(row.Over90Minor, cur),
                Money.Format(row.TotalMinor, cur));
        }

        _agingPager.Capture(resetPage: true);
    }

    private void BindCollections()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _collectionSummary.Text =
            $"\u200Fعدد التحصيلات: {_collections.PaymentCount}  ·  الإجمالي: {Money.Format(_collections.TotalMinor, cur)}";
        _collectionGrid.Rows.Clear();
        foreach (var row in _collections.Rows)
        {
            var alloc = string.IsNullOrWhiteSpace(row.AllocationText) ? "" : row.AllocationText;
            if (!string.IsNullOrWhiteSpace(row.Notes))
                alloc = string.IsNullOrWhiteSpace(alloc) ? row.Notes : alloc + " · " + row.Notes;
            _collectionGrid.Rows.Add(
                string.IsNullOrWhiteSpace(row.PaymentNumber) ? "—" : row.PaymentNumber,
                UtcClock.FormatLocalDateTime(row.PaidAtUtc),
                HumanIdRules.FormatNameWithCode(row.CustomerName, row.CustomerCode),
                FinancialAccountDisplay.AccountColumn(row.FinancialAccountId, row.FinancialAccountNameAr, row.FinancialAccountIsActive),
                HumanIdRules.FormatNameWithCode(row.EmployeeName, row.EmployeeCode),
                Money.Format(row.AmountMinor, cur),
                string.IsNullOrWhiteSpace(alloc) ? "—" : alloc);
        }

        _collectionPager.Capture(resetPage: true);
    }

    private void Export()
    {
        var aging = ActiveIsAging();
        var grid = aging ? _agingGrid : _collectionGrid;
        var pager = aging ? _agingPager : _collectionPager;
        pager.ShowAll();
        try { ReportExportHelper.ExportGridToCsv(grid, aging ? "customer_aging" : "customer_collections", this); }
        finally { pager.ShowPage(); }
    }

    private void Print()
    {
        var aging = ActiveIsAging();
        var grid = aging ? _agingGrid : _collectionGrid;
        var pager = aging ? _agingPager : _collectionPager;
        var title = aging ? "أعمار ديون العملاء" : "سجل تحصيل ديون العملاء";
        var summary = aging ? _agingSummary.Text.TrimStart('\u200F') : _collectionSummary.Text.TrimStart('\u200F');
        var subtitle = $"من {_dtFrom.Value:yyyy/MM/dd} إلى {_dtTo.Value:yyyy/MM/dd} - {_services.CurrentSettings.PharmacyName}";
        pager.ShowAll();
        try { ReportExportHelper.PrintGridPreview(grid, title, subtitle, summary, this); }
        finally { pager.ShowPage(); }
    }

    private bool ActiveIsAging() => _selectedTab == 0;

    private static Panel Wrap(KryptonDataGridView grid, Label summary, out CapturedGridPager pager)
    {
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8) };
        host.Controls.Add(grid);
        pager = CapturedGridPager.Attach(host, grid);
        host.Controls.Add(summary);
        return host;
    }

    private static Label SummaryLabel() => new()
    {
        Dock = DockStyle.Top,
        Height = 36,
        Font = AppTheme.FontRegular(10f),
        ForeColor = AppTheme.TextPrimary,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White
    };

    private static Label Caption(string text) => new()
    {
        Text = "\u200F" + text,
        AutoSize = true,
        Padding = new Padding(8, 8, 4, 0),
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextMuted
    };

    private static KryptonDateTimePicker CreateDatePicker(DateTime value) => new()
    {
        Format = DateTimePickerFormat.Custom,
        CustomFormat = "yyyy/MM/dd",
        Value = value.Date,
        Width = 140,
        Height = 32
    };

    private static KryptonDataGridView CreateGrid(params (string Name, string Header)[] columns)
    {
        var grid = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(grid);
        grid.RightToLeft = RightToLeft.Yes;
        foreach (var (name, header) in columns)
            grid.Columns.Add(name, header);
        foreach (DataGridViewColumn col in grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }

        return grid;
    }
}
