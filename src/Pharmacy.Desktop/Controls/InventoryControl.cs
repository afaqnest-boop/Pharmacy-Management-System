using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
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
    private List<Medicine> _allMedicines = [];

    public InventoryControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        var isAdmin = _services.CurrentUser?.Role == UserRoles.Admin;

        // Top toolbar card
        var topCard = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 10));
        topCard.Dock = DockStyle.Top;
        topCard.Height = AppTheme.InputHeight() + 28;

        var topFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.White,
            WrapContents = false
        };

        _txtSearch = new KryptonTextBox { Width = 280, Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StyleTextBox(_txtSearch, 10.5f);
        _txtSearch.TextChanged += (_, _) => ApplyFilter();

        var lblSearchHint = new Label
        {
            Text = "بحث:",
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextMuted,
            AutoSize = true,
            Padding = new Padding(4, 12, 0, 0)
        };

        _cmbFilter = new KryptonComboBox
        {
            Width = 190,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(12, 8, 0, 0)
        };
        _cmbFilter.Items.AddRange(["جميع الأدوية", "نواقص المخزون", "قريبة الانتهاء (90 يوم)", "منتهية الصلاحية"]);
        AppTheme.StyleCombo(_cmbFilter);
        _cmbFilter.SelectedIndex = 0;
        _cmbFilter.SelectedIndexChanged += (_, _) => ApplyFilter();

        var btnAdd = new KryptonButton { Text = "+ دواء جديد", Size = new Size(125, 36), Margin = new Padding(8, 5, 0, 0), Visible = isAdmin };
        AppTheme.StylePrimaryButton(btnAdd, 9.5f);
        btnAdd.Click += (_, _) => OpenMedicineDialog(null);

        var btnEdit = new KryptonButton { Text = "تعديل", Size = new Size(88, 36), Margin = new Padding(6, 5, 0, 0), Visible = isAdmin };
        AppTheme.StyleSecondaryButton(btnEdit, 9.5f);
        btnEdit.Click += (_, _) => EditSelectedMedicine();

        var btnBatch = new KryptonButton { Text = "+ إضافة / تعديل تشغيلة", Size = new Size(165, 36), Margin = new Padding(6, 5, 0, 0), Visible = isAdmin };
        AppTheme.StyleSuccessButton(btnBatch, 9.5f);
        btnBatch.Click += (_, _) => OpenBatchAdjustmentDialog();

        var btnDelete = new KryptonButton { Text = "حذف", Size = new Size(76, 36), Margin = new Padding(6, 5, 0, 0), Visible = isAdmin };
        AppTheme.StyleDangerButton(btnDelete, 9.5f);
        btnDelete.Click += (_, _) => DeleteSelectedMedicine();

        topFlow.Controls.Add(lblSearchHint);
        topFlow.Controls.Add(_txtSearch);
        topFlow.Controls.Add(_cmbFilter);
        topFlow.Controls.Add(btnAdd);
        topFlow.Controls.Add(btnEdit);
        topFlow.Controls.Add(btnBatch);
        topFlow.Controls.Add(btnDelete);
        topCard.Controls.Add(topFlow);

        var spacer = new Panel { Dock = DockStyle.Top, Height = 12 };

        // Split vertically: Medicines list (top 65%) + Batches details (bottom 35%)
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.CanvasBg
        };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 64f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 36f));

        // Medicines Card
        var medCard = AppTheme.CreateCardPanel(new Padding(12));
        medCard.Dock = DockStyle.Fill;
        medCard.Margin = new Padding(0, 0, 0, 6);

        _gridMedicines = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridMedicines);
        _gridMedicines.Columns.Add("Id", "Id");
        _gridMedicines.Columns["Id"]!.Visible = false;
        _gridMedicines.Columns.Add("Barcode", "الباركود");
        _gridMedicines.Columns.Add("ArabicName", "الاسم التجاري (عربي)");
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
        _gridMedicines.SelectionChanged += (_, _) => LoadBatchesForSelected();
        if (isAdmin) _gridMedicines.CellDoubleClick += (_, _) => EditSelectedMedicine();

        medCard.Controls.Add(_gridMedicines);

        // Batches Card
        var batchCard = AppTheme.CreateCardPanel(new Padding(12));
        batchCard.Dock = DockStyle.Fill;
        batchCard.Margin = new Padding(0, 6, 0, 0);

        _lblBatchesTitle = new Label
        {
            Text = "التشغيلات وتواريخ الصلاحية للدواء المحدد (يُصرف الأقرب انتهاءً أولاً)",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 30,
            TextAlign = ContentAlignment.MiddleRight
        };

        _gridBatches = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridBatches);
        _gridBatches.Columns.Add("BatchNumber", "رقم التشغيلة");
        _gridBatches.Columns.Add("ExpiryDate", "تاريخ الانتهاء");
        _gridBatches.Columns.Add("Quantity", "الكمية المتبقية");
        _gridBatches.Columns.Add("UnitCost", "تكلفة الوحدة");
        _gridBatches.Columns.Add("DaysLeft", "حالة الصلاحية");

        batchCard.Controls.Add(_gridBatches);
        batchCard.Controls.Add(_lblBatchesTitle);

        split.Controls.Add(medCard, 0, 0);
        split.Controls.Add(batchCard, 0, 1);

        Controls.Add(split);
        Controls.Add(spacer);
        Controls.Add(topCard);
    }

    public void RefreshData()
    {
        _allMedicines = _services.Medicines.Search(activeOnly: false);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = _txtSearch.Text.Trim();
        var cur = _services.CurrentSettings.CurrencySymbol;
        var today = DateTime.Today;
        var cutoff90 = today.AddDays(90).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var todayStr = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        IEnumerable<Medicine> filtered = _allMedicines;
        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(m =>
                m.ArabicName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(m.ScientificName) && m.ScientificName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(m.Barcode) && m.Barcode.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(m.Category) && m.Category.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        filtered = _cmbFilter.SelectedIndex switch
        {
            1 => filtered.Where(m => m.TotalQuantity <= m.ReorderLevel),
            2 => filtered.Where(m => !string.IsNullOrEmpty(m.NearestExpiryDate) && string.CompareOrdinal(m.NearestExpiryDate, cutoff90) <= 0),
            3 => filtered.Where(m => !string.IsNullOrEmpty(m.NearestExpiryDate) && string.CompareOrdinal(m.NearestExpiryDate, todayStr) < 0),
            _ => filtered
        };

        _gridMedicines.Rows.Clear();
        foreach (var m in filtered)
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

            var idx = _gridMedicines.Rows.Add(
                m.Id,
                m.Barcode ?? "-",
                m.ArabicName,
                m.ScientificName ?? "-",
                m.Strength ?? "-",
                m.Unit,
                m.Category ?? "-",
                Money.Format(m.DefaultPurchasePriceMinor, cur),
                Money.Format(m.SalePriceMinor, cur),
                m.TotalQuantity,
                m.ReorderLevel,
                m.NearestExpiryDate ?? "-",
                status);

            if (status is "نفد المخزون" or "تشغيلة منتهية")
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Danger;
            else if (status is "نقص مخزون" or "قريب الانتهاء")
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Warning;
            else
                _gridMedicines.Rows[idx].Cells["Status"].Style.ForeColor = AppTheme.Success;
        }

        LoadBatchesForSelected();
    }

    private Medicine? GetSelectedMedicine()
    {
        if (_gridMedicines.SelectedRows.Count == 0) return null;
        var id = _gridMedicines.SelectedRows[0].Cells["Id"].Value?.ToString();
        return _allMedicines.FirstOrDefault(m => m.Id == id);
    }

    private void LoadBatchesForSelected()
    {
        _gridBatches.Rows.Clear();
        var med = GetSelectedMedicine();
        if (med is null)
        {
            _lblBatchesTitle.Text = "التشغيلات وتواريخ الصلاحية للدواء المحدد";
            return;
        }

        _lblBatchesTitle.Text = $"تشغيلات الدواء: {med.ArabicName} (الإجمالي المتاح: {med.TotalQuantity} {med.Unit})";
        var cur = _services.CurrentSettings.CurrencySymbol;
        var batches = _services.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: false);

        foreach (var b in batches)
        {
            var status = "سارية";
            if (DateTime.TryParseExact(b.ExpiryDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exp))
            {
                var days = (exp - DateTime.Today).Days;
                status = days < 0 ? $"منتهية منذ {-days} يوم"
                    : days <= 90 ? $"تنتهي خلال {days} يوم"
                    : $"سارية ({days} يوم)";
            }

            var idx = _gridBatches.Rows.Add(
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

    private void OpenBatchAdjustmentDialog()
    {
        var med = GetSelectedMedicine();
        if (med is null)
        {
            KryptonMessageBox.Show(this, "يرجى اختيار دواء أولاً.", "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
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

        var res = KryptonMessageBox.Show(this,
            $"هل أنت متأكد من حذف الدواء '{med.ArabicName}'؟\nسيتم إخفاؤه من نقطة البيع مع الحفاظ على سجل الفواتير السابقة.",
            "تأكيد الحذف", KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Warning);

        if (res != DialogResult.Yes) return;

        _services.Medicines.SoftDelete(med.Id);
        _services.SyncCoordinator.NotifyLocalChange();
        RefreshData();
    }

    private sealed class BatchAdjustmentDialog : KryptonForm
    {
        private readonly AppServices _services;
        private readonly Medicine _medicine;
        private readonly KryptonTextBox _txtBatch = new();
        private readonly KryptonDateTimePicker _dtExpiry = new();
        private readonly KryptonNumericUpDown _numDelta = new();
        private readonly KryptonNumericUpDown _numCost = new();
        private readonly KryptonComboBox _cmbType = new();
        private readonly KryptonTextBox _txtNotes = new();

        public BatchAdjustmentDialog(AppServices services, Medicine medicine)
        {
            _services = services;
            _medicine = medicine;

            Text = $"إضافة / تعديل رصيد تشغيلة - {medicine.ArabicName}";
            Size = new Size(440, 460);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AppTheme.ConfigureRtlForm(this);

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(22, 14, 22, 10) };

            AppTheme.StyleTextBox(_txtBatch);
            AppTheme.StyleTextBox(_txtNotes);
            _txtBatch.Text = $"B-{DateTime.Today:yyyyMM}";
            _dtExpiry.Format = DateTimePickerFormat.Short;
            _dtExpiry.Value = DateTime.Today.AddYears(1);
            _numDelta.Minimum = -100_000;
            _numDelta.Maximum = 100_000;
            _numDelta.Value = 10;
            _numCost.DecimalPlaces = 2;
            _numCost.Maximum = 1_000_000m;
            _numCost.Value = Money.ToDecimal(medicine.DefaultPurchasePriceMinor);
            _cmbType.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbType.Items.AddRange(["تعديل / إضافة رصيد مخزني", "إتلاف منتهي الصلاحية"]);
            _cmbType.SelectedIndex = 0;

            AddRow(body, "رقم التشغيلة", _txtBatch);
            AddRow(body, "تاريخ الانتهاء", _dtExpiry);
            AddRow(body, "الكمية (+ للإضافة أو - للخصم)", _numDelta);
            AddRow(body, "تكلفة الوحدة", _numCost);
            AddRow(body, "نوع الحركة", _cmbType);
            AddRow(body, "ملاحظات", _txtNotes);

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White, Padding = new Padding(22, 10, 22, 10) };
            var btnSave = new KryptonButton { Text = "حفظ التعديل", Dock = DockStyle.Right, Width = 140 };
            AppTheme.StyleSuccessButton(btnSave, 10f);
            btnSave.Click += (_, _) => SaveBatch();

            var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 100 };
            AppTheme.StyleSecondaryButton(btnCancel, 10f);
            btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

            footer.Controls.Add(btnCancel);
            footer.Controls.Add(btnSave);

            Controls.Add(body);
            Controls.Add(footer);
            AcceptButton = btnSave;
        }

        private static void AddRow(Panel parent, string label, Control ctrl)
        {
            var p = new Panel { Dock = DockStyle.Top, Height = 58 };
            ctrl.Dock = DockStyle.Top;
            p.Controls.Add(ctrl);
            p.Controls.Add(new Label
            {
                Text = label,
                Font = AppTheme.FontBold(9f),
                ForeColor = AppTheme.TextPrimary,
                Dock = DockStyle.Top,
                Height = 22,
                TextAlign = ContentAlignment.MiddleRight
            });
            parent.Controls.Add(p);
            p.BringToFront();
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
                    _txtNotes.Text.Trim());

                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                KryptonMessageBox.Show(this, ex.Message, "خطأ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
            }
        }
    }
}
