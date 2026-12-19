using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Catalog registration/edit dialog. A new medicine can also receive opening stock.
/// </summary>
public sealed class MedicineEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Medicine? _existing;

    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblArabicName = new();
    private readonly Label _lblBarcode = new();
    private readonly Label _lblScientific = new();
    private readonly Label _lblCategory = new();
    private readonly Label _lblStrength = new();
    private readonly Label _lblUnit = new();
    private readonly Label _lblPurchase = new();
    private readonly Label _lblSale = new();
    private readonly Label _lblReorder = new();
    private readonly Label _lblPackFactor = new();
    private readonly Label _lblCartonFactor = new();
    private readonly Label _lblPackHint = new();
    private readonly Label _lblHint = new();
    private readonly Label _lblOpeningQty = new();
    private readonly Label _lblBatch = new();
    private readonly Label _lblExpiry = new();
    private readonly KryptonNumericUpDown _numOpeningQty = new();
    private readonly KryptonTextBox _txtBatch = new();
    private readonly KryptonDateTimePicker _dtExpiry = new();
    private readonly KryptonTextBox _txtBarcode = new();
    private readonly KryptonTextBox _txtArabicName = new();
    private readonly KryptonTextBox _txtScientific = new();
    private readonly KryptonTextBox _txtCategory = new();
    private readonly KryptonTextBox _txtStrength = new();
    private readonly KryptonTextBox _txtUnit = new();
    private readonly KryptonNumericUpDown _numPurchasePrice = new();
    private readonly KryptonNumericUpDown _numSalePrice = new();
    private readonly KryptonNumericUpDown _numReorder = new();
    private readonly KryptonNumericUpDown _numPackFactor = new();
    private readonly KryptonNumericUpDown _numCartonFactor = new();
    private readonly KryptonButton _btnSave = new() { Text = "حفظ الدواء" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    public Medicine? SavedMedicine { get; private set; }

    public MedicineEditorForm(AppServices services, Medicine? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة دواء جديد" : $"تعديل الدواء: {existing.ArabicName}";
        Size = new Size(640, 900);
        MinimumSize = new Size(620, 860);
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

        StyleFieldLabel(_lblSubtitle,
            existing is null ? "\u200Fأدخل بيانات الدواء للكتالوج" : $"\u200Fتعديل: {existing.ArabicName}",
            muted: true);
        // LRM before * keeps the star at the end of the Arabic phrase (visual left).
        StyleFieldLabel(_lblArabicName, "\u200Fاسم الدواء التجاري عربي\u200E *");
        StyleFieldLabel(_lblBarcode, "\u200Fالباركود — اختياري");
        StyleFieldLabel(_lblScientific, "\u200Fالاسم العلمي / العام");
        StyleFieldLabel(_lblCategory, "\u200Fالتصنيف — مثال مسكنات");
        StyleFieldLabel(_lblStrength, "\u200Fالتركيز — مثال 500mg");
        StyleFieldLabel(_lblUnit, "\u200Fشكل الدواء — أقراص أو كبسول أو شراب");
        StyleFieldLabel(_lblPurchase, "\u200Fسعر الشراء الافتراضي");
        StyleFieldLabel(_lblSale, "\u200Fسعر البيع للجمهور\u200E *");
        StyleFieldLabel(_lblReorder, "\u200Fحد إعادة الطلب للتنبيه");
        StyleFieldLabel(_lblPackFactor, "\u200Fباكت = كم حبة (0 = بدون)");
        StyleFieldLabel(_lblCartonFactor, "\u200Fكرتون = كم حبة (0 = بدون)");
        StyleFieldLabel(_lblPackHint,
            "\u200Fالمخزون يُحفظ دائماً بالحبة. الباكت/الكرتون يحوّلان مباشرة إلى حبة (بدون تداخل).",
            muted: true);
        StyleFieldLabel(_lblOpeningQty, "\u200Fالكمية الافتتاحية بالحبة");
        StyleFieldLabel(_lblBatch, "\u200Fرقم التشغيلة");
        StyleFieldLabel(_lblExpiry, "\u200Fتاريخ الانتهاء");
        StyleFieldLabel(_lblHint,
            existing is null
                ? "\u200Fأدخل الكمية الافتتاحية مع الدواء. اتركها صفراً إذا سيُضاف المخزون لاحقاً من المشتريات."
                : "\u200Fتعديل بيانات الكتالوج. لتغيير الكمية استخدم زر تعديل الكمية في المخزون.",
            muted: true);

        AppTheme.StyleTextBox(_txtArabicName);
        AppTheme.StyleTextBox(_txtBarcode);
        AppTheme.StyleTextBox(_txtScientific);
        AppTheme.StyleTextBox(_txtCategory);
        AppTheme.StyleTextBox(_txtStrength);
        AppTheme.StyleTextBox(_txtUnit);
        foreach (var txt in new[] { _txtArabicName, _txtBarcode, _txtScientific, _txtCategory, _txtStrength, _txtUnit })
        {
            txt.RightToLeft = RightToLeft.Yes;
            AppTheme.ProtectInputBorders(txt);
        }

        // Barcode scanners send Enter after the code. That must stay in the field
        // and must not save the medicine before the rest of the form is filled.
        _txtBarcode.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            e.Handled = true;
            SelectNextControl(_txtBarcode, true, true, true, true);
        };

        _numPurchasePrice.DecimalPlaces = 2;
        _numPurchasePrice.Maximum = 1_000_000m;
        AppTheme.StyleNumeric(_numPurchasePrice);
        _numSalePrice.DecimalPlaces = 2;
        _numSalePrice.Maximum = 1_000_000m;
        AppTheme.StyleNumeric(_numSalePrice);
        _numReorder.Maximum = 100_000;
        _numReorder.Value = 10;
        AppTheme.StyleNumeric(_numReorder);
        _numPackFactor.Maximum = 100_000;
        _numPackFactor.Minimum = 0;
        AppTheme.StyleNumeric(_numPackFactor);
        _numCartonFactor.Maximum = 100_000;
        _numCartonFactor.Minimum = 0;
        AppTheme.StyleNumeric(_numCartonFactor);

        _numOpeningQty.Minimum = 0;
        _numOpeningQty.Maximum = 100_000;
        _numOpeningQty.DecimalPlaces = 0;
        AppTheme.StyleNumeric(_numOpeningQty);
        AppTheme.StyleTextBox(_txtBatch);
        _txtBatch.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtBatch);
        _txtBatch.Text = $"B-{DateTime.Today:yyyyMM}";
        AppTheme.StyleDate(_dtExpiry);
        _dtExpiry.Value = DateTime.Today.AddYears(1);

        if (existing is not null)
        {
            _txtBarcode.Text = existing.Barcode ?? "";
            _txtArabicName.Text = existing.ArabicName;
            _txtScientific.Text = existing.ScientificName ?? "";
            _txtCategory.Text = existing.Category ?? "";
            _txtStrength.Text = existing.Strength ?? "";
            _txtUnit.Text = existing.Unit;
            _numPurchasePrice.Value = Money.ToDecimal(existing.DefaultPurchasePriceMinor);
            _numSalePrice.Value = Money.ToDecimal(existing.SalePriceMinor);
            _numReorder.Value = existing.ReorderLevel;
            var units = _services.MedicineUnits.ListForMedicine(existing.Id);
            var pack = units.FirstOrDefault(u => u.UnitNameAr == PackagingUnitNames.Pack);
            var carton = units.FirstOrDefault(u => u.UnitNameAr == PackagingUnitNames.Carton);
            if (pack is not null) _numPackFactor.Value = pack.FactorToBase;
            if (carton is not null) _numCartonFactor.Value = carton.FactorToBase;
        }
        else
        {
            _txtUnit.Text = "أقراص";
            _numPackFactor.Value = 10;
            _numCartonFactor.Value = 100;
        }

        foreach (Control c in new Control[]
                 {
                     _lblSubtitle,
                     _lblArabicName, _txtArabicName, _lblBarcode, _txtBarcode,
                     _lblScientific, _txtScientific, _lblCategory, _txtCategory,
                     _lblStrength, _txtStrength, _lblUnit, _txtUnit,
                     _lblPurchase, _numPurchasePrice, _lblSale, _numSalePrice,
                     _lblReorder, _numReorder,
                     _lblPackFactor, _numPackFactor, _lblCartonFactor, _numCartonFactor,
                     _lblPackHint, _lblOpeningQty, _numOpeningQty, _lblBatch, _txtBatch,
                     _lblExpiry, _dtExpiry, _lblHint
                 })
        {
            _body.Controls.Add(c);
        }

        var adding = existing is null;
        _lblOpeningQty.Visible = adding;
        _numOpeningQty.Visible = adding;
        _lblBatch.Visible = adding;
        _txtBatch.Visible = adding;
        _lblExpiry.Visible = adding;
        _dtExpiry.Visible = adding;

        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StylePrimaryButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 140);
        PolishDialogButton(_btnCancel, btnH, 110);
        _btnSave.Click += (_, _) => SaveMedicine();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnSave);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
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
        lbl.UseCompatibleTextRendering = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        // Extra vertical padding so Arabic ascenders/descenders are not clipped.
        lbl.Padding = new Padding(4, 4, 4, 4);
        lbl.BackColor = Color.White;
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var viewW = _body.ClientSize.Width;
        if (_body.VerticalScroll.Visible)
            viewW += SystemInformation.VerticalScrollBarWidth;
        var contentW = Math.Max(80, viewW - pad.Horizontal);
        var gap = 14;
        var colW = (contentW - gap) / 2;
        var xRight = pad.Left + colW + gap; // visual right column in LTR coords = second column
        var xLeft = pad.Left;
        // With RightToLeft reading, place primary fields on the right side of the dialog.
        var xPrimary = xRight;
        var xSecondary = xLeft;

        var y = pad.Top;
        // Match AppTheme caption stack — fixed 26px was clipping Arabic glyph tops.
        var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
        const int gapLabelField = 8;
        const int gapRows = 16;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        var adding = _existing is null;
        foreach (Control c in _body.Controls)
        {
            var openingField = c == _lblOpeningQty || c == _numOpeningQty || c == _lblBatch || c == _txtBatch || c == _lblExpiry || c == _dtExpiry;
            c.Visible = !openingField || adding;
            c.BringToFront();
        }

        _lblSubtitle.SetBounds(pad.Left, y, contentW, labelH);
        y += labelH + 10;

        void PlacePair(Label l1, Control f1, Label l2, Control f2)
        {
            l1.SetBounds(xPrimary, y, colW, labelH);
            l2.SetBounds(xSecondary, y, colW, labelH);
            y += labelH + gapLabelField;
            f1.SetBounds(xPrimary, y, colW, inputH);
            f2.SetBounds(xSecondary, y, colW, inputH);
            y += inputH + gapRows;
        }

        PlacePair(_lblArabicName, _txtArabicName, _lblBarcode, _txtBarcode);
        PlacePair(_lblScientific, _txtScientific, _lblCategory, _txtCategory);
        PlacePair(_lblStrength, _txtStrength, _lblUnit, _txtUnit);
        PlacePair(_lblPurchase, _numPurchasePrice, _lblSale, _numSalePrice);

        _lblReorder.SetBounds(xPrimary, y, colW, labelH);
        y += labelH + gapLabelField;
        _numReorder.SetBounds(xPrimary, y, colW, inputH);
        y += inputH + gapRows;

        PlacePair(_lblPackFactor, _numPackFactor, _lblCartonFactor, _numCartonFactor);

        _lblPackHint.SetBounds(pad.Left, y, contentW, 44);
        _lblPackHint.TextAlign = ContentAlignment.TopRight;
        y += 48;

        if (adding)
        {
            PlacePair(_lblOpeningQty, _numOpeningQty, _lblBatch, _txtBatch);
            _lblExpiry.SetBounds(xPrimary, y, colW, labelH);
            y += labelH + gapLabelField;
            _dtExpiry.SetBounds(xPrimary, y, colW, Math.Max(inputH, _dtExpiry.Height));
            y += Math.Max(inputH, _dtExpiry.Height) + gapRows;
        }

        _lblHint.SetBounds(pad.Left, y, contentW, 52);
        _lblHint.TextAlign = ContentAlignment.TopRight;
        y += 56 + pad.Bottom;

        _body.AutoScrollMinSize = new Size(0, y);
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

    private void SaveMedicine()
    {
        try
        {
            var med = _existing ?? SavedMedicine ?? new Medicine();
            med.ArabicName = _txtArabicName.Text.Trim();
            med.Barcode = string.IsNullOrWhiteSpace(_txtBarcode.Text) ? null : _txtBarcode.Text.Trim();
            med.ScientificName = string.IsNullOrWhiteSpace(_txtScientific.Text) ? null : _txtScientific.Text.Trim();
            med.Category = string.IsNullOrWhiteSpace(_txtCategory.Text) ? null : _txtCategory.Text.Trim();
            med.Strength = string.IsNullOrWhiteSpace(_txtStrength.Text) ? null : _txtStrength.Text.Trim();
            med.Unit = string.IsNullOrWhiteSpace(_txtUnit.Text) ? "أقراص" : _txtUnit.Text.Trim();
            med.DefaultPurchasePriceMinor = Money.FromDecimal(_numPurchasePrice.Value);
            med.SalePriceMinor = Money.FromDecimal(_numSalePrice.Value);
            med.ReorderLevel = (int)_numReorder.Value;
            med.IsActive = true;

            var userId = _services.RequireUserId();
            SavedMedicine = _services.MedicineRegistration.RegisterOrUpdate(med, userId);

            var extras = new List<(string NameAr, int Factor)>();
            if (_numPackFactor.Value >= 1)
                extras.Add((PackagingUnitNames.Pack, (int)_numPackFactor.Value));
            if (_numCartonFactor.Value >= 1)
                extras.Add((PackagingUnitNames.Carton, (int)_numCartonFactor.Value));
            _services.MedicineUnits.ReplaceForMedicine(SavedMedicine.Id, extras, userId);

            if (_existing is null)
            {
                var openingQty = (int)_numOpeningQty.Value;
                if (openingQty > 0)
                {
                    var batch = _txtBatch.Text.Trim();
                    if (string.IsNullOrWhiteSpace(batch))
                        throw new ArgumentException("أدخل رقم التشغيلة للكمية الافتتاحية.");

                    _services.Medicines.AddOrAdjustBatch(
                        SavedMedicine.Id,
                        batch,
                        _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        openingQty,
                        SavedMedicine.DefaultPurchasePriceMinor,
                        StockMovementTypes.Adjustment,
                        "كمية افتتاحية عند إضافة الدواء",
                        userId);
                }
            }

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            var message = ex.Message;
            if (_existing is null && SavedMedicine is not null)
                message += "\nتم حفظ الدواء. أعد الحفظ لإضافة الكمية، أو استخدم تعديل الكمية من المخزون.";
            AppTheme.ShowRtlMessage(this, message, "تعذر حفظ الدواء",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
