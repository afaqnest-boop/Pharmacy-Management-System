using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Sales log page: filter invoices, open details, reprint, and void (admin).
/// Loads one page at a time (newest first) so a large log never loads in full.
/// </summary>
public sealed class SalesHistoryPanel : UserControl, IRefreshableScreen
{
    public const int PageSize = GridPaging.PageSize;
    private const float FontSize = 10.5f;

    private readonly AppServices _services;
    private readonly WesternDateField _from;
    private readonly WesternDateField _to;
    private readonly KryptonTextBox _search = new();
    private readonly KryptonComboBox _status = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly KryptonButton _btnSearch = new() { Text = "بحث" };
    private readonly FlowLayoutPanel _filters;
    private readonly KryptonDataGridView _grid;
    private readonly GridSorter<Sale> _sorter;
    private readonly Panel _top;
    private readonly Panel _sortBox;
    private readonly Label _empty;
    private readonly KryptonButton _btnDetails = new() { Text = "تفاصيل" };
    private readonly KryptonButton _btnPrint = new KryptonButton { Text = "إعادة طباعة" }.AsPrint();
    private readonly KryptonButton _btnPrintLog = new KryptonButton { Text = "طباعة السجل" }.AsPrint();
    private readonly KryptonButton _btnPrev = new() { Text = "السابق" };
    private readonly KryptonButton _btnNext = new() { Text = "التالي" };
    private readonly Label _pager;
    private readonly Label _copyNote;
    private readonly GuidanceCard _guide;
    private readonly FlowLayoutPanel _actions;
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private const string GuidePrompt = "اختر فاتورة ليظهر هنا المسار الصحيح لها: عرض التفاصيل، أو مرتجع الفاتورة، أو مرتجع سريع، أو الإلغاء.";
    private readonly System.Windows.Forms.Timer _copyTimer = new() { Interval = 2000 };
    private List<Sale> _rows = [];
    private SaleHistoryQuery _query = new();
    private int _page;
    private int _total;
    private bool _rangeInitialized;

    public int RowCount => _rows.Count;
    public int TotalCount => _total;
    public int PageIndex => _page;
    public string PagerText => _pager.Text.TrimStart('\u200F');
    public bool EmptyStateVisible => _empty.Visible;
    public bool ActionsEnabled => _btnDetails.Enabled && _btnPrint.Enabled;
    public bool CanGoNext => _btnNext.Enabled;
    public bool CanGoPrevious => _btnPrev.Enabled;
    public string CopyNoticeText => _copyNote.Text.TrimStart('\u200F');
    public string GuidanceText => _guide.SpokenText;
    public string? GuidanceInvoiceNumber => _guide.InvoiceNumber;
    public Color GuidanceAccent => _guide.AccentColor;
    public int DateColumnMinimumWidth => _grid.Columns["Date"]!.MinimumWidth;
    public Color SelectionBackColor => _grid.DefaultCellStyle.SelectionBackColor;
    public bool GuidanceNumberFullyVisible => _guide.NumberFullyVisible;
    /// <summary>Action buttons' bounds relative to the footer's content edge (footer width minus its right padding).</summary>
    public (Rectangle Details, Rectangle Print, int ContentRight) ActionBounds
    {
        get
        {
            var footer = _actions.Parent!;
            Rectangle In(Control c) => footer.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
            return (In(_btnDetails), In(_btnPrint), footer.ClientSize.Width - footer.Padding.Right);
        }
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public SaleActionRoute? GuidanceRoute { get; private set; }

    public SalesHistoryPanel(AppServices services)
    {
        _services = services;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;

        var inputH = AppTheme.InputHeight(FontSize);
        var today = DateTime.Today;
        _from = CreateDate(today.AddDays(-6));
        _to = CreateDate(today);

        AppTheme.StyleTextBox(_search, FontSize);
        _search.CueHint.CueHintText = "فاتورة، مرتجع، أو عميل";
        AppShortcuts.MarkSearch(_search);
        _search.RightToLeft = RightToLeft.Yes;
        _search.StateCommon.Content.Padding = new Padding(6, 8, 6, 8);
        _search.CueHint.Padding = new Padding(2, 0, 2, 0);
        _search.Width = 210;
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Search();
        };

        AppTheme.StyleCombo(_status, FontSize);
        _status.Items.AddRange(new object[] { "الكل", "مكتملة", "ملغاة" });
        _status.SelectedIndex = 0;
        _status.Width = 130;

        _btnSearch.Click += (_, _) => Search();

        inputH = new[] { inputH, _search.Height, _status.Height }.Max();
        foreach (Control c in new Control[] { _search, _status, _from, _to })
        {
            c.MinimumSize = new Size(c.MinimumSize.Width, inputH);
            c.Height = inputH;
        }
        var buttonH = inputH;
        StyleButton(_btnSearch, ButtonKind.Primary);
        SizeButtons(buttonH, _btnSearch);

        // FlowDirection RightToLeft: the first control sits at the right edge.
        _filters = new FlowLayoutPanel
        {
            Height = inputH + 24,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(12, 12, 12, 12),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _filters.Controls.AddRange([_btnSearch, _status, _search, Caption("من", inputH), _from, Caption("إلى", inputH), _to]);
        foreach (Control c in _filters.Controls)
            c.Margin = new Padding(5, 0, 5, 0);
        _filters.Layout += (_, _) => CenterFilterRow();

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        _grid.Columns.Add("Inv", "رقم الفاتورة");
        _grid.Columns.Add("Date", "التاريخ");
        _grid.Columns.Add("Customer", "العميل");
        _grid.Columns.Add("Cashier", "الصيدلي");
        _grid.Columns.Add("Net", "الصافي");
        _grid.Columns.Add("Pay", "حالة الدفع");
        _grid.Columns.Add("Status", "حالة الفاتورة");
        FitColumns();
        // Keep date then time in reading order inside the RTL grid; the stored value stays plain.
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == _grid.Columns["Date"]!.Index && e.Value is string stamp && stamp.Length > 0)
            {
                e.Value = "\u202A" + stamp + "\u202C";
                e.FormattingApplied = true;
            }
        };
        _sorter = new GridSorter<Sale>(_grid, SortOptions.Sales.Select(s => s.Option).ToList(), Resort);
        _sortBox = PurchaseLogPanel.SortBox(_sorter.Combo);
        _sortBox.Dock = DockStyle.None;
        _sortBox.Height = inputH;
        _top = new Panel { Dock = DockStyle.Top, Height = _filters.Height, BackColor = Color.White, RightToLeft = RightToLeft.No };
        _top.Controls.Add(_sortBox);
        _top.Controls.Add(_filters);
        _top.Layout += (_, _) => PlaceSortBox();
        _grid.DefaultCellStyle.SelectionBackColor = SoftSelection;
        _grid.DefaultCellStyle.SelectionForeColor = AppTheme.TextPrimary;
        _grid.RowPostPaint += (_, e) =>
        {
            if ((e.State & DataGridViewElementStates.Selected) == 0) return;
            // A thin teal edge on the reading side marks the selected row without a loud fill.
            using var edge = new SolidBrush(AppTheme.Primary);
            var row = e.RowBounds;
            e.Graphics.FillRectangle(edge, row.Right - 4, row.Top, 4, row.Height);
        };
        _grid.CellPainting += PaintCopyIcon;
        _grid.CellMouseMove += (_, e) =>
            _grid.Cursor = OverCopyIcon(e.ColumnIndex, e.RowIndex, e.Location) ? Cursors.Hand : Cursors.Default;
        _grid.CellMouseLeave += (_, _) => _grid.Cursor = Cursors.Default;
        _grid.CellMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && OverCopyIcon(e.ColumnIndex, e.RowIndex, e.Location))
                CopyInvoiceNumberAt(e.RowIndex);
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        GridCopyHelper.Attach(_grid);
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && !OverCopyIconAtCursor(e.ColumnIndex, e.RowIndex))
                OpenDetails();
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None || SelectedSale() is null) return;
            e.Handled = e.SuppressKeyPress = true;
            OpenDetails();
        };
        _grid.AccessibleName = "سجل المبيعات";
        _grid.AccessibleDescription = "Enter لعرض التفاصيل، Ctrl+P لإعادة الطباعة، Ctrl+C لنسخ رقم الفاتورة.";
        _search.AccessibleName = "بحث برقم الفاتورة أو اسم العميل";
        _status.AccessibleName = "حالة الفاتورة";

        _empty = new Label
        {
            Text = "\u200Fلا توجد فواتير مطابقة",
            Font = AppTheme.FontRegular(11f),
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.No,
            Visible = false,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top
        };

        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(_empty);
        gridHost.Controls.Add(_grid);
        gridHost.Resize += (_, _) => PlaceEmptyState();

        foreach (var btn in new[] { _btnDetails, _btnPrint, _btnPrintLog, _btnPrev, _btnNext })
            StyleButton(btn, ButtonKind.Neutral);
        SizeButtons(buttonH, _btnDetails, _btnPrint);
        SizeButtons(buttonH, _btnPrintLog);
        SizeButtons(buttonH, _btnPrev, _btnNext);
        _btnDetails.Click += (_, _) => OpenDetails();
        _btnPrint.Click += (_, _) => Reprint();
        _btnPrintLog.Click += (_, _) => PrintLog();
        _btnPrev.Click += (_, _) => GoToPage(_page - 1);
        _btnNext.Click += (_, _) => GoToPage(_page + 1);

        // Fixed width (buttons have fixed sizes) plus a small right inset, so the group never runs past the edge.
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = false,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, 0, 4, 0)
        };
        actions.Controls.AddRange([_btnDetails, _btnPrint, _btnPrintLog]);
        foreach (Control c in actions.Controls)
            c.Margin = new Padding(5, 0, 5, 0);
        actions.Width = actions.Padding.Horizontal
            + actions.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal);
        _actions = actions;

        _pager = new Label
        {
            AutoSize = true,
            Font = AppTheme.FontRegular(FontSize),
            ForeColor = AppTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, (buttonH - AppTheme.FontRegular(FontSize).Height) / 2, 0, 0)
        };
        var paging = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        paging.Controls.AddRange([_pager, _btnPrev, _btnNext]);
        foreach (Control c in paging.Controls)
            c.Margin = new Padding(5, 0, 5, 0);

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = buttonH + 24,
            BackColor = Color.White,
            Padding = new Padding(12, 12, 12, 12),
            RightToLeft = RightToLeft.No
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        _copyNote = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Font = AppTheme.FontBold(FontSize),
            ForeColor = AppTheme.PrimaryDark,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.Yes
        };
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            _copyNote.Text = "";
        };
        footer.Controls.Add(actions);
        footer.Controls.Add(paging);
        footer.Controls.Add(_copyNote);
        _copyNote.BringToFront();

        _guide = new GuidanceCard
        {
            Dock = DockStyle.Bottom,
            Font = AppTheme.FontRegular(FontSize),
            AccessibleName = "الإجراء المقترح للفاتورة المحددة"
        };
        _guide.ShowPrompt(GuidePrompt);
        _tips.SetToolTip(_btnDetails, "عرض تفاصيل الفاتورة [Enter]");
        _tips.SetToolTip(_btnPrint, "إعادة طباعة الفاتورة [Ctrl+P]");
        _tips.SetToolTip(_btnPrintLog, "طباعة كل الفواتير المطابقة للفترة والبحث");
        _btnDetails.AccessibleName = "عرض تفاصيل الفاتورة (Enter)";
        _btnPrint.AccessibleName = "إعادة طباعة الفاتورة (Ctrl+P)";

        Controls.Add(gridHost);
        Controls.Add(_guide);
        Controls.Add(footer);
        Controls.Add(_top);
        GridPageScrollHost.Wrap(this, [footer], _grid);

        UpdatePager();
        UpdateButtons();
    }

    public void RefreshData()
    {
        if (!_rangeInitialized)
        {
            _rangeInitialized = true;
            ApplyDefaultRange();
        }
        Search();
    }

    /// <summary>Every invoice of today, without a filter left from before.</summary>
    public void ShowToday()
    {
        _rangeInitialized = true;
        _search.Text = "";
        _status.SelectedIndex = 0;
        _from.Value = _to.Value = DateTime.Today;
        Search();
    }

    /// <summary>First open spans every stored invoice so older ones (e.g. a seeded demo DB) are not hidden.</summary>
    private void ApplyDefaultRange()
    {
        var (oldest, newest) = _services.SalesCheckout.GetSaleDateBounds();
        var today = DateTime.Today;
        var to = newest is { } n && n > today ? n : today;
        var from = oldest is { } o && o < to ? o : to;
        _to.Value = to;
        _from.Value = from;
    }

    /// <summary>Applies the current filters and returns to the first (newest) page.</summary>
    public void Search()
    {
        var status = _status.SelectedIndex switch
        {
            1 => SaleStatuses.Completed,
            2 => SaleStatuses.Voided,
            _ => (string?)null
        };
        var from = _from.Value.Date <= _to.Value.Date ? _from.Value.Date : _to.Value.Date;
        var to = _from.Value.Date <= _to.Value.Date ? _to.Value.Date : _from.Value.Date;
        _query = new SaleHistoryQuery { LocalFrom = from, LocalTo = to, Text = _search.Text, Status = status, Sort = CurrentSort, Limit = PageSize };
        _total = _services.SalesCheckout.CountSearch(_query);
        GoToPage(0);
    }

    private SaleHistorySort CurrentSort => SortOptions.Sales[Math.Max(0, _sorter.Combo.SelectedIndex)].Sort;

    /// <summary>Another order of the same invoices, from its first page.</summary>
    private void Resort()
    {
        _query.Sort = CurrentSort;
        GoToPage(0);
    }

    public void ClickColumnForTests(string column) => _sorter.ClickColumn(column);

    public IReadOnlyList<string> CellsForTests(string column) =>
        _grid.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[column].Value?.ToString() ?? "").ToList();

    public void GoToPage(int page)
    {
        var last = Math.Max(0, (_total - 1) / PageSize);
        _page = Math.Clamp(page, 0, last);
        _query.Offset = _page * PageSize;
        _query.Limit = PageSize;
        _rows = _sorter.Apply(_services.SalesCheckout.Search(_query));

        var cur = _services.CurrentSettings.CurrencySymbol;
        _grid.SuspendLayout();
        _grid.Rows.Clear();
        foreach (var sale in _rows)
        {
            var index = _grid.Rows.Add([.. Cells(sale, cur)]);
            _grid.Rows[index].Tag = sale.Id;
        }
        _grid.ResumeLayout();
        FitColumns();
        _grid.ClearSelection();
        _grid.CurrentCell = null;
        if (_grid.Rows.Count > 0)
            _grid.FirstDisplayedScrollingRowIndex = 0;

        _empty.Visible = _rows.Count == 0;
        PlaceEmptyState();
        UpdatePager();
        UpdateButtons();
    }

    /// <summary>Numbers and dates in full; the room left goes to the names.</summary>
    private void FitColumns()
    {
        PopupStyle.FitColumns(_grid, "Customer", "Cashier");
        // Room for the copy icon that is painted beside every invoice number.
        _grid.Columns["Inv"]!.MinimumWidth = Math.Max(_grid.Columns["Inv"]!.MinimumWidth, 250);
        var dateW = TextRenderer.MeasureText("2026/12/31 23:59", AppTheme.FontRegular(FontSize)).Width + 56;
        _grid.Columns["Date"]!.MinimumWidth = Math.Max(_grid.Columns["Date"]!.MinimumWidth, dateW);
        // A larger minimum widens its own column only; setting a weight shares the width out again.
        foreach (DataGridViewColumn column in _grid.Columns)
            column.FillWeight += 1;
    }

    /// <summary>False when the table needs a horizontal scroll bar.</summary>
    public bool ColumnsFitForTests =>
        _grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible) <= _grid.ClientSize.Width;

    private static string[] Cells(Sale sale, string cur) =>
    [
        sale.InvoiceNumber,
        UtcClock.FormatLocalDateTime(sale.SaleDateUtc),
        string.IsNullOrWhiteSpace(sale.CustomerName) ? "عميل نقدي" : HumanIdRules.FormatNameWithCode(sale.CustomerName, sale.CustomerCode),
        string.IsNullOrWhiteSpace(sale.CashierFullName) ? "—" : HumanIdRules.FormatNameWithCode(sale.CashierFullName, sale.CashierCode),
        Money.Format(sale.NetTotalMinor, cur),
        SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus),
        SaleStatuses.Describe(sale.Status)
    ];

    /// <summary>Every invoice of the current filters, not only the page on screen.</summary>
    public ReportTable BuildLogTable()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var sales = new List<Sale>();
        // The search returns a limited number of rows at a time.
        while (true)
        {
            var part = _services.SalesCheckout.Search(new SaleHistoryQuery
            {
                LocalFrom = _query.LocalFrom, LocalTo = _query.LocalTo, Text = _query.Text, Status = _query.Status, Sort = _query.Sort,
                Limit = SaleVoidRules.MaxHistoryResults, Offset = sales.Count
            });
            sales.AddRange(part);
            if (part.Count < SaleVoidRules.MaxHistoryResults)
                break;
        }
        var search = string.IsNullOrWhiteSpace(_query.Text) ? "" : " · بحث: " + _query.Text.Trim();
        var status = _query.Status is null ? "" : " · " + SaleStatuses.Describe(_query.Status);
        return new ReportTable
        {
            Title = "سجل المبيعات",
            Subtitle = $"الفترة {ReportPeriod.Days(_query.LocalFrom, _query.LocalTo).Describe()}{status}{search} · فرز: {_sorter.Current.Label} - {_services.CurrentSettings.PharmacyName}",
            Landscape = true,
            Columns = _grid.Columns.Cast<DataGridViewColumn>().Select(c => new ReportTableColumn(c.HeaderText)).ToList(),
            Rows = sales.Select(s => (IReadOnlyList<string>)Cells(s, cur)).ToList()
        };
    }

    private void PrintLog()
    {
        try
        {
            ReportExportHelper.PrintTablePreview(BuildLogTable(), _services.PrintContext, FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(FindForm(), ex.Message, "تعذرت الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public void SelectRow(int index)
    {
        if (index < 0 || index >= _grid.Rows.Count) return;
        _grid.CurrentCell = _grid.Rows[index].Cells[0];
        _grid.Rows[index].Selected = true;
    }

    private void ReloadCurrentPage()
    {
        _total = _services.SalesCheckout.CountSearch(_query);
        GoToPage(_page);
    }

    private void UpdatePager()
    {
        var first = _total == 0 ? 0 : _page * PageSize + 1;
        var last = _page * PageSize + _rows.Count;
        _pager.Text = _total == 0
            ? "\u200Fلا توجد نتائج"
            : $"\u200Fعرض {first}–{last} من {_total}";
        _btnPrintLog.Enabled = _total > 0;
        _btnPrev.Enabled = _page > 0;
        _btnNext.Enabled = last < _total;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+C copies the selected invoice number unless the user has selected text to copy.
        if (keyData == (Keys.Control | Keys.C) && !FocusedTextIsSelected() && CopySelectedInvoiceNumber())
            return true;
        if (keyData == (Keys.Control | Keys.P) && SelectedSale() is not null)
        {
            Reprint();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public bool CopySelectedInvoiceNumber() => CopyInvoiceNumber(SelectedSale());

    /// <summary>Copies the number of the row whose icon was clicked.</summary>
    public bool CopyInvoiceNumberAt(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _grid.Rows.Count)
            return false;
        var id = _grid.Rows[rowIndex].Tag as string;
        return CopyInvoiceNumber(_rows.FirstOrDefault(s => s.Id == id));
    }

    private const int IconGap = 10;

    // The number is right-aligned (RTL grid); the icon sits just after its end, i.e. to its left.
    private Rectangle CopyIconRect(Rectangle cell, string number)
    {
        var textW = TextRenderer.MeasureText(number, _grid.DefaultCellStyle.Font ?? _grid.StateCommon.DataCell.Content.Font ?? AppTheme.FontRegular(10.5f),
            Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        var right = cell.Right - _grid.DefaultCellStyle.Padding.Right - CellTextInset;
        var x = Math.Max(cell.Left + 4, right - textW - IconGap - CopyIcon.Size);
        return new Rectangle(x, cell.Top + (cell.Height - CopyIcon.Size) / 2, CopyIcon.Size, CopyIcon.Size);
    }

    private const int CellTextInset = 12;

    private bool OverCopyIconAtCursor(int column, int row)
    {
        if (row < 0 || column < 0)
            return false;
        var cell = _grid.GetCellDisplayRectangle(column, row, false);
        var at = _grid.PointToClient(Cursor.Position);
        return OverCopyIcon(column, row, new Point(at.X - cell.X, at.Y - cell.Y));
    }

    private bool OverCopyIcon(int column, int row, Point inCell)
    {
        if (row < 0 || column != _grid.Columns["Inv"]!.Index || _grid.Rows[row].Tag is null)
            return false;
        var cell = _grid.GetCellDisplayRectangle(column, row, false);
        var icon = CopyIconRect(new Rectangle(Point.Empty, cell.Size), Convert.ToString(_grid.Rows[row].Cells[column].Value) ?? "");
        icon.Inflate(6, 6);
        return icon.Contains(inCell);
    }

    private void PaintCopyIcon(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != _grid.Columns["Inv"]!.Index || _grid.Rows[e.RowIndex].Tag is null)
            return;
        e.Paint(e.ClipBounds, e.PaintParts);
        e.Handled = true;
        var selected = (e.State & DataGridViewElementStates.Selected) != 0;
        var fill = selected ? e.CellStyle!.SelectionBackColor : e.CellStyle!.BackColor;
        var icon = CopyIconRect(e.CellBounds, Convert.ToString(e.Value) ?? "");
        CopyIcon.Draw(e.Graphics!, icon, AppTheme.PrimaryDark, fill);
    }

    private bool CopyInvoiceNumber(Sale? sale)
    {
        if (sale is null || string.IsNullOrWhiteSpace(sale.InvoiceNumber))
            return false;
        Clipboard.SetText(sale.InvoiceNumber);
        _copyTimer.Stop();
        _copyNote.Text = "تم نسخ رقم الفاتورة \u202A" + sale.InvoiceNumber + "\u202C";
        _copyTimer.Start();
        return true;
    }

    private bool FocusedTextIsSelected()
    {
        Control focused = this;
        while (focused.Controls.Cast<Control>().FirstOrDefault(c => c.ContainsFocus) is { } next)
            focused = next;
        return focused is TextBoxBase box && box.SelectionLength > 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _copyTimer.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }

    private Sale? SelectedSale()
    {
        if (_grid.SelectedRows.Count == 0) return null;
        var id = _grid.SelectedRows[0].Tag as string;
        return _rows.FirstOrDefault(s => s.Id == id);
    }

    private void UpdateButtons()
    {
        var sale = SelectedSale();
        var has = sale is not null;
        _btnDetails.Enabled = has;
        _btnPrint.Enabled = has;
        UpdateGuidance(sale);
    }

    private void UpdateGuidance(Sale? sale)
    {
        if (sale is null)
        {
            GuidanceRoute = null;
            _guide.ShowPrompt(GuidePrompt);
            return;
        }

        var isAdmin = SaleVoidPrompt.CanReverse(_services);
        // Only a void candidate needs the extra lookup: returns or debt deductions block the void.
        var hasReturn = isAdmin
            && SaleVoidRules.IsEligible(sale.Status, sale.PaidAmountMinor)
            && _services.SalesCheckout.HasPostedReturn(sale.Id);
        var advice = SaleActionGuide.Advise(sale.Status, sale.NetTotalMinor, sale.PaidAmountMinor, hasReturn, isAdmin);
        GuidanceRoute = advice.Route;
        var (tag, accent) = RouteStyle(advice.Route);
        _guide.ShowAdvice("فاتورة", sale.InvoiceNumber, tag, advice.Text, accent);
    }

    private static readonly Color SoftSelection = Color.FromArgb(240, 253, 250);
    private static readonly Color MutedAccent = Color.FromArgb(100, 116, 139);
    internal static (string Tag, Color Accent) RouteStyle(SaleActionRoute route) => route switch
    {
        SaleActionRoute.Void => ("إلغاء الفاتورة", AppTheme.Danger),
        SaleActionRoute.QuickReturn => (SaleActionGuide.QuickReturnTitle, AppTheme.Primary),
        SaleActionRoute.InvoiceReturn => (SaleReturnRoutes.InvoiceReturnTitle, AppTheme.PrimaryDark),
        SaleActionRoute.AdminRequired => ("عرض وطباعة فقط", MutedAccent),
        _ => ("عرض فقط", MutedAccent)
    };

    private void OpenDetails()
    {
        if (SelectedSale() is { } sale)
            OpenInvoice(sale.Id);
    }

    public void OpenInvoice(string saleId) => OpenInvoice(saleId, medicineId: null);

    /// <param name="medicineId">Marks the line of this medicine.</param>
    public void OpenInvoice(string saleId, string? medicineId)
    {
        using var dlg = new InvoiceDetailForm(_services, saleId);
        if (medicineId is not null)
            dlg.HighlightLine(medicineId);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        if (dlg.Changed)
            ReloadCurrentPage();
    }

    private void Reprint()
    {
        var sale = SelectedSale();
        if (sale is null) return;
        var fresh = _services.SalesCheckout.GetById(sale.Id);
        if (fresh is null)
        {
            AppTheme.ShowRtlMessage(FindForm(), SaleVoidRules.NotFoundMessage, "إعادة طباعة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var printed = ReceiptPrinter.Preview(fresh, _services.CurrentSettings, owner: FindForm());
        _services.LogReprint(fresh.InvoiceNumber, printed);
    }

    /// <summary>At the left end of the filters where there is room, else in a row of its own under them.</summary>
    private void PlaceSortBox()
    {
        var used = _filters.Padding.Horizontal + _filters.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal);
        var beside = _top.ClientSize.Width >= used + _sortBox.Width + 24;
        _sortBox.Location = new Point(12, beside ? (_filters.Height - _sortBox.Height) / 2 : _filters.Height);
        var left = beside ? _sortBox.Right : 0;
        _filters.SetBounds(left, 0, _top.ClientSize.Width - left, _filters.Height);
        var height = beside ? _filters.Height : _filters.Height + _sortBox.Height + 12;
        if (_top.Height != height)
            _top.Height = height;
    }

    private void CenterFilterRow()
    {
        var rowH = _filters.ClientSize.Height - _filters.Padding.Vertical;
        foreach (Control c in _filters.Controls)
        {
            var top = Math.Max(0, (rowH - c.Height) / 2);
            if (c.Margin.Top != top)
                c.Margin = new Padding(c.Margin.Left, top, c.Margin.Right, 0);
        }
    }

    private void PlaceEmptyState()
    {
        var top = _grid.Top + _grid.ColumnHeadersHeight;
        _empty.SetBounds(_grid.Left, top, _grid.Width, Math.Max(40, Math.Min(120, _grid.Height - _grid.ColumnHeadersHeight)));
        if (_empty.Visible)
            _empty.BringToFront();
    }

    private static WesternDateField CreateDate(DateTime value)
    {
        var field = new WesternDateField { Value = value, Font = AppTheme.FontRegular(FontSize) };
        field.Width = field.RequiredWidth;
        field.MinimumSize = new Size(field.Width, 0);
        return field;
    }

    private static Label Caption(string text, int height)
    {
        // AutoSize: PolishText pads fixed-size labels, which would push the caption text out of view.
        return new Label
        {
            Name = "caption_" + text,
            Text = "\u200F" + text,
            AutoSize = true,
            MinimumSize = new Size(0, height),
            Padding = new Padding(8, 0, 8, 0),
            Font = AppTheme.FontBold(FontSize),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };
    }

    private enum ButtonKind { Primary, Neutral, Danger }

    private static readonly Color DisabledBack = Color.FromArgb(243, 244, 246);
    private static readonly Color DisabledBorder = Color.FromArgb(209, 213, 219);
    private static readonly Color DisabledText = Color.FromArgb(107, 114, 128);

    /// <summary>One shape for every sales-log button; only fill and border colour differ by kind.</summary>
    private static void StyleButton(KryptonButton btn, ButtonKind kind)
    {
        var light = Color.FromArgb(248, 250, 252);
        var (fill, hover, pressed, border, text) = kind switch
        {
            ButtonKind.Primary => (AppTheme.Primary, AppTheme.PrimaryDark, AppTheme.PrimaryDark, AppTheme.Primary, Color.White),
            ButtonKind.Danger => (light, Color.FromArgb(254, 242, 242), Color.FromArgb(254, 226, 226), Color.FromArgb(220, 38, 38), AppTheme.TextPrimary),
            _ => (light, Color.FromArgb(241, 245, 249), Color.FromArgb(226, 232, 240), Color.FromArgb(203, 213, 225), AppTheme.TextPrimary)
        };

        btn.Cursor = Cursors.Hand;
        btn.RightToLeft = RightToLeft.No;
        btn.StateCommon.Content.ShortText.Font = AppTheme.FontBold(FontSize);
        Paint(btn.StateCommon.Back, btn.StateCommon.Border, btn.StateCommon.Content, fill, border, text);
        Paint(btn.StateNormal.Back, btn.StateNormal.Border, btn.StateNormal.Content, fill, border, text);
        Paint(btn.StateTracking.Back, btn.StateTracking.Border, btn.StateTracking.Content, hover, border, text);
        Paint(btn.StatePressed.Back, btn.StatePressed.Border, btn.StatePressed.Content, pressed, border, text);
        Paint(btn.OverrideDefault.Back, btn.OverrideDefault.Border, btn.OverrideDefault.Content, fill, border, text);
        Paint(btn.OverrideFocus.Back, btn.OverrideFocus.Border, btn.OverrideFocus.Content, fill, border, text);
        Paint(btn.StateDisabled.Back, btn.StateDisabled.Border, btn.StateDisabled.Content, DisabledBack, DisabledBorder, DisabledText);

        static void Paint(PaletteBack back, PaletteBorder edge, PaletteContent content, Color backColor, Color edgeColor, Color textColor)
        {
            back.Color1 = backColor;
            back.Color2 = backColor;
            back.ColorStyle = PaletteColorStyle.Solid;
            edge.Color1 = edgeColor;
            edge.Color2 = edgeColor;
            edge.ColorStyle = PaletteColorStyle.Solid;
            edge.Width = 1;
            edge.Rounding = 8;
            edge.Draw = InheritBool.True;
            edge.DrawBorders = PaletteDrawBorders.All;
            content.ShortText.Color1 = textColor;
            content.ShortText.Color2 = textColor;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.Padding = new Padding(12, 2, 12, 2);
        }
    }

    /// <summary>Gives the group one shared width (the widest label) and the common height.</summary>
    private static void SizeButtons(int height, params KryptonButton[] buttons)
    {
        var font = AppTheme.FontBold(FontSize);
        // Krypton draws Cairo wider than TextRenderer measures; the slack keeps the last letter inside (as FitButtonWidth does).
        var width = buttons.Max(b => TextRenderer.MeasureText(b.Text, font).Width) + 72;
        width = Math.Max(width, 112);
        foreach (var btn in buttons)
        {
            btn.MinimumSize = new Size(width, height);
            btn.MaximumSize = new Size(width, height);
            btn.Size = new Size(width, height);
        }
    }
}

