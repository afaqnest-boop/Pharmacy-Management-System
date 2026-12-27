using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Shows every column of one grid row in full, as read-only text that can be selected and copied.</summary>
public sealed class GridRowDetailDialog : KryptonForm
{
    private const int ButtonHeight = 46;
    private readonly TextBox _text;
    private readonly KryptonButton _btnCopy = new() { Text = "نسخ الكل" };

    public GridRowDetailDialog(IReadOnlyList<GridField> fields)
    {
        Text = "تفاصيل الصف";
        Size = new Size(620, 560);
        MinimumSize = new Size(420, 320);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;

        _text = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = Color.White,
            ForeColor = AppTheme.TextPrimary,
            Font = AppTheme.FontRegular(11.5f),
            RightToLeft = RightToLeft.Yes,
            Text = GridCopyHelper.FormatRow(fields)
        };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(20, 16, 20, 12) };
        body.Controls.Add(_text);

        var btnClose = new KryptonButton { Text = "إغلاق" };
        btnClose.Click += (_, _) => Close();
        _btnCopy.Click += (_, _) =>
        {
            if (GridCopyHelper.Copy(this, _text.Text))
                _btnCopy.Text = "تم النسخ";
        };
        AppTheme.StyleSecondaryButton(btnClose, 10f);
        AppTheme.StylePrimaryButton(_btnCopy, 10f);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = ButtonHeight + 28,
            Padding = new Padding(16, 14, 16, 14),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        foreach (var btn in new[] { btnClose, _btnCopy })
        {
            btn.MinimumSize = btn.Size = new Size(140, ButtonHeight);
            btn.Margin = new Padding(0, 0, 10, 0);
            footer.Controls.Add(btn);
        }

        var shell = AppTheme.ClientHost(this);
        shell.Controls.Add(body);
        shell.Controls.Add(footer);
        CancelButton = btnClose;
        // Focus the text without the automatic select-all.
        Shown += (_, _) =>
        {
            _text.Focus();
            _text.Select(0, 0);
        };
    }

    public TextBox TextForTests => _text;
    public void CopyAllForTests() => _btnCopy.PerformClick();
}
