using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Confirms how a new purchase invoice is paid before it is received. Only picks a
/// <see cref="PurchasePaymentMode"/>; the paid amount itself is resolved by the repository.
/// </summary>
public sealed class PurchasePaymentDecisionForm : KryptonForm
{
    public const string DebtNeedsSupplierMessage = "اختر مورداً لتسجيل المبلغ كدين — الدين لا يُسجَّل بدون مورد.";

    private readonly KryptonButton _btnFull = new() { Text = "دفع كامل المبلغ" };
    private readonly KryptonButton _btnDebt = new() { Text = "تسجيل المبلغ كدين للمورد" };
    private readonly KryptonButton _btnPartial = new() { Text = "دفع جزئي بالمبلغ المدخل" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    public PurchasePaymentMode? SelectedMode { get; private set; }

    public bool CanPayFull => _btnFull.Enabled;
    public bool CanRecordDebt => _btnDebt.Enabled;
    public bool CanPayPartial => _btnPartial.Enabled;

    /// <param name="subtotalMinor">Subtotal from <see cref="PurchaseReceivingRules.ComputeSubtotal(IEnumerable{PurchaseCreateItemRequest})"/>.</param>
    public PurchasePaymentDecisionForm(
        long subtotalMinor,
        long discountMinor,
        long manualPaidMinor,
        string? supplierName,
        string paymentMethodText,
        string currency)
    {
        Text = "تأكيد سداد فاتورة المشتريات";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var net = PurchaseReceivingRules.ComputeTotals(subtotalMinor, discountMinor, 0).NetTotalMinor;
        var hasSupplier = !string.IsNullOrWhiteSpace(supplierName);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 8),
            RightToLeft = RightToLeft.No
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        void AddRow(Control c)
        {
            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(c, 0, body.RowCount - 1);
        }

        AddRow(SummaryLine("إجمالي الفاتورة", Money.Format(subtotalMinor, currency)));
        AddRow(SummaryLine("الخصم", Money.Format(discountMinor, currency)));
        AddRow(SummaryLine("الصافي", Money.Format(net, currency), emphasize: true));
        AddRow(SummaryLine("المورد", hasSupplier ? supplierName! : "بدون مورد"));
        AddRow(SummaryLine("طريقة الدفع", paymentMethodText));
        AddRow(new Panel { Height = 10, Margin = new Padding(0), BackColor = Color.White });

        AppTheme.StyleSuccessButton(_btnFull, 10.5f);
        AppTheme.StylePrimaryButton(_btnDebt, 10.5f);
        AppTheme.StyleSecondaryButton(_btnPartial, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);

        AddRow(ChoiceButton(_btnFull));

        string? debtNote = null;
        if (net <= 0)
        {
            _btnDebt.Enabled = false;
            debtNote = "صافي الفاتورة صفر — لا يوجد مبلغ لتسجيله كدين.";
        }
        else if (!hasSupplier)
        {
            _btnDebt.Enabled = false;
            debtNote = DebtNeedsSupplierMessage;
        }
        AddRow(ChoiceButton(_btnDebt));
        if (debtNote is not null)
            AddRow(NoteLine(debtNote));

        _btnPartial.Text = $"دفع جزئي بالمبلغ المدخل ({Money.Format(manualPaidMinor, currency)})";
        string? partialNote = null;
        if (manualPaidMinor <= 0 || manualPaidMinor >= net)
        {
            _btnPartial.Enabled = false;
            partialNote = net <= 0
                ? "صافي الفاتورة صفر — لا حاجة لدفع جزئي."
                : "أدخل في «المبلغ المدفوع» مبلغاً أكبر من صفر وأقل من الصافي للدفع الجزئي.";
        }
        else if (!hasSupplier)
        {
            _btnPartial.Enabled = false;
            partialNote = "الدفع الجزئي يترك ديناً للمورد — اختر مورداً أولاً.";
        }
        AddRow(ChoiceButton(_btnPartial));
        if (partialNote is not null)
            AddRow(NoteLine(partialNote));

        _btnFull.Click += (_, _) => Choose(PurchasePaymentMode.PayFullAmount);
        _btnDebt.Click += (_, _) => Choose(PurchasePaymentMode.SupplierDebt);
        _btnPartial.Click += (_, _) => Choose(PurchasePaymentMode.ManualAmount);

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 60,
            BackColor = Color.White,
            Padding = new Padding(20, 8, 20, 12),
            RightToLeft = RightToLeft.No
        };
        _btnCancel.DialogResult = DialogResult.Cancel;
        _btnCancel.Size = new Size(120, 40);
        _btnCancel.Location = new Point(footer.Padding.Left, footer.Padding.Top);
        footer.Controls.Add(_btnCancel);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        CancelButton = _btnCancel;

        ClientSize = new Size(520, Math.Max(360, body.GetPreferredSize(new Size(520, 0)).Height + footer.Height + 40));
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _btnFull.Focus();
        };
    }

    private void Choose(PurchasePaymentMode mode)
    {
        SelectedMode = mode;
        DialogResult = DialogResult.OK;
        Close();
    }

    private static Control ChoiceButton(KryptonButton btn)
    {
        btn.Dock = DockStyle.Fill;
        btn.Margin = new Padding(0, 4, 0, 4);
        btn.Height = 44;
        btn.MinimumSize = new Size(0, 44);
        return btn;
    }

    private static Label NoteLine(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontRegular(9.5f),
        ForeColor = AppTheme.Warning,
        AutoSize = false,
        Dock = DockStyle.Fill,
        Height = AppTheme.FontRegular(9.5f).Height * 2 + 6,
        TextAlign = ContentAlignment.TopRight,
        RightToLeft = RightToLeft.No,
        Margin = new Padding(0, 0, 0, 4),
        BackColor = Color.White
    };

    private static Control SummaryLine(string caption, string value, bool emphasize = false)
    {
        var font = emphasize ? AppTheme.FontBold(12f) : AppTheme.FontRegular(10.5f);
        var row = new Panel
        {
            Dock = DockStyle.Fill,
            Height = font.Height + 10,
            Margin = new Padding(0, 1, 0, 1),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var lblCaption = new Label
        {
            Text = "\u200F" + caption + ":",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Right,
            Width = 130,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };
        var lblValue = new Label
        {
            Text = "\u200F" + value,
            Font = font,
            ForeColor = emphasize ? AppTheme.PrimaryDark : AppTheme.TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true,
            RightToLeft = RightToLeft.No
        };
        row.Controls.Add(lblValue);
        row.Controls.Add(lblCaption);
        return row;
    }
}
