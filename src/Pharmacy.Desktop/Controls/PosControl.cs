using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class PosControl : UserControl, IRefreshableScreen
{
    private sealed class CartLine
    {
        public string MedicineId { get; set; } = string.Empty;
        public string ArabicName { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        public long UnitPriceMinor { get; set; }
        public int Quantity { get; set; }
        public int AvailableStock { get; set; }
        public long LineTotalMinor => UnitPriceMinor * Quantity;
    }

    private readonly AppServices _services;
    private readonly List<CartLine> _cart = [];
    private List<Medicine> _catalogCache = [];
    private readonly ToolTip _tips = new() { ShowAlways = true };

    private readonly KryptonTextBox _txtQuick;
    private readonly KryptonDataGridView _gridCatalog;
    private readonly KryptonDataGridView _gridCart;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly KryptonTextBox _txtDiscountReason;
    private readonly Label _lblSubtotal;
    private readonly Label _lblNetTotal;
    private readonly Label _lblScanFeedback;
    private readonly Label _lblCartCount;
    private readonly Label _lblCatalogEmpty;
    private readonly Label _lblCartEmpty;
    private readonly KryptonButton _btnAddCatalog;
    private readonly KryptonButton _btnPlus;
    private readonly KryptonButton _btnMinus;
    private readonly KryptonButton _btnRemove;
    private readonly KryptonButton _btnClear;
    private readonly KryptonButton _btnCheckout;

    public PosControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes
        };
        // Column 0 is the physical right column because the table is right-to-left.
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
            RightToLeft = RightToLeft.No
        };
        AppTheme.StyleTextBox(_txtQuick, 11f);
        // Inset + centered line so the rounded theme border stays visible on all four sides.
        AppTheme.CenterContainedText(_txtQuick);
        _txtQuick.CueHint.CueHintText = "باركود ثم Enter، أو اسم الدواء";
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
            Text = "\u200Fجاهز لمسح الباركود أو البحث بالاسم",
            Font = feedbackFont,
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Bottom,
            Height = feedbackFont.Height + 10,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(2, 2, 2, 2)
        };
        _tips.SetToolTip(_lblScanFeedback, _lblScanFeedback.Text);
        inputPanel.Controls.Add(_lblScanFeedback);
        inputPanel.Controls.Add(_txtQuick);

        _gridCatalog = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCatalog);
        ApplyGridRtlAlignment(_gridCatalog);
        _gridCatalog.Columns.Add("Id", "Id");
        _gridCatalog.Columns["Id"]!.Visible = false;
        _gridCatalog.Columns.Add("Name", "اسم الدواء");
        _gridCatalog.Columns.Add("Price", "السعر");
        _gridCatalog.Columns.Add("Stock", "المتاح");
        _gridCatalog.Columns.Add("Expiry", "أقرب صلاحية");
        _gridCatalog.Columns["Name"]!.FillWeight = 40;
        _gridCatalog.Columns["Price"]!.FillWeight = 20;
        _gridCatalog.Columns["Stock"]!.FillWeight = 16;
        _gridCatalog.Columns["Expiry"]!.FillWeight = 24;
        _gridCatalog.CellDoubleClick += (_, _) => AddSelectedCatalogMedicine();
        _gridCatalog.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            AddSelectedCatalogMedicine();
        };
        _gridCatalog.SelectionChanged += (_, _) => UpdateActionState();

        _lblCatalogEmpty = EmptyHint("لا توجد نتائج — امسح باركود أو ابحث بالاسم");
        var catalogBody = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        catalogBody.Controls.Add(_lblCatalogEmpty);
        catalogBody.Controls.Add(_gridCatalog);

        _btnAddCatalog = new KryptonButton
        {
            Text = "+ إضافة الدواء المحدد إلى السلة",
            Dock = DockStyle.Bottom,
            Enabled = false,
            Height = actionBtnH + 4
        };
        AppTheme.StylePrimaryButton(_btnAddCatalog, 10.5f);
        FitActionButton(_btnAddCatalog, actionBtnH + 4, 220);
        MuteWhenDisabled(_btnAddCatalog);
        _btnAddCatalog.Click += (_, _) => AddSelectedCatalogMedicine();

        catalogCard.Controls.Add(catalogBody);
        catalogCard.Controls.Add(_btnAddCatalog);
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

        _btnPlus = new KryptonButton { Text = "+1", Margin = new Padding(6, 0, 0, 0) };
        _btnMinus = new KryptonButton { Text = "-1", Margin = new Padding(6, 0, 0, 0) };
        _btnRemove = new KryptonButton { Text = "حذف الصنف", Margin = new Padding(6, 0, 0, 0) };
        _btnClear = new KryptonButton { Text = "إفراغ", Margin = new Padding(6, 0, 0, 0) };
        AppTheme.StyleToolbarButton(_btnPlus);
        AppTheme.StyleToolbarButton(_btnMinus);
        AppTheme.StyleToolbarButton(_btnRemove, emphasize: true);
        AppTheme.StyleToolbarButton(_btnClear, emphasize: true);
        FitActionButton(_btnPlus, actionBtnH, 56);
        FitActionButton(_btnMinus, actionBtnH, 56);
        FitActionButton(_btnRemove, actionBtnH, 110);
        FitActionButton(_btnClear, actionBtnH, 80);
        _btnPlus.Click += (_, _) => AdjustSelectedCartQty(+1);
        _btnMinus.Click += (_, _) => AdjustSelectedCartQty(-1);
        _btnRemove.Click += (_, _) => RemoveSelectedCartLine();
        _btnClear.Click += (_, _) => ClearCart();

        var toolRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White,
            Height = actionBtnH + 12,
            Padding = new Padding(0, 4, 0, 4),
            AutoScroll = true
        };
        // RightToLeft flow: first added on the right.
        toolRow.Controls.Add(_btnPlus);
        toolRow.Controls.Add(_btnMinus);
        toolRow.Controls.Add(_btnRemove);
        toolRow.Controls.Add(_btnClear);

        var cartHead = new Panel
        {
            Dock = DockStyle.Top,
            Height = cartHeader.Height + toolRow.Height + 4,
            BackColor = Color.White
        };
        cartHead.Controls.Add(toolRow);
        cartHead.Controls.Add(cartHeader);

        _gridCart = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCart);
        ApplyGridRtlAlignment(_gridCart);
        _gridCart.Columns.Add("MedicineId", "Id");
        _gridCart.Columns["MedicineId"]!.Visible = false;
        _gridCart.Columns.Add("Name", "الصنف");
        _gridCart.Columns.Add("UnitPrice", "سعر الوحدة");
        _gridCart.Columns.Add("Qty", "الكمية");
        _gridCart.Columns.Add("Total", "الإجمالي");
        _gridCart.Columns["Name"]!.FillWeight = 42;
        _gridCart.Columns["UnitPrice"]!.FillWeight = 20;
        _gridCart.Columns["Qty"]!.FillWeight = 16;
        _gridCart.Columns["Total"]!.FillWeight = 22;
        _gridCart.SelectionChanged += (_, _) => UpdateActionState();

        _lblCartEmpty = EmptyHint("السلة فارغة — أضف أدوية لبدء البيع");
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

        var totalsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = captionLine + amountLine + amountLine + captionLine + 8,
            ColumnCount = 2,
            RowCount = 4,
            BackColor = Color.FromArgb(248, 250, 252),
            RightToLeft = RightToLeft.Yes
        };
        totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, captionLine));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, amountLine));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, amountLine));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, captionLine));

        _lblSubtotal = ValueLabel(AppTheme.FontBold(10.5f), AppTheme.TextPrimary);
        _numDiscount = new KryptonNumericUpDown { DecimalPlaces = 2, Maximum = 1_000_000m, Minimum = 0m, Dock = DockStyle.Fill };
        AppTheme.StyleNumeric(_numDiscount);
        _numDiscount.RightToLeft = RightToLeft.Yes;
        // Paint reads the active state's TextH, not the public TextAlign setter alone.
        // Far keeps the digits on the visual right, beside the Arabic label.
        AlignDiscount(_numDiscount);
        _numDiscount.ValueChanged += (_, _) => UpdateTotalsDisplay();
        _txtDiscountReason = new KryptonTextBox { Dock = DockStyle.Fill, Enabled = false };
        AppTheme.StyleTextBox(_txtDiscountReason, 10.5f);
        _txtDiscountReason.CueHint.CueHintText = "اكتب سبب الخصم…";
        _txtDiscountReason.RightToLeft = RightToLeft.Yes;
        _lblNetTotal = ValueLabel(AppTheme.FontBold(13f), AppTheme.PrimaryDark);

        totalsGrid.Controls.Add(CaptionLabel("المجموع الفرعي:"), 0, 0);
        totalsGrid.Controls.Add(_lblSubtotal, 1, 0);
        totalsGrid.Controls.Add(CaptionLabel("الخصم:"), 0, 1);
        totalsGrid.Controls.Add(_numDiscount, 1, 1);
        totalsGrid.Controls.Add(CaptionLabel("سبب الخصم:"), 0, 2);
        totalsGrid.Controls.Add(_txtDiscountReason, 1, 2);
        totalsGrid.Controls.Add(CaptionLabel("الإجمالي الصافي:", bold: true), 0, 3);
        totalsGrid.Controls.Add(_lblNetTotal, 1, 3);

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

        checkoutBox.Controls.Add(_btnCheckout);
        checkoutBox.Controls.Add(totalsGrid);
        checkoutBox.Height = totalsGrid.Height + _btnCheckout.Height + checkoutBox.Padding.Vertical + 12;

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

        if (keyData == Keys.F9)
        {
            if (_btnCheckout.Enabled)
                ProcessCheckout();
            return true;
        }

        if (keyData == Keys.Delete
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

        var med = _services.Medicines.FindByBarcode(text);
        if (med is not null)
        {
            if (AddMedicineToCart(med))
            {
                SetFeedback($"تمت إضافة: {med.ArabicName} ({Money.Format(med.SalePriceMinor, _services.CurrentSettings.CurrencySymbol)})", AppTheme.Success);
                _txtQuick.Clear();
            }

            FocusBarcodeInput();
            return;
        }

        if (SelectedCatalogMedicine() is Medicine picked && picked.TotalQuantity > 0 && AddMedicineToCart(picked))
        {
            SetFeedback($"تمت إضافة: {picked.ArabicName}", AppTheme.Success);
            FocusBarcodeInput();
            return;
        }

        SetFeedback($"لا يوجد باركود مطابق لـ {text}. اختر صنفاً من النتائج.", AppTheme.Danger);
        System.Media.SystemSounds.Beep.Play();
        FocusBarcodeInput();
    }

    private void AddSelectedCatalogMedicine()
    {
        var med = SelectedCatalogMedicine();
        if (med is null || med.TotalQuantity <= 0)
            return;

        if (AddMedicineToCart(med))
            SetFeedback($"تمت إضافة: {med.ArabicName}", AppTheme.Success);

        FocusBarcodeInput();
    }

    private Medicine? SelectedCatalogMedicine()
    {
        if (_gridCatalog.SelectedRows.Count == 0)
            return null;
        var id = _gridCatalog.SelectedRows[0].Cells["Id"].Value?.ToString();
        return _catalogCache.FirstOrDefault(m => m.Id == id);
    }

    private bool AddMedicineToCart(Medicine med)
    {
        if (med.TotalQuantity <= 0)
        {
            AppTheme.ShowRtlMessage(this, $"لا توجد كمية قابلة للبيع من «{med.ArabicName}». الكمية المتاحة غير منتهية الصلاحية: 0.",
                "غير قابل للبيع", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var existing = _cart.FirstOrDefault(c => c.MedicineId == med.Id);
        if (existing is not null)
        {
            if (existing.Quantity + 1 > med.TotalQuantity)
            {
                AppTheme.ShowRtlMessage(this, $"الكمية المطلوبة أكبر من المخزون القابل للبيع من «{med.ArabicName}». المتاح غير منتهي الصلاحية: {med.TotalQuantity}.",
                    "كمية غير كافية", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            existing.Quantity++;
            existing.AvailableStock = med.TotalQuantity;
        }
        else
        {
            _cart.Add(new CartLine
            {
                MedicineId = med.Id,
                ArabicName = med.ArabicName,
                Barcode = med.Barcode,
                UnitPriceMinor = med.SalePriceMinor,
                Quantity = 1,
                AvailableStock = med.TotalQuantity
            });
        }

        RenderCart(med.Id);
        return true;
    }

    private void AdjustSelectedCartQty(int delta)
    {
        if (_gridCart.SelectedRows.Count == 0) return;
        var medId = _gridCart.SelectedRows[0].Cells["MedicineId"].Value?.ToString();
        var line = _cart.FirstOrDefault(c => c.MedicineId == medId);
        if (line is null) return;

        var newQty = line.Quantity + delta;
        if (newQty <= 0)
        {
            AppTheme.ShowRtlMessage(this,
                "لا يمكن تقليل الكمية عن 1. استخدم «حذف الصنف» لإزالة السطر من السلة.",
                "الكمية",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (newQty > line.AvailableStock)
        {
            AppTheme.ShowRtlMessage(this, $"الكمية المطلوبة أكبر من المخزون القابل للبيع. المتاح غير منتهي الصلاحية: {line.AvailableStock}.",
                "كمية غير كافية", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        line.Quantity = newQty;
        RenderCart(line.MedicineId);
    }

    private void RemoveSelectedCartLine()
    {
        if (_gridCart.SelectedRows.Count == 0) return;
        var medId = _gridCart.SelectedRows[0].Cells["MedicineId"].Value?.ToString();
        _cart.RemoveAll(c => c.MedicineId == medId);
        RenderCart();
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

    private void RenderCart(string? selectMedicineId = null)
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _gridCart.Rows.Clear();
        foreach (var line in _cart)
        {
            _gridCart.Rows.Add(
                line.MedicineId,
                line.ArabicName,
                Money.Format(line.UnitPriceMinor, cur),
                line.Quantity,
                Money.Format(line.LineTotalMinor, cur));
        }

        _lblCartCount.Text = _cart.Count == 0
            ? "\u200F0 أصناف"
            : $"\u200F{_cart.Count} أصناف · {_cart.Sum(c => c.Quantity)} وحدة";

        if (!string.IsNullOrEmpty(selectMedicineId))
        {
            foreach (DataGridViewRow row in _gridCart.Rows)
            {
                if (row.Cells["MedicineId"].Value?.ToString() == selectMedicineId)
                {
                    row.Selected = true;
                    break;
                }
            }
        }

        ShowCartEmpty(_cart.Count == 0);
        UpdateTotalsDisplay();
    }

    private void UpdateTotalsDisplay()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var requested = Money.FromDecimal(_numDiscount.Value);
        // Keep the spinner value; only clamp the payable total so "سبب الخصم" can stay enabled while editing.
        if (requested > subtotal)
            SetFeedback("الخصم لا يمكن أن يتجاوز المجموع الفرعي.", AppTheme.Warning);

        var discount = requested > subtotal ? subtotal : requested;
        var net = subtotal - discount;

        _lblSubtotal.Text = Money.Format(subtotal, cur);
        _lblNetTotal.Text = Money.Format(net, cur);
        SyncDiscountReasonField(requested);
        UpdateActionState();
    }

    private void SyncDiscountReasonField(long discountMinor)
    {
        var needsReason = discountMinor > 0;
        if (!needsReason)
        {
            if (!string.IsNullOrEmpty(_txtDiscountReason.Text))
                _txtDiscountReason.Clear();
            _txtDiscountReason.ReadOnly = true;
            _txtDiscountReason.Enabled = false;
            return;
        }

        _txtDiscountReason.Enabled = true;
        _txtDiscountReason.ReadOnly = false;
    }

    private void UpdateActionState()
    {
        var catalog = SelectedCatalogMedicine();
        _btnAddCatalog.Enabled = catalog is not null && catalog.TotalQuantity > 0;

        var hasCart = _cart.Count > 0;
        var cartSelected = hasCart && _gridCart.SelectedRows.Count > 0;
        _btnPlus.Enabled = cartSelected;
        _btnMinus.Enabled = cartSelected;
        _btnRemove.Enabled = cartSelected;
        _btnClear.Enabled = hasCart;

        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var discount = Money.FromDecimal(_numDiscount.Value);
        _btnCheckout.Enabled = hasCart && discount <= subtotal;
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
                CashierUserId = _services.CurrentUser!.Id,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Items = _cart.Select(c => new SaleCheckoutItemRequest
                {
                    MedicineId = c.MedicineId,
                    Quantity = c.Quantity,
                    UnitPriceMinor = c.UnitPriceMinor
                }).ToList()
            });

            _services.UserActivity.Log(
                _services.CurrentUser!.Id,
                UserActivityActions.SaleCompleted,
                $"فاتورة {sale.InvoiceNumber} — صافي {Money.Format(sale.NetTotalMinor, _services.CurrentSettings.CurrencySymbol)}");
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
            var pad = new Padding(16, 6, 16, 6);
            var width = Math.Max(minWidth, textW + pad.Horizontal + 28);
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
            // The outer control stays RTL so the spinner stays on the left.
            // The edit itself must be LTR, otherwise TextAlign.Right is mirrored onto that same edge.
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
