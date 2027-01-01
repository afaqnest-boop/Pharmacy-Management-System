using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed partial class PurchasesControl : UserControl, IRefreshableScreen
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
        /// <summary>Given free by the supplier on top of <see cref="Quantity"/>, counted in <see cref="FreeUnitFactor"/>.</summary>
        public int FreeQuantity { get; set; }
        public int FreeUnitFactor { get; set; } = 1;
        public string BaseUnitName { get; set; } = "حبة";

        public PurchaseCreateItemRequest ToRequest() => new()
        {
            MedicineId = MedicineId,
            BatchNumber = BatchNumber,
            ExpiryDate = ExpiryDate,
            Quantity = Quantity,
            FreeQuantity = FreeQuantity,
            FreeUnitFactor = FreeUnitFactor,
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
    private readonly WesternDateField _dtExpiry;
    private readonly KryptonNumericUpDown _numQty;
    /// <summary>Free goods from the supplier, counted in the unit chosen in «العبوة».</summary>
    private readonly KryptonNumericUpDown _numFree;
    /// <summary>Free quantity in base units when the line being edited holds one the chosen unit cannot express.</summary>
    private int? _exactFreeBase;
    /// <summary>Trailing RLM keeps the ellipsis after the word (visual left) inside the button's LTR layout.</summary>
    private const string CompositePickText = "\u200Fتحديد…\u200F";
    private readonly KryptonButton _btnComposite = new() { Text = CompositePickText };
    /// <summary>Under the entry rows: which quantity the next «إضافة» uses, and non-blocking cost warnings.</summary>
    private readonly Label _lblEntryStatus;
    private string? _lastAddWarning;
    private readonly ToolTip _compositeTip = new();
    /// <summary>Mixed quantity for the line being entered; null = the plain «الكمية» field is used.</summary>
    private IReadOnlyList<PackagingBreakdownPart>? _composite;
    private int _compositeBaseQty;
    private readonly KryptonNumericUpDown _numUnitCost;
    private readonly KryptonNumericUpDown _numSalePrice;
    private readonly Label _lblSalePrice;
    /// <summary>Invoice currency: costs, discount and paid amount are in it; sale prices stay in the base currency.</summary>
    private readonly KryptonComboBox _cmbCurrency = new();
    private readonly KryptonNumericUpDown _numRate = ExchangeUi.RateBox();
    private readonly ExchangeFields _exchange;
    private readonly ExchangeBar _exchangeBar;
    private readonly Panel _rateCell;
    private readonly List<(Label Label, string Text)> _currencyCaptions = [];
    private IReadOnlyList<CurrencyOption> _currencies = [];
    private bool _fillingAccounts;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly KryptonNumericUpDown _numPaid;
    private readonly KryptonComboBox _cmbPaymentMethod;
    private readonly KryptonComboBox _cmbAccount = new() { Width = 180, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
    private readonly Label _lblAccountHint = new()
    {
        Text = "\u200Fيظهر عند إدخال مبلغ مدفوع",
        ForeColor = AppTheme.TextMuted,
        BackColor = Color.White,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No
    };
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly Label _lblRemaining;
    private readonly KryptonDataGridView _gridDraft;
    private readonly Label _lblDraftTotal;
    private readonly KryptonButton _btnSavePurchase;
    private readonly KryptonButton _btnRemoveDraft;

    private readonly PurchaseLogPanel _log;
    private CapturedGridPager _draftPager = null!;

    public PurchasesControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        var tabs = _tabs = new PharmacyTabHost { Dock = DockStyle.Fill };

        // === TAB 1: New Purchase Invoice ===
        // Follows the paper invoice: supplier, item entry, the items, then payment. Total and save stay pinned below.
        var tabNew = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(4),
            RightToLeft = RightToLeft.No
        };
        const int formGap = 8;
        const int fieldRowGap = 6;

        tabNew.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var formStack = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };

        // Editable combo: typing filters the list (match anywhere in the name) and the list drops down.
        _cmbSupplier = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        AppTheme.StyleCombo(_cmbSupplier);
        StyleArabicCombo(_cmbSupplier);
        var noSupplierW = MeasureCaption(NoSupplierText) + 56;
        _cmbSupplier.MinimumSize = new Size(noSupplierW, 0);
        _cmbSupplier.DropDownWidth = Math.Max(noSupplierW, 260);
        _cmbSupplier.TextUpdate += (_, _) => OnSupplierTextTyped();
        _cmbSupplier.Enter += (_, _) => BeginInvoke(() =>
        {
            if (_cmbSupplier.Focused && IsNoSupplierText(_cmbSupplier.Text)) _cmbSupplier.SelectAll();
        });
        _cmbSupplier.Leave += (_, _) => CommitSupplierText();
        var btnQuickSupplier = new KryptonButton { Text = "+ مورد جديد" };
        AppTheme.StyleSecondaryButton(btnQuickSupplier, 9f);
        FitActionButton(btnQuickSupplier, actionBtnH, 110);
        btnQuickSupplier.Click += (_, _) => AddSupplierDialog();
        _txtSupplierRef = new KryptonTextBox();
        AppTheme.StyleTextBox(_txtSupplierRef);
        _txtSupplierRef.RightToLeft = RightToLeft.Yes;
        _txtNotes = new KryptonTextBox();
        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;

        _exchange = new ExchangeFields(services.CurrentSettings.CurrencySymbol, currency =>
            _numRate.Value > 0 && ExchangeRules.SameCurrency(currency, InvoiceCurrency) ? _numRate.Value : services.FinancialAccounts.LastRate(currency));
        _exchangeBar = new ExchangeBar(_exchange, "الخارج من الحساب");
        AppTheme.StyleCombo(_cmbCurrency);
        StyleArabicCombo(_cmbCurrency);
        FillCurrencyList();
        _cmbCurrency.SelectedIndexChanged += (_, _) => ApplyInvoiceCurrency();
        _numRate.ValueChanged += (_, _) =>
        {
            if (_numUnitCost.Value == 0)
                SuggestUnitCost();
            if (_exchange.Needed && _numRate.Value > 0)
                _exchange.Rebind();
            UpdateEntryStatus();
            UpdatePaymentSummary();
        };

        var headerGrid = CreateFieldGrid(1,
            new ColumnStyle(SizeType.Percent, 43f),
            new ColumnStyle(SizeType.Percent, 19f),
            new ColumnStyle(SizeType.Percent, 22f),
            new ColumnStyle(SizeType.Percent, 16f));
        headerGrid.Controls.Add(FieldCell("المورد", _cmbSupplier, btnQuickSupplier), 0, 0);
        headerGrid.Controls.Add(FieldCell("رقم فاتورة المورد", _txtSupplierRef), 1, 0);
        headerGrid.Controls.Add(FieldCell("عملة الفاتورة", _cmbCurrency), 2, 0);
        _rateCell = FieldCell("سعر الصرف", _numRate);
        _rateCell.Visible = false;
        headerGrid.Controls.Add(_rateCell, 3, 0);

        // Zero is for a line of free goods alone.
        _numQty = new KryptonNumericUpDown { Width = 90, Minimum = 0, Maximum = 100_000, Value = 10 };
        AppTheme.StyleNumeric(_numQty);
        _numFree = new KryptonNumericUpDown { Width = 90, Minimum = 0, Maximum = 100_000 };
        AppTheme.StyleNumeric(_numFree);
        _numUnitCost = new KryptonNumericUpDown { Width = 120, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numUnitCost);
        _numSalePrice = new KryptonNumericUpDown { Width = 110, DecimalPlaces = 2, Minimum = 0, Maximum = 1_000_000m };
        AppTheme.StyleNumeric(_numSalePrice);
        // Searchable like the supplier box: typing narrows the list (name, strength, scientific name or barcode).
        _cmbMedicine = new KryptonComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDown };
        AppTheme.StyleCombo(_cmbMedicine);
        StyleArabicCombo(_cmbMedicine);
        _cmbMedicine.DropDownWidth = 360;
        _cmbMedicine.TextUpdate += (_, _) => OnMedicineTextTyped();
        _cmbMedicine.Leave += (_, _) => CommitMedicineText();
        _cmbMedicine.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            CommitMedicineText();
            e.Handled = e.SuppressKeyPress = true;
        };
        _cmbMedicine.Enter += (_, _) => BeginInvoke(() =>
        {
            if (_cmbMedicine.Focused) _cmbMedicine.SelectAll();
        });
        AppTheme.StyleCombo(_cmbPackUnit);
        StyleArabicCombo(_cmbPackUnit);
        _cmbMedicine.SelectedIndexChanged += (_, _) =>
        {
            if (!_fillingMedicines) OnMedicineOrPackChanged(reloadUnits: true);
        };
        _cmbPackUnit.SelectedIndexChanged += (_, _) => OnMedicineOrPackChanged(reloadUnits: false);
        var btnQuickMedicine = new KryptonButton { Text = "+ دواء" };
        AppTheme.StyleSecondaryButton(btnQuickMedicine, 9f);
        FitActionButton(btnQuickMedicine, actionBtnH, 90);
        btnQuickMedicine.Click += (_, _) => AddMedicineDialog();
        _txtBatchNumber = new KryptonTextBox { Width = 130, Text = $"B-{DateTime.Today:yyyyMM}" };
        AppTheme.StyleTextBox(_txtBatchNumber);
        _txtBatchNumber.RightToLeft = RightToLeft.Yes;
        _dtExpiry = new WesternDateField { Value = DateTime.Today.AddYears(1) };
        AppTheme.StylePrimaryButton(_btnAddLine, 9.5f);
        FitActionButton(_btnAddLine, actionBtnH, 150);
        _btnAddLine.Click += (_, _) => AddDraftItem();
        AppTheme.StyleSecondaryButton(_btnComposite, 9.5f);
        _btnComposite.Height = Math.Max(AppTheme.InputHeight(), 40);
        // Hide blanked the whole label once a long mix no longer fit; the full mix is in the status line and tooltip.
        foreach (var content in new[]
                 {
                     _btnComposite.StateCommon.Content, _btnComposite.StateNormal.Content, _btnComposite.StateTracking.Content,
                     _btnComposite.StatePressed.Content, _btnComposite.StateDisabled.Content,
                     _btnComposite.OverrideDefault.Content, _btnComposite.OverrideFocus.Content
                 })
        {
            content.ShortText.Trim = PaletteTextTrim.EllipsisCharacter;
            content.ShortText.MultiLine = InheritBool.False;
        }
        _btnComposite.Click += (_, _) => EditComposite();

        // Six input columns (the last also holds the wider date picker), then a fixed one (leftmost in RTL) for the add button.
        var itemGrid = CreateFieldGrid(3,
            new ColumnStyle(SizeType.Percent, 16f),
            new ColumnStyle(SizeType.Percent, 15f),
            new ColumnStyle(SizeType.Percent, 16f),
            new ColumnStyle(SizeType.Percent, 15f),
            new ColumnStyle(SizeType.Percent, 16f),
            new ColumnStyle(SizeType.Percent, 22f),
            new ColumnStyle(SizeType.Absolute, _btnAddLine.MinimumSize.Width + 8));
        var medicineCell = FieldCell("الدواء", _cmbMedicine, btnQuickMedicine);
        itemGrid.Controls.Add(medicineCell, 0, 0);
        itemGrid.SetColumnSpan(medicineCell, 3);
        var batchCell = FieldCell("رقم التشغيلة", _txtBatchNumber);
        itemGrid.Controls.Add(batchCell, 3, 0);
        itemGrid.SetColumnSpan(batchCell, 2);
        itemGrid.Controls.Add(FieldCell("تاريخ الصلاحية", _dtExpiry), 5, 0);
        itemGrid.Controls.Add(FieldCell("العبوة", _cmbPackUnit), 0, 1);
        itemGrid.Controls.Add(FieldCell("كمية الشراء", _numQty), 1, 1);
        itemGrid.Controls.Add(FieldCell("الكمية المركّبة", _btnComposite), 2, 1);
        itemGrid.Controls.Add(FieldCell("كمية مجانية", _numFree), 3, 1);
        itemGrid.Controls.Add(CurrencyCell("تكلفة الوحدة", _numUnitCost), 4, 1);
        var salePriceCell = FieldCell("سعر البيع", _numSalePrice);
        _lblSalePrice = salePriceCell.Controls.OfType<Label>().First();
        itemGrid.Controls.Add(salePriceCell, 5, 1);
        itemGrid.Controls.Add(FieldCell("", _btnAddLine), 6, 1);
        _lblEntryStatus = new Label
        {
            Dock = DockStyle.Fill,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextMuted,
            AutoSize = false,
            // Long medicine / unit names: one line with an ellipsis; the label's own tooltip shows the full text.
            AutoEllipsis = true,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Margin = new Padding(6, 0, 6, 0)
        };
        itemGrid.Controls.Add(_lblEntryStatus, 0, 2);
        itemGrid.SetColumnSpan(_lblEntryStatus, 7);
        _numQty.ValueChanged += (_, _) => OnEntryInputChanged();
        _numFree.ValueChanged += (_, _) =>
        {
            _exactFreeBase = null;
            OnEntryInputChanged();
        };
        _numUnitCost.ValueChanged += (_, _) => OnEntryInputChanged();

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
        AppTheme.FitCombo(_cmbPaymentMethod);
        _cmbPaymentMethod.SelectedIndexChanged += (_, _) => RefreshAccounts();
        AppTheme.StyleCombo(_cmbAccount);
        StyleArabicCombo(_cmbAccount);
        _cmbAccount.SelectedIndexChanged += (_, _) => UpdateExchange(Money.FromDecimal(_numPaid.Value));
        _lblRemaining = new Label
        {
            Text = RtlLine("المتبقي للمورد:"),
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            AutoSize = false,
            AutoEllipsis = false,
            BackColor = Color.White,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };
        var paymentGrid = CreateFieldGrid(2,
            new ColumnStyle(SizeType.Absolute, 200f),
            new ColumnStyle(SizeType.Absolute, 215f),
            new ColumnStyle(SizeType.Absolute, _cmbPaymentMethod.MinimumSize.Width + 12),
            new ColumnStyle(SizeType.Percent, 100f));
        paymentGrid.Controls.Add(CurrencyCell("خصم الفاتورة", _numDiscount), 0, 0);
        paymentGrid.Controls.Add(CurrencyCell("المبلغ المدفوع", _numPaid), 1, 0);
        paymentGrid.Controls.Add(FieldCell("طريقة الدفع", _cmbPaymentMethod), 2, 0);
        paymentGrid.Controls.Add(FieldCell("ملاحظات", _txtNotes), 3, 0);
        var accountCell = FieldCell("الحساب المالي", _cmbAccount);
        _lblAccountHint.Font = AppTheme.FontRegular(10.5f);
        _cmbAccount.Parent!.Controls.Add(_lblAccountHint);
        paymentGrid.Controls.Add(accountCell, 0, 1);
        paymentGrid.SetColumnSpan(accountCell, 2);
        var accountNotes = new Panel { Height = AppTheme.InputHeight(), BackColor = Color.White };
        accountNotes.Controls.Add(_lblAccountIssue);
        accountNotes.Controls.Add(_exchangeBar);
        var accountIssueCell = FieldCell("", accountNotes);
        paymentGrid.Controls.Add(accountIssueCell, 2, 1);
        paymentGrid.SetColumnSpan(accountIssueCell, 2);

        var fieldRowH = new[] { headerGrid, itemGrid, paymentGrid }
            .SelectMany(g => g.Controls.Cast<Control>())
            .Max(c => c.Controls.Cast<Control>().Sum(part => part.Height)) + 4;
        SetFieldRowHeights(headerGrid, fieldRowH, fieldRowGap);
        SetFieldRowHeights(itemGrid, fieldRowH, fieldRowGap);
        itemGrid.RowStyles[2].Height = AppTheme.CaptionHeight(10f) + 4;
        SetFieldRowHeights(paymentGrid, fieldRowH, fieldRowGap);
        _fieldGrids = [headerGrid, itemGrid, paymentGrid];

        var headerCard = CreateFieldCard(headerGrid);
        var itemEntryCard = CreateFieldCard(itemGrid);
        var paymentCard = CreateFieldCard(paymentGrid);
        var formStackH = headerCard.Height + itemEntryCard.Height + formGap;
        tabNew.RowStyles.Add(new RowStyle(SizeType.Absolute, formStackH));
        tabNew.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        tabNew.RowStyles.Add(new RowStyle(SizeType.Absolute, paymentCard.Height + formGap));
        paymentCard.Dock = DockStyle.Fill;
        paymentCard.Margin = new Padding(0, formGap, 0, 0);

        // Stack form cards top-to-bottom via Dock.Top (last added = topmost).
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
            Dock = DockStyle.Fill,
            AutoEllipsis = false,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };

        _gridDraft = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridDraft);
        _gridDraft.ColumnHeadersVisible = true;
        _gridDraft.EnableHeadersVisualStyles = false;
        AppTheme.AddRowNumberColumn(_gridDraft);
        _gridDraft.Columns.Add("Medicine", "الدواء");
        _gridDraft.Columns.Add("Batch", "التشغيلة");
        _gridDraft.Columns.Add("Expiry", "الصلاحية");
        _gridDraft.Columns.Add("Qty", "الكمية");
        _gridDraft.Columns.Add("Unit", "العبوة");
        _gridDraft.Columns.Add("Free", "المجاني");
        _gridDraft.Columns.Add("Received", "إجمالي المستلم");
        _gridDraft.Columns.Add("UnitCost", "تكلفة الوحدة");
        _gridDraft.Columns.Add("SalePrice", "سعر البيع");
        _gridDraft.Columns.Add("LineTotal", "الإجمالي");
        ApplyGridRtlAlignment(_gridDraft);
        PopupStyle.PrepareGrid(_gridDraft, openOnDoubleClick: true);

        var draftFooter = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = actionBtnH + 20,
            BackColor = Color.White,
            Padding = new Padding(12, 10, 12, 10),
            RightToLeft = RightToLeft.No
        };

        _lblDraftTotal = new Label
        {
            Text = RtlLine("إجمالي الفاتورة: 0.00"),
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
            var idx = _draftPager.AbsoluteIndex(_gridDraft.SelectedRows[0].Index);
            if (idx >= 0 && idx < _draftItems.Count)
            {
                if (ReferenceEquals(_draftItems[idx], _editingLine))
                    EndLineEdit();
                _draftItems.RemoveAt(idx);
                RenderDraft();
            }
        };
        AppTheme.StyleSecondaryButton(_btnEditDraft, 9f);
        FitActionButton(_btnEditDraft, actionBtnH, 130);
        _btnEditDraft.Click += (_, _) => ToggleLineEdit();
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
        footerActions.Controls.Add(_btnSavePurchase);
        var totals = CreateFieldGrid(1, new ColumnStyle(SizeType.Percent, 50f), new ColumnStyle(SizeType.Percent, 50f));
        totals.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        totals.Controls.Add(_lblDraftTotal, 0, 0);
        totals.Controls.Add(_lblRemaining, 1, 0);
        draftFooter.Controls.Add(totals);
        draftFooter.Controls.Add(footerActions);

        var draftHeader = new Panel { Dock = DockStyle.Top, Height = actionBtnH + 6, Padding = new Padding(0, 0, 0, 6), BackColor = Color.White, RightToLeft = RightToLeft.No };
        _btnRemoveDraft.Dock = DockStyle.Left;
        draftHeader.Controls.Add(draftTitle);
        _btnEditDraft.Dock = DockStyle.Left;
        draftHeader.Controls.Add(_btnEditDraft);
        draftHeader.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 8, BackColor = Color.White });
        draftHeader.Controls.Add(_btnRemoveDraft);

        draftCard.Controls.Add(_gridDraft);
        _draftPager = CapturedGridPager.Attach(draftCard, _gridDraft);
        draftCard.Controls.Add(draftHeader);

        tabNew.Controls.Add(formStack, 0, 0);
        tabNew.Controls.Add(draftCard, 0, 1);
        tabNew.Controls.Add(paymentCard, 0, 2);

        // === TAB 2: Invoice log ===
        _log = new PurchaseLogPanel(services);
        _log.OpenRequested += OpenPurchase;

        // On shorter windows the form cards + draft grid do not fit: let the whole tab scroll
        // vertically instead of squeezing the grid and footer to nothing.
        const int draftMinH = 280;
        var tabNewPage = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        tabNewPage.Controls.Add(tabNew);
        tabNewPage.Controls.Add(draftFooter);
        BuildCorrectionBar(actionBtnH);
        tabNewPage.Controls.Add(_correctionBar);
        var tabNewScroll = GridPageScrollHost.Wrap(tabNewPage, [draftFooter, _correctionBar], _gridDraft);
        tabNewScroll.MinimumContentHeight = formStackH + draftMinH + paymentCard.Height + formGap + tabNew.Padding.Vertical + 8;
        tabs.AddPage("فاتورة جديدة", tabNewPage);
        tabs.AddPage("سجل الفواتير", _log);
        Controls.Add(tabs);
        RefreshAccounts();
    }

    private const string NoSupplierText = "-- بدون مورد محدد --";

    private sealed record SupplierChoice(Supplier? Supplier, string Text)
    {
        public override string ToString() => Text;
    }

    private List<SupplierChoice> _supplierChoices = [];
    private bool _fillingSuppliers;

    private static bool IsNoSupplierText(string? text) =>
        string.Equals(text?.Trim(), NoSupplierText, StringComparison.Ordinal);

    private void FillSupplierItems(IReadOnlyList<SupplierChoice> choices)
    {
        _fillingSuppliers = true;
        try
        {
            _cmbSupplier.BeginUpdate();
            _cmbSupplier.Items.Clear();
            foreach (var c in choices) _cmbSupplier.Items.Add(c);
            _cmbSupplier.EndUpdate();
        }
        finally
        {
            _fillingSuppliers = false;
        }
    }

    /// <summary>Narrows the drop-down to suppliers whose name contains what was typed, and opens it.</summary>
    private void OnSupplierTextTyped()
    {
        if (_fillingSuppliers) return;
        var typed = _cmbSupplier.Text;
        var caret = _cmbSupplier.SelectionStart;
        var query = typed.Trim();

        var matches = query.Length == 0
            ? _supplierChoices
            : _supplierChoices
                .Where(c => c.Supplier is not null && (
                    c.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    HumanIdRules.MatchesCode(c.Supplier.Code, query, HumanIdRules.SupplierPrefix)))
                .ToList();

        FillSupplierItems(matches);
        // Refilling items resets the edit box: put back exactly what the user typed.
        _fillingSuppliers = true;
        try
        {
            _cmbSupplier.Text = typed;
            _cmbSupplier.SelectionStart = Math.Min(caret, typed.Length);
            _cmbSupplier.SelectionLength = 0;
        }
        finally
        {
            _fillingSuppliers = false;
        }

        if (_cmbSupplier.Focused && matches.Count > 0)
        {
            Cursor.Current = Cursors.Default;
            _cmbSupplier.DroppedDown = true;
        }
    }

    /// <summary>Resolves the typed text to a supplier: empty / the placeholder = none; otherwise an exact name match.</summary>
    private bool TryResolveSupplier(out Supplier? supplier)
    {
        supplier = null;
        if (_cmbSupplier.SelectedItem is SupplierChoice picked
            && string.Equals(picked.Text, _cmbSupplier.Text, StringComparison.CurrentCulture))
        {
            supplier = picked.Supplier;
            return true;
        }

        var text = _cmbSupplier.Text.Trim();
        if (text.Length == 0 || IsNoSupplierText(text)) return true;

        var match = _supplierChoices.FirstOrDefault(c =>
            c.Supplier is not null && string.Equals(c.Text.Trim(), text, StringComparison.CurrentCultureIgnoreCase));
        if (match is null)
        {
            var codeMatches = _supplierChoices
                .Where(c => c.Supplier is not null && HumanIdRules.MatchesCode(c.Supplier.Code, text, HumanIdRules.SupplierPrefix))
                .Take(2)
                .ToList();
            if (codeMatches.Count == 1)
                match = codeMatches[0];
        }
        supplier = match?.Supplier;
        return match is not null;
    }

    /// <summary>On leaving the box: restore the full list and normalise empty text / exact names to a real selection.</summary>
    private void CommitSupplierText()
    {
        if (_supplierChoices.Count == 0) return;
        var typed = _cmbSupplier.Text;
        var resolved = TryResolveSupplier(out var supplier);
        _cmbSupplier.DroppedDown = false;
        FillSupplierItems(_supplierChoices);
        if (resolved)
            _cmbSupplier.SelectedItem = _supplierChoices.First(c => c.Supplier?.Id == supplier?.Id);
        else
        {
            _fillingSuppliers = true;
            try { _cmbSupplier.Text = typed; }
            finally { _fillingSuppliers = false; }
        }
    }

    private TableLayoutPanel[] _fieldGrids = [];

    private static Panel CreateFieldCard(TableLayoutPanel grid)
    {
        var card = AppTheme.CreateCardPanel(new Padding(12, 10, 12, 10));
        card.Dock = DockStyle.Top;
        card.Height = grid.RowStyles.Cast<RowStyle>().Sum(r => (int)r.Height) + card.Padding.Vertical;
        card.RightToLeft = RightToLeft.No;
        card.Controls.Add(grid);
        return card;
    }

    /// <summary>Columns are given right-to-left: column 0 is the rightmost. Cells stretch with the card, so it never scrolls sideways.</summary>
    private static TableLayoutPanel CreateFieldGrid(int rows, params ColumnStyle[] columns)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = columns.Length,
            RowCount = rows,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        foreach (var c in columns) grid.ColumnStyles.Add(c);
        return grid;
    }

    private static void SetFieldRowHeights(TableLayoutPanel grid, int rowH, int rowGap)
    {
        grid.RowStyles.Clear();
        for (var i = 0; i < grid.RowCount; i++)
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, rowH + (i < grid.RowCount - 1 ? rowGap : 0)));
    }

    private static Panel MakeVGap(int height) =>
        new() { Dock = DockStyle.Top, Height = height, BackColor = AppTheme.CanvasBg };

    private readonly List<Panel> _waitingRows = [];

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        foreach (var row in _waitingRows)
            row.ResumeLayout(true);
        _waitingRows.Clear();
    }

    private static int MeasureCaption(string text)
    {
        using var font = AppTheme.FontBold(10.5f);
        return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
    }

    /// <summary>Caption right-aligned directly above an input that fills the cell width; <paramref name="trailing"/> sits at the input's left end.</summary>
    private Panel FieldCell(string label, Control ctrl, Control? trailing = null)
    {
        var captionText = label.StartsWith('\u200F') ? label : "\u200F" + label;
        var cell = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(6, 0, 6, 0),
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
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight()
        };

        MatchInputHeight(ctrl);
        // Date picker and action buttons are taller than a text box; size the row to the real control.
        var inputH = Math.Max(Math.Max(ctrl.Height, ctrl.MinimumSize.Height), AppTheme.InputHeight());
        if (trailing is not null)
            inputH = Math.Max(inputH, Math.Max(trailing.Height, trailing.MinimumSize.Height));
        var inputRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = inputH,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Margin = Padding.Empty
        };

        // Resizing a Krypton input is slow, so inputs wait for the real cell size instead of following every step of the assembly.
        inputRow.SuspendLayout();
        _waitingRows.Add(inputRow);
        // The cell decides the width; a wider minimum would only push the right edge out of sight.
        ctrl.MinimumSize = new Size(0, ctrl.MinimumSize.Height);
        ctrl.Dock = DockStyle.Fill;
        ctrl.Margin = Padding.Empty;
        inputRow.Controls.Add(ctrl);
        if (trailing is not null)
        {
            trailing.Margin = Padding.Empty;
            trailing.Dock = DockStyle.Left;
            inputRow.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6, BackColor = Color.White });
            inputRow.Controls.Add(trailing);
        }

        cell.Controls.Add(inputRow);
        cell.Controls.Add(caption);
        return cell;
    }

    /// <summary>One height for every field of a row: Krypton sizes text boxes from their padding and number boxes from their minimum.</summary>
    private static void MatchInputHeight(Control input)
    {
        if (input is KryptonTextBox text)
            text.StateCommon.Content.Padding = new Padding(12, 6, 12, 6);
        else if (input is KryptonNumericUpDown number)
        {
            AppTheme.StyleNumericField(number);
            number.MinimumSize = new Size(0, AppTheme.InputHeight());
        }
    }

    /// <summary>Lays the text out as one right-to-left line inside a left-to-right label, so the colon and amount do not flip.</summary>
    private static string RtlLine(string text) => "\u202B" + text + "\u202C";

    private void UpdateDraftActionButtons()
    {
        _btnRemoveDraft.Enabled = _gridDraft.SelectedRows.Count > 0 && _draftItems.Count > 0;
        _btnEditDraft.Enabled = _editingLine is not null || _btnRemoveDraft.Enabled;
    }

    private static void StyleArabicCombo(KryptonComboBox combo)
    {
        combo.RightToLeft = RightToLeft.Yes;
    }

    internal static void ApplyGridRtlAlignment(KryptonDataGridView grid)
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
                e.CellStyle.Alignment = grid.Columns[e.ColumnIndex].Name == AppTheme.RowNumberColumn
                    ? DataGridViewContentAlignment.MiddleCenter
                    : DataGridViewContentAlignment.MiddleLeft;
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

    private readonly PharmacyTabHost _tabs;

    public void RefreshData()
    {
        // Leaving the screen and coming back must not drop the supplier of an invoice being entered.
        var supplierId = _draftItems.Count > 0 ? ResolvedSupplier()?.Id : null;
        EndLineEdit();
        _suppliers = _services.Suppliers.GetAll();
        ReloadMedicineSelector(preserveSelectedId: null);

        _supplierChoices = [new SupplierChoice(null, NoSupplierText), .. _suppliers.Select(s => new SupplierChoice(s, s.Name))];
        FillSupplierItems(_supplierChoices);
        _cmbSupplier.SelectedItem = _supplierChoices.FirstOrDefault(c => c.Supplier?.Id == supplierId) ?? _supplierChoices[0];

        // Settings may have added a currency; an invoice being entered keeps its own.
        if (_draftItems.Count == 0 && InvoiceCurrency is null)
            FillCurrencyList();
        _log.Reload();

        RenderDraft();
    }

    /// <summary>An invoice is being entered, and reading the lists again would clear its fields.</summary>
    public bool EntryOpen => _tabs.SelectedPage == 0;

    public void ShowTab(int index) => _tabs.SelectPage(index);

    public void OpenPurchase(string purchaseId) => OpenPurchase(purchaseId, mark: false);

    /// <summary>Opens the invoice with its figures marked, over its row in the log. False when it no longer exists.</summary>
    /// <param name="batchId">Marks the line of this batch instead of the figures.</param>
    public bool ShowPurchase(string purchaseId, string? batchId = null)
    {
        if (_services.Purchases.GetById(purchaseId) is null)
            return false;
        OpenPurchase(purchaseId, mark: true, batchId);
        return true;
    }

    private void OpenPurchase(string purchaseId, bool mark, string? batchId = null)
    {
        _tabs.SelectPage(1);
        if (mark)
            _log.ShowPurchase(purchaseId);
        using var detail = new PurchaseDetailForm(_services, purchaseId, allowCorrection: true);
        if (batchId is not null)
            detail.HighlightLine(batchId);
        else if (mark)
            detail.HighlightHeader();
        AppTheme.PolishText(detail);
        detail.ShowDialog(FindForm());
        RefreshData();
        if (detail.CorrectionRequested)
            StartCorrection(purchaseId);
        else if (mark)
            _log.ShowPurchase(purchaseId);
    }

    private void ReloadMedicineSelector(string? preserveSelectedId)
    {
        _medicines = _services.MedicineRegistration.GetActiveCatalog().ToList();
        _medicineChoices = _medicines
            .Select(m => new MedicineChoice(m, string.IsNullOrWhiteSpace(m.Strength) ? m.ArabicName : $"{m.ArabicName} ({m.Strength})"))
            .ToList();
        FillMedicineItems(_medicineChoices);

        if (_medicines.Count == 0)
        {
            SetMedicineText("");
            return;
        }

        var choice = _medicineChoices.FirstOrDefault(c => c.Medicine.Id == preserveSelectedId) ?? _medicineChoices[0];
        _fillingMedicines = true;
        try { _cmbMedicine.SelectedItem = choice; }
        finally { _fillingMedicines = false; }
        OnMedicineOrPackChanged(reloadUnits: true);
    }

    private sealed record MedicineChoice(Medicine Medicine, string Text)
    {
        public override string ToString() => Text;
    }

    private List<MedicineChoice> _medicineChoices = [];
    private bool _fillingMedicines;

    private void FillMedicineItems(IReadOnlyList<MedicineChoice> choices)
    {
        _fillingMedicines = true;
        try
        {
            _cmbMedicine.BeginUpdate();
            _cmbMedicine.Items.Clear();
            foreach (var c in choices) _cmbMedicine.Items.Add(c);
            _cmbMedicine.EndUpdate();
        }
        finally
        {
            _fillingMedicines = false;
        }
    }

    private void SetMedicineText(string text)
    {
        _fillingMedicines = true;
        try { _cmbMedicine.Text = text; }
        finally { _fillingMedicines = false; }
    }

    private static bool MedicineMatches(MedicineChoice c, string query)
    {
        var normalized = HumanIdRules.NormalizeSearchQuery(query);
        return HumanIdRules.MatchesCode(c.Medicine.Code, query, HumanIdRules.MedicinePrefix)
            || c.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || (c.Medicine.ScientificName?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
            || (c.Medicine.Barcode is { Length: > 0 } bc && (
                bc.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                bc.Contains(normalized, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The medicine the box currently names, or null while the text is only a partial search.</summary>
    private Medicine? SelectedMedicine() =>
        _cmbMedicine.SelectedItem is MedicineChoice picked
        && string.Equals(picked.Text, _cmbMedicine.Text, StringComparison.CurrentCulture)
            ? picked.Medicine
            : null;

    /// <summary>Narrows the drop-down to medicines matching what was typed, and opens it.</summary>
    private void OnMedicineTextTyped()
    {
        if (_fillingMedicines) return;
        var typed = _cmbMedicine.Text;
        var caret = _cmbMedicine.SelectionStart;
        var query = typed.Trim();
        var matches = query.Length == 0 ? _medicineChoices : _medicineChoices.Where(c => MedicineMatches(c, query)).ToList();

        FillMedicineItems(matches);
        // Refilling items resets the edit box: put back exactly what the user typed.
        _fillingMedicines = true;
        try
        {
            _cmbMedicine.Text = typed;
            _cmbMedicine.SelectionStart = Math.Min(caret, typed.Length);
            _cmbMedicine.SelectionLength = 0;
        }
        finally
        {
            _fillingMedicines = false;
        }

        OnEntryInputChanged();
        if (_cmbMedicine.Focused && matches.Count > 0)
        {
            Cursor.Current = Cursors.Default;
            _cmbMedicine.DroppedDown = true;
        }
    }

    /// <summary>
    /// On leaving the box (or Enter): restore the full list and pick the medicine named exactly, or the only one matching.
    /// Anything else stays as typed and cannot be added until a medicine is chosen.
    /// </summary>
    private void CommitMedicineText()
    {
        if (_medicineChoices.Count == 0 || _fillingMedicines) return;
        var typed = _cmbMedicine.Text;
        var query = typed.Trim();
        var current = SelectedMedicine();
        MedicineChoice? target = current is null
            ? _medicineChoices.FirstOrDefault(c => string.Equals(c.Text.Trim(), query, StringComparison.CurrentCultureIgnoreCase))
            : _medicineChoices.First(c => c.Medicine.Id == current.Id);
        if (target is null && query.Length > 0)
        {
            var matches = _medicineChoices.Where(c => MedicineMatches(c, query)).Take(2).ToList();
            if (matches.Count == 1) target = matches[0];
        }

        _cmbMedicine.DroppedDown = false;
        FillMedicineItems(_medicineChoices);
        if (target is null)
        {
            SetMedicineText(typed);
            return;
        }

        if (current?.Id == target.Medicine.Id)
        {
            // Same medicine as before: restore the selection quietly so entered cost / quantity are kept.
            _fillingMedicines = true;
            try { _cmbMedicine.SelectedItem = target; }
            finally { _fillingMedicines = false; }
        }
        else
            _cmbMedicine.SelectedItem = target;
    }

    private void AddMedicineDialog()
    {
        using var dlg = new MedicineEditorForm(_services);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK || dlg.SavedMedicine is null)
            return;

        _services.SyncCoordinator.NotifyLocalChange();
        // Selecting it fills cost / sale price for the chosen pack unit (catalog prices are per base unit).
        ReloadMedicineSelector(dlg.SavedMedicine.Id);
    }

    private void AddDraftItem()
    {
        CommitMedicineText();
        var med = SelectedMedicine();
        if (med is null)
        {
            AppTheme.ShowRtlMessage(this,
                _medicines.Count == 0
                    ? "لا توجد أدوية في الكتالوج. اضغط «+ دواء» لتسجيل دواء جديد، أو أضفه من شاشة الأدوية والمخزون."
                    : "اختر الدواء من القائمة: اكتب جزءاً من اسمه أو باركوده ثم اخترْه من النتائج.",
                "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _cmbMedicine.Focus();
            return;
        }

        if (EntryPurchasedBase() == 0 && EntryFreeBase() == 0)
        {
            AppTheme.ShowRtlMessage(this, "أدخل كمية الشراء أو كمية مجانية.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _numQty.Focus();
            return;
        }

        var item = EntryItem(med);
        var editedAt = _editingLine is null ? -1 : _draftItems.IndexOf(_editingLine);
        if (editedAt >= 0)
            _draftItems[editedAt] = item;
        else
            _draftItems.Add(item);
        EndLineEdit();
        ClearComposite();
        _lastAddWarning = AddWarning(item);
        UpdateEntryStatus();

        RenderDraft();
    }

    /// <summary>Not blocking: these lines are legitimate, but they are usually a slip.</summary>
    private string? AddWarning(DraftPurchaseItem item)
    {
        if (item.Quantity > 0)
            return item.UnitCostMinor == 0
                ? $"تنبيه: أُضيف «{item.MedicineName}» بتكلفة 0.00. راجع تكلفة الوحدة في جدول الأصناف قبل الحفظ إن لم يكن بلا مقابل."
                : null;
        var bought = _draftItems.Where(d => d.MedicineId == item.MedicineId && d.Quantity > 0).ToList();
        if (bought.Count == 0)
            return $"تنبيه: «{item.MedicineName}» مجاني بلا كمية مشتراة منه في الفاتورة، فيدخل المخزون بتكلفة 0.00.";
        return bought.Any(d => d.BatchNumber == item.BatchNumber && d.ExpiryDate == item.ExpiryDate)
            ? $"تنبيه: «{item.MedicineName}» له سطر بنفس التشغيلة. اكتب المجاني في السطر نفسه، وإلا تعذّر إرجاعه للمورد لاحقاً."
            : null;
    }

    private int EntryPurchasedBase() =>
        _composite is { Count: > 0 } && _compositeBaseQty > 0 ? _compositeBaseQty : (int)_numQty.Value * SelectedPackUnit().Factor;

    private int EntryFreeBase() => _exactFreeBase ?? (int)_numFree.Value * SelectedPackUnit().Factor;

    /// <summary>The line as «إضافة» would add it now.</summary>
    private DraftPurchaseItem EntryItem(Medicine med)
    {
        var (unitName, factor) = SelectedPackUnit();
        var item = new DraftPurchaseItem
        {
            FreeQuantity = _exactFreeBase ?? (int)_numFree.Value,
            FreeUnitFactor = _exactFreeBase is null ? factor : 1,
            BaseUnitName = BaseUnitName(),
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
        // Nothing is bought on a line of free goods alone, so a price on it would only mislead.
        if (item.Quantity == 0)
            item.UnitCostMinor = 0;
        return item;
    }

    private void OnEntryInputChanged()
    {
        _lastAddWarning = null;
        UpdateEntryStatus();
    }

    private void UpdateEntryStatus()
    {
        if (_lblEntryStatus is null) return;
        if (_lastAddWarning is not null)
        {
            _lblEntryStatus.Text = RtlLine(_lastAddWarning);
            _lblEntryStatus.ForeColor = AppTheme.Danger;
            return;
        }

        if (SelectedMedicine() is not { } med)
        {
            var searching = _cmbMedicine.Text.Trim().Length > 0 && _medicines.Count > 0;
            _lblEntryStatus.Text = searching ? RtlLine("اختر الدواء من نتائج البحث ليُفعَّل الإدخال.") : "";
            _lblEntryStatus.ForeColor = AppTheme.TextMuted;
            return;
        }

        var (unitName, factor) = SelectedPackUnit();
        var baseName = BaseUnitName();
        var free = EntryFreeBase();
        string text;
        if (free > 0 && EntryPurchasedBase() == 0)
        {
            _lblEntryStatus.Text = RtlLine($"سيُعتمد عند الإضافة: {QuantityText(free, unitName, factor, baseName)} مجاناً دون كمية مشتراة، ولا تُضاف إلى دين المورد.");
            _lblEntryStatus.ForeColor = AppTheme.TextMuted;
            return;
        }
        if (_composite is { Count: > 0 } parts && _compositeBaseQty > 0)
        {
            text = $"سيُعتمد عند الإضافة: الكمية المركّبة {CompositeSummary(parts, _compositeBaseQty, baseName)}، والتكلفة والسعر لكل {unitName}.";
        }
        else
        {
            var qty = (int)_numQty.Value;
            var inBase = factor > 1 ? $" = {(long)qty * factor} {baseName}" : "";
            text = $"سيُعتمد عند الإضافة: الكمية {qty} {unitName}{inBase}." +
                (free > 0 ? "" : " لأكثر من وحدة معاً استخدم «الكمية المركّبة».");
        }
        if (free > 0)
            text += $" ومعها {QuantityText(free, unitName, factor, baseName)} مجاناً، فيدخل المخزون {QuantityText((long)EntryPurchasedBase() + free, unitName, factor, baseName)}"
                + (EffectiveUnitCost(EntryItem(med), factor) is { } effective
                    ? $" بتكلفة فعلية \u200E{Money.FormatPlain(effective, InvoiceSymbol).Replace(' ', '\u00A0')}\u200F لكل {unitName}."
                    : ".");

        var zeroCost = _numUnitCost.Value == 0;
        if (zeroCost)
            text += " تنبيه: تكلفة الوحدة 0.00.";
        else if (UnitCostInBase() is { } inBaseCurrency)
            text = $"تكلفة الوحدة = \u200E{Money.FormatPlain(inBaseCurrency, _services.CurrentSettings.CurrencySymbol).Replace(' ', '\u00A0')}\u200F. {text}";
        _lblEntryStatus.Text = RtlLine(text);
        _lblEntryStatus.ForeColor = zeroCost ? AppTheme.Danger : AppTheme.TextMuted;
    }

    /// <summary>Whole packs when the quantity allows it, else base units.</summary>
    private static string QuantityText(long baseQuantity, string unitName, int factor, string baseName) =>
        factor > 1 && baseQuantity % factor == 0 ? $"{baseQuantity / factor} {unitName}"
        : factor > 1 ? $"{baseQuantity} {baseName}"
        : $"{baseQuantity} {unitName}";

    /// <summary>Cost of a pack once the free units share the line's price, in the invoice currency.</summary>
    private static long? EffectiveUnitCost(DraftPurchaseItem item, int factor)
    {
        try
        {
            var request = item.ToRequest();
            return (long)Math.Round((decimal)PurchaseReceivingRules.LineTotalOf(request) * factor
                / PurchaseReceivingRules.ReceivedQuantityOf(request), MidpointRounding.AwayFromZero);
        }
        catch (Exception ex) when (ex is ArgumentException or DivideByZeroException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>The entered cost in the currency of the sale price; null when the invoice is in it already or has no rate yet.</summary>
    private long? UnitCostInBase()
    {
        if (InvoiceCurrency is null || _numRate.Value <= 0 || _numUnitCost.Value <= 0)
            return null;
        try
        {
            return ExchangeRules.ToBase(Money.FromDecimal(_numUnitCost.Value), _numRate.Value);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Smallest sellable unit of the selected medicine (حبة, or e.g. باكت for a pack-only medicine).</summary>
    private string BaseUnitName() =>
        _packUnits.FirstOrDefault(u => u.FactorToBase == 1)?.UnitNameAr ?? PackagingUnitNames.Base;

    private void EditComposite()
    {
        if (SelectedMedicine() is null)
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
        // RTL embedding, or a mix like «2 كرتون + 3 باكت» comes out with its runs reversed in the button's LTR layout.
        _btnComposite.Values.Text = RtlLine(PackagingUnitRules.FormatComposite(parts));
        _compositeTip.SetToolTip(_btnComposite, "\u200F" + summary);
        _numQty.Enabled = false;
        OnEntryInputChanged();
    }

    private void ClearComposite()
    {
        _composite = null;
        _compositeBaseQty = 0;
        _btnComposite.Values.Text = CompositePickText;
        _compositeTip.SetToolTip(_btnComposite,
            "\u200Fأدخل كمية من أكثر من وحدة، مثل 2 كرتون + 3 باكت. عند تحديدها تُعتمد بدل حقل «كمية الشراء».");
        _numQty.Enabled = true;
        UpdateEntryStatus();
    }

    public void SelectMedicineForTests(string medicineId) =>
        _cmbMedicine.SelectedItem = _medicineChoices.First(c => c.Medicine.Id == medicineId);

    /// <summary>Types into the medicine box like a user; returns the names left in the drop-down.</summary>
    public IReadOnlyList<string> TypeMedicineForTests(string text)
    {
        _cmbMedicine.Text = text;
        OnMedicineTextTyped();
        return _cmbMedicine.Items.Cast<MedicineChoice>().Select(c => c.Text).ToList();
    }

    /// <summary>Leaves the box (resolving exact / single matches); returns the chosen medicine's id, if any.</summary>
    public string? CommitMedicineForTests()
    {
        CommitMedicineText();
        return SelectedMedicine()?.Id;
    }

    public int MedicineItemCountForTests => _cmbMedicine.Items.Count;

    public void SelectPackUnitForTests(string unitName) =>
        _cmbPackUnit.SelectedIndex = _packUnits.FindIndex(u => u.UnitNameAr == unitName);

    public void SetUnitCostForTests(decimal cost) => _numUnitCost.Value = cost;

    public void SetQuantitiesForTests(int purchased, int free)
    {
        _numQty.Value = purchased;
        _numFree.Value = free;
    }

    public void SetBatchForTests(string batchNumber) => _txtBatchNumber.Text = batchNumber;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public decimal FreeQuantityForTests => _numFree.Value;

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
    public string CompositeButtonTextForTests => StripBidiMarks(_btnComposite.Values.Text);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool QuantityFieldEnabledForTests => _numQty.Enabled;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string RemainingTextForTests => StripBidiMarks(_lblRemaining.Text);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FormFieldsFitWithoutScrollForTests =>
        _fieldGrids.All(g => !g.HorizontalScroll.Visible
            && g.Controls.Cast<Control>().All(c => c.Left >= 0 && c.Right <= g.ClientSize.Width
                && c.Controls.Cast<Control>().All(part => part.Width > 0 && part.Right <= c.ClientSize.Width)));

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool SupplierPlaceholderFitsForTests =>
        _cmbSupplier.Width >= MeasureCaption(NoSupplierText) + 40;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public decimal UnitCostForTests => _numUnitCost.Value;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public decimal SalePriceForTests => _numSalePrice.Value;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EntryStatusForTests => StripBidiMarks(_lblEntryStatus.Text);

    /// <summary>Types into the supplier box as a user would and returns the names left in the drop-down.</summary>
    public IReadOnlyList<string> TypeSupplierForTests(string text)
    {
        _cmbSupplier.Text = text;
        OnSupplierTextTyped();
        return _cmbSupplier.Items.Cast<SupplierChoice>().Select(c => c.Text).ToList();
    }

    /// <summary>Supplier the invoice would be saved with after leaving the box; false = typed text matches nothing.</summary>
    public bool TryResolveSupplierForTests(out string? supplierName)
    {
        CommitSupplierText();
        var ok = TryResolveSupplier(out var s);
        supplierName = s?.Name;
        return ok;
    }

    private static string StripBidiMarks(string text) =>
        new(text.Where(ch => ch is not ('\u200E' or '\u200F' or '\u202A' or '\u202B' or '\u202C')).ToArray());

    public string DraftCellForTests(int row, string column)
    {
        _draftPager.GoToIndex(row);
        var visible = row - _draftPager.Offset;
        if (visible < 0 || visible >= _gridDraft.Rows.Count)
            return "";
        return Convert.ToString(_gridDraft.Rows[visible].Cells[column].Value, CultureInfo.InvariantCulture)?.Replace("\u200F", "", StringComparison.Ordinal) ?? "";
    }

    private static string CompositeSummary(IReadOnlyList<PackagingBreakdownPart> parts, int baseQty, string baseName) =>
        $"{PackagingUnitRules.FormatComposite(parts)} = {baseQty} {baseName}";

    private string? InvoiceCurrency => ExchangeUi.Selected(_cmbCurrency, _currencies);

    private string InvoiceSymbol => InvoiceCurrency ?? _services.CurrentSettings.CurrencySymbol;

    private Panel CurrencyCell(string text, Control input)
    {
        var cell = FieldCell(text, input);
        _currencyCaptions.Add((cell.Controls.OfType<Label>().First(), text));
        return cell;
    }

    private void FillCurrencyList()
    {
        _currencies = ExchangeUi.Foreign(_services.CurrentSettings);
        ExchangeUi.FillCurrencies(_cmbCurrency, _currencies, _services.CurrentSettings.CurrencySymbol);
    }

    private void ApplyInvoiceCurrency()
    {
        var foreign = InvoiceCurrency;
        ExchangeUi.Set(_numRate, foreign is null ? 0 : _services.FinancialAccounts.LastRate(foreign) ?? 0);
        _rateCell.Visible = foreign is not null;
        foreach (var (label, text) in _currencyCaptions)
            label.Text = "\u200F" + (foreign is null ? text : $"{text} ({foreign})");
        // Beside a foreign cost, a bare sale price reads as if it were in the invoice currency too.
        _lblSalePrice.Text = "\u200Fسعر البيع" + (foreign is null ? "" : $" ({_services.CurrentSettings.CurrencySymbol})");
        SuggestUnitCost();
        UpdateEntryStatus();
        RenderDraft();
    }

    /// <summary>Catalog cost of the chosen unit, shown in the invoice currency.</summary>
    private void SuggestUnitCost()
    {
        if (SelectedMedicine() is not { } med)
            return;
        var cost = PackagingUnitRules.UnitPrice(med.DefaultPurchasePriceMinor, SelectedPackUnit().Item2, SelectedPackUnitRow()?.PurchasePriceMinor);
        if (InvoiceCurrency is not null)
            cost = _numRate.Value > 0 ? ExchangeRules.FromBase(cost, _numRate.Value) : 0;
        _numUnitCost.Value = ClampTo(_numUnitCost, Money.ToDecimal(cost));
    }

    /// <summary>Shows the amount leaving the account when its currency differs from the invoice currency.</summary>
    private void UpdateExchange(long paidMinor)
    {
        if (_fillingAccounts || _exchangeBar is null)
            return;
        var account = PaymentAccountUi.Selected(_cmbAccount, _accounts);
        _exchangeBar.Update(InvoiceCurrency, account is null ? InvoiceCurrency : account.CurrencyCode, paidMinor);
    }

    /// <summary>Reloads the accounts; a foreign invoice first suggests an account in its own currency.</summary>
    private void FillAccounts(bool needed)
    {
        var chosen = PaymentAccountUi.SelectedId(_cmbAccount, _accounts);
        _fillingAccounts = true;
        PaymentAccountUi.Reload(_services, _cmbAccount, _accounts, _lblAccountIssue, PaymentMethodCode(), needed);
        // The cell decides the width; the measured minimum would push the right border out of sight.
        _cmbAccount.MinimumSize = new Size(0, _cmbAccount.MinimumSize.Height);
        if (InvoiceCurrency is { } foreign && !_accounts.Any(a => a.Id == chosen))
        {
            var same = _accounts.FindIndex(a => ExchangeRules.SameCurrency(a.CurrencyCode, foreign));
            if (same >= 0)
                _cmbAccount.SelectedIndex = same;
        }
        _fillingAccounts = false;
    }

    public void SetCurrencyForTests(string currency, decimal rate)
    {
        _cmbCurrency.SelectedIndex = _currencies.ToList().FindIndex(c => CurrencyCatalog.Same(c.Symbol, currency)) + 1;
        _numRate.Value = rate;
    }

    public string UnitCostCaptionForTests => _currencyCaptions[0].Label.Text;
    public string SalePriceCaptionForTests => _lblSalePrice.Text;

    public long? PaidFromAccountForTests => _exchange.ConvertedMinor;

    private void OnMedicineOrPackChanged(bool reloadUnits)
    {
        var med = SelectedMedicine();
        if (med is null)
            return;

        if (reloadUnits)
        {
            ReloadPackUnits(med.Id);
            ClearComposite();
        }

        _exactFreeBase = null;
        var (_, factor) = SelectedPackUnit();
        var unit = SelectedPackUnitRow();
        // Prices in UI are per chosen packaging unit: the unit's own price when set, else catalog per-base × factor.
        SuggestUnitCost();
        _numSalePrice.Value = ClampTo(_numSalePrice,
            Money.ToDecimal(PackagingUnitRules.UnitPrice(med.SalePriceMinor, factor, unit?.SalePriceMinor)));
        OnEntryInputChanged();
    }

    private static decimal ClampTo(KryptonNumericUpDown field, decimal value) =>
        Math.Clamp(value, field.Minimum, field.Maximum);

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

    private MedicineUnit? SelectedPackUnitRow() =>
        _cmbPackUnit.SelectedIndex >= 0 && _cmbPackUnit.SelectedIndex < _packUnits.Count
            ? _packUnits[_cmbPackUnit.SelectedIndex]
            : null;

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
        var own = InvoiceSymbol;
        // The costs already entered are in this currency.
        _cmbCurrency.Enabled = _draftItems.Count == 0;
        _gridDraft.Rows.Clear();
        var hasFree = _draftItems.Any(d => d.FreeQuantity > 0);
        _gridDraft.Columns["Free"]!.Visible = _gridDraft.Columns["Received"]!.Visible = hasFree;
        _gridDraft.Columns["Qty"]!.HeaderText = hasFree ? "الكمية المشتراة" : "الكمية";
        foreach (var item in _draftItems)
        {
            var mixed = item.Breakdown is { Count: > 0 };
            var (packName, pack) = mixed ? (item.PriceUnitName, item.PriceUnitFactor) : (item.PackagingUnitNameAr, item.PackagingFactor);
            var free = item.FreeQuantity * item.FreeUnitFactor;
            var received = (long)item.Quantity * item.PackagingFactor + free;
            var index = _gridDraft.Rows.Add(
                _gridDraft.Rows.Count + 1,
                item.MedicineName,
                item.BatchNumber,
                item.ExpiryDate,
                mixed ? "\u200F" + CompositeSummary(item.Breakdown!, item.Quantity, item.PackagingUnitNameAr) : item.Quantity,
                mixed ? "\u200Fمركّبة" : item.PackagingUnitNameAr,
                free == 0 ? "—" : "\u200F" + QuantityText(free, packName, pack, item.BaseUnitName),
                "\u200F" + QuantityText(received, packName, pack, item.BaseUnitName),
                mixed ? $"\u200F{Money.Format(item.UnitCostMinor, own)} / {item.PriceUnitName}" : Money.Format(item.UnitCostMinor, own),
                mixed ? $"\u200F{Money.Format(item.UnitSalePriceMinor, cur)} / {item.PriceUnitName}" : Money.Format(item.UnitSalePriceMinor, cur),
                Money.Format(item.LineTotalMinor, own));
            if (mixed)
                _gridDraft.Rows[index].Cells["Qty"].ToolTipText = "\u200F" + CompositeSummary(item.Breakdown!, item.Quantity, item.PackagingUnitNameAr);
        }
        _lblDraftTotal.Text = RtlLine($"إجمالي الفاتورة: \u200E{Money.FormatPlain(DraftSubtotal(), own).Replace(' ', '\u00A0')}");
        AppTheme.FitArabicGridColumns(_gridDraft, maxColWidth: 300);
        _draftPager.Capture();
        UpdatePaymentSummary();
        UpdateDraftActionButtons();
    }

    private void UpdatePaymentSummary()
    {
        var cur = InvoiceSymbol;
        var subtotal = DraftSubtotal();
        try
        {
            var totals = PurchaseReceivingRules.ComputeTotals(
                subtotal,
                Money.FromDecimal(_numDiscount.Value),
                Money.FromDecimal(_numPaid.Value));
            // FormatPlain: Money.Format isolates the symbol left-to-right, which places it before the amount in an RTL line.
            // In an RTL run Cairo draws the bare dash flush against the next word; LRMs around it keep both gaps.
            var amount = "\u200E" + Money.FormatPlain(totals.RemainingMinor, cur).Replace(' ', '\u00A0');
            _lblRemaining.Text = RtlLine(
                $"المتبقي للمورد: {amount} \u200E—\u200E {PurchaseReceivingRules.DescribePaymentStatus(totals.PaymentStatus)}");
            _lblRemaining.ForeColor = AppTheme.PrimaryDark;
        }
        catch (ArgumentException ex)
        {
            _lblRemaining.Text = RtlLine(ex.Message);
            _lblRemaining.ForeColor = AppTheme.Danger;
        }

        RefreshAccounts();
    }

    public string? FinancialAccountId => NeedsPaymentAccount
        ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
        : null;

    public bool AccountSelectorEnabled => _cmbAccount.Enabled;

    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();

    public void SetPaymentMethodForTests(string method) => SetPaymentMethod(method);

    public void SetPaidForTests(decimal amount) => _numPaid.Value = amount;

    public void SetAccountForTests(string financialAccountId) => SelectAccount(financialAccountId);

    private bool NeedsPaymentAccount => Money.FromDecimal(_numPaid.Value) > 0;

    private string PaymentMethodCode() => _cmbPaymentMethod.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        _ => PaymentMethods.Cash
    };

    private void RefreshAccounts()
    {
        var needsAccount = NeedsPaymentAccount;
        FillAccounts(needsAccount);
        UpdateExchange(Money.FromDecimal(_numPaid.Value));
        // An empty locked box says nothing; the hint in its place does.
        _cmbAccount.Visible = needsAccount;
        _lblAccountHint.Visible = !needsAccount;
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

        if (_editingLine is not null)
        {
            AppTheme.ShowRtlMessage(this, PendingLineMessage, "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_draftItems.Count == 0)
        {
            AppTheme.ShowRtlMessage(this, "أضف صنفاً واحداً على الأقل قبل الحفظ.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        CommitSupplierText();
        if (!TryResolveSupplier(out var supplier))
        {
            AppTheme.ShowRtlMessage(this,
                "المورد المكتوب غير موجود في القائمة. اختر مورداً من القائمة، أو اضغط «+ مورد جديد»، أو امسح الخانة لحفظ الفاتورة بدون مورد.",
                "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _cmbSupplier.Focus();
            return;
        }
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

        if (InvoiceCurrency is not null && _numRate.Value <= 0)
        {
            AppTheme.ShowRtlMessage(this, ExchangeUi.RateMissing, "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _numRate.Focus();
            return;
        }

        PurchasePaymentMode paymentMode;
        DateTime? dueDate;
        long creditUsed;
        using (var decision = new PurchasePaymentDecisionForm(
                   subtotal, discount, manualPaid, supplier?.Name,
                   _cmbPaymentMethod.SelectedItem?.ToString() ?? "نقدي",
                   InvoiceSymbol,
                   DateTime.TryParseExact(_correction?.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var agreed) ? agreed : null,
                   AvailableCredit(supplier?.Id), _correction?.SupplierCreditMinor ?? 0))
        {
            AppTheme.PolishText(decision);
            // Cancel / Esc: nothing saved and the idempotency key stays the same.
            if (decision.ShowDialog(FindForm()) != DialogResult.OK || decision.SelectedMode is not { } mode)
                return;
            paymentMode = mode;
            dueDate = decision.DueDate;
            creditUsed = decision.CreditMinor;
        }

        try
        {
            _saving = true;
            _btnSavePurchase.Enabled = false;

            var supplierId = supplier?.Id;
            var resolvedPaid = PurchaseReceivingRules.ResolvePaidAmount(paymentMode, subtotal, discount, manualPaid, creditUsed);
            var previewTotals = PurchaseReceivingRules.ComputeTotals(subtotal, discount, resolvedPaid);
            PurchaseReceivingRules.ValidateSupplierForBalance(supplierId, previewTotals.RemainingMinor);

            string? accountId = null;
            if (resolvedPaid > 0)
            {
                if (_accounts.Count == 0)
                    FillAccounts(needed: true);
                UpdateExchange(resolvedPaid);

                accountId = PaymentAccountUi.SelectedId(_cmbAccount, _accounts);
                if (string.IsNullOrWhiteSpace(accountId))
                {
                    AppTheme.ShowRtlMessage(this, FinancialAccountPaymentRules.NoEligibleAccountMessage, "تنبيه",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            var paidFromAccount = accountId is null ? null : _exchange.ConvertedMinor;
            if (paidFromAccount is { } outgoing)
            {
                if (outgoing <= 0)
                    throw new InvalidOperationException(ExchangeUi.RateMissing);
                // The amount may follow from the payment choice, so the user sees it before it leaves the account.
                var account = PaymentAccountUi.Selected(_cmbAccount, _accounts)!;
                if (AppTheme.ShowRtlMessage(this,
                        $"سيخرج من «{account.NameAr}» مبلغ {Money.Format(outgoing, _exchange.ToSymbol)}\nمقابل {Money.Format(resolvedPaid, InvoiceSymbol)} من الفاتورة.\nهل تريد المتابعة؟",
                        "تأكيد الدفع بعملة مختلفة", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
            }

            var correctedNumber = _correction?.InvoiceNumber;
            var purchase = PostDraft(BuildRequest(paymentMode, supplierId, accountId, paidFromAccount, dueDate, creditUsed));

            _services.SyncCoordinator.NotifyLocalChange();

            var cur = InvoiceSymbol;
            var freeUnits = purchase.Items.Sum(i => i.FreeQuantity);
            AppTheme.ShowRtlMessage(this,
                $"تم حفظ فاتورة المشتريات رقم {purchase.InvoiceNumber}.\n" +
                (correctedNumber is null ? "" : $"وأُرجعت كميات الفاتورة القديمة {correctedNumber}.\n") +
                $"الصافي: {Money.Format(purchase.NativeTotalMinor, cur)}\n" +
                $"المدفوع: {Money.Format(purchase.NativePaidMinor, cur)}\n" +
                (creditUsed > 0 ? $"منه من رصيدك عند المورد: {Money.Format(creditUsed, cur)}\n" : "") +
                $"المتبقي: {Money.Format(purchase.NativeRemainingMinor, cur)} ({PurchaseReceivingRules.DescribePaymentStatus(purchase.PaymentStatus)})\n" +
                (purchase.DueDate is { } due ? $"موعد السداد: \u200E{due.Replace('-', '/')}\u200E\n" : "") +
                (freeUnits > 0 ? $"دخلت المخزون {purchase.Items.Sum(i => i.Quantity)} وحدة، منها {freeUnits} مجانية لم تُحسب في المبلغ.\n" : "") +
                "تم تحديث أرصدة المخزون بنجاح.",
                "تم الحفظ", MessageBoxButtons.OK, MessageBoxIcon.Information);

            ClearDraft();
            RefreshData();
        }
        catch (Exception ex)
        {
            _services.Notifications.ReportFailure(NotificationOperations.Purchase, ex);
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
        _cmbSupplier.SelectionLength = 0;
    }
}
