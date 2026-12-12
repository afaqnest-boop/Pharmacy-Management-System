using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CheckoutDialog : KryptonForm
{
    private readonly AppServices _services;
    private readonly long _netTotalMinor;
    private readonly string _currency;
    private List<Customer> _customers = [];
    private readonly KryptonComboBox _cmbCustomer;
    private readonly KryptonComboBox _cmbPayment;
    private readonly KryptonNumericUpDown _numPaid;
    private readonly Label _lblBalanceVal;
    private readonly KryptonCheckBox _chkPrintReceipt;
    private readonly KryptonCheckBox _chkPreviewReceipt;

    public string? CustomerId =>
        _cmbCustomer.SelectedIndex > 0 && _cmbCustomer.SelectedIndex <= _customers.Count
            ? _customers[_cmbCustomer.SelectedIndex - 1].Id
            : null;

    public string CustomerName =>
        CustomerId is null
            ? ""
            : _customers[_cmbCustomer.SelectedIndex - 1].Name;

    public string PaymentMethod => _cmbPayment.SelectedIndex switch
    {
        1 => PaymentMethods.Card,
        2 => PaymentMethods.BankTransfer,
        3 => PaymentMethods.Other,
        _ => PaymentMethods.Cash
    };

    public long PaidAmountMinor => Money.FromDecimal(_numPaid.Value);
    public bool ShouldPrintReceipt => _chkPrintReceipt.Checked;
    public bool ShouldPreviewOnly => _chkPreviewReceipt.Checked;

    public CheckoutDialog(AppServices services, long subtotalMinor, long discountMinor, long netTotalMinor, string currency)
    {
        _services = services;
        _netTotalMinor = netTotalMinor;
        _currency = currency;

        Text = "إتمام عملية البيع وإصدار الفاتورة";
        Size = new Size(480, 560);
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

        var customerRow = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(0, 0, 0, 8) };
        _cmbCustomer = new KryptonComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        AppTheme.StyleCombo(_cmbCustomer);
        var btnQuickCustomer = new KryptonButton { Text = "+ عميل", Dock = DockStyle.Left, Width = 88 };
        AppTheme.StyleSecondaryButton(btnQuickCustomer, 9f);
        btnQuickCustomer.Click += (_, _) => QuickAddCustomer();
        customerRow.Controls.Add(_cmbCustomer);
        customerRow.Controls.Add(btnQuickCustomer);
        AddLabeledPanel(body, "العميل (إلزامي للدفع الجزئي / الآجل)", customerRow, 72);

        _cmbPayment = new KryptonComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbPayment.Items.Add("نقدي (كاش)");
        _cmbPayment.Items.Add("بطاقة / دفع إلكتروني");
        _cmbPayment.Items.Add("تحويل بنكي");
        _cmbPayment.Items.Add("أخرى");
        AppTheme.StyleCombo(_cmbPayment);
        _cmbPayment.SelectedIndex = 0;
        AddLabeledControl(body, "طريقة الدفع", _cmbPayment, 64);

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
        AddLabeledControl(body, $"المبلغ المستلم ({currency})", _numPaid, 66);

        var balancePanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 46,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(12, 6, 12, 6)
        };
        var lblBalanceTitle = new Label
        {
            Text = "الباقي / المتبقي:",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Right,
            Width = 140,
            TextAlign = ContentAlignment.MiddleRight
        };
        _lblBalanceVal = new Label
        {
            Text = Money.Format(0, currency),
            Font = AppTheme.FontHeading(13f),
            ForeColor = AppTheme.Success,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        balancePanel.Controls.Add(_lblBalanceVal);
        balancePanel.Controls.Add(lblBalanceTitle);
        body.Controls.Add(balancePanel);
        balancePanel.BringToFront();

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

        // Load customers and wire balance updates only after _numPaid / _lblBalanceVal exist.
        // SelectedIndexChanged during ReloadCustomers previously called UpdateBalance too early (NRE).
        ReloadCustomers(null);
        _cmbCustomer.SelectedIndexChanged += (_, _) => UpdateBalance();
        _numPaid.ValueChanged += (_, _) => UpdateBalance();
        UpdateBalance();

        AppTheme.PolishText(this);
        AcceptButton = btnConfirm;
        CancelButton = btnCancel;
        Shown += (_, _) =>
        {
            UpdateBalance();
            _numPaid.Focus();
        };
    }

    private void ReloadCustomers(string? selectId)
    {
        _customers = _services.CustomerAccounts.Search().ToList();
        _cmbCustomer.Items.Clear();
        _cmbCustomer.Items.Add("-- زبون نقدي (بدون حساب) --");
        foreach (var c in _customers)
        {
            var phone = string.IsNullOrWhiteSpace(c.Phone) ? "" : $" · {c.Phone}";
            _cmbCustomer.Items.Add($"{c.Name}{phone}");
        }

        var idx = 0;
        if (!string.IsNullOrWhiteSpace(selectId))
        {
            var found = _customers.FindIndex(c => c.Id == selectId);
            if (found >= 0) idx = found + 1;
        }
        _cmbCustomer.SelectedIndex = idx;
    }

    private void QuickAddCustomer()
    {
        using var dlg = new CustomerEditorForm(_services);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SavedCustomer is null)
            return;
        ReloadCustomers(dlg.SavedCustomer.Id);
        UpdateBalance();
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

    private static void AddLabeledPanel(Panel parent, string label, Control control, int height)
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
        control.Dock = DockStyle.Fill;
        wrap.Controls.Add(control);
        wrap.Controls.Add(lbl);
        parent.Controls.Add(wrap);
        wrap.BringToFront();
    }

    private void UpdateBalance()
    {
        try
        {
            var totals = SalePaymentRules.ComputeCheckoutPayment(_netTotalMinor, PaidAmountMinor, CustomerId is not null);
            if (totals.ChangeMinor > 0)
            {
                _lblBalanceVal.Text = $"متبقي للعميل (الباقي): {Money.Format(totals.ChangeMinor, _currency)}";
                _lblBalanceVal.ForeColor = AppTheme.Success;
            }
            else if (totals.RemainingMinor > 0)
            {
                _lblBalanceVal.Text = $"مستحق على العميل: {Money.Format(totals.RemainingMinor, _currency)} · {SalePaymentRules.DescribePaymentStatus(totals.PaymentStatus)}";
                _lblBalanceVal.ForeColor = AppTheme.Danger;
            }
            else
            {
                _lblBalanceVal.Text = "مدفوعة بالكامل";
                _lblBalanceVal.ForeColor = AppTheme.Success;
            }
        }
        catch (ArgumentException ex)
        {
            _lblBalanceVal.Text = ex.Message;
            _lblBalanceVal.ForeColor = AppTheme.Danger;
        }
    }

    private void ConfirmCheckout()
    {
        try
        {
            _ = SalePaymentRules.ComputeCheckoutPayment(_netTotalMinor, PaidAmountMinor, CustomerId is not null);
        }
        catch (ArgumentException ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            if (CustomerId is null) _cmbCustomer.Focus();
            else _numPaid.Focus();
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
