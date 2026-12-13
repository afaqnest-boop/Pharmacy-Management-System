using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Repositories;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class UserPasswordForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly User _user;
    private readonly KryptonTextBox _txtPassword = new();
    private readonly Label _lblUser = new();
    private readonly Label _lblPassword = new();
    private readonly KryptonButton _btnOk = new() { Text = "حفظ" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();

    public UserPasswordForm(AppServices services, User user)
    {
        _services = services;
        _user = user;

        Text = "تغيير كلمة المرور";
        Size = new Size(520, 340);
        MinimumSize = new Size(500, 320);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 20, 28, 12);
        // Keep body LTR so label TextAlign.MiddleRight = physical right (Arabic).
        _body.RightToLeft = RightToLeft.No;

        // \u200F (RLM) keeps mixed Arabic + punctuation in correct reading order.
        _lblUser.Text = $"\u200Fالمستخدم: {_user.FullName} («{_user.Username}»)";
        _lblUser.Font = AppTheme.FontRegular(10f);
        _lblUser.ForeColor = AppTheme.TextMuted;
        _lblUser.AutoEllipsis = false;
        _lblUser.AutoSize = false;
        _lblUser.RightToLeft = RightToLeft.No;
        _lblUser.TextAlign = ContentAlignment.MiddleRight;
        _lblUser.Padding = new Padding(8, 0, 8, 0);

        _lblPassword.Text = $"\u200Fكلمة المرور الجديدة * (حد أدنى {UserRepository.MinPasswordLength} أحرف)";
        _lblPassword.Font = AppTheme.FontBold(10f);
        _lblPassword.ForeColor = AppTheme.TextPrimary;
        _lblPassword.AutoEllipsis = false;
        _lblPassword.AutoSize = false;
        _lblPassword.RightToLeft = RightToLeft.No;
        _lblPassword.TextAlign = ContentAlignment.MiddleRight;
        _lblPassword.Padding = new Padding(8, 0, 8, 0);

        AppTheme.StyleTextBox(_txtPassword);
        _txtPassword.RightToLeft = RightToLeft.Yes;
        _txtPassword.UseSystemPasswordChar = true;
        AppTheme.ProtectInputBorders(_txtPassword);

        _body.Controls.Add(_lblUser);
        _body.Controls.Add(_lblPassword);
        _body.Controls.Add(_txtPassword);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StylePrimaryButton(_btnOk, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnOk, btnH, 128);
        PolishDialogButton(_btnCancel, btnH, 128);
        _btnOk.Click += (_, _) => Save();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnOk);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var shell = AppTheme.ClientHost(this);
        shell.Controls.Add(_body);
        shell.Controls.Add(_footer);
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this);
            PolishDialogButton(_btnOk, btnH, 128);
            PolishDialogButton(_btnCancel, btnH, 128);
            LayoutBody();
            LayoutFooter(btnH);
        };
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var w = Math.Max(40, _body.ClientSize.Width - pad.Horizontal);
        var x = pad.Left;
        var y = pad.Top;
        const int userH = 28;
        const int gapAfterUser = 14;
        const int labelH = 28;
        const int gapLabelField = 10;
        var inputH = AppTheme.InputHeight();

        // Top → bottom (Arabic labels stay right-aligned via TextAlign).
        _lblUser.SetBounds(x, y, w, userH);
        y += userH + gapAfterUser;
        _lblPassword.SetBounds(x, y, w, labelH);
        y += labelH + gapLabelField;
        _txtPassword.SetBounds(x, y, w, inputH);
    }

    private void LayoutFooter(int btnH)
    {
        var pad = _footer.Padding;
        var y = pad.Top;
        _btnOk.Size = new Size(_btnOk.Width, btnH);
        _btnCancel.Size = new Size(_btnCancel.Width, btnH);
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

        // Extra vertical padding keeps Arabic descenders inside the button face.
        var pad = new Padding(20, 8, 20, 8);
        btn.StateCommon.Content.Padding = pad;
        btn.StateNormal.Content.Padding = pad;
        btn.StateTracking.Content.Padding = pad;
        btn.StatePressed.Content.Padding = pad;
        btn.StateCommon.Content.ShortText.Trim = PaletteTextTrim.Character;
        btn.StateNormal.Content.ShortText.Trim = PaletteTextTrim.Character;
        btn.StateTracking.Content.ShortText.Trim = PaletteTextTrim.Character;
        btn.StateCommon.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        btn.StateCommon.Content.ShortText.TextH = PaletteRelativeAlign.Center;

        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
    }

    private void Save()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_txtPassword.Text))
                throw new ArgumentException("كلمة المرور مطلوبة.");
            if (_txtPassword.Text.Length < UserRepository.MinPasswordLength)
                throw new ArgumentException($"كلمة المرور يجب أن تكون {UserRepository.MinPasswordLength} أحرف على الأقل.");

            _services.Users.Update(
                _user.Id,
                _user.FullName,
                _user.Role,
                _user.IsActive,
                _txtPassword.Text,
                _user.JobDescription,
                _user.AllowedTabs);
            _services.UserActivity.Log(
                _services.CurrentUser?.Id ?? _user.Id,
                UserActivityActions.PasswordChanged,
                $"تغيير كلمة مرور المستخدم «{_user.Username}»");
            _services.SyncCoordinator.NotifyLocalChange();
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تغيير كلمة المرور",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
