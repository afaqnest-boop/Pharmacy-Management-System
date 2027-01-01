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
    private readonly WesternDateField _dtFrom;
    private readonly WesternDateField _dtTo;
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
        Size = PopupStyle.FormSize(1160, 820);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);
        AppTheme.CloseOnEscape(this);

        var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _dtFrom = PopupStyle.DateField(monthStart);
        _dtTo = PopupStyle.DateField(DateTime.Today);

        var toolbar = PopupStyle.FilterBar(
            start: [PopupStyle.Caption("من"), _dtFrom, PopupStyle.Caption("إلى"), _dtTo, PopupStyle.Button("عرض", Reload, primary: true)],
            end: [PopupStyle.Button("إغلاق", Close), PopupStyle.PrintButton("طباعة", Print), PopupStyle.Button("\u202Bتصدير CSV\u202C", Export)]);

        _agingSummary = SummaryLabel();
        _collectionSummary = SummaryLabel();
        _agingGrid = CreateGrid(
            ("Code", "الرمز"), ("Name", "العميل"), ("Phone", "الهاتف"),
            ("D0", "0-30"), ("D31", "31-60"), ("D61", "61-90"), ("D90", "+90"), ("Total", "الإجمالي"), ("LastPayment", "آخر دفعة"));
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
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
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
        _agingSummary.Text = PopupStyle.Rtl(
            $"حتى {_aging.AsOfLocalDate:yyyy/MM/dd}  ·  0-30: {Money.Format(_aging.TotalCurrentMinor, cur)}" +
            $"  ·  31-60: {Money.Format(_aging.TotalDays31To60Minor, cur)}" +
            $"  ·  61-90: {Money.Format(_aging.TotalDays61To90Minor, cur)}" +
            $"  ·  +90: {Money.Format(_aging.TotalOver90Minor, cur)}" +
            $"  ·  الإجمالي: {Money.Format(_aging.TotalMinor, cur)}");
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
                Money.Format(row.TotalMinor, cur),
                LastPaymentText(row, _aging.AsOfLocalDate));
        }

        PopupStyle.FitColumns(_agingGrid, "Name");
        _agingPager.Capture(resetPage: true);
    }

    /// <summary>The day, and how long before the report day it was.</summary>
    public static string LastPaymentText(CustomerAgingRow row, DateTime asOf)
    {
        if (row.LastPaymentAtUtc is null)
            return "لم يسدد";
        var day = UtcClock.ParseUtc(row.LastPaymentAtUtc).ToLocalTime().Date;
        var days = (asOf.Date - day).Days;
        return PopupStyle.Ltr(day.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture))
            + (days <= 0 ? " (اليوم)" : $" (منذ {days} يوم)");
    }

    private void BindCollections()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _collectionSummary.Text = PopupStyle.Rtl(
            $"عدد التحصيلات: {_collections.PaymentCount}  ·  الإجمالي: {Money.Format(_collections.TotalMinor, cur)}");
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

        PopupStyle.FitColumns(_collectionGrid, "Customer", "Account", "Employee", "Alloc");
        _collectionPager.Capture(resetPage: true);
    }

    private void Export()
    {
        var aging = ActiveIsAging();
        var grid = aging ? _agingGrid : _collectionGrid;
        var pager = aging ? _agingPager : _collectionPager;
        pager.ShowAll();
        try
        {
            if (ReportExportHelper.ExportGridToCsv(grid, aging ? "customer_aging" : "customer_collections", this))
                _services.LogExport(aging ? "أعمار ديون العملاء" : "سجل تحصيل ديون العملاء", grid.Rows.Count);
        }
        finally { pager.ShowPage(); }
    }

    private void Print()
    {
        var aging = ActiveIsAging();
        var grid = aging ? _agingGrid : _collectionGrid;
        var pager = aging ? _agingPager : _collectionPager;
        var title = aging ? "أعمار ديون العملاء" : "سجل تحصيل ديون العملاء";
        var subtitle = $"من {_dtFrom.Value:yyyy/MM/dd} إلى {_dtTo.Value:yyyy/MM/dd} - {_services.CurrentSettings.PharmacyName}";
        pager.ShowAll();
        try { ReportExportHelper.PrintGridPreview(grid, title, subtitle, _services.PrintContext, this); }
        finally { pager.ShowPage(); }
    }

    private bool ActiveIsAging() => _selectedTab == 0;

    private static Panel Wrap(KryptonDataGridView grid, Label summary, out CapturedGridPager pager)
    {
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8) };
        host.Controls.Add(grid);
        pager = CapturedGridPager.Attach(host, grid, hideWhenSinglePage: true);
        PopupStyle.PrepareGrid(grid, openOnDoubleClick: true);
        GridPageScrollHost.Wrap(host, null, grid);
        host.Controls.Add(summary);
        return host;
    }

    private static Label SummaryLabel()
    {
        var label = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(8, 4, 8, 6),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };
        PopupStyle.AutoHeight(label);
        return label;
    }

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
