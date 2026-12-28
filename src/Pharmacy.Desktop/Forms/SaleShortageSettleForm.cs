using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Chooses the batch the missing units came from. A balance that is too low is corrected openly, with a reason.</summary>
public sealed class SaleShortageSettleForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly SaleShortage _shortage;
    private readonly List<SaleShortageBatch> _batches;
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly Label _lblMedicine = new();
    private readonly Label _lblSale = new();
    private readonly Label _lblBatch = new();
    private readonly Label _lblQty = new();
    private readonly Label _lblEffect = new();
    private readonly Label _lblReason = new();
    private readonly KryptonComboBox _cmbBatch = new();
    private readonly KryptonNumericUpDown _numQty = new();
    private readonly KryptonTextBox _txtReason = new();
    private readonly KryptonButton _btnSave = new() { Text = "تسوية" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    public bool HasBatches => _batches.Count > 0;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ReasonVisibleForTests => _txtReason.Enabled;

    public SaleShortageSettleForm(AppServices services, SaleShortage shortage)
    {
        _services = services;
        _shortage = shortage;
        _batches = services.Sales.GetShortageBatches(shortage.Id, services.RequireUserId());

        Text = "تسوية النقص";
        Size = PopupStyle.FormSize(600, 790);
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

        StyleLabel(_lblMedicine, HumanIdRules.FormatNameWithCode(shortage.MedicineArabicName, shortage.MedicineCode));
        StyleLabel(_lblSale, $"الناقص {shortage.OpenQuantity} حبة من الفاتورة {shortage.InvoiceNumber}", muted: true);
        StyleLabel(_lblBatch, "التشغيلة التي بيعت منها");
        StyleLabel(_lblQty, "الكمية (حبة)");
        StyleLabel(_lblEffect, "", muted: true);
        StyleLabel(_lblReason, "سبب تصحيح الرصيد *");

        AppTheme.StyleCombo(_cmbBatch);
        _cmbBatch.RightToLeft = RightToLeft.Yes;
        _cmbBatch.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbBatch.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var batch in _batches)
            _cmbBatch.Items.Add($"{batch.BatchNumber} · {batch.ExpiryDate} · الرصيد {batch.QuantityRemaining} حبة");
        _cmbBatch.AccessibleName = "التشغيلة التي بيعت منها";
        _cmbBatch.SelectedIndexChanged += (_, _) => ShowEffect();

        _numQty.Minimum = 1;
        _numQty.Maximum = Math.Max(1, shortage.OpenQuantity);
        _numQty.DecimalPlaces = 0;
        _numQty.Value = _numQty.Maximum;
        AppTheme.StyleNumericField(_numQty);
        _numQty.AccessibleName = "الكمية بالحبة";
        _numQty.ValueChanged += (_, _) => ShowEffect();

        AppTheme.StyleTextBox(_txtReason);
        _txtReason.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtReason);

        _body.Controls.AddRange([_lblMedicine, _lblSale, _lblBatch, _cmbBatch, _lblQty, _numQty, _lblEffect, _lblReason, _txtReason]);
        _body.Resize += (_, _) => LayoutBody();

        _footer.Dock = DockStyle.Bottom;
        _footer.Height = 78;
        _footer.BackColor = Color.White;
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_btnSave, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);
        _btnSave.Click += (_, _) => Save();
        _btnCancel.DialogResult = DialogResult.Cancel;
        _footer.Controls.Add(_btnSave);
        _footer.Controls.Add(_btnCancel);
        _footer.Resize += (_, _) => LayoutFooter();

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        CancelButton = _btnCancel;

        if (HasBatches)
            _cmbBatch.SelectedIndex = 0;
        ShowEffect();
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PopupStyle.KeepOnScreen(this);
            LayoutBody();
            LayoutFooter();
            _cmbBatch.Focus();
        };
    }

    public void SelectForTests(int batchIndex, int quantity)
    {
        _cmbBatch.SelectedIndex = batchIndex;
        _numQty.Value = quantity;
    }

    private SaleShortageBatch? SelectedBatch =>
        _cmbBatch.SelectedIndex >= 0 && _cmbBatch.SelectedIndex < _batches.Count ? _batches[_cmbBatch.SelectedIndex] : null;

    private int Correction =>
        SelectedBatch is { } batch ? SaleShortageRules.CorrectionNeeded((int)_numQty.Value, batch.QuantityRemaining) : 0;

    private void ShowEffect()
    {
        if (SelectedBatch is not { } batch)
            return;
        var quantity = (int)_numQty.Value;
        var correction = Correction;
        _lblEffect.Text = PopupStyle.Rtl(correction > 0
            ? $"الرصيد لا يكفي، سيُصحَّح بإضافة {correction} حبة ثم تُخصم.\nهل بيع مرتجع لم يُسجَّل؟ ألغِ النافذة وسجّله أولاً."
            : $"سيُخصم {quantity} حبة، ويصبح رصيد التشغيلة {batch.QuantityRemaining - quantity} حبة.");
        _lblEffect.ForeColor = correction > 0 ? AppTheme.PrimaryDark : AppTheme.TextMuted;
        _txtReason.Enabled = correction > 0;
        _lblReason.Visible = _txtReason.Visible = correction > 0;
    }

    private void Save()
    {
        if (SelectedBatch is not { } batch)
            return;
        try
        {
            _services.Sales.SettleShortage(new SaleShortageSettleRequest
            {
                ShortageId = _shortage.Id,
                BatchId = batch.Id,
                Quantity = (int)_numQty.Value,
                CorrectionQuantity = Correction,
                Reason = Correction > 0 ? _txtReason.Text : null,
                ActingUserId = _services.RequireUserId()
            });
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تسوية النقص", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (_txtReason.Enabled)
                _txtReason.Focus();
        }
    }

    private static void StyleLabel(Label label, string text, bool muted = false)
    {
        label.Text = PopupStyle.Rtl(text);
        label.AutoSize = false;
        label.Font = muted ? AppTheme.FontRegular(10.5f) : AppTheme.FontBold(10.5f);
        label.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
        label.TextAlign = ContentAlignment.MiddleRight;
        label.RightToLeft = RightToLeft.No;
    }

    private void LayoutBody()
    {
        var x = _body.Padding.Left;
        var width = Math.Max(80, _body.ClientSize.Width - _body.Padding.Horizontal);
        var caption = AppTheme.CaptionHeight();
        var y = _body.Padding.Top;
        void Place(Control control, int height, int gap)
        {
            control.SetBounds(x, y, width, height);
            y += height + gap;
        }
        Place(_lblMedicine, caption, 2);
        Place(_lblSale, caption, 8);
        Place(_lblBatch, caption, 4);
        Place(_cmbBatch, AppTheme.InputHeight(), 14);
        Place(_lblQty, caption, 4);
        Place(_numQty, AppTheme.InputHeight(), 10);
        Place(_lblEffect, caption * 2, 6);
        Place(_lblReason, caption, 4);
        Place(_txtReason, AppTheme.InputHeight() + 6, 0);
    }

    private void LayoutFooter()
    {
        const int width = 140, height = 46;
        // The styled buttons have a minimum width of their own.
        _btnSave.MinimumSize = _btnCancel.MinimumSize = Size.Empty;
        _btnSave.SetBounds(_footer.ClientSize.Width - 28 - width, 16, width, height);
        _btnCancel.SetBounds(28, 16, width, height);
    }
}
