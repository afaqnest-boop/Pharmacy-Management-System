using System.ComponentModel;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Security;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class PosControl : UserControl, IRefreshableScreen
{
    private sealed class CartLine
    {
        public string LineId { get; set; } = Guid.NewGuid().ToString("N");
        public string MedicineId { get; set; } = string.Empty;
        public string MedicineCode { get; set; } = string.Empty;
        public string ArabicName { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        /// <summary>Sale price per base unit (حبة).</summary>
        public long BaseUnitPriceMinor { get; set; }
        /// <summary>Entered qty in the chosen packaging unit.</summary>
        public int PackagingQty { get; set; }
        public string PackagingUnitNameAr { get; set; } = PackagingUnitNames.Base;
        public int PackagingFactor { get; set; } = 1;
        public int AvailableStockBase { get; set; }
        public string? NearestExpiryDate { get; set; }
        /// <summary>The chosen unit's own sale price, if the catalog sets one; null = base price × factor.</summary>
        public long? UnitSalePriceMinor { get; set; }
        public int BaseQty => PackagingQty * Math.Max(1, PackagingFactor);
        public long PricePerChosenUnitMinor =>
            PackagingUnitRules.UnitPrice(BaseUnitPriceMinor, Math.Max(1, PackagingFactor), UnitSalePriceMinor);
        /// <summary>Same total the sale is saved with: price of the chosen unit × entered quantity.</summary>
        public long LineTotalMinor => PackagingUnitRules.LineTotal(PricePerChosenUnitMinor, PackagingQty);
    }

    private readonly AppServices _services;
    private readonly List<CartLine> _cart = [];
    private List<Medicine> _catalogCache = [];
    private readonly Dictionary<string, List<MedicineUnit>> _unitsCache = new(StringComparer.Ordinal);
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private bool _suppressCartEvents;
    private CapturedGridPager _catalogPager = null!;
    private GridPagerBar _cartPager = null!;
    private List<Medicine> _catalogMatches = [];

    private readonly KryptonTextBox _txtQuick;
    private readonly KryptonDataGridView _gridCatalog;
    private readonly KryptonDataGridView _gridCart;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly KryptonTextBox _txtDiscountReason;
    private readonly Label _lblDiscountReasonCaption;
    private readonly Label _lblDiscountCaption;
    private bool _discountAlertActive;
    private decimal _warnedDiscountPercent;
    private readonly Label _lblSubtotal;
    private readonly Label _lblNetTotal;
    private readonly Label _lblScanFeedback;
    private readonly Label _lblCartCount;
    private readonly Label _lblCatalogEmpty;
    private const string EntryRowTag = "entry";
    private const string EntryHint = "امسح الباركود أو الرمز أو اكتب الصنف ثم Enter";
    private const int EntryInset = 4;
    private readonly KryptonButton _btnPlus;
    private readonly KryptonButton _btnMinus;
    private readonly KryptonButton _btnRemove;
    private readonly KryptonButton _btnClear;
    private readonly KryptonButton _btnCheckout;
    private readonly KryptonComboBox _cmbLineUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _lblLineUnit = new();
    private bool _suppressLineUnitEvents;
    private bool _committingQty;
    private bool _skipCellQtyCommit;
    private readonly TableLayoutPanel _totalsGrid;
    private readonly int _totalsColReason;
    private readonly Panel _suggestPanel;
    private const int SuggestMaxRows = GridPaging.PageSize;
    private const float DiscountReasonWidth = 220f;

    public PosControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        // The cart buttons are as tall as the unit list beside them.
        StyleToolbarCombo(_cmbLineUnit, 36);
        var actionBtnH = _cmbLineUnit.Height;
        var feedbackFont = AppTheme.FontRegular(10.5f);
        var inputHeight = AppTheme.InputHeight(11f);

        // Top: one barcode / quick-search field. Matches open in a dropdown under it.
        var searchCard = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 6));
        searchCard.Dock = DockStyle.Top;
        searchCard.Height = inputHeight + feedbackFont.Height + 34;
        searchCard.RightToLeft = RightToLeft.No;
        _txtQuick = new KryptonTextBox
        {
            Dock = DockStyle.Top,
            Height = inputHeight,
            // RTL paragraph so the Arabic cue and typed names read and align from the right.
            RightToLeft = RightToLeft.Yes
        };
        AppTheme.StyleTextBox(_txtQuick, 11f);
        AppTheme.CenterContainedText(_txtQuick);
        // Small, even side padding: the Arabic cue starts inside the right edge and is not clipped.
        _txtQuick.StateCommon.Content.Padding = new Padding(6, 8, 8, 8);
        _txtQuick.CueHint.Padding = new Padding(4, 0, 6, 0);
        _txtQuick.CueHint.CueHintText = "باركود أو اسم الدواء";
        AppShortcuts.MarkSearch(_txtQuick);
        _txtQuick.CueHint.Font = AppTheme.FontRegular(11f);
        _txtQuick.AccessibleName = "بحث بالباركود أو رمز أو اسم الدواء";
        _txtQuick.AccessibleDescription = "Enter يضيف الصنف. F2 للمسح، F4 للكمية، F6 للخصم، F9 للحفظ.";
        _txtQuick.CueHint.TextH = PaletteRelativeAlign.Near;
        _txtQuick.TextChanged += (_, _) => FilterCatalogGrid();
        _txtQuick.KeyDown += QuickKeyDown;
        _txtQuick.Enter += (_, _) => BeginInvoke(ReopenPreviousSearch);
        _txtQuick.Click += (_, _) => ReopenPreviousSearch();
        _txtQuick.Leave += (_, _) =>
        {
            if (IsHandleCreated)
                BeginInvoke(HideSuggestionsUnlessFocused);
        };
        _lblScanFeedback = new Label
        {
            Text = "\u200Fامسح الباركود أو رمز الدواء أو اكتب اسمه ثم اضغط Enter",
            Font = feedbackFont,
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Bottom,
            Height = feedbackFont.Height + 10,
            // RTL paragraph keeps a Latin word (Enter) in place inside Arabic; RTL mirrors Left to the right edge.
            RightToLeft = RightToLeft.Yes,
            AutoEllipsis = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(2, 2, 2, 2)
        };
        _tips.SetToolTip(_lblScanFeedback, _lblScanFeedback.Text);
        _lblScanFeedback.AccessibleRole = AccessibleRole.StatusBar;
        _lblScanFeedback.AccessibleName = "رسالة الحالة";
        searchCard.Controls.Add(_lblScanFeedback);
        searchCard.Controls.Add(_txtQuick);

        _gridCatalog = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCatalog);
        ApplyGridRtlAlignment(_gridCatalog);
        _gridCatalog.MultiSelect = false;
        _gridCatalog.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCatalog.Columns.Add("Id", "Id");
        _gridCatalog.Columns["Id"]!.Visible = false;
        _gridCatalog.Columns.Add("Code", "الرمز");
        _gridCatalog.Columns.Add("Name", "اسم الدواء");
        _gridCatalog.Columns.Add("Price", "سعر الحبة");
        _gridCatalog.Columns.Add("Stock", "المتاح (حبة)");
        _gridCatalog.Columns.Add("Expiry", "أقرب صلاحية");
        _gridCatalog.Columns["Code"]!.FillWeight = 16;
        _gridCatalog.Columns["Name"]!.FillWeight = 36;
        _gridCatalog.Columns["Price"]!.FillWeight = 16;
        _gridCatalog.Columns["Stock"]!.FillWeight = 16;
        _gridCatalog.Columns["Expiry"]!.FillWeight = 16;
        // Single click / Enter = instant add (no confirm button).
        _gridCatalog.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            AddCatalogRowToCart(e.RowIndex);
        };
        _gridCatalog.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = e.SuppressKeyPress = true;
                ShowSuggestions(false);
                FocusQuickSearch();
                return;
            }
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_gridCatalog.CurrentRow?.Index is int idx and >= 0)
                AddCatalogRowToCart(idx);
        };

        _lblCatalogEmpty = EmptyHint("لا توجد نتائج مطابقة");
        _suggestPanel = new Panel
        {
            Visible = false,
            // One pixel of this colour shows around the list, as on the cards.
            BackColor = AppTheme.InputBorder,
            Padding = new Padding(1),
            RightToLeft = RightToLeft.No
        };
        _suggestPanel.Controls.Add(_lblCatalogEmpty);
        _suggestPanel.Controls.Add(_gridCatalog);
        _catalogPager = CapturedGridPager.Attach(_suggestPanel, _gridCatalog);
        _catalogPager.PageChanged += (_, _) =>
        {
            if (_gridCatalog.Rows.Count > 0)
                SelectSuggestion(0);
            PlaceSuggestions();
        };
        _suggestPanel.Leave += (_, _) =>
        {
            if (IsHandleCreated)
                BeginInvoke(HideSuggestionsUnlessFocused);
        };

        var cartCard = AppTheme.CreateCardPanel(new Padding(14));
        cartCard.Dock = DockStyle.Fill;
        cartCard.RightToLeft = RightToLeft.No;

        _lblCartCount = new Label
        {
            Text = "\u200F0 أصناف",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextMuted,
            AutoSize = true,
            AutoEllipsis = false,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(0, 0, 4, 0)
        };
        var cartHeader = CreateSectionHeader("سلة البيع", _lblCartCount);

        _btnPlus = new KryptonButton { Text = PopupStyle.Ltr("+1"), AccessibleName = "زيادة الكمية", Margin = new Padding(4, 0, 0, 0) };
        _btnMinus = new KryptonButton { Text = PopupStyle.Ltr("-1"), AccessibleName = "إنقاص الكمية", Margin = new Padding(4, 0, 0, 0) };
        _btnRemove = new KryptonButton { Text = "حذف", Margin = new Padding(4, 0, 0, 0) };
        _btnClear = new KryptonButton { Text = "إفراغ", Margin = new Padding(4, 0, 0, 0) };
        AppTheme.StyleToolbarButton(_btnPlus);
        AppTheme.StyleToolbarButton(_btnMinus);
        AppTheme.StyleToolbarButton(_btnRemove);
        AppTheme.StyleToolbarButton(_btnClear);
        FitActionButton(_btnPlus, actionBtnH, 48);
        FitActionButton(_btnMinus, actionBtnH, 48);
        FitActionButton(_btnRemove, actionBtnH, 72);
        FitActionButton(_btnClear, actionBtnH, 72);
        _btnPlus.MouseDown += (_, _) => _skipCellQtyCommit = true;
        _btnMinus.MouseDown += (_, _) => _skipCellQtyCommit = true;
        _btnPlus.Click += (_, _) => AdjustSelectedCartQty(+1);
        _btnMinus.Click += (_, _) => AdjustSelectedCartQty(-1);
        _btnRemove.Click += (_, _) => RemoveSelectedCartLine();
        _btnClear.Click += (_, _) => ClearCart();

        _cmbLineUnit.Margin = Padding.Empty;
        _cmbLineUnit.DropDownWidth = 180;
        ShowDefaultLineUnit();
        _cmbLineUnit.SelectedIndexChanged += (_, _) => ApplyUnitFromToolbar();
        var unitRowH = Math.Max(actionBtnH, _cmbLineUnit.Height);
        _lblLineUnit.Text = "عبوة السطر";
        _lblLineUnit.Font = AppTheme.FontBold(10.5f);
        _lblLineUnit.ForeColor = AppTheme.TextPrimary;
        _lblLineUnit.AutoSize = true;
        _lblLineUnit.AutoEllipsis = false;
        _lblLineUnit.RightToLeft = RightToLeft.Yes;
        _lblLineUnit.Margin = new Padding(0, Math.Max(0, (unitRowH - _lblLineUnit.PreferredHeight) / 2), 4, 0);
        _cmbLineUnit.Margin = new Padding(20, (unitRowH - _cmbLineUnit.Height) / 2, 6, 0);
        var btnTop = Math.Max(0, (unitRowH - actionBtnH) / 2);
        _btnPlus.Margin = new Padding(4, btnTop, 4, 0);
        _btnMinus.Margin = new Padding(4, btnTop, 4, 0);
        _btnRemove.Margin = new Padding(4, btnTop, 4, 0);
        _btnClear.Margin = new Padding(4, btnTop, 4, 0);

        var toolHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoScroll = false,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White,
            Height = Math.Max(actionBtnH, unitRowH) + 12,
            Padding = new Padding(8, 6, 8, 6)
        };
        var actionGap = new Panel { Width = 24, Height = 8, Margin = new Padding(0), BackColor = Color.White };
        toolHost.Controls.Add(_lblLineUnit);
        toolHost.Controls.Add(_cmbLineUnit);
        toolHost.Controls.Add(_btnPlus);
        toolHost.Controls.Add(_btnMinus);
        toolHost.Controls.Add(actionGap);
        toolHost.Controls.Add(_btnRemove);
        toolHost.Controls.Add(_btnClear);
        var cartHead = new Panel
        {
            Dock = DockStyle.Top,
            Height = cartHeader.Height + toolHost.Height + 1,
            BackColor = Color.White
        };
        cartHead.Controls.Add(toolHost);
        cartHead.Controls.Add(cartHeader);
        cartHead.Controls.Add(new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            BackColor = AppTheme.BorderColor
        });

        _gridCart = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCart);
        // StyleDataGrid forces ReadOnly=true — must clear so عبوة combo is editable.
        _gridCart.ReadOnly = false;
        ApplyGridRtlAlignment(_gridCart);
        _gridCart.MultiSelect = false;
        _gridCart.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCart.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _gridCart.Columns.Add("LineId", "LineId");
        _gridCart.Columns["LineId"]!.Visible = false;
        AppTheme.AddRowNumberColumn(_gridCart);
        _gridCart.Columns.Add("Code", "الرمز");
        _gridCart.Columns.Add("Name", "الصنف");
        var unitCol = new DataGridViewComboBoxColumn
        {
            Name = "Unit",
            HeaderText = "العبوة",
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
            FlatStyle = FlatStyle.Flat,
            DisplayStyleForCurrentCellOnly = true
        };
        _gridCart.Columns.Add(unitCol);
        _gridCart.Columns.Add("Qty", "الكمية");
        _gridCart.Columns.Add("BaseEq", "≈ حبة");
        _gridCart.Columns.Add("UnitPrice", "السعر");
        _gridCart.Columns.Add("Total", "الإجمالي");
        _gridCart.Columns["BaseEq"]!.Visible = false;
        _gridCart.Columns["Code"]!.FillWeight = 14;
        _gridCart.Columns["Code"]!.MinimumWidth = 92;
        _gridCart.Columns["Name"]!.FillWeight = 32;
        _gridCart.Columns["Unit"]!.FillWeight = 16;
        _gridCart.Columns["Qty"]!.FillWeight = 14;
        _gridCart.Columns["Qty"]!.MinimumWidth = 84;
        _gridCart.Columns["UnitPrice"]!.FillWeight = 17;
        _gridCart.Columns["Total"]!.FillWeight = 17;
        // Code and Name are editable only on the trailing entry row; RenderCart locks them on item rows.
        _gridCart.Columns["Code"]!.ReadOnly = false;
        _gridCart.Columns["Name"]!.ReadOnly = false;
        _gridCart.Columns["Code"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _gridCart.Columns["Unit"]!.ReadOnly = false;
        _gridCart.Columns["Qty"]!.ReadOnly = false;
        _gridCart.Columns["Qty"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _gridCart.Columns["Qty"]!.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _gridCart.Columns["BaseEq"]!.ReadOnly = true;
        _gridCart.Columns["UnitPrice"]!.ReadOnly = true;
        _gridCart.Columns["Total"]!.ReadOnly = true;
        _gridCart.SelectionChanged += (_, _) =>
        {
            SyncToolbarUnitFromSelection();
            UpdateActionState();
        };
        _gridCart.CellValueChanged += GridCart_CellValueChanged;
        _gridCart.CellClick += (_, e) =>
        {
            // FullRowSelect often needs an explicit begin-edit on the unit cell.
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var columnName = _gridCart.Columns[e.ColumnIndex].Name;
            if (columnName == "Qty")
            {
                _gridCart.CurrentCell = _gridCart.Rows[e.RowIndex].Cells["Qty"];
                if (IsHandleCreated)
                    BeginInvoke(() =>
                    {
                        if (_gridCart.IsDisposed || _gridCart.CurrentCell?.OwningColumn?.Name != "Qty")
                            return;
                        if (!_gridCart.IsCurrentCellInEditMode)
                            _gridCart.BeginEdit(true);
                    });
                return;
            }
            if (columnName != "Unit") return;
            _gridCart.CurrentCell = _gridCart.Rows[e.RowIndex].Cells["Unit"];
            _gridCart.BeginEdit(true);
        };
        _gridCart.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_gridCart.IsCurrentCellDirty && !IsEntryCell(_gridCart.CurrentCell))
                _gridCart.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        ArabicDropDown.AttachGrid(_gridCart);
        _gridCart.DataError += (_, e) => e.ThrowException = false;
        _gridCart.EditingControlShowing += (_, e) =>
        {
            if (IsEntryCell(_gridCart.CurrentCell) && e.Control is TextBox entryBox)
            {
                entryBox.TextAlign = HorizontalAlignment.Left;
                entryBox.Margin = Padding.Empty;
                entryBox.KeyDown -= EntryEditorKeyDown;
                entryBox.KeyDown += EntryEditorKeyDown;
                return;
            }
            if (e.Control is TextBox other)
                other.KeyDown -= EntryEditorKeyDown;
            if (_gridCart.CurrentCell?.OwningColumn?.Name != "Qty")
                return;
            if (e.Control is not TextBox box)
                return;
            box.TextAlign = HorizontalAlignment.Center;
            box.KeyDown -= QuantityEditorKeyDown;
            box.KeyDown += QuantityEditorKeyDown;
            if (IsHandleCreated)
                BeginInvoke(() =>
                {
                    if (!box.IsDisposed)
                        box.SelectAll();
                });
        };
        _gridCart.CellEndEdit += (_, e) =>
        {
            if (_committingQty || _skipCellQtyCommit || e.RowIndex < 0 || e.ColumnIndex < 0)
                return;
            if (_gridCart.Columns[e.ColumnIndex].Name != "Qty")
                return;
            var lineId = _gridCart.Rows[e.RowIndex].Cells["LineId"].Value?.ToString();
            var text = Convert.ToString(_gridCart.Rows[e.RowIndex].Cells["Qty"].Value);
            if (!IsHandleCreated)
                return;
            BeginInvoke(() => ApplyEditedQuantity(lineId, text, reopenOnError: false));
        };

        _gridCart.CellPainting += PaintEntryHint;
        _gridCart.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && IsEntryCell(_gridCart.Rows[e.RowIndex].Cells[e.ColumnIndex]))
                _gridCart.BeginEdit(true);
        };

        var cartBody = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        cartBody.Controls.Add(_gridCart);
        _cartPager = new GridPagerBar();
        _cartPager.PageChanged += (_, _) => RenderCart();
        cartBody.Controls.Add(_cartPager);

        // Bottom: subtotal, discount (+ reason when used), net, and checkout on one row.
        // A Krypton text box is a little taller than InputHeight; less room cuts its bottom border.
        var amountLine = AppTheme.InputHeight() + 6;
        var captionLine = AppTheme.FontRegular(10.5f).Height + 8;
        var totalsBack = Color.FromArgb(248, 250, 252);

        _lblSubtotal = ValueLabel(AppTheme.FontBold(12f), AppTheme.TextPrimary);
        _numDiscount = new KryptonNumericUpDown { DecimalPlaces = 2, Maximum = 1_000_000m, Minimum = 0m, Dock = DockStyle.Fill };
        AppTheme.StyleNumericField(_numDiscount);
        _numDiscount.ValueChanged += (_, _) => UpdateTotalsDisplay();
        _txtDiscountReason = new KryptonTextBox { Dock = DockStyle.Fill, Enabled = false, Visible = false };
        AppTheme.StyleTextBox(_txtDiscountReason, 10.5f);
        _txtDiscountReason.CueHint.CueHintText = "اكتب السبب";
        _txtDiscountReason.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtDiscountReason.RightToLeft = RightToLeft.Yes;
        _txtDiscountReason.MinimumSize = new Size(72, amountLine);
        _txtDiscountReason.AccessibleName = "سبب الخصم (إلزامي عند وجود خصم)";
        _numDiscount.AccessibleName = "قيمة الخصم";
        _numDiscount.AccessibleDescription = "اختصار F6. يظهر حقل سبب الخصم الإلزامي عند إدخال أي خصم.";
        _tips.SetToolTip(_numDiscount, "قيمة الخصم [F6] — أي خصم يتطلب سبباً");
        _lblNetTotal = ValueLabel(AppTheme.FontBold(14f), AppTheme.PrimaryDark);
        _lblDiscountReasonCaption = CaptionLabel("سبب الخصم *");
        _lblDiscountReasonCaption.Visible = false;
        _lblDiscountCaption = CaptionLabel("الخصم");

        _btnCheckout = new KryptonButton
        {
            Text = "حفظ [F9]",
            Dock = DockStyle.Fill,
            Enabled = false,
            Margin = new Padding(16, 2, 0, 2)
        };
        AppTheme.StyleSuccessButton(_btnCheckout, 11f);
        MuteWhenDisabled(_btnCheckout);
        // Same height as the input fields beside it, width from the measured label (plus AppTheme's own fit
        // margin), sitting on the amounts row. No vertical padding or trimming, so Arabic ascenders are not cut.
        var checkoutFont = _btnCheckout.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(11f);
        var checkoutW = Math.Max(170, TextRenderer.MeasureText(_btnCheckout.Text, checkoutFont).Width + 124);
        var checkoutH = amountLine;
        foreach (var content in new[]
                 {
                     _btnCheckout.StateCommon.Content, _btnCheckout.StateNormal.Content, _btnCheckout.StateTracking.Content,
                     _btnCheckout.StatePressed.Content, _btnCheckout.StateDisabled.Content,
                     _btnCheckout.OverrideDefault.Content, _btnCheckout.OverrideFocus.Content
                 })
        {
            content.Padding = new Padding(8, 0, 8, 0);
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
            content.Draw = InheritBool.False;
        }
        BuildCheckoutLabel();
        _btnCheckout.MinimumSize = new Size(checkoutW, checkoutH);
        _btnCheckout.MaximumSize = new Size(checkoutW, checkoutH);
        _btnCheckout.Size = new Size(checkoutW, checkoutH);
        _btnCheckout.Dock = DockStyle.None;
        _btnCheckout.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _btnCheckout.Margin = new Padding(16, 0, 0, 0);
        _btnCheckout.Click += (_, _) => ProcessCheckout();
        _btnCheckout.AccessibleName = "حفظ الفاتورة وإتمام البيع (F9)";

        _totalsColReason = 2;
        _totalsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 2,
            BackColor = totalsBack,
            RightToLeft = RightToLeft.Yes
        };
        var subtotalW = TextRenderer.MeasureText("المجموع الفرعي", AppTheme.FontRegular(10.5f)).Width + 32;
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Math.Max(160, subtotalW)));
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156f));
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0f));
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170f));
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, checkoutW + _btnCheckout.Margin.Horizontal));
        _totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, captionLine));
        _totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, amountLine));

        _totalsGrid.Controls.Add(CaptionLabel("المجموع الفرعي"), 0, 0);
        _totalsGrid.Controls.Add(_lblSubtotal, 0, 1);
        _totalsGrid.Controls.Add(_lblDiscountCaption, 1, 0);
        _totalsGrid.Controls.Add(_numDiscount, 1, 1);
        _totalsGrid.Controls.Add(_lblDiscountReasonCaption, _totalsColReason, 0);
        _totalsGrid.Controls.Add(_txtDiscountReason, _totalsColReason, 1);
        _totalsGrid.Controls.Add(CaptionLabel("الصافي"), 3, 0);
        _totalsGrid.Controls.Add(_lblNetTotal, 3, 1);
        _totalsGrid.Controls.Add(_btnCheckout, 5, 1);
        foreach (Control c in _totalsGrid.Controls)
            if (c != _btnCheckout)
                c.Margin = new Padding(6, 0, 6, 0);

        _totalsGrid.SizeChanged += (_, _) => SyncDiscountReasonField(Money.FromDecimal(_numDiscount.Value));

        var checkoutBox = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = totalsBack,
            Padding = new Padding(12, 8, 12, 8),
            Height = captionLine + amountLine + 17,
            RightToLeft = RightToLeft.No
        };
        checkoutBox.Controls.Add(_totalsGrid);
        checkoutBox.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = AppTheme.BorderColor });

        cartCard.Controls.Add(cartBody);
        cartCard.Controls.Add(cartHead);

        // Totals and checkout stay on screen while the cart page scrolls.
        var checkoutCard = AppTheme.CreateCardPanel(new Padding(14, 8, 14, 14));
        checkoutCard.Dock = DockStyle.Fill;
        checkoutCard.RightToLeft = RightToLeft.No;
        var checkoutHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = checkoutBox.Height + checkoutCard.Padding.Vertical,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        checkoutHost.Controls.Add(checkoutCard);
        checkoutBox.Dock = DockStyle.Fill;
        checkoutCard.Controls.Add(checkoutBox);
        var checkoutGap = new Panel { Dock = DockStyle.Bottom, Height = 12, BackColor = AppTheme.CanvasBg };

        Controls.Add(cartCard);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(searchCard);
        Controls.Add(checkoutGap);
        Controls.Add(checkoutHost);
        Controls.Add(_suggestPanel);
        var cartScroll = GridPageScrollHost.Wrap(this, [checkoutGap, checkoutHost, _suggestPanel], _gridCart);
        cartScroll.Scroll += (_, _) => PlaceSuggestions();
        // The totals card ends where the cart card ends, with or without the page scrollbar.
        cartScroll.ClientSizeChanged += (_, _) =>
            checkoutHost.Padding = new Padding(0, 0, Math.Max(0, cartScroll.Width - cartScroll.ClientSize.Width), 0);
        _suggestPanel.BringToFront();
        Resize += (_, _) => PlaceSuggestions();

        ShowCatalogEmpty(true);
        RenderCart();
        UpdateTotalsDisplay();
        UpdateActionState();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedLineQuantity => SelectedCartLine()?.PackagingQty ?? 0;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedLineBaseQuantity => SelectedCartLine()?.BaseQty ?? 0;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool QuantityInputFocused =>
        _gridCart.IsCurrentCellInEditMode
        && _gridCart.CurrentCell?.OwningColumn?.Name == "Qty"
        && (_gridCart.EditingControl?.ContainsFocus ?? false);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string QuantityText
    {
        get => _gridCart.EditingControl is TextBox editor && _gridCart.CurrentCell?.OwningColumn?.Name == "Qty"
            ? editor.Text
            : SelectedCartLine()?.PackagingQty.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (!QuantityInputFocused)
                FocusManualQuantity();
            if (_gridCart.EditingControl is TextBox editor)
                editor.Text = value ?? "";
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int QuantitySelectionLength =>
        _gridCart.EditingControl is TextBox editor ? editor.SelectionLength : 0;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StatusText => _lblScanFeedback.Text;

    /// <summary>Caret goes to the cart's blank entry row; falls back to the top search when the grid can't take focus.</summary>
    public void FocusBarcodeInput()
    {
        if (!FocusEntryCell())
            FocusQuickSearch();
    }

    /// <summary>Lists a medicine in the quick search, ready to be added; the cart is not touched.</summary>
    public void ShowInQuickSearch(string text)
    {
        _txtQuick.Text = text;
        FocusQuickSearch();
    }

    public string QuickSearchForTests => _txtQuick.Text;

    private void FocusQuickSearch()
    {
        _txtQuick.Focus();
        _txtQuick.SelectAll();
    }

    private DataGridViewRow? EntryRow =>
        _gridCart.Rows.Count > 0 && Equals(_gridCart.Rows[^1].Tag, EntryRowTag) ? _gridCart.Rows[^1] : null;

    private static bool IsEntryCell(DataGridViewCell? cell) =>
        cell is not null && cell.RowIndex >= 0 && Equals(cell.OwningRow?.Tag, EntryRowTag)
        && cell.OwningColumn?.Name is "Name" or "Code";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool EntryInputFocused =>
        _gridCart.IsCurrentCellInEditMode && IsEntryCell(_gridCart.CurrentCell);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string EntryText
    {
        get => EntryInputFocused && _gridCart.EditingControl is TextBox box ? box.Text : "";
        set
        {
            if (!EntryInputFocused)
                FocusEntryCell();
            if (_gridCart.EditingControl is TextBox box && EntryInputFocused)
                box.Text = value ?? "";
        }
    }

    private bool FocusEntryCell()
    {
        if (EntryRow is not { } entry || !_gridCart.Visible || !_gridCart.IsHandleCreated)
            return false;
        if (_gridCart.IsCurrentCellInEditMode && !IsEntryCell(_gridCart.CurrentCell))
            _gridCart.EndEdit();
        _gridCart.Focus();
        _gridCart.CurrentCell = entry.Cells["Code"];
        entry.Selected = true;
        _gridCart.BeginEdit(true);
        return EntryInputFocused;
    }

    private void EntryEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter || !EntryInputFocused)
            return;
        e.Handled = e.SuppressKeyPress = true;
        CommitEntry();
    }

    /// <summary>Barcode → add to the cart (fills the entry row); one name match → add; otherwise open the search dropdown.</summary>
    private void CommitEntry()
    {
        var text = EntryText.Trim();
        _gridCart.CancelEdit();
        _gridCart.EndEdit();
        if (EntryRow is { } entry)
        {
            entry.Cells["Name"].Value = null;
            entry.Cells["Code"].Value = null;
        }
        if (text.Length == 0)
        {
            FocusBarcodeInput();
            return;
        }

        var number = HumanIdRules.NormalizeSearchQuery(text);
        var isNumber = number.All(char.IsAsciiDigit);
        var med = _services.Medicines.FindByCodeOrBarcode(text);
        // The number alone stands for the full code: 11 → M-00011. A real barcode wins.
        if (med is null && isNumber)
            med = _services.Medicines.FindByCodeOrBarcode($"{HumanIdRules.MedicinePrefix}-{number}");
        if (med is null)
        {
            var matches = _catalogCache.Where(m =>
                HumanIdRules.MatchesCode(m.Code, text, HumanIdRules.MedicinePrefix) ||
                m.ArabicName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(m.ScientificName) && m.ScientificName.Contains(text, StringComparison.OrdinalIgnoreCase)))
                .Take(2).ToList();
            // A number that is only part of a code or name may be another medicine: list it, do not add it.
            if (matches.Count == 1 && !isNumber)
                med = matches[0];
            else if (matches.Count > 0)
            {
                _txtQuick.Text = text;
                FocusQuickSearch();
                _txtQuick.SelectionStart = _txtQuick.TextLength;
                return;
            }
        }

        if (med is null)
        {
            SetFeedback($"لا يوجد صنف مطابق لـ {text}.", AppTheme.Danger);
            System.Media.SystemSounds.Beep.Play();
            FocusBarcodeInput();
            return;
        }

        if (AddMedicineToCart(med, PackagingUnitNames.Base, 1))
            ReportAdded(med, $"تمت إضافة: {med.ArabicName} — حبة ×1");
        FocusBarcodeInput();
    }

    private void PaintEntryHint(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is null)
            return;
        var cell = _gridCart.Rows[e.RowIndex].Cells[e.ColumnIndex];
        if (!IsEntryCell(cell) || !string.IsNullOrEmpty(Convert.ToString(cell.Value))
            || (_gridCart.IsCurrentCellInEditMode && _gridCart.CurrentCell == cell))
            return;
        e.PaintBackground(e.ClipBounds, (e.State & DataGridViewElementStates.Selected) != 0);
        var bounds = Rectangle.Inflate(e.CellBounds, -(EntryInset + 2), 0);
        var codeCell = cell.OwningColumn?.Name == "Code";
        TextRenderer.DrawText(e.Graphics, codeCell ? "باركود أو رمز" : EntryHint, AppTheme.FontRegular(10.5f), bounds, AppTheme.TextMuted,
            (codeCell ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right) | TextFormatFlags.RightToLeft
            | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        e.Handled = true;
    }

    public bool HandleShortcut(Keys keyData)
    {
        if (keyData == Keys.F2)
        {
            FocusBarcodeInput();
            return true;
        }

        if (keyData == Keys.F4)
        {
            FocusManualQuantity();
            return true;
        }

        if (keyData == Keys.F6)
        {
            _numDiscount.Focus();
            return true;
        }

        if (keyData == Keys.Enter && EntryInputFocused)
        {
            CommitEntry();
            return true;
        }

        if (keyData == Keys.Enter && QuantityInputFocused)
        {
            CommitTypedQuantity();
            return true;
        }

        if (keyData == Keys.F9)
        {
            if (QuantityInputFocused && !CommitTypedQuantity())
                return true;
            if (_btnCheckout.Enabled)
                ProcessCheckout();
            return true;
        }

        if (keyData == Keys.Delete
            && !QuantityInputFocused
            && !EntryInputFocused
            && !_txtQuick.ContainsFocus
            && !_numDiscount.ContainsFocus
            && !_txtDiscountReason.ContainsFocus
            && _gridCart.ContainsFocus
            && _btnRemove.Enabled)
        {
            RemoveSelectedCartLine();
            return true;
        }

        return false;
    }

    public void RefreshData()
    {
        _catalogCache = _services.Medicines.Search(activeOnly: true);
        _unitsCache.Clear();
        if (_txtQuick.Text.Trim().Length == 0 && _lastSearchQuery.Length > 0)
            FilterCatalogGrid(_lastSearchQuery, show: false);
        else
            FilterCatalogGrid();
        UpdateTotalsDisplay();
        FocusBarcodeInput();
    }

    private string _lastSearchQuery = "";

    private bool ShowsStock => AccessPolicy.SeesStock(_services.CurrentUser);

    /// <summary>
    /// Null when the quantity may be sold. Selling beyond the book stock is normally allowed and recorded for settlement;
    /// the cashier is not told, because a wrong zero balance is an invitation to sell off the books.
    /// </summary>
    private string? RejectQuantity(string medicineId, string name, int requestedBase, int availableBase) =>
        _services.Sales.ShortageRejection(medicineId, name, requestedBase, availableBase) is { } message
            ? WithAvailable(message, availableBase)
            : null;

    /// <summary>Appends the available quantity to a shortage message, for those who may see stock.</summary>
    private string WithAvailable(string message, int availableBase) =>
        ShowsStock ? $"{message} المتاح غير منتهي الصلاحية: {availableBase} حبة." : message;

    private void FilterCatalogGrid() => FilterCatalogGrid(_txtQuick.Text.Trim(), show: true);

    private void FilterCatalogGrid(string q, bool show)
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        IEnumerable<Medicine> filtered = [];
        if (!string.IsNullOrWhiteSpace(q))
        {
            _lastSearchQuery = q;
            var normalizedQuery = HumanIdRules.NormalizeSearchQuery(q);
            filtered = _catalogCache.Where(m =>
                HumanIdRules.MatchesCode(m.Code, q, HumanIdRules.MedicinePrefix) ||
                m.ArabicName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(m.ScientificName) && m.ScientificName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(m.Barcode) && (m.Barcode.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Barcode.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))));
        }

        _catalogMatches = filtered.ToList();
        var showsStock = ShowsStock;
        _gridCatalog.Columns["Stock"]!.Visible = showsStock;
        _gridCatalog.Rows.Clear();
        foreach (var m in _catalogMatches)
        {
            var idx = _gridCatalog.Rows.Add(
                m.Id,
                string.IsNullOrWhiteSpace(m.Code) ? "-" : m.Code,
                m.ArabicName,
                Money.Format(m.SalePriceMinor, cur),
                showsStock ? m.TotalQuantity : null,
                string.IsNullOrWhiteSpace(m.NearestExpiryDate) ? "-" : m.NearestExpiryDate);

            // The row colour gives the stock level away as clearly as the number does.
            if (showsStock && m.TotalQuantity <= 0)
                _gridCatalog.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Danger;
            else if (showsStock && m.TotalQuantity <= m.ReorderLevel)
                _gridCatalog.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Warning;

            if (m.TotalQuantity > 0 && IsNearExpiry(m.NearestExpiryDate))
            {
                _gridCatalog.Rows[idx].DefaultCellStyle.BackColor = AppTheme.PrimaryLight;
                _gridCatalog.Rows[idx].Cells["Expiry"].Value = m.NearestExpiryDate + " · قريب الانتهاء";
            }
        }

        _catalogPager.Capture(resetPage: true);
        ShowCatalogEmpty(_catalogMatches.Count == 0);
        ShowSuggestions(show && !string.IsNullOrWhiteSpace(q));
        if (_gridCatalog.Rows.Count > 0)
        {
            _gridCatalog.ClearSelection();
            if (_suggestPanel.Visible)
                SelectSuggestion(0);
        }
        UpdateActionState();
    }

    private void HandleQuickEnter()
    {
        var text = _txtQuick.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            FocusBarcodeInput();
            return;
        }

        // Exact barcode or short medicine code → instant add as حبة ×1, clear search, refocus.
        var med = _services.Medicines.FindByCodeOrBarcode(text);
        if (med is not null)
        {
            if (AddMedicineToCart(med, PackagingUnitNames.Base, 1))
            {
                ReportAdded(med, $"تمت إضافة: {med.ArabicName} — حبة ×1");
                _txtQuick.Clear();
            }

            FocusBarcodeInput();
            return;
        }

        // Enter with a highlighted search row also adds immediately.
        if (_gridCatalog.CurrentRow?.Index is int idx and >= 0)
        {
            AddCatalogRowToCart(idx);
            return;
        }

        if (_gridCatalog.Rows.Count == 1)
        {
            AddCatalogRowToCart(0);
            return;
        }

        SetFeedback($"لا يوجد باركود مطابق لـ {text}. اضغط على صنف من النتائج.", AppTheme.Danger);
        System.Media.SystemSounds.Beep.Play();
        FocusQuickSearch();
    }

    private void AddCatalogRowToCart(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _gridCatalog.Rows.Count)
            return;
        var id = _gridCatalog.Rows[rowIndex].Cells["Id"].Value?.ToString();
        var med = _catalogCache.FirstOrDefault(m => m.Id == id);
        if (med is null)
            return;

        if (AddMedicineToCart(med, PackagingUnitNames.Base, 1))
        {
            ReportAdded(med, $"تمت إضافة: {med.ArabicName} — حبة ×1 (غيّر العبوة من السلة إن لزم)");
            _txtQuick.Clear();
            ShowSuggestions(false);
            FocusBarcodeInput();
        }
    }

    private bool AddMedicineToCart(Medicine med, string unitNameAr, int factor)
    {
        unitNameAr = string.IsNullOrWhiteSpace(unitNameAr) ? PackagingUnitNames.Base : unitNameAr.Trim();
        factor = Math.Max(1, factor);
        // A medicine sold only by the pack shows its own base name (e.g. باكت = 1) instead of حبة.
        if (factor == 1 && unitNameAr == PackagingUnitNames.Base)
            unitNameAr = PackagingUnitRules.BaseDisplayName(UnitsFor(med.Id).Select(u => (u.UnitNameAr, u.FactorToBase)));

        var existing = _cart.FirstOrDefault(c =>
            c.MedicineId == med.Id &&
            c.PackagingFactor == factor &&
            string.Equals(c.PackagingUnitNameAr, unitNameAr, StringComparison.Ordinal));
        if (existing is not null)
        {
            var nextBase = (existing.PackagingQty + 1) * existing.PackagingFactor;
            if (RejectQuantity(med.Id, med.ArabicName, nextBase, med.TotalQuantity) is { } rejection)
            {
                AppTheme.ShowRtlMessage(this, rejection, "لا يمكن البيع", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            existing.PackagingQty++;
            existing.AvailableStockBase = med.TotalQuantity;
            existing.NearestExpiryDate = med.NearestExpiryDate;
            RenderCart(existing.LineId);
            return true;
        }

        if (RejectQuantity(med.Id, med.ArabicName, factor, med.TotalQuantity) is { } refused)
        {
            AppTheme.ShowRtlMessage(this, refused, "لا يمكن البيع", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var line = new CartLine
        {
            MedicineId = med.Id,
            MedicineCode = med.Code,
            ArabicName = med.ArabicName,
            Barcode = med.Barcode,
            BaseUnitPriceMinor = med.SalePriceMinor,
            UnitSalePriceMinor = UnitSalePrice(med.Id, unitNameAr, factor),
            PackagingQty = 1,
            PackagingUnitNameAr = unitNameAr,
            PackagingFactor = factor,
            AvailableStockBase = med.TotalQuantity,
            NearestExpiryDate = med.NearestExpiryDate
        };
        _cart.Add(line);
        _cartPager.GoToIndex(_cart.Count - 1);
        RenderCart(line.LineId);
        return true;
    }

    private int ExpiryAlertDays => SaleAlertRules.NormalizeExpiryAlertDays(_services.CurrentSettings.ExpiryAlertDays);

    private bool IsNearExpiry(string? expiryDate) =>
        SaleAlertRules.IsNearExpiry(expiryDate, DateTime.Today, ExpiryAlertDays);

    /// <summary>Success feedback, replaced by a visible warning when the item's nearest batch is close to expiry.</summary>
    private void ReportAdded(Medicine med, string successText)
    {
        if (ShowsStock && _cart.Where(c => c.MedicineId == med.Id).Sum(c => (long)c.PackagingQty * c.PackagingFactor) > med.TotalQuantity)
        {
            SetFeedback(successText + " · الرصيد لا يكفي، وسيُسجَّل النقص للتسوية", AppTheme.Warning);
            return;
        }

        if (IsNearExpiry(med.NearestExpiryDate)
            && SaleAlertRules.DaysUntilExpiry(med.NearestExpiryDate, DateTime.Today) is int daysLeft)
        {
            SetFeedback(successText + " · " + SaleAlertRules.NearExpiryMessage(med.ArabicName, med.NearestExpiryDate!, daysLeft),
                AppTheme.Warning);
            return;
        }

        SetFeedback(successText, AppTheme.Success);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int NearExpiryLineCount => _cart.Count(c => IsNearExpiry(c.NearestExpiryDate));

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool StatusIsWarning => _lblScanFeedback.BackColor == AppTheme.PrimaryLight;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string DiscountCaptionText => _lblDiscountCaption.Text.Trim('\u200F', '\u202B', '\u202C');

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool DiscountAlertActive => _discountAlertActive;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool DiscountReasonVisible => _txtDiscountReason.Visible;

    public void SetDiscountForTests(decimal amount) => _numDiscount.Value = amount;

    private List<SaleCheckoutItemRequest> CheckoutItems() => _cart.Select(c => new SaleCheckoutItemRequest
    {
        MedicineId = c.MedicineId,
        Quantity = c.PackagingQty,
        UnitPriceMinor = c.PricePerChosenUnitMinor,
        PackagingUnitNameAr = c.PackagingUnitNameAr,
        PackagingFactor = c.PackagingFactor
    }).ToList();

    /// <summary>Adds one base unit of the medicine, as scanning it does.</summary>
    public bool AddToCartForTests(string medicineId) =>
        AddMedicineToCart(_services.Medicines.GetById(medicineId)!, PackagingUnitNames.Base, 1);

    /// <summary>Switches the last cart line to another packaging unit, as the line-unit picker does.</summary>
    public void SetLastLineUnitForTests(string unitName) => ApplyUnitToLine(_cart[^1], unitName);

    public void SetLastLineQuantityForTests(int packagingQty)
    {
        _cart[^1].PackagingQty = packagingQty;
        RenderCart(_cart[^1].LineId);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public (long UnitPriceMinor, long LineTotalMinor) LastLinePriceForTests =>
        (_cart[^1].PricePerChosenUnitMinor, _cart[^1].LineTotalMinor);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<SaleCheckoutItemRequest> CheckoutItemsForTests => CheckoutItems();

    /// <summary>Custom sale price of a medicine's packaging unit (matched by name and factor), if one is set.</summary>
    private long? UnitSalePrice(string medicineId, string unitNameAr, int factor) =>
        UnitsFor(medicineId).FirstOrDefault(u =>
            u.FactorToBase == factor && string.Equals(u.UnitNameAr, unitNameAr, StringComparison.Ordinal))?.SalePriceMinor;

    private IReadOnlyList<MedicineUnit> UnitsFor(string medicineId)
    {
        if (_unitsCache.TryGetValue(medicineId, out var cached))
            return cached;

        var list = _services.MedicineUnits.ListForMedicine(medicineId).ToList();
        if (list.Count == 0)
        {
            _services.MedicineUnits.EnsureBaseUnit(medicineId, _services.RequireUserId());
            list = _services.MedicineUnits.ListForMedicine(medicineId).ToList();
        }

        if (list.Count == 0)
        {
            list =
            [
                new MedicineUnit
                {
                    MedicineId = medicineId,
                    UnitNameAr = PackagingUnitNames.Base,
                    FactorToBase = 1
                }
            ];
        }

        list = PackagingUnitRules.SelectableUnits(list).ToList();
        _unitsCache[medicineId] = list;
        return list;
    }

    private void FocusManualQuantity()
    {
        if (_cart.Count == 0 || _gridCart.Rows.Count == 0)
            return;
        if (_gridCart.IsCurrentCellInEditMode && !QuantityInputFocused)
            _gridCart.EndEdit();
        // From the entry row, F4 edits the most recently added line.
        if (SelectedCartLine() is null)
        {
            var lastVisible = LastCartItemRow();
            if (lastVisible is not null)
                lastVisible.Selected = true;
        }
        var row = _gridCart.SelectedRows.Count > 0 ? _gridCart.SelectedRows[0] : LastCartItemRow();
        if (row is null)
            return;
        _gridCart.CurrentCell = row.Cells["Qty"];
        _gridCart.BeginEdit(true);
        if (_gridCart.EditingControl is TextBox editor && IsHandleCreated)
        {
            BeginInvoke(() =>
            {
                if (editor.IsDisposed)
                    return;
                editor.Focus();
                editor.SelectAll();
            });
        }
    }

    private void QuantityEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
            return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        CommitTypedQuantity();
    }

    private bool CommitTypedQuantity()
    {
        if (_committingQty)
            return true;
        var line = SelectedCartLine();
        if (line is null)
            return false;

        _committingQty = true;
        try
        {
            if (!TryParseQuantityText(out var qty))
            {
                RejectQuantity(line.LineId, "أدخل كمية صحيحة أكبر من صفر.");
                return false;
            }

            CloseQuantityEditor();
            if (!SetCartQty(line, qty))
            {
                FocusManualQuantity();
                return false;
            }

            FocusBarcodeInput();
            return true;
        }
        finally
        {
            _committingQty = false;
        }
    }

    private void ApplyEditedQuantity(string? lineId, string? text, bool reopenOnError)
    {
        if (_committingQty)
            return;
        var line = _cart.FirstOrDefault(c => c.LineId == lineId);
        if (line is null)
            return;
        if (!int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var qty)
            && !int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out qty))
        {
            RejectQuantity(line.LineId, "أدخل كمية صحيحة أكبر من صفر.");
            return;
        }

        if (!SetCartQty(line, qty) && reopenOnError)
            FocusManualQuantity();
        else if (line.PackagingQty != qty)
            RenderCart(line.LineId);
    }

    private void CloseQuantityEditor()
    {
        if (!_gridCart.IsCurrentCellInEditMode)
            return;
        _gridCart.CancelEdit();
        _gridCart.EndEdit();
    }

    private void AdjustSelectedCartQty(int delta)
    {
        var line = SelectedCartLine();
        if (line is null)
            return;
        try
        {
            if (!TryReadQuantity(line, out var typed))
            {
                RejectQuantity(line.LineId, "أدخل كمية صحيحة أكبر من صفر.");
                return;
            }

            CloseQuantityEditor();
            if (!SetCartQty(line, typed + delta))
                FocusManualQuantity();
        }
        finally
        {
            _skipCellQtyCommit = false;
        }
    }

    private bool TryReadQuantity(CartLine line, out int qty)
    {
        if (QuantityInputFocused)
            return TryParseQuantityText(out qty);

        var cellText = SelectedQuantityCellText();
        if (!string.IsNullOrWhiteSpace(cellText))
        {
            var trimmed = cellText.Trim();
            if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.CurrentCulture, out qty)
                || int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out qty))
                return true;
            return false;
        }

        qty = line.PackagingQty;
        return true;
    }

    private string? SelectedQuantityCellText()
    {
        if (_gridCart.SelectedRows.Count == 0)
            return null;
        return Convert.ToString(_gridCart.SelectedRows[0].Cells["Qty"].Value);
    }

    private bool TryParseQuantityText(out int qty)
    {
        var text = QuantityText.Trim();
        if (int.TryParse(text, NumberStyles.None, CultureInfo.CurrentCulture, out qty))
            return true;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out qty);
    }

    private void RejectQuantity(string lineId, string message)
    {
        SetFeedback(message, AppTheme.Warning);
        CloseQuantityEditor();
        RenderCart(lineId);
        FocusManualQuantity();
    }

    private bool SetCartQty(CartLine line, int newQty)
    {
        if (newQty == line.PackagingQty)
            return true;
        if (newQty <= 0)
        {
            SetFeedback("لا يمكن تقليل الكمية عن 1. استخدم «حذف» لإزالة السطر من السلة.", AppTheme.Warning);
            return false;
        }

        int nextBase;
        try
        {
            nextBase = PackagingUnitRules.ToBaseQuantity(newQty, Math.Max(1, line.PackagingFactor));
        }
        catch (ArgumentException ex)
        {
            SetFeedback(ex.Message, AppTheme.Warning);
            return false;
        }

        if (RejectQuantity(line.MedicineId, line.ArabicName, nextBase, line.AvailableStockBase) is { } rejection)
        {
            SetFeedback(rejection, AppTheme.Warning);
            return false;
        }

        line.PackagingQty = newQty;
        RenderCart(line.LineId);
        return true;
    }

    private void RemoveSelectedCartLine()
    {
        var line = SelectedCartLine();
        if (line is null) return;
        _cart.RemoveAll(c => c.LineId == line.LineId);
        RenderCart();
    }

    private CartLine? SelectedCartLine()
    {
        if (_gridCart.SelectedRows.Count == 0) return null;
        var id = _gridCart.SelectedRows[0].Cells["LineId"].Value?.ToString();
        return _cart.FirstOrDefault(c => c.LineId == id);
    }

    private void ClearCart()
    {
        if (_cart.Count == 0)
            return;

        var answer = AppTheme.ShowRtlMessage(this,
            "هل تريد إفراغ السلة؟ ستُزال كل الأصناف من عملية البيع الحالية.",
            "إفراغ السلة",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes)
            return;

        ResetCart();
        SetFeedback("تم إفراغ السلة.", AppTheme.TextMuted);
    }

    private void ResetCart()
    {
        _cart.Clear();
        _numDiscount.Value = 0;
        _txtDiscountReason.Clear();
        RenderCart();
        FocusBarcodeInput();
    }

    private void RenderCart(string? selectLineId = null)
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _suppressCartEvents = true;
        try
        {
            _cartPager.Bind(_cart.Count);
            if (!string.IsNullOrEmpty(selectLineId))
            {
                var selectedIndex = _cart.FindIndex(c => c.LineId == selectLineId);
                if (selectedIndex >= 0)
                    _cartPager.JumpToIndex(selectedIndex);
            }
            _gridCart.Rows.Clear();
            foreach (var line in _cartPager.CurrentSlice(_cart))
            {
                var units = UnitsFor(line.MedicineId);
                var idx = _gridCart.Rows.Add();
                var row = _gridCart.Rows[idx];
                row.Cells["LineId"].Value = line.LineId;
                row.Cells[AppTheme.RowNumberColumn].Value = _cartPager.Offset + idx + 1;
                row.Cells["Code"].Value = string.IsNullOrWhiteSpace(line.MedicineCode) ? "-" : line.MedicineCode;
                row.Cells["Code"].ReadOnly = true;
                row.Cells["Name"].Value = line.ArabicName;
                row.Cells["Name"].ReadOnly = true;

                if (row.Cells["Unit"] is DataGridViewComboBoxCell combo)
                {
                    combo.Items.Clear();
                    foreach (var u in units)
                        combo.Items.Add(u.UnitNameAr);
                    if (!combo.Items.Contains(line.PackagingUnitNameAr))
                        combo.Items.Add(line.PackagingUnitNameAr);
                    combo.Value = line.PackagingUnitNameAr;
                }

                row.Cells["Qty"].Value = line.PackagingQty;
                row.Cells["BaseEq"].Value = line.BaseQty;
                row.Cells["UnitPrice"].Value = Money.Format(line.PricePerChosenUnitMinor, cur);
                row.Cells["Total"].Value = Money.Format(line.LineTotalMinor, cur);
                if (IsNearExpiry(line.NearestExpiryDate))
                {
                    row.DefaultCellStyle.BackColor = AppTheme.PrimaryLight;
                    row.DefaultCellStyle.ForeColor = AppTheme.TextPrimary;
                    row.Cells["Name"].ToolTipText = $"قريب من انتهاء الصلاحية: أقرب تشغيلة تنتهي {line.NearestExpiryDate}";
                }
            }

            // Trailing blank row: type a code in «الرمز», or a barcode / name in «الصنف».
            var entry = _gridCart.Rows[_gridCart.Rows.Add()];
            entry.Tag = EntryRowTag;
            foreach (DataGridViewCell cell in entry.Cells)
                cell.ReadOnly = cell.OwningColumn?.Name is not ("Name" or "Code");
            entry.Cells["Code"].Style.Padding = new Padding(EntryInset, 0, EntryInset, 0);
            entry.Cells["Name"].Style.Padding = new Padding(EntryInset, 0, EntryInset, 0);
        }
        finally
        {
            _suppressCartEvents = false;
        }

        var nearExpiry = NearExpiryLineCount;
        _lblCartCount.Text = _cart.Count == 0
            ? "\u200F0 أصناف"
            : $"\u200F{_cart.Count} أصناف · {_cart.Sum(c => c.BaseQty)} حبة"
              + (nearExpiry > 0 ? $" · {nearExpiry} قريب الانتهاء" : "");

        if (!string.IsNullOrEmpty(selectLineId))
        {
            foreach (DataGridViewRow row in _gridCart.Rows)
            {
                if (row.Cells["LineId"].Value?.ToString() == selectLineId)
                {
                    row.Selected = true;
                    if (row.Cells["Qty"] is DataGridViewCell qtyCell && !qtyCell.ReadOnly)
                        _gridCart.CurrentCell = qtyCell;
                    else
                        _gridCart.CurrentCell = row.Cells["Name"];
                    break;
                }
            }
        }

        SyncToolbarUnitFromSelection();
        UpdateTotalsDisplay();
    }

    private void GridCart_CellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_suppressCartEvents || e.RowIndex < 0)
            return;
        if (_gridCart.Columns[e.ColumnIndex].Name != "Unit")
            return;

        var row = _gridCart.Rows[e.RowIndex];
        var lineId = row.Cells["LineId"].Value?.ToString();
        var line = _cart.FirstOrDefault(c => c.LineId == lineId);
        if (line is null)
            return;

        var unitName = Convert.ToString(row.Cells["Unit"].Value)?.Trim();
        if (string.IsNullOrWhiteSpace(unitName))
            return;

        ApplyUnitToLine(line, unitName);
    }

    private void SyncToolbarUnitFromSelection()
    {
        var line = SelectedCartLine();
        _suppressLineUnitEvents = true;
        try
        {
            _cmbLineUnit.Items.Clear();
            if (line is null)
            {
                ShowDefaultLineUnit();
                return;
            }

            foreach (var u in UnitsFor(line.MedicineId))
                _cmbLineUnit.Items.Add(u.UnitNameAr);
            if (_cmbLineUnit.Items.Count == 0)
                _cmbLineUnit.Items.Add(PackagingUnitNames.Base);

            var idx = -1;
            for (var i = 0; i < _cmbLineUnit.Items.Count; i++)
            {
                if (string.Equals(_cmbLineUnit.Items[i]?.ToString(), line.PackagingUnitNameAr, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }

            _cmbLineUnit.SelectedIndex = idx >= 0 ? idx : 0;
            _cmbLineUnit.Enabled = _cmbLineUnit.Items.Count > 0;
        }
        finally
        {
            _suppressLineUnitEvents = false;
        }
    }

    /// <summary>No line selected: show the base unit (disabled) instead of a blank box.</summary>
    private void ShowDefaultLineUnit()
    {
        var suppressed = _suppressLineUnitEvents;
        _suppressLineUnitEvents = true;
        try
        {
            _cmbLineUnit.Items.Clear();
            _cmbLineUnit.Items.Add(PackagingUnitNames.Base);
            _cmbLineUnit.SelectedIndex = 0;
            _cmbLineUnit.Enabled = false;
        }
        finally
        {
            _suppressLineUnitEvents = suppressed;
        }
    }

    private void ApplyUnitFromToolbar()
    {
        if (_suppressLineUnitEvents)
            return;
        var line = SelectedCartLine();
        if (line is null)
            return;
        var unitName = _cmbLineUnit.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(unitName))
            return;
        if (string.Equals(unitName, line.PackagingUnitNameAr, StringComparison.Ordinal))
            return;
        ApplyUnitToLine(line, unitName);
    }

    private void ApplyUnitToLine(CartLine line, string unitName)
    {
        var unit = UnitsFor(line.MedicineId)
            .FirstOrDefault(u => string.Equals(u.UnitNameAr, unitName, StringComparison.Ordinal));
        var factor = Math.Max(1, unit?.FactorToBase ?? 1);
        var name = unit?.UnitNameAr ?? unitName.Trim();

        if (string.Equals(line.PackagingUnitNameAr, name, StringComparison.Ordinal) && line.PackagingFactor == factor)
            return;

        var nextBase = line.PackagingQty * factor;
        if (RejectQuantity(line.MedicineId, line.ArabicName, nextBase, line.AvailableStockBase) is { } rejection)
        {
            AppTheme.ShowRtlMessage(this,
                rejection,
                "لا يمكن البيع",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RenderCart(line.LineId);
            SyncToolbarUnitFromSelection();
            return;
        }

        var other = _cart.FirstOrDefault(c =>
            c.LineId != line.LineId &&
            c.MedicineId == line.MedicineId &&
            c.PackagingFactor == factor &&
            string.Equals(c.PackagingUnitNameAr, name, StringComparison.Ordinal));
        if (other is not null)
        {
            var mergedBase = (other.PackagingQty + line.PackagingQty) * factor;
            if (RejectQuantity(line.MedicineId, line.ArabicName, mergedBase, line.AvailableStockBase) is { } mergeRejection)
            {
                AppTheme.ShowRtlMessage(this, mergeRejection, "لا يمكن البيع",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                RenderCart(line.LineId);
                SyncToolbarUnitFromSelection();
                return;
            }

            other.PackagingQty += line.PackagingQty;
            _cart.RemoveAll(c => c.LineId == line.LineId);
            RenderCart(other.LineId);
            SyncToolbarUnitFromSelection();
            return;
        }

        line.PackagingUnitNameAr = name;
        line.PackagingFactor = factor;
        line.UnitSalePriceMinor = unit?.SalePriceMinor;
        RenderCart(line.LineId);
        SyncToolbarUnitFromSelection();
    }

    private void UpdateTotalsDisplay()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var requested = Money.FromDecimal(_numDiscount.Value);
        if (requested > subtotal)
            SetFeedback("الخصم لا يمكن أن يتجاوز المجموع الفرعي.", AppTheme.Warning);

        var discount = requested > subtotal ? subtotal : requested;
        var net = subtotal - discount;

        _lblSubtotal.Text = PopupStyle.Rtl(Money.Format(subtotal, cur));
        _lblNetTotal.Text = PopupStyle.Rtl(Money.Format(net, cur));
        SyncDiscountReasonField(requested);
        SyncDiscountAlert(discount, subtotal);
        UpdateActionState();
    }

    private bool MayExceedDiscountLimit => OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.SaleDiscountApprove);

    /// <summary>Shows the discount as a percentage and flags it when above the approved limit.</summary>
    private void SyncDiscountAlert(long discountMinor, long subtotalMinor)
    {
        string Warning(decimal percent, decimal limit) => MayExceedDiscountLimit
            ? SaleAlertRules.DiscountThresholdMessage(percent, limit)
            : SaleAlertRules.DiscountApprovalRequiredMessage(percent, limit);
        var threshold = SaleAlertRules.NormalizeDiscountAlertPercent(_services.CurrentSettings.DiscountAlertPercent);
        var percent = SaleAlertRules.DiscountPercent(discountMinor, subtotalMinor);
        var exceeds = SaleAlertRules.ExceedsDiscountThreshold(discountMinor, subtotalMinor, threshold);

        _lblDiscountCaption.Text = PopupStyle.Rtl(discountMinor <= 0
            ? "الخصم"
            : exceeds
                ? $"الخصم {SaleAlertRules.FormatPercent(percent)} فوق الحد"
                : $"الخصم {SaleAlertRules.FormatPercent(percent)}");
        _lblDiscountCaption.ForeColor = exceeds ? Color.White : AppTheme.TextMuted;
        _lblDiscountCaption.BackColor = exceeds ? AppTheme.SidebarBg : Color.Transparent;
        _tips.SetToolTip(_lblDiscountCaption, exceeds
            ? Warning(percent, threshold)
            : $"حد تنبيه الخصم المعتمد: {SaleAlertRules.FormatPercent(threshold)}");

        // Said again when the percentage changes, so the message never shows an older one.
        if (exceeds && percent != _warnedDiscountPercent)
            SetFeedback(Warning(percent, threshold), AppTheme.Warning);
        _discountAlertActive = exceeds;
        _warnedDiscountPercent = exceeds ? percent : 0;
    }

    private void SyncDiscountReasonField(long discountMinor)
    {
        var needsReason = discountMinor > 0;
        _lblDiscountReasonCaption.Visible = needsReason;
        _txtDiscountReason.Visible = needsReason;
        if (!needsReason)
        {
            if (!string.IsNullOrEmpty(_txtDiscountReason.Text))
                _txtDiscountReason.Clear();
            _txtDiscountReason.ReadOnly = true;
            _txtDiscountReason.Enabled = false;
            _totalsGrid.ColumnStyles[_totalsColReason].Width = 0;
            return;
        }

        _txtDiscountReason.Enabled = true;
        _txtDiscountReason.ReadOnly = false;
        // Narrow windows give the reason what the other columns leave, so the save button is never cut.
        var others = _totalsGrid.ColumnStyles.Cast<ColumnStyle>()
            .Where((c, i) => i != _totalsColReason && c.SizeType == SizeType.Absolute).Sum(c => c.Width);
        _totalsGrid.ColumnStyles[_totalsColReason].Width =
            Math.Clamp(_totalsGrid.ClientSize.Width - others, 120f, DiscountReasonWidth);
    }

    /// <summary>
    /// Krypton clips Arabic ascenders (the stalk of ظ) to its measured text line, so the label is a plain
    /// Label inset inside the button (clicks forwarded; colours follow the enabled state).
    /// </summary>
    private void BuildCheckoutLabel()
    {
        var label = new Label
        {
            Name = "checkout_label",
            Text = PopupStyle.Rtl(_btnCheckout.Text),
            Font = _btnCheckout.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(11f),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = false,
            Cursor = Cursors.Hand
        };
        void Sync()
        {
            label.BackColor = _btnCheckout.Enabled ? AppTheme.PrimaryDark : Color.FromArgb(226, 232, 240);
            label.ForeColor = _btnCheckout.Enabled ? Color.White : AppTheme.TextMuted;
            label.Cursor = _btnCheckout.Enabled ? Cursors.Hand : Cursors.Default;
        }
        void Place() => label.SetBounds(4, 4, Math.Max(8, _btnCheckout.Width - 8), Math.Max(8, _btnCheckout.Height - 8));
        label.Click += (_, _) =>
        {
            if (_btnCheckout.Enabled)
                _btnCheckout.PerformClick();
        };
        _btnCheckout.EnabledChanged += (_, _) => Sync();
        _btnCheckout.TextChanged += (_, _) => label.Text = PopupStyle.Rtl(_btnCheckout.Text);
        _btnCheckout.SizeChanged += (_, _) => Place();
        _btnCheckout.Controls.Add(label);
        Sync();
        Place();
    }
    private void QuickKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter:
                e.SuppressKeyPress = true;
                HandleQuickEnter();
                break;
            case Keys.Down or Keys.Up when _suggestPanel.Visible && _gridCatalog.Rows.Count > 0:
            {
                var idx = _gridCatalog.CurrentRow?.Index ?? -1;
                idx = Math.Clamp(idx + (e.KeyCode == Keys.Down ? 1 : -1), 0, _gridCatalog.Rows.Count - 1);
                SelectSuggestion(idx);
                e.Handled = e.SuppressKeyPress = true;
                break;
            }
            case Keys.Escape when _suggestPanel.Visible:
                ShowSuggestions(false);
                e.Handled = e.SuppressKeyPress = true;
                break;
        }
    }

    private DataGridViewRow? LastCartItemRow()
    {
        for (var i = _gridCart.Rows.Count - 1; i >= 0; i--)
        {
            if (!Equals(_gridCart.Rows[i].Tag, EntryRowTag))
                return _gridCart.Rows[i];
        }
        return null;
    }

    private void SelectSuggestion(int index)
    {
        if (index < 0 || index >= _gridCatalog.Rows.Count)
            return;
        _gridCatalog.CurrentCell = _gridCatalog.Rows[index].Cells["Name"];
        _gridCatalog.Rows[index].Selected = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SuggestionsVisible => _suggestPanel.Visible;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SuggestionCount => _gridCatalog.Rows.Count;

    private void ShowSuggestions(bool show)
    {
        _suggestPanel.Visible = show;
        if (show)
            PlaceSuggestions();
    }

    /// <summary>Clicking the search box brings back the last result list, even after the box was cleared.</summary>
    private void ReopenPreviousSearch()
    {
        if (IsDisposed || !_txtQuick.Focused)
            return;
        var current = _txtQuick.Text.Trim();
        if (current.Length == 0 && _lastSearchQuery.Length > 0)
        {
            _txtQuick.Text = _lastSearchQuery;
            _txtQuick.SelectionStart = _txtQuick.TextLength;
            _txtQuick.SelectionLength = 0;
            return;
        }

        if (current.Length > 0 && !_suggestPanel.Visible)
            FilterCatalogGrid();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string LastSearchQueryForTests => _lastSearchQuery;

    /// <summary>Types a medicine code into the entry row's «الرمز» cell and presses Enter.</summary>
    public void EnterCodeForTests(string code)
    {
        if (EntryRow is not { } entry)
            return;
        _gridCart.Focus();
        _gridCart.CurrentCell = entry.Cells["Code"];
        _gridCart.BeginEdit(true);
        if (_gridCart.EditingControl is TextBox box)
            box.Text = code;
        CommitEntry();
    }

    private void HideSuggestionsUnlessFocused()
    {
        if (IsDisposed || _txtQuick.ContainsFocus || _suggestPanel.ContainsFocus)
            return;
        ShowSuggestions(false);
    }

    /// <summary>Drops the match list right under the quick field, as wide as the field.</summary>
    private void PlaceSuggestions()
    {
        if (!_suggestPanel.Visible || !_txtQuick.IsHandleCreated)
            return;
        var origin = PointToClient(_txtQuick.PointToScreen(new Point(0, _txtQuick.Height + 2)));
        var rowH = _gridCatalog.Rows.Count > 0 ? _gridCatalog.Rows[0].Height : _gridCatalog.RowTemplate.Height;
        var rows = Math.Clamp(_gridCatalog.Rows.Count, 1, SuggestMaxRows);
        var wanted = _gridCatalog.Rows.Count == 0
            ? _lblCatalogEmpty.Font.Height + 32
            : _gridCatalog.ColumnHeadersHeight + rows * rowH + 4 + _catalogPager.Bar.Height;
        var room = Math.Max(80, ClientSize.Height - origin.Y - Padding.Bottom);
        _suggestPanel.SetBounds(origin.X, origin.Y, _txtQuick.Width, Math.Min(wanted, room));
        _suggestPanel.BringToFront();
    }

    private void UpdateActionState()
    {
        var hasCart = _cart.Count > 0;
        var cartSelected = hasCart && SelectedCartLine() is not null;
        _btnPlus.Enabled = cartSelected;
        _btnMinus.Enabled = cartSelected;
        _btnRemove.Enabled = cartSelected;
        _btnClear.Enabled = hasCart;

        // Disabled only for an empty cart; ProcessCheckout still rejects a discount above the subtotal.
        _btnCheckout.Enabled = hasCart;
    }

    private void ProcessCheckout()
    {
        if (!_btnCheckout.Enabled || _cart.Count == 0)
        {
            FocusBarcodeInput();
            return;
        }

        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var discount = Money.FromDecimal(_numDiscount.Value);
        if (discount > subtotal)
        {
            SetFeedback("الخصم لا يمكن أن يتجاوز المجموع الفرعي.", AppTheme.Warning);
            AppTheme.ShowRtlMessage(this,
                "الخصم لا يمكن أن يتجاوز المجموع الفرعي. عدّل قيمة الخصم ثم أعد المحاولة.",
                "خصم غير صالح",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var discountReason = _txtDiscountReason.Text.Trim();
        if (discount > 0 && string.IsNullOrWhiteSpace(discountReason))
        {
            SetFeedback("أدخل سبب الخصم", AppTheme.Warning);
            AppTheme.ShowRtlMessage(this, "أدخل سبب الخصم", "سبب الخصم",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _txtDiscountReason.Focus();
            return;
        }

        var netTotal = subtotal - discount;
        var cur = _services.CurrentSettings.CurrencySymbol;

        // Said before the payment window, not after it was filled in.
        if (_services.CurrentUser is { UsesCashierBoxes: true } cashier && _services.CashierShifts.GetDesk(cashier) is { IsActivated: true, OpenShift: null })
        {
            AppTheme.ShowRtlMessage(this, CashierShiftRules.ShiftRequiredMessage, "الوردية غير مفتوحة", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string? discountApproverId = null;
        var limit = _services.CurrentSettings.DiscountAlertPercent;
        if (!MayExceedDiscountLimit && SaleAlertRules.ExceedsDiscountThreshold(discount, subtotal, limit))
        {
            using var approval = new DiscountApprovalForm(_services,
                SaleAlertRules.DiscountApprovalRequiredMessage(SaleAlertRules.DiscountPercent(discount, subtotal), limit),
                $"الخصم: {Money.Format(discount, cur)} من {Money.Format(subtotal, cur)}، السبب: {discountReason}");
            if (approval.ShowDialog(FindForm()) != DialogResult.OK)
                return;
            discountApproverId = approval.ApproverId;
        }

        try
        {
            using var dlg = new CheckoutDialog(_services, subtotal, discount, netTotal, cur);
            AppTheme.PolishText(dlg);
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
                return;

            var sale = _services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CustomerId = dlg.CustomerId,
                CustomerName = string.IsNullOrWhiteSpace(dlg.CustomerName) ? null : dlg.CustomerName,
                DiscountMinor = discount,
                DiscountReason = discount > 0 ? discountReason : null,
                DiscountApprovedByUserId = discountApproverId,
                PaidAmountMinor = dlg.PaidAmountMinor,
                PaymentMethod = dlg.PaymentMethod,
                FinancialAccountId = dlg.FinancialAccountId,
                ForeignTenderedMinor = dlg.ForeignTenderedMinor,
                ExchangeRate = dlg.ExchangeRate,
                DueDate = dlg.DueDate,
                CashierUserId = _services.RequireUserId(),
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Items = CheckoutItems()
            });

            _services.SyncCoordinator.NotifyLocalChange();

            if (dlg.ShouldPrintReceipt)
            {
                ReceiptPrinter.PrintSaleAtCheckout(sale, _services.CurrentSettings, previewOnly: dlg.ShouldPreviewOnly, owner: FindForm());
            }

            SetFeedback($"تم البيع بنجاح. الفاتورة {sale.InvoiceNumber}.", AppTheme.Success);
            ResetCart();
            RefreshData();
        }
        catch (Exception ex)
        {
            _services.Notifications.ReportFailure(NotificationOperations.Sale, ex);
            SetFeedback(ex.Message, AppTheme.Danger);
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر إتمام البيع",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowCatalogEmpty(bool empty)
    {
        _lblCatalogEmpty.Visible = empty;
        _gridCatalog.Visible = !empty;
    }

    private void SetFeedback(string text, Color color)
    {
        _lblScanFeedback.Text = text.StartsWith('\u200F') ? text : "\u200F" + text;
        // Two-hue palette: warnings and errors differ by band, not only by text colour (AA contrast on each).
        if (color == AppTheme.Danger)
        {
            _lblScanFeedback.ForeColor = Color.White;
            _lblScanFeedback.BackColor = AppTheme.SidebarBg;
        }
        else if (color == AppTheme.Warning)
        {
            _lblScanFeedback.ForeColor = AppTheme.TextPrimary;
            _lblScanFeedback.BackColor = AppTheme.PrimaryLight;
        }
        else
        {
            _lblScanFeedback.ForeColor = color == AppTheme.Success ? AppTheme.PrimaryDark : color;
            _lblScanFeedback.BackColor = Color.Transparent;
        }
        _lblScanFeedback.AutoEllipsis = false;
        _tips.SetToolTip(_lblScanFeedback, text);
    }

    private static Panel CreateSectionHeader(string title, Control? trailing = null)
    {
        var titleFont = AppTheme.FontBold(12f);
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = titleFont.Height + 20,
            BackColor = Color.FromArgb(240, 253, 250),
            Padding = new Padding(10, 6, 10, 6),
            RightToLeft = RightToLeft.No
        };
        var lblTitle = new Label
        {
            Text = title.StartsWith('\u200F') ? title : "\u200F" + title,
            Font = titleFont,
            ForeColor = AppTheme.PrimaryDark,
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoEllipsis = false,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(4, 2, 0, 2)
        };
        if (trailing is not null)
        {
            trailing.AutoSize = false;
            trailing.Dock = DockStyle.Fill;
            if (trailing is Label trailingLabel)
                trailingLabel.TextAlign = ContentAlignment.MiddleLeft;
            header.Controls.Add(trailing);
        }
        header.Controls.Add(lblTitle);
        return header;
    }

    private static Label EmptyHint(string text) => new()
    {
        Text = text.StartsWith('\u200F') ? text : "\u200F" + text,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        Font = AppTheme.FontRegular(12f),
        ForeColor = AppTheme.TextMuted,
        BackColor = Color.White,
        RightToLeft = RightToLeft.No,
        AutoEllipsis = false,
        Visible = false
    };

    private static Label ValueLabel(Font font, Color color) => new()
    {
        Text = Money.Format(0, ""),
        Font = font,
        ForeColor = color,
        Dock = DockStyle.Fill,
        RightToLeft = RightToLeft.No,
        AutoEllipsis = false,
        TextAlign = ContentAlignment.MiddleRight
    };

    private static Label CaptionLabel(string text, bool bold = false) => new()
    {
        Text = PopupStyle.Rtl(text),
        Font = bold ? AppTheme.FontBold(12f) : AppTheme.FontRegular(10.5f),
        ForeColor = bold ? AppTheme.TextPrimary : AppTheme.TextMuted,
        Dock = DockStyle.Fill,
        RightToLeft = RightToLeft.No,
        AutoEllipsis = false,
        TextAlign = ContentAlignment.MiddleRight
    };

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
            if (e.RowIndex < 0)
                return;
            e.CellStyle.Alignment = grid.Columns[e.ColumnIndex].Name is "Qty" or AppTheme.RowNumberColumn
                ? DataGridViewContentAlignment.MiddleCenter
                : DataGridViewContentAlignment.MiddleLeft;
        };
    }

    /// <summary>Same look as the cart toolbar buttons: white, 1px slate border, rounding 8, bold 10.5.</summary>
    private static void StyleToolbarCombo(KryptonComboBox combo, int height)
    {
        var font = AppTheme.FontBold(10.5f);
        var disabledBack = Color.FromArgb(241, 245, 249);
        void Border(PaletteBorder b, Color c)
        {
            b.Color1 = c;
            b.Color2 = c;
            b.Width = 1;
            b.Rounding = 8;
            b.Draw = InheritBool.True;
            b.DrawBorders = PaletteDrawBorders.All;
            b.ColorStyle = PaletteColorStyle.Solid;
        }
        Border(combo.StateCommon.ComboBox.Border, AppTheme.BorderColor);
        Border(combo.StateNormal.ComboBox.Border, AppTheme.BorderColor);
        Border(combo.StateActive.ComboBox.Border, AppTheme.Primary);
        Border(combo.StateDisabled.ComboBox.Border, Color.FromArgb(226, 232, 240));
        combo.StateCommon.ComboBox.Back.Color1 = Color.White;
        combo.StateDisabled.ComboBox.Back.Color1 = disabledBack;
        combo.StateCommon.ComboBox.Content.Font = font;
        combo.StateCommon.ComboBox.Content.Color1 = AppTheme.TextPrimary;
        combo.StateDisabled.ComboBox.Content.Color1 = AppTheme.TextMuted;
        // RTL: text from the right edge; the arrow sits on the inner (left) side with room to spare.
        combo.StateCommon.ComboBox.Content.Padding = new Padding(10, 2, 10, 2);
        combo.StateCommon.Item.Content.ShortText.Font = AppTheme.FontRegular(10.5f);
        ArabicDropDown.Attach(combo);
        combo.AlwaysActive = false;
        combo.Cursor = Cursors.Hand;
        combo.MinimumSize = new Size(130, height);
        combo.Size = new Size(140, height);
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
            var pad = new Padding(14, 0, 14, 0);
            var width = Math.Max(minWidth, textW + pad.Horizontal + 20);
            btn.MinimumSize = new Size(width, height);
            if (btn.Dock == DockStyle.None)
                btn.Size = new Size(width, height);
            else
                btn.Height = height;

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

    private static void MuteWhenDisabled(KryptonButton btn)
    {
        btn.StateDisabled.Back.Color1 = Color.FromArgb(226, 232, 240);
        btn.StateDisabled.Back.Color2 = Color.FromArgb(226, 232, 240);
        btn.StateDisabled.Border.Color1 = Color.FromArgb(203, 213, 225);
        btn.StateDisabled.Border.Color2 = Color.FromArgb(203, 213, 225);
        btn.StateDisabled.Content.ShortText.Color1 = AppTheme.TextMuted;
        btn.StateDisabled.Content.ShortText.Color2 = AppTheme.TextMuted;
        btn.StateDisabled.Content.ShortText.Font = btn.StateCommon.Content.ShortText.Font;
        btn.StateDisabled.Content.ShortText.TextH = PaletteRelativeAlign.Center;
        btn.StateDisabled.Content.ShortText.TextV = PaletteRelativeAlign.Center;
    }
}
