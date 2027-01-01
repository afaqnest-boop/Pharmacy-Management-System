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

/// <summary>Purchase invoices of a chosen period, all or only the returned ones, with their totals. Double-click opens an invoice.</summary>
public sealed class PurchaseLogPanel : UserControl
{
    private readonly AppServices _services;
    private readonly WesternDateField _dtFrom;
    private readonly WesternDateField _dtTo;
    private readonly KryptonTextBox _txtSearch = new() { Dock = DockStyle.Fill };
    private readonly Label _lblSummary;
    private readonly KryptonDataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly KryptonButton _btnPrint = new KryptonButton { Text = "طباعة السجل", Dock = DockStyle.Fill }.AsPrint();
    private readonly CapturedGridPager _pager;
    private readonly GridSorter<Purchase> _sorter;
    private readonly KryptonComboBox _cmbShow = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private bool _settingPeriod;
    /// <summary>The invoices of the list in its order, over all pages.</summary>
    private readonly List<string> _ids = [];

    public event Action<string>? OpenRequested;
    public event Action? Reloaded;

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
        AppShortcuts.MarkSearch(_txtSearch);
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

        var all = PeriodButton("كل الفترات", AllPeriods);

        _cmbShow.Items.AddRange(["كل الفواتير", "المرتجعة فقط"]);
        AppTheme.StyleCombo(_cmbShow);
        AppTheme.FitCombo(_cmbShow);
        _cmbShow.SelectedIndex = 0;
        _cmbShow.SelectedIndexChanged += (_, _) => Reload();

        var captionH = AppTheme.CaptionHeight(10f);
        TableLayoutPanel FilterRow(int columns)
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = captionH + inputH + 2,
                ColumnCount = columns,
                RowCount = 2,
                BackColor = Color.White,
                RightToLeft = RightToLeft.Yes
            };
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, inputH + 2));
            return row;
        }

        var filters = FilterRow(7);
        var dateW = _dtFrom.RequiredWidth + 28;
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW));
        foreach (var button in new[] { today, month, lastMonth, all })
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, button.Width + 8));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        var find = FilterRow(3);
        find.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _cmbShow.MinimumSize.Width + 50));
        AppTheme.StyleSecondaryButton(_btnPrint, 9.5f);
        _btnPrint.Width = TextRenderer.MeasureText(_btnPrint.Text, AppTheme.FontBold(9.5f)).Width + 48;
        _btnPrint.Click += (_, _) => PrintLog();
        find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _btnPrint.Width + 8));
        filters.Controls.Add(Caption("من تاريخ"), 0, 0);
        filters.Controls.Add(Caption("إلى تاريخ"), 1, 0);
        find.Controls.Add(Caption("بحث"), 0, 0);
        find.Controls.Add(Caption("عرض"), 1, 0);
        filters.Controls.Add(_dtFrom, 0, 1);
        filters.Controls.Add(_dtTo, 1, 1);
        filters.Controls.Add(today, 2, 1);
        filters.Controls.Add(month, 3, 1);
        filters.Controls.Add(lastMonth, 4, 1);
        filters.Controls.Add(all, 5, 1);
        find.Controls.Add(_txtSearch, 0, 1);
        find.Controls.Add(_cmbShow, 1, 1);
        find.Controls.Add(_btnPrint, 2, 1);
        foreach (var child in filters.Controls.Cast<Control>().Concat(find.Controls.Cast<Control>()))
        {
            child.Margin = new Padding(0, 0, 8, 0);
            // Right to left, Krypton cuts the last letter of button text.
            if (child is KryptonButton)
                child.RightToLeft = RightToLeft.No;
        }

        var filterCard = AppTheme.CreateCardPanel(new Padding(12, 8, 12, 10));
        filterCard.Dock = DockStyle.Top;
        filterCard.RightToLeft = RightToLeft.No;
        filterCard.Height = filters.Height + find.Height + filterCard.Padding.Vertical;
        filterCard.Controls.Add(find);
        filterCard.Controls.Add(filters);

        _lblSummary = new Label
        {
            Dock = DockStyle.Fill,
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
        _sorter = new GridSorter<Purchase>(_grid, SortOptions.Purchases, Reload);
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
        var summaryRow = new Panel { Dock = DockStyle.Top, Height = inputH + 10, Padding = new Padding(0, 0, 0, 10), BackColor = Color.White, RightToLeft = RightToLeft.No };
        summaryRow.Controls.Add(_lblSummary);
        summaryRow.Controls.Add(SortBox(_sorter.Combo));
        gridCard.Controls.Add(summaryRow);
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
        var purchases = _sorter.Apply(_services.PurchaseReceiving.GetForPeriod(_dtFrom.Value, _dtTo.Value, _txtSearch.Text)
            .Where(p => !ReturnedOnly || p.NativeReturnedMinor > 0));
        Count = purchases.Count;
        _grid.Rows.Clear();
        _ids.Clear();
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
            _ids.Add(p.Id);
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
        _lblSummary.Text = PopupStyle.Rtl(Summary(purchases, cur, ReturnedOnly));
        Reloaded?.Invoke();
    }

    private void PrintLog()
    {
        var search = string.IsNullOrWhiteSpace(_txtSearch.Text) ? "" : " · بحث: " + _txtSearch.Text.Trim();
        ReportExportHelper.PrintLog(this, _grid, _pager, ReturnedOnly ? "فواتير المشتريات المرتجعة" : "سجل المشتريات",
            $"الفترة {ReportPeriod.Days(_dtFrom.Value, _dtTo.Value).Describe()}{search} · فرز: {_sorter.Current.Label} - {_services.CurrentSettings.PharmacyName}",
            _services.PrintContext);
    }

    /// <summary>Amounts of different currencies are never added together.</summary>
    private static string Summary(IReadOnlyList<Purchase> purchases, string baseCurrency, bool returnedOnly)
    {
        if (purchases.Count == 0)
            return returnedOnly ? "لا توجد فواتير مرتجعة في هذه الفترة." : "لا توجد فواتير مشتريات في هذه الفترة.";
        var cancelled = purchases.Count(p => p.IsCancelled);
        var parts = new List<string> { $"عدد الفواتير: {purchases.Count}" + (cancelled > 0 ? $" (منها {cancelled} ملغاة)" : "") };
        var currencies = purchases.GroupBy(p => p.CurrencyCode ?? baseCurrency).ToList();
        foreach (var group in currencies)
        {
            var total = group.Sum(p => p.NativeTotalMinor);
            var returned = group.Sum(p => p.NativeReturnedMinor);
            parts.Add($"الإجمالي: {Money.Format(total, group.Key)}");
            if (returnedOnly)
                parts.Add($"المرتجع: {Money.Format(returned, group.Key)}");
            else if (returned > 0)
                parts.Add($"بعد المرتجع: {Money.Format(total - returned, group.Key)}");
            parts.Add($"المتبقي للموردين: {Money.Format(group.Sum(p => p.NativeRemainingMinor), group.Key)}");
        }
        return string.Join("  ·  ", parts);
    }

    private bool ReturnedOnly => _cmbShow.SelectedIndex == 1;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Count { get; private set; }

    public string? SelectedPurchaseId => _grid.SelectedRows.Count == 0 ? null : _grid.SelectedRows[0].Tag as string;

    public string? FirstPurchaseId => _grid.Rows.Count == 0 ? null : _grid.Rows[0].Tag as string;

    /// <summary>Marks the row of one invoice, dropping the filters that hide it.</summary>
    public bool ShowPurchase(string purchaseId)
    {
        if (!_ids.Contains(purchaseId))
        {
            _txtSearch.Text = "";
            _cmbShow.SelectedIndex = 0;
        }
        if (!_ids.Contains(purchaseId))
            ShowAllPeriods();
        return AttentionFlash.Row(_grid, _pager, _ids.IndexOf(purchaseId));
    }

    /// <summary>From the oldest invoice to the newest, so none is hidden.</summary>
    public void ShowAllPeriods()
    {
        var (from, to) = AllPeriods();
        SetPeriod(from, to);
    }

    private (DateTime From, DateTime To) AllPeriods()
    {
        var dates = _services.PurchaseReceiving.GetRecent(int.MaxValue)
            .Select(p => UtcClock.ParseUtc(p.PurchaseDateUtc).ToLocalTime().Date).Append(DateTime.Today).ToList();
        return (dates.Min(), dates.Max());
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

    public void ShowReturnedOnlyForTests(bool only) => _cmbShow.SelectedIndex = only ? 1 : 0;

    public void SelectForTests(int index)
    {
        _grid.ClearSelection();
        _grid.Rows[index].Selected = true;
    }

    public void SearchForTests(string text) => _txtSearch.Text = text;

    public void ClickColumnForTests(string column) => _sorter.ClickColumn(column);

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

    /// <summary>The sort list with its caption, for the left end of a row above a table.</summary>
    internal static Panel SortBox(KryptonComboBox combo)
    {
        var caption = Caption("فرز حسب");
        caption.Dock = DockStyle.Right;
        caption.Width = TextRenderer.MeasureText(caption.Text, caption.Font).Width + 28;
        var longest = combo.Items.Cast<object>().Max(item => TextRenderer.MeasureText(combo.GetItemText(item), AppTheme.FontRegular(10.5f)).Width);
        combo.Dock = DockStyle.Fill;
        var box = new Panel { Dock = DockStyle.Left, Width = longest + 90 + caption.Width, BackColor = Color.White, RightToLeft = RightToLeft.No };
        box.Controls.Add(combo);
        box.Controls.Add(caption);
        return box;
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
