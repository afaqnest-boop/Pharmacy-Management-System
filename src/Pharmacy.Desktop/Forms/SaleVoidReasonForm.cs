using Krypton.Toolkit;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SaleVoidReasonForm : KryptonForm
{
    private const int ButtonHeight = 46;
    private const int ReasonHeight = 104;
    private readonly KryptonTextBox _txt = new();
    private readonly Label _lblInvoice = new();
    private readonly Label _lblReason = new();
    private readonly KryptonButton _btnOk = new() { Text = "تأكيد" };
    private readonly KryptonButton _btnCancel = new() { Text = "رجوع" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();

    private readonly Label _lblMoney = new();
    private readonly KryptonComboBox _cmbMoney = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly bool _asksMoney;

    public string Reason => _txt.Text.Trim();

    /// <summary>Chosen line of the money question; the first one when it was not asked.</summary>
    public int MoneyChoice => Math.Max(0, _cmbMoney.SelectedIndex);

    /// <param name="moneyQuestion">Optional question about the paid amount, with its answers.</param>
    public SaleVoidReasonForm(string? invoiceNumber = null, string? moneyQuestion = null, params string[] moneyChoices)
    {
        _asksMoney = moneyQuestion is not null;
        Text = "سبب إلغاء الفاتورة";
        Size = new Size(540, 350);
        MinimumSize = new Size(520, 340);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 20, 28, 12);
        _body.RightToLeft = RightToLeft.No;

        _lblInvoice.Text = string.IsNullOrWhiteSpace(invoiceNumber)
            ? "\u200Fسيتم إلغاء الفاتورة وإرجاع الكميات إلى المخزون."
            : $"\u200Fالفاتورة: {invoiceNumber}";
        _lblInvoice.Font = AppTheme.FontRegular(10f);
        _lblInvoice.ForeColor = AppTheme.TextMuted;
        StyleCaption(_lblInvoice);

        _lblReason.Text = "\u200Fسبب الإلغاء *";
        _lblReason.Font = AppTheme.FontBold(10f);
        _lblReason.ForeColor = AppTheme.TextPrimary;
        StyleCaption(_lblReason);

        AppTheme.StyleTextBox(_txt, 10.5f);
        _txt.Multiline = true;
        _txt.WordWrap = true;
        _txt.ScrollBars = ScrollBars.None;
        _txt.RightToLeft = RightToLeft.Yes;
        _txt.CueHint.CueHintText = "اكتب سبب الإلغاء";
        _txt.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txt.CueHint.Color1 = AppTheme.TextMuted;
        _txt.CueHint.Padding = new Padding(6, 0, 6, 0);
        AppTheme.ProtectInputBorders(_txt);

        _body.Controls.Add(_lblInvoice);
        _body.Controls.Add(_lblReason);
        _body.Controls.Add(_txt);
        if (_asksMoney)
        {
            Height += MoneyHeight;
            _lblMoney.Text = "\u200F" + moneyQuestion;
            _lblMoney.Font = AppTheme.FontBold(10f);
            _lblMoney.ForeColor = AppTheme.TextPrimary;
            StyleCaption(_lblMoney);
            _cmbMoney.Items.AddRange(moneyChoices);
            _cmbMoney.SelectedIndex = 0;
            AppTheme.StyleCombo(_cmbMoney);
            _cmbMoney.RightToLeft = RightToLeft.Yes;
            _body.Controls.Add(_lblMoney);
            _body.Controls.Add(_cmbMoney);
        }
        _body.Resize += (_, _) => LayoutBody();

        _footer.Dock = DockStyle.Bottom;
        _footer.Height = ButtonHeight + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_btnOk, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnOk, ButtonHeight, 128);
        PolishDialogButton(_btnCancel, ButtonHeight, 128);
        _btnCancel.DialogResult = DialogResult.Cancel;
        _btnOk.Click += (_, _) => AcceptReason();
        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnOk);
        _footer.Resize += (_, _) => LayoutFooter();

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        CancelButton = _btnCancel;
        // The invoice is cancelled only after the question that follows.
        AcceptButton = _btnOk;
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this);
            StyleCaption(_lblInvoice);
            StyleCaption(_lblReason);
            StyleCaption(_lblMoney);
            PolishDialogButton(_btnOk, ButtonHeight, 128);
            PolishDialogButton(_btnCancel, ButtonHeight, 128);
            LayoutBody();
            LayoutFooter();
            _txt.Focus();
        };
    }

    private static int MoneyHeight => 28 + 8 + AppTheme.InputHeight() + 12;

    private void AcceptReason()
    {
        if (string.IsNullOrWhiteSpace(_txt.Text))
        {
            AppTheme.ShowRtlMessage(this, SaleVoidRules.ReasonRequiredMessage, "سبب الإلغاء",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    // Re-applied on Shown because AppTheme.PolishText resets labels to left-to-right, which misplaces ":" and "*".
    private static void StyleCaption(Label label)
    {
        label.AutoSize = false;
        label.AutoEllipsis = false;
        label.RightToLeft = RightToLeft.Yes;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.Padding = new Padding(8, 0, 8, 0);
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var w = Math.Max(40, _body.ClientSize.Width - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        _lblInvoice.SetBounds(x, y, w, 28);
        y += 28 + 12;
        if (_asksMoney)
        {
            _lblMoney.SetBounds(x, y, w, 28);
            _cmbMoney.SetBounds(x, y + 28 + 8, w, AppTheme.InputHeight());
            y += MoneyHeight;
        }
        _lblReason.SetBounds(x, y, w, 28);
        y += 28 + 8;
        _txt.SetBounds(x, y, w, ReasonHeight);
    }

    private void LayoutFooter()
    {
        var pad = _footer.Padding;
        var y = pad.Top;
        _btnOk.Location = new Point(_footer.ClientSize.Width - pad.Right - _btnOk.Width, y);
        _btnCancel.Location = new Point(pad.Left, y);
    }

    private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(
            btn.Text,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;

        var pad = new Padding(20, 8, 20, 8);
        btn.StateCommon.Content.Padding = pad;
        btn.StateNormal.Content.Padding = pad;
        btn.StateTracking.Content.Padding = pad;
        btn.StatePressed.Content.Padding = pad;
        btn.StateCommon.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        btn.StateCommon.Content.ShortText.TextH = PaletteRelativeAlign.Center;

        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
    }
}
