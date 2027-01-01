using Krypton.Toolkit;
using Pharmacy.Core.Security;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class InventoryCountControl : UserControl, IRefreshableScreen
{
    private const string CompositeColumn = "Composite";
    private const string CompositePlaceholder = "تحديد…";
    private const int CompositeMaxWidth = 300;
    private readonly AppServices _services;
    private readonly bool _canManage;
    private readonly KryptonDataGridView _gridSessions;
    private readonly KryptonDataGridView _gridLines;
    private readonly KryptonTextBox _txtSearch;
    private readonly Label _lblDetailTitle;
    private readonly Label _emptyHint;
    private readonly TableLayoutPanel _searchHost;
    private readonly TableLayoutPanel _detailLayout;
    private readonly Font _lineTitleFont = AppTheme.FontBold(10.5f);
    private readonly Font _lineSubFont = AppTheme.FontRegular(9.5f);
    private readonly KryptonButton _btnSave;
    private readonly KryptonButton _btnComplete;
    private readonly KryptonButton _btnCancel;
    private readonly KryptonButton _btnExport;
    private readonly KryptonButton _btnPrintSheet;
    private readonly KryptonButton _btnPrintReport;
    private readonly KryptonComboBox _cmbCountUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private string _displayUnitName = PackagingUnitNames.Base;
    private InventoryCountSession? _active;
    private CapturedGridPager _sessionsPager = null!;
    private GridPagerBar _linesPager = null!;
    private readonly int _pagerHeight;
    private readonly DateRangeFilter _sessionsPeriod;
    private readonly KryptonButton _btnPrintSessions;
    private List<InventoryCountSession> _sessions = [];
    private List<InventoryCountLine> _visibleLines = [];
    private string _lastLineFilter = "";
    private List<InventoryCountLine> _lines = [];
    private readonly Dictionary<string, List<MedicineUnit>> _unitsByMedicine = new();
    private bool _recountRequired;

    public InventoryCountControl(AppServices services)
    {
        _services = services;
        _canManage = OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.InventoryCountManage);

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        var top = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 12));
        top.Dock = DockStyle.Top;
        top.RightToLeft = RightToLeft.No;

        // محايدة افتراضياً؛ اللون يظهر فقط عند التحويم/الضغط (StyleSecondary).
        var btnStart = new KryptonButton { Text = "بدء جرد جديد", Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(btnStart, 10f);
        FitBtn(btnStart, actionBtnH, 140);
        btnStart.Click += (_, _) => StartSession();

        _btnSave = new KryptonButton { Text = "حفظ المسودة", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(_btnSave, 10f);
        FitBtn(_btnSave, actionBtnH, 120);
        _btnSave.Click += (_, _) => SaveDraft();

        _btnComplete = new KryptonButton { Text = "إتمام الجرد", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(_btnComplete, 10f);
        FitBtn(_btnComplete, actionBtnH, 120);
        _btnComplete.Click += (_, _) => CompleteSession();

        _btnCancel = new KryptonButton { Text = "إلغاء الجلسة", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        FitBtn(_btnCancel, actionBtnH, 120);
        _btnCancel.Click += (_, _) => CancelSession();

        _btnExport = new KryptonButton { Text = "تصدير الفروق CSV", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(_btnExport, 10f);
        FitBtn(_btnExport, actionBtnH, 150);
        _btnExport.Click += (_, _) => ExportCountReportCsv();

        _btnPrintSheet = new KryptonButton { Text = "طباعة ورقة الجرد (قبل الإدخال)", Enabled = false, Margin = new Padding(8, 0, 0, 0) }.AsPrint();
        AppTheme.StyleSecondaryButton(_btnPrintSheet, 10f);
        FitBtn(_btnPrintSheet, actionBtnH, 220);
        _btnPrintSheet.Click += (_, _) => PrintBlankCountSheet();

        _btnPrintReport = new KryptonButton { Text = "طباعة تقرير الجرد (بعد الإدخال)", Enabled = false, Margin = new Padding(8, 0, 0, 0) }.AsPrint();
        AppTheme.StyleSecondaryButton(_btnPrintReport, 10f);
        FitBtn(_btnPrintReport, actionBtnH, 230);
        _btnPrintReport.Click += (_, _) => PrintCountReport();

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        // First row (from the right): the count workflow in order. Second row: print and export.
        actions.Controls.AddRange([btnStart, _btnSave, _btnComplete, _btnCancel, _btnPrintSheet, _btnPrintReport, _btnExport]);
        foreach (Control btn in actions.Controls)
            btn.Margin = new Padding(8, 4, 0, 4);
        actions.SetFlowBreak(_btnCancel, true);
        top.Controls.Add(actions);
        void FitTopHeight()
        {
            var width = top.ClientSize.Width - top.Padding.Horizontal;
            if (width > 0)
                top.Height = actions.GetPreferredSize(new Size(width, 0)).Height + top.Padding.Vertical;
        }
        top.Height = (actionBtnH + 8) * 2 + top.Padding.Vertical;
        top.SizeChanged += (_, _) => FitTopHeight();

        // مساحة العمل للأسطر أهم من قائمة الجلسات.
        var twoLineRowH = _lineTitleFont.Height + _lineSubFont.Height + 14;
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 12, 0, 0)
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 76f));

        var sessionsCard = AppTheme.CreateCardPanel(new Padding(12));
        sessionsCard.Dock = DockStyle.Fill;
        sessionsCard.Margin = new Padding(0, 0, 6, 0);
        sessionsCard.RightToLeft = RightToLeft.No;
        sessionsCard.Controls.Add(MakeTitle("جلسات الجرد"));

        _gridSessions = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridSessions);
        ApplyRtl(_gridSessions);
        _gridSessions.Columns.Add("Id", "Id");
        _gridSessions.Columns["Id"]!.Visible = false;
        // عمود واحد من سطرين: الاسم، وتحته التاريخ والحالة.
        _gridSessions.Columns.Add("Name", "الاسم");
        _gridSessions.Columns.Add("Date", "التاريخ");
        _gridSessions.Columns.Add("Status", "الحالة");
        _gridSessions.Columns["Date"]!.Visible = false;
        _gridSessions.Columns["Status"]!.Visible = false;
        _gridSessions.ColumnHeadersVisible = false;
        _gridSessions.RowTemplate.Height = twoLineRowH;
        _gridSessions.CellPainting += PaintSessionCell;
        // The narrow list may trim the name; the tooltip has it in full.
        _gridSessions.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridSessions.Rows.Count)
                return;
            var row = _gridSessions.Rows[e.RowIndex];
            var session = _sessions.Find(s => s.Id == row.Cells["Id"].Value?.ToString());
            if (session is not null)
                e.ToolTipText = $"\u200F{row.Cells["Name"].Value}\n{UtcClock.FormatLocalDateTime(session.CountDateUtc)}";
        };
        _gridSessions.SelectionChanged += (_, _) => LoadSelectedSession();
        // A click already opens the session, so details stay on the right-click menu.
        GridCopyHelper.Attach(_gridSessions, hiddenColumns: ["Date", "Status"]);
        sessionsCard.Controls.Add(_gridSessions);
        _sessionsPager = CapturedGridPager.Attach(sessionsCard, _gridSessions);
        _sessionsPager.PageChanged += (_, _) => LoadSelectedSession();
        _gridSessions.BringToFront();
        _btnPrintSessions = PopupStyle.PrintButton("طباعة", PrintSessions);
        _sessionsPeriod = new DateRangeFilter("الكل", _btnPrintSessions);
        _sessionsPeriod.RangeChanged += (_, _) => RefreshData();
        sessionsCard.Controls.Add(_sessionsPeriod);
        // Under the title, above the list.
        sessionsCard.Controls.SetChildIndex(_sessionsPeriod, 1);

        var detailCard = AppTheme.CreateCardPanel(new Padding(12));
        detailCard.Dock = DockStyle.Fill;
        detailCard.Margin = new Padding(6, 0, 0, 0);
        detailCard.RightToLeft = RightToLeft.No;

        _lblDetailTitle = MakeTitle("اختر جلسة أو ابدأ جرداً جديداً");

        var captionH = AppTheme.CaptionHeight(10f);
        _txtSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtSearch);
        AppShortcuts.MarkSearch(_txtSearch);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.TextChanged += (_, _) => RenderLines();
        var inputH = _txtSearch.PreferredSize.Height;
        AppTheme.StyleCombo(_cmbCountUnit);
        _cmbCountUnit.RightToLeft = RightToLeft.Yes;
        _cmbCountUnit.Items.AddRange([PackagingUnitNames.Base, PackagingUnitNames.Pack, PackagingUnitNames.Carton]);
        _cmbCountUnit.SelectedIndex = 0;
        _cmbCountUnit.SelectedIndexChanged += (_, _) =>
        {
            SyncDisplayUnitFromCombo();
            RenderLines();
        };
        _cmbCountUnit.Dock = DockStyle.Fill;

        // RightToLeft=Yes: column 0 is on the right.
        _searchHost = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            Height = captionH + inputH + 10,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 0, 0, 10)
        };
        _searchHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _searchHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        _searchHost.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));
        _searchHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _searchHost.Controls.Add(FilterCaption("بحث بالاسم أو الرمز أو الباركود أو التشغيلة"), 0, 0);
        _searchHost.Controls.Add(FilterCaption("وحدة العد"), 1, 0);
        _searchHost.Controls.Add(_txtSearch, 0, 1);
        _searchHost.Controls.Add(_cmbCountUnit, 1, 1);
        foreach (Control child in _searchHost.Controls)
            child.Margin = Padding.Empty;
        _cmbCountUnit.Margin = new Padding(8, 0, 0, 0);

        _gridLines = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridLines);
        ApplyRtl(_gridLines);
        _gridLines.ReadOnly = false;
        _gridLines.Columns.Add("Id", "Id");
        _gridLines.Columns["Id"]!.Visible = false;
        _gridLines.Columns.Add("Code", "الرمز");
        _gridLines.Columns.Add("Medicine", "الدواء");
        _gridLines.Columns.Add("Batch", "التشغيلة");
        _gridLines.Columns.Add("Expiry", "الصلاحية");
        _gridLines.Columns.Add("Book", "دفتري");
        _gridLines.Columns.Add("Counted", "فعلي");
        _gridLines.Columns.Add(new DataGridViewButtonColumn
        {
            Name = CompositeColumn,
            HeaderText = "عدّ مركّب",
            FlatStyle = FlatStyle.Flat,
            ToolTipText = "عدّ بعدة وحدات معاً، مثل 2 كرتون + 3 باكت + 5 حبة"
        });
        _gridLines.Columns.Add("Variance", "فرق (حبة)");
        _gridLines.Columns.Add("Notes", "ملاحظة");
        // الرمز والتشغيلة يظهران في سطر ثانٍ تحت اسم الدواء بدل عمودين منفصلين.
        _gridLines.Columns["Code"]!.Visible = false;
        _gridLines.Columns["Batch"]!.Visible = false;
        _gridLines.RowTemplate.Height = twoLineRowH;
        _gridLines.CellPainting += PaintLineCell;
        _gridLines.CellFormatting += FormatVariance;
        _gridLines.CellClick += (_, e) =>
        {
            // One click starts typing the count.
            if (e.RowIndex >= 0 && _gridLines.Columns[e.ColumnIndex].Name == "Counted" && !_gridLines.IsCurrentCellInEditMode)
                _gridLines.BeginEdit(true);
        };
        foreach (DataGridViewColumn col in _gridLines.Columns)
        {
            col.ReadOnly = col.Name is not ("Counted" or "Notes");
            if (col.Name is "Book" or "Counted" or "Variance")
                col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }
        _gridLines.CellBeginEdit += OnLineBeginEdit;
        _gridLines.CellEndEdit += OnLineEndEdit;
        _gridLines.CellClick += OnBookClick;
        _gridLines.CellContentClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridLines.Columns[e.ColumnIndex].Name == CompositeColumn)
                EditComposite(_gridLines.Rows[e.RowIndex]);
        };
        GridCopyHelper.Attach(_gridLines, hiddenColumns: ["Code", "Batch"]);
        _linesPager = new GridPagerBar();
        _pagerHeight = _linesPager.Height;
        _linesPager.PageChanged += (_, _) =>
        {
            CopyNotesFromGrid();
            RenderLines();
        };

        _emptyHint = new Label
        {
            Text = RtlLine("اختر جلسة من القائمة أو اضغط «بدء جرد جديد»"),
            Font = AppTheme.FontHeading(14f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White,
            Visible = true
        };
        var linesHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White, RightToLeft = RightToLeft.No };
        linesHost.Controls.Add(_gridLines);
        linesHost.Controls.Add(_emptyHint);

        // Fixed rows, so restyling or hiding a part can never change the order: title, search, lines, pager.
        _detailLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _detailLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _detailLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _lblDetailTitle.Height));
        _detailLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _searchHost.Height));
        _detailLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _detailLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _linesPager.Height));
        foreach (var (part, row) in new (Control, int)[] { (_lblDetailTitle, 0), (_searchHost, 1), (linesHost, 2), (_linesPager, 3) })
        {
            part.Dock = DockStyle.Fill;
            part.Margin = Padding.Empty;
            _detailLayout.Controls.Add(part, 0, row);
        }
        detailCard.Controls.Add(_detailLayout);
        ShowEmpty(true);

        split.Controls.Add(sessionsCard, 0, 0);
        split.Controls.Add(detailCard, 1, 0);

        Controls.Add(split);
        Controls.Add(top);
        GridPageScrollHost.Wrap(this, null, _gridSessions, _gridLines);
    }

    public void RefreshData()
    {
        var keepId = _active?.Id;
        var sessions = _services.InventoryCounts.ListSessions();
        _sessionsPeriod.SetStart(sessions.Select(s => s.CountDateUtc));
        _sessions = sessions.Where(s => _sessionsPeriod.Contains(s.CountDateUtc)).ToList();
        _btnPrintSessions.Enabled = _sessions.Count > 0;
        _gridSessions.Rows.Clear();
        foreach (var s in _sessions)
        {
            var sessionTitle = string.IsNullOrWhiteSpace(s.SessionNumber)
                ? s.Name
                : $"{s.SessionNumber} · {s.Name}";
            _gridSessions.Rows.Add(
                s.Id,
                sessionTitle,
                UtcClock.FormatLocalDateTime(s.CountDateUtc),
                InventoryCountRules.DescribeStatus(s.Status));
        }

        AppTheme.FitArabicGridColumns(_gridSessions, maxColWidth: 160);
        _sessionsPager.Capture();
        _sessionsPager.Bar.Visible = _sessionsPager.TotalCount > _sessionsPager.Bar.PageSize;
        if (keepId is not null)
        {
            var index = _sessions.FindIndex(s => s.Id == keepId);
            if (index >= 0)
                _sessionsPager.GoToIndex(index);
            foreach (DataGridViewRow row in _gridSessions.Rows)
            {
                if (row.Cells["Id"].Value?.ToString() == keepId)
                {
                    row.Selected = true;
                    break;
                }
            }
        }
        else if (_gridSessions.SelectedRows.Count == 0)
        {
            ShowEmpty(true);
        }

        UpdateActionState();
    }

    private void PrintSessions()
    {
        try
        {
            ReportExportHelper.PrintTablePreview(new ReportTable
            {
                Title = "سجل جلسات الجرد",
                Subtitle = $"الفترة {_sessionsPeriod.Period.Describe()} - {_services.CurrentSettings.PharmacyName}",
                Columns = [new("الجلسة", 2f), new("التاريخ"), new("الحالة")],
                Rows = _sessions.Select(s => (IReadOnlyList<string>)
                [
                    string.IsNullOrWhiteSpace(s.SessionNumber) ? s.Name : $"{s.SessionNumber} · {s.Name}",
                    UtcClock.FormatLocalDateTime(s.CountDateUtc),
                    InventoryCountRules.DescribeStatus(s.Status)
                ]).ToList()
            }, _services.PrintContext, FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LoadSelectedSession()
    {
        if (_gridSessions.SelectedRows.Count == 0)
        {
            _active = null;
            _lines = [];
            _lblDetailTitle.Text = RtlLine("اختر جلسة أو ابدأ جرداً جديداً");
            ShowEmpty(true);
            UpdateActionState();
            return;
        }

        var id = _gridSessions.SelectedRows[0].Cells["Id"].Value?.ToString();
        if (string.IsNullOrWhiteSpace(id))
            return;

        _active = _services.InventoryCounts.GetById(id);
        _lines = _active?.Lines.ToList() ?? [];
        _unitsByMedicine.Clear();
        if (_active is null)
        {
            _lblDetailTitle.Text = RtlLine("جلسة غير موجودة");
            ShowEmpty(true);
        }
        else
        {
            var varHint = _active.VarianceLineCount > 0 ? $" — فروق: {_active.VarianceLineCount}" : "";
            var sessionTitle = string.IsNullOrWhiteSpace(_active.SessionNumber)
                ? _active.Name
                : $"{_active.SessionNumber} · {_active.Name}";
            _lblDetailTitle.Text =
                RtlLine($"{sessionTitle} — {InventoryCountRules.DescribeStatus(_active.Status)}{varHint}");
            ShowEmpty(false);
            RenderLines();
        }

        UpdateActionState();
    }

    private void ShowEmpty(bool empty)
    {
        _emptyHint.Visible = empty;
        _gridLines.Visible = !empty;
        _searchHost.Visible = !empty;
        _linesPager.Visible = !empty;
        _detailLayout.RowStyles[1].Height = empty ? 0 : AppTheme.CaptionHeight(10f) + _txtSearch.PreferredSize.Height + 10;
        _detailLayout.RowStyles[3].Height = empty ? 0 : _pagerHeight;
        if (empty)
        {
            _gridLines.Rows.Clear();
            _emptyHint.BringToFront();
        }
        else
        {
            _gridLines.BringToFront();
        }
    }

    private void RenderLines()
    {
        var q = _txtSearch.Text.Trim();
        IEnumerable<InventoryCountLine> filtered = _lines;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var normalizedQuery = HumanIdRules.NormalizeSearchQuery(q);
            filtered = filtered.Where(l =>
                HumanIdRules.MatchesCode(l.MedicineCode, q, HumanIdRules.MedicinePrefix) ||
                l.MedicineArabicName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(l.MedicineBarcode) && (l.MedicineBarcode.Contains(q, StringComparison.OrdinalIgnoreCase) || l.MedicineBarcode.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))) ||
                l.BatchNumber.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var editable = _active is not null && InventoryCountRules.CanEdit(_active);
        _gridLines.Columns["Counted"]!.ReadOnly = !editable;
        _gridLines.Columns["Notes"]!.ReadOnly = !editable;

        SyncDisplayUnitFromCombo();
        var resetPage = !string.Equals(q, _lastLineFilter, StringComparison.Ordinal);
        _lastLineFilter = q;
        _visibleLines = filtered.ToList();
        _linesPager.Bind(_visibleLines.Count, resetPage);
        _gridLines.Rows.Clear();
        foreach (var l in _linesPager.CurrentSlice(_visibleLines))
        {
            var factor = FactorFor(l);
            var bookBase = l.DisplayBookQty;
            var bookDisp = factor <= 1 ? bookBase : PackagingUnitRules.FloorPacksFromBase(bookBase, factor);
            object countedDisp = "";
            if (l.CountedQty.HasValue)
                countedDisp = factor <= 1
                    ? l.CountedQty.Value
                    : PackagingUnitRules.FloorPacksFromBase(l.CountedQty.Value, factor);
            var index = _gridLines.Rows.Add(
                l.Id,
                string.IsNullOrWhiteSpace(l.MedicineCode) ? "-" : l.MedicineCode,
                l.MedicineArabicName,
                l.BatchNumber,
                l.ExpiryDate,
                bookDisp,
                countedDisp,
                "",
                l.ObservationAccepted ? l.Variance : "",
                l.LineNotes ?? "");
            _gridLines.Rows[index].Cells["Medicine"].ToolTipText = RtlLine(l.MedicineArabicName) + "\n" + LineSubtitle(_gridLines.Rows[index]);
            ShowComposite(_gridLines.Rows[index], l, editable);
        }

        AppTheme.FitArabicGridColumns(_gridLines, maxColWidth: 200);
        FitCompositeColumn();
        if (_gridLines.Columns["Medicine"] is { } med)
        {
            // Wide enough for the name and its code/batch line, within a cap that keeps the counts in view.
            var needed = 220;
            foreach (DataGridViewRow row in _gridLines.Rows)
            {
                needed = Math.Max(needed, TextRenderer.MeasureText(Convert.ToString(row.Cells["Medicine"].Value), _lineTitleFont).Width + 28);
                needed = Math.Max(needed, TextRenderer.MeasureText(LineSubtitle(row), _lineSubFont).Width + 28);
            }
            med.MinimumWidth = Math.Min(needed, 340);
            med.FillWeight = 340;
        }
        foreach (var key in new[] { "Book", "Counted", "Variance" })
        {
            if (_gridLines.Columns[key] is { } col)
            {
                col.MinimumWidth = Math.Max(col.MinimumWidth, 72);
                col.FillWeight = 72;
            }
        }
    }

    private void CopyNotesFromGrid()
    {
        foreach (DataGridViewRow row in _gridLines.Rows)
        {
            if (row.IsNewRow) continue;
            var line = FindLine(row.Cells["Id"].Value?.ToString());
            if (line is null) continue;
            line.LineNotes = Convert.ToString(row.Cells["Notes"].Value);
        }
    }

    private int FactorFor(InventoryCountLine line)
    {
        if (_displayUnitName == PackagingUnitNames.Base)
            return 1;
        if (!_unitsByMedicine.TryGetValue(line.MedicineId, out var units))
        {
            units = _services.MedicineUnits.ListForMedicine(line.MedicineId).ToList();
            _unitsByMedicine[line.MedicineId] = units;
        }

        var match = units.FirstOrDefault(u => u.IsActive && u.UnitNameAr == _displayUnitName);
        return match is null || match.FactorToBase < 1 ? 1 : match.FactorToBase;
    }

    private int DisplayToBase(InventoryCountLine line, int displayQty)
    {
        var factor = FactorFor(line);
        if (factor <= 1)
            return displayQty;
        var previous = line.CountedQty ?? line.ExpectedQtyAtObservation ?? line.BookQty;
        var remainder = previous % factor;
        return PackagingUnitRules.ToBaseQuantity(displayQty, factor) + remainder;
    }

    private void OnLineBeginEdit(object? sender, DataGridViewCellCancelEventArgs e)
    {
        if (e.RowIndex < 0 || _gridLines.Columns[e.ColumnIndex].Name != "Counted")
            return;
        if (_active is null || !InventoryCountRules.CanEdit(_active) || _services.CurrentUser is null)
        {
            e.Cancel = true;
            return;
        }

        var row = _gridLines.Rows[e.RowIndex];
        var line = FindLine(row.Cells["Id"].Value?.ToString());
        if (line is null || !TryArm(row, line))
            e.Cancel = true;
    }

    private void OnLineEndEdit(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _active is null || _services.CurrentUser is null)
            return;
        var row = _gridLines.Rows[e.RowIndex];
        var line = FindLine(row.Cells["Id"].Value?.ToString());
        if (line is null)
            return;

        var column = _gridLines.Columns[e.ColumnIndex].Name;
        if (column == "Notes")
        {
            line.LineNotes = Convert.ToString(row.Cells["Notes"].Value);
            return;
        }

        if (column != "Counted")
            return;

        if (!int.TryParse(Convert.ToString(row.Cells["Counted"].Value), out var display) || display < 0)
        {
            row.Cells["Counted"].Value = line.CountedQty.HasValue ? line.CountedQty.Value : "";
            return;
        }

        CommitCount(row, line, DisplayToBase(line, display), breakdown: null);
    }

    /// <summary>Saves a counted base quantity for the line; <paramref name="breakdown"/> is the mixed-count note or null.</summary>
    private void CommitCount(DataGridViewRow row, InventoryCountLine line, int baseQty, string? breakdown)
    {
        if (_active is null || _services.CurrentUser is null)
            return;
        try
        {
            var result = _services.InventoryCounts.AcceptLineEdit(
                _active.Id, line.Id, baseQty, line.LineNotes, _services.CurrentUser.Id, breakdown);
            var factor = FactorFor(line);
            line.ExpectedQtyAtObservation = result.ExpectedQty;
            line.ObservedThroughMovementSeq = result.ObservedThroughMovementSeq;
            row.Cells["Book"].Value = factor <= 1
                ? result.ExpectedQty
                : PackagingUnitRules.FloorPacksFromBase(result.ExpectedQty, factor);
            if (!result.Accepted)
            {
                line.CountedQty = null;
                line.ObservationAccepted = false;
                line.PackagingBreakdown = null;
                row.Cells["Counted"].Value = "";
                row.Cells["Variance"].Value = "";
                ShowComposite(row, line, editable: true);
                _recountRequired = true;
                AppTheme.ShowRtlMessage(this,
                    "تغيّر المخزون بعد بدء العد. أُلغي الرقم المدخل. أعد العد على الكمية الدفترية الجديدة.",
                    "الجرد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            line.CountedQty = result.CountedQty;
            line.ObservationAccepted = true;
            line.PackagingBreakdown = breakdown;
            row.Cells["Counted"].Value = factor <= 1 ? baseQty : PackagingUnitRules.FloorPacksFromBase(baseQty, factor);
            row.Cells["Variance"].Value = line.Variance;
            ShowComposite(row, line, editable: true);
            FitCompositeColumn();
            _recountRequired = false;
        }
        catch (Exception ex)
        {
            row.Cells["Counted"].Value = "";
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ العد", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private bool TryArm(DataGridViewRow row, InventoryCountLine line)
    {
        if (_active is null || !InventoryCountRules.CanEdit(_active) || _services.CurrentUser is null)
            return false;
        try
        {
            var armed = _services.InventoryCounts.ArmLine(_active.Id, line.Id, _services.CurrentUser.Id);
            line.ExpectedQtyAtObservation = armed.ExpectedQty;
            line.ObservedThroughMovementSeq = armed.ObservedThroughMovementSeq;
            line.ObservationAccepted = armed.AlreadyAccepted;
            var factor = FactorFor(line);
            row.Cells["Book"].Value = factor <= 1
                ? armed.ExpectedQty
                : PackagingUnitRules.FloorPacksFromBase(armed.ExpectedQty, factor);
            return true;
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر بدء العد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private void EditComposite(DataGridViewRow row)
    {
        var line = FindLine(row.Cells["Id"].Value?.ToString());
        if (line is null || _active is null || !InventoryCountRules.CanEdit(_active))
            return;
        if (!TryArm(row, line))
            return;
        using var dlg = new CompositeQuantityForm(CompositeUnitsFor(line), PartsOf(line));
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
            return;
        CommitCount(row, line, dlg.BaseQuantity, PackagingUnitRules.BreakdownToJson(dlg.Parts));
    }

    private List<MedicineUnit> ActiveUnitsFor(string medicineId)
    {
        if (!_unitsByMedicine.TryGetValue(medicineId, out var units))
        {
            units = _services.MedicineUnits.ListForMedicine(medicineId).ToList();
            _unitsByMedicine[medicineId] = units;
        }
        return units.Where(u => u.IsActive).ToList();
    }

    /// <summary>The medicine's units down to its smallest sellable one (حبة, باكت, أمبولة or a custom name).</summary>
    private IEnumerable<(string Name, int Factor)> CompositeUnitsFor(InventoryCountLine line) =>
        PackagingUnitRules.SelectableUnits(ActiveUnitsFor(line.MedicineId))
            .Select(u => (u.UnitNameAr, Math.Max(1, u.FactorToBase)));

    private string BaseNameFor(InventoryCountLine line) =>
        PackagingUnitRules.BaseDisplayName(ActiveUnitsFor(line.MedicineId).Select(u => (u.UnitNameAr, u.FactorToBase)));

    private static IReadOnlyList<PackagingBreakdownPart>? PartsOf(InventoryCountLine line)
    {
        if (string.IsNullOrWhiteSpace(line.PackagingBreakdown) || !line.CountedQty.HasValue)
            return null;
        try
        {
            return PackagingUnitRules.ValidateBreakdown(line.PackagingBreakdown, line.CountedQty.Value);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void ShowComposite(DataGridViewRow row, InventoryCountLine line, bool editable)
    {
        var cell = row.Cells[CompositeColumn];
        var parts = line.ObservationAccepted ? PartsOf(line) : null;
        if (parts is { Count: > 0 })
        {
            cell.Value = "\u200F" + PackagingUnitRules.FormatComposite(parts);
            cell.ToolTipText = $"\u200Fالمجموع: {PackagingUnitRules.FormatComposite(parts)} = {line.CountedQty} {BaseNameFor(line)}";
        }
        else
        {
            cell.Value = editable ? CompositePlaceholder : "";
            cell.ToolTipText = editable ? "\u200Fعدّ بعدة وحدات معاً، مثل 2 كرتون + 3 باكت + 5 حبة" : "";
        }
    }

    /// <summary>Wide enough for the longest mixed count up to a cap; longer ones keep the full text in the tooltip.</summary>
    private void FitCompositeColumn()
    {
        if (_gridLines.Columns[CompositeColumn] is not { } col)
            return;
        var font = _gridLines.DefaultCellStyle.Font ?? _gridLines.StateCommon.DataCell.Content.Font ?? AppTheme.FontRegular(10.5f);
        var width = 110;
        foreach (DataGridViewRow row in _gridLines.Rows)
        {
            var text = Convert.ToString(row.Cells[CompositeColumn].Value) ?? "";
            if (text.Length > 0)
                width = Math.Max(width, TextRenderer.MeasureText(text, font).Width + 32);
        }
        col.MinimumWidth = Math.Min(width, CompositeMaxWidth);
        col.FillWeight = col.MinimumWidth;
    }

    private void OnBookClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _active is null || !InventoryCountRules.CanEdit(_active) || _services.CurrentUser is null)
            return;
        if (_gridLines.Columns[e.ColumnIndex].Name != "Book")
            return;
        var row = _gridLines.Rows[e.RowIndex];
        var line = FindLine(row.Cells["Id"].Value?.ToString());
        if (line is null)
            return;
        try
        {
            _services.InventoryCounts.ClearArm(_active.Id, line.Id, _services.CurrentUser.Id);
            line.ObservedThroughMovementSeq = null;
            line.ExpectedQtyAtObservation = null;
            line.ObservationAccepted = false;
            line.CountedQty = null;
            line.PackagingBreakdown = null;
            var factor = FactorFor(line);
            row.Cells["Book"].Value = factor <= 1 ? line.BookQty : PackagingUnitRules.FloorPacksFromBase(line.BookQty, factor);
            row.Cells["Counted"].Value = "";
            row.Cells["Variance"].Value = "";
            ShowComposite(row, line, editable: true);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر إعادة العد", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private InventoryCountLine? FindLine(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : _lines.FirstOrDefault(l => l.Id == id);

    private void SyncDisplayUnitFromCombo()
    {
        _displayUnitName = _cmbCountUnit.SelectedIndex switch
        {
            1 => PackagingUnitNames.Pack,
            2 => PackagingUnitNames.Carton,
            _ => PackagingUnitNames.Base
        };
        var unitLabel = _displayUnitName;
        if (_gridLines.Columns["Book"] is { } book)
            book.HeaderText = $"دفتري ({unitLabel})";
        if (_gridLines.Columns["Counted"] is { } counted)
            counted.HeaderText = $"فعلي ({unitLabel})";
    }

    private void StartSession()
    {
        if (!_canManage)
        {
            AppTheme.ShowRtlMessage(this, "بدء الجرد متاح للمدير وأمين المخازن فقط.", "صلاحيات",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new InventoryCountStartDialog();
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var userId = _services.RequireUserId();
            var session = _services.InventoryCounts.Start(new InventoryCountStartRequest
            {
                Name = dlg.SessionName,
                Notes = dlg.SessionNotes,
                CreatedByUserId = userId
            });
            _sessionsPeriod.Reset();
            RefreshData();
            foreach (DataGridViewRow row in _gridSessions.Rows)
            {
                if (row.Cells["Id"].Value?.ToString() == session.Id)
                {
                    row.Selected = true;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر بدء الجرد", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveDraft()
    {
        if (_active is null || !InventoryCountRules.CanEdit(_active))
            return;
        if (_recountRequired)
        {
            _recountRequired = false;
            return;
        }
        CopyNotesFromGrid();
        try
        {
            _services.InventoryCounts.SaveLines(_active.Id, _lines, _services.RequireUserId());
            AppTheme.ShowRtlMessage(this, "تم حفظ المسودة.", "الجرد", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshData();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الحفظ", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void CompleteSession()
    {
        if (_active is null || !_canManage)
            return;
        if (_recountRequired)
        {
            _recountRequired = false;
            return;
        }
        CopyNotesFromGrid();
        var found = InventoryCountSummary.From(_lines);
        var confirm = AppTheme.ShowRtlMessage(this,
            $"عددت {found.Counted} تشغيلة، وفي {found.ShortBatches + found.ExtraBatches} منها فرق سيُعدَّل في المخزون."
                + (found.NotCounted > 0 ? $"\nلم تُعدّ {found.NotCounted} تشغيلة، وستبقى كميتها كما هي. ما ليس موجوداً على الرف اكتب له 0." : "")
                + "\nلا يمكن تعديل الجرد بعد إتمامه. هل تريد المتابعة؟",
            "تأكيد إتمام الجرد",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes)
            return;

        try
        {
            using var result = ApplyCompletion();
            AppTheme.PolishText(result);
            result.ShowDialog(FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الإتمام", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private InventoryCountResultForm ApplyCompletion()
    {
        _services.InventoryCounts.SaveLines(_active!.Id, _lines, _services.RequireUserId());
        var done = _services.InventoryCounts.Complete(_active.Id, _services.RequireUserId());
        RefreshData();
        var currency = _services.CurrentSettings.CurrencySymbol;
        InventoryCountResultForm? form = null;
        form = new InventoryCountResultForm(InventoryCountSummary.From(done.Lines),
            string.IsNullOrWhiteSpace(done.SessionNumber) ? done.Name : $"{done.SessionNumber} · {done.Name}", currency,
            () =>
            {
                try
                {
                    ReportExportHelper.PrintTablePreview(
                        InventoryExportTables.BuildCountVarianceReport(done, done.Lines, variancesOnly: true, currency), _services.PrintContext, form);
                }
                catch (Exception ex)
                {
                    AppTheme.ShowRtlMessage(form, ex.Message, "تعذرت الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
        return form;
    }

    public InventoryCountResultForm CompleteForTests() => ApplyCompletion();

    private void CancelSession()
    {
        if (_active is null || !InventoryCountRules.CanEdit(_active))
            return;
        if (AppTheme.ShowRtlMessage(this, "إلغاء الجلسة دون تطبيق أي تسوية؟", "تأكيد",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        try
        {
            _services.InventoryCounts.Cancel(_active.Id, _services.RequireUserId());
            RefreshData();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الإلغاء", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void PrintBlankCountSheet()
    {
        if (_active is null)
            return;
        try
        {
            ReportExportHelper.PrintTablePreview(BuildBlankCountSheet(), _services.PrintContext, FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void PrintCountReport()
    {
        if (_active is null)
            return;
        var variancesOnly = AskVariancesOnly("طباعة تقرير الجرد");
        if (variancesOnly is null)
            return;
        try
        {
            CopyNotesFromGrid();
            ReportExportHelper.PrintTablePreview(BuildCountVarianceReport(variancesOnly.Value), _services.PrintContext, FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportCountReportCsv()
    {
        if (_active is null)
            return;
        var variancesOnly = AskVariancesOnly("تصدير تقرير الجرد");
        if (variancesOnly is null)
            return;
        try
        {
            CopyNotesFromGrid();
            var stamp = variancesOnly.Value ? "جرد-فروق" : "جرد-كامل";
            var table = BuildCountVarianceReport(variancesOnly.Value);
            if (ReportExportHelper.ExportTableToCsv(table, stamp, FindForm()))
                _services.LogExport($"تقرير الجرد {_active.SessionNumber}", table.Rows.Count);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر التصدير", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Yes = variances only, No = all lines, Cancel = abort.</summary>
    private bool? AskVariancesOnly(string title)
    {
        var choice = AppTheme.ShowRtlMessage(this,
            "هل تريد الفروقات فقط؟\nنعم: الفروقات فقط\nلا: كل الأسطر",
            title,
            MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Question);
        return choice switch
        {
            DialogResult.Yes => true,
            DialogResult.No => false,
            _ => null
        };
    }

    private void UpdateActionState()
    {
        var open = _active is not null && InventoryCountRules.CanEdit(_active);
        _btnSave.Enabled = open;
        _btnComplete.Enabled = open && _canManage;
        _btnCancel.Enabled = open && _canManage;
        _btnExport.Enabled = _active is not null;
        _btnPrintSheet.Enabled = _active is not null;
        _btnPrintReport.Enabled = _active is not null;
    }

    public bool HasCountPrintButtonsForTests() =>
        _btnPrintSheet.Text == "طباعة ورقة الجرد (قبل الإدخال)"
        && _btnPrintReport.Text == "طباعة تقرير الجرد (بعد الإدخال)"
        && _btnExport.Text == "تصدير الفروق CSV";

    public ReportTable BuildBlankCountSheetForTests() => BuildBlankCountSheet();

    public ReportTable BuildCountVarianceReportForTests(bool variancesOnly) => BuildCountVarianceReport(variancesOnly);

    private ReportTable BuildBlankCountSheet()
    {
        if (_active is null)
            throw new InvalidOperationException("اختر جلسة جرد أولاً.");
        SyncDisplayUnitFromCombo();
        var ordered = _lines
            .OrderBy(l => l.MedicineArabicName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.ExpiryDate, StringComparer.Ordinal)
            .ThenBy(l => l.BatchNumber, StringComparer.Ordinal)
            .ToList();
        return InventoryExportTables.BuildBlankCountSheet(
            _active,
            ordered,
            _displayUnitName,
            FactorFor,
            _services.CurrentUser?.FullName);
    }

    private ReportTable BuildCountVarianceReport(bool variancesOnly)
    {
        if (_active is null)
            throw new InvalidOperationException("اختر جلسة جرد أولاً.");
        return InventoryExportTables.BuildCountVarianceReport(_active, _lines, variancesOnly, _services.CurrentSettings.CurrencySymbol);
    }

    public string? ActiveSessionIdForTests => _active?.Id;

    /// <summary>Selects one session, on whichever page of the list it is.</summary>
    /// <param name="batchId">Marks the line of this batch.</param>
    public bool ShowSession(string sessionId, string? batchId)
    {
        if (!ShowSession(sessionId))
            return false;
        if (batchId is null)
            return true;
        _txtSearch.Text = "";
        var index = _visibleLines.FindIndex(l => l.BatchId == batchId);
        if (index < 0)
            return true;
        _linesPager.JumpToIndex(index);
        RenderLines();
        AttentionFlash.Rows(_gridLines, [index - _linesPager.Offset]);
        return true;
    }

    /// <summary>Selects one session, on whichever page of the list it is.</summary>
    public bool ShowSession(string sessionId)
    {
        if (_sessions.TrueForAll(s => s.Id != sessionId))
            _sessionsPeriod.Reset();
        var index = _sessions.FindIndex(s => s.Id == sessionId);
        if (index < 0)
            return false;
        _sessionsPager.GoToIndex(index);
        SelectSessionForTests(sessionId);
        return _active?.Id == sessionId;
    }

    public void SelectSessionForTests(string sessionId)
    {
        foreach (DataGridViewRow row in _gridSessions.Rows)
        {
            if (row.Cells["Id"].Value?.ToString() == sessionId)
            {
                _gridSessions.ClearSelection();
                row.Selected = true;
            }
        }
        LoadSelectedSession();
    }

    /// <summary>Same path as accepting the dialog: arms the line, then saves the parts' base total with the note.</summary>
    public void ApplyCompositeForTests(string lineId, IEnumerable<(string Unit, int Quantity)> quantities)
    {
        var row = RowForTests(lineId);
        var line = FindLine(lineId)!;
        var factors = CompositeUnitsFor(line).ToDictionary(u => u.Name, u => u.Factor);
        var parts = quantities.Select(q => new PackagingBreakdownPart(q.Unit, factors[q.Unit], q.Quantity)).ToList();
        if (!TryArm(row, line))
            throw new InvalidOperationException("تعذر بدء العد.");
        CommitCount(row, line, PackagingUnitRules.CompositeToBase(parts.Select(p => (p.Quantity, p.FactorToBase))),
            PackagingUnitRules.BreakdownToJson(parts));
    }

    /// <summary>Types a plain count into فعلي (in the selected display unit) and ends the edit.</summary>
    public void TypeCountedForTests(string lineId, int displayQty)
    {
        var row = RowForTests(lineId);
        var line = FindLine(lineId)!;
        if (!TryArm(row, line))
            throw new InvalidOperationException("تعذر بدء العد.");
        row.Cells["Counted"].Value = displayQty;
        OnLineEndEdit(_gridLines, new DataGridViewCellEventArgs(_gridLines.Columns["Counted"]!.Index, row.Index));
    }

    public IReadOnlyList<string> CompositeUnitNamesForTests(string lineId)
    {
        using var dlg = new CompositeQuantityForm(CompositeUnitsFor(FindLine(lineId)!));
        return dlg.UnitNamesForTests;
    }

    public string LineCellForTests(string lineId, string column) =>
        (Convert.ToString(RowForTests(lineId).Cells[column].Value) ?? "").Replace("\u200F", "", StringComparison.Ordinal);

    public string CompositeTooltipForTests(string lineId) =>
        RowForTests(lineId).Cells[CompositeColumn].ToolTipText.Replace("\u200F", "", StringComparison.Ordinal);

    /// <summary>The mixed-count cell is an RTL paragraph wide enough for its text.</summary>
    public bool CompositeCellFitsForTests(string lineId)
    {
        var text = Convert.ToString(RowForTests(lineId).Cells[CompositeColumn].Value) ?? "";
        var font = _gridLines.DefaultCellStyle.Font ?? _gridLines.StateCommon.DataCell.Content.Font ?? AppTheme.FontRegular(10.5f);
        return _gridLines.RightToLeft == RightToLeft.Yes
            && text.StartsWith('\u200F')
            && _gridLines.Columns[CompositeColumn]!.Width >= TextRenderer.MeasureText(text, font).Width + 16;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<InventoryCountLine> LinesForTests => _lines;

    private DataGridViewRow RowForTests(string lineId)
    {
        var index = _visibleLines.FindIndex(l => l.Id == lineId);
        if (index >= 0)
        {
            _linesPager.JumpToIndex(index);
            RenderLines();
        }
        return _gridLines.Rows.Cast<DataGridViewRow>().Single(r => r.Cells["Id"].Value?.ToString() == lineId);
    }

    private static Label MakeTitle(string text) => new()
    {
        Text = RtlLine(text),
        Font = AppTheme.FontBold(11f),
        ForeColor = AppTheme.TextPrimary,
        Dock = DockStyle.Top,
        Height = Math.Max(36, AppTheme.CaptionHeight(11f) + 8),
        TextAlign = ContentAlignment.TopRight,
        AutoEllipsis = false,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White,
        Padding = new Padding(0, 4, 0, 4)
    };

    /// <summary>RTL embedding: AppTheme.PolishText resets every label to left-to-right, which would reorder mixed text.</summary>
    private static string RtlLine(string text) => "\u202B" + text + "\u202C";

    private static string Ltr(object? text) => "\u202A" + text + "\u202C";

    private static string LineSubtitle(DataGridViewRow row) =>
        RtlLine($"{Ltr(row.Cells["Code"].Value)}  ·  تشغيلة {Ltr(row.Cells["Batch"].Value)}");

    private void PaintSessionCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != _gridSessions.Columns["Name"]!.Index)
            return;
        var row = _gridSessions.Rows[e.RowIndex];
        PaintTwoLines(e, Convert.ToString(e.Value) ?? "", RtlLine($"{Ltr(row.Cells["Date"].Value)}  ·  {row.Cells["Status"].Value}"));
    }

    private void PaintLineCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0)
            return;
        var name = _gridLines.Columns[e.ColumnIndex].Name;
        if (name == "Medicine")
        {
            PaintTwoLines(e, Convert.ToString(e.Value) ?? "", LineSubtitle(_gridLines.Rows[e.RowIndex]));
        }
        else if (name == "Counted" && _active is not null && InventoryCountRules.CanEdit(_active))
        {
            // Looks like an input box, so it is clear where the count goes.
            e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            var box = Rectangle.Inflate(e.CellBounds, -8, -9);
            using (var back = new SolidBrush(Color.White))
                e.Graphics!.FillRectangle(back, box);
            using (var pen = new Pen(AppTheme.InputBorder))
                e.Graphics!.DrawRectangle(pen, box);
            var text = Convert.ToString(e.Value) ?? "";
            TextRenderer.DrawText(e.Graphics!, text.Length == 0 ? "اكتب" : text, text.Length == 0 ? _lineSubFont : _lineTitleFont, box,
                text.Length == 0 ? AppTheme.InputBorder : AppTheme.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            e.Handled = true;
        }
    }

    private void PaintTwoLines(DataGridViewCellPaintingEventArgs e, string title, string subtitle)
    {
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        const TextFormatFlags flags = TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        var area = Rectangle.Inflate(e.CellBounds, -10, 0);
        var top = area.Top + (area.Height - _lineTitleFont.Height - _lineSubFont.Height) / 2;
        TextRenderer.DrawText(e.Graphics!, title, _lineTitleFont, new Rectangle(area.X, top, area.Width, _lineTitleFont.Height), AppTheme.TextPrimary, flags);
        TextRenderer.DrawText(e.Graphics!, subtitle, _lineSubFont, new Rectangle(area.X, top + _lineTitleFont.Height, area.Width, _lineSubFont.Height), AppTheme.TextMuted, flags);
        e.Handled = true;
    }

    /// <summary>Signs and colours the difference; the stored value stays a plain number.</summary>
    private void FormatVariance(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _gridLines.Columns[e.ColumnIndex].Name != "Variance" || e.Value is not int variance)
            return;
        e.Value = variance == 0 ? "مطابق" : "\u200E" + variance.ToString("+0;-0", System.Globalization.CultureInfo.InvariantCulture);
        var color = variance switch
        {
            > 0 => Color.FromArgb(21, 128, 61),
            < 0 => Color.FromArgb(185, 28, 28),
            _ => AppTheme.TextMuted
        };
        e.CellStyle!.ForeColor = color;
        e.CellStyle.SelectionForeColor = color;
        e.CellStyle.Font = _lineTitleFont;
        e.FormattingApplied = true;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _lineTitleFont.Dispose();
            _lineSubFont.Dispose();
        }
    }

    private static Label FilterCaption(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextMuted,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White
    };

    private static void ApplyRtl(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
    }

    private static void FitBtn(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var width = Math.Max(minWidth, textW + 40);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
    }
}
