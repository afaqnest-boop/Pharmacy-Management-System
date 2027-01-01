using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class UsersControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch = new();
    private readonly KryptonDataGridView _gridUsers = new();
    private List<User> _users = [];
    private CapturedGridPager _pager = null!;
    private string _lastQuery = "";
    private KryptonButton _btnEditUser = null!;
    private KryptonButton _btnToggleUser = null!;
    private KryptonButton _btnResetUserPass = null!;
    private KryptonButton _btnUserActivity = null!;

    public UsersControl(AppServices services)
    {
        services.RequireScreen(AppNavKeys.Users);
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        var card = AppTheme.CreateCardPanel(new Padding(14));
        card.Dock = DockStyle.Fill;

        var intro = new Label
        {
            Text = "إدارة حسابات وصلاحيات الموظفين — حدد صفاً لتفعيل الإجراءات",
            Font = AppTheme.FontBold(12f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = AppTheme.FontBold(12f).Height + 10,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(4, 0, 4, 0)
        };

        const int actionBtnH = 40;
        const int actionGap = 12;
        var actionsTitleH = Math.Max(22, AppTheme.CaptionHeight());
        var actionsHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionsTitleH + actionBtnH + 20,
            BackColor = Color.White,
            Padding = new Padding(0, 2, 0, 8),
            RightToLeft = RightToLeft.No
        };
        var actionsTitle = new Label
        {
            Text = "\u200Fالإجراءات",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = actionsTitleH,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Color.White,
            Padding = new Padding(0),
            Margin = Padding.Empty,
            WrapContents = false,
            RightToLeft = RightToLeft.No
        };

        var btnMargin = new Padding(actionGap, 0, 0, 0);

        var btnAddUser = new KryptonButton { Text = "+ إضافة مستخدم جديد", Margin = btnMargin };
        AppTheme.StylePrimaryButton(btnAddUser, 10f);
        FitUsersActionButton(btnAddUser, actionBtnH);
        btnAddUser.Click += (_, _) => OpenAddUserDialog();

        _btnEditUser = new KryptonButton { Text = "تعديل الصلاحيات", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnEditUser, 10f);
        FitUsersActionButton(_btnEditUser, actionBtnH);
        _btnEditUser.Click += (_, _) => OpenEditUserDialog();

        _btnToggleUser = new KryptonButton { Text = "تفعيل / تعطيل", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnToggleUser, 10f);
        FitUsersActionButton(_btnToggleUser, actionBtnH);
        _btnToggleUser.Click += (_, _) => ToggleSelectedUser();

        _btnResetUserPass = new KryptonButton { Text = "تغيير كلمة المرور", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnResetUserPass, 10f);
        FitUsersActionButton(_btnResetUserPass, actionBtnH);
        _btnResetUserPass.Click += (_, _) => ResetSelectedUserPassword();

        _btnUserActivity = new KryptonButton { Text = "سجل النشاط", Margin = btnMargin };
        AppTheme.StyleSecondaryButton(_btnUserActivity, 10f);
        FitUsersActionButton(_btnUserActivity, actionBtnH);
        _btnUserActivity.Click += (_, _) => OpenSelectedUserActivity();

        // LTR within right-docked strip: last control is rightmost → Add under the title.
        top.Controls.Add(_btnUserActivity);
        top.Controls.Add(_btnResetUserPass);
        top.Controls.Add(_btnToggleUser);
        top.Controls.Add(_btnEditUser);
        top.Controls.Add(btnAddUser);

        var buttonsRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 6,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        buttonsRow.Controls.Add(top);

        var searchCaption = new Label
        {
            Text = "\u200Fبحث بالاسم أو اسم المستخدم أو الرمز الوظيفي",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(10f),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };
        AppTheme.StyleTextBox(_txtSearch);
        AppShortcuts.MarkSearch(_txtSearch);
        _txtSearch.Dock = DockStyle.Top;
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.Height = AppTheme.InputHeight();
        _txtSearch.TextChanged += (_, _) => RefreshUsers();
        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = searchCaption.Height + _txtSearch.Height + 6,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, 4, 0, 0)
        };
        searchHost.Controls.Add(_txtSearch);
        searchHost.Controls.Add(searchCaption);

        actionsHost.Controls.Add(searchHost);
        actionsHost.Controls.Add(buttonsRow);
        actionsHost.Controls.Add(actionsTitle);
        actionsHost.Height = actionsTitleH + buttonsRow.Height + searchHost.Height + 16;

        _gridUsers.Dock = DockStyle.Fill;
        AppTheme.StyleDataGrid(_gridUsers);
        _gridUsers.MultiSelect = false;
        _gridUsers.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridUsers.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _gridUsers.RightToLeft = RightToLeft.Yes;
        ApplyUsersGridRtlAlignment();
        _gridUsers.Columns.Clear();
        _gridUsers.Columns.Add("Id", "Id");
        _gridUsers.Columns["Id"]!.Visible = false;
        _gridUsers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Code", HeaderText = "الرمز", FillWeight = 14 });
        _gridUsers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Username", HeaderText = "اسم المستخدم", FillWeight = 16 });
        _gridUsers.Columns.Add(new DataGridViewTextBoxColumn { Name = "FullName", HeaderText = "الاسم الكامل", FillWeight = 28 });
        _gridUsers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Role", HeaderText = "الصلاحية", FillWeight = 28 });
        _gridUsers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Active", HeaderText = "الحالة", FillWeight = 14 });
        foreach (DataGridViewColumn col in _gridUsers.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }

        _gridUsers.SelectionChanged += (_, _) => UpdateUserActionButtons();
        _gridUsers.CellFormatting += GridUsersOnCellFormatting;
        _gridUsers.CellDoubleClick += (_, _) => OpenEditUserDialog();
        GridCopyHelper.Attach(_gridUsers);

        card.Controls.Add(_gridUsers);
        _pager = CapturedGridPager.Attach(card, _gridUsers);
        card.Controls.Add(actionsHost);
        card.Controls.Add(intro);
        Controls.Add(card);
        GridPageScrollHost.Wrap(this, null, _gridUsers);

        RefreshData();
    }

    public void RefreshData() => RefreshUsers();

    public bool ShowUser(string userId)
    {
        _txtSearch.Text = "";
        var index = _users.FindIndex(u => u.Id == userId);
        if (index < 0)
            return false;
        _pager.GoToIndex(index);
        foreach (DataGridViewRow row in _gridUsers.Rows)
            row.Selected = row.Tag is User user && user.Id == userId;
        UpdateUserActionButtons();
        return true;
    }

    public string? SelectedUserIdForTests => TryGetSelectedUser(out var user) ? user?.Id : null;

    public void SearchForTests(string query) => _txtSearch.Text = query ?? "";

    private void RefreshUsers()
    {
        TryGetSelectedUser(out var selected);
        var selectedId = selected?.Id;
        var q = _txtSearch.Text.Trim();
        var resetPage = !string.Equals(q, _lastQuery, StringComparison.Ordinal);
        _lastQuery = q;
        var all = _services.Users.GetAll(includeInactive: true);
        _users = string.IsNullOrWhiteSpace(q)
            ? all
            : all.Where(u =>
                HumanIdRules.MatchesCode(u.Code, q, HumanIdRules.EmployeePrefix) ||
                u.Username.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                u.FullName.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
        _gridUsers.Rows.Clear();
        foreach (var u in _users)
        {
            var rowIndex = _gridUsers.Rows.Add(
                u.Id,
                string.IsNullOrWhiteSpace(u.Code) ? "-" : u.Code,
                u.Username,
                u.FullName,
                UserRoles.Title(u.Role),
                u.IsActive ? "نشط" : "معطّل");
            _gridUsers.Rows[rowIndex].Tag = u;
        }

        _pager.Capture(resetPage);
        if (selectedId is not null)
        {
            var index = _users.FindIndex(u => u.Id == selectedId);
            if (index >= 0)
                _pager.GoToIndex(index);
            foreach (DataGridViewRow row in _gridUsers.Rows)
            {
                if (row.Tag is User tagged && tagged.Id == selectedId)
                {
                    row.Selected = true;
                    break;
                }
            }
        }

        UpdateUserActionButtons();
    }

    private static void FitUsersActionButton(KryptonButton btn, int height)
    {
        void Apply()
        {
            var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
            var textW = TextRenderer.MeasureText(
                btn.Text,
                font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            var pad = new Padding(18, 6, 18, 6);
            var width = Math.Max(120, textW + pad.Horizontal + 16);

            btn.MinimumSize = new Size(width, height);
            btn.Size = new Size(width, height);

            foreach (var content in new[]
                     {
                         btn.StateCommon.Content,
                         btn.StateNormal.Content,
                         btn.StateTracking.Content,
                         btn.StatePressed.Content,
                         btn.StateDisabled.Content,
                         btn.OverrideDefault.Content,
                         btn.OverrideFocus.Content
                     })
            {
                content.Padding = pad;
                content.ShortText.Trim = PaletteTextTrim.Character;
                content.ShortText.TextH = PaletteRelativeAlign.Center;
                content.ShortText.TextV = PaletteRelativeAlign.Center;
            }

            if (btn.StatePressed.Content.ShortText.Color1.IsEmpty
                || btn.StatePressed.Content.ShortText.Color1.A == 0)
                btn.StatePressed.Content.ShortText.Color1 = btn.StateCommon.Content.ShortText.Color1;
            if (btn.StateTracking.Content.ShortText.Color1.IsEmpty
                || btn.StateTracking.Content.ShortText.Color1.A == 0)
                btn.StateTracking.Content.ShortText.Color1 = btn.StateCommon.Content.ShortText.Color1;
        }

        Apply();
        btn.HandleCreated += (_, _) =>
        {
            if (btn.IsHandleCreated && !btn.IsDisposed)
                btn.BeginInvoke(Apply);
        };
        btn.Click += (_, _) =>
        {
            if (btn.IsHandleCreated && !btn.IsDisposed)
                btn.BeginInvoke(Apply);
        };
        if (btn.IsHandleCreated)
            Apply();
    }

    private void UpdateUserActionButtons()
    {
        var hasSelection = TryGetSelectedUser(out _);
        _btnEditUser.Enabled = hasSelection;
        _btnToggleUser.Enabled = hasSelection;
        _btnResetUserPass.Enabled = hasSelection;
    }

    private bool TryGetSelectedUser(out User? user)
    {
        user = null;
        if (_gridUsers.SelectedRows.Count == 0)
            return false;
        if (_gridUsers.SelectedRows[0].Tag is User tagged)
        {
            user = tagged;
            return true;
        }

        var id = _gridUsers.SelectedRows[0].Cells["Id"].Value?.ToString();
        user = _users.FirstOrDefault(u => u.Id == id);
        return user is not null;
    }

    private void ApplyUsersGridRtlAlignment()
    {
        _gridUsers.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridUsers.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridUsers.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridUsers.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridUsers.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _gridUsers.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
    }

    private void GridUsersOnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0)
            return;

        e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;

        if (_gridUsers.Columns[e.ColumnIndex].Name != "Active")
            return;

        var user = _gridUsers.Rows[e.RowIndex].Tag as User;
        var active = user?.IsActive ?? (e.Value?.ToString()?.Contains("نشط", StringComparison.Ordinal) == true
            && e.Value?.ToString()?.Contains("معط", StringComparison.Ordinal) != true);

        if (active)
        {
            e.CellStyle.ForeColor = AppTheme.PrimaryDark;
            e.CellStyle.BackColor = AppTheme.PrimaryLight;
            e.CellStyle.Font = AppTheme.FontBold(9.5f);
        }
        else
        {
            e.CellStyle.ForeColor = Color.FromArgb(153, 27, 27);
            e.CellStyle.BackColor = Color.FromArgb(254, 226, 226);
            e.CellStyle.Font = AppTheme.FontBold(9.5f);
        }

        e.FormattingApplied = true;
    }

    private void OpenAddUserDialog()
    {
        using var dlg = new UserEditorForm(_services);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            RefreshUsers();
    }

    private void OpenEditUserDialog()
    {
        if (!TryGetSelectedUser(out var user) || user is null)
        {
            AppTheme.ShowRtlMessage(this, "يرجى تحديد مستخدم من الجدول أولاً.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new UserEditorForm(_services, user);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
            return;

        RefreshUsers();

        if (user.Id == _services.CurrentUser?.Id && dlg.SavedUser is not null)
        {
            _services.CurrentUser.FullName = dlg.SavedUser.FullName;
            _services.CurrentUser.Role = dlg.SavedUser.Role;
            _services.CurrentUser.JobDescription = dlg.SavedUser.JobDescription;
            _services.CurrentUser.AllowedTabs = dlg.SavedUser.AllowedTabs;
            if (FindForm() is MainForm main)
                main.ReloadNavigationForCurrentUser();
        }
    }

    private void ToggleSelectedUser()
    {
        if (!TryGetSelectedUser(out var user) || user is null)
        {
            AppTheme.ShowRtlMessage(this, "يرجى تحديد مستخدم من الجدول أولاً.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (user.Id == _services.CurrentUser?.Id && user.IsActive)
        {
            AppTheme.ShowRtlMessage(this, "لا يمكنك تعطيل حسابك الحالي أثناء تسجيل الدخول.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var nextActive = !user.IsActive;
            _services.Users.Update(
                user.Id,
                user.FullName,
                user.Role,
                nextActive,
                jobDescription: user.JobDescription,
                allowedTabs: user.AllowedTabs,
                actingUserId: _services.RequireUserId(),
                activityAction: nextActive ? UserActivityActions.UserActivated : UserActivityActions.UserDeactivated);
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshUsers();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تغيير الحالة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ResetSelectedUserPassword()
    {
        if (!TryGetSelectedUser(out var user) || user is null)
        {
            AppTheme.ShowRtlMessage(this, "يرجى تحديد مستخدم من الجدول أولاً.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new UserPasswordForm(_services, user);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            AppTheme.ShowRtlMessage(this, "تم تغيير كلمة المرور بنجاح.", "تم",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void OpenSelectedUserActivity()
    {
        // No selection opens the log of all users.
        TryGetSelectedUser(out var user);
        using var dlg = new UserActivityForm(_services, user);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
    }
}
