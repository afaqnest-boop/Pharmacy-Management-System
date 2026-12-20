using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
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
        /// <summary>Entered qty in packaging unit.</summary>
        public int Quantity { get; set; }
        /// <summary>Cost / sale per packaging unit (normalized at receive).</summary>
        public long UnitCostMinor { get; set; }
        public long UnitSalePriceMinor { get; set; }
        public string PackagingUnitNameAr { get; set; } = "حبة";
        public int PackagingFactor { get; set; } = 1;
        /// <summary>Mixed quantity: <see cref="Quantity"/> is then in the base unit and the prices stay per this unit.</summary>
        public int PriceUnitFactor { get; set; }
        public string PriceUnitName { get; set; } = "";
        public IReadOnlyList<PackagingBreakdownPart>? Breakdown { get; set; }

        public PurchaseCreateItemRequest ToRequest() => new()
        {
            MedicineId = MedicineId,
            BatchNumber = BatchNumber,
            ExpiryDate = ExpiryDate,
            Quantity = Quantity,
            UnitCostMinor = UnitCostMinor,
            UnitSalePriceMinor = UnitSalePriceMinor,
            PackagingUnitNameAr = PackagingUnitNameAr,
            PackagingFactor = PackagingFactor,
            PriceUnitFactor = PriceUnitFactor,
            PackagingBreakdown = Breakdown is null ? null : PackagingUnitRules.BreakdownToJson(Breakdown)
        };

        public long LineTotalMinor
        {
            get
            {
                try
                {
                    return PurchaseReceivingRules.LineTotalOf(ToRequest());
                }
                catch (ArgumentException)
                {
                    return Quantity * UnitCostMinor;
                }
            }
        }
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
    private readonly KryptonComboBox _cmbPackUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private List<MedicineUnit> _packUnits = [];
    private readonly KryptonTextBox _txtBatchNumber;
    private readonly KryptonDateTimePicker _dtExpiry;
    private readonly KryptonNumericUpDown _numQty;
    private readonly KryptonButton _btnComposite = new() { Text = "تحديد…" };
    private readonly ToolTip _compositeTip = new();
    /// <summary>Mixed quantity for the line being entered; null = the plain «الكمية» field is used.</summary>
    private IReadOnlyList<PackagingBreakdownPart>? _composite;
    private int _compositeBaseQty;
    private readonly KryptonNumericUpDown _numUnitCost;
    private readonly KryptonNumericUpDown _numSalePrice;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly KryptonNumericUpDown _numPaid;
    private readonly KryptonComboBox _cmbPaymentMethod;
    private readonly Label _lblRemaining;
    private readonly KryptonDataGridView _gridDraft;
    private readonly Label _lblDraftTotal;
    private readonly KryptonButton _btnSavePurchase;
    private readonly KryptonButton _btnRemoveDraft;
    private readonly KryptonButton _btnDelSup;

    private readonly KryptonDataGridView _gridRecentPurchases;
    private readonly KryptonDataGridView _gridSuppliers;

    public PurchasesControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        var tabs = new PharmacyTabHost { Dock = DockStyle.Fill };

        // === TAB 1: New Purchase Invoice ===
        // Row0 = form cards (auto height). Row1 = draft grid (takes all remaining space).
        var tabNew = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(4),
            RightToLeft = RightToLeft.No
        };
        // Include horizontal scrollbar height: AutoScroll shrinks client area and was spilling captions.
        var fieldCardH = AppTheme.FieldStackHeight() + 28 + SystemInformation.HorizontalScrollBarHeight;
        const int formGap = 8;
        var formStackH = (fieldCardH * 3) + (formGap * 2);

        tabNew.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        tabNew.RowStyles.Add(new RowStyle(SizeType.Absolute, formStackH));
        tabNew.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var formStack = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };

        var headerCard = CreateFieldCard(fieldCardH);
        var headerFlow = CreateFieldFlow();
        _cmbSupplier = new KryptonComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        AppTheme.StyleCombo(_cmbSupplier);
        StyleArabicCombo(_cmbSupplier);
        var btnQuickSupplier = new KryptonButton { Text = "+ مورد جديد", Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0) };
        AppTheme.StyleSecondaryButton(btnQuickSupplier, 9f);
        FitActionButton(btnQuickSupplier, actionBtnH, 110);
        btnQuickSupplier.Click += (_, _) => AddSupplierDialog();
        _txtSupplierRef = new KryptonTextBox { Width = 180 };
        AppTheme.StyleTextBox(_txtSupplierRef);
        _txtSupplierRef.RightToLeft = RightToLeft.Yes;
        _txtNotes = new KryptonTextBox { Width = 220 };
        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;
        headerFlow.Controls.Add(WrapField("المورد", _cmbSupplier, 220));
        headerFlow.Controls.Add(btnQuickSupplier);
        headerFlow.Controls.Add(WrapField("رقم فاتورة المورد", _txtSupplierRef, 190));
        headerFlow.Controls.Add(WrapField("ملاحظات", _txtNotes, 225));
        headerCard.Controls.Add(headerFlow);

        var itemEntryCard = CreateFieldCard(fieldCardH);
        var itemFlow = CreateFieldFlow();
        _numQty = new KryptonNumericUpDown { Width = 90, Minimum = 1, Maximum = 100_000, Value = 10 };
        AppTheme.StyleNumeric(_numQty);
        _numUnitCost = new KryptonNumericUpDown { Width = 120, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numUnitCost);
        _numSalePrice = new KryptonNumericUpDown { Width = 110, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numSalePrice);
        _cmbMedicine = new KryptonComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        AppTheme.StyleCombo(_cmbMedicine);
        StyleArabicCombo(_cmbMedicine);
        AppTheme.StyleCombo(_cmbPackUnit);
        StyleArabicCombo(_cmbPackUnit);
        _cmbMedicine.SelectedIndexChanged += (_, _) => OnMedicineOrPackChanged(reloadUnits: true);
        _cmbPackUnit.SelectedIndexChanged += (_, _) => OnMedicineOrPackChanged(reloadUnits: false);
        var btnQuickMedicine = new KryptonButton { Text = "+ دواء", Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0) };
        AppTheme.StyleSecondaryButton(btnQuickMedicine, 9f);
        FitActionButton(btnQuickMedicine, actionBtnH, 90);
        btnQuickMedicine.Click += (_, _) => AddMedicineDialog();
        _txtBatchNumber = new KryptonTextBox { Width = 130, Text = $"B-{DateTime.Today:yyyyMM}" };
        AppTheme.StyleTextBox(_txtBatchNumber);
        _txtBatchNumber.RightToLeft = RightToLeft.Yes;
        _dtExpiry = new KryptonDateTimePicker { Width = 176, Format = DateTimePickerFormat.Short, Value = DateTime.Today.AddYears(1) };
        AppTheme.StyleDate(_dtExpiry);
        var btnAddLine = new KryptonButton { Text = "+ إضافة للفاتورة", Margin = new Padding(8, AppTheme.CaptionHeight(), 0, 0) };
        AppTheme.StylePrimaryButton(btnAddLine, 9.5f);
        FitActionButton(btnAddLine, actionBtnH, 150);
        btnAddLine.Click += (_, _) => AddDraftItem();
        itemFlow.Controls.Add(WrapField("الدواء", _cmbMedicine, 204));
        itemFlow.Controls.Add(btnQuickMedicine);
        itemFlow.Controls.Add(WrapField("رقم التشغيلة", _txtBatchNumber, 140));
        itemFlow.Controls.Add(WrapField("تاريخ الصلاحية", _dtExpiry, 188));
        itemFlow.Controls.Add(WrapField("العبوة", _cmbPackUnit, 140));
        itemFlow.Controls.Add(WrapField("الكمية", _numQty, 100));
        AppTheme.StyleSecondaryButton(_btnComposite, 9.5f);
        _btnComposite.Size = new Size(170, Math.Max(AppTheme.InputHeight(), 40));
        _btnComposite.StateCommon.Content.ShortText.Trim = PaletteTextTrim.Hide;
        _btnComposite.Click += (_, _) => EditComposite();
        itemFlow.Controls.Add(WrapField("الكمية المركّبة", _btnComposite, 180));
        itemFlow.Controls.Add(WrapField("تكلفة الوحدة", _numUnitCost, 140));
        itemFlow.Controls.Add(WrapField("سعر البيع", _numSalePrice, 120));
        itemFlow.Controls.Add(btnAddLine);
        itemEntryCard.Controls.Add(itemFlow);

        var paymentCard = CreateFieldCard(fieldCardH);
        var paymentFlow = CreateFieldFlow();
        _numDiscount = new KryptonNumericUpDown { Width = 120, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numDiscount);
        _numDiscount.ValueChanged += (_, _) => UpdatePaymentSummary();
        _numPaid = new KryptonNumericUpDown { Width = 120, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numPaid);
        _numPaid.ValueChanged += (_, _) => UpdatePaymentSummary();
        _cmbPaymentMethod = new KryptonComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbPaymentMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        AppTheme.StyleCombo(_cmbPaymentMethod);
        StyleArabicCombo(_cmbPaymentMethod);
        _cmbPaymentMethod.SelectedIndex = 0;
        _lblRemaining = new Label
        {
            Text = "\u200Fالمتبقي للمورد: 0.00",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            AutoSize = false,
            AutoEllipsis = false,
            BackColor = Color.White,
            Width = 340,
            Height = AppTheme.FieldStackHeight(),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Margin = new Padding(8, 0, 0, 0)
        };
        paymentFlow.Controls.Add(WrapField("خصم الفاتورة", _numDiscount, 150));
        paymentFlow.Controls.Add(WrapField("المبلغ المدفوع", _numPaid, 150));
        paymentFlow.Controls.Add(WrapField("طريقة الدفع", _cmbPaymentMethod, 160));
        paymentFlow.Controls.Add(_lblRemaining);
        paymentCard.Controls.Add(paymentFlow);

        // Stack form cards top-to-bottom via Dock.Top (last added = topmost).
        formStack.Controls.Add(paymentCard);
        formStack.Controls.Add(MakeVGap(formGap));
        formStack.Controls.Add(itemEntryCard);
        formStack.Controls.Add(MakeVGap(formGap));
        formStack.Controls.Add(headerCard);

        var draftCard = AppTheme.CreateCardPanel(new Padding(12));
        draftCard.Dock = DockStyle.Fill;
        draftCard.RightToLeft = RightToLeft.No;
        draftCard.Margin = new Padding(0, 8, 0, 0);

        var draftTitle = new Label
        {
            Text = "\u200Fأصناف فاتورة المشتريات",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 28,
            AutoEllipsis = false,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };

        _gridDraft = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridDraft);
        _gridDraft.ColumnHeadersVisible = true;
        _gridDraft.EnableHeadersVisualStyles = false;
        _gridDraft.Columns.Add("Medicine", "الدواء");
        _gridDraft.Columns.Add("Batch", "التشغيلة");
        _gridDraft.Columns.Add("Expiry", "الصلاحية");
        _gridDraft.Columns.Add("Qty", "الكمية");
        _gridDraft.Columns.Add("Unit", "العبوة");
        _gridDraft.Columns.Add("UnitCost", "تكلفة الوحدة");
        _gridDraft.Columns.Add("SalePrice", "سعر البيع");
        _gridDraft.Columns.Add("LineTotal", "الإجمالي");
        ApplyGridRtlAlignment(_gridDraft);

        var draftFooter = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            BackColor = Color.White,
            Padding = new Padding(4, 8, 4, 4),
            RightToLeft = RightToLeft.No
        };

        _lblDraftTotal = new Label
        {
            Text = "\u200Fإجمالي فاتورة المشتريات: 0.00",
            Font = AppTheme.FontBold(12f),
            ForeColor = AppTheme.PrimaryDark,
            AutoSize = false,
            AutoEllipsis = false,
            BackColor = Color.White,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };

        _btnSavePurchase = new KryptonButton { Text = "حفظ وتحديث المخزون", Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleSuccessButton(_btnSavePurchase, 10f);
        FitActionButton(_btnSavePurchase, actionBtnH, 200);
        _btnSavePurchase.Click += (_, _) => SavePurchaseInvoice();

        _btnRemoveDraft = new KryptonButton { Text = "حذف السطر", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
        AppTheme.StyleDangerButton(_btnRemoveDraft, 9f);
        FitActionButton(_btnRemoveDraft, actionBtnH, 110);
        _btnRemoveDraft.Click += (_, _) =>
        {
            if (_gridDraft.SelectedRows.Count == 0) return;
            var idx = _gridDraft.SelectedRows[0].Index;
            if (idx >= 0 && idx < _draftItems.Count)
            {
                _draftItems.RemoveAt(idx);
                RenderDraft();
            }
        };
        _gridDraft.SelectionChanged += (_, _) => UpdateDraftActionButtons();

        var footerActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.White,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0),
            Margin = new Padding(0),
            RightToLeft = RightToLeft.No
        };
        // RightToLeft flow: first added sits on the right (next to the total).
        footerActions.Controls.Add(_btnSavePurchase);
        footerActions.Controls.Add(_btnRemoveDraft);
        draftFooter.Controls.Add(_lblDraftTotal);
        draftFooter.Controls.Add(footerActions);

        draftCard.Controls.Add(_gridDraft);
        draftCard.Controls.Add(draftFooter);
        draftCard.Controls.Add(draftTitle);

        tabNew.Controls.Add(formStack, 0, 0);
        tabNew.Controls.Add(draftCard, 0, 1);

        // === TAB 2: Recent Purchases & Suppliers ===
        var tabHistory = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, Padding = new Padding(4), RightToLeft = RightToLeft.No };

        var historySplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes
        };
        historySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        historySplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

        var purchasesCard = AppTheme.CreateCardPanel(new Padding(12));
        purchasesCard.Dock = DockStyle.Fill;
        purchasesCard.Margin = new Padding(6, 0, 0, 0);
        purchasesCard.RightToLeft = RightToLeft.No;
        purchasesCard.Controls.Add(new Label
        {
            Text = "\u200Fأحدث فواتير المشتريات",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = Math.Max(36, AppTheme.CaptionHeight(11f) + 8),
            AutoEllipsis = false,
            TextAlign = ContentAlignment.TopRight,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true,
            Padding = new Padding(0, 4, 0, 4)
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
        ApplyGridRtlAlignment(_gridRecentPurchases);
        _gridRecentPurchases.CellDoubleClick += (_, _) => OpenSelectedPurchase();
        purchasesCard.Controls.Add(_gridRecentPurchases);
        _gridRecentPurchases.BringToFront();

        var suppliersCard = AppTheme.CreateCardPanel(new Padding(12));
        suppliersCard.Dock = DockStyle.Fill;
        suppliersCard.Margin = new Padding(0, 0, 6, 0);
        suppliersCard.RightToLeft = RightToLeft.No;

        var supTitle = new Label
        {
            Text = "\u200Fالموردون",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = Math.Max(36, AppTheme.CaptionHeight(11f) + 8),
            AutoEllipsis = false,
            TextAlign = ContentAlignment.TopRight,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true,
            BackColor = Color.White,
            Padding = new Padding(0, 4, 0, 4)
        };

        var btnMargin = new Padding(8, 0, 0, 0);
        var btnAddSup = new KryptonButton { Text = "إضافة مورد", Margin = btnMargin };
        AppTheme.StylePrimaryButton(btnAddSup, 10f);
        FitActionButton(btnAddSup, actionBtnH, 120);
        btnAddSup.Click += (_, _) => AddSupplierDialog();
        _btnDelSup = new KryptonButton { Text = "حذف", Enabled = false, Margin = btnMargin };
        AppTheme.StyleDangerButton(_btnDelSup, 10f);
        FitActionButton(_btnDelSup, actionBtnH, 90);
        _btnDelSup.Click += (_, _) => DeleteSelectedSupplier();

        var supActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RightToLeft = RightToLeft.No
        };
        // LTR + Dock.Right: last added = rightmost (إضافة مورد)
        supActions.Controls.Add(_btnDelSup);
        supActions.Controls.Add(btnAddSup);

        var supButtonsRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 8,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, 0, 0, 4)
        };
        supButtonsRow.Controls.Add(supActions);

        _gridSuppliers = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridSuppliers);
        _gridSuppliers.Columns.Add("Id", "Id");
        _gridSuppliers.Columns["Id"]!.Visible = false;
        _gridSuppliers.Columns.Add("Name", "اسم المورد");
        _gridSuppliers.Columns.Add("Phone", "الهاتف");
        _gridSuppliers.Columns.Add("Address", "العنوان");
        _gridSuppliers.Columns.Add("Balance", "الرصيد المستحق");
        ApplyGridRtlAlignment(_gridSuppliers);
        _gridSuppliers.SelectionChanged += (_, _) => UpdateSupplierActionButtons();

        suppliersCard.Controls.Add(_gridSuppliers);
        suppliersCard.Controls.Add(supButtonsRow);
        suppliersCard.Controls.Add(supTitle);

        historySplit.Controls.Add(purchasesCard, 0, 0);
        historySplit.Controls.Add(suppliersCard, 1, 0);
        tabHistory.Controls.Add(historySplit);

        // On shorter windows the form cards + draft grid do not fit: let the whole tab scroll
        // vertically instead of squeezing the grid and footer to nothing.
        const int draftMinH = 360;
        var tabNewScroll = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        tabNewScroll.AutoScrollMinSize = new Size(0, formStackH + draftMinH + tabNew.Padding.Vertical + 8);
        tabNewScroll.Controls.Add(tabNew);
        tabs.AddPage("فاتورة جديدة", tabNewScroll);
        tabs.AddPage("السجل والموردون", tabHistory);
        Controls.Add(tabs);
    }

    private static Panel CreateFieldCard(int height)
    {
        var card = AppTheme.CreateCardPanel(new Padding(12, 10, 12, 10));
        card.Dock = DockStyle.Top;
        card.Height = height;
        card.RightToLeft = RightToLeft.No;
        return card;
    }

    private static FlowLayoutPanel CreateFieldFlow()
    {
        return new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            AutoScroll = true,
            // Prefer horizontal scrollbar only; vertical overflow was painting captions into grey gaps.
            Padding = new Padding(0, 0, 0, 0)
        };
    }

    private static Panel MakeVGap(int height) =>
        new() { Dock = DockStyle.Top, Height = height, BackColor = AppTheme.CanvasBg };

    private static Panel WrapField(string label, Control ctrl, int width)
    {
        var inputH = AppTheme.InputHeight();
        // Date picker is intentionally taller; size the stack to the real control height.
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
            Size = new Size(panelW, captionH)
        };

        ctrl.Dock = DockStyle.None;
        ctrl.Location = new Point(0, captionH + 2);
        ctrl.Width = panelW - 4;

        p.Controls.Add(ctrl);
        p.Controls.Add(caption);
        return p;
    }

    private void UpdateDraftActionButtons()
    {
        _btnRemoveDraft.Enabled = _gridDraft.SelectedRows.Count > 0 && _draftItems.Count > 0;
    }

    private void UpdateSupplierActionButtons()
    {
        _btnDelSup.Enabled = _gridSuppliers.SelectedRows.Count > 0
            && !string.IsNullOrWhiteSpace(_gridSuppliers.SelectedRows[0].Cells["Id"].Value?.ToString());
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
            // Extra slack: Arabic MeasureText often underestimates Krypton glyph advance.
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
        btn.TextChanged += (_, _) => Apply();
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
                Money.Format(p.CollectibleRemainingMinor, cur),
                PurchaseReceivingRules.DescribePaymentStatus(p.PaymentStatus));
            _gridRecentPurchases.Rows[^1].Tag = p.Id;
        }

        _gridSuppliers.Rows.Clear();
        foreach (var s in _suppliers)
        {
            _gridSuppliers.Rows.Add(s.Id, s.Name, s.Phone ?? "-", s.Address ?? "-", Money.Format(s.BalanceMinor, cur));
        }

        AppTheme.FitArabicGridColumns(_gridRecentPurchases, maxColWidth: 280);
        AppTheme.FitArabicGridColumns(_gridSuppliers, maxColWidth: 320);

        RenderDraft();
        UpdateSupplierActionButtons();
    }

    private void OpenSelectedPurchase()
    {
        if (_gridRecentPurchases.SelectedRows.Count == 0) return;
        var purchaseId = _gridRecentPurchases.SelectedRows[0].Tag as string;
        if (string.IsNullOrWhiteSpace(purchaseId)) return;
        using var detail = new PurchaseDetailForm(_services, purchaseId);
        AppTheme.PolishText(detail);
        detail.ShowDialog(FindForm());
        RefreshData();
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
        OnMedicineOrPackChanged(reloadUnits: true);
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
            AppTheme.ShowRtlMessage(this,
                "لا توجد أدوية في الكتالوج. اضغط «+ دواء» لتسجيل دواء جديد، أو أضفه من شاشة الأدوية والمخزون.",
                "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var med = _medicines[_cmbMedicine.SelectedIndex];
        var (unitName, factor) = SelectedPackUnit();
        var item = new DraftPurchaseItem
        {
            MedicineId = med.Id,
            MedicineName = med.ArabicName,
            BatchNumber = string.IsNullOrWhiteSpace(_txtBatchNumber.Text) ? $"B-{DateTime.Today:yyyyMM}" : _txtBatchNumber.Text.Trim(),
            ExpiryDate = _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Quantity = (int)_numQty.Value,
            UnitCostMinor = Money.FromDecimal(_numUnitCost.Value),
            UnitSalePriceMinor = Money.FromDecimal(_numSalePrice.Value),
            PackagingUnitNameAr = unitName,
            PackagingFactor = factor
        };
        if (_composite is { Count: > 0 } parts && _compositeBaseQty > 0)
        {
            // Sent as the base quantity; the cost and sale price typed stay per the unit chosen in «العبوة».
            item.Quantity = _compositeBaseQty;
            item.PackagingUnitNameAr = BaseUnitName();
            item.PackagingFactor = 1;
            item.PriceUnitFactor = factor;
            item.PriceUnitName = unitName;
            item.Breakdown = parts;
        }
        _draftItems.Add(item);
        ClearComposite();

        RenderDraft();
    }

    /// <summary>Smallest sellable unit of the selected medicine (حبة, or e.g. باكت for a pack-only medicine).</summary>
    private string BaseUnitName() =>
        _packUnits.FirstOrDefault(u => u.FactorToBase == 1)?.UnitNameAr ?? PackagingUnitNames.Base;

    private void EditComposite()
    {
        if (_cmbMedicine.SelectedIndex < 0 || _cmbMedicine.SelectedIndex >= _medicines.Count)
            return;
        using var dlg = new CompositeQuantityForm(_packUnits.Select(u => (u.UnitNameAr, Math.Max(1, u.FactorToBase))), _composite);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
            return;
        SetComposite(dlg.Parts, dlg.BaseQuantity);
    }

    private void SetComposite(IReadOnlyList<PackagingBreakdownPart> parts, int baseQty)
    {
        if (parts.Count == 0 || baseQty <= 0)
        {
            ClearComposite();
            return;
        }
        _composite = parts;
        _compositeBaseQty = baseQty;
        var summary = CompositeSummary(parts, baseQty, BaseUnitName());
        _btnComposite.Values.Text = "\u200F" + PackagingUnitRules.FormatComposite(parts);
        _compositeTip.SetToolTip(_btnComposite, "\u200F" + summary);
        _numQty.Enabled = false;
    }

    private void ClearComposite()
    {
        _composite = null;
        _compositeBaseQty = 0;
        _btnComposite.Values.Text = "تحديد…";
        _compositeTip.SetToolTip(_btnComposite, "\u200Fأدخل كمية من أكثر من وحدة، مثل 2 كرتون + 3 باكت.");
        _numQty.Enabled = true;
    }

    public void SelectMedicineForTests(string medicineId) =>
        _cmbMedicine.SelectedIndex = _medicines.FindIndex(m => m.Id == medicineId);

    public void SelectPackUnitForTests(string unitName) =>
        _cmbPackUnit.SelectedIndex = _packUnits.FindIndex(u => u.UnitNameAr == unitName);

    public void SetUnitCostForTests(decimal cost) => _numUnitCost.Value = cost;

    /// <summary>Applies a mixed quantity as the composite dialog would; an empty list clears it.</summary>
    public void SetCompositeForTests(IReadOnlyList<(string Unit, int Quantity)> parts)
    {
        var resolved = parts.Where(p => p.Quantity > 0)
            .Select(p => new PackagingBreakdownPart(p.Unit, _packUnits.Single(u => u.UnitNameAr == p.Unit).FactorToBase, p.Quantity))
            .ToList();
        SetComposite(resolved, PackagingUnitRules.CompositeToBase(resolved.Select(p => (p.Quantity, p.FactorToBase))));
    }

    public void AddDraftItemForTests() => AddDraftItem();

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> PackUnitNamesForTests => _packUnits.Select(u => u.UnitNameAr).ToList();

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<PurchaseCreateItemRequest> DraftRequestsForTests => _draftItems.Select(d => d.ToRequest()).ToList();

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public long DraftSubtotalForTests => DraftSubtotal();

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string CompositeButtonTextForTests => _btnComposite.Values.Text.Replace("\u200F", "", StringComparison.Ordinal);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool QuantityFieldEnabledForTests => _numQty.Enabled;

    public string DraftCellForTests(int row, string column) =>
        Convert.ToString(_gridDraft.Rows[row].Cells[column].Value, CultureInfo.InvariantCulture)?.Replace("\u200F", "", StringComparison.Ordinal) ?? "";

    private static string CompositeSummary(IReadOnlyList<PackagingBreakdownPart> parts, int baseQty, string baseName) =>
        $"{PackagingUnitRules.FormatComposite(parts)} = {baseQty} {baseName}";

    private void OnMedicineOrPackChanged(bool reloadUnits)
    {
        if (_cmbMedicine.SelectedIndex < 0 || _cmbMedicine.SelectedIndex >= _medicines.Count)
            return;

        var med = _medicines[_cmbMedicine.SelectedIndex];
        if (reloadUnits)
        {
            ReloadPackUnits(med.Id);
            ClearComposite();
        }

        var (_, factor) = SelectedPackUnit();
        // Prices in UI are per chosen packaging unit; catalog stores per-base.
        _numUnitCost.Value = Money.ToDecimal(med.DefaultPurchasePriceMinor * (long)factor);
        _numSalePrice.Value = Money.ToDecimal(med.SalePriceMinor * (long)factor);
    }

    private void ReloadPackUnits(string medicineId)
    {
        _packUnits = _services.MedicineUnits.ListForMedicine(medicineId).ToList();
        if (_packUnits.Count == 0)
        {
            _services.MedicineUnits.EnsureBaseUnit(medicineId, _services.RequireUserId());
            _packUnits = _services.MedicineUnits.ListForMedicine(medicineId).ToList();
        }

        // A medicine sold only by the pack offers its own base name instead of حبة.
        _packUnits = PackagingUnitRules.SelectableUnits(_packUnits).ToList();
        _cmbPackUnit.Items.Clear();
        foreach (var u in _packUnits)
            _cmbPackUnit.Items.Add($"{u.UnitNameAr} = {u.FactorToBase}");
        if (_cmbPackUnit.Items.Count == 0)
            _cmbPackUnit.Items.Add("حبة = 1");
        _cmbPackUnit.SelectedIndex = 0;
    }

    private (string Name, int Factor) SelectedPackUnit()
    {
        if (_cmbPackUnit.SelectedIndex >= 0 && _cmbPackUnit.SelectedIndex < _packUnits.Count)
        {
            var u = _packUnits[_cmbPackUnit.SelectedIndex];
            return (u.UnitNameAr, Math.Max(1, u.FactorToBase));
        }

        return ("حبة", 1);
    }

    private void RenderDraft()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _gridDraft.Rows.Clear();
        foreach (var item in _draftItems)
        {
            var mixed = item.Breakdown is { Count: > 0 };
            var index = _gridDraft.Rows.Add(
                item.MedicineName,
                item.BatchNumber,
                item.ExpiryDate,
                mixed ? "\u200F" + CompositeSummary(item.Breakdown!, item.Quantity, item.PackagingUnitNameAr) : item.Quantity,
                mixed ? "\u200Fمركّبة" : item.PackagingUnitNameAr,
                mixed ? $"\u200F{Money.Format(item.UnitCostMinor, cur)} / {item.PriceUnitName}" : Money.Format(item.UnitCostMinor, cur),
                mixed ? $"\u200F{Money.Format(item.UnitSalePriceMinor, cur)} / {item.PriceUnitName}" : Money.Format(item.UnitSalePriceMinor, cur),
                Money.Format(item.LineTotalMinor, cur));
            if (mixed)
                _gridDraft.Rows[index].Cells["Qty"].ToolTipText = "\u200F" + CompositeSummary(item.Breakdown!, item.Quantity, item.PackagingUnitNameAr);
        }
        _lblDraftTotal.Text = $"\u200Fإجمالي فاتورة المشتريات: {Money.Format(DraftSubtotal(), cur)}";
        AppTheme.FitArabicGridColumns(_gridDraft, maxColWidth: 300);
        UpdatePaymentSummary();
        UpdateDraftActionButtons();
    }

    private void UpdatePaymentSummary()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var subtotal = DraftSubtotal();
        try
        {
            var totals = PurchaseReceivingRules.ComputeTotals(
                subtotal,
                Money.FromDecimal(_numDiscount.Value),
                Money.FromDecimal(_numPaid.Value));
            // Keep amount then status (LTR mark avoids Arabic reshaping reversing the clause order).
            _lblRemaining.Text =
                $"\u200Fالمتبقي للمورد: {Money.Format(totals.RemainingMinor, cur)}" +
                $"  —  {PurchaseReceivingRules.DescribePaymentStatus(totals.PaymentStatus)}";
            _lblRemaining.ForeColor = AppTheme.PrimaryDark;
        }
        catch (ArgumentException ex)
        {
            _lblRemaining.Text = "\u200F" + ex.Message;
            _lblRemaining.ForeColor = AppTheme.Danger;
        }
    }

    /// <summary>Same subtotal the repository stores (entered cost × entered quantity), so totals shown here match the saved invoice.</summary>
    private long DraftSubtotal()
    {
        try
        {
            return PurchaseReceivingRules.ComputeSubtotal(_draftItems.Select(d => d.ToRequest()));
        }
        catch (ArgumentException)
        {
            return _draftItems.Sum(i => i.LineTotalMinor);
        }
    }

    private void SavePurchaseInvoice()
    {
        if (_saving) return;

        if (_draftItems.Count == 0)
        {
            AppTheme.ShowRtlMessage(this, "أضف صنفاً واحداً على الأقل قبل الحفظ.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var supplier = _cmbSupplier.SelectedIndex > 0 && _cmbSupplier.SelectedIndex <= _suppliers.Count
            ? _suppliers[_cmbSupplier.SelectedIndex - 1]
            : null;
        var subtotal = DraftSubtotal();
        var discount = Money.FromDecimal(_numDiscount.Value);
        var manualPaid = Money.FromDecimal(_numPaid.Value);
        try
        {
            PurchaseReceivingRules.ComputeTotals(subtotal, discount, 0);
        }
        catch (ArgumentException ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        PurchasePaymentMode paymentMode;
        using (var decision = new PurchasePaymentDecisionForm(
                   subtotal, discount, manualPaid, supplier?.Name,
                   _cmbPaymentMethod.SelectedItem?.ToString() ?? "نقدي",
                   _services.CurrentSettings.CurrencySymbol))
        {
            AppTheme.PolishText(decision);
            // Cancel / Esc: nothing saved and the idempotency key stays the same.
            if (decision.ShowDialog(FindForm()) != DialogResult.OK || decision.SelectedMode is not { } mode)
                return;
            paymentMode = mode;
        }

        try
        {
            _saving = true;
            _btnSavePurchase.Enabled = false;

            var supplierId = supplier?.Id;
            var previewTotals = PurchaseReceivingRules.ComputeTotals(
                subtotal,
                discount,
                PurchaseReceivingRules.ResolvePaidAmount(paymentMode, subtotal, discount, manualPaid));
            PurchaseReceivingRules.ValidateSupplierForBalance(supplierId, previewTotals.RemainingMinor);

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
                RecordedByUserId = _services.RequireUserId(),
                DiscountMinor = discount,
                PaidAmountMinor = manualPaid,
                PaymentMode = paymentMode,
                PaymentMethod = paymentMethod,
                ClientRequestId = _clientRequestId,
                Items = _draftItems.Select(d => d.ToRequest()).ToList()
            });

            _services.SyncCoordinator.NotifyLocalChange();

            var cur = _services.CurrentSettings.CurrencySymbol;
            AppTheme.ShowRtlMessage(this,
                $"تم حفظ فاتورة المشتريات رقم {purchase.InvoiceNumber}.\n" +
                $"الصافي: {Money.Format(purchase.TotalCostMinor, cur)}\n" +
                $"المدفوع: {Money.Format(purchase.PaidAmountMinor, cur)}\n" +
                $"المتبقي: {Money.Format(purchase.RemainingMinor, cur)} ({PurchaseReceivingRules.DescribePaymentStatus(purchase.PaymentStatus)})\n" +
                "تم تحديث أرصدة المخزون بنجاح.",
                "تم الحفظ", MessageBoxButtons.OK, MessageBoxIcon.Information);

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
            AppTheme.ShowRtlMessage(this, ex.Message, "خطأ", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _saving = false;
            _btnSavePurchase.Enabled = true;
        }
    }

    private void AddSupplierDialog()
    {
        using var dlg = new SupplierEditorForm(_services);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK || dlg.SavedSupplier is null)
            return;

        _services.SyncCoordinator.NotifyLocalChange();
        RefreshData();

        var idx = _suppliers.FindIndex(s => s.Id == dlg.SavedSupplier.Id);
        if (idx >= 0)
            _cmbSupplier.SelectedIndex = idx + 1;
    }

    private void DeleteSelectedSupplier()
    {
        if (_gridSuppliers.SelectedRows.Count == 0) return;
        var id = _gridSuppliers.SelectedRows[0].Cells["Id"].Value?.ToString();
        if (string.IsNullOrWhiteSpace(id)) return;

        if (AppTheme.ShowRtlMessage(this, "هل تريد حذف المورد المحدد؟", "تأكيد",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _services.Suppliers.SoftDelete(id, _services.RequireUserId());
        _services.SyncCoordinator.NotifyLocalChange();
        RefreshData();
    }
}
