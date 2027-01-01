using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Stock written off in a period, with the loss of each reason.</summary>
public sealed class StockWriteOffLogForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly List<StockWriteOffRow> _all;
    private readonly KryptonDataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly CapturedGridPager _pager;
    private readonly DateRangeFilter _period;
    private readonly KryptonButton _btnPrint;
    private readonly Label _lblSummary;

    public StockWriteOffLogForm(AppServices services)
    {
        _services = services;
        _all = services.Medicines.ListWriteOffs();

        Text = "سجل الإتلاف";
        Size = PopupStyle.FormSize(1280, 640);
        MinimumSize = new Size(Math.Min(860, Width), Math.Min(480, Height));
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);
        AppTheme.CloseOnEscape(this);

        AppTheme.StyleDataGrid(_grid);
        PurchasesControl.ApplyGridRtlAlignment(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        foreach (var (name, header) in new[]
                 {
                     ("Number", "الرقم"), ("Date", "التاريخ"), ("Medicine", "الدواء"), ("Batch", "التشغيلة"), ("Expiry", "الصلاحية"),
                     ("Reason", "السبب"), ("Qty", "الكمية"), ("Loss", "الخسارة"), ("User", "المستخدم"), ("Notes", "ملاحظات")
                 })
            _grid.Columns.Add(name, header);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: true);

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            BackColor = Color.White,
            Padding = new Padding(4),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };
        PopupStyle.AutoHeight(_lblSummary);

        _btnPrint = PopupStyle.PrintButton("طباعة", () => ReportExportHelper.PrintLog(this, _grid, _pager!, "سجل الإتلاف",
            $"الفترة {_period!.Period.Describe()} - {_services.CurrentSettings.PharmacyName}", _services.PrintContext));
        _period = new DateRangeFilter("الكل", _btnPrint);
        _period.SetStart(_all.Select(r => r.OccurredAtUtc));
        _period.RangeChanged += (_, _) => ShowRows();

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(16, 8, 16, 12), RightToLeft = RightToLeft.No };
        body.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(body, _grid, hideWhenSinglePage: true);
        body.Controls.Add(_lblSummary);
        body.Controls.Add(_period);
        AppTheme.ClientHost(this).Controls.Add(body);
        GridPageScrollHost.Wrap(body, null, _grid);
        ShowRows();
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
    }

    private void ShowRows()
    {
        var currency = _services.CurrentSettings.CurrencySymbol;
        var rows = _all.Where(r => _period.Contains(r.OccurredAtUtc)).ToList();
        _grid.Rows.Clear();
        foreach (var r in rows)
            _grid.Rows.Add(
                r.Number ?? "—",
                UtcClock.FormatLocalDateTime(r.OccurredAtUtc),
                HumanIdRules.FormatNameWithCode(r.MedicineArabicName, r.MedicineCode),
                r.BatchNumber,
                r.ExpiryDate,
                StockWriteOffRules.ReasonLabel(r.MovementType),
                r.Quantity,
                Money.Format(r.LossMinor, currency),
                r.RecordedByFullName.Length == 0 ? "—" : r.RecordedByFullName,
                r.Notes ?? "—");

        PopupStyle.FitColumns(_grid, "Medicine", "Notes");
        _pager.Capture(resetPage: true);
        _btnPrint.Enabled = rows.Count > 0;
        _lblSummary.Text = PopupStyle.Rtl(rows.Count == 0
            ? "لا توجد عمليات إتلاف في هذه الفترة."
            : string.Join("  ·  ", rows.GroupBy(r => r.MovementType)
                .OrderByDescending(g => g.Sum(r => r.LossMinor))
                .Select(g => $"{StockWriteOffRules.ReasonLabel(g.Key)}: {Money.Format(g.Sum(r => r.LossMinor), currency)}")
                .Prepend($"إجمالي الخسارة: {Money.Format(rows.Sum(r => r.LossMinor), currency)}")
                .Prepend($"عدد العمليات: {rows.Count}")));
    }

    public string SummaryForTests => PopupStyle.Plain(_lblSummary.Text);
    public int RowCountForTests => _pager.TotalCount;
    public void ChoosePeriodForTests(DateTime from, DateTime to) => _period.Choose(from, to);
}
