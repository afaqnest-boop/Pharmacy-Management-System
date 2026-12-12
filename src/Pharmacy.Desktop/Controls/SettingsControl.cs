using System.Diagnostics;
using System.Drawing.Printing;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class SettingsControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly Action _onSettingsSaved;

    // Profile & Printer
    private readonly KryptonTextBox _txtPharmacyName = new();
    private readonly KryptonTextBox _txtPhone = new();
    private readonly KryptonTextBox _txtAddress = new();
    private readonly KryptonTextBox _txtCurrency = new();
    private readonly KryptonTextBox _txtFooter = new();
    private readonly KryptonComboBox _cmbPaperFormat = new();
    private readonly KryptonComboBox _cmbPrinter = new();

    // Cloud Sync
    private readonly KryptonTextBox _txtCloudUrl = new();
    private readonly KryptonTextBox _txtCloudToken = new();
    private readonly KryptonTextBox _txtPairingToken = new();
    private readonly KryptonCheckBox _chkSyncEnabled = new();
    private readonly Label _lblSyncIdentity = new();
    private readonly Label _lblSyncStats = new();
    private readonly KryptonDataGridView _gridOutbox = new();

    // Users
    private readonly KryptonDataGridView _gridUsers = new();
    private List<User> _users = [];

    public SettingsControl(AppServices services, Action onSettingsSaved)
    {
        _services = services;
        _onSettingsSaved = onSettingsSaved;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Font = AppTheme.FontBold(10f)
        };

        tabs.TabPages.Add(BuildProfileTab());
        tabs.TabPages.Add(BuildCloudSyncTab());
        tabs.TabPages.Add(BuildUsersTab());
        tabs.TabPages.Add(BuildBackupTab());

        Controls.Add(tabs);
    }

    private TabPage BuildProfileTab()
    {
        var tab = new TabPage("بيانات الصيدلية والطباعة") { BackColor = AppTheme.CanvasBg, Padding = new Padding(12) };
        var card = AppTheme.CreateCardPanel(new Padding(22));
        card.Dock = DockStyle.Top;
        card.Height = 470;

        AppTheme.StyleTextBox(_txtPharmacyName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        AppTheme.StyleTextBox(_txtCurrency);
        AppTheme.StyleTextBox(_txtFooter);

        _cmbPaperFormat.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbPaperFormat.Items.AddRange(["إيصال حراري 80 مم", "فاتورة مختصرة على ورق A5"]);

        _cmbPrinter.DropDownStyle = ComboBoxStyle.DropDownList;

        var table = new TableLayoutPanel { Dock = DockStyle.Top, Height = 365, ColumnCount = 2, BackColor = Color.White };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        AddTableField(table, "اسم الصيدلية (يظهر على الفواتير)", _txtPharmacyName, 0, 0);
        AddTableField(table, "رقم الهاتف", _txtPhone, 1, 0);
        AddTableField(table, "العنوان", _txtAddress, 0, 1);
        AddTableField(table, "رمز العملة (مثال: ج.م / ر.س)", _txtCurrency, 1, 1);
        AddTableField(table, "رسالة أسفل الفاتورة", _txtFooter, 0, 2);
        AddTableField(table, "حجم ورق الفاتورة المختصرة", _cmbPaperFormat, 1, 2);
        AddTableField(table, "الطابعة (الافتراضي: طابعة ويندوز الافتراضية)", _cmbPrinter, 0, 3);

        var btnSave = new KryptonButton { Text = "حفظ الإعدادات", Size = new Size(180, 42), Dock = DockStyle.Bottom };
        AppTheme.StylePrimaryButton(btnSave, 10.5f);
        btnSave.Click += (_, _) => SaveProfileAndCloudSettings();

        card.Controls.Add(btnSave);
        card.Controls.Add(table);
        tab.Controls.Add(card);
        return tab;
    }

    private TabPage BuildCloudSyncTab()
    {
        var tab = new TabPage("المزامنة السحابية (المرحلة الثانية)") { BackColor = AppTheme.CanvasBg, Padding = new Padding(12) };

        var configCard = AppTheme.CreateCardPanel(new Padding(16));
        configCard.Dock = DockStyle.Top;
        configCard.Height = 250;

        _lblSyncIdentity.Font = AppTheme.FontRegular(9f);
        _lblSyncIdentity.ForeColor = AppTheme.TextMuted;
        _lblSyncIdentity.Dock = DockStyle.Top;
        _lblSyncIdentity.Height = 24;
        _lblSyncIdentity.TextAlign = ContentAlignment.MiddleRight;

        _lblSyncStats.Font = AppTheme.FontBold(9.5f);
        _lblSyncStats.ForeColor = AppTheme.PrimaryDark;
        _lblSyncStats.Dock = DockStyle.Top;
        _lblSyncStats.Height = 26;
        _lblSyncStats.TextAlign = ContentAlignment.MiddleRight;

        // Easy one-paste pairing token row
        var pairRow = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Color.FromArgb(240, 253, 250), Padding = new Padding(10, 8, 10, 8) };
        AppTheme.StyleTextBox(_txtPairingToken);
        _txtPairingToken.Dock = DockStyle.Fill;
        var btnPair = new KryptonButton { Text = "تطبيق رمز الربط السريع", Dock = DockStyle.Left, Width = 175 };
        AppTheme.StylePrimaryButton(btnPair, 9f);
        btnPair.Click += (_, _) => ApplyPairingToken();
        var lblPair = new Label { Text = "الربط السريع (الصق رمز المرحلة 2):", Dock = DockStyle.Right, Width = 205, Font = AppTheme.FontBold(9f), ForeColor = AppTheme.PrimaryDark, TextAlign = ContentAlignment.MiddleRight };
        pairRow.Controls.Add(_txtPairingToken);
        pairRow.Controls.Add(btnPair);
        pairRow.Controls.Add(lblPair);

        // Manual URL + Token row
        var manualTable = new TableLayoutPanel { Dock = DockStyle.Top, Height = 68, ColumnCount = 2, BackColor = Color.White, Padding = new Padding(0, 6, 0, 0) };
        manualTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        manualTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        AppTheme.StyleTextBox(_txtCloudUrl);
        AppTheme.StyleTextBox(_txtCloudToken);
        _txtCloudToken.UseSystemPasswordChar = true;
        AddTableField(manualTable, "رابط الخادم السحابي (HTTPS)", _txtCloudUrl, 0, 0);
        AddTableField(manualTable, "مفتاح الأمان (API Token - مشفر محلياً)", _txtCloudToken, 1, 0);

        var actionsRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };
        _chkSyncEnabled.Text = "تفعيل المزامنة التلقائية عند توفر الإنترنت";
        _chkSyncEnabled.Margin = new Padding(12, 8, 0, 0);

        var btnSaveSync = new KryptonButton { Text = "حفظ إعدادات السحابة", Size = new Size(160, 34), Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StylePrimaryButton(btnSaveSync, 9f);
        btnSaveSync.Click += (_, _) => SaveProfileAndCloudSettings();

        var btnSyncNow = new KryptonButton { Text = "مزامنة الآن", Size = new Size(115, 34), Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StyleSuccessButton(btnSyncNow, 9f);
        btnSyncNow.Click += async (_, _) =>
        {
            await _services.SyncCoordinator.SyncNowAsync();
            RefreshSyncOutbox();
        };

        var btnRetryDead = new KryptonButton { Text = "إعادة محاولة المرفوضة", Size = new Size(165, 34), Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StyleSecondaryButton(btnRetryDead, 9f);
        btnRetryDead.Click += async (_, _) =>
        {
            _services.SyncRepo.RetryAllDeadLetters();
            await _services.SyncCoordinator.SyncNowAsync();
            RefreshSyncOutbox();
        };

        actionsRow.Controls.Add(_chkSyncEnabled);
        actionsRow.Controls.Add(btnSaveSync);
        actionsRow.Controls.Add(btnSyncNow);
        actionsRow.Controls.Add(btnRetryDead);

        configCard.Controls.Add(actionsRow);
        configCard.Controls.Add(manualTable);
        configCard.Controls.Add(pairRow);
        configCard.Controls.Add(_lblSyncStats);
        configCard.Controls.Add(_lblSyncIdentity);

        var queueCard = AppTheme.CreateCardPanel(new Padding(12));
        queueCard.Dock = DockStyle.Fill;
        queueCard.Controls.Add(new Label
        {
            Text = "قائمة انتظار المزامنة (تُسجل فيها كل العمليات محلياً وتُرفع تلقائياً عند الاتصال)",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 30,
            TextAlign = ContentAlignment.MiddleRight
        });

        _gridOutbox.Dock = DockStyle.Fill;
        AppTheme.StyleDataGrid(_gridOutbox);
        _gridOutbox.Columns.Add("Seq", "#");
        _gridOutbox.Columns.Add("Type", "الكيان");
        _gridOutbox.Columns.Add("Op", "العملية");
        _gridOutbox.Columns.Add("Status", "الحالة");
        _gridOutbox.Columns.Add("Retries", "المحاولات");
        _gridOutbox.Columns.Add("Created", "وقت التسجيل");
        _gridOutbox.Columns.Add("Error", "آخر خطأ");
        queueCard.Controls.Add(_gridOutbox);
        _gridOutbox.BringToFront();

        tab.Controls.Add(queueCard);
        tab.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        tab.Controls.Add(configCard);
        return tab;
    }

    private TabPage BuildUsersTab()
    {
        var tab = new TabPage("المستخدمون والصلاحيات") { BackColor = AppTheme.CanvasBg, Padding = new Padding(12) };
        var card = AppTheme.CreateCardPanel(new Padding(14));
        card.Dock = DockStyle.Fill;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };
        var btnAddUser = new KryptonButton { Text = "+ إضافة مستخدم جديد", Size = new Size(165, 36), Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StylePrimaryButton(btnAddUser, 9.5f);
        btnAddUser.Click += (_, _) => OpenAddUserDialog();

        var btnToggle = new KryptonButton { Text = "تفعيل / تعطيل المحدد", Size = new Size(160, 36), Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StyleSecondaryButton(btnToggle, 9.5f);
        btnToggle.Click += (_, _) => ToggleSelectedUser();

        var btnResetPass = new KryptonButton { Text = "تغيير كلمة المرور", Size = new Size(150, 36), Margin = new Padding(8, 4, 0, 0) };
        AppTheme.StyleSecondaryButton(btnResetPass, 9.5f);
        btnResetPass.Click += (_, _) => ResetSelectedUserPassword();

        top.Controls.Add(btnAddUser);
        top.Controls.Add(btnToggle);
        top.Controls.Add(btnResetPass);

        _gridUsers.Dock = DockStyle.Fill;
        AppTheme.StyleDataGrid(_gridUsers);
        _gridUsers.Columns.Add("Id", "Id");
        _gridUsers.Columns["Id"]!.Visible = false;
        _gridUsers.Columns.Add("Username", "اسم المستخدم");
        _gridUsers.Columns.Add("FullName", "الاسم الكامل");
        _gridUsers.Columns.Add("Role", "الصلاحية");
        _gridUsers.Columns.Add("Active", "الحالة");

        card.Controls.Add(_gridUsers);
        card.Controls.Add(top);
        tab.Controls.Add(card);
        return tab;
    }

    private TabPage BuildBackupTab()
    {
        var tab = new TabPage("النسخ الاحتياطي والاستعادة") { BackColor = AppTheme.CanvasBg, Padding = new Padding(12) };
        var card = AppTheme.CreateCardPanel(new Padding(22));
        card.Dock = DockStyle.Top;
        card.Height = 280;

        var lblInfo = new Label
        {
            Text = $"مسار قاعدة البيانات المحلية:\n{_services.ConnectionFactory.DatabasePath}\n\nيقوم النظام تلقائياً بأخذ نسخة احتياطية يومية صامتة والاحتفاظ بآخر 14 نسخة في مجلد النسخ الاحتياطي.",
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 110,
            TextAlign = ContentAlignment.TopRight
        };

        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };

        var btnBackup = new KryptonButton { Text = "إنشاء نسخة احتياطية الآن", Size = new Size(200, 42), Margin = new Padding(10, 4, 0, 0) };
        AppTheme.StylePrimaryButton(btnBackup, 10f);
        btnBackup.Click += (_, _) => CreateManualBackup();

        var btnRestore = new KryptonButton { Text = "استعادة نسخة احتياطية", Size = new Size(185, 42), Margin = new Padding(10, 4, 0, 0) };
        AppTheme.StyleDangerButton(btnRestore, 10f);
        btnRestore.Click += (_, _) => RestoreManualBackup();

        var btnOpenDir = new KryptonButton { Text = "فتح مجلد النسخ التلقائية", Size = new Size(190, 42), Margin = new Padding(10, 4, 0, 0) };
        AppTheme.StyleSecondaryButton(btnOpenDir, 10f);
        btnOpenDir.Click += (_, _) =>
        {
            var dir = SqliteConnectionFactory.GetDefaultBackupDirectory();
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        };

        flow.Controls.Add(btnBackup);
        flow.Controls.Add(btnRestore);
        flow.Controls.Add(btnOpenDir);

        card.Controls.Add(flow);
        card.Controls.Add(lblInfo);
        tab.Controls.Add(card);
        return tab;
    }

    private static void AddTableField(TableLayoutPanel table, string label, Control ctrl, int col, int row)
    {
        var p = new Panel { Dock = DockStyle.Fill, Height = 64, Padding = new Padding(8, 2, 8, 6) };
        ctrl.Dock = DockStyle.Top;
        p.Controls.Add(ctrl);
        p.Controls.Add(new Label
        {
            Text = label,
            Font = AppTheme.FontBold(9f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        });
        table.Controls.Add(p, col, row);
    }

    public void RefreshData()
    {
        _services.RefreshSettings();
        var s = _services.CurrentSettings;

        _txtPharmacyName.Text = s.PharmacyName;
        _txtPhone.Text = s.Phone;
        _txtAddress.Text = s.Address;
        _txtCurrency.Text = s.CurrencySymbol;
        _txtFooter.Text = s.ReceiptFooter;
        _cmbPaperFormat.SelectedIndex = s.PrinterFormat == PrinterFormats.A5 ? 1 : 0;

        _cmbPrinter.Items.Clear();
        _cmbPrinter.Items.Add("(طابعة ويندوز الافتراضية تلقائياً)");
        foreach (string p in PrinterSettings.InstalledPrinters) _cmbPrinter.Items.Add(p);
        var idx = string.IsNullOrWhiteSpace(s.PrinterName) ? 0 : _cmbPrinter.Items.IndexOf(s.PrinterName);
        _cmbPrinter.SelectedIndex = idx >= 0 ? idx : 0;

        _txtCloudUrl.Text = s.CloudBaseUrl;
        _txtCloudToken.Text = s.CloudApiToken;
        _chkSyncEnabled.Checked = s.SyncEnabled;

        RefreshSyncOutbox();
        RefreshUsers();
    }

    private void RefreshSyncOutbox()
    {
        var state = _services.Settings.GetSyncState();
        var (pending, dead, synced) = _services.SyncRepo.GetOutboxCounts();

        _lblSyncIdentity.Text = $"معرف الصيدلية: {state.PharmacyId}   |   كود الجهاز: {state.DeviceCode}   |   آخر مزامنة ناجحة: {(string.IsNullOrEmpty(state.LastSuccessfulSyncAtUtc) ? "لم تتم بعد" : UtcClock.FormatLocalDateTime(state.LastSuccessfulSyncAtUtc))}";
        _lblSyncStats.Text = $"بانتظار الرفع: {pending}   |   تمت مزامنتها: {synced}   |   مرفوضة نهائياً: {dead}";

        var items = _services.SyncRepo.GetRecentOutboxItems(100);
        _gridOutbox.Rows.Clear();
        foreach (var item in items)
        {
            _gridOutbox.Rows.Add(
                item.SeqNo,
                ArabicAggregate(item.AggregateType),
                ArabicOperation(item.Operation),
                ArabicOutboxStatus(item.Status),
                item.RetryCount,
                UtcClock.FormatLocalDateTime(item.CreatedAtUtc),
                item.LastError ?? "-");
        }
    }

    private void RefreshUsers()
    {
        _users = _services.Users.GetAll(includeInactive: true);
        _gridUsers.Rows.Clear();
        foreach (var u in _users)
        {
            _gridUsers.Rows.Add(
                u.Id,
                u.Username,
                u.FullName,
                u.Role == UserRoles.Admin ? "مدير (صلاحية كاملة)" : "كاشير / صيدلي",
                u.IsActive ? "نشط" : "معطل");
        }
    }

    private void SaveProfileAndCloudSettings()
    {
        var s = _services.Settings.GetSettings();
        s.PharmacyName = string.IsNullOrWhiteSpace(_txtPharmacyName.Text) ? "صيدلية الشفاء" : _txtPharmacyName.Text.Trim();
        s.Phone = _txtPhone.Text.Trim();
        s.Address = _txtAddress.Text.Trim();
        s.CurrencySymbol = string.IsNullOrWhiteSpace(_txtCurrency.Text) ? "ج.م" : _txtCurrency.Text.Trim();
        s.ReceiptFooter = _txtFooter.Text.Trim();
        s.PrinterFormat = _cmbPaperFormat.SelectedIndex == 1 ? PrinterFormats.A5 : PrinterFormats.Thermal80mm;
        s.PrinterName = _cmbPrinter.SelectedIndex <= 0 ? string.Empty : (_cmbPrinter.SelectedItem?.ToString() ?? string.Empty);
        s.CloudBaseUrl = _txtCloudUrl.Text.Trim();
        s.CloudApiToken = _txtCloudToken.Text.Trim();
        s.SyncEnabled = _chkSyncEnabled.Checked;

        _services.Settings.SaveSettings(s);
        _services.RefreshSettings();
        _services.SyncCoordinator.NotifyLocalChange();
        _onSettingsSaved();
        RefreshSyncOutbox();

        KryptonMessageBox.Show(this, "تم حفظ الإعدادات بنجاح.", "تم الحفظ",
            KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
    }

    private void ApplyPairingToken()
    {
        if (!_services.Settings.TryApplyPairingToken(_txtPairingToken.Text, out var err))
        {
            KryptonMessageBox.Show(this, err, "خطأ في رمز الربط", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }

        _txtPairingToken.Clear();
        RefreshData();
        _services.SyncCoordinator.NotifyLocalChange();
        KryptonMessageBox.Show(this, "تم تفعيل الربط السحابي بنجاح! ستبدأ المزامنة تلقائياً عند توفر الإنترنت.",
            "تم الربط", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
    }

    private void OpenAddUserDialog()
    {
        using var dlg = new KryptonForm
        {
            Text = "إضافة مستخدم جديد",
            Size = new Size(420, 390),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent
        };
        AppTheme.ConfigureRtlForm(dlg);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(22, 14, 22, 10) };
        var txtUser = new KryptonTextBox { Dock = DockStyle.Top }; AppTheme.StyleTextBox(txtUser);
        var txtFull = new KryptonTextBox { Dock = DockStyle.Top }; AppTheme.StyleTextBox(txtFull);
        var txtPass = new KryptonTextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true }; AppTheme.StyleTextBox(txtPass);
        var cmbRole = new KryptonComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        cmbRole.Items.AddRange(["كاشير / صيدلي (نقطة البيع والمخزون)", "مدير النظام (كامل الصلاحيات)"]);
        cmbRole.SelectedIndex = 0;

        void AddRow(string lbl, Control c)
        {
            var p = new Panel { Dock = DockStyle.Top, Height = 58 };
            p.Controls.Add(c);
            p.Controls.Add(new Label { Text = lbl, Font = AppTheme.FontBold(9f), Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.MiddleRight });
            body.Controls.Add(p);
            p.BringToFront();
        }

        AddRow("اسم المستخدم (للدخول) *", txtUser);
        AddRow("الاسم الكامل *", txtFull);
        AddRow("كلمة المرور *", txtPass);
        AddRow("الصلاحية", cmbRole);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.White, Padding = new Padding(22, 8, 22, 10) };
        var btnSave = new KryptonButton { Text = "حفظ المستخدم", Dock = DockStyle.Right, Width = 140 };
        AppTheme.StylePrimaryButton(btnSave, 9.5f);
        btnSave.Click += (_, _) =>
        {
            try
            {
                var role = cmbRole.SelectedIndex == 1 ? UserRoles.Admin : UserRoles.Cashier;
                _services.Users.Create(txtUser.Text, txtPass.Text, txtFull.Text, role);
                _services.SyncCoordinator.NotifyLocalChange();
                dlg.DialogResult = DialogResult.OK;
                dlg.Close();
            }
            catch (Exception ex)
            {
                KryptonMessageBox.Show(dlg, ex.Message, "خطأ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
            }
        };

        var btnCancel = new KryptonButton { Text = "إلغاء", Dock = DockStyle.Left, Width = 90 };
        AppTheme.StyleSecondaryButton(btnCancel, 9.5f);
        btnCancel.Click += (_, _) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };

        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);
        dlg.Controls.Add(body);
        dlg.Controls.Add(footer);
        dlg.AcceptButton = btnSave;

        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) RefreshUsers();
    }

    private void ToggleSelectedUser()
    {
        if (_gridUsers.SelectedRows.Count == 0) return;
        var id = _gridUsers.SelectedRows[0].Cells["Id"].Value?.ToString();
        var user = _users.FirstOrDefault(u => u.Id == id);
        if (user is null) return;
        if (user.Id == _services.CurrentUser?.Id)
        {
            KryptonMessageBox.Show(this, "لا يمكنك تعطيل حسابك الحالي أثناء تسجيل الدخول.", "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }

        _services.Users.Update(user.Id, user.FullName, user.Role, !user.IsActive);
        _services.SyncCoordinator.NotifyLocalChange();
        RefreshUsers();
    }

    private void ResetSelectedUserPassword()
    {
        if (_gridUsers.SelectedRows.Count == 0) return;
        var id = _gridUsers.SelectedRows[0].Cells["Id"].Value?.ToString();
        var user = _users.FirstOrDefault(u => u.Id == id);
        if (user is null) return;

        using var dlg = new KryptonForm
        {
            Text = $"تغيير كلمة مرور: {user.FullName}",
            Size = new Size(380, 210),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent
        };
        AppTheme.ConfigureRtlForm(dlg);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(22, 16, 22, 10) };
        var txtPass = new KryptonTextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true };
        AppTheme.StyleTextBox(txtPass);
        body.Controls.Add(txtPass);
        body.Controls.Add(new Label { Text = "كلمة المرور الجديدة", Font = AppTheme.FontBold(9.5f), Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.MiddleRight });

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Color.White, Padding = new Padding(22, 8, 22, 10) };
        var btnOk = new KryptonButton { Text = "تحديث", Dock = DockStyle.Right, Width = 110 };
        AppTheme.StylePrimaryButton(btnOk, 9.5f);
        btnOk.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(txtPass.Text)) return;
            _services.Users.Update(user.Id, user.FullName, user.Role, user.IsActive, txtPass.Text);
            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        };
        footer.Controls.Add(btnOk);
        dlg.Controls.Add(body);
        dlg.Controls.Add(footer);
        dlg.AcceptButton = btnOk;

        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            KryptonMessageBox.Show(this, "تم تغيير كلمة المرور بنجاح.", "تم", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
        }
    }

    private void CreateManualBackup()
    {
        using var sfd = new SaveFileDialog
        {
            Filter = "ملف قاعدة البيانات (*.db)|*.db",
            FileName = $"pharmacy_backup_{DateTime.Now:yyyyMMdd_HHmm}.db",
            Title = "حفظ نسخة احتياطية من قاعدة البيانات"
        };
        if (sfd.ShowDialog(FindForm()) != DialogResult.OK) return;

        try
        {
            _services.BackupService.CreateBackup(sfd.FileName);
            KryptonMessageBox.Show(this, "تم إنشاء النسخة الاحتياطية بنجاح.", "تم", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "خطأ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
    }

    private void RestoreManualBackup()
    {
        using var ofd = new OpenFileDialog
        {
            Filter = "ملف قاعدة البيانات (*.db)|*.db",
            Title = "اختر ملف النسخة الاحتياطية للاستعادة"
        };
        if (ofd.ShowDialog(FindForm()) != DialogResult.OK) return;

        if (KryptonMessageBox.Show(this,
            "سيتم استبدال قاعدة البيانات الحالية بالنسخة المختارة. هل أنت متأكد من المتابعة؟",
            "تأكيد الاستعادة", KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        try
        {
            _services.BackupService.RestoreBackup(ofd.FileName);
            RefreshData();
            _onSettingsSaved();
            KryptonMessageBox.Show(this, "تمت استعادة النسخة الاحتياطية بنجاح.", "تم", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            KryptonMessageBox.Show(this, ex.Message, "خطأ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
    }

    private static string ArabicAggregate(string value) => value switch
    {
        SyncAggregateTypes.Medicine => "دواء",
        SyncAggregateTypes.MedicineBatch => "تشغيلة",
        SyncAggregateTypes.Supplier => "مورد",
        SyncAggregateTypes.Sale => "بيع",
        SyncAggregateTypes.Purchase => "مشتريات",
        SyncAggregateTypes.StockMovement => "حركة مخزون",
        SyncAggregateTypes.User => "مستخدم",
        SyncAggregateTypes.AppSettings => "إعدادات",
        _ => value
    };

    private static string ArabicOperation(string value) => value switch
    {
        SyncOperations.Append => "إضافة",
        SyncOperations.Upsert => "تحديث",
        SyncOperations.Delete => "حذف",
        _ => value
    };

    private static string ArabicOutboxStatus(string value) => value switch
    {
        SyncOutboxStatus.Pending => "بانتظار الرفع",
        SyncOutboxStatus.InFlight => "قيد الرفع",
        SyncOutboxStatus.Synced => "تمت المزامنة",
        SyncOutboxStatus.DeadLetter => "مرفوضة",
        _ => value
    };
}
