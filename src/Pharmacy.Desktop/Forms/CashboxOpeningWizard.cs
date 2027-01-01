using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CashboxOpeningWizard : KryptonForm
{
    private readonly AppServices _services;
    private readonly KryptonNumericUpDown _counted = new();
    private readonly Label _countedCap = new();
    private readonly Panel _list = new();
    private readonly KryptonButton _btnPreview = new() { Text = "عرض الأرصدة" };
    private readonly KryptonButton _btnConfirm = new() { Text = "اعتماد الافتتاح" };
    private readonly KryptonButton _cancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly int _capH;
    private readonly int _inputH;
    private OpeningPreview? _last;
    private string _previewText = "\u200Fاعرض الأرصدة قبل الاعتماد. لا يُختلق رصيد نقدي تاريخي.";
    private bool _renderingPreview;

    public CashboxOpeningWizard(AppServices services)
    {
        _services = services;
        Text = "تهيئة الصندوق";
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _capH = Math.Max(36, AppTheme.CaptionHeight(11f));
        _inputH = Math.Max(44, AppTheme.InputHeight(11f));

        StyleCaption(_countedCap, "النقد المعدود الآن");
        _counted.DecimalPlaces = 2;
        _counted.Maximum = 100000000;
        AppTheme.StyleNumeric(_counted, 11f);

        _list.AutoScroll = true;
        _list.BackColor = Color.White;
        _list.RightToLeft = RightToLeft.No;
        _list.Resize += (_, _) => RenderPreview();

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(24, 16, 24, 8);
        _body.RightToLeft = RightToLeft.No;
        _body.Controls.Add(_countedCap);
        _body.Controls.Add(_counted);
        _body.Controls.Add(_list);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(24, 14, 24, 14);
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_btnConfirm, 10.5f);
        AppTheme.StyleSecondaryButton(_btnPreview, 10.5f);
        SizeButton(_btnConfirm, btnH, 160);
        SizeButton(_btnPreview, btnH, 150);
        _btnPreview.Click += (_, _) => ShowPreview();
        _btnConfirm.Click += (_, _) => Confirm();
        _btnConfirm.Enabled = false;
        _footer.Controls.Add(_btnPreview);
        _footer.Controls.Add(_btnConfirm);
        AppTheme.StyleSecondaryButton(_cancel, 10.5f);
        SizeButton(_cancel, btnH, 110);
        _cancel.DialogResult = DialogResult.Cancel;
        _footer.Controls.Add(_cancel);
        // Enter only shows the balances; approving the opening cannot be undone.
        AcceptButton = _btnPreview;
        CancelButton = _cancel;
        _footer.Resize += (_, _) => LayoutFooter(btnH);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        StackHost(host);

        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        ClientSize = new Size(760, Math.Min(980, Math.Max(720, work.Height - 80)));
        MinimumSize = new Size(680, 640);

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _countedCap.UseCompatibleTextRendering = false;
            StackHost(AppTheme.ClientHost(this));
            SizeButton(_btnConfirm, btnH, 160);
            SizeButton(_btnPreview, btnH, 150);
            SizeButton(_cancel, btnH, 110);
            LayoutBody();
            LayoutFooter(btnH);
            _counted.Focus();
        };
    }

    private void StackHost(Control host)
    {
        // Dock lays out from the back of the z-order. Title first, footer second, body fills what remains.
        var title = host.Controls.Cast<Control>().FirstOrDefault(c => Equals(c.Tag, "AppTheme.ClientTitle"));
        _footer.SendToBack();
        title?.SendToBack();
        _body.BringToFront();
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var x = pad.Left;
        var w = Math.Max(200, _body.ClientSize.Width - pad.Horizontal);
        var y = pad.Top;
        _countedCap.SetBounds(x, y, w, _capH);
        y += _capH + 6;
        _counted.SetBounds(x, y, w, _inputH);
        y += _inputH + 12;
        var listH = Math.Max(160, _body.ClientSize.Height - y - pad.Bottom);
        _list.SetBounds(x, y, w, listH);
        RenderPreview();
    }

    private void RenderPreview()
    {
        if (_renderingPreview || _list.ClientSize.Width < 40)
            return;

        _renderingPreview = true;
        _list.SuspendLayout();
        _list.Controls.Clear();
        var width = Math.Max(80, _list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        var font = AppTheme.FontRegular(11f);
        var y = 4;
        foreach (var raw in _previewText.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                y += 12;
                continue;
            }

            var measured = TextRenderer.MeasureText(
                line,
                font,
                new Size(Math.Max(40, width - 12), int.MaxValue),
                TextFormatFlags.Right | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            var height = Math.Max(font.Height + 14, measured.Height + 8);
            var label = new Label
            {
                Text = PopupStyle.Rtl(line),
                Font = font,
                ForeColor = AppTheme.TextPrimary,
                AutoSize = false,
                AutoEllipsis = false,
                TextAlign = ContentAlignment.MiddleRight,
                UseCompatibleTextRendering = false,
                RightToLeft = RightToLeft.No,
                BackColor = Color.White,
                Bounds = new Rectangle(0, y, width, height)
            };
            _list.Controls.Add(label);
            y += height;
        }

        _list.AutoScrollMinSize = new Size(0, y + 8);
        _list.ResumeLayout();
        _renderingPreview = false;
    }

    private void LayoutFooter(int btnH)
    {
        const int gap = 12;
        var y = _footer.Padding.Top;
        var right = _footer.ClientSize.Width - _footer.Padding.Right;
        _btnConfirm.SetBounds(right - _btnConfirm.Width, y, _btnConfirm.Width, btnH);
        _btnPreview.SetBounds(_btnConfirm.Left - gap - _btnPreview.Width, y, _btnPreview.Width, btnH);
        _cancel.SetBounds(_footer.Padding.Left, y, _cancel.Width, btnH);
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

    private void ShowPreview()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _last = _services.Cashbox.PreviewOpening(Money.FromDecimal(_counted.Value));
        _previewText =
            "\u200Fتاريخ القطع: " + UtcClock.FormatLocalDateTime(_last.CutoverUtc) + "\n" +
            "النقد المعدود الآن: " + Money.Format(_last.CountedCashMinor, cur) + "\n" +
            "حركة الصندوق منذ القطع: " + Money.Format(_last.LedgerCashSinceCutoverMinor, cur) + "\n" +
            "رصيد الصندوق الافتتاحي المحتسب: " + Money.Format(_last.OpeningCashMinor, cur) + "\n" +
            "المخزون التشغيلي: " + Money.Format(_last.InventoryMinor, cur) + "\n" +
            "المخزون الدفتري منذ القطع: " + Money.Format(_last.LedgerInventoryMinor, cur) + "\n" +
            "المخزون الافتتاحي المحتسب: " + Money.Format(_last.OpeningInventoryMinor, cur) + "\n" +
            "ذمم العملاء المشتقة: " + Money.Format(_last.ReceivablesDerivedMinor, cur) + "\n" +
            "ذمم العملاء المخزّنة: " + Money.Format(_last.ReceivablesCachedMinor, cur) + "\n" +
            "ذمم العملاء الافتتاحية المحتسبة: " + Money.Format(_last.OpeningReceivablesMinor, cur) + "\n" +
            "ذمم الموردين المشتقة: " + Money.Format(_last.PayablesDerivedMinor, cur) + "\n" +
            "ذمم الموردين المخزّنة: " + Money.Format(_last.PayablesCachedMinor, cur) + "\n" +
            "ذمم الموردين الافتتاحية المحتسبة: " + Money.Format(_last.OpeningPayablesMinor, cur) + "\n" +
            "موازنة حقوق الملكية: " + Money.Format(_last.EquityPlugMinor, cur) + "\n\n" +
            string.Join("\n", _last.Discrepancies);
        _btnConfirm.Enabled = !_last.AlreadyOpened && _last.OpeningCashMinor >= 0;
        LayoutBody();
        FitWindowToList();
    }

    private void FitWindowToList()
    {
        var extra = _list.AutoScrollMinSize.Height - _list.ClientSize.Height;
        if (extra <= 4)
            return;

        var work = Screen.FromControl(this).WorkingArea;
        var maxClient = Math.Max(ClientSize.Height, work.Height - 24);
        var target = Math.Min(ClientSize.Height + extra + 12, maxClient);
        if (target > ClientSize.Height)
            ClientSize = new Size(Math.Max(ClientSize.Width, 760), target);
        LayoutBody();
    }

    private void Confirm()
    {
        if (_last is null)
        {
            ShowPreview();
            return;
        }

        try
        {
            _services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
            {
                CountedCashMinor = Money.FromDecimal(_counted.Value),
                ActingUserId = _services.RequireUserId(),
                ClientRequestId = Guid.NewGuid().ToString("D")
            });
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الافتتاح", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
