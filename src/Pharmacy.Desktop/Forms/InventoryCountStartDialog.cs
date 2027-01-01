using Krypton.Toolkit;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// حوار بدء جرد بتخطيط مطلق + AutoScroll — بدون ضغط Dock على الحقول.
/// </summary>
public sealed class InventoryCountStartDialog : KryptonForm
{
    private readonly Panel _body;
    private readonly Panel _footer;
    private readonly Label _title;
    private readonly Label _nameCap;
    private readonly Label _notesCap;
    private readonly KryptonTextBox _name;
    private readonly KryptonTextBox _notes;
    private readonly KryptonButton _ok;
    private readonly KryptonButton _cancel;

    private readonly int _titleH;
    private readonly int _capH;
    private readonly int _inputH;

    public string SessionName => _name.Text.Trim();
    public string SessionNotes => _notes.Text.Trim();

    public InventoryCountStartDialog()
    {
        Text = "بدء جرد جديد";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        // سمك أوضح: Cairo SemiBold (FontBold) لكل نصوص الحوار.
        var titleFont = AppTheme.FontHeading(14f);
        var capFont = AppTheme.FontBold(12.5f);
        _titleH = TextRenderer.MeasureText("بدء جرد جديد", titleFont).Height + 26;
        _capH = Math.Max(36, AppTheme.CaptionHeight(12.5f));
        _inputH = Math.Max(54, AppTheme.InputHeight(12f));

        _title = new Label
        {
            Text = "\u200Fبدء جرد جديد",
            Font = titleFont,
            ForeColor = AppTheme.TextPrimary,
            AutoSize = false,
            AutoEllipsis = false,
            TextAlign = ContentAlignment.MiddleRight,
            UseCompatibleTextRendering = false,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };
        _nameCap = MakeCaption("اسم الجلسة", capFont);
        _notesCap = MakeCaption("ملاحظة اختيارية", capFont);

        _name = CreateField($"جرد {DateTime.Today:dd-MM-yyyy}");
        _notes = CreateField("");

        _ok = new KryptonButton { Text = "بدء", AutoSize = false };
        AppTheme.StylePrimaryButton(_ok, 12.5f);
        SizeBtn(_ok, 140, 54);
        _ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_name.Text))
            {
                AppTheme.ShowRtlMessage(this, "أدخل اسم الجلسة.", "تنبيه",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                _name.Focus();
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        };

        _cancel = new KryptonButton { Text = "إلغاء", AutoSize = false };
        AppTheme.StyleSecondaryButton(_cancel, 12.5f);
        SizeBtn(_cancel, 130, 54);
        _cancel.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        _footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 100,
            BackColor = Color.White,
            Padding = new Padding(28, 20, 28, 24),
            RightToLeft = RightToLeft.No
        };
        _footer.Controls.Add(_ok);
        _footer.Controls.Add(_cancel);
        AcceptButton = _ok;
        CancelButton = _cancel;
        _footer.Resize += (_, _) => LayoutFooter();
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        _body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            AutoScroll = true,
            Padding = new Padding(28, 12, 28, 16),
            RightToLeft = RightToLeft.No
        };
        _body.Controls.Add(_title);
        _body.Controls.Add(_nameCap);
        _body.Controls.Add(_name);
        _body.Controls.Add(_notesCap);
        _body.Controls.Add(_notes);
        _body.Resize += (_, _) => LayoutBody();
        _body.Paint += (_, e) =>
        {
            // خط تحت العنوان فقط
            var y = _body.Padding.Top + _titleH - 1;
            if (y > 0)
            {
                using var pen = new Pen(AppTheme.BorderColor);
                e.Graphics.DrawLine(pen, 0, y, _body.Width, y);
            }
        };

        var host = AppTheme.ClientHost(this);
        // أزل شريط العنوان التلقائي إن وُجد — نرسم العنوان داخل الجسم لتجنّب فوضى Dock.
        RemoveAutoClientTitle(host);
        host.Controls.Add(_footer);
        host.Controls.Add(_body);

        // ارتفاع يكفي: عنوان + حقلين كاملين + تسميات + فراغات + تذييل
        var needed =
            8 + _titleH + 12 +
            _capH + 6 + _inputH + 18 +
            _capH + 6 + _inputH + 20 +
            _footer.Height + 48;
        ClientSize = new Size(520, Math.Max(480, needed));

        Shown += (_, _) =>
        {
            RemoveAutoClientTitle(AppTheme.ClientHost(this));
            LayoutBody();
            LayoutFooter();
            _name.SelectAll();
            _name.Focus();
        };
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var x = pad.Left;
        var w = Math.Max(120, _body.ClientSize.Width - pad.Horizontal);
        var y = pad.Top;

        _title.SetBounds(x, y, w, _titleH);
        y += _titleH + 12;

        _nameCap.SetBounds(x, y, w, _capH);
        y += _capH + 6;
        _name.SetBounds(x, y, w, _inputH);
        y += _inputH + 18;

        _notesCap.SetBounds(x, y, w, _capH);
        y += _capH + 6;
        _notes.SetBounds(x, y, w, _inputH);
    }

    private void LayoutFooter()
    {
        const int gap = 32;
        var pad = _footer.Padding;
        var y = pad.Top;
        var right = _footer.ClientSize.Width - pad.Right;
        _ok.SetBounds(right - _ok.Width, y, _ok.Width, _ok.Height);
        _cancel.SetBounds(_ok.Left - gap - _cancel.Width, y, _cancel.Width, _cancel.Height);
    }

    private static void RemoveAutoClientTitle(Control host)
    {
        foreach (Control c in host.Controls.Cast<Control>().ToArray())
        {
            if (c is Panel p && Equals(p.Tag, "AppTheme.ClientTitle"))
                host.Controls.Remove(p);
        }
    }

    private static KryptonTextBox CreateField(string text)
    {
        var box = new KryptonTextBox
        {
            Text = text,
            RightToLeft = RightToLeft.Yes
        };
        AppTheme.StyleTextBox(box, 12f);
        var thick = AppTheme.FontBold(12.5f);
        box.StateCommon.Content.Font = thick;
        box.StateNormal.Content.Font = thick;
        box.StateActive.Content.Font = thick;
        // حشو كبير حتى لا يلامس النص الحدّ يميناً/يساراً.
        box.StateCommon.Content.Padding = new Padding(18, 12, 18, 12);
        box.StateNormal.Content.Padding = new Padding(18, 12, 18, 12);
        box.StateActive.Content.Padding = new Padding(18, 12, 18, 12);
        return box;
    }

    private static Label MakeCaption(string text, Font font) => new()
    {
        Text = "\u200F" + text,
        Font = font,
        ForeColor = AppTheme.TextPrimary,
        AutoSize = false,
        AutoEllipsis = false,
        TextAlign = ContentAlignment.MiddleRight,
        UseCompatibleTextRendering = false,
        RightToLeft = RightToLeft.No,
        BackColor = Color.White,
        Padding = new Padding(0, 2, 0, 6)
    };

    private static void SizeBtn(KryptonButton btn, int minWidth, int height)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(11.5f);
        var pad = new Padding(24, 12, 24, 12);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content,
                     btn.OverrideDefault.Content,
                     btn.OverrideFocus.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }

        var width = Math.Max(minWidth, TextRenderer.MeasureText(btn.Text, font).Width + pad.Horizontal + 20);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
    }
}
