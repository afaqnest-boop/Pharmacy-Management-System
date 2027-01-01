using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CashVoucherReverseForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly KryptonComboBox _voucher = new();
    private readonly KryptonTextBox _reason = new();
    private readonly KryptonButton _save = new() { Text = "عكس السند" };
    private readonly KryptonButton _cancel = new() { Text = "إلغاء" };
    private readonly Label _voucherCap = new();
    private readonly Label _reasonCap = new();
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly int _capH;
    private readonly int _inputH;
    private List<CashVoucher> _vouchers = [];

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CashVoucher? ReversedVoucher { get; private set; }

    public CashVoucherReverseForm(AppServices services)
    {
        _services = services;
        Text = "عكس سند";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _capH = Math.Max(36, AppTheme.CaptionHeight(11f));
        _inputH = Math.Max(44, AppTheme.InputHeight(11f));

        StyleCaption(_voucherCap, "السند");
        StyleCaption(_reasonCap, "سبب العكس");
        AppTheme.StyleCombo(_voucher);
        AppTheme.StyleTextBox(_reason, 11f);
        _voucher.DropDownStyle = ComboBoxStyle.DropDownList;
        _reason.RightToLeft = RightToLeft.Yes;
        _reason.CueHint.CueHintText = "سبب العكس";

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(24, 16, 24, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.Controls.Add(_voucherCap);
        _body.Controls.Add(_voucher);
        _body.Controls.Add(_reasonCap);
        _body.Controls.Add(_reason);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(24, 14, 24, 14);
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_save, 10.5f);
        SizeButton(_save, btnH, 140);
        _save.Click += (_, _) => Save();
        _footer.Controls.Add(_save);
        AppTheme.StyleSecondaryButton(_cancel, 10.5f);
        SizeButton(_cancel, btnH, 110);
        _cancel.DialogResult = DialogResult.Cancel;
        _footer.Controls.Add(_cancel);
        _footer.Resize += (_, _) => LayoutFooter(btnH);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _save;
        CancelButton = _cancel;

        ClientSize = new Size(540, 16 + _capH + 6 + _inputH + 14 + _capH + 6 + _inputH + 16 + _footer.Height + 56);

        _vouchers = _services.Cashbox.ListVouchers(80)
            .Where(v => string.IsNullOrWhiteSpace(v.ReversesVoucherId))
            .ToList();
        foreach (var voucher in _vouchers)
            _voucher.Items.Add(voucher.VoucherNumber + " · " + voucher.Description);
        if (_voucher.Items.Count > 0)
            _voucher.SelectedIndex = 0;

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _voucherCap.UseCompatibleTextRendering = false;
            _reasonCap.UseCompatibleTextRendering = false;
            SizeButton(_save, btnH, 140);
            SizeButton(_cancel, btnH, 110);
            LayoutBody();
            LayoutFooter(btnH);
            _reason.Focus();
        };
    }

    public bool HasReversibleVoucher => _vouchers.Count > 0;

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var x = pad.Left;
        var w = Math.Max(200, _body.ClientSize.Width - pad.Horizontal);
        var y = pad.Top;
        _voucherCap.SetBounds(x, y, w, _capH);
        y += _capH + 6;
        _voucher.SetBounds(x, y, w, _inputH);
        y += _inputH + 14;
        _reasonCap.SetBounds(x, y, w, _capH);
        y += _capH + 6;
        _reason.SetBounds(x, y, w, _inputH);
    }

    private void LayoutFooter(int btnH)
    {
        var y = _footer.Padding.Top;
        var right = _footer.ClientSize.Width - _footer.Padding.Right;
        _save.SetBounds(right - _save.Width, y, _save.Width, btnH);
        _cancel.SetBounds(_save.Left - 12 - _cancel.Width, y, _cancel.Width, btnH);
    }

    private static void StyleCaption(Label label, string title)
    {
        label.Text = "\u200F" + title;
        label.Font = AppTheme.FontBold(11f);
        label.ForeColor = AppTheme.TextPrimary;
        label.AutoSize = false;
        label.AutoEllipsis = false;
        label.TextAlign = ContentAlignment.MiddleRight;
        label.UseCompatibleTextRendering = false;
        label.RightToLeft = RightToLeft.No;
        label.BackColor = Color.White;
        label.Padding = new Padding(4, 2, 4, 4);
    }

    private static void SizeButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var width = Math.Max(minWidth, TextRenderer.MeasureText(btn.Text, font).Width + 36);
        btn.Size = new Size(width, height);
    }

    private void Save()
    {
        if (_voucher.SelectedIndex < 0 || _voucher.SelectedIndex >= _vouchers.Count)
            return;
        try
        {
            ReversedVoucher = _services.Cashbox.ReverseVoucher(new CashVoucherReverseRequest
            {
                VoucherId = _vouchers[_voucher.SelectedIndex].Id,
                Reason = _reason.Text,
                ActingUserId = _services.RequireUserId(),
                ClientRequestId = Guid.NewGuid().ToString("D")
            });
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر العكس", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
