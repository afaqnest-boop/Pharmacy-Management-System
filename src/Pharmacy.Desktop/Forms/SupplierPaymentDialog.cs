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
    private readonly KryptonNumericUpDown _numAmount = new();
    private readonly KryptonComboBox _cmbMethod = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");

    public SupplierPaymentDialog(AppServices services, Supplier supplier, Purchase purchase)
    {
        _services = services;
        _supplier = supplier;
        _purchase = purchase;

        Text = $"تسجيل دفعة للمورد — {purchase.InvoiceNumber}";
        Size = new Size(440, 380);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);

        var cur = services.CurrentSettings.CurrencySymbol;
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(22, 14, 22, 10) };
        body.Controls.Add(new Label
        {
            Text = $"المورد: {supplier.Name}\nالمتبقي على الفاتورة: {Money.Format(purchase.RemainingMinor, cur)}",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 48,
            TextAlign = ContentAlignment.TopRight
        });

        _numAmount.DecimalPlaces = 2;
        _numAmount.Maximum = Math.Max(0.01m, Money.ToDecimal(purchase.RemainingMinor));
        _numAmount.Minimum = 0.01m;
        _numAmount.Value = Money.ToDecimal(purchase.RemainingMinor);
        AppTheme.StyleNumeric(_numAmount, 12f);
        AddRow(body, $"مبلغ الدفعة ({cur})", _numAmount);

        _cmbMethod.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMethod.Items.AddRange(["نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        AddRow(body, "طريقة الدفع", _cmbMethod);

        AppTheme.StyleTextBox(_txtNotes);
        AddRow(body, "مرجع / ملاحظات (اختياري)", _txtNotes);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White, Padding = new Padding(22, 10, 22, 10) };
        var btnSave = new KryptonButton { Text = "تأكيد الدفعة", Dock = DockStyle.Right, Width = 140 };
        AppTheme.StyleSuccessButton(btnSave, 10f);
        btnSave.Click += (_, _) => Save();
        var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 100 };
        AppTheme.StyleSecondaryButton(btnCancel, 10f);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        AcceptButton = btnSave;
    }

    private static void AddRow(Panel parent, string label, Control ctrl)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 64 };
        ctrl.Dock = DockStyle.Top;
        p.Controls.Add(ctrl);
        p.Controls.Add(new Label
        {
            Text = label,
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        });
        parent.Controls.Add(p);
        p.BringToFront();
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

            _services.SupplierAccounts.CollectPaymentForPurchase(
                _supplier.Id,
                _purchase.Id,
                Money.FromDecimal(_numAmount.Value),
                method,
                _services.CurrentUser!.Id,
                string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim(),
                _clientRequestId);

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "تعذر تسجيل الدفعة",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
    }
}
