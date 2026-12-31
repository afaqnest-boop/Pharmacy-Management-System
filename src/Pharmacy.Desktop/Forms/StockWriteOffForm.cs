using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Writes off expired or damaged units of one batch, at the cost of that batch.</summary>
public sealed class StockWriteOffForm : KryptonForm
{
    private const int ButtonHeight = 46;

    private readonly AppServices _services;
    private readonly List<MedicineBatch> _batches;
    private readonly KryptonComboBox _cmbBatch = new();
    private readonly KryptonComboBox _cmbReason = new();
    private readonly KryptonNumericUpDown _numQuantity = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly Label _lblLoss;
    private readonly KryptonButton _btnSave;

    public StockWriteOffForm(AppServices services, Medicine medicine, string? preferredBatchId = null)
    {
        _services = services;
        _batches = services.Medicines.GetBatchesForMedicine(medicine.Id, includeEmpty: false)
            .Where(b => b.QuantityRemaining > 0).ToList();

        Text = "إتلاف كمية من المخزون";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        foreach (var combo in new[] { _cmbBatch, _cmbReason })
        {
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            AppTheme.StyleCombo(combo);
            combo.RightToLeft = RightToLeft.Yes;
        }
        foreach (var b in _batches)
            _cmbBatch.Items.Add($"{PopupStyle.Ltr(b.BatchNumber)} · {PopupStyle.Ltr(b.ExpiryDate)} · المتبقي {b.QuantityRemaining} حبة");
        foreach (var type in StockWriteOffRules.MovementTypes)
            _cmbReason.Items.Add(StockWriteOffRules.ReasonLabel(type));

        _numQuantity.Minimum = 1;
        _numQuantity.Maximum = 1;
        AppTheme.StyleNumeric(_numQuantity);
        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtNotes);

        _lblLoss = FieldLabel("");
        _lblLoss.ForeColor = AppTheme.Danger;

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            BackColor = Color.White,
            Padding = new Padding(28, 12, 28, 4),
            RightToLeft = RightToLeft.No
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
        var inputH = Math.Max(AppTheme.InputHeight(), 40);
        var bodyH = body.Padding.Vertical;
        void Add(Control control, int height, int bottomGap)
        {
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(0, 0, 0, bottomGap);
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, height + bottomGap));
            body.Controls.Add(control, 0, body.RowCount++);
            bodyH += height + bottomGap;
        }
        body.RowCount = 0;
        var title = FieldLabel($"الدواء: {HumanIdRules.FormatNameWithCode(medicine.ArabicName, medicine.Code)}");
        title.AutoEllipsis = true;
        Add(title, labelH, 6);
        foreach (var (caption, field) in new (string, Control)[]
                 {
                     ("التشغيلة", _cmbBatch), ("سبب الإتلاف", _cmbReason),
                     ("الكمية بالحبة", _numQuantity), ("ملاحظات (اختياري)", _txtNotes)
                 })
        {
            field.AccessibleName = caption;
            Add(FieldLabel(caption), labelH, 2);
            Add(field, inputH, 10);
        }
        Add(_lblLoss, labelH, 4);

        _btnSave = PopupStyle.Button("تأكيد الإتلاف", Save, primary: true);
        var cancel = PopupStyle.Button("إلغاء", () => { DialogResult = DialogResult.Cancel; Close(); });
        var footer = new Panel { Dock = DockStyle.Bottom, Height = ButtonHeight + 28, BackColor = Color.White, RightToLeft = RightToLeft.No };
        footer.Controls.Add(_btnSave);
        footer.Controls.Add(cancel);
        footer.Resize += (_, _) =>
        {
            _btnSave.SetBounds(footer.ClientSize.Width - 28 - 170, 14, 170, ButtonHeight);
            cancel.SetBounds(_btnSave.Left - 10 - 120, 14, 120, ButtonHeight);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        ClientSize = new Size(520, bodyH + footer.Height);
        AcceptButton = _btnSave;
        CancelButton = cancel;

        _cmbBatch.SelectedIndexChanged += (_, _) => ApplyBatch();
        _numQuantity.ValueChanged += (_, _) => ShowLoss();
        if (_batches.Count > 0)
        {
            var preferred = _batches.FindIndex(b => b.Id == preferredBatchId);
            _cmbBatch.SelectedIndex = Math.Max(0, preferred);
        }

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            // The title bar inside the window takes part of its height.
            var titleH = host.Controls.OfType<Panel>().Where(p => p != body && p != footer && p.Dock == DockStyle.Top).Sum(p => p.Height);
            Height += titleH + bodyH + footer.Height - host.ClientSize.Height;
            PopupStyle.KeepOnScreen(this);
            _numQuantity.Focus();
        };
    }

    public bool HasBatches => _batches.Count > 0;

    private MedicineBatch? SelectedBatch => _cmbBatch.SelectedIndex < 0 ? null : _batches[_cmbBatch.SelectedIndex];

    /// <summary>An expired batch starts as "expired, all of it"; for any other batch the user picks the reason and the quantity.</summary>
    private void ApplyBatch()
    {
        if (SelectedBatch is not { } batch)
            return;
        var expired = StockWriteOffRules.IsExpired(batch.ExpiryDate, DateTime.Today);
        _numQuantity.Maximum = batch.QuantityRemaining;
        _numQuantity.Value = expired ? batch.QuantityRemaining : 1;
        _cmbReason.SelectedIndex = expired ? 0 : -1;
        ShowLoss();
    }

    private void ShowLoss()
    {
        if (SelectedBatch is { } batch)
            _lblLoss.Text = PopupStyle.Rtl(
                $"الخسارة: {Money.Format((long)_numQuantity.Value * batch.UnitCostMinor, _services.CurrentSettings.CurrencySymbol)}");
    }

    private void Save()
    {
        try
        {
            if (SelectedBatch is not { } batch)
                return;
            if (_cmbReason.SelectedIndex < 0)
                throw new ArgumentException(StockWriteOffRules.ReasonMessage);
            _services.Medicines.WriteOffBatch(
                batch.Id, (int)_numQuantity.Value, StockWriteOffRules.MovementTypes[_cmbReason.SelectedIndex],
                _txtNotes.Text, _services.RequireUserId());
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الإتلاف", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static Label FieldLabel(string text) => new()
    {
        Text = PopupStyle.Rtl(text),
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextPrimary,
        BackColor = Color.White,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No
    };

    public string LossForTests => PopupStyle.Plain(_lblLoss.Text);
    public string ReasonForTests => _cmbReason.SelectedItem?.ToString() ?? "";
    public int QuantityForTests => (int)_numQuantity.Value;

    public void SaveForTests(int quantity, string reason, string notes = "")
    {
        _numQuantity.Value = quantity;
        _cmbReason.SelectedItem = reason;
        _txtNotes.Text = notes;
        Save();
    }
}
