using System.ComponentModel;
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

public sealed class PosControl : UserControl, IRefreshableScreen
{
    private sealed class CartLine
    {
        public string LineId { get; set; } = Guid.NewGuid().ToString("N");
        public string MedicineId { get; set; } = string.Empty;
        public string ArabicName { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        /// <summary>Sale price per base unit (حبة).</summary>
        public long BaseUnitPriceMinor { get; set; }
        /// <summary>Entered qty in the chosen packaging unit.</summary>
        public int PackagingQty { get; set; }
        public string PackagingUnitNameAr { get; set; } = PackagingUnitNames.Base;
        public int PackagingFactor { get; set; } = 1;
        public int AvailableStockBase { get; set; }
        public int BaseQty => PackagingQty * Math.Max(1, PackagingFactor);
        public long PricePerChosenUnitMinor => BaseUnitPriceMinor * Math.Max(1, PackagingFactor);
        public long LineTotalMinor => BaseUnitPriceMinor * BaseQty;
    }

    private readonly AppServices _services;
    private readonly List<CartLine> _cart = [];
    private List<Medicine> _catalogCache = [];
    private readonly Dictionary<string, List<MedicineUnit>> _unitsCache = new(StringComparer.Ordinal);
    private readonly ToolTip _tips = new() { ShowAlways = true };
    private bool _suppressCartEvents;

    private readonly KryptonTextBox _txtQuick;
    private readonly KryptonDataGridView _gridCatalog;
    private readonly KryptonDataGridView _gridCart;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly KryptonTextBox _txtDiscountReason;
    private readonly Label _lblDiscountReasonCaption;
    private readonly Label _lblSubtotal;
    private readonly Label _lblNetTotal;
    private readonly Label _lblScanFeedback;
    private readonly Label _lblCartCount;
    private readonly Label _lblCatalogEmpty;
    private readonly Label _lblCartEmpty;
    private readonly KryptonButton _btnPlus;
    private readonly KryptonButton _btnMinus;
    private readonly KryptonButton _btnRemove;
    private readonly KryptonButton _btnClear;
    private readonly KryptonButton _btnCheckout;
    private readonly KryptonButton _btnSalesHistory;
    private readonly Panel _historyRow;
    private readonly KryptonComboBox _cmbLineUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _lblLineUnit = new();
    private bool _suppressLineUnitEvents;
    private bool _committingQty;
    private bool _skipCellQtyCommit;
    private readonly TableLayoutPanel _totalsGrid;
    private readonly int _totalsRowCaption;
    private readonly int _totalsRowDiscount;
    private readonly int _totalsRowReason;
    private readonly int _totalsRowNet;

    public PosControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 36;
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));

        var catalogCard = AppTheme.CreateCardPanel(new Padding(14));
        catalogCard.Dock = DockStyle.Fill;
        catalogCard.Margin = new Padding(8, 0, 0, 0);
        catalogCard.RightToLeft = RightToLeft.No;

        var feedbackFont = AppTheme.FontRegular(10.5f);
        var catalogHeader = CreateSectionHeader("إدخال سريع");
        var inputHeight = AppTheme.InputHeight(11f);
        var inputPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = inputHeight + feedbackFont.Height + 28,
            BackColor = Color.White,
            Padding = new Padding(0, 10, 0, 6),
            RightToLeft = RightToLeft.No
        };
        _txtQuick = new KryptonTextBox
        {
            Dock = DockStyle.Top,
            Height = inputHeight,
            // RTL paragraph so the Arabic cue and typed names read and align from the right.
            RightToLeft = RightToLeft.Yes
        };
        AppTheme.StyleTextBox(_txtQuick, 11f);
        AppTheme.CenterContainedText(_txtQuick);
        _txtQuick.CueHint.CueHintText = "باركود أو اسم الدواء";
        _txtQuick.CueHint.TextH = PaletteRelativeAlign.Near;
        _txtQuick.TextChanged += (_, _) => FilterCatalogGrid();
        _txtQuick.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            HandleQuickEnter();
        };
        _lblScanFeedback = new Label
        {
            Text = "\u200Fاضغط Enter للإضافة، أو انقر على النتيجة",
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
        inputPanel.Controls.Add(_lblScanFeedback);
        inputPanel.Controls.Add(_txtQuick);

        _gridCatalog = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCatalog);
        ApplyGridRtlAlignment(_gridCatalog);
        _gridCatalog.MultiSelect = false;
        _gridCatalog.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCatalog.Columns.Add("Id", "Id");
        _gridCatalog.Columns["Id"]!.Visible = false;
        _gridCatalog.Columns.Add("Name", "اسم الدواء");
        _gridCatalog.Columns.Add("Price", "سعر الحبة");
        _gridCatalog.Columns.Add("Stock", "المتاح (حبة)");
        _gridCatalog.Columns.Add("Expiry", "أقرب صلاحية");
        _gridCatalog.Columns["Name"]!.FillWeight = 42;
        _gridCatalog.Columns["Price"]!.FillWeight = 18;
        _gridCatalog.Columns["Stock"]!.FillWeight = 18;
        _gridCatalog.Columns["Expiry"]!.FillWeight = 22;
        // Single click / Enter = instant add (no confirm button).
        _gridCatalog.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            AddCatalogRowToCart(e.RowIndex);
        };
        _gridCatalog.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_gridCatalog.CurrentRow?.Index is int idx and >= 0)
                AddCatalogRowToCart(idx);
        };

        _lblCatalogEmpty = EmptyHint("لا توجد نتائج — امسح باركود أو ابحث بالاسم");
        var catalogBody = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        catalogBody.Controls.Add(_lblCatalogEmpty);
        catalogBody.Controls.Add(_gridCatalog);

        catalogCard.Controls.Add(catalogBody);
        catalogCard.Controls.Add(inputPanel);
        catalogCard.Controls.Add(catalogHeader);

        var cartCard = AppTheme.CreateCardPanel(new Padding(14));
        cartCard.Dock = DockStyle.Fill;
        cartCard.Margin = new Padding(0, 0, 8, 0);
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

        _btnPlus = new KryptonButton { Text = "+1", Margin = new Padding(4, 0, 0, 0) };
        _btnMinus = new KryptonButton { Text = "-1", Margin = new Padding(4, 0, 0, 0) };
        _btnRemove = new KryptonButton { Text = "حذف", Margin = new Padding(4, 0, 0, 0) };
        _btnClear = new KryptonButton { Text = "إفراغ", Margin = new Padding(4, 0, 0, 0) };
        AppTheme.StyleToolbarButton(_btnPlus);
        AppTheme.StyleToolbarButton(_btnMinus);
        AppTheme.StyleToolbarButton(_btnRemove, emphasize: true);
        AppTheme.StyleToolbarButton(_btnClear, emphasize: true);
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

        StyleToolbarCombo(_cmbLineUnit, actionBtnH);
        _cmbLineUnit.DropDownWidth = 180;
        ShowDefaultLineUnit();
        _cmbLineUnit.SelectedIndexChanged += (_, _) => ApplyUnitFromToolbar();
        var unitRowH = Math.Max(actionBtnH, _cmbLineUnit.Height);
        _lblLineUnit.Text = "عبوة السطر:";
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
        _gridCart.Columns.Add("Qty", "كمية");
        _gridCart.Columns.Add("BaseEq", "≈ حبة");
        _gridCart.Columns.Add("UnitPrice", "سعر العبوة");
        _gridCart.Columns.Add("Total", "الإجمالي");
        _gridCart.Columns["Name"]!.FillWeight = 30;
        _gridCart.Columns["Unit"]!.FillWeight = 16;
        _gridCart.Columns["Qty"]!.FillWeight = 14;
        _gridCart.Columns["Qty"]!.MinimumWidth = 84;
        _gridCart.Columns["BaseEq"]!.FillWeight = 12;
        _gridCart.Columns["UnitPrice"]!.FillWeight = 16;
        _gridCart.Columns["Total"]!.FillWeight = 16;
        _gridCart.Columns["Name"]!.ReadOnly = true;
        _gridCart.Columns["Unit"]!.ReadOnly = false;
        _gridCart.Columns["Qty"]!.ReadOnly = false;
        _gridCart.Columns["Qty"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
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
            if (_gridCart.IsCurrentCellDirty)
                _gridCart.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _gridCart.DataError += (_, e) => e.ThrowException = false;
        _gridCart.EditingControlShowing += (_, e) =>
        {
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

        _lblCartEmpty = EmptyHint("السلة فارغة — امسح باركود أو اضغط نتيجة البحث");
        var cartBody = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        cartBody.Controls.Add(_lblCartEmpty);
        cartBody.Controls.Add(_gridCart);

        var amountLine = AppTheme.InputHeight();
        var captionLine = AppTheme.FontRegular(10.5f).Height + 10;
        var checkoutBox = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(12, 6, 12, 6),
            RightToLeft = RightToLeft.No
        };

        _totalsRowCaption = 0;
        _totalsRowDiscount = 1;
        _totalsRowReason = 2;
        _totalsRowNet = 3;
        _totalsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = captionLine + amountLine + amountLine + captionLine + 8,
            ColumnCount = 2,
            RowCount = 4,
            BackColor = Color.FromArgb(248, 250, 252),
            RightToLeft = RightToLeft.Yes
        };
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        _totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        _totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, captionLine));
        _totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, amountLine));
        _totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, amountLine));
        _totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, captionLine));

        _lblSubtotal = ValueLabel(AppTheme.FontBold(10.5f), AppTheme.TextPrimary);
        _numDiscount = new KryptonNumericUpDown { DecimalPlaces = 2, Maximum = 1_000_000m, Minimum = 0m, Dock = DockStyle.Fill };
        AppTheme.StyleNumeric(_numDiscount);
        _numDiscount.RightToLeft = RightToLeft.Yes;
        AlignDiscount(_numDiscount);
        _numDiscount.ValueChanged += (_, _) => UpdateTotalsDisplay();
        _txtDiscountReason = new KryptonTextBox { Dock = DockStyle.Fill, Enabled = false, Visible = false };
        AppTheme.StyleTextBox(_txtDiscountReason, 10.5f);
        _txtDiscountReason.CueHint.CueHintText = "اكتب سبب الخصم…";
        _txtDiscountReason.RightToLeft = RightToLeft.Yes;
        _lblNetTotal = ValueLabel(AppTheme.FontBold(13f), AppTheme.PrimaryDark);
        _lblDiscountReasonCaption = CaptionLabel("سبب الخصم:");
        _lblDiscountReasonCaption.Visible = false;

        _totalsGrid.Controls.Add(CaptionLabel("المجموع الفرعي:"), 0, _totalsRowCaption);
        _totalsGrid.Controls.Add(_lblSubtotal, 1, _totalsRowCaption);
        _totalsGrid.Controls.Add(CaptionLabel("الخصم:"), 0, _totalsRowDiscount);
        _totalsGrid.Controls.Add(_numDiscount, 1, _totalsRowDiscount);
        _totalsGrid.Controls.Add(_lblDiscountReasonCaption, 0, _totalsRowReason);
        _totalsGrid.Controls.Add(_txtDiscountReason, 1, _totalsRowReason);
        _totalsGrid.Controls.Add(CaptionLabel("الإجمالي الصافي:", bold: true), 0, _totalsRowNet);
        _totalsGrid.Controls.Add(_lblNetTotal, 1, _totalsRowNet);

        _btnCheckout = new KryptonButton
        {
            Text = "إتمام البيع [F9]",
            Dock = DockStyle.Bottom,
            Enabled = false
        };
        AppTheme.StyleSuccessButton(_btnCheckout, 11f);
        _btnCheckout.Height = AppTheme.InputHeight(11f) + 8;
        FitActionButton(_btnCheckout, _btnCheckout.Height, 180);
        MuteWhenDisabled(_btnCheckout);
        _btnCheckout.Click += (_, _) => ProcessCheckout();

        _btnSalesHistory = new KryptonButton
        {
            Text = "سجل المبيعات",
            Dock = DockStyle.Right
        };
        AppTheme.StyleToolbarButton(_btnSalesHistory);
        _btnSalesHistory.MinimumSize = new Size(160, actionBtnH);
        _btnSalesHistory.Height = actionBtnH;
        _btnSalesHistory.Click += (_, _) => OpenSalesHistory();

        _historyRow = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = actionBtnH,
            BackColor = Color.White,
            Padding = new Padding(0, 0, 0, 0)
        };
        _btnSalesHistory.Width = 160;
        _historyRow.Controls.Add(_btnSalesHistory);

        checkoutBox.Controls.Add(_historyRow);
        checkoutBox.Controls.Add(_btnCheckout);
        checkoutBox.Controls.Add(_totalsGrid);
        checkoutBox.Height = _totalsGrid.Height + _historyRow.Height + _btnCheckout.Height + checkoutBox.Padding.Vertical + 12;

        cartCard.Controls.Add(cartBody);
        cartCard.Controls.Add(checkoutBox);
        cartCard.Controls.Add(cartHead);

        split.Controls.Add(catalogCard, 0, 0);
        split.Controls.Add(cartCard, 1, 0);
        Controls.Add(split);

        ShowCatalogEmpty(true);
        ShowCartEmpty(true);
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

    public void FocusBarcodeInput()
    {
        _txtQuick.Focus();
        _txtQuick.SelectAll();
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
        FilterCatalogGrid();
        UpdateTotalsDisplay();
        FocusBarcodeInput();
    }

    private void FilterCatalogGrid()
    {
        var q = _txtQuick.Text.Trim();
        var cur = _services.CurrentSettings.CurrencySymbol;
        IEnumerable<Medicine> filtered = _catalogCache;
        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = _catalogCache.Where(m =>
                m.ArabicName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(m.ScientificName) && m.ScientificName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(m.Barcode) && m.Barcode.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        _gridCatalog.Rows.Clear();
        foreach (var m in filtered.Take(150))
        {
            var idx = _gridCatalog.Rows.Add(
                m.Id,
                m.ArabicName,
                Money.Format(m.SalePriceMinor, cur),
                m.TotalQuantity,
                string.IsNullOrWhiteSpace(m.NearestExpiryDate) ? "-" : m.NearestExpiryDate);

            if (m.TotalQuantity <= 0)
                _gridCatalog.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Danger;
            else if (m.TotalQuantity <= m.ReorderLevel)
                _gridCatalog.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Warning;
        }

        if (_gridCatalog.Rows.Count > 0)
            _gridCatalog.ClearSelection();

        ShowCatalogEmpty(_gridCatalog.Rows.Count == 0);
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

        // Exact barcode → instant add as حبة ×1, clear search, refocus.
        var med = _services.Medicines.FindByBarcode(text);
        if (med is not null)
        {
            if (AddMedicineToCart(med, PackagingUnitNames.Base, 1))
            {
                SetFeedback($"تمت إضافة: {med.ArabicName} — حبة ×1", AppTheme.Success);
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
        FocusBarcodeInput();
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
            SetFeedback($"تمت إضافة: {med.ArabicName} — حبة ×1 (غيّر العبوة من السلة إن لزم)", AppTheme.Success);
            // Keep search text for multi-add; clear only after barcode path.
            FocusBarcodeInput();
        }
    }

    private bool AddMedicineToCart(Medicine med, string unitNameAr, int factor)
    {
        if (med.TotalQuantity <= 0)
        {
            AppTheme.ShowRtlMessage(this, $"لا توجد كمية قابلة للبيع من «{med.ArabicName}». الكمية المتاحة غير منتهية الصلاحية: 0.",
                "غير قابل للبيع", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        unitNameAr = string.IsNullOrWhiteSpace(unitNameAr) ? PackagingUnitNames.Base : unitNameAr.Trim();
        factor = Math.Max(1, factor);

        var existing = _cart.FirstOrDefault(c =>
            c.MedicineId == med.Id &&
            c.PackagingFactor == factor &&
            string.Equals(c.PackagingUnitNameAr, unitNameAr, StringComparison.Ordinal));
        if (existing is not null)
        {
            var nextBase = (existing.PackagingQty + 1) * existing.PackagingFactor;
            if (nextBase > med.TotalQuantity)
            {
                AppTheme.ShowRtlMessage(this, $"الكمية المطلوبة أكبر من المخزون القابل للبيع من «{med.ArabicName}». المتاح غير منتهي الصلاحية: {med.TotalQuantity} حبة.",
                    "كمية غير كافية", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            existing.PackagingQty++;
            existing.AvailableStockBase = med.TotalQuantity;
            RenderCart(existing.LineId);
            return true;
        }

        if (factor > med.TotalQuantity)
        {
            AppTheme.ShowRtlMessage(this, $"لا يكفي المخزون لوحدة «{unitNameAr}» (تحتاج {factor} حبة). المتاح: {med.TotalQuantity} حبة.",
                "كمية غير كافية", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var line = new CartLine
        {
            MedicineId = med.Id,
            ArabicName = med.ArabicName,
            Barcode = med.Barcode,
            BaseUnitPriceMinor = med.SalePriceMinor,
            PackagingQty = 1,
            PackagingUnitNameAr = unitNameAr,
            PackagingFactor = factor,
            AvailableStockBase = med.TotalQuantity
        };
        _cart.Add(line);
        RenderCart(line.LineId);
        return true;
    }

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

        _unitsCache[medicineId] = list;
        return list;
    }

    private void FocusManualQuantity()
    {
        if (_cart.Count == 0 || _gridCart.Rows.Count == 0)
            return;
        if (SelectedCartLine() is null)
            _gridCart.Rows[0].Selected = true;
        var row = _gridCart.SelectedRows.Count > 0 ? _gridCart.SelectedRows[0] : _gridCart.Rows[0];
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

        if (nextBase > line.AvailableStockBase)
        {
            SetFeedback($"الكمية المطلوبة أكبر من المخزون القابل للبيع. المتاح غير منتهي الصلاحية: {line.AvailableStockBase} حبة.", AppTheme.Warning);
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
            _gridCart.Rows.Clear();
            foreach (var line in _cart)
            {
                var units = UnitsFor(line.MedicineId);
                var idx = _gridCart.Rows.Add();
                var row = _gridCart.Rows[idx];
                row.Cells["LineId"].Value = line.LineId;
                row.Cells["Name"].Value = line.ArabicName;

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
            }
        }
        finally
        {
            _suppressCartEvents = false;
        }

        _lblCartCount.Text = _cart.Count == 0
            ? "\u200F0 أصناف"
            : $"\u200F{_cart.Count} أصناف · {_cart.Sum(c => c.BaseQty)} حبة";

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

        ShowCartEmpty(_cart.Count == 0);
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
        if (nextBase > line.AvailableStockBase)
        {
            AppTheme.ShowRtlMessage(this,
                $"لا يكفي المخزون لتحويل السطر إلى «{name}». المتاح: {line.AvailableStockBase} حبة.",
                "كمية غير كافية",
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
            if (mergedBase > line.AvailableStockBase)
            {
                AppTheme.ShowRtlMessage(this, "دمج الأسطر يتجاوز المخزون المتاح.", "كمية غير كافية",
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

        _lblSubtotal.Text = Money.Format(subtotal, cur);
        _lblNetTotal.Text = Money.Format(net, cur);
        SyncDiscountReasonField(requested);
        UpdateActionState();
        LayoutCheckoutBox();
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
            _totalsGrid.RowStyles[_totalsRowReason].Height = 0;
            return;
        }

        _txtDiscountReason.Enabled = true;
        _txtDiscountReason.ReadOnly = false;
        var amountLine = AppTheme.InputHeight();
        _totalsGrid.RowStyles[_totalsRowReason].Height = amountLine;
    }

    private void LayoutCheckoutBox()
    {
        if (_btnCheckout.Parent is not Panel checkoutBox)
            return;
        var h = 0;
        for (var i = 0; i < _totalsGrid.RowStyles.Count; i++)
            h += (int)_totalsGrid.RowStyles[i].Height;
        _totalsGrid.Height = h + 8;
        checkoutBox.Height = _totalsGrid.Height + _historyRow.Height + _btnCheckout.Height + checkoutBox.Padding.Vertical + 12;
    }

    private void UpdateActionState()
    {
        var hasCart = _cart.Count > 0;
        var cartSelected = hasCart && SelectedCartLine() is not null;
        _btnPlus.Enabled = cartSelected;
        _btnMinus.Enabled = cartSelected;
        _btnRemove.Enabled = cartSelected;
        _btnClear.Enabled = hasCart;

        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var discount = Money.FromDecimal(_numDiscount.Value);
        _btnCheckout.Enabled = hasCart && discount <= subtotal;
    }

    private void OpenSalesHistory()
    {
        using var dlg = new SalesHistoryForm(_services);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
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
                PaidAmountMinor = dlg.PaidAmountMinor,
                PaymentMethod = dlg.PaymentMethod,
                CashierUserId = _services.RequireUserId(),
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Items = _cart.Select(c => new SaleCheckoutItemRequest
                {
                    MedicineId = c.MedicineId,
                    Quantity = c.PackagingQty,
                    UnitPriceMinor = c.PricePerChosenUnitMinor,
                    PackagingUnitNameAr = c.PackagingUnitNameAr,
                    PackagingFactor = c.PackagingFactor
                }).ToList()
            });

            _services.SyncCoordinator.NotifyLocalChange();

            if (dlg.ShouldPrintReceipt)
            {
                ReceiptPrinter.PrintOrPreview(sale, _services.CurrentSettings, previewOnly: dlg.ShouldPreviewOnly, owner: FindForm());
            }

            SetFeedback($"تم البيع بنجاح. الفاتورة {sale.InvoiceNumber}.", AppTheme.Success);
            ResetCart();
            RefreshData();
        }
        catch (Exception ex)
        {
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

    private void ShowCartEmpty(bool empty)
    {
        _lblCartEmpty.Visible = empty;
        _gridCart.Visible = !empty;
    }

    private void SetFeedback(string text, Color color)
    {
        _lblScanFeedback.Text = text.StartsWith('\u200F') ? text : "\u200F" + text;
        _lblScanFeedback.ForeColor = color;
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
        Text = text.StartsWith('\u200F') ? text : "\u200F" + text,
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
            e.CellStyle.Alignment = grid.Columns[e.ColumnIndex].Name == "Qty"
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
        combo.RightToLeft = RightToLeft.Yes;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Near;
        combo.StateCommon.ComboBox.Content.Padding = new Padding(10, 2, 10, 2);
        combo.StateCommon.Item.Content.ShortText.Font = AppTheme.FontRegular(10.5f);
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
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
            var pad = new Padding(14, 4, 14, 4);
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

    private static void AlignDiscount(KryptonNumericUpDown input)
    {
        SetDiscountAlign(input.StateCommon.Content);
        SetDiscountAlign(input.StateNormal.Content);
        SetDiscountAlign(input.StateActive.Content);
        SetDiscountAlign(input.StateDisabled.Content);

        var pinning = false;
        void Pin()
        {
            if (pinning || input.IsDisposed)
                return;
            pinning = true;
            var inner = input.NumericUpDown;
            if (inner.RightToLeft != RightToLeft.No)
                inner.RightToLeft = RightToLeft.No;
            if (inner.UpDownAlign != LeftRightAlignment.Left)
                inner.UpDownAlign = LeftRightAlignment.Left;
            if (inner.TextAlign != HorizontalAlignment.Right)
                inner.TextAlign = HorizontalAlignment.Right;
            pinning = false;
        }

        input.Layout += (_, _) => Pin();
        input.HandleCreated += (_, _) => Pin();
        Pin();
    }

    private static void SetDiscountAlign(PaletteInputControlContentStates content)
    {
        content.TextH = PaletteRelativeAlign.Far;
    }

    private static void MuteWhenDisabled(KryptonButton btn)
    {
        btn.StateDisabled.Back.Color1 = Color.FromArgb(226, 232, 240);
        btn.StateDisabled.Back.Color2 = Color.FromArgb(226, 232, 240);
        btn.StateDisabled.Border.Color1 = Color.FromArgb(226, 232, 240);
        btn.StateDisabled.Border.Color2 = Color.FromArgb(226, 232, 240);
        btn.StateDisabled.Content.ShortText.Color1 = AppTheme.TextMuted;
    }
}
