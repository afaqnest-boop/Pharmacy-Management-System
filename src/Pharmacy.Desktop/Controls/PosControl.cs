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

    private readonly KryptonTextBox _txtBarcode;
    private readonly KryptonTextBox _txtManualSearch;
    private readonly KryptonDataGridView _gridCatalog;
    private readonly KryptonDataGridView _gridCart;
    private readonly KryptonNumericUpDown _numDiscount;
    private readonly Label _lblSubtotal;
    private readonly Label _lblNetTotal;
    private readonly Label _lblScanFeedback;
    private readonly Label _lblCartCount;

    public PosControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        // Split into 2 main columns: Right = Barcode + Manual Search Catalog (46%), Left = Active Cart & Checkout (54%)
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));

        // === RIGHT COLUMN: Scanner + Manual Search ===
        var catalogCard = AppTheme.CreateCardPanel(new Padding(14));
        catalogCard.Dock = DockStyle.Fill;
        catalogCard.Margin = new Padding(8, 0, 0, 0);

        // Scanner box
        var scanPanel = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Color.FromArgb(240, 253, 250), Padding = new Padding(12, 8, 12, 8) };
        var lblScan = new Label
        {
            Text = "مسح الباركود (جهاز السكانر - أضف تلقائياً بضغط Enter)",
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.PrimaryDark,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleRight
        };
        _txtBarcode = new KryptonTextBox { Dock = DockStyle.Top, Height = 34 };
        AppTheme.StyleTextBox(_txtBarcode, 11f);
        _txtBarcode.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                HandleBarcodeScan();
            }
        };
        _lblScanFeedback = new Label
        {
            Text = "جاهز لمسح الباركود أو البحث اليدوي...",
            Font = AppTheme.FontRegular(8.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Bottom,
            Height = 20,
            TextAlign = ContentAlignment.MiddleRight
        };
        scanPanel.Controls.Add(_lblScanFeedback);
        scanPanel.Controls.Add(_txtBarcode);
        scanPanel.Controls.Add(lblScan);

        // Catalog Grid
        _gridCatalog = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCatalog);
        _gridCatalog.Columns.Add("Id", "Id");
        _gridCatalog.Columns["Id"]!.Visible = false;
        _gridCatalog.Columns.Add("Name", "اسم الدواء");
        _gridCatalog.Columns.Add("Barcode", "الباركود");
        _gridCatalog.Columns.Add("Price", "السعر");
        _gridCatalog.Columns.Add("Stock", "المتاح");
        _gridCatalog.Columns["Name"]!.FillWeight = 42;
        _gridCatalog.Columns["Barcode"]!.FillWeight = 22;
        _gridCatalog.Columns["Price"]!.FillWeight = 20;
        _gridCatalog.Columns["Stock"]!.FillWeight = 16;
        _gridCatalog.CellDoubleClick += (_, _) => AddSelectedCatalogMedicine();

        // Manual Search box
        var searchWrap = new Panel { Dock = DockStyle.Top, Height = 68, BackColor = Color.White, Padding = new Padding(0, 10, 0, 8) };
        var lblSearch = new Label
        {
            Text = "بحث يدوي عن دواء (الاسم العربي / العلمي / الباركود) [F2]",
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        };
        _txtManualSearch = new KryptonTextBox { Dock = DockStyle.Top, Height = 32 };
        AppTheme.StyleTextBox(_txtManualSearch, 10f);
        _txtManualSearch.TextChanged += (_, _) => FilterCatalogGrid();
        _txtManualSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _gridCatalog.Rows.Count > 0)
            {
                e.SuppressKeyPress = true;
                AddSelectedCatalogMedicine();
            }
        };
        searchWrap.Controls.Add(_txtManualSearch);
        searchWrap.Controls.Add(lblSearch);

        var btnAddCatalog = new KryptonButton
        {
            Text = "+ إضافة الدواء المحدد إلى السلة",
            Dock = DockStyle.Bottom,
            Height = 40
        };
        AppTheme.StylePrimaryButton(btnAddCatalog, 10f);
        btnAddCatalog.Click += (_, _) => AddSelectedCatalogMedicine();

        catalogCard.Controls.Add(_gridCatalog);
        catalogCard.Controls.Add(btnAddCatalog);
        catalogCard.Controls.Add(searchWrap);
        catalogCard.Controls.Add(scanPanel);

        // === LEFT COLUMN: Cart & Totals ===
        var cartCard = AppTheme.CreateCardPanel(new Padding(14));
        cartCard.Dock = DockStyle.Fill;
        cartCard.Margin = new Padding(0, 0, 8, 0);

        var cartTop = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.White };
        _lblCartCount = new Label
        {
            Text = "سلة المشتريات (0 أصناف)",
            Font = AppTheme.FontBold(11.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Right,
            AutoSize = true,
            Padding = new Padding(0, 8, 0, 0)
        };

        var cartToolFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 285,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Color.White
        };

        var btnPlus = new KryptonButton { Text = "+1", Size = new Size(46, 32) };
        AppTheme.StyleSecondaryButton(btnPlus, 9.5f);
        btnPlus.Click += (_, _) => AdjustSelectedCartQty(+1);

        var btnMinus = new KryptonButton { Text = "-1", Size = new Size(46, 32) };
        AppTheme.StyleSecondaryButton(btnMinus, 9.5f);
        btnMinus.Click += (_, _) => AdjustSelectedCartQty(-1);

        var btnRemove = new KryptonButton { Text = "حذف الصنف", Size = new Size(88, 32) };
        AppTheme.StyleDangerButton(btnRemove, 8.5f);
        btnRemove.Click += (_, _) => RemoveSelectedCartLine();

        var btnClear = new KryptonButton { Text = "إفراغ", Size = new Size(68, 32) };
        AppTheme.StyleSecondaryButton(btnClear, 8.5f);
        btnClear.Click += (_, _) => ClearCart();

        cartToolFlow.Controls.Add(btnClear);
        cartToolFlow.Controls.Add(btnRemove);
        cartToolFlow.Controls.Add(btnMinus);
        cartToolFlow.Controls.Add(btnPlus);

        cartTop.Controls.Add(cartToolFlow);
        cartTop.Controls.Add(_lblCartCount);

        _gridCart = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridCart);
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

        // Bottom Totals & Checkout Box
        var checkoutBox = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 168,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(14, 10, 14, 10)
        };

        var totalsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 96,
            ColumnCount = 2,
            RowCount = 3,
            BackColor = Color.FromArgb(248, 250, 252)
        };
        totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
        totalsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        totalsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

        _lblSubtotal = new Label { Text = "0.00", Font = AppTheme.FontBold(10.5f), ForeColor = AppTheme.TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        _numDiscount = new KryptonNumericUpDown { DecimalPlaces = 2, Maximum = 1_000_000m, Minimum = 0m, Dock = DockStyle.Fill };
        _numDiscount.ValueChanged += (_, _) => UpdateTotalsDisplay();
        _lblNetTotal = new Label { Text = "0.00", Font = AppTheme.FontHeading(16f), ForeColor = AppTheme.PrimaryDark, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };

        totalsGrid.Controls.Add(new Label { Text = "المجموع الفرعي:", Font = AppTheme.FontRegular(10f), ForeColor = AppTheme.TextMuted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight }, 0, 0);
        totalsGrid.Controls.Add(_lblSubtotal, 1, 0);

        totalsGrid.Controls.Add(new Label { Text = "الخصم:", Font = AppTheme.FontRegular(10f), ForeColor = AppTheme.TextMuted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight }, 0, 1);
        totalsGrid.Controls.Add(_numDiscount, 1, 1);

        totalsGrid.Controls.Add(new Label { Text = "الإجمالي الصافي:", Font = AppTheme.FontBold(12f), ForeColor = AppTheme.TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight }, 0, 2);
        totalsGrid.Controls.Add(_lblNetTotal, 1, 2);

        var btnCheckout = new KryptonButton
        {
            Text = "إتمام البيع وإصدار فاتورة المشتري [F9]",
            Dock = DockStyle.Bottom,
            Height = 46
        };
        AppTheme.StyleSuccessButton(btnCheckout, 11f);
        btnCheckout.Click += (_, _) => ProcessCheckout();

        checkoutBox.Controls.Add(btnCheckout);
        checkoutBox.Controls.Add(totalsGrid);

        cartCard.Controls.Add(_gridCart);
        cartCard.Controls.Add(checkoutBox);
        cartCard.Controls.Add(cartTop);

        split.Controls.Add(catalogCard, 0, 0);
        split.Controls.Add(cartCard, 1, 0);

        Controls.Add(split);
    }

    public void FocusBarcodeInput()
    {
        _txtBarcode.Focus();
        _txtBarcode.SelectAll();
    }

    public bool HandleShortcut(Keys keyData)
    {
        if (keyData == Keys.F2)
        {
            _txtManualSearch.Focus();
            _txtManualSearch.SelectAll();
            return true;
        }
        if (keyData == Keys.F9)
        {
            ProcessCheckout();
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
        var q = _txtManualSearch.Text.Trim();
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
                m.Barcode ?? "-",
                Money.Format(m.SalePriceMinor, cur),
                m.TotalQuantity);

            if (m.TotalQuantity <= 0)
                _gridCatalog.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Danger;
            else if (m.TotalQuantity <= m.ReorderLevel)
                _gridCatalog.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Warning;
        }
    }

    private void HandleBarcodeScan()
    {
        var code = _txtBarcode.Text.Trim();
        _txtBarcode.Clear();
        if (string.IsNullOrEmpty(code)) return;

        var med = _services.Medicines.FindByBarcode(code);
        if (med is null)
        {
            _lblScanFeedback.Text = $"لم يتم العثور على دواء بالباركود: {code}";
            _lblScanFeedback.ForeColor = AppTheme.Danger;
            System.Media.SystemSounds.Beep.Play();
            _txtBarcode.Focus();
            return;
        }

        if (AddMedicineToCart(med))
        {
            _lblScanFeedback.Text = $"تمت إضافة: {med.ArabicName} ({Money.Format(med.SalePriceMinor, _services.CurrentSettings.CurrencySymbol)})";
            _lblScanFeedback.ForeColor = AppTheme.Success;
        }

        _txtBarcode.Focus();
    }

    private void AddSelectedCatalogMedicine()
    {
        if (_gridCatalog.SelectedRows.Count == 0) return;
        var id = _gridCatalog.SelectedRows[0].Cells["Id"].Value?.ToString();
        var med = _catalogCache.FirstOrDefault(m => m.Id == id);
        if (med is null) return;

        AddMedicineToCart(med);
        _txtBarcode.Focus();
    }

    private bool AddMedicineToCart(Medicine med)
    {
        if (med.TotalQuantity <= 0)
        {
            KryptonMessageBox.Show(this, $"لا توجد كمية قابلة للبيع من '{med.ArabicName}'. الكمية المتاحة غير منتهية الصلاحية: 0.",
                "غير قابل للبيع", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return false;
        }

        var existing = _cart.FirstOrDefault(c => c.MedicineId == med.Id);
        if (existing is not null)
        {
            if (existing.Quantity + 1 > med.TotalQuantity)
            {
                KryptonMessageBox.Show(this, $"الكمية المطلوبة أكبر من المخزون القابل للبيع من '{med.ArabicName}'. المتاح (غير منتهي الصلاحية): {med.TotalQuantity}.",
                    "كمية غير كافية", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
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

        RenderCart();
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
            _cart.Remove(line);
        }
        else if (newQty > line.AvailableStock)
        {
            KryptonMessageBox.Show(this, $"الكمية المطلوبة أكبر من المخزون القابل للبيع. المتاح (غير منتهي الصلاحية): {line.AvailableStock}.",
                "كمية غير كافية", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }
        else
        {
            line.Quantity = newQty;
        }

        RenderCart();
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
        _cart.Clear();
        _numDiscount.Value = 0;
        RenderCart();
        FocusBarcodeInput();
    }

    private void RenderCart()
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
        _lblCartCount.Text = $"سلة المشتريات ({_cart.Count} أصناف | {_cart.Sum(c => c.Quantity)} وحدة)";
        UpdateTotalsDisplay();
    }

    private void UpdateTotalsDisplay()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var discount = Money.FromDecimal(_numDiscount.Value);
        if (discount > subtotal) discount = subtotal;
        var net = subtotal - discount;

        _lblSubtotal.Text = Money.Format(subtotal, cur);
        _lblNetTotal.Text = Money.Format(net, cur);
    }

    private void ProcessCheckout()
    {
        if (_cart.Count == 0)
        {
            KryptonMessageBox.Show(this, "السلة فارغة. أضف دواءً واحداً على الأقل لإتمام البيع.",
                "تنبيه", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
            FocusBarcodeInput();
            return;
        }

        var subtotal = _cart.Sum(c => c.LineTotalMinor);
        var discount = Money.FromDecimal(_numDiscount.Value);
        if (discount > subtotal)
        {
            KryptonMessageBox.Show(this, "قيمة الخصم أكبر من إجمالي السلة.", "خطأ",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }

        var netTotal = subtotal - discount;
        var cur = _services.CurrentSettings.CurrencySymbol;

        using var dlg = new CheckoutDialog(subtotal, discount, netTotal, cur);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
            return;

        try
        {
            var sale = _services.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CustomerName = dlg.CustomerName,
                DiscountMinor = discount,
                PaidAmountMinor = dlg.PaidAmountMinor,
                PaymentMethod = dlg.PaymentMethod,
                CashierUserId = _services.CurrentUser!.Id,
                Items = _cart.Select(c => new SaleCheckoutItemRequest
                {
                    MedicineId = c.MedicineId,
                    Quantity = c.Quantity,
                    UnitPriceMinor = c.UnitPriceMinor
                }).ToList()
            });

            _services.SyncCoordinator.NotifyLocalChange();

            if (dlg.ShouldPrintReceipt)
            {
                ReceiptPrinter.PrintOrPreview(sale, _services.CurrentSettings, previewOnly: dlg.ShouldPreviewOnly, owner: FindForm());
            }

            _lblScanFeedback.Text = $"تم حفظ الفاتورة {sale.InvoiceNumber} بنجاح!";
            _lblScanFeedback.ForeColor = AppTheme.Success;

            ClearCart();
            RefreshData();
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "تعذر إتمام البيع",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
    }
}
