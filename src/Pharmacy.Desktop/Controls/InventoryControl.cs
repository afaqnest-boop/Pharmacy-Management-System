using System.Globalization;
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
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonComboBox _cmbFilter;
    private readonly KryptonDataGridView _gridMedicines;
    private readonly KryptonDataGridView _gridBatches;
    private readonly Label _lblBatchesTitle;
    private readonly KryptonButton _btnEdit;
    private readonly KryptonButton _btnQty;
    private readonly KryptonButton _btnBatch;
    private readonly KryptonButton _btnDelete;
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

        var isAdmin = _services.CurrentUser?.Role == UserRoles.Admin;
        const int actionBtnH = 40;
        const int actionGap = 8;

        var topCard = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 12));
        topCard.Dock = DockStyle.Top;
        topCard.RightToLeft = RightToLeft.No;
        topCard.Height = AppTheme.FieldStackHeight() + 28 + SystemInformation.HorizontalScrollBarHeight;

        var topFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.White,
            WrapContents = false,
            AutoScroll = true,
            RightToLeft = RightToLeft.No
        };

        _txtSearch = new KryptonTextBox { Width = 240, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleTextBox(_txtSearch, 10.5f);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.TextChanged += (_, _) => ApplyFilter();

        _cmbFilter = new KryptonComboBox
        {
            Width = 210,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(8, 0, 0, 0)
        };
        _cmbFilter.Items.AddRange(["جميع الأدوية", "نواقص المخزون", $"قريبة الانتهاء ({services.CurrentSettings.ExpiryAlertDays} يوم)", "منتهية الصلاحية"]);
        AppTheme.StyleCombo(_cmbFilter);
        StyleArabicCombo(_cmbFilter);
        _cmbFilter.SelectedIndex = 0;
        _cmbFilter.SelectedIndexChanged += (_, _) => ApplyFilter();

        var btnAdd = new KryptonButton { Text = "+ دواء جديد", Margin = new Padding(actionGap, 0, 0, 0), Visible = isAdmin };
        AppTheme.StylePrimaryButton(btnAdd, 9.5f);
        FitActionButton(btnAdd, actionBtnH, 120);
        btnAdd.Click += (_, _) => OpenMedicineDialog(null);

        _btnEdit = new KryptonButton { Text = "تعديل", Margin = new Padding(actionGap, 0, 0, 0), Visible = isAdmin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnEdit, 9.5f);
        FitActionButton(_btnEdit, actionBtnH, 90);
        _btnEdit.Click += (_, _) => EditSelectedMedicine();

        _btnQty = new KryptonButton { Text = "تعديل الكمية", Margin = new Padding(actionGap, 0, 0, 0), Visible = isAdmin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnQty, 9.5f);
        FitActionButton(_btnQty, actionBtnH, 120);
        _btnQty.Click += (_, _) => OpenQuantityDialog();

        _btnBatch = new KryptonButton { Text = "+ تشغيلة", Margin = new Padding(actionGap, 0, 0, 0), Visible = isAdmin, Enabled = false };
        AppTheme.StyleSuccessButton(_btnBatch, 9.5f);
        FitActionButton(_btnBatch, actionBtnH, 110);
        _btnBatch.Click += (_, _) => OpenBatchAdjustmentDialog();

        _btnDelete = new KryptonButton { Text = "حذف", Margin = new Padding(actionGap, 0, 0, 0), Visible = isAdmin, Enabled = false };
        AppTheme.StyleDangerButton(_btnDelete, 9.5f);
        FitActionButton(_btnDelete, actionBtnH, 80);
        _btnDelete.Click += (_, _) => DeleteSelectedMedicine();

        var btnPrint = new KryptonButton { Text = "طباعة المخزون", Margin = new Padding(actionGap, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(btnPrint, 9.5f);
        FitActionButton(btnPrint, actionBtnH, 130);
        btnPrint.Click += (_, _) => PrintCurrentInventory();

        var btnExport = new KryptonButton { Text = "تصدير CSV", Margin = new Padding(actionGap, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(btnExport, 9.5f);
        FitActionButton(btnExport, actionBtnH, 110);
        btnExport.Click += (_, _) => ExportCurrentInventory();

        // RightToLeft flow: first added appears on the right.
        topFlow.Controls.Add(WrapField("بحث", _txtSearch, 250));
        topFlow.Controls.Add(WrapField("عرض", _cmbFilter, 220));
        AlignButtonToFields(btnPrint, actionBtnH);
        AlignButtonToFields(btnExport, actionBtnH);
        topFlow.Controls.Add(btnPrint);
        topFlow.Controls.Add(btnExport);
        if (isAdmin)
        {
            AlignButtonToFields(btnAdd, actionBtnH);
            AlignButtonToFields(_btnEdit, actionBtnH);
            AlignButtonToFields(_btnQty, actionBtnH);
            AlignButtonToFields(_btnBatch, actionBtnH);
            AlignButtonToFields(_btnDelete, actionBtnH);
            topFlow.Controls.Add(btnAdd);
            topFlow.Controls.Add(_btnEdit);
            topFlow.Controls.Add(_btnQty);
            topFlow.Controls.Add(_btnBatch);
            topFlow.Controls.Add(_btnDelete);
        }
        topCard.Controls.Add(topFlow);

        var spacer = new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg };

        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 52f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 48f));

        var medCard = AppTheme.CreateCardPanel(new Padding(12));
        medCard.Dock = DockStyle.Fill;
        medCard.Margin = new Padding(0, 0, 0, 6);
        medCard.RightToLeft = RightToLeft.No;

        _gridMedicines = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridMedicines);
        ApplyGridRtlAlignment(_gridMedicines);
        _gridMedicines.MultiSelect = false;
        _gridMedicines.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridMedicines.Columns.Add("Id", "Id");
        _gridMedicines.Columns["Id"]!.Visible = false;
        _gridMedicines.Columns.Add("Code", "الرمز");
        _gridMedicines.Columns.Add("Barcode", "الباركود");
        _gridMedicines.Columns.Add("ArabicName", "الاسم التجاري");
        _gridMedicines.Columns.Add("ScientificName", "الاسم العلمي");
        _gridMedicines.Columns.Add("Strength", "التركيز");
        _gridMedicines.Columns.Add("Unit", "الشكل");
        _gridMedicines.Columns.Add("Category", "التصنيف");
        _gridMedicines.Columns.Add("PurchasePrice", "سعر الشراء");
        _gridMedicines.Columns.Add("SalePrice", "سعر البيع");
        _gridMedicines.Columns.Add("Stock", "الرصيد");
        _gridMedicines.Columns.Add("Reorder", "حد الطلب");
        _gridMedicines.Columns.Add("NearestExpiry", "أقرب صلاحية");
        _gridMedicines.Columns.Add("Status", "الحالة");
        foreach (DataGridViewColumn col in _gridMedicines.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }
        _gridMedicines.SelectionChanged += (_, _) =>
        {
            UpdateActionButtons();
            LoadBatchesForSelected();
        };
        if (isAdmin)
        {
            _gridMedicines.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                if (_gridMedicines.Columns[e.ColumnIndex].Name == "Stock")
                    OpenQuantityDialog();
                else
                    EditSelectedMedicine();
            };
        }
        medCard.Controls.Add(_gridMedicines);
        _medicinePager = CapturedGridPager.Attach(medCard, _gridMedicines);
        _medicinePager.PageChanged += (_, _) =>
        {
            ReselectMedicine();
            LoadBatchesForSelected();
        };

        var batchCard = AppTheme.CreateCardPanel(new Padding(12));
        batchCard.Dock = DockStyle.Fill;
        batchCard.Margin = new Padding(0, 6, 0, 0);
        batchCard.RightToLeft = RightToLeft.No;

        _lblBatchesTitle = new Label
        {
            Text = "\u200Fالتشغيلات وتواريخ الصلاحية للدواء المحدد",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = Math.Max(AppTheme.CaptionHeight(10.5f) + 10, 40),
            AutoEllipsis = false,
            TextAlign = ContentAlignment.TopRight,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true,
            BackColor = Color.White,
            Padding = new Padding(4, 6, 4, 4)
        };

        _gridBatches = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridBatches);
        ApplyGridRtlAlignment(_gridBatches);
        _gridBatches.Columns.Add("Id", "Id");
        _gridBatches.Columns["Id"]!.Visible = false;
        _gridBatches.Columns.Add("BatchNumber", "رقم التشغيلة");
        _gridBatches.Columns.Add("ExpiryDate", "تاريخ الانتهاء");
        _gridBatches.Columns.Add("Quantity", "الكمية المتبقية");
        _gridBatches.Columns.Add("UnitCost", "تكلفة الوحدة");
        _gridBatches.Columns.Add("DaysLeft", "حالة الصلاحية");
        foreach (DataGridViewColumn col in _gridBatches.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }
        _gridBatches.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridBatches.MultiSelect = false;
        if (isAdmin)
            _gridBatches.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                OpenQuantityDialog(_gridBatches.Rows[e.RowIndex].Cells["Id"].Value?.ToString());
            };

        batchCard.Controls.Add(_gridBatches);
        _batchPager = CapturedGridPager.Attach(batchCard, _gridBatches);
        batchCard.Controls.Add(_lblBatchesTitle);

        split.Controls.Add(medCard, 0, 0);
        split.Controls.Add(batchCard, 0, 1);

        Controls.Add(split);
        Controls.Add(spacer);
        Controls.Add(topCard);
        GridPageScrollHost.Wrap(this, null, _gridMedicines, _gridBatches);
    }

    public void RefreshData()
    {
        _allMedicines = _services.Medicines.Search(activeOnly: false);
        ApplyFilter();
    }

    public bool HasPrintAndExportButtonsForTests() =>
        Flatten(this).OfType<KryptonButton>().Any(b => b.Text == "طباعة المخزون")
        && Flatten(this).OfType<KryptonButton>().Any(b => b.Text == "تصدير CSV");

    public ReportTable BuildInventoryExportTableForTests() => BuildInventoryExportTable();

    public void SearchForTests(string query) => _txtSearch.Text = query;

    private void PrintCurrentInventory()
    {
        try
        {
            ReportExportHelper.PrintTablePreview(BuildInventoryExportTable(), FindForm());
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
            ReportExportHelper.ExportTableToCsv(BuildInventoryExportTable(), "المخزون", FindForm());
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

        filtered = _cmbFilter.SelectedIndex switch
        {
            1 => filtered.Where(m => m.TotalQuantity <= m.ReorderLevel),
            2 => filtered.Where(m => !string.IsNullOrEmpty(m.NearestExpiryDate) && string.CompareOrdinal(m.NearestExpiryDate, cutoff90) <= 0),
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
            var status = m.TotalQuantity <= 0
                ? "نفد المخزون"
                : m.TotalQuantity <= m.ReorderLevel
                    ? "نقص مخزون"
                    : (!string.IsNullOrEmpty(m.NearestExpiryDate) && string.CompareOrdinal(m.NearestExpiryDate, todayStr) < 0)
                        ? "تشغيلة منتهية"
                        : (!string.IsNullOrEmpty(m.NearestExpiryDate) && string.CompareOrdinal(m.NearestExpiryDate, cutoff90) <= 0)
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
                m.NearestExpiryDate ?? "-",
                status);

            if (status is "نفد المخزون" or "تشغيلة منتهية")
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Danger;
            else if (status is "نقص مخزون" or "قريب الانتهاء")
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Warning;
            else
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Success;

            _ = idx;
        }

        AppTheme.FitArabicGridColumns(_gridMedicines, maxColWidth: 300);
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

    private void ReselectMedicine(string? selectedId = null)
    {
        selectedId ??= GetSelectedMedicine()?.Id;
        if (selectedId is null)
            return;
        foreach (DataGridViewRow row in _gridMedicines.Rows)
        {
            if (row.Cells["Id"].Value?.ToString() == selectedId)
            {
                row.Selected = true;
                _gridMedicines.CurrentCell = row.Cells["ArabicName"];
                break;
            }
        }
    }

    private void UpdateActionButtons()
    {
        var has = GetSelectedMedicine() is not null;
        _btnEdit.Enabled = has;
        _btnQty.Enabled = has;
        _btnBatch.Enabled = has;
        _btnDelete.Enabled = has;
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
            _lblBatchesTitle.Text = "\u200Fالتشغيلات وتواريخ الصلاحية للدواء المحدد";
            _batchPager.Capture(resetPage: true);
            return;
        }

        var packHint = PackHint(med.Id, med.TotalQuantity);
        var medTitle = HumanIdRules.FormatNameWithCode(med.ArabicName, med.Code);
        _lblBatchesTitle.Text = string.IsNullOrEmpty(packHint)
            ? $"\u200Fتشغيلات: {medTitle} — المتاح {med.TotalQuantity} حبة"
            : $"\u200Fتشغيلات: {medTitle} — المتاح {med.TotalQuantity} حبة ({packHint})";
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

        AppTheme.FitArabicGridColumns(_gridBatches, maxColWidth: 320);
        _batchPager.Capture(resetPage: true);
    }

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

    private static Panel WrapField(string label, Control ctrl, int width)
    {
        var inputH = AppTheme.InputHeight();
        var ctrlH = Math.Max(ctrl.Height, inputH);
        ctrl.Height = ctrlH;
        ctrl.Width = Math.Max(ctrl.Width, Math.Max(80, width - 8));

        var captionText = label.StartsWith('\u200F') ? label : "\u200F" + label;
        using var captionFont = AppTheme.FontBold(10.5f);
        var captionH = AppTheme.CaptionHeight();
        var captionW = TextRenderer.MeasureText(
            captionText,
            captionFont,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 16;

        var panelW = Math.Max(Math.Max(width, ctrl.Width + 8), captionW);
        var panelH = captionH + ctrlH + 6;
        var p = new Panel
        {
            Width = panelW,
            Height = panelH,
            Margin = new Padding(8, 0, 0, 0),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };

        var caption = new Label
        {
            Text = captionText,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            AutoSize = false,
            AutoEllipsis = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            Location = new Point(0, 0),
            Size = new Size(panelW, captionH),
            Padding = new Padding(2, 2, 2, 2)
        };

        ctrl.Dock = DockStyle.None;
        ctrl.Location = new Point(0, captionH + 2);
        ctrl.Width = panelW - 4;

        p.Controls.Add(ctrl);
        p.Controls.Add(caption);
        return p;
    }

    private static void AlignButtonToFields(KryptonButton btn, int height)
    {
        btn.Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0);
        btn.Height = height;
    }

    private static void StyleArabicCombo(KryptonComboBox combo)
    {
        combo.RightToLeft = RightToLeft.Yes;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Near;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
    }

    private static void ApplyGridRtlAlignment(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0)
                e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        };
    }

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        void Apply()
        {
            var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
            var textW = TextRenderer.MeasureText(
                btn.Text,
                font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            var pad = new Padding(18, 6, 18, 6);
            var width = Math.Max(minWidth, textW + pad.Horizontal + 28);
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
                content.ShortText.Trim = PaletteTextTrim.Hide;
                content.ShortText.TextH = PaletteRelativeAlign.Center;
                content.ShortText.TextV = PaletteRelativeAlign.Center;
            }
        }

        Apply();
        btn.HandleCreated += (_, _) => Apply();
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
        private readonly Label _lblType = new();
        private readonly Label _lblNotes = new();
        private readonly KryptonTextBox _txtBatch = new();
        private readonly KryptonDateTimePicker _dtExpiry = new();
        private readonly KryptonNumericUpDown _numDelta = new();
        private readonly KryptonNumericUpDown _numCost = new();
        private readonly KryptonComboBox _cmbType = new();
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
            StyleFieldLabel(_lblType, "\u200Fنوع الحركة");
            StyleFieldLabel(_lblNotes, "\u200Fملاحظات — اختياري");

            AppTheme.StyleTextBox(_txtBatch);
            AppTheme.StyleTextBox(_txtNotes);
            foreach (var txt in new[] { _txtBatch, _txtNotes })
            {
                txt.RightToLeft = RightToLeft.Yes;
                AppTheme.ProtectInputBorders(txt);
            }
            _txtBatch.Text = $"B-{DateTime.Today:yyyyMM}";

            AppTheme.StyleDate(_dtExpiry);
            _dtExpiry.Value = DateTime.Today.AddYears(1);

            _numDelta.Minimum = -100_000;
            _numDelta.Maximum = 100_000;
            _numDelta.Value = 10;
            AppTheme.StyleNumeric(_numDelta);

            _numCost.DecimalPlaces = 2;
            _numCost.Maximum = 1_000_000m;
            _numCost.Value = Money.ToDecimal(medicine.DefaultPurchasePriceMinor);
            AppTheme.StyleNumeric(_numCost);

            _cmbType.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbType.Items.AddRange(["تعديل / إضافة رصيد مخزني", "إتلاف منتهي الصلاحية"]);
            AppTheme.StyleCombo(_cmbType);
            StyleArabicCombo(_cmbType);
            _cmbType.SelectedIndex = 0;

            foreach (Control c in new Control[]
                     {
                         _lblSubtitle, _lblBatch, _txtBatch, _lblExpiry, _dtExpiry,
                         _lblDelta, _numDelta, _lblCost, _numCost, _lblType, _cmbType,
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

        private static void StyleArabicCombo(KryptonComboBox combo)
        {
            combo.RightToLeft = RightToLeft.Yes;
            combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Near;
            combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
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
                var h = field is KryptonDateTimePicker ? Math.Max(inputH, field.Height) : inputH;
                field.SetBounds(x, y, w, h);
                y += h + gapFields;
            }

            Place(_lblBatch, _txtBatch);
            Place(_lblExpiry, _dtExpiry);
            Place(_lblDelta, _numDelta);
            Place(_lblCost, _numCost);
            Place(_lblType, _cmbType);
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
                content.ShortText.Trim = PaletteTextTrim.Hide;
                content.ShortText.TextH = PaletteRelativeAlign.Center;
                content.ShortText.TextV = PaletteRelativeAlign.Center;
            }
        }

        private void SaveBatch()
        {
            try
            {
                var qty = (int)_numDelta.Value;
                var type = _cmbType.SelectedIndex == 1 ? StockMovementTypes.ExpiredWriteOff : StockMovementTypes.Adjustment;
                if (type == StockMovementTypes.ExpiredWriteOff && qty > 0)
                    qty = -qty;

                _services.Medicines.AddOrAdjustBatch(
                    _medicine.Id,
                    _txtBatch.Text.Trim(),
                    _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    qty,
                    Money.FromDecimal(_numCost.Value),
                    type,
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
