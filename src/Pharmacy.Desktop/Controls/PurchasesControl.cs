using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class PurchasesControl : UserControl, IRefreshableScreen
{
    private sealed class DraftPurchaseItem
    {
        public string MedicineId { get; set; } = string.Empty;
        public string MedicineName { get; set; } = string.Empty;
        public string BatchNumber { get; set; } = string.Empty;
        public string ExpiryDate { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public long UnitCostMinor { get; set; }
        public long UnitSalePriceMinor { get; set; }
        public long LineTotalMinor => Quantity * UnitCostMinor;
    }

    private readonly AppServices _services;
    private readonly List<DraftPurchaseItem> _draftItems = [];
    private List<Supplier> _suppliers = [];
    private List<Medicine> _medicines = [];
    private bool _saving;
    private string _clientRequestId = Guid.NewGuid().ToString("D");

    private readonly KryptonComboBox _cmbSupplier;
    private readonly KryptonTextBox _txtSupplierRef;
    private readonly KryptonTextBox _txtNotes;
    private readonly KryptonComboBox _cmbMedicine;
    private readonly KryptonTextBox _txtBatchNumber;
    private readonly KryptonDateTimePicker _dtExpiry;
    private readonly KryptonNumericUpDown _numQty;
    private readonly KryptonNumericUpDown _numUnitCost;
    private readonly KryptonNumericUpDown _numSalePrice;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly KryptonNumericUpDown _numPaid;
    private readonly KryptonComboBox _cmbPaymentMethod;
    private readonly Label _lblRemaining;
    private readonly KryptonDataGridView _gridDraft;
    private readonly Label _lblDraftTotal;
    private readonly KryptonButton _btnSavePurchase;

    private readonly KryptonDataGridView _gridRecentPurchases;
    private readonly KryptonDataGridView _gridSuppliers;

    public PurchasesControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        var tabs = new PharmacyTabHost { Dock = DockStyle.Fill };

        // === TAB 1: New Purchase Invoice ===
        var tabNew = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, Padding = new Padding(4), RightToLeft = RightToLeft.Yes };

        var headerCard = AppTheme.CreateCardPanel(new Padding(14));
        headerCard.Dock = DockStyle.Top;
        headerCard.Height = AppTheme.FieldStackHeight() + 28;

        var headerFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };

        _cmbSupplier = new KryptonComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        AppTheme.StyleCombo(_cmbSupplier);
        var btnQuickSupplier = new KryptonButton { Text = "+ مورد جديد", Size = new Size(105, 36), Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0) };
        AppTheme.StyleSecondaryButton(btnQuickSupplier, 9f);
        btnQuickSupplier.Click += (_, _) => AddSupplierDialog();

        _txtSupplierRef = new KryptonTextBox { Width = 160 };
        AppTheme.StyleTextBox(_txtSupplierRef);

        _txtNotes = new KryptonTextBox { Width = 220 };
        AppTheme.StyleTextBox(_txtNotes);

        headerFlow.Controls.Add(WrapField("المورد", _cmbSupplier, 220));
        headerFlow.Controls.Add(btnQuickSupplier);
        headerFlow.Controls.Add(WrapField("رقم فاتورة المورد", _txtSupplierRef, 165));
        headerFlow.Controls.Add(WrapField("ملاحظات", _txtNotes, 225));
        headerCard.Controls.Add(headerFlow);

        var itemEntryCard = AppTheme.CreateCardPanel(new Padding(14));
        itemEntryCard.Dock = DockStyle.Top;
        itemEntryCard.Height = AppTheme.FieldStackHeight() + 28;
        itemEntryCard.Margin = new Padding(0, 10, 0, 10);

        var itemFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };

        _numQty = new KryptonNumericUpDown { Width = 80, Minimum = 1, Maximum = 100_000, Value = 10 };
        AppTheme.StyleNumeric(_numQty);
        _numUnitCost = new KryptonNumericUpDown { Width = 105, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numUnitCost);
        _numSalePrice = new KryptonNumericUpDown { Width = 105, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numSalePrice);

        _cmbMedicine = new KryptonComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        AppTheme.StyleCombo(_cmbMedicine);
        _cmbMedicine.SelectedIndexChanged += (_, _) =>
        {
            if (_cmbMedicine.SelectedIndex >= 0 && _cmbMedicine.SelectedIndex < _medicines.Count)
            {
                var med = _medicines[_cmbMedicine.SelectedIndex];
                _numUnitCost.Value = Money.ToDecimal(med.DefaultPurchasePriceMinor);
                _numSalePrice.Value = Money.ToDecimal(med.SalePriceMinor);
            }
        };

        var btnQuickMedicine = new KryptonButton { Text = "+ دواء", Size = new Size(88, 36), Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0) };
        AppTheme.StyleSecondaryButton(btnQuickMedicine, 9f);
        btnQuickMedicine.Click += (_, _) => AddMedicineDialog();

        _txtBatchNumber = new KryptonTextBox { Width = 115, Text = $"B-{DateTime.Today:yyyyMM}" };
        AppTheme.StyleTextBox(_txtBatchNumber);

        _dtExpiry = new KryptonDateTimePicker { Width = 176, Format = DateTimePickerFormat.Short, Value = DateTime.Today.AddYears(1) };
        AppTheme.StyleDate(_dtExpiry);

        var btnAddLine = new KryptonButton { Text = "+ إضافة للفاتورة", Size = new Size(150, 36), Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0) };
        AppTheme.StylePrimaryButton(btnAddLine, 9.5f);
        btnAddLine.Click += (_, _) => AddDraftItem();

        itemFlow.Controls.Add(WrapField("الدواء", _cmbMedicine, 204));
        itemFlow.Controls.Add(btnQuickMedicine);
        itemFlow.Controls.Add(WrapField("رقم التشغيلة", _txtBatchNumber, 118));
        itemFlow.Controls.Add(WrapField("تاريخ الصلاحية", _dtExpiry, 188));
        itemFlow.Controls.Add(WrapField("الكمية", _numQty, 84));
        itemFlow.Controls.Add(WrapField("تكلفة الوحدة", _numUnitCost, 108));
        itemFlow.Controls.Add(WrapField("سعر البيع", _numSalePrice, 108));
        itemFlow.Controls.Add(btnAddLine);
        itemEntryCard.Controls.Add(itemFlow);

        var paymentCard = AppTheme.CreateCardPanel(new Padding(14));
        paymentCard.Dock = DockStyle.Top;
        paymentCard.Height = AppTheme.FieldStackHeight() + 28;
        var paymentFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };
        _numDiscount = new KryptonNumericUpDown { Width = 110, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numDiscount);
        _numDiscount.ValueChanged += (_, _) => UpdatePaymentSummary();
        _numPaid = new KryptonNumericUpDown { Width = 110, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numPaid);
        _numPaid.ValueChanged += (_, _) => UpdatePaymentSummary();
        _cmbPaymentMethod = new KryptonComboBox { Width = 130, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbPaymentMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        AppTheme.StyleCombo(_cmbPaymentMethod);
        _cmbPaymentMethod.SelectedIndex = 0;
        _lblRemaining = new Label
        {
            Text = "المتبقي للمورد: 0.00",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            AutoSize = false,
            Width = 220,
            Height = AppTheme.FieldStackHeight(),
            TextAlign = ContentAlignment.MiddleRight,
            Margin = new Padding(8, 2, 0, 0)
        };
        paymentFlow.Controls.Add(WrapField("خصم الفاتورة", _numDiscount, 120));
        paymentFlow.Controls.Add(WrapField("المبلغ المدفوع", _numPaid, 120));
        paymentFlow.Controls.Add(WrapField("طريقة الدفع", _cmbPaymentMethod, 140));
        paymentFlow.Controls.Add(_lblRemaining);
        paymentCard.Controls.Add(paymentFlow);

        var draftCard = AppTheme.CreateCardPanel(new Padding(14));
        draftCard.Dock = DockStyle.Fill;

        _gridDraft = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridDraft);
        _gridDraft.Columns.Add("Medicine", "الدواء");
        _gridDraft.Columns.Add("Batch", "التشغيلة");
        _gridDraft.Columns.Add("Expiry", "الصلاحية");
        _gridDraft.Columns.Add("Qty", "الكمية");
        _gridDraft.Columns.Add("UnitCost", "تكلفة الوحدة");
        _gridDraft.Columns.Add("SalePrice", "سعر البيع");
        _gridDraft.Columns.Add("LineTotal", "الإجمالي");

        var draftFooter = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White, Padding = new Padding(0, 10, 0, 0) };

        _lblDraftTotal = new Label
        {
            Text = "إجمالي فاتورة المشتريات: 0.00",
            Font = AppTheme.FontHeading(13f),
            ForeColor = AppTheme.PrimaryDark,
            Dock = DockStyle.Right,
            Width = 360,
            TextAlign = ContentAlignment.MiddleRight
        };

        _btnSavePurchase = new KryptonButton { Text = "حفظ فاتورة المشتريات وتحديث المخزون", Dock = DockStyle.Left, Width = 260 };
        AppTheme.StyleSuccessButton(_btnSavePurchase, 10f);
        _btnSavePurchase.Click += (_, _) => SavePurchaseInvoice();

        var btnRemoveDraft = new KryptonButton { Text = "حذف السطر المحدد", Dock = DockStyle.Left, Width = 135 };
        AppTheme.StyleDangerButton(btnRemoveDraft, 9f);
        btnRemoveDraft.Click += (_, _) =>
        {
            if (_gridDraft.SelectedRows.Count == 0) return;
            var idx = _gridDraft.SelectedRows[0].Index;
            if (idx >= 0 && idx < _draftItems.Count)
            {
                _draftItems.RemoveAt(idx);
                RenderDraft();
            }
        };

        draftFooter.Controls.Add(btnRemoveDraft);
        draftFooter.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 10 });
        draftFooter.Controls.Add(_btnSavePurchase);
        draftFooter.Controls.Add(_lblDraftTotal);

        draftCard.Controls.Add(_gridDraft);
        draftCard.Controls.Add(draftFooter);

        tabNew.Controls.Add(draftCard);
        tabNew.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        tabNew.Controls.Add(paymentCard);
        tabNew.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        tabNew.Controls.Add(itemEntryCard);
        tabNew.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        tabNew.Controls.Add(headerCard);

        // === TAB 2: Recent Purchases & Suppliers ===
        var tabHistory = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, Padding = new Padding(4), RightToLeft = RightToLeft.Yes };

        var historySplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg
        };
        historySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
        historySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));

        var purchasesCard = AppTheme.CreateCardPanel(new Padding(12));
        purchasesCard.Dock = DockStyle.Fill;
        purchasesCard.Margin = new Padding(6, 0, 0, 0);
        purchasesCard.Controls.Add(new Label
        {
            Text = "أحدث فواتير المشتريات",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 32,
            TextAlign = ContentAlignment.MiddleRight
        });

        _gridRecentPurchases = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridRecentPurchases);
        _gridRecentPurchases.Columns.Add("Inv", "رقم الفاتورة");
        _gridRecentPurchases.Columns.Add("Date", "التاريخ");
        _gridRecentPurchases.Columns.Add("Supplier", "المورد");
        _gridRecentPurchases.Columns.Add("Ref", "مرجع المورد");
        _gridRecentPurchases.Columns.Add("Total", "الصافي");
        _gridRecentPurchases.Columns.Add("Paid", "المدفوع");
        _gridRecentPurchases.Columns.Add("Remaining", "المتبقي");
        _gridRecentPurchases.Columns.Add("Status", "حالة الدفع");
        purchasesCard.Controls.Add(_gridRecentPurchases);
        _gridRecentPurchases.BringToFront();

        var suppliersCard = AppTheme.CreateCardPanel(new Padding(12));
        suppliersCard.Dock = DockStyle.Fill;
        suppliersCard.Margin = new Padding(0, 0, 6, 0);

        var supHeader = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Color.White };
        var lblSup = new Label { Text = "الموردون", Font = AppTheme.FontBold(11f), ForeColor = AppTheme.TextPrimary, Dock = DockStyle.Right, Width = 120, TextAlign = ContentAlignment.MiddleRight };
        var btnAddSup = new KryptonButton { Text = "+ مورد جديد", Dock = DockStyle.Left, Width = 110 };
        AppTheme.StylePrimaryButton(btnAddSup, 9f);
        btnAddSup.Click += (_, _) => AddSupplierDialog();
        var btnDelSup = new KryptonButton { Text = "حذف", Dock = DockStyle.Left, Width = 68 };
        AppTheme.StyleDangerButton(btnDelSup, 9f);
        btnDelSup.Click += (_, _) => DeleteSelectedSupplier();

        supHeader.Controls.Add(btnDelSup);
        supHeader.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6 });
        supHeader.Controls.Add(btnAddSup);
        supHeader.Controls.Add(lblSup);

        _gridSuppliers = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridSuppliers);
        _gridSuppliers.Columns.Add("Id", "Id");
        _gridSuppliers.Columns["Id"]!.Visible = false;
        _gridSuppliers.Columns.Add("Name", "اسم المورد");
        _gridSuppliers.Columns.Add("Phone", "الهاتف");
        _gridSuppliers.Columns.Add("Address", "العنوان");
        _gridSuppliers.Columns.Add("Balance", "الرصيد المستحق");

        suppliersCard.Controls.Add(_gridSuppliers);
        suppliersCard.Controls.Add(supHeader);

        historySplit.Controls.Add(purchasesCard, 0, 0);
        historySplit.Controls.Add(suppliersCard, 1, 0);
        tabHistory.Controls.Add(historySplit);

        tabs.AddPage("فاتورة جديدة", tabNew);
        tabs.AddPage("السجل والموردون", tabHistory);
        Controls.Add(tabs);
    }

    private static Panel WrapField(string label, Control ctrl, int width)
    {
        ctrl.Height = Math.Max(ctrl.Height, AppTheme.InputHeight());
        ctrl.Dock = DockStyle.Top;
        var p = new Panel
        {
            Width = Math.Max(width, ctrl.Width + 8),
            Height = AppTheme.FieldStackHeight(),
            Margin = new Padding(8, 2, 0, 0),
            BackColor = Color.White
        };
        p.Controls.Add(ctrl);
        p.Controls.Add(new Label
        {
            Text = label,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(),
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight
        });
        return p;
    }

    public void RefreshData()
    {
        _suppliers = _services.Suppliers.GetAll();
        ReloadMedicineSelector(preserveSelectedId: null);

        _cmbSupplier.Items.Clear();
        _cmbSupplier.Items.Add("-- بدون مورد محدد --");
        foreach (var s in _suppliers) _cmbSupplier.Items.Add(s.Name);
        _cmbSupplier.SelectedIndex = 0;

        var cur = _services.CurrentSettings.CurrencySymbol;
        var recent = _services.PurchaseReceiving.GetRecent(60);
        _gridRecentPurchases.Rows.Clear();
        foreach (var p in recent)
        {
            _gridRecentPurchases.Rows.Add(
                p.InvoiceNumber,
                UtcClock.FormatLocalDateTime(p.PurchaseDateUtc),
                p.SupplierName ?? "-",
                p.SupplierInvoiceRef ?? "-",
                Money.Format(p.TotalCostMinor, cur),
                Money.Format(p.PaidAmountMinor, cur),
                Money.Format(p.RemainingMinor, cur),
                PurchaseReceivingRules.DescribePaymentStatus(p.PaymentStatus));
        }

        _gridSuppliers.Rows.Clear();
        foreach (var s in _suppliers)
        {
            _gridSuppliers.Rows.Add(s.Id, s.Name, s.Phone ?? "-", s.Address ?? "-", Money.Format(s.BalanceMinor, cur));
        }

        RenderDraft();
    }

    private void ReloadMedicineSelector(string? preserveSelectedId)
    {
        _medicines = _services.MedicineRegistration.GetActiveCatalog().ToList();
        _cmbMedicine.Items.Clear();
        foreach (var m in _medicines)
        {
            var label = string.IsNullOrWhiteSpace(m.Strength)
                ? m.ArabicName
                : $"{m.ArabicName} ({m.Strength})";
            _cmbMedicine.Items.Add(label);
        }

        if (_medicines.Count == 0)
        {
            _cmbMedicine.SelectedIndex = -1;
            return;
        }

        var idx = 0;
        if (!string.IsNullOrWhiteSpace(preserveSelectedId))
        {
            var found = _medicines.FindIndex(m => m.Id == preserveSelectedId);
            if (found >= 0) idx = found;
        }
        _cmbMedicine.SelectedIndex = idx;
    }

    private void AddMedicineDialog()
    {
        using var dlg = new MedicineEditorForm(_services);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK || dlg.SavedMedicine is null)
            return;

        _services.SyncCoordinator.NotifyLocalChange();
        ReloadMedicineSelector(dlg.SavedMedicine.Id);
        _numUnitCost.Value = Money.ToDecimal(dlg.SavedMedicine.DefaultPurchasePriceMinor);
        _numSalePrice.Value = Money.ToDecimal(dlg.SavedMedicine.SalePriceMinor);
    }

    private void AddDraftItem()
    {
        if (_cmbMedicine.SelectedIndex < 0 || _cmbMedicine.SelectedIndex >= _medicines.Count)
        {
            KryptonMessageBox.Show(this,
                "لا توجد أدوية في الكتالوج. اضغط «+ دواء» لتسجيل دواء جديد، أو أضفه من شاشة الأدوية والمخزون.",
                "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
            return;
        }

        var med = _medicines[_cmbMedicine.SelectedIndex];
        _draftItems.Add(new DraftPurchaseItem
        {
            MedicineId = med.Id,
            MedicineName = med.ArabicName,
            BatchNumber = string.IsNullOrWhiteSpace(_txtBatchNumber.Text) ? $"B-{DateTime.Today:yyyyMM}" : _txtBatchNumber.Text.Trim(),
            ExpiryDate = _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Quantity = (int)_numQty.Value,
            UnitCostMinor = Money.FromDecimal(_numUnitCost.Value),
            UnitSalePriceMinor = Money.FromDecimal(_numSalePrice.Value)
        });

        RenderDraft();
    }

    private void RenderDraft()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _gridDraft.Rows.Clear();
        foreach (var item in _draftItems)
        {
            _gridDraft.Rows.Add(
                item.MedicineName,
                item.BatchNumber,
                item.ExpiryDate,
                item.Quantity,
                Money.Format(item.UnitCostMinor, cur),
                Money.Format(item.UnitSalePriceMinor, cur),
                Money.Format(item.LineTotalMinor, cur));
        }
        _lblDraftTotal.Text = $"إجمالي فاتورة المشتريات: {Money.Format(_draftItems.Sum(i => i.LineTotalMinor), cur)}";
        UpdatePaymentSummary();
    }

    private void UpdatePaymentSummary()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var subtotal = _draftItems.Sum(i => i.LineTotalMinor);
        try
        {
            var totals = PurchaseReceivingRules.ComputeTotals(
                subtotal,
                Money.FromDecimal(_numDiscount.Value),
                Money.FromDecimal(_numPaid.Value));
            _lblRemaining.Text = $"المتبقي للمورد: {Money.Format(totals.RemainingMinor, cur)} · {PurchaseReceivingRules.DescribePaymentStatus(totals.PaymentStatus)}";
            _lblRemaining.ForeColor = AppTheme.PrimaryDark;
        }
        catch (ArgumentException ex)
        {
            _lblRemaining.Text = ex.Message;
            _lblRemaining.ForeColor = AppTheme.Danger;
        }
    }

    private void SavePurchaseInvoice()
    {
        if (_saving) return;

        if (_draftItems.Count == 0)
        {
            KryptonMessageBox.Show(this, "أضف صنفاً واحداً على الأقل قبل الحفظ.", "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }

        try
        {
            _saving = true;
            _btnSavePurchase.Enabled = false;

            string? supplierId = _cmbSupplier.SelectedIndex > 0 && _cmbSupplier.SelectedIndex <= _suppliers.Count
                ? _suppliers[_cmbSupplier.SelectedIndex - 1].Id
                : null;

            var paymentMethod = _cmbPaymentMethod.SelectedIndex switch
            {
                1 => PaymentMethods.Card,
                2 => PaymentMethods.BankTransfer,
                3 => PaymentMethods.Other,
                _ => PaymentMethods.Cash
            };

            var purchase = _services.PurchaseReceiving.Receive(new PurchaseCreateRequest
            {
                SupplierId = supplierId,
                SupplierInvoiceRef = _txtSupplierRef.Text.Trim(),
                Notes = _txtNotes.Text.Trim(),
                RecordedByUserId = _services.CurrentUser!.Id,
                DiscountMinor = Money.FromDecimal(_numDiscount.Value),
                PaidAmountMinor = Money.FromDecimal(_numPaid.Value),
                PaymentMethod = paymentMethod,
                ClientRequestId = _clientRequestId,
                Items = _draftItems.Select(d => new PurchaseCreateItemRequest
                {
                    MedicineId = d.MedicineId,
                    BatchNumber = d.BatchNumber,
                    ExpiryDate = d.ExpiryDate,
                    Quantity = d.Quantity,
                    UnitCostMinor = d.UnitCostMinor,
                    UnitSalePriceMinor = d.UnitSalePriceMinor
                }).ToList()
            });

            _services.SyncCoordinator.NotifyLocalChange();

            var cur = _services.CurrentSettings.CurrencySymbol;
            KryptonMessageBox.Show(this,
                $"تم حفظ فاتورة المشتريات رقم {purchase.InvoiceNumber}.\n" +
                $"الصافي: {Money.Format(purchase.TotalCostMinor, cur)}\n" +
                $"المدفوع: {Money.Format(purchase.PaidAmountMinor, cur)}\n" +
                $"المتبقي: {Money.Format(purchase.RemainingMinor, cur)} ({PurchaseReceivingRules.DescribePaymentStatus(purchase.PaymentStatus)})\n" +
                "تم تحديث أرصدة المخزون بنجاح.",
                "تم الحفظ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);

            _draftItems.Clear();
            _txtSupplierRef.Clear();
            _txtNotes.Clear();
            _numDiscount.Value = 0;
            _numPaid.Value = 0;
            _clientRequestId = Guid.NewGuid().ToString("D");
            RefreshData();
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "خطأ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
        finally
        {
            _saving = false;
            _btnSavePurchase.Enabled = true;
        }
    }

    private void AddSupplierDialog()
    {
        using var dlg = new KryptonForm
        {
            Text = "إضافة مورد جديد",
            Size = new Size(420, 340),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent
        };
        AppTheme.ConfigureRtlForm(dlg);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(22, 14, 22, 10) };
        var txtName = new KryptonTextBox { Dock = DockStyle.Top }; AppTheme.StyleTextBox(txtName);
        var txtPhone = new KryptonTextBox { Dock = DockStyle.Top }; AppTheme.StyleTextBox(txtPhone);
        var txtAddress = new KryptonTextBox { Dock = DockStyle.Top }; AppTheme.StyleTextBox(txtAddress);

        void Row(string lbl, Control c)
        {
            var p = new Panel { Dock = DockStyle.Top, Height = 58 };
            p.Controls.Add(c);
            p.Controls.Add(new Label { Text = lbl, Font = AppTheme.FontBold(9f), Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.MiddleRight });
            body.Controls.Add(p);
            p.BringToFront();
        }

        Row("اسم المورد / الشركة *", txtName);
        Row("رقم الهاتف", txtPhone);
        Row("العنوان", txtAddress);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.White, Padding = new Padding(22, 8, 22, 10) };
        var btnSave = new KryptonButton { Text = "حفظ المورد", Dock = DockStyle.Right, Width = 130 };
        AppTheme.StylePrimaryButton(btnSave, 9.5f);
        btnSave.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(txtName.Text))
            {
                KryptonMessageBox.Show(dlg, "اسم المورد مطلوب.", "تنبيه", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
                return;
            }
            _services.Suppliers.Save(new Supplier { Name = txtName.Text.Trim(), Phone = txtPhone.Text.Trim(), Address = txtAddress.Text.Trim() });
            _services.SyncCoordinator.NotifyLocalChange();
            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        };

        var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 90 };
        AppTheme.StyleSecondaryButton(btnCancel, 9.5f);
        btnCancel.Click += (_, _) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };

        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);
        var host = AppTheme.ClientHost(dlg);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        dlg.AcceptButton = btnSave;

        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            RefreshData();
    }

    private void DeleteSelectedSupplier()
    {
        if (_gridSuppliers.SelectedRows.Count == 0) return;
        var id = _gridSuppliers.SelectedRows[0].Cells["Id"].Value?.ToString();
        if (string.IsNullOrWhiteSpace(id)) return;

        if (KryptonMessageBox.Show(this, "هل تريد حذف المورد المحدد؟", "تأكيد",
            KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _services.Suppliers.SoftDelete(id);
        _services.SyncCoordinator.NotifyLocalChange();
        RefreshData();
    }
}
