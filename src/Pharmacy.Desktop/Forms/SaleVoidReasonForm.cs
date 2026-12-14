using Krypton.Toolkit;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SaleVoidReasonForm : KryptonForm
{
    private readonly KryptonTextBox _txt;
    private readonly KryptonButton _btnOk = new() { Text = "تأكيد" };
    private readonly KryptonButton _btnCancel = new() { Text = "رجوع" };

    public string Reason => _txt.Text.Trim();

    public SaleVoidReasonForm()
    {
        Text = "سبب إلغاء الفاتورة";
        Size = new Size(520, 280);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _txt = new KryptonTextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill
        };
        AppTheme.StyleTextBox(_txt, 10.5f);
        _txt.CueHint.CueHintText = "اكتب سبب الإلغاء…";
        _txt.RightToLeft = RightToLeft.Yes;

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        AppTheme.StyleSuccessButton(_btnOk, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);
        _btnCancel.DialogResult = DialogResult.Cancel;
        _btnOk.Click += (_, _) => AcceptReason();
        footer.Controls.Add(_btnOk);
        footer.Controls.Add(_btnCancel);
        footer.Resize += (_, _) => LayoutFooter(footer);

        var host = AppTheme.ClientHost(this);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 8), BackColor = Color.White };
        body.Controls.Add(_txt);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        CancelButton = _btnCancel;
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            LayoutFooter(footer);
            _txt.Focus();
        };
    }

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

    private void LayoutFooter(Panel footer)
    {
        const int h = 40;
        Fit(footer, _btnOk, h, 120);
        Fit(footer, _btnCancel, h, 110);
        _btnOk.Top = footer.Padding.Top;
        _btnCancel.Top = footer.Padding.Top;
        _btnOk.Left = footer.ClientSize.Width - footer.Padding.Right - _btnOk.Width;
        _btnCancel.Left = _btnOk.Left - 8 - _btnCancel.Width;
    }

    private static void Fit(Control parent, KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var width = Math.Max(minWidth, textW + 36);
        btn.Size = new Size(width, height);
        _ = parent;
    }
}
