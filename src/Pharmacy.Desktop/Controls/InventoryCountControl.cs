using System.Text;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class InventoryCountControl : UserControl, IRefreshableScreen
{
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
    private readonly KryptonComboBox _cmbCountUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private string _displayUnitName = PackagingUnitNames.Base;
    private InventoryCountSession? _active;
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
        top.Height = actionBtnH + 28;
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
        _btnExport.Click += (_, _) => ExportVariancesCsv();

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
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
            Text = "\u200Fبحث بالاسم أو الباركود أو التشغيلة",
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
        _gridLines.Columns.Add("Medicine", "الدواء");
        _gridLines.Columns.Add("Batch", "التشغيلة");
        _gridLines.Columns.Add("Expiry", "الصلاحية");
        _gridLines.Columns.Add("Book", "دفتري");
        _gridLines.Columns.Add("Counted", "فعلي");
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
        detailCard.Controls.Add(_gridLines);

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
    }

    public void RefreshData()
    {
        var keepId = _active?.Id;
        _gridSessions.Rows.Clear();
        foreach (var s in _services.InventoryCounts.ListSessions())
        {
            _gridSessions.Rows.Add(
                s.Id,
                s.Name,
                UtcClock.FormatLocalDateTime(s.CountDateUtc),
                InventoryCountRules.DescribeStatus(s.Status));
        }

        AppTheme.FitArabicGridColumns(_gridSessions, maxColWidth: 180);

        if (keepId is not null)
        {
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
            _lblDetailTitle.Text =
                $"\u200F{_active.Name} — {InventoryCountRules.DescribeStatus(_active.Status)}{varHint}";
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
            filtered = filtered.Where(l =>
                l.MedicineArabicName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(l.MedicineBarcode) && l.MedicineBarcode.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                l.BatchNumber.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var editable = _active is not null && InventoryCountRules.CanEdit(_active);
        _gridLines.Columns["Counted"]!.ReadOnly = !editable;
        _gridLines.Columns["Notes"]!.ReadOnly = !editable;

        SyncDisplayUnitFromCombo();
        _gridLines.Rows.Clear();
        foreach (var l in filtered)
        {
            var factor = FactorFor(l);
            var bookBase = l.DisplayBookQty;
            var bookDisp = factor <= 1 ? bookBase : PackagingUnitRules.FloorPacksFromBase(bookBase, factor);
            object countedDisp = "";
            if (l.CountedQty.HasValue)
                countedDisp = factor <= 1
                    ? l.CountedQty.Value
                    : PackagingUnitRules.FloorPacksFromBase(l.CountedQty.Value, factor);
            _gridLines.Rows.Add(
                l.Id,
                l.MedicineArabicName,
                l.BatchNumber,
                l.ExpiryDate,
                bookDisp,
                countedDisp,
                l.ObservationAccepted ? l.Variance : "",
                l.LineNotes ?? "");
        }

        // حد أقصى أقل لاسم الدواء حتى تبقى أعمدة دفتري/فعلي/فرق ظاهرة.
        AppTheme.FitArabicGridColumns(_gridLines, maxColWidth: 200);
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
        if (line is null)
        {
            e.Cancel = true;
            return;
        }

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
        }
        catch (Exception ex)
        {
            e.Cancel = true;
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر بدء العد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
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

        try
        {
            var result = _services.InventoryCounts.AcceptLineEdit(
                _active.Id, line.Id, DisplayToBase(line, display), line.LineNotes, _services.CurrentUser.Id);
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
                row.Cells["Counted"].Value = "";
                row.Cells["Variance"].Value = "";
                _recountRequired = true;
                AppTheme.ShowRtlMessage(this,
                    "تغيّر المخزون بعد بدء العد. أُلغي الرقم المدخل. أعد العد على الكمية الدفترية الجديدة.",
                    "الجرد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            line.CountedQty = result.CountedQty;
            line.ObservationAccepted = true;
            row.Cells["Variance"].Value = line.Variance;
            _recountRequired = false;
        }
        catch (Exception ex)
        {
            row.Cells["Counted"].Value = "";
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ العد", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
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
            var factor = FactorFor(line);
            row.Cells["Book"].Value = factor <= 1 ? line.BookQty : PackagingUnitRules.FloorPacksFromBase(line.BookQty, factor);
            row.Cells["Counted"].Value = "";
            row.Cells["Variance"].Value = "";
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

    private void ExportVariancesCsv()
    {
        if (_active is null)
            return;
        CopyNotesFromGrid();
        var rows = _lines.Where(l => l.ObservationAccepted && l.Variance != 0).ToList();
        using var dlg = new SaveFileDialog
        {
            Filter = "CSV|*.csv",
            FileName = $"جرد-فروق-{DateTime.Today:yyyyMMdd}.csv"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return;

        var sb = new StringBuilder();
        sb.AppendLine("Medicine,Barcode,Batch,Expiry,BookQty,CountedQty,Variance,Notes");
        foreach (var l in rows)
        {
            sb.AppendLine(string.Join(",",
                Csv(l.MedicineArabicName),
                Csv(l.MedicineBarcode ?? ""),
                Csv(l.BatchNumber),
                Csv(l.ExpiryDate),
                l.DisplayBookQty,
                l.CountedQty ?? l.DisplayBookQty,
                l.Variance,
                Csv(l.LineNotes ?? "")));
        }

        File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
        AppTheme.ShowRtlMessage(this, "تم تصدير ملف الفروق.", "تصدير", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void UpdateActionState()
    {
        var open = _active is not null && InventoryCountRules.CanEdit(_active);
        _btnSave.Enabled = open;
        _btnComplete.Enabled = open && _isAdmin;
        _btnCancel.Enabled = open && _isAdmin;
        _btnExport.Enabled = _active is not null;
    }

    private static string Csv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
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
