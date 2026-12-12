using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CheckoutDialog : KryptonForm
{
    private readonly long _netTotalMinor;
    private readonly string _currency;
    private readonly KryptonTextBox _txtCustomer;
    private readonly KryptonComboBox _cmbPayment;
    private readonly KryptonNumericUpDown _numPaid;
    private readonly Label _lblChangeVal;
    private readonly KryptonCheckBox _chkPrintReceipt;
    private readonly KryptonCheckBox _chkPreviewReceipt;

    public string CustomerName => _txtCustomer.Text.Trim();
    public string PaymentMethod => _cmbPayment.SelectedIndex == 1 ? PaymentMethods.Card : PaymentMethods.Cash;
    public long PaidAmountMinor => Money.FromDecimal(_numPaid.Value);
    public bool ShouldPrintReceipt => _chkPrintReceipt.Checked;
    public bool ShouldPreviewOnly => _chkPreviewReceipt.Checked;

    public CheckoutDialog(long subtotalMinor, long discountMinor, long netTotalMinor, string currency)
    {
        _netTotalMinor = netTotalMinor;
        _currency = currency;

        Text = "إتمام عملية البيع وإصدار الفاتورة";
        Size = new Size(460, 490);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);

        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 96,
            BackColor = AppTheme.Primary,
            Padding = new Padding(20, 12, 20, 12)
        };
        header.Controls.Add(new Label
        {
            Text = Money.Format(netTotalMinor, currency),
            Font = AppTheme.FontHeading(22f),
            ForeColor = Color.White,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter
        });
        header.Controls.Add(new Label
        {
            Text = discountMinor > 0
                ? $"الصافي المطلوب دفعه (بعد خصم {Money.Format(discountMinor, currency)} من {Money.Format(subtotalMinor, currency)})"
                : "الصافي المطلوب دفعه",
            Font = AppTheme.FontRegular(9.5f),
            ForeColor = AppTheme.PrimaryLight,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleCenter
        });

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(26, 16, 26, 12)
        };

        // Customer Name
        _txtCustomer = new KryptonTextBox { Dock = DockStyle.Top, Height = 34 };
        AppTheme.StyleTextBox(_txtCustomer, 10f);
        AddLabeledControl(body, "اسم المشتري (اختياري)", _txtCustomer, 64);

        // Payment Method
        _cmbPayment = new KryptonComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbPayment.Items.Add("نقدي (كاش)");
        _cmbPayment.Items.Add("بطاقة / دفع إلكتروني");
        AppTheme.StyleCombo(_cmbPayment);
        _cmbPayment.SelectedIndex = 0;
        AddLabeledControl(body, "طريقة الدفع", _cmbPayment, 64);

        // Paid Amount
        _numPaid = new KryptonNumericUpDown
        {
            Dock = DockStyle.Top,
            DecimalPlaces = 2,
            Maximum = 10_000_000m,
            Minimum = 0m,
            Value = Money.ToDecimal(netTotalMinor)
        };
        AppTheme.StyleNumeric(_numPaid, 12f);
        _numPaid.StateCommon.Content.Font = AppTheme.FontBold(12f);
        _numPaid.ValueChanged += (_, _) => UpdateChange();
        AddLabeledControl(body, $"المبلغ المدفوع ({currency})", _numPaid, 66);

        // Change Display
        var changePanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 46,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(12, 6, 12, 6)
        };
        var lblChangeTitle = new Label
        {
            Text = "المتبقي للعميل:",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Right,
            Width = 130,
            TextAlign = ContentAlignment.MiddleRight
        };
        _lblChangeVal = new Label
        {
            Text = Money.Format(0, currency),
            Font = AppTheme.FontHeading(13f),
            ForeColor = AppTheme.Success,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        changePanel.Controls.Add(_lblChangeVal);
        changePanel.Controls.Add(lblChangeTitle);
        body.Controls.Add(changePanel);
        changePanel.BringToFront();

        // Print options
        var printWrap = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(0, 10, 0, 0) };
        _chkPrintReceipt = new KryptonCheckBox
        {
            Text = "إصدار الفاتورة المختصرة للمشتري بعد الحفظ",
            Checked = true,
            Dock = DockStyle.Top,
            Height = 26
        };
        _chkPreviewReceipt = new KryptonCheckBox
        {
            Text = "معاينة الفاتورة على الشاشة قبل الطباعة",
            Checked = true,
            Dock = DockStyle.Top,
            Height = 26
        };
        AppTheme.StyleCheck(_chkPrintReceipt);
        AppTheme.StyleCheck(_chkPreviewReceipt);
        printWrap.Controls.Add(_chkPreviewReceipt);
        printWrap.Controls.Add(_chkPrintReceipt);
        body.Controls.Add(printWrap);
        printWrap.BringToFront();

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(26, 10, 26, 12)
        };

        var btnConfirm = new KryptonButton { Text = "تأكيد البيع وحفظ الفاتورة", Dock = DockStyle.Right, Width = 210 };
        AppTheme.StyleSuccessButton(btnConfirm, 10.5f);
        btnConfirm.Click += (_, _) => ConfirmCheckout();

        var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 110 };
        AppTheme.StyleSecondaryButton(btnCancel, 10f);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnConfirm);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        host.Controls.Add(header);

        AppTheme.PolishText(this);
        AcceptButton = btnConfirm;
        CancelButton = btnCancel;
        Shown += (_, _) => _numPaid.Focus();
    }

    private static void AddLabeledControl(Panel parent, string label, Control control, int height)
    {
        var wrap = new Panel { Dock = DockStyle.Top, Height = height, Padding = new Padding(0, 0, 0, 8) };
        var lbl = new Label
        {
            Text = label,
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        };
        wrap.Controls.Add(control);
        wrap.Controls.Add(lbl);
        parent.Controls.Add(wrap);
        wrap.BringToFront();
    }

    private void UpdateChange()
    {
        var paid = Money.FromDecimal(_numPaid.Value);
        var diff = paid - _netTotalMinor;
        _lblChangeVal.Text = Money.Format(diff, _currency);
        _lblChangeVal.ForeColor = diff < 0 ? AppTheme.Danger : AppTheme.Success;
    }

    private void ConfirmCheckout()
    {
        if (PaidAmountMinor < _netTotalMinor)
        {
            KryptonMessageBox.Show(this, "المبلغ المدفوع أقل من صافي الفاتورة المطلوب.", "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            _numPaid.Focus();
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
