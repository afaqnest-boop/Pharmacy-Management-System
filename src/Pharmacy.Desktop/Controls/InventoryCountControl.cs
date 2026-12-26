using Krypton.Toolkit;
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
    private readonly bool _isAdmin;
    private readonly KryptonDataGridView _gridSessions;
    private readonly KryptonDataGridView _gridLines;
    private readonly KryptonTextBox _txtSearch;
    private readonly Label _lblDetailTitle;
    private readonly Label _emptyHint;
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
    private List<InventoryCountSession> _sessions = [];
    private List<InventoryCountLine> _visibleLines = [];
    private string _lastLineFilter = "";
    private List<InventoryCountLine> _lines = [];
    private readonly Dictionary<string, List<MedicineUnit>> _unitsByMedicine = new();
    private bool _recountRequired;

    public InventoryCountControl(AppServices services)
    {
        _services = services;
        _isAdmin = string.Equals(_services.CurrentUser?.Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        var top = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 12));
        top.Dock = DockStyle.Top;
        top.Height = actionBtnH * 2 + 28;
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

        _btnPrintSheet = new KryptonButton { Text = "طباعة ورقة الجرد (قبل الإدخال)", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(_btnPrintSheet, 10f);
        FitBtn(_btnPrintSheet, actionBtnH, 220);
        _btnPrintSheet.Click += (_, _) => PrintBlankCountSheet();

        _btnPrintReport = new KryptonButton { Text = "طباعة تقرير الجرد (بعد الإدخال)", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(_btnPrintReport, 10f);
        FitBtn(_btnPrintReport, actionBtnH, 230);
        _btnPrintReport.Click += (_, _) => PrintCountReport();

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        actions.Controls.Add(_btnPrintReport);
        actions.Controls.Add(_btnPrintSheet);
        actions.Controls.Add(_btnExport);
        actions.Controls.Add(_btnCancel);
        actions.Controls.Add(_btnComplete);
        actions.Controls.Add(_btnSave);
        actions.Controls.Add(btnStart);
        top.Controls.Add(actions);

        // مساحة العمل للأسطر أهم من قائمة الجلسات.
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 12, 0, 0)
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70f));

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
        // ثلاثة أعمدة فقط حتى لا يُقص النص ولا يظهر سكرول أفقي.
        _gridSessions.Columns.Add("Name", "الاسم");
        _gridSessions.Columns.Add("Date", "التاريخ");
        _gridSessions.Columns.Add("Status", "الحالة");
        _gridSessions.SelectionChanged += (_, _) => LoadSelectedSession();
        sessionsCard.Controls.Add(_gridSessions);
        _sessionsPager = CapturedGridPager.Attach(sessionsCard, _gridSessions);
        _sessionsPager.PageChanged += (_, _) => LoadSelectedSession();
        _gridSessions.BringToFront();

        var detailCard = AppTheme.CreateCardPanel(new Padding(12));
        detailCard.Dock = DockStyle.Fill;
        detailCard.Margin = new Padding(6, 0, 0, 0);
        detailCard.RightToLeft = RightToLeft.No;

        _lblDetailTitle = MakeTitle("اختر جلسة أو ابدأ جرداً جديداً");
        detailCard.Controls.Add(_lblDetailTitle);

        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(10f) + AppTheme.InputHeight() + 8,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var searchCap = new Label
        {
            Text = "\u200Fبحث بالاسم أو الرمز أو الباركود أو التشغيلة",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(10f),
            TextAlign = ContentAlignment.TopRight,
            UseCompatibleTextRendering = true,
            RightToLeft = RightToLeft.No
        };
        _txtSearch = new KryptonTextBox { Dock = DockStyle.Top };
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.Height = AppTheme.InputHeight();
        _txtSearch.TextChanged += (_, _) => RenderLines();
        AppTheme.StyleCombo(_cmbCountUnit);
        _cmbCountUnit.RightToLeft = RightToLeft.No;
        _cmbCountUnit.Items.AddRange([PackagingUnitNames.Base, PackagingUnitNames.Pack, PackagingUnitNames.Carton]);
        _cmbCountUnit.SelectedIndex = 0;
        _cmbCountUnit.SelectedIndexChanged += (_, _) =>
        {
            SyncDisplayUnitFromCombo();
            RenderLines();
        };
        var unitHost = new Panel
        {
            Dock = DockStyle.Right,
            Width = 150,
            BackColor = Color.White,
            Padding = new Padding(8, AppTheme.CaptionHeight(10f), 0, 0)
        };
        _cmbCountUnit.Dock = DockStyle.Top;
        unitHost.Controls.Add(_cmbCountUnit);
        searchHost.Controls.Add(unitHost);
        searchHost.Controls.Add(_txtSearch);
        searchHost.Controls.Add(searchCap);
        detailCard.Controls.Add(searchHost);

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
        detailCard.Controls.Add(_gridLines);
        _linesPager = new GridPagerBar();
        _linesPager.PageChanged += (_, _) =>
        {
            CopyNotesFromGrid();
            RenderLines();
        };
        detailCard.Controls.Add(_linesPager);

        _emptyHint = new Label
        {
            Text = "\u200Fاختر جلسة من القائمة أو اضغط «بدء جرد جديد»",
            Font = AppTheme.FontHeading(14f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            UseCompatibleTextRendering = true,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White,
            Visible = true
        };
        detailCard.Controls.Add(_emptyHint);
        _emptyHint.BringToFront();

        split.Controls.Add(sessionsCard, 0, 0);
        split.Controls.Add(detailCard, 1, 0);

        Controls.Add(split);
        Controls.Add(top);
        GridPageScrollHost.Wrap(this, null, _gridSessions, _gridLines);
    }

    public void RefreshData()
    {
        var keepId = _active?.Id;
        _sessions = _services.InventoryCounts.ListSessions().ToList();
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

        AppTheme.FitArabicGridColumns(_gridSessions, maxColWidth: 180);
        _sessionsPager.Capture();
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

    private void LoadSelectedSession()
    {
        if (_gridSessions.SelectedRows.Count == 0)
        {
            _active = null;
            _lines = [];
            _lblDetailTitle.Text = "\u200Fاختر جلسة أو ابدأ جرداً جديداً";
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
            _lblDetailTitle.Text = "\u200Fجلسة غير موجودة";
            ShowEmpty(true);
        }
        else
        {
            var varHint = _active.VarianceLineCount > 0 ? $" — فروق: {_active.VarianceLineCount}" : "";
            var sessionTitle = string.IsNullOrWhiteSpace(_active.SessionNumber)
                ? _active.Name
                : $"{_active.SessionNumber} · {_active.Name}";
            _lblDetailTitle.Text =
                $"\u200F{sessionTitle} — {InventoryCountRules.DescribeStatus(_active.Status)}{varHint}";
            ShowEmpty(false);
            RenderLines();
        }

        UpdateActionState();
    }

    private void ShowEmpty(bool empty)
    {
        _emptyHint.Visible = empty;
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
            ShowComposite(_gridLines.Rows[index], l, editable);
        }

        // حد أقصى أقل لاسم الدواء حتى تبقى أعمدة دفتري/فعلي/فرق ظاهرة.
        AppTheme.FitArabicGridColumns(_gridLines, maxColWidth: 200);
        FitCompositeColumn();
        if (_gridLines.Columns["Medicine"] is { } med)
            med.MinimumWidth = Math.Min(med.MinimumWidth, 160);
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
        if (!_isAdmin)
        {
            AppTheme.ShowRtlMessage(this, "بدء الجرد متاح لمدير النظام فقط.", "صلاحيات",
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
        if (_active is null || !_isAdmin)
            return;
        if (_recountRequired)
        {
            _recountRequired = false;
            return;
        }
        CopyNotesFromGrid();
        var variances = _lines.Count(l => l.ObservationAccepted && l.Variance != 0);
        var confirm = AppTheme.ShowRtlMessage(this,
            $"إتمام الجرد سيطبّق {variances} تسوية مخزون (Adjustment) على التشغيلات.\nهل تريد المتابعة؟",
            "تأكيد إتمام الجرد",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes)
            return;

        try
        {
            _services.InventoryCounts.SaveLines(_active.Id, _lines, _services.RequireUserId());
            var done = _services.InventoryCounts.Complete(_active.Id, _services.RequireUserId());
            _ = done;
            AppTheme.ShowRtlMessage(this, "تم إتمام الجرد وتطبيق التسويات.", "الجرد",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshData();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الإتمام", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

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
            ReportExportHelper.PrintTablePreview(BuildBlankCountSheet(), FindForm());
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
            ReportExportHelper.PrintTablePreview(BuildCountVarianceReport(variancesOnly.Value), FindForm());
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
            ReportExportHelper.ExportTableToCsv(BuildCountVarianceReport(variancesOnly.Value), stamp, FindForm());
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
        _btnComplete.Enabled = open && _isAdmin;
        _btnCancel.Enabled = open && _isAdmin;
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
        return InventoryExportTables.BuildCountVarianceReport(_active, _lines, variancesOnly);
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
        Text = text.StartsWith('\u200F') ? text : "\u200F" + text,
        Font = AppTheme.FontBold(11f),
        ForeColor = AppTheme.TextPrimary,
        Dock = DockStyle.Top,
        Height = Math.Max(36, AppTheme.CaptionHeight(11f) + 8),
        TextAlign = ContentAlignment.TopRight,
        UseCompatibleTextRendering = true,
        AutoEllipsis = false,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White,
        Padding = new Padding(0, 4, 0, 4)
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
