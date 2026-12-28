using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class UserEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly User? _existing;
    private readonly Label _lblSubtitle = new();
    private readonly KryptonTextBox _txtUsername = new();
    private readonly KryptonTextBox _txtFullName = new();
    private readonly KryptonTextBox _txtPassword = new();
    private readonly KryptonTextBox _txtJob = new();
    private readonly KryptonComboBox _cmbRole = new();
    private readonly Dictionary<string, KryptonCheckBox> _tabChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly KryptonButton _btnSave = new() { Text = "حفظ" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private bool _syncingRoleTabs;

    public const string GrantUsersConfirmation =
        "منح صلاحية «المستخدمون» يتيح لهذا الحساب إنشاء المستخدمين وتعديل صلاحياتهم. هل تريد المتابعة؟";

    public User? SavedUser { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, bool>? ConfirmForTests { get; set; }

    public bool IsTabEnabled(string key) => _tabChecks.TryGetValue(key, out var c) && c.Enabled;
    public bool IsTabChecked(string key) => _tabChecks.TryGetValue(key, out var c) && c.Checked;

    public void SetTabChecked(string key, bool value)
    {
        if (_tabChecks.TryGetValue(key, out var c) && c.Enabled)
            c.Checked = value;
    }

    public void SetRoleForTests(string role) => _cmbRole.SelectedIndex = RoleIndex(role);

    public void SetFieldsForTests(string username, string fullName, string password)
    {
        _txtUsername.Text = username;
        _txtFullName.Text = fullName;
        _txtPassword.Text = password;
    }

    public void SaveForTests() => Save();
    public User? CreatedUser => SavedUser;
    public string SubtitleForTests => _lblSubtitle.Text.Trim('\u200F');

    public UserEditorForm(AppServices services, User? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة مستخدم جديد" : $"تعديل الصلاحيات — {HumanIdRules.FormatNameWithCode(existing.FullName, existing.Code)}";
        Size = new Size(620, 760);
        MinimumSize = new Size(560, 660);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(20, 10, 20, 8),
            RightToLeft = RightToLeft.No
        };

        _lblSubtitle.Text = existing is null
            ? "\u200Fالرمز الوظيفي: يُولَّد تلقائياً عند الحفظ"
            : $"\u200Fالمستخدم: {existing.FullName} · الرمز الوظيفي: {existing.Code}";
        _lblSubtitle.Font = AppTheme.FontRegular(10f);
        _lblSubtitle.ForeColor = AppTheme.TextMuted;
        _lblSubtitle.Dock = DockStyle.Top;
        _lblSubtitle.Height = 30;
        _lblSubtitle.TextAlign = ContentAlignment.MiddleRight;
        _lblSubtitle.RightToLeft = RightToLeft.No;
        _lblSubtitle.BackColor = Color.White;

        var tabs = new PharmacyTabHost();
        tabs.UseDialogLayout();
        tabs.AddPage("بيانات أساسية", BuildBasicPage());
        tabs.AddPage("الصلاحيات", BuildPermissionsPage());
        body.Controls.Add(tabs);
        body.Controls.Add(_lblSubtitle);

        const int btnH = 46;
        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = btnH + 32,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 14),
            RightToLeft = RightToLeft.No
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        AppTheme.StylePrimaryButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 128);
        PolishDialogButton(_btnCancel, btnH, 128);
        _btnSave.Click += (_, _) => Save();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(_btnCancel);
        footer.Controls.Add(_btnSave);
        footer.Resize += (_, _) => LayoutFooter(footer, btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        if (_existing is not null)
        {
            LoadExisting(_existing);
            tabs.SelectPage(1);
        }
        else
        {
            ApplyRoleTabDefaults();
        }

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 128);
            PolishDialogButton(_btnCancel, btnH, 128);
            LayoutFooter(footer, btnH);
        };
    }

    private void LayoutFooter(Panel footer, int btnH)
    {
        var pad = footer.Padding;
        _btnSave.Size = new Size(_btnSave.Width, btnH);
        _btnCancel.Size = new Size(_btnCancel.Width, btnH);
        _btnSave.Location = new Point(footer.ClientSize.Width - pad.Right - _btnSave.Width, pad.Top);
        _btnCancel.Location = new Point(pad.Left, pad.Top);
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
            content.ShortText.Trim = PaletteTextTrim.Character;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }

        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
    }

    private static Label MakeCaption(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextPrimary,
        AutoEllipsis = false,
        AutoSize = false,
        RightToLeft = RightToLeft.No,
        TextAlign = ContentAlignment.MiddleRight,
        Padding = new Padding(4, 0, 4, 0)
    };

    private Control BuildBasicPage()
    {
        var page = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(4, 8, 4, 8),
            AutoScroll = true,
            RightToLeft = RightToLeft.No
        };

        StyleInput(_txtUsername);
        StyleInput(_txtFullName);
        StyleInput(_txtPassword);
        _txtPassword.UseSystemPasswordChar = true;
        StyleInput(_txtJob);
        _txtJob.Multiline = true;
        _txtJob.AcceptsReturn = true;
        _txtJob.ScrollBars = ScrollBars.Vertical;

        var passwordLabel = _existing is null
            ? $"كلمة المرور * — حد أدنى {UserRepository.MinPasswordLength} أحرف"
            : "كلمة مرور جديدة — اختياري إن لم تُغيَّر";

        AddField(page, "اسم المستخدم *", _txtUsername);
        AddField(page, "الاسم الكامل *", _txtFullName);
        AddField(page, passwordLabel, _txtPassword);
        AddField(page, "وصف الوظيفة — اختياري", _txtJob, multilineHeight: 100);
        return page;
    }

    private static void StyleInput(KryptonTextBox txt)
    {
        AppTheme.StyleTextBox(txt);
        txt.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(txt);
    }

    private Control BuildPermissionsPage()
    {
        var page = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(12, 16, 12, 12),
            AutoScroll = true,
            RightToLeft = RightToLeft.No
        };

        AppTheme.StyleCombo(_cmbRole);
        // Keep LTR so StyleCombo padding is not mirrored; Far = Arabic on the physical right.
        _cmbRole.RightToLeft = RightToLeft.No;
        _cmbRole.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbRole.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbRole.StateCommon.ComboBox.Content.Padding = new Padding(12, 6, 36, 6);
        _cmbRole.StateNormal.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbRole.StateActive.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbRole.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Far;
        _cmbRole.Items.AddRange(UserRoles.All.Select(r => (object)r.Title).ToArray());
        _cmbRole.SelectedIndex = 0;
        _cmbRole.SelectedIndexChanged += (_, _) => ApplyRoleTabDefaults();

        // Build blocks first; add bottom→top so Dock.Top stacks correctly (no BringToFront fights).
        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.White,
            Padding = new Padding(4, 4, 4, 8),
            RightToLeft = RightToLeft.No
        };

        void SyncRowWidths()
        {
            var w = Math.Max(200, list.ClientSize.Width - list.Padding.Horizontal);
            foreach (Control row in list.Controls)
                row.Width = w;
        }

        list.Resize += (_, _) => SyncRowWidths();

        foreach (var (key, title) in AppNavKeys.Permissions)
        {
            // Label + bare checkbox: KryptonCheckBox text clips Arabic when RTL/Fill.
            var row = new Panel
            {
                Width = 480,
                Height = 40,
                Margin = new Padding(0, 2, 0, 2),
                Padding = new Padding(4, 0, 8, 0),
                BackColor = Color.White,
                RightToLeft = RightToLeft.No
            };
            var check = new KryptonCheckBox
            {
                Text = string.Empty,
                Values = { Text = string.Empty },
                Dock = DockStyle.Right,
                Width = 34,
                RightToLeft = RightToLeft.No
            };
            AppTheme.StyleCheck(check, 10.5f);
            var lbl = new Label
            {
                Text = "\u200F" + title + (AccessPolicy.RuleFor(key) is { RequiredRole: not null } rule ? rule.AssistantToo ? " (للمدير والمدير الثانوي)" : " (للمدير فقط)"
                    : key == AppNavKeys.Notifications ? " (حسب التبويبات الممنوحة)" : ""),
                Font = AppTheme.FontRegular(10.5f),
                ForeColor = AppTheme.TextPrimary,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                RightToLeft = RightToLeft.No,
                AutoEllipsis = false,
                AutoSize = false,
                Padding = new Padding(8, 0, 12, 0),
                Cursor = Cursors.Hand
            };
            lbl.Click += (_, _) =>
            {
                if (check.Enabled)
                    check.Checked = !check.Checked;
            };
            _tabChecks[key] = check;
            row.Controls.Add(lbl);
            row.Controls.Add(check);
            list.Controls.Add(row);
        }

        var hint = MakeCaption("التبويبات والصلاحيات المسموح بها");
        hint.Dock = DockStyle.Top;
        hint.Padding = new Padding(4, 10, 4, 12);
        hint.Height = Math.Max(AppTheme.CaptionHeight(10f) + hint.Padding.Vertical, 56);

        var roleHost = CreateFieldHost("الدور الأساسي", _cmbRole);

        // Last added = docks first at top → Role, then hint, then list.
        page.Controls.Add(list);
        page.Controls.Add(hint);
        page.Controls.Add(roleHost);
        return page;
    }

    private void LoadExisting(User user)
    {
        _syncingRoleTabs = true;
        try
        {
            _txtUsername.Text = user.Username;
            _txtUsername.ReadOnly = true;
            _txtFullName.Text = user.FullName;
            _txtJob.Text = user.JobDescription ?? "";
            _txtPassword.Text = "";
            _cmbRole.SelectedIndex = RoleIndex(user.Role);

            var allowed = AppNavKeys.ResolveFor(user);
            foreach (var (key, check) in _tabChecks)
                check.Checked = allowed.Contains(key);
            ApplyRoleTabLimits();
        }
        finally
        {
            _syncingRoleTabs = false;
        }
    }

    private string SelectedRole => UserRoles.All[Math.Max(0, _cmbRole.SelectedIndex)].Key;

    private static int RoleIndex(string role) => Array.FindIndex(UserRoles.All, r => r.Key == UserRoles.Normalize(role));

    private void ApplyRoleTabLimits()
    {
        foreach (var (key, check) in _tabChecks)
        {
            var assignable = AccessPolicy.IsTabAssignableTo(SelectedRole, key);
            check.Enabled = assignable;
            if (!assignable)
                check.Checked = false;
        }
    }

    private void ApplyRoleTabDefaults()
    {
        if (_syncingRoleTabs) return;
        _syncingRoleTabs = true;
        try
        {
            var defaults = AppNavKeys.NewUserDefaults(SelectedRole)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, check) in _tabChecks)
                check.Checked = defaults.Contains(key);
            ApplyRoleTabLimits();
        }
        finally
        {
            _syncingRoleTabs = false;
        }
    }

    private static Panel CreateFieldHost(string label, Control ctrl, int? multilineHeight = null)
    {
        const int labelGap = 10;
        const int bottomPad = 14;
        const int topPad = 6;
        var captionH = AppTheme.CaptionHeight(10f);
        var inputH = multilineHeight ?? AppTheme.InputHeight();
        var host = new Panel
        {
            Dock = DockStyle.Top,
            Height = topPad + captionH + labelGap + inputH + bottomPad,
            Padding = new Padding(0, topPad, 0, bottomPad),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };

        var caption = MakeCaption(label);
        caption.Height = captionH;
        host.Controls.Add(caption);
        host.Controls.Add(ctrl);

        void LayoutField()
        {
            var w = Math.Max(48, host.ClientSize.Width);
            var y = host.Padding.Top;
            caption.SetBounds(0, y, w, captionH);
            ctrl.SetBounds(0, y + captionH + labelGap, w, inputH);
        }

        host.Layout += (_, _) => LayoutField();
        host.Resize += (_, _) => LayoutField();
        LayoutField();
        return host;
    }

    private static void AddField(Panel parent, string label, Control ctrl, int? multilineHeight = null)
    {
        var host = CreateFieldHost(label, ctrl, multilineHeight);
        parent.Controls.Add(host);
        host.BringToFront();
    }

    private string SelectedTabsCsv()
    {
        var selected = AppNavKeys.Permissions
            .Where(x => _tabChecks.TryGetValue(x.Key, out var c) && c.Checked)
            .Select(x => x.Key);
        var csv = AppNavKeys.Serialize(selected);
        return UserRepository.NormalizeAllowedTabs(SelectedRole, csv);
    }

    private bool ConfirmGrantUsers() =>
        ConfirmForTests?.Invoke(GrantUsersConfirmation)
        ?? AppTheme.ShowRtlMessage(this, GrantUsersConfirmation, "تأكيد منح صلاحية",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void Save()
    {
        try
        {
            var role = SelectedRole;
            // Before normalizing, which would replace an empty choice with the defaults of the role.
            if (!AppNavKeys.HasScreen(_tabChecks.Where(c => c.Value.Checked).Select(c => c.Key)))
                throw new ArgumentException("اختر تبويباً واحداً على الأقل في الصلاحيات.");
            var tabs = SelectedTabsCsv();

            var grantsUsers = AppNavKeys.Parse(tabs).Contains(AppNavKeys.Users)
                && (_existing is null || !AccessPolicy.CanOpen(_existing, AppNavKeys.Users));
            if (grantsUsers && !ConfirmGrantUsers())
                return;

            if (_existing is null)
            {
                SavedUser = _services.Users.Create(
                    _txtUsername.Text,
                    _txtPassword.Text,
                    _txtFullName.Text,
                    role,
                    _txtJob.Text,
                    tabs,
                    _services.RequireUserId());
            }
            else
            {
                var newPass = string.IsNullOrWhiteSpace(_txtPassword.Text) ? null : _txtPassword.Text;
                _services.Users.Update(
                    _existing.Id,
                    _txtFullName.Text,
                    role,
                    _existing.IsActive,
                    newPassword: newPass,
                    jobDescription: _txtJob.Text,
                    allowedTabs: tabs,
                    actingUserId: _services.RequireUserId(),
                    activityAction: UserActivityActions.UserUpdated);
                SavedUser = new User
                {
                    Id = _existing.Id,
                    Username = _existing.Username,
                    FullName = _txtFullName.Text.Trim(),
                    Role = role,
                    JobDescription = string.IsNullOrWhiteSpace(_txtJob.Text) ? null : _txtJob.Text.Trim(),
                    AllowedTabs = tabs,
                    IsActive = _existing.IsActive
                };
            }

            _services.SyncCoordinator.NotifyLocalChange();
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ المستخدم",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
