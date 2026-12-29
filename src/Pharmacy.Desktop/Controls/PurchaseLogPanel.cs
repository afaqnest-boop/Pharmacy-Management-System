using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Purchase invoices of a chosen period, with their totals. Double-click opens an invoice.</summary>
public sealed class PurchaseLogPanel : UserControl
{
    private readonly AppServices _services;
    private readonly WesternDateField _dtFrom;
    private readonly WesternDateField _dtTo;
    private readonly KryptonTextBox _txtSearch = new() { Dock = DockStyle.Fill };
    private readonly Label _lblSummary;
    private readonly KryptonDataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly KryptonButton _btnPrint = new() { Text = "طباعة السجل", Dock = DockStyle.Fill };
    private readonly CapturedGridPager _pager;
    private bool _settingPeriod;

    public event Action<string>? OpenRequested;

    public PurchaseLogPanel(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(4);

        _dtFrom = DateField(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1));
        _dtTo = DateField(DateTime.Today);
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.CueHint.CueHintText = "رقم الفاتورة أو المرتجع، المورد، أو مرجعه";
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.TextChanged += (_, _) => Reload();
        var inputH = Math.Max(AppTheme.InputHeight(), _txtSearch.PreferredSize.Height);

        var today = PeriodButton("اليوم", () => (DateTime.Today, DateTime.Today));
        var month = PeriodButton("هذا الشهر", () => (new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), DateTime.Today));
        var lastMonth = PeriodButton("الشهر الماضي", () =>
        {
            var start = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            return (start.AddMonths(-1), start.AddDays(-1));
        });

        var captionH = AppTheme.CaptionHeight(10f);
        var filters = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 7,
            RowCount = 2,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        var dateW = _dtFrom.RequiredWidth + 28;
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW));
        foreach (var button in new[] { today, month, lastMonth })
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, button.Width + 8));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        AppTheme.StyleSecondaryButton(_btnPrint, 9.5f);
        _btnPrint.Width = TextRenderer.MeasureText(_btnPrint.Text, AppTheme.FontBold(9.5f)).Width + 48;
        _btnPrint.Click += (_, _) => PrintLog();
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _btnPrint.Width + 8));
        filters.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));
        filters.RowStyles.Add(new RowStyle(SizeType.Absolute, inputH + 2));
        filters.Controls.Add(Caption("من تاريخ"), 0, 0);
        filters.Controls.Add(Caption("إلى تاريخ"), 1, 0);
        filters.Controls.Add(Caption("بحث"), 5, 0);
        filters.Controls.Add(_dtFrom, 0, 1);
        filters.Controls.Add(_dtTo, 1, 1);
        filters.Controls.Add(today, 2, 1);
        filters.Controls.Add(month, 3, 1);
        filters.Controls.Add(lastMonth, 4, 1);
        filters.Controls.Add(_txtSearch, 5, 1);
        filters.Controls.Add(_btnPrint, 6, 1);
        foreach (Control child in filters.Controls)
            child.Margin = new Padding(0, 0, 8, 0);

        var filterCard = AppTheme.CreateCardPanel(new Padding(12, 8, 12, 10));
        filterCard.Dock = DockStyle.Top;
        filterCard.RightToLeft = RightToLeft.No;
        filterCard.Height = captionH + inputH + 2 + filterCard.Padding.Vertical;
        filterCard.Controls.Add(filters);

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 34,
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.PrimaryDark,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };

        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.Columns.Add("Inv", "رقم الفاتورة");
        _grid.Columns.Add("Date", "التاريخ");
        _grid.Columns.Add("Supplier", "المورد");
        _grid.Columns.Add("Ref", "مرجع المورد");
        _grid.Columns.Add("Total", "الإجمالي");
        _grid.Columns.Add("Returned", "المرتجع");
        _grid.Columns.Add("Paid", "المدفوع");
        _grid.Columns.Add("Remaining", "المتبقي");
        _grid.Columns.Add("Status", "الحالة");
        PurchasesControl.ApplyGridRtlAlignment(_grid);
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Tag is string id)
                OpenRequested?.Invoke(id);
        };
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);

        var gridCard = AppTheme.CreateCardPanel(new Padding(12));
        gridCard.Dock = DockStyle.Fill;
        gridCard.RightToLeft = RightToLeft.No;
        gridCard.Controls.Add(_grid);
        gridCard.Controls.Add(_lblSummary);
        _pager = CapturedGridPager.Attach(gridCard, _grid);

        Controls.Add(gridCard);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8, BackColor = AppTheme.CanvasBg });
        Controls.Add(filterCard);
        GridPageScrollHost.Wrap(this, null, _grid);

        _dtFrom.ValueChanged += (_, _) => PeriodChanged();
        _dtTo.ValueChanged += (_, _) => PeriodChanged();
    }

    public void Reload()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var purchases = _services.PurchaseReceiving.GetForPeriod(_dtFrom.Value, _dtTo.Value, _txtSearch.Text);
        _grid.Rows.Clear();
        foreach (var p in purchases)
        {
            var own = p.CurrencyCode ?? cur;
            var index = _grid.Rows.Add(
                p.InvoiceNumber,
                UtcClock.FormatLocalDate(p.PurchaseDateUtc),
                string.IsNullOrWhiteSpace(p.SupplierName) ? "-" : p.SupplierName,
                p.SupplierInvoiceRef ?? "-",
                Money.Format(p.NativeTotalMinor, own),
                p.NativeReturnedMinor > 0 ? Money.Format(p.NativeReturnedMinor, own) : "-",
                Money.Format(p.NativePaidMinor, own),
                Money.Format(p.NativeRemainingMinor, own),
                PurchaseReceivingRules.DescribeStatus(p));
            _grid.Rows[index].Tag = p.Id;
            if (p.IsCancelled)
                _grid.Rows[index].DefaultCellStyle.ForeColor = AppTheme.TextMuted;
        }

        AppTheme.FitArabicGridColumns(_grid, maxColWidth: 280);
        // The status must stay in view: an empty column goes first, then long names shorten (the full text is in the tooltip).
        _grid.Columns["Returned"]!.Visible = purchases.Any(p => p.NativeReturnedMinor > 0);
        _grid.Columns["Ref"]!.Visible = purchases.Any(p => !string.IsNullOrWhiteSpace(p.SupplierInvoiceRef));
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            var name = column.Name is "Supplier" or "Ref";
            if (name)
                column.MinimumWidth = Math.Min(column.MinimumWidth, 110);
            // Numbers and dates need no more than their own width; the room left goes to the names.
            column.FillWeight = column.Name == "Supplier" ? 300 : name ? 100 : 1;
        }
        _pager.Capture(resetPage: true);
        _btnPrint.Enabled = purchases.Count > 0;
        _lblSummary.Text = PopupStyle.Rtl(Summary(purchases, cur));
    }

    private void PrintLog()
    {
        var search = string.IsNullOrWhiteSpace(_txtSearch.Text) ? "" : " · بحث: " + _txtSearch.Text.Trim();
        ReportExportHelper.PrintLog(this, _grid, _pager, "سجل المشتريات",
            $"الفترة {ReportPeriod.Days(_dtFrom.Value, _dtTo.Value).Describe()}{search} - {_services.CurrentSettings.PharmacyName}",
            PopupStyle.Plain(_lblSummary.Text), _services.PrintContext);
    }

    /// <summary>Amounts of different currencies are never added together.</summary>
    private static string Summary(IReadOnlyList<Purchase> purchases, string baseCurrency)
    {
        if (purchases.Count == 0)
            return "لا توجد فواتير مشتريات في هذه الفترة.";
        var cancelled = purchases.Count(p => p.IsCancelled);
        var parts = new List<string> { $"عدد الفواتير: {purchases.Count}" + (cancelled > 0 ? $" (منها {cancelled} ملغاة)" : "") };
        var currencies = purchases.GroupBy(p => p.CurrencyCode ?? baseCurrency).ToList();
        foreach (var group in currencies)
        {
            var total = group.Sum(p => p.NativeTotalMinor);
            var returned = group.Sum(p => p.NativeReturnedMinor);
            parts.Add($"الإجمالي: {Money.Format(total, group.Key)}");
            if (returned > 0)
                parts.Add($"بعد المرتجع: {Money.Format(total - returned, group.Key)}");
            parts.Add($"المتبقي للموردين: {Money.Format(group.Sum(p => p.NativeRemainingMinor), group.Key)}");
        }
        return string.Join("  ·  ", parts);
    }

    private void PeriodChanged()
    {
        if (!_settingPeriod)
            Reload();
    }

    public void SetPeriod(DateTime from, DateTime to)
    {
        _settingPeriod = true;
        try
        {
            _dtFrom.Value = from.Date;
            _dtTo.Value = to.Date;
        }
        finally { _settingPeriod = false; }
        Reload();
    }

    public void SearchForTests(string text) => _txtSearch.Text = text;

    public string SummaryForTests => PopupStyle.Plain(_lblSummary.Text);

    public IReadOnlyList<string> CellsForTests(string column) =>
        _grid.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[column].Value?.ToString() ?? "").ToList();

    private KryptonButton PeriodButton(string text, Func<(DateTime From, DateTime To)> period)
    {
        var button = new KryptonButton { Text = text, Dock = DockStyle.Fill };
        AppTheme.StyleSecondaryButton(button, 9.5f);
        button.Width = TextRenderer.MeasureText(text, AppTheme.FontBold(9.5f)).Width + 48;
        button.Click += (_, _) =>
        {
            var (from, to) = period();
            SetPeriod(from, to);
        };
        return button;
    }

    private static WesternDateField DateField(DateTime value)
    {
        var field = new WesternDateField { Value = value, Dock = DockStyle.Fill };
        field.MinimumSize = new Size(field.RequiredWidth, 0);
        return field;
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
}
