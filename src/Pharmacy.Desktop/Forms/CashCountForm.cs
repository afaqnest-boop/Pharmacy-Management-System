using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CashCountForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly bool _dayClose;
    private readonly KryptonNumericUpDown _counted = new();
    private readonly KryptonNumericUpDown _n1000 = Num();
    private readonly KryptonNumericUpDown _n500 = Num();
    private readonly KryptonNumericUpDown _n200 = Num();
    private readonly KryptonNumericUpDown _n100 = Num();
    private readonly Label _expected = new();
    private readonly Label _denomCap = new();
    private readonly Label _countedCap = new();
    private readonly Label _cap1000 = DenomCaption("1000");
    private readonly Label _cap500 = DenomCaption("500");
    private readonly Label _cap200 = DenomCaption("200");
    private readonly Label _cap100 = DenomCaption("100");
    private readonly KryptonButton _save = new() { Text = "حفظ العد" };
    private readonly KryptonButton _approve = new() { Text = "اعتماد التسوية" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();
    private readonly int _capH;
    private readonly int _inputH;
    private string? _reconciliationId;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CashReconciliationRecord? LastCount { get; private set; }

    public CashCountForm(AppServices services, bool dayClose)
    {
        _services = services;
        _dayClose = dayClose;
        Text = dayClose ? "إقفال اليوم" : "مطابقة النقد";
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

        StyleCaption(_expected, AppTheme.FontBold(11.5f));
        StyleCaption(_denomCap, AppTheme.FontBold(11f));
        StyleCaption(_countedCap, AppTheme.FontBold(11f));
        _denomCap.Text = "\u200Fفئات النقد";
        _countedCap.Text = "\u200Fالمبلغ المعدود";

        _counted.DecimalPlaces = 2;
        _counted.Maximum = 100000000;
        AppTheme.StyleNumeric(_counted, 11f);
        foreach (var input in new[] { _n1000, _n500, _n200, _n100, _counted })
        {
            AppTheme.StyleNumeric(input, 11f);
            input.Height = _inputH;
        }

        void Recalc(object? _, EventArgs __) =>
            _counted.Value = (_n1000.Value * 1000) + (_n500.Value * 500) + (_n200.Value * 200) + (_n100.Value * 100);
        _n1000.ValueChanged += Recalc;
        _n500.ValueChanged += Recalc;
        _n200.ValueChanged += Recalc;
        _n100.ValueChanged += Recalc;

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(24, 16, 24, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.Controls.Add(_expected);
        _body.Controls.Add(_denomCap);
        _body.Controls.Add(_cap1000);
        _body.Controls.Add(_cap500);
        _body.Controls.Add(_cap200);
        _body.Controls.Add(_cap100);
        _body.Controls.Add(_n1000);
        _body.Controls.Add(_n500);
        _body.Controls.Add(_n200);
        _body.Controls.Add(_n100);
        _body.Controls.Add(_countedCap);
        _body.Controls.Add(_counted);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(24, 14, 24, 14);
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_save, 10.5f);
        AppTheme.StyleSecondaryButton(_approve, 10.5f);
        SizeButton(_save, btnH, 140);
        SizeButton(_approve, btnH, 160);
        _save.Click += (_, _) => Save();
        _approve.Click += (_, _) => Approve();
        _approve.Enabled = false;
        _footer.Controls.Add(_approve);
        _footer.Controls.Add(_save);
        _footer.Resize += (_, _) => LayoutFooter(btnH);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);

        var snap = _services.Cashbox.GetSnapshot();
        _expected.Text = "\u200Fالرصيد الدفتري الحالي: " + Money.Format(snap.CurrentBalanceMinor, _services.CurrentSettings.CurrencySymbol);

        var needed = 16 + (_capH * 2) + 16 + _capH + 8 + _capH + 6 + _inputH + 18 + _capH + 6 + _inputH + 16 + _footer.Height + 56;
        ClientSize = new Size(560, Math.Max(460, needed));

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            foreach (var label in new[] { _expected, _denomCap, _countedCap, _cap1000, _cap500, _cap200, _cap100 })
                label.UseCompatibleTextRendering = true;
            SizeButton(_save, btnH, 140);
            SizeButton(_approve, btnH, 160);
            LayoutBody();
            LayoutFooter(btnH);
            _n1000.Focus();
        };
    }

    public void SetCountedForTests(decimal amount) => _counted.Value = amount;
    public void SaveForTests() => Save();

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var x = pad.Left;
        var w = Math.Max(200, _body.ClientSize.Width - pad.Horizontal);
        var y = pad.Top;

        _expected.SetBounds(x, y, w, _capH * 2);
        y += (_capH * 2) + 12;

        _denomCap.SetBounds(x, y, w, _capH);
        y += _capH + 8;

        const int gap = 12;
        var colW = Math.Max(72, (w - (gap * 3)) / 4);
        PlaceDenom(0, _cap1000, _n1000, x, y, w, colW, gap);
        PlaceDenom(1, _cap500, _n500, x, y, w, colW, gap);
        PlaceDenom(2, _cap200, _n200, x, y, w, colW, gap);
        PlaceDenom(3, _cap100, _n100, x, y, w, colW, gap);
        y += _capH + 6 + _inputH + 18;

        _countedCap.SetBounds(x, y, w, _capH);
        y += _capH + 6;
        _counted.SetBounds(x, y, w, _inputH);
    }

    private void PlaceDenom(int indexFromRight, Label caption, KryptonNumericUpDown input, int x, int y, int width, int colW, int gap)
    {
        var left = x + width - colW - (indexFromRight * (colW + gap));
        caption.SetBounds(left, y, colW, _capH);
        input.SetBounds(left, y + _capH + 6, colW, _inputH);
    }

    private void LayoutFooter(int btnH)
    {
        const int gap = 12;
        var y = _footer.Padding.Top;
        var right = _footer.ClientSize.Width - _footer.Padding.Right;
        _save.SetBounds(right - _save.Width, y, _save.Width, btnH);
        _approve.SetBounds(_save.Left - gap - _approve.Width, y, _approve.Width, btnH);
    }

    private static KryptonNumericUpDown Num() => new() { Maximum = 100000 };

    private static Label DenomCaption(string title)
    {
        var label = new Label();
        StyleCaption(label, AppTheme.FontBold(11f));
        label.Text = title;
        label.TextAlign = ContentAlignment.MiddleCenter;
        return label;
    }

    private static void StyleCaption(Label label, Font font)
    {
        label.Font = font;
        label.ForeColor = AppTheme.TextPrimary;
        label.AutoSize = false;
        label.AutoEllipsis = false;
        label.TextAlign = ContentAlignment.MiddleRight;
        label.UseCompatibleTextRendering = true;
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
        try
        {
            var record = _services.Cashbox.RecordCount(new CashCountRequest
            {
                CountedMinor = Money.FromDecimal(_counted.Value),
                DenominationsJson = $"{{\"1000\":{_n1000.Value},\"500\":{_n500.Value},\"200\":{_n200.Value},\"100\":{_n100.Value}}}",
                IsDayClose = _dayClose,
                ActingUserId = _services.RequireUserId(),
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Notes = _dayClose ? "إقفال يوم" : "مطابقة نقد"
            });
            _reconciliationId = record.Id;
            LastCount = record;
            var rcPrefix = string.IsNullOrWhiteSpace(record.ReconciliationNumber)
                ? ""
                : $"سند المطابقة: {record.ReconciliationNumber} · ";
            _expected.Text = "\u200F" + rcPrefix
                + "المتوقع: " + Money.Format(record.ExpectedMinor, _services.CurrentSettings.CurrencySymbol)
                + " · الفرق: " + Money.Format(record.DifferenceMinor, _services.CurrentSettings.CurrencySymbol);
            _approve.Enabled = _services.CurrentUser?.Role == UserRoles.Admin;
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر العد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Approve()
    {
        if (_reconciliationId is null) return;
        try
        {
            _services.Cashbox.Approve(_reconciliationId, _services.RequireUserId());
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الاعتماد", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
