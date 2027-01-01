using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Shift history and reports with filters, printing and export. A cashier gets the same panel for own shifts only.</summary>
public sealed class ShiftReportsPanel : UserControl
{
    private readonly AppServices _services;
    private readonly bool _manager;
    private readonly KryptonComboBox _report = Combo(290);
    private readonly KryptonComboBox _cashier = Combo(200);
    private readonly KryptonComboBox _currency = Combo(165);
    private readonly KryptonComboBox _shiftStatus = Combo(150);
    private readonly KryptonComboBox _voucherStatus = Combo(190);
    private readonly WesternDateField _from = PopupStyle.DateField(DateTime.Today.AddDays(-30));
    private readonly WesternDateField _to = PopupStyle.DateField(DateTime.Today);
    private readonly KryptonDataGridView _grid = CashierUi.Grid();
    private readonly Label _note = CashierUi.Note();
    private readonly FlowLayoutPanel _filters;
    private readonly CapturedGridPager _pager;
    private List<CashierSetup> _cashiers = [];
    private CashierReport? _current;
    private bool _loading;

    public ShiftReportsPanel(AppServices services, bool manager)
    {
        _services = services;
        _manager = manager;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        _loading = true;
        Items(_report, manager ? CashierShiftReports.ManagerTitles : CashierShiftReports.CashierTitles);
        Items(_cashier, ["كل الكاشيرين"]);
        Items(_currency, ["كل العملات", .. CashierShiftRules.Currencies.Select(c => c.Symbol)]);
        Items(_shiftStatus, ["كل الورديات", "المفتوحة", "المغلقة"]);
        Items(_voucherStatus, ["كل السندات", HandoverStatuses.Label(HandoverStatuses.Pending), HandoverStatuses.Label(HandoverStatuses.Returned), HandoverStatuses.Label(HandoverStatuses.Approved)]);
        _cashier.Visible = manager;
        foreach (var date in new[] { _from, _to })
            date.Size = new Size(date.RequiredWidth, AppTheme.InputHeight());
        foreach (var combo in new[] { _report, _cashier, _currency, _shiftStatus, _voucherStatus })
            combo.SelectedIndexChanged += (_, _) => RefreshData();

        _filters = CashierUi.Bar(_cashier, FilterCaption("من"), _from, FilterCaption("إلى"), _to, _currency, _shiftStatus, _voucherStatus);
        var top = CashierUi.Bar(_report,
            PopupStyle.Button("عرض", RefreshData, primary: true),
            PopupStyle.Button("تفاصيل الوردية", OpenSelected),
            PopupStyle.PrintButton("طباعة", () => { if (_current is { } r) ReportExportHelper.PrintTablePreview(r.Table, _services.PrintContext, FindForm()); }),
            PopupStyle.Button("\u200Fتصدير CSV", () => { if (_current is { } r) ReportExportHelper.ExportTableToCsv(r.Table, r.Table.Title, FindForm()); }));
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenSelected(); };

        var card = CashierUi.Card(_grid);
        _pager = CapturedGridPager.Attach(card, _grid);
        card.Controls.Add(_note);
        card.Controls.Add(_filters);
        card.Controls.Add(top);
        Controls.Add(card);
        GridPageScrollHost.Wrap(this, null, _grid);
        _loading = false;
    }

    public int RowCountForTests => _current?.Table.Rows.Count ?? 0;
    public void SelectReportForTests(string title) => _report.SelectedItem = title;

    public void RefreshData()
    {
        if (_loading)
            return;
        _loading = true;
        try
        {
            if (_manager)
                LoadCashiers();
            var title = (string)_report.SelectedItem!;
            _filters.Visible = CashierShiftReports.UsesFilters(title);
            var query = new CashierShiftQuery(
                _manager ? _cashier.SelectedIndex > 0 ? _cashiers[_cashier.SelectedIndex - 1].UserId : null : _services.CurrentUser!.Id,
                _from.Value.Date, _to.Value.Date,
                _currency.SelectedIndex > 0 ? (string)_currency.SelectedItem! : null,
                _shiftStatus.SelectedIndex switch { 1 => CashierShiftStatuses.Open, 2 => CashierShiftStatuses.Closed, _ => null },
                _voucherStatus.SelectedIndex switch { 1 => HandoverStatuses.Pending, 2 => HandoverStatuses.Returned, 3 => HandoverStatuses.Approved, _ => null });
            CashierUi.Try(this, () => ShowReport(CashierShiftReports.Build(_services, title, query)));
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowReport(CashierReport report)
    {
        _current = report;
        var table = report.Table;
        CashierUi.SetColumns(_grid, table.Columns.Select(c => c.Header));
        CashierUi.Fill(_grid, table.Rows.Select(r => r.ToArray()), report.ShiftIds);
        _pager.Capture(resetPage: true);
        var totals = table.TotalsRow is { } row
            ? "\n" + string.Join(" · ", row.Select((value, i) => (value, i)).Where(x => x.i > 0 && x.value.Length > 0).Select(x => $"{table.Columns[x.i].Header}: {x.value}"))
            : "";
        _note.Text = PopupStyle.Rtl((table.Subtitle.Length > 0 ? table.Subtitle + " · " : "") + $"عدد السجلات: {table.Rows.Count}{totals}");
    }

    private void LoadCashiers()
    {
        var chosen = _cashier.SelectedIndex > 0 ? _cashiers[_cashier.SelectedIndex - 1].UserId : null;
        _cashiers = _services.CashierShifts.ListCashiers(_services.CurrentUser!);
        Items(_cashier, ["كل الكاشيرين", .. _cashiers.Select(c => c.FullName)]);
        _cashier.SelectedIndex = _cashiers.FindIndex(c => c.UserId == chosen) + 1;
    }

    private void OpenSelected()
    {
        if (_grid.CurrentRow?.Tag is not string shiftId)
        {
            CashierUi.Hint(this, _grid.Rows.Count == 0
                ? "لا توجد نتائج في هذه الفترة."
                : "اختر سطراً يخص وردية من الجدول أولاً.");
            return;
        }
        CashierUi.OpenShift(this, _services, shiftId);
        RefreshData();
    }

    private static KryptonComboBox Combo(int width)
    {
        var combo = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        AppTheme.StyleCombo(combo, 10.5f);
        combo.Width = width;
        return combo;
    }

    private static void Items(KryptonComboBox combo, IEnumerable<string> items)
    {
        combo.Items.Clear();
        foreach (var item in items)
            combo.Items.Add(item);
        combo.SelectedIndex = 0;
    }

    private static Label FilterCaption(string text)
    {
        var label = PopupStyle.Caption(text);
        label.Size = new Size(TextRenderer.MeasureText(text, label.Font).Width + 28, AppTheme.InputHeight());
        return label;
    }
}
