using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Sets a batch quantity. The difference is posted as a stock adjustment.
/// </summary>
public sealed class MedicineQuantityForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Medicine _medicine;
    private readonly List<MedicineBatch> _batches;
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblCurrent = new();
    private readonly Label _lblBatch = new();
    private readonly Label _lblBatchNo = new();
    private readonly Label _lblExpiry = new();
    private readonly Label _lblNewQty = new();
    private readonly Label _lblNotes = new();
    private readonly KryptonComboBox _cmbBatch = new();
    private readonly KryptonTextBox _txtBatch = new();
    private readonly KryptonDateTimePicker _dtExpiry = new();
    private readonly KryptonNumericUpDown _numNewQty = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly KryptonButton _btnSave = new() { Text = "حفظ الكمية" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    public MedicineQuantityForm(AppServices services, Medicine medicine, string? preferredBatchId = null)
    {
        _services = services;
        _medicine = medicine;
        _batches = services.Medicines.GetBatchesForMedicine(medicine.Id, includeEmpty: true);

        Text = "تعديل كمية الدواء";
        Size = new Size(560, 640);
        MinimumSize = new Size(540, 600);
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

        StyleFieldLabel(_lblSubtitle, $"\u200Fالدواء: {HumanIdRules.FormatNameWithCode(medicine.ArabicName, medicine.Code)}", muted: true);
        StyleFieldLabel(_lblCurrent, $"\u200Fالكمية الحالية: {medicine.TotalQuantity} حبة");
        StyleFieldLabel(_lblBatch, "\u200Fالتشغيلة");
        StyleFieldLabel(_lblBatchNo, "\u200Fرقم التشغيلة");
        StyleFieldLabel(_lblExpiry, "\u200Fتاريخ الانتهاء");
        StyleFieldLabel(_lblNewQty, "\u200Fالكمية الجديدة بالحبة");
        StyleFieldLabel(_lblNotes, "\u200Fسبب التعديل — اختياري");

        AppTheme.StyleCombo(_cmbBatch);
        StyleArabicCombo(_cmbBatch);
        _cmbBatch.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var batch in _batches)
            _cmbBatch.Items.Add($"{batch.BatchNumber} · {batch.ExpiryDate} · {batch.QuantityRemaining} حبة");
        _cmbBatch.Items.Add("تشغيلة جديدة");
        _cmbBatch.SelectedIndexChanged += (_, _) => ApplyBatchSelection();

        AppTheme.StyleTextBox(_txtBatch);
        AppTheme.StyleTextBox(_txtNotes);
        foreach (var txt in new[] { _txtBatch, _txtNotes })
        {
            txt.RightToLeft = RightToLeft.Yes;
            AppTheme.ProtectInputBorders(txt);
        }
        _txtBatch.Text = $"B-{DateTime.Today:yyyyMM}";

        AppTheme.StyleDate(_dtExpiry);
        _dtExpiry.Value = DateTime.Today.AddYears(1);

        _numNewQty.Minimum = 0;
        _numNewQty.Maximum = 100_000;
        _numNewQty.DecimalPlaces = 0;
        AppTheme.StyleNumeric(_numNewQty);

        foreach (Control c in new Control[]
                 {
                     _lblSubtitle, _lblCurrent, _lblBatch, _cmbBatch,
                     _lblBatchNo, _txtBatch, _lblExpiry, _dtExpiry,
                     _lblNewQty, _numNewQty, _lblNotes, _txtNotes
                 })
        {
            _body.Controls.Add(c);
        }
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StyleSuccessButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 140);
        PolishDialogButton(_btnCancel, btnH, 110);
        _btnSave.Click += (_, _) => Save();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnSave);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        var preferred = _batches.FindIndex(b => b.Id == preferredBatchId);
        _cmbBatch.SelectedIndex = preferred >= 0 ? preferred : 0;
        ApplyBatchSelection();

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 140);
            PolishDialogButton(_btnCancel, btnH, 110);
            LayoutBody();
            LayoutFooter(btnH);
            _numNewQty.Focus();
            _numNewQty.Select(0, _numNewQty.Text.Length);
        };
    }

    private void ApplyBatchSelection()
    {
        var batch = SelectedBatch();
        var creating = batch is null;
        _lblBatchNo.Visible = creating;
        _txtBatch.Visible = creating;
        _lblExpiry.Visible = creating;
        _dtExpiry.Visible = creating;
        if (batch is not null)
        {
            _lblCurrent.Text = $"\u200Fالكمية الحالية للتشغيلة: {batch.QuantityRemaining} حبة · إجمالي الدواء: {_medicine.TotalQuantity} حبة";
            _numNewQty.Value = Math.Clamp(batch.QuantityRemaining, 0, (int)_numNewQty.Maximum);
        }
        else
        {
            _lblCurrent.Text = $"\u200Fالكمية الحالية: {_medicine.TotalQuantity} حبة · أدخل تشغيلة جديدة";
            _numNewQty.Value = 0;
        }
        LayoutBody();
    }

    private MedicineBatch? SelectedBatch()
    {
        if (_cmbBatch.SelectedIndex < 0 || _cmbBatch.SelectedIndex >= _batches.Count)
            return null;
        return _batches[_cmbBatch.SelectedIndex];
    }

    private void Save()
    {
        try
        {
            var newQty = (int)_numNewQty.Value;
            var batch = SelectedBatch();
            string batchNumber;
            string expiry;
            long cost;
            int currentQty;
            if (batch is not null)
            {
                batchNumber = batch.BatchNumber;
                expiry = batch.ExpiryDate;
                cost = batch.UnitCostMinor;
                currentQty = batch.QuantityRemaining;
            }
            else
            {
                batchNumber = _txtBatch.Text.Trim();
                expiry = _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                cost = _medicine.DefaultPurchasePriceMinor;
                currentQty = 0;
                if (string.IsNullOrWhiteSpace(batchNumber))
                    throw new ArgumentException("أدخل رقم التشغيلة.");
                if (newQty <= 0)
                    throw new ArgumentException("كمية التشغيلة الجديدة يجب أن تكون أكبر من صفر.");
            }

            var delta = newQty - currentQty;
            if (delta == 0)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }

            var notes = string.IsNullOrWhiteSpace(_txtNotes.Text)
                ? $"تعديل الكمية من {currentQty} إلى {newQty}"
                : _txtNotes.Text.Trim();
            _services.Medicines.AddOrAdjustBatch(
                _medicine.Id,
                batchNumber,
                expiry,
                delta,
                cost,
                StockMovementTypes.Adjustment,
                notes,
                _services.RequireUserId());
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تعديل الكمية",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var viewW = _body.ClientSize.Width;
        if (_body.VerticalScroll.Visible)
            viewW += SystemInformation.VerticalScrollBarWidth;
        var w = Math.Max(40, viewW - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
        const int gapLabelField = 8;
        const int gapFields = 14;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        _lblSubtitle.SetBounds(x, y, w, labelH + 4);
        y += labelH + 8;
        _lblCurrent.SetBounds(x, y, w, labelH + 8);
        y += labelH + 16;

        void Place(Label label, Control field)
        {
            if (!field.Visible && field is not Label)
            {
                label.Visible = false;
                return;
            }

            label.Visible = true;
            field.Visible = true;
            label.SetBounds(x, y, w, labelH);
            y += labelH + gapLabelField;
            var h = field is KryptonDateTimePicker ? Math.Max(inputH, field.Height) : inputH;
            field.SetBounds(x, y, w, h);
            y += h + gapFields;
        }

        Place(_lblBatch, _cmbBatch);
        if (_txtBatch.Visible)
        {
            Place(_lblBatchNo, _txtBatch);
            Place(_lblExpiry, _dtExpiry);
        }
        else
        {
            _lblBatchNo.Visible = false;
            _txtBatch.Visible = false;
            _lblExpiry.Visible = false;
            _dtExpiry.Visible = false;
        }
        Place(_lblNewQty, _numNewQty);
        Place(_lblNotes, _txtNotes);
        _body.AutoScrollMinSize = new Size(0, y + pad.Bottom);
    }

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(140, _btnSave.Width), btnH);
        _btnCancel.Size = new Size(Math.Max(110, _btnCancel.Width), btnH);
        _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
        _btnCancel.Location = new Point(_btnSave.Left - gap - _btnCancel.Width, _footer.Padding.Top);
    }

    private static void StyleFieldLabel(Label lbl, string text, bool muted = false)
    {
        lbl.Text = text;
        lbl.Font = muted ? AppTheme.FontRegular(10.5f) : AppTheme.FontBold(10.5f);
        lbl.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 4, 4, 4);
        lbl.BackColor = Color.White;
    }

    private static void StyleArabicCombo(KryptonComboBox combo)
    {
        combo.RightToLeft = RightToLeft.Yes;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Near;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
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
}
