using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Catalog registration/edit dialog. Does not create stock, purchases, or supplier balances.
/// </summary>
public sealed class MedicineEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Medicine? _existing;
    private readonly KryptonTextBox _txtBarcode = new();
    private readonly KryptonTextBox _txtArabicName = new();
    private readonly KryptonTextBox _txtScientific = new();
    private readonly KryptonTextBox _txtCategory = new();
    private readonly KryptonTextBox _txtStrength = new();
    private readonly KryptonTextBox _txtUnit = new();
    private readonly KryptonNumericUpDown _numPurchasePrice = new();
    private readonly KryptonNumericUpDown _numSalePrice = new();
    private readonly KryptonNumericUpDown _numReorder = new();

    public Medicine? SavedMedicine { get; private set; }

    public MedicineEditorForm(AppServices services, Medicine? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة دواء جديد" : $"تعديل الدواء: {existing.ArabicName}";
        Size = new Size(560, 520);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Color.White,
            Padding = new Padding(22, 16, 22, 10)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        AppTheme.StyleTextBox(_txtBarcode);
        AppTheme.StyleTextBox(_txtArabicName);
        AppTheme.StyleTextBox(_txtScientific);
        AppTheme.StyleTextBox(_txtCategory);
        AppTheme.StyleTextBox(_txtStrength);
        AppTheme.StyleTextBox(_txtUnit);

        _numPurchasePrice.DecimalPlaces = 2;
        _numPurchasePrice.Maximum = 1_000_000m;
        AppTheme.StyleNumeric(_numPurchasePrice);
        _numSalePrice.DecimalPlaces = 2;
        _numSalePrice.Maximum = 1_000_000m;
        AppTheme.StyleNumeric(_numSalePrice);
        _numReorder.Maximum = 100_000;
        _numReorder.Value = 10;
        AppTheme.StyleNumeric(_numReorder);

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
        }
        else
        {
            _txtUnit.Text = "أقراص";
        }

        AddCell(body, "اسم الدواء التجاري (عربي) *", _txtArabicName, 0, 0);
        AddCell(body, "الباركود (اختياري)", _txtBarcode, 1, 0);
        AddCell(body, "الاسم العلمي / العام", _txtScientific, 0, 1);
        AddCell(body, "التصنيف (مثال: مسكنات)", _txtCategory, 1, 1);
        AddCell(body, "التركيز (مثال: 500mg)", _txtStrength, 0, 2);
        AddCell(body, "شكل الدواء (أقراص / كبسول / شراب)", _txtUnit, 1, 2);
        AddCell(body, "سعر الشراء الافتراضي", _numPurchasePrice, 0, 3);
        AddCell(body, "سعر البيع للجمهور *", _numSalePrice, 1, 3);
        AddCell(body, "حد إعادة الطلب للتنبيه", _numReorder, 0, 4);

        var hint = new Label
        {
            Text = "تسجيل الدواء يضيفه إلى الكتالوج فقط. الكمية الفعلية تُضاف لاحقاً من المشتريات أو تعديل التشغيلة.",
            Font = AppTheme.FontRegular(8.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopRight,
            Padding = new Padding(6, 8, 6, 0)
        };
        body.SetColumnSpan(hint, 2);
        body.Controls.Add(hint, 0, 5);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = Color.White, Padding = new Padding(22, 10, 22, 10) };
        var btnSave = new KryptonButton { Text = "حفظ الدواء", Dock = DockStyle.Right, Width = 150 };
        AppTheme.StylePrimaryButton(btnSave, 10f);
        btnSave.Click += (_, _) => SaveMedicine();

        var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 100 };
        AppTheme.StyleSecondaryButton(btnCancel, 10f);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        AcceptButton = btnSave;
        CancelButton = btnCancel;
    }

    private static void AddCell(TableLayoutPanel table, string label, Control ctrl, int col, int row)
    {
        var p = new Panel { Dock = DockStyle.Fill, Height = 64, Padding = new Padding(6, 2, 6, 4) };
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
        table.Controls.Add(p, col, row);
    }

    private void SaveMedicine()
    {
        try
        {
            var med = _existing ?? new Medicine();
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

            SavedMedicine = _services.MedicineRegistration.RegisterOrUpdate(med);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "تعذر حفظ الدواء",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
    }
}
