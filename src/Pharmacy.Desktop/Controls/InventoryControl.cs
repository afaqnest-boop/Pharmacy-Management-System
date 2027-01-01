using System.Globalization;
using Pharmacy.Core.Security;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class InventoryControl : UserControl, IRefreshableScreen
{
    private const int ActionRowHeight = 52;

    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonComboBox _cmbFilter;
    private readonly KryptonDataGridView _gridMedicines;
    private readonly KryptonDataGridView _gridBatches;
    private readonly Font _cellTitleFont = AppTheme.FontBold(10.5f);
    private readonly Font _cellSubFont = AppTheme.FontRegular(9f);
    private readonly Label _lblSelected;
    private readonly Label _lblFacts;
    private readonly KryptonButton _btnPrint;
    private readonly KryptonButton _btnExport;
    private readonly KryptonButton _btnEdit;
    private readonly KryptonButton _btnQty;
    private readonly KryptonButton _btnBatch;
    private readonly KryptonButton _btnDelete;
    private readonly KryptonButton _btnWriteOff;
    private readonly KryptonButton _btnWriteOffLog;
    private List<Medicine> _allMedicines = [];
    private List<Medicine> _filteredMedicines = [];
    private CapturedGridPager _medicinePager = null!;
    private CapturedGridPager _batchPager = null!;
    private string _lastFilterKey = "";

    public InventoryControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        var canEdit = OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.InventoryWrite);
        var canAdjust = OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.StockAdjust);
        var inputH = AppTheme.InputHeight();

        _txtSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppShortcuts.MarkSearch(_txtSearch);
        AppTheme.StyleTextBox(_txtSearch, 10.5f);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.CueHint.CueHintText = "ابحث بالاسم أو الرمز أو الباركود";
        _txtSearch.CueHint.Font = _cellSubFont;
        _txtSearch.CueHint.Color1 = AppTheme.TextMuted;
        _txtSearch.TextChanged += (_, _) => ApplyFilter();

        _cmbFilter = new KryptonComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbFilter.Items.AddRange(["جميع الأدوية", "نواقص المخزون", $"قريبة الانتهاء ({services.CurrentSettings.ExpiryAlertDays} يوم)", "منتهية الصلاحية"]);
        AppTheme.StyleCombo(_cmbFilter);
        _cmbFilter.RightToLeft = RightToLeft.Yes;
        _cmbFilter.SelectedIndex = 0;
        _cmbFilter.SelectedIndexChanged += (_, _) => ApplyFilter();

        // One filled button per screen: the main action. Everything else is an outline.
        var btnAdd = new KryptonButton { Text = "+ دواء جديد" };
        AppTheme.StylePrimaryButton(btnAdd);
        FitLabel(btnAdd);
        btnAdd.Click += (_, _) => OpenMedicineDialog(null);
        _btnPrint = OutlineButton("طباعة", PrintCurrentInventory).AsPrint();
        _btnExport = OutlineButton("\u202Bتصدير CSV\u202C", ExportCurrentInventory);
        _btnEdit = OutlineButton("تعديل البيانات", EditSelectedMedicine);
        _btnQty = OutlineButton("تعديل الكمية", () => OpenQuantityDialog());
        _btnBatch = OutlineButton("\u200F+ تشغيلة", OpenBatchAdjustmentDialog);
        _btnWriteOff = OutlineButton("إتلاف", OpenWriteOffDialog);
        _btnWriteOffLog = OutlineButton("سجل الإتلاف", OpenWriteOffLog);
        // Navy frame sets the destructive action apart from the plain edits.
        _btnDelete = OutlineButton("حذف الدواء", DeleteSelectedMedicine, emphasize: true);

        // Added from left to right. A mirrored (RTL) table makes Krypton clip the last letter of its buttons.
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, BackColor = Color.White, RightToLeft = RightToLeft.No };
        toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        void AddTool(Control control, ColumnStyle style)
        {
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(toolbar.ColumnCount == 0 ? 0 : 8, 0, 0, 0);
            toolbar.ColumnStyles.Add(style);
            toolbar.Controls.Add(control, toolbar.ColumnCount++, 0);
        }
        toolbar.ColumnCount = 0;
        if (canEdit)
            AddTool(btnAdd, new ColumnStyle(SizeType.Absolute, ButtonWidth(btnAdd)));
        AddTool(_btnExport, new ColumnStyle(SizeType.Absolute, ButtonWidth(_btnExport) + 8));
        AddTool(_btnPrint, new ColumnStyle(SizeType.Absolute, ButtonWidth(_btnPrint) + 8));
        AddTool(_cmbFilter, new ColumnStyle(SizeType.Absolute, 208));
        AddTool(_txtSearch, new ColumnStyle(SizeType.Percent, 100f));

        var topCard = AppTheme.CreateCardPanel(new Padding(14, 12, 14, 12));
        topCard.Dock = DockStyle.Top;
        topCard.RightToLeft = RightToLeft.No;
        topCard.Height = inputH + 26;
        topCard.Controls.Add(toolbar);

        _gridMedicines = CreateTwoLineGrid();
        foreach (var (name, header) in new[]
                 {
                     ("Id", "Id"), ("Code", "الرمز"), ("Barcode", "الباركود"), ("ArabicName", "الاسم التجاري"),
                     ("ScientificName", "الاسم العلمي"), ("Strength", "التركيز"), ("Unit", "الشكل"), ("Category", "التصنيف"),
                     ("PurchasePrice", "سعر الشراء"), ("SalePrice", "سعر البيع"), ("Stock", "الرصيد"), ("Reorder", "حد الطلب"),
                     ("NearestExpiry", "أقرب صلاحية"), ("Status", "الحالة")
                 })
            _gridMedicines.Columns.Add(name, header);
        // Related values share a cell (second line), so stock and status are always on screen.
        ShowOnly(_gridMedicines, ("ArabicName", 34, 135), ("Category", 16, 110), ("SalePrice", 17, 108), ("Stock", 18, 100), ("Status", 19, 118));
        _gridMedicines.CellPainting += PaintMedicineCell;
        _gridMedicines.SelectionChanged += (_, _) =>
        {
            UpdateActionButtons();
            LoadBatchesForSelected();
        };
        if (canAdjust)
        {
            _gridMedicines.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                if (_gridMedicines.Columns[e.ColumnIndex].Name == "Stock" || !canEdit)
                    OpenQuantityDialog();
                else
                    EditSelectedMedicine();
            };
        }
        GridCopyHelper.Attach(_gridMedicines, openOnDoubleClick: !canAdjust,
            "Code", "Barcode", "ScientificName", "Strength", "Unit", "Category", "PurchasePrice", "Reorder", "NearestExpiry");

        var medCard = AppTheme.CreateCardPanel(new Padding(12));
        medCard.Dock = DockStyle.Fill;
        medCard.Margin = Padding.Empty;
        medCard.RightToLeft = RightToLeft.No;
        medCard.Controls.Add(_gridMedicines);
        _medicinePager = CapturedGridPager.Attach(medCard, _gridMedicines);
        _medicinePager.PageChanged += (_, _) =>
        {
            ReselectMedicine();
            LoadBatchesForSelected();
        };

        _lblSelected = PanelLabel(AppTheme.FontBold(12.5f), AppTheme.TextPrimary);
        _lblFacts = PanelLabel(AppTheme.FontRegular(10f), AppTheme.TextMuted);

        _gridBatches = CreateTwoLineGrid();
        foreach (var (name, header) in new[]
                 {
                     ("Id", "Id"), ("BatchNumber", "التشغيلة"), ("ExpiryDate", "تاريخ الانتهاء"),
                     ("Quantity", "الكمية"), ("UnitCost", "تكلفة الوحدة"), ("DaysLeft", "الصلاحية")
                 })
            _gridBatches.Columns.Add(name, header);
        ShowOnly(_gridBatches, ("BatchNumber", 38, 90), ("Quantity", 29, 75), ("DaysLeft", 33, 80));
        _gridBatches.CellPainting += PaintBatchCell;
        if (canAdjust)
            _gridBatches.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                OpenQuantityDialog(_gridBatches.Rows[e.RowIndex].Cells["Id"].Value?.ToString());
            };
        GridCopyHelper.Attach(_gridBatches, openOnDoubleClick: !canAdjust, "ExpiryDate", "UnitCost");

        var batchHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White, RightToLeft = RightToLeft.No };
        batchHost.Controls.Add(_gridBatches);
        _batchPager = CapturedGridPager.Attach(batchHost, _gridBatches);

        var details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Color.White, RightToLeft = RightToLeft.No };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, _lblSelected.Font.Height * 2 + 6));
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, _lblFacts.Font.Height * 4 + 10));
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, canAdjust ? (canEdit ? 3 : 2) * ActionRowHeight : 0));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        details.Controls.Add(_lblSelected, 0, 0);
        details.Controls.Add(_lblFacts, 0, 1);
        if (canAdjust)
            details.Controls.Add(BuildSelectedActions(canEdit), 0, 2);
        details.Controls.Add(batchHost, 0, 3);

        var detailCard = AppTheme.CreateCardPanel(new Padding(12));
        detailCard.Dock = DockStyle.Fill;
        detailCard.Margin = new Padding(12, 0, 0, 0);
        detailCard.RightToLeft = RightToLeft.No;
        detailCard.Controls.Add(details);

        // List on the right, the selected medicine on the left, both visible without scrolling down.
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = AppTheme.CanvasBg, RightToLeft = RightToLeft.Yes };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        split.Controls.Add(medCard, 0, 0);
        split.Controls.Add(detailCard, 1, 0);
        split.SizeChanged += (_, _) =>
        {
            split.ColumnStyles[1].Width = Math.Clamp(split.Width * 32 / 100, 316, 460);
            // On a narrow window the category gives its place to the stock and status.
            _gridMedicines.Columns["Category"]!.Visible = split.Width >= 1200;
        };

        Controls.Add(split);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(topCard);
        GridPageScrollHost.Wrap(this, null, _gridMedicines, _gridBatches);
    }

    private TableLayoutPanel BuildSelectedActions(bool canEdit)
    {
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = canEdit ? 3 : 2, BackColor = Color.White, RightToLeft = RightToLeft.No };
        KryptonButton[] buttons = canEdit
            ? [_btnQty, _btnEdit, _btnWriteOff, _btnBatch, _btnDelete, _btnWriteOffLog]
            : [_btnBatch, _btnQty, _btnWriteOffLog, _btnWriteOff];
        for (var i = 0; i < 2; i++)
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        for (var i = 0; i < actions.RowCount; i++)
        {
            actions.RowStyles.Add(new RowStyle(SizeType.Absolute, ActionRowHeight));
        }
        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i].Enabled = buttons[i] == _btnWriteOffLog;
            buttons[i].Dock = DockStyle.Fill;
            buttons[i].Margin = new Padding(3);
            actions.Controls.Add(buttons[i], i % 2, i / 2);
        }
        return actions;
    }

    public void RefreshData()
    {
        _allMedicines = _services.Medicines.Search(activeOnly: false);
        ApplyFilter();
    }

    private const int ShortFilter = 1;
    private const int NearExpiryFilter = 2;

    private static bool IsShort(Medicine medicine) => medicine.TotalQuantity <= medicine.ReorderLevel;

    /// <summary>The same medicines the two filters list, so a number elsewhere always equals the list it opens.</summary>
    public static (int Short, int Out, int NearExpiry) CountAlerts(AppServices services)
    {
        var medicines = services.Medicines.Search(activeOnly: false);
        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var cutoff = DateTime.Today.AddDays(services.CurrentSettings.ExpiryAlertDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (medicines.Count(IsShort), medicines.Count(m => IsShort(m) && m.TotalQuantity <= 0), medicines.Count(m => NearExpiryDate(services, m, today, cutoff) is not null));
    }

    public void ShowShortages() => ShowFilter(ShortFilter);

    public void ShowNearExpiry() => ShowFilter(NearExpiryFilter);

    private void ShowFilter(int filter)
    {
        _txtSearch.Text = "";
        _cmbFilter.SelectedIndex = filter;
    }

    public (int Filter, int Count) ListForTests => (_cmbFilter.SelectedIndex, _filteredMedicines.Count);

    /// <summary>Selects one medicine, and one of its batches when given, clearing a filter that would hide it.</summary>
    public bool ShowMedicine(string medicineId, string? batchId = null)
    {
        _cmbFilter.SelectedIndex = 0;
        _txtSearch.Text = "";
        var index = _filteredMedicines.FindIndex(m => m.Id == medicineId);
        if (index < 0)
        {
            RefreshData();
            index = _filteredMedicines.FindIndex(m => m.Id == medicineId);
        }
        if (index < 0)
            return false;

        _medicinePager.GoToIndex(index);
        ReselectMedicine(medicineId);
        UpdateActionButtons();
        LoadBatchesForSelected();
        if (batchId is null)
            return AttentionFlash.Row(_gridMedicines, _medicinePager, index);
        var batches = _services.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true);
        var batch = batches.FindIndex(b => b.Id == batchId);
        if (batch < 0)
            return false;
        return AttentionFlash.Row(_gridBatches, _batchPager, batch);
    }

    public string? SelectedMedicineIdForTests => GetSelectedMedicine()?.Id;
    public string? SelectedBatchIdForTests =>
        _gridBatches.SelectedRows.Count == 0 ? null : _gridBatches.SelectedRows[0].Cells["Id"].Value?.ToString();

    public bool HasPrintAndExportButtonsForTests() =>
        Flatten(this).Contains(_btnPrint) && Flatten(this).Contains(_btnExport);

    public ReportTable BuildInventoryExportTableForTests() => BuildInventoryExportTable();

    public void SearchForTests(string query) => _txtSearch.Text = query;

    private void PrintCurrentInventory()
    {
        try
        {
            ReportExportHelper.PrintTablePreview(BuildInventoryExportTable(), _services.PrintContext, FindForm());
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportCurrentInventory()
    {
        try
        {
            var table = BuildInventoryExportTable();
            if (ReportExportHelper.ExportTableToCsv(table, "المخزون", FindForm()))
                _services.LogExport("المخزون", table.Rows.Count);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر التصدير", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private ReportTable BuildInventoryExportTable()
    {
        var filterLabel = _cmbFilter.SelectedItem?.ToString() ?? "جميع الأدوية";
        var search = _txtSearch.Text.Trim();
        if (!string.IsNullOrWhiteSpace(search))
            filterLabel += $" — بحث: {search}";
        return InventoryExportTables.BuildInventoryList(_services, _filteredMedicines, filterLabel);
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private void ApplyFilter()
    {
        var selectedId = GetSelectedMedicine()?.Id;
        var q = _txtSearch.Text.Trim();
        var cur = _services.CurrentSettings.CurrencySymbol;
        var today = DateTime.Today;
        var cutoff90 = today.AddDays(_services.CurrentSettings.ExpiryAlertDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var todayStr = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        IEnumerable<Medicine> filtered = _allMedicines;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var normalizedQuery = HumanIdRules.NormalizeSearchQuery(q);
            filtered = filtered.Where(m =>
                HumanIdRules.MatchesCode(m.Code, q, HumanIdRules.MedicinePrefix) ||
                m.ArabicName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(m.ScientificName) && m.ScientificName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(m.Barcode) && (m.Barcode.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Barcode.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))) ||
                (!string.IsNullOrWhiteSpace(m.Category) && m.Category.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        var nearExpiryOnly = _cmbFilter.SelectedIndex == NearExpiryFilter;
        filtered = _cmbFilter.SelectedIndex switch
        {
            ShortFilter => filtered.Where(IsShort),
            NearExpiryFilter => filtered.Where(m => NearExpiryDate(_services, m, todayStr, cutoff90) is not null),
            3 => filtered.Where(m => !string.IsNullOrEmpty(m.NearestExpiryDate) && string.CompareOrdinal(m.NearestExpiryDate, todayStr) < 0),
            _ => filtered
        };

        var filterKey = q + "|" + _cmbFilter.SelectedIndex;
        var resetPage = !string.Equals(filterKey, _lastFilterKey, StringComparison.Ordinal);
        _lastFilterKey = filterKey;
        _filteredMedicines = filtered.ToList();

        _gridMedicines.Rows.Clear();
        foreach (var m in _filteredMedicines)
        {
            // This list is about the batch that is about to expire, even when an older one already has.
            var expiry = nearExpiryOnly ? NearExpiryDate(_services, m, todayStr, cutoff90) : m.NearestExpiryDate;
            var status = m.TotalQuantity <= 0
                ? "نفد المخزون"
                : m.TotalQuantity <= m.ReorderLevel
                    ? "نقص مخزون"
                    : (!string.IsNullOrEmpty(expiry) && string.CompareOrdinal(expiry, todayStr) < 0)
                        ? "تشغيلة منتهية"
                        : (!string.IsNullOrEmpty(expiry) && string.CompareOrdinal(expiry, cutoff90) <= 0)
                            ? "قريب الانتهاء"
                            : "متوفر";

            var packHint = PackHint(m.Id, m.TotalQuantity);
            var idx = _gridMedicines.Rows.Add(
                m.Id,
                string.IsNullOrWhiteSpace(m.Code) ? "-" : m.Code,
                m.Barcode ?? "-",
                m.ArabicName,
                m.ScientificName ?? "-",
                m.Strength ?? "-",
                m.Unit,
                m.Category ?? "-",
                Money.Format(m.DefaultPurchasePriceMinor, cur),
                Money.Format(m.SalePriceMinor, cur),
                string.IsNullOrEmpty(packHint) ? m.TotalQuantity.ToString() : $"{m.TotalQuantity} حبة ({packHint})",
                m.ReorderLevel,
                expiry ?? "-",
                status);

            if (status is "نفد المخزون" or "تشغيلة منتهية")
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Danger;
            else if (status is "نقص مخزون" or "قريب الانتهاء")
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Warning;
            else
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Success;

            _ = idx;
        }

        _medicinePager.Capture(resetPage);
        if (selectedId is not null)
        {
            var index = _filteredMedicines.FindIndex(m => m.Id == selectedId);
            if (index >= 0)
                _medicinePager.GoToIndex(index);
        }
        ReselectMedicine(selectedId);

        UpdateActionButtons();
        LoadBatchesForSelected();
    }

    /// <summary>Earliest batch in stock that has not expired yet but will by <paramref name="cutoff"/>; null when there is none.</summary>
    private static string? NearExpiryDate(AppServices services, Medicine medicine, string today, string cutoff)
    {
        var nearest = medicine.NearestExpiryDate;
        if (string.IsNullOrEmpty(nearest) || string.CompareOrdinal(nearest, cutoff) > 0)
            return null;
        if (string.CompareOrdinal(nearest, today) >= 0)
            return nearest;
        // The earliest batch has expired; a later one may still be close to it.
        return services.Medicines.GetBatchesForMedicine(medicine.Id)
            .Where(b => b.QuantityRemaining > 0 && string.CompareOrdinal(b.ExpiryDate, today) >= 0 && string.CompareOrdinal(b.ExpiryDate, cutoff) <= 0)
            .Min(b => b.ExpiryDate);
    }

    private void ReselectMedicine(string? selectedId = null)
    {
        selectedId ??= GetSelectedMedicine()?.Id;
        foreach (DataGridViewRow row in _gridMedicines.Rows)
        {
            if (row.Cells["Id"].Value?.ToString() == selectedId)
            {
                row.Selected = true;
                _gridMedicines.CurrentCell = row.Cells["ArabicName"];
                return;
            }
        }
        // Nothing to restore: start on the first row, so the details panel is never empty beside a full list.
        if (_gridMedicines.Rows.Count > 0)
            _gridMedicines.CurrentCell = _gridMedicines.Rows[0].Cells["ArabicName"];
    }

    private void UpdateActionButtons()
    {
        var has = GetSelectedMedicine() is not null;
        _btnEdit.Enabled = has;
        _btnQty.Enabled = has;
        _btnBatch.Enabled = has;
        _btnDelete.Enabled = has;
        _btnWriteOff.Enabled = has;
    }

    private Medicine? GetSelectedMedicine()
    {
        if (_gridMedicines.SelectedRows.Count == 0) return null;
        var id = _gridMedicines.SelectedRows[0].Cells["Id"].Value?.ToString();
        return _allMedicines.FirstOrDefault(m => m.Id == id);
    }

    private string PackHint(string medicineId, int baseQty)
    {
        var units = _services.MedicineUnits.ListForMedicine(medicineId)
            .Where(u => u.FactorToBase > 1)
            .OrderByDescending(u => u.FactorToBase)
            .ToList();
        if (units.Count == 0)
            return "";
        var best = units[0];
        return PackagingUnitRules.FormatAsPacks(baseQty, best.FactorToBase, best.UnitNameAr);
    }

    private void LoadBatchesForSelected()
    {
        _gridBatches.Rows.Clear();
        var med = GetSelectedMedicine();
        if (med is null)
        {
            _lblSelected.Text = RtlLine(_filteredMedicines.Count == 0 ? "لا توجد أدوية مطابقة" : "اختر دواءً من القائمة");
            _lblFacts.Text = "";
            _batchPager.Capture(resetPage: true);
            ShowBatchPager();
            return;
        }

        _lblSelected.Text = RtlLine(med.ArabicName);
        _lblFacts.Text = string.Join("\n",
            RtlLine($"الرمز: {Ltr(med.Code)}"),
            RtlLine($"الباركود: {(string.IsNullOrWhiteSpace(med.Barcode) ? "—" : Ltr(med.Barcode))}"),
            RtlLine($"التصنيف: {Join(string.IsNullOrWhiteSpace(med.Category) ? "—" : med.Category, med.Unit)}"),
            RtlLine($"المتاح: {med.TotalQuantity} حبة  ·  حد الطلب: {med.ReorderLevel}"));
        var cur = _services.CurrentSettings.CurrencySymbol;
        var batches = _services.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);

        foreach (var b in batches)
        {
            var status = "سارية";
            if (DateTime.TryParseExact(b.ExpiryDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exp))
            {
                var days = (exp - DateTime.Today).Days;
                status = days < 0 ? $"منتهية منذ {-days} يوم"
                    : days <= _services.CurrentSettings.ExpiryAlertDays ? $"تنتهي خلال {days} يوم"
                    : $"سارية ({days} يوم)";
            }

            var idx = _gridBatches.Rows.Add(
                b.Id,
                b.BatchNumber,
                b.ExpiryDate,
                b.QuantityRemaining,
                Money.Format(b.UnitCostMinor, cur),
                status);

            if (status.StartsWith("منتهية"))
                _gridBatches.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Danger;
            else if (status.StartsWith("تنتهي"))
                _gridBatches.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Warning;
        }

        _batchPager.Capture(resetPage: true);
        ShowBatchPager();
    }

    /// <summary>Most medicines have a few batches, so the page buttons appear only when there is a second page.</summary>
    private void ShowBatchPager() => _batchPager.Bar.Visible = _batchPager.TotalCount > _batchPager.Bar.PageSize;

    private void EditSelectedMedicine()
    {
        var med = GetSelectedMedicine();
        if (med is null) return;
        OpenMedicineDialog(med);
    }

    private void OpenMedicineDialog(Medicine? existing)
    {
        using var dlg = new MedicineEditorForm(_services, existing);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    private void OpenQuantityDialog(string? batchId = null)
    {
        var med = GetSelectedMedicine();
        if (med is null)
        {
            AppTheme.ShowRtlMessage(this, "يرجى اختيار دواء أولاً.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new MedicineQuantityForm(_services, med, batchId);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    private void OpenBatchAdjustmentDialog()
    {
        var med = GetSelectedMedicine();
        if (med is null)
        {
            AppTheme.ShowRtlMessage(this, "يرجى اختيار دواء أولاً.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new BatchAdjustmentDialog(_services, med);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    /// <summary>Opens on the selected batch; the window can switch to another batch of the same medicine.</summary>
    private void OpenWriteOffDialog()
    {
        var med = GetSelectedMedicine();
        if (med is null) return;

        var batchId = _gridBatches.SelectedRows.Count == 0 ? null : _gridBatches.SelectedRows[0].Cells["Id"].Value?.ToString();
        using var dlg = new StockWriteOffForm(_services, med, batchId);
        if (!dlg.HasBatches)
        {
            AppTheme.ShowRtlMessage(this, "لا توجد كمية متبقية من هذا الدواء لإتلافها.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    private void OpenWriteOffLog()
    {
        using var dlg = new StockWriteOffLogForm(_services);
        dlg.ShowDialog(FindForm());
    }

    private void DeleteSelectedMedicine()
    {
        var med = GetSelectedMedicine();
        if (med is null) return;

        var res = AppTheme.ShowRtlMessage(this,
            $"هل أنت متأكد من حذف الدواء «{med.ArabicName}»؟\nسيتم إخفاؤه من نقطة البيع مع الحفاظ على سجل الفواتير السابقة.",
            "تأكيد الحذف", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

        if (res != DialogResult.Yes) return;

        _services.Medicines.SoftDelete(med.Id, _services.RequireUserId());
        _services.SyncCoordinator.NotifyLocalChange();
        RefreshData();
    }

    private void PaintMedicineCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0)
            return;
        var row = _gridMedicines.Rows[e.RowIndex];
        string Cell(string name) => Convert.ToString(row.Cells[name].Value) is { Length: > 0 } text ? text : "-";
        var value = Convert.ToString(e.Value) ?? "";
        switch (_gridMedicines.Columns[e.ColumnIndex].Name)
        {
            case "ArabicName":
                PaintTwoLines(e, value, Join(Ltr(Cell("Code")), Cell("ScientificName") == "-" ? "" : Ltr(Cell("ScientificName"))));
                break;
            case "Category":
                PaintTwoLines(e, value, Join(Cell("Unit"), Cell("Strength") == "-" ? "" : Cell("Strength")));
                break;
            case "SalePrice":
                PaintTwoLines(e, value, $"شراء {Cell("PurchasePrice")}");
                break;
            case "Stock":
                var split = value.IndexOf(" (", StringComparison.Ordinal);
                PaintTwoLines(e, split < 0 ? value : value[..split], split < 0 ? "حبة" : value[(split + 2)..].TrimEnd(')'));
                break;
            case "Status":
                PaintTwoLines(e, value, Cell("NearestExpiry") == "-" ? "بلا صلاحية" : $"حتى {Ltr(Cell("NearestExpiry"))}");
                break;
        }
    }

    private void PaintBatchCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0)
            return;
        var row = _gridBatches.Rows[e.RowIndex];
        var value = Convert.ToString(e.Value) ?? "";
        switch (_gridBatches.Columns[e.ColumnIndex].Name)
        {
            case "BatchNumber":
                PaintTwoLines(e, Ltr(value), Ltr(row.Cells["ExpiryDate"].Value));
                break;
            case "Quantity":
                PaintTwoLines(e, value, Convert.ToString(row.Cells["UnitCost"].Value) ?? "");
                break;
            case "DaysLeft":
                var space = value.IndexOf(' ');
                PaintTwoLines(e, space < 0 ? value : value[..space], space < 0 ? "" : value[(space + 1)..].Trim('(', ')'));
                break;
        }
    }

    private void PaintTwoLines(DataGridViewCellPaintingEventArgs e, string title, string subtitle)
    {
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        const TextFormatFlags flags = TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        var area = Rectangle.Inflate(e.CellBounds, -6, 0);
        var top = area.Top + (area.Height - _cellTitleFont.Height - _cellSubFont.Height) / 2;
        var grid = (DataGridView)_gridMedicines;
        var color = e.CellStyle is { } style && !style.ForeColor.IsEmpty && style.ForeColor != grid.DefaultCellStyle.ForeColor
            ? style.ForeColor
            : AppTheme.TextPrimary;
        TextRenderer.DrawText(e.Graphics!, title, _cellTitleFont, new Rectangle(area.X, top, area.Width, _cellTitleFont.Height), color, flags);
        TextRenderer.DrawText(e.Graphics!, subtitle, _cellSubFont, new Rectangle(area.X, top + _cellTitleFont.Height, area.Width, _cellSubFont.Height), AppTheme.TextMuted, flags);
        e.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _cellTitleFont.Dispose();
            _cellSubFont.Dispose();
        }
    }

    private static string Join(string first, string second) => second.Length == 0 ? first : $"{first}  ·  {second}";
    private static string Ltr(object? value) => $"\u202A{value}\u202C";
    private static string RtlLine(string text) => $"\u202B{text}\u202C";

    private static Label PanelLabel(Font font, Color color) => new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        Font = font,
        ForeColor = color,
        BackColor = Color.White,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.TopRight,
        RightToLeft = RightToLeft.No
    };

    private static KryptonButton OutlineButton(string text, Action click, bool emphasize = false)
    {
        var button = new KryptonButton { Text = text };
        AppTheme.StyleToolbarButton(button, emphasize);
        FitLabel(button);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Lets the layout set the width and gives the label nearly all of it.</summary>
    private static void FitLabel(KryptonButton button)
    {
        void Apply()
        {
            button.MinimumSize = Size.Empty;
            foreach (var content in new[] { button.StateCommon.Content, button.StateNormal.Content, button.StateTracking.Content, button.StatePressed.Content, button.StateDisabled.Content, button.OverrideDefault.Content })
            {
                content.Padding = new Padding(2);
                content.ShortText.TextH = PaletteRelativeAlign.Center;
                content.ShortText.Trim = PaletteTextTrim.EllipsisCharacter;
            }
        }

        Apply();
        button.HandleCreated += (_, _) => Apply();
    }

    private static int ButtonWidth(KryptonButton button) =>
        TextRenderer.MeasureText(button.Text, button.StateCommon.Content.ShortText.Font).Width + 40;

    private KryptonDataGridView CreateTwoLineGrid()
    {
        var grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(grid);
        ApplyGridRtlAlignment(grid);
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.ColumnHeadersHeight = 46;
        grid.RowTemplate.Height = _cellTitleFont.Height + _cellSubFont.Height + 4;
        return grid;
    }

    /// <summary>Shows these columns with their share of the width and least width, and hides the rest.</summary>
    private static void ShowOnly(DataGridView grid, params (string Name, int Weight, int MinWidth)[] shown)
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            column.Visible = false;
        }
        foreach (var (name, weight, minWidth) in shown)
        {
            var column = grid.Columns[name]!;
            column.Visible = true;
            column.FillWeight = weight;
            column.MinimumWidth = minWidth;
        }
    }

    private static void ApplyGridRtlAlignment(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0)
                e.CellStyle!.Alignment = DataGridViewContentAlignment.MiddleLeft;
        };
    }

    private sealed class BatchAdjustmentDialog : KryptonForm
    {
        private readonly AppServices _services;
        private readonly Medicine _medicine;
        private readonly Panel _body = new();
        private readonly Panel _footer = new();
        private readonly Label _lblSubtitle = new();
        private readonly Label _lblBatch = new();
        private readonly Label _lblExpiry = new();
        private readonly Label _lblDelta = new();
        private readonly Label _lblCost = new();
        private readonly Label _lblNotes = new();
        private readonly KryptonTextBox _txtBatch = new();
        private readonly WesternDateField _dtExpiry = new();
        private readonly KryptonNumericUpDown _numDelta = new();
        private readonly KryptonNumericUpDown _numCost = new();
        private readonly KryptonTextBox _txtNotes = new();
        private readonly KryptonButton _btnSave = new() { Text = "حفظ التعديل" };
        private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

        public BatchAdjustmentDialog(AppServices services, Medicine medicine)
        {
            _services = services;
            _medicine = medicine;

            Text = "إضافة / تعديل رصيد تشغيلة";
            Size = new Size(520, 640);
            MinimumSize = new Size(500, 600);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AppTheme.ConfigureRtlForm(this);
            RightToLeftLayout = false;
            AppTheme.ApplyFormHeader(this, lightChrome: true);

            _body.Dock = DockStyle.Fill;
            _body.BackColor = Color.White;
            _body.Padding = new Padding(28, 16, 28, 12);
            _body.RightToLeft = RightToLeft.No;
            _body.AutoScroll = true;

            StyleFieldLabel(_lblSubtitle, $"\u200Fالدواء: {HumanIdRules.FormatNameWithCode(medicine.ArabicName, medicine.Code)}", muted: true);
            StyleFieldLabel(_lblBatch, "\u200Fرقم التشغيلة");
            StyleFieldLabel(_lblExpiry, "\u200Fتاريخ الانتهاء");
            StyleFieldLabel(_lblDelta, "\u200Fالكمية — موجب للإضافة أو سالب للخصم");
            StyleFieldLabel(_lblCost, "\u200Fتكلفة الوحدة");
            StyleFieldLabel(_lblNotes, "\u200Fملاحظات — اختياري");

            AppTheme.StyleTextBox(_txtBatch);
            AppTheme.StyleTextBox(_txtNotes);
            foreach (var txt in new[] { _txtBatch, _txtNotes })
            {
                txt.RightToLeft = RightToLeft.Yes;
                AppTheme.ProtectInputBorders(txt);
            }
            _txtBatch.Text = $"B-{DateTime.Today:yyyyMM}";

            _dtExpiry.Value = DateTime.Today.AddYears(1);

            _numDelta.Minimum = -100_000;
            _numDelta.Maximum = 100_000;
            _numDelta.Value = 10;
            AppTheme.StyleNumeric(_numDelta);

            _numCost.DecimalPlaces = 2;
            _numCost.Maximum = 1_000_000m;
            _numCost.Value = Money.ToDecimal(medicine.DefaultPurchasePriceMinor);
            AppTheme.StyleNumeric(_numCost);

            foreach (Control c in new Control[]
                     {
                         _lblSubtitle, _lblBatch, _txtBatch, _lblExpiry, _dtExpiry,
                         _lblDelta, _numDelta, _lblCost, _numCost,
                         _lblNotes, _txtNotes
                     })
            {
                _body.Controls.Add(c);
            }
            _body.Resize += (_, _) => LayoutBody();

            const int btnH = 46;
            _footer.Dock = DockStyle.Bottom;
            _footer.Height = btnH + 32;
            _footer.BackColor = Color.White;
            _footer.Padding = new Padding(28, 14, 28, 14);
            _footer.RightToLeft = RightToLeft.No;

            AppTheme.StyleSuccessButton(_btnSave, 10f);
            AppTheme.StyleSecondaryButton(_btnCancel, 10f);
            PolishDialogButton(_btnSave, btnH, 140);
            PolishDialogButton(_btnCancel, btnH, 110);
            _btnSave.Click += (_, _) => SaveBatch();
            _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
            _footer.Controls.Add(_btnCancel);
            _footer.Controls.Add(_btnSave);
            _footer.Resize += (_, _) => LayoutFooter(btnH);

            var host = AppTheme.ClientHost(this);
            host.Controls.Add(_body);
            host.Controls.Add(_footer);
            AcceptButton = _btnSave;
            CancelButton = _btnCancel;

            Shown += (_, _) =>
            {
                AppTheme.ApplyFormHeader(this, lightChrome: true);
                PolishDialogButton(_btnSave, btnH, 140);
                PolishDialogButton(_btnCancel, btnH, 110);
                LayoutBody();
                LayoutFooter(btnH);
            };
        }

        private static void StyleFieldLabel(Label lbl, string text, bool muted = false)
        {
            lbl.Text = text;
            lbl.Font = muted ? AppTheme.FontRegular(10.5f) : AppTheme.FontBold(10.5f);
            lbl.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
            lbl.AutoSize = false;
            lbl.AutoEllipsis = false;
            lbl.RightToLeft = RightToLeft.No;
            lbl.TextAlign = ContentAlignment.MiddleRight;
            lbl.Padding = new Padding(4, 4, 4, 4);
            lbl.BackColor = Color.White;
        }

        private void LayoutBody()
        {
            var pad = _body.Padding;
            var viewW = _body.ClientSize.Width;
            if (_body.VerticalScroll.Visible)
                viewW += SystemInformation.VerticalScrollBarWidth;
            var w = Math.Max(40, viewW - pad.Horizontal);
            var x = pad.Left;
            var y = pad.Top;
            var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
            const int gapLabelField = 8;
            const int gapFields = 14;
            var inputH = Math.Max(AppTheme.InputHeight(), 40);

            foreach (Control c in _body.Controls)
            {
                c.Visible = true;
                c.BringToFront();
            }

            _lblSubtitle.SetBounds(x, y, w, labelH + 4);
            y += labelH + 14;

            void Place(Label label, Control field)
            {
                label.SetBounds(x, y, w, labelH);
                y += labelH + gapLabelField;
                field.SetBounds(x, y, w, inputH);
                y += inputH + gapFields;
            }

            Place(_lblBatch, _txtBatch);
            Place(_lblExpiry, _dtExpiry);
            Place(_lblDelta, _numDelta);
            Place(_lblCost, _numCost);
            Place(_lblNotes, _txtNotes);

            _body.AutoScrollMinSize = new Size(0, y + pad.Bottom);
        }

        private void LayoutFooter(int btnH)
        {
            const int gap = 10;
            _btnSave.Size = new Size(Math.Max(140, _btnSave.Width), btnH);
            _btnCancel.Size = new Size(Math.Max(110, _btnCancel.Width), btnH);
            _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
            _btnCancel.Location = new Point(_btnSave.Left - gap - _btnCancel.Width, _footer.Padding.Top);
        }

        private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
        {
            var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
            var textW = TextRenderer.MeasureText(btn.Text, font).Width;
            var pad = new Padding(20, 8, 20, 8);
            var width = Math.Max(minWidth, textW + pad.Horizontal + 16);
            btn.MinimumSize = new Size(width, height);
            btn.Size = new Size(width, height);
            foreach (var content in new[]
                     {
                         btn.StateCommon.Content,
                         btn.StateNormal.Content,
                         btn.StateTracking.Content,
                         btn.StatePressed.Content,
                         btn.StateDisabled.Content,
                         btn.OverrideDefault.Content,
                         btn.OverrideFocus.Content
                     })
            {
                content.Padding = pad;
                content.ShortText.Trim = PaletteTextTrim.EllipsisCharacter;
                content.ShortText.TextH = PaletteRelativeAlign.Center;
                content.ShortText.TextV = PaletteRelativeAlign.Center;
            }
        }

        private void SaveBatch()
        {
            try
            {
                var qty = (int)_numDelta.Value;
                _services.Medicines.AddOrAdjustBatch(
                    _medicine.Id,
                    _txtBatch.Text.Trim(),
                    _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    qty,
                    Money.FromDecimal(_numCost.Value),
                    StockMovementTypes.Adjustment,
                    _txtNotes.Text.Trim(),
                    _services.RequireUserId());

                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ التشغيلة",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
