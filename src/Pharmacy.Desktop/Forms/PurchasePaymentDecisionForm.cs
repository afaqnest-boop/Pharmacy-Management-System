using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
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

    private readonly KryptonCheckBox _chkDue = new() { Text = "\u200F\u00A0\u00A0تحديد موعد سداد الباقي (اختياري)", AutoSize = false };
    private readonly WesternDateField _dtDue = new() { Visible = false };

    private readonly KryptonCheckBox _chkCredit = new() { AutoSize = false };
    private readonly KryptonNumericUpDown _numCredit = Services.ExchangeUi.AmountBox();
    private readonly Label _lblDebtNote = NoteLine("");
    private readonly Label _lblPartialNote = NoteLine("");
    private Control? _remainingRow;
    private readonly long _netMinor;
    private readonly long _manualPaidMinor;
    private readonly long _availableCreditMinor;
    private readonly bool _hasSupplier;
    private readonly string _currency;
    private Action _fit = () => { };

    public PurchasePaymentMode? SelectedMode { get; private set; }

    /// <summary>Part of the invoice the user chose to take from the supplier credit.</summary>
    public long CreditMinor => _chkCredit.Checked ? Money.FromDecimal(_numCredit.Value) : 0;

    public bool OffersCredit => _availableCreditMinor > 0;

    public string FullButtonText => PopupStyle.Plain(_btnFull.Text);

    public void SetCreditForTests(decimal amount)
    {
        _chkCredit.Checked = true;
        _numCredit.Value = amount;
    }

    /// <summary>Day chosen for paying the rest, or null.</summary>
    public DateTime? DueDate => _chkDue is { Enabled: true, Checked: true } ? _dtDue.Value : null;

    public void SetDueDateForTests(DateTime date)
    {
        _chkDue.Checked = true;
        _dtDue.Value = date;
    }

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
        string currency,
        DateTime? dueDate = null,
        long availableCreditMinor = 0,
        long suggestedCreditMinor = 0)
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
        _netMinor = net;
        _manualPaidMinor = manualPaidMinor;
        _hasSupplier = hasSupplier;
        _currency = currency;
        _availableCreditMinor = hasSupplier && net > 0 ? Math.Max(0, availableCreditMinor) : 0;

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

        AddRow(SummaryLine("إجمالي الفاتورة", Money.FormatPlain(subtotalMinor, currency)));
        AddRow(SummaryLine("الخصم", Money.FormatPlain(discountMinor, currency)));
        AddRow(SummaryLine("الصافي", Money.FormatPlain(net, currency), emphasize: true));
        AddRow(SummaryLine("المورد", hasSupplier ? supplierName! : "بدون مورد"));
        AddRow(SummaryLine("طريقة الدفع", paymentMethodText));
        if (OffersCredit)
        {
            AddRow(CreditRow(suggestedCreditMinor));
            _remainingRow = SummaryLine("الباقي للدفع", "", emphasize: true);
            AddRow(_remainingRow);
        }
        AddRow(new Panel { Height = 10, Margin = new Padding(0), BackColor = Color.White });

        AppTheme.StyleSuccessButton(_btnFull, 10.5f);
        AppTheme.StylePrimaryButton(_btnDebt, 10.5f);
        AppTheme.StyleSecondaryButton(_btnPartial, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);

        AddRow(ChoiceButton(_btnFull));
        AddRow(DueDateRow(dueDate, enabled: net > 0 && hasSupplier));

        AddRow(ChoiceButton(_btnDebt));
        AddRow(_lblDebtNote);
        AddRow(ChoiceButton(_btnPartial));
        AddRow(_lblPartialNote);
        RefreshChoices();
        // Takes the spare height, which the last button would otherwise stretch into.
        AddRow(new Panel { Height = 1, Margin = Padding.Empty, BackColor = Color.White });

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

        int Wanted() => Math.Max(360, body.GetPreferredSize(new Size(520, 0)).Height + footer.Height + 110);
        ClientSize = new Size(520, Wanted());
        // A note may appear when the credit changes what is left to pay.
        _fit = () =>
        {
            if (Wanted() is var height && height > ClientSize.Height)
                ClientSize = new Size(ClientSize.Width, height);
        };
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _btnFull.Focus();
        };
    }

    /// <summary>The choices are about what is left after the supplier credit.</summary>
    private void RefreshChoices()
    {
        var credit = CreditMinor;
        var left = _netMinor - credit;
        if (_remainingRow is not null)
            _remainingRow.Controls[0].Text = PopupStyle.Rtl(Money.FormatPlain(left, _currency));

        _btnFull.Text = PopupStyle.Rtl(credit == 0 ? "دفع كامل المبلغ"
            : left == 0 ? "تأكيد السداد من رصيدي"
            : $"دفع الباقي ({Money.FormatPlain(left, _currency)})");
        _btnDebt.Text = credit == 0 ? "تسجيل المبلغ كدين للمورد" : "تسجيل الباقي كدين للمورد";
        _btnPartial.Text = PopupStyle.Rtl($"دفع جزئي بالمبلغ المدخل ({Money.FormatPlain(_manualPaidMinor, _currency)})");

        // Nothing is left to owe or to pay in part.
        var paidByCredit = credit > 0 && left == 0;
        _btnDebt.Visible = _btnPartial.Visible = _chkDue.Visible = !paidByCredit;
        _dtDue.Visible = _chkDue.Checked && !paidByCredit;
        _btnDebt.Enabled = left > 0 && _hasSupplier;
        Note(_lblDebtNote, _netMinor <= 0 ? "صافي الفاتورة صفر — لا يوجد مبلغ لتسجيله كدين."
            : !_hasSupplier ? DebtNeedsSupplierMessage : null);

        var partial = _manualPaidMinor > 0 && _manualPaidMinor < left;
        _btnPartial.Enabled = partial && _hasSupplier;
        Note(_lblPartialNote, paidByCredit ? null
            : _netMinor <= 0 ? "صافي الفاتورة صفر — لا حاجة لدفع جزئي."
            : !partial ? $"أدخل في «المبلغ المدفوع» مبلغاً أكبر من صفر وأقل من {(credit > 0 ? "الباقي" : "الصافي")} للدفع الجزئي."
            : !_hasSupplier ? "الدفع الجزئي يترك ديناً للمورد — اختر مورداً أولاً." : null);
        _chkDue.Enabled = left > 0 && _hasSupplier;
        _dtDue.Enabled = _chkDue.Enabled;
        _fit();

        static void Note(Label label, string? text)
        {
            label.Text = text is null ? "" : "\u200F" + text;
            label.Visible = text is not null;
        }
    }

    /// <summary>Never taken by itself: the box is empty unless the corrected invoice had used the credit.</summary>
    private Panel CreditRow(long suggestedMinor)
    {
        var most = Math.Min(_netMinor, _availableCreditMinor);
        _numCredit.Minimum = 0.01m;
        _numCredit.Maximum = Money.ToDecimal(most);
        _numCredit.Value = Money.ToDecimal(suggestedMinor > 0 ? Math.Min(suggestedMinor, most) : most);
        _numCredit.Visible = false;
        _numCredit.ValueChanged += (_, _) => RefreshChoices();
        AppTheme.StyleCheck(_chkCredit, 10.5f);
        _chkCredit.Text = $"\u200F\u00A0\u00A0خصم من رصيدي عند المورد (المتاح {Money.FormatPlain(_availableCreditMinor, _currency)})\u200F";
        _chkCredit.RightToLeft = RightToLeft.No;
        _chkCredit.CheckPosition = VisualOrientation.Right;
        _chkCredit.CheckedChanged += (_, _) =>
        {
            _numCredit.Visible = _chkCredit.Checked;
            RefreshChoices();
        };
        var height = AppTheme.InputHeight();
        var row = new Panel
        {
            Dock = DockStyle.Fill,
            Height = height,
            MinimumSize = new Size(0, height),
            Margin = new Padding(0, 8, 0, 4),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _chkCredit.Dock = DockStyle.Fill;
        _numCredit.Dock = DockStyle.Left;
        _numCredit.Width = 130;
        row.Controls.Add(_chkCredit);
        row.Controls.Add(_numCredit);
        _chkCredit.Checked = suggestedMinor > 0;
        return row;
    }

    private void Choose(PurchasePaymentMode mode)
    {
        SelectedMode = mode;
        DialogResult = DialogResult.OK;
        Close();
    }

    private Panel DueDateRow(DateTime? dueDate, bool enabled)
    {
        // A corrected invoice may keep a day that has already passed.
        _dtDue.MinDate = dueDate < DateTime.Today ? dueDate.Value : DateTime.Today;
        _dtDue.Value = dueDate ?? DateTime.Today.AddDays(30);
        AppTheme.StyleCheck(_chkDue, 10.5f);
        _chkDue.RightToLeft = RightToLeft.No;
        _chkDue.CheckPosition = VisualOrientation.Right;
        _chkDue.CheckedChanged += (_, _) => _dtDue.Visible = _chkDue.Checked;
        _chkDue.Enabled = enabled;
        _chkDue.Checked = enabled && dueDate is not null;

        var row = new Panel
        {
            Dock = DockStyle.Fill,
            Height = _dtDue.Height,
            MinimumSize = new Size(0, _dtDue.Height),
            Margin = new Padding(0, 8, 0, 4),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _chkDue.Dock = DockStyle.Fill;
        _dtDue.Dock = DockStyle.Left;
        _dtDue.Width += 24;
        row.Controls.Add(_chkDue);
        row.Controls.Add(_dtDue);
        new ToolTip().SetToolTip(_chkDue, "\u200Fيصل إشعار قبل الموعد بيوم وفي يوم السداد.");
        return row;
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
            Text = PopupStyle.Rtl(caption + ":"),
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Right,
            Width = 130,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };
        var lblValue = new Label
        {
            Text = PopupStyle.Rtl(value),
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
