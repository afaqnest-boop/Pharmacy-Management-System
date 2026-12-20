using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SupplierPaymentDialog : KryptonForm
{
    private readonly AppServices _services;
    private readonly Supplier _supplier;
    private readonly Purchase _purchase;
    private readonly Label _lblSummary = new();
    private readonly Label _lblAmount = new();
    private readonly Label _lblMethod = new();
    private readonly Label _lblNotes = new();
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly KryptonComboBox _cmbMethod = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly KryptonButton _btnSave = new() { Text = "تأكيد الدفعة" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private readonly string? _openingBalanceId;

    /// <summary>Pays down the supplier opening balance instead of a purchase invoice.</summary>
    public SupplierPaymentDialog(AppServices services, Supplier supplier, SupplierOpeningBalance opening)
        : this(services, supplier, new Purchase
        {
            Id = opening.Id,
            InvoiceNumber = SupplierOpeningBalance.DisplayName,
            TotalCostMinor = opening.AmountMinor,
            PaidAmountMinor = opening.PaidAmountMinor
        })
    {
        _openingBalanceId = opening.Id;
        _lblSummary.Text =
            $"\u200Fالمورد: {supplier.Name}\nالمتبقي من الرصيد الافتتاحي: {Money.Format(opening.RemainingMinor, services.CurrentSettings.CurrencySymbol)}";
    }

    public void SetAmountForTests(decimal amount) => _numAmount.Value = amount;

    public void SaveForTests() => Save();

    public SupplierPaymentDialog(AppServices services, Supplier supplier, Purchase purchase)
    {
        _services = services;
        _supplier = supplier;
        _purchase = purchase;

        Text = "تسجيل دفعة للمورد";
        Size = new Size(480, 480);
        MinimumSize = new Size(460, 440);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var cur = services.CurrentSettings.CurrencySymbol;

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 16, 28, 12);
        _body.RightToLeft = RightToLeft.No;

        _lblSummary.Text =
            $"\u200Fالمورد: {supplier.Name}\nالمتبقي على الفاتورة {purchase.InvoiceNumber}: {Money.Format(purchase.CollectibleRemainingMinor, cur)}";
        _lblSummary.Font = AppTheme.FontBold(10f);
        _lblSummary.ForeColor = AppTheme.TextPrimary;
        _lblSummary.AutoSize = false;
        _lblSummary.AutoEllipsis = false;
        _lblSummary.RightToLeft = RightToLeft.No;
        _lblSummary.TextAlign = ContentAlignment.TopRight;
        _lblSummary.Padding = new Padding(4, 0, 4, 0);

        StyleFieldLabel(_lblAmount, $"\u200Fمبلغ الدفعة ({cur})");
        StyleFieldLabel(_lblMethod, "\u200Fطريقة الدفع");
        StyleFieldLabel(_lblNotes, "\u200Fمرجع / ملاحظات (اختياري)");

        _numAmount.DecimalPlaces = 2;
        var due = Money.ToDecimal(purchase.CollectibleRemainingMinor);
        if (due <= 0)
        {
            _numAmount.Minimum = 0;
            _numAmount.Maximum = 0;
            _numAmount.Value = 0;
            _numAmount.Enabled = false;
        }
        else
        {
            _numAmount.Maximum = due;
            _numAmount.Minimum = 0.01m;
            _numAmount.Value = due;
        }
        AppTheme.StyleNumeric(_numAmount, 12f);

        _cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        StyleArabicCombo(_cmbMethod);

        AppTheme.StyleTextBox(_txtNotes);
        _txtNotes.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtNotes);

        _body.Controls.Add(_lblSummary);
        _body.Controls.Add(_lblAmount);
        _body.Controls.Add(_numAmount);
        _body.Controls.Add(_lblMethod);
        _body.Controls.Add(_cmbMethod);
        _body.Controls.Add(_lblNotes);
        _body.Controls.Add(_txtNotes);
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
        PolishDialogButton(_btnCancel, btnH, 120);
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

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 140);
            PolishDialogButton(_btnCancel, btnH, 120);
            LayoutBody();
            LayoutFooter(btnH);
        };
    }

    private static void StyleFieldLabel(Label lbl, string text)
    {
        lbl.Text = text;
        lbl.Font = AppTheme.FontBold(10f);
        lbl.ForeColor = AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 0, 4, 0);
    }

    private static void StyleArabicCombo(KryptonComboBox combo)
    {
        combo.RightToLeft = RightToLeft.No;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateCommon.ComboBox.Content.Padding = new Padding(12, 6, 36, 6);
        combo.StateNormal.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateActive.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Far;
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var w = Math.Max(40, _body.ClientSize.Width - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        const int labelH = 28;
        const int gapLabelField = 8;
        const int gapFields = 14;
        var inputH = AppTheme.InputHeight();

        _lblSummary.SetBounds(x, y, w, 52);
        y += 52 + 12;

        void Place(Label label, Control field)
        {
            label.SetBounds(x, y, w, labelH);
            y += labelH + gapLabelField;
            field.SetBounds(x, y, w, inputH);
            y += inputH + gapFields;
        }

        Place(_lblAmount, _numAmount);
        Place(_lblMethod, _cmbMethod);
        Place(_lblNotes, _txtNotes);
    }

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(140, _btnSave.Width), btnH);
        _btnCancel.Size = new Size(Math.Max(120, _btnCancel.Width), btnH);
        _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
        _btnCancel.Location = new Point(_btnSave.Left - gap - _btnCancel.Width, _footer.Padding.Top);
    }

    private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var pad = new Padding(20, 8, 20, 8);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Character;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    private void Save()
    {
        try
        {
            var method = _cmbMethod.SelectedIndex switch
            {
                1 => PaymentMethods.Card,
                2 => PaymentMethods.BankTransfer,
                3 => PaymentMethods.Other,
                _ => PaymentMethods.Cash
            };

            var notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim();
            if (_openingBalanceId is not null)
            {
                _services.SupplierAccounts.CollectPaymentForOpeningBalance(
                    _supplier.Id, _openingBalanceId, Money.FromDecimal(_numAmount.Value), method,
                    _services.RequireUserId(), notes, _clientRequestId);
            }
            else
            {
                _services.SupplierAccounts.CollectPaymentForPurchase(
                    _supplier.Id, _purchase.Id, Money.FromDecimal(_numAmount.Value), method,
                    _services.RequireUserId(), notes, _clientRequestId);
            }

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تسجيل الدفعة");
        }
    }
}
