using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class MainForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Dictionary<string, SidebarNavItem> _navItems = new();
    private readonly Dictionary<string, UserControl> _screens = new();
    private readonly Panel _contentHost;
    private Label _lblPharmacyName = null!;
    private Label _lblPageTitle = null!;
    private Label _lblPageSubtitle = null!;
    private Label _lblUserName = null!;
    private Label _lblUserRole = null!;
    private Label _lblDate = null!;
    private Label _lblStatus = null!;
    private Label _lblDatabase = null!;
    private Panel _header = null!;
    private Panel _helpHost = null!;
    private Panel _profileHost = null!;
    private Panel _titleHost = null!;
    private Panel _statusBar = null!;
    private KryptonButton _btnHelp = null!;
    private readonly ToolTip _statusTip = new() { ShowAlways = true };
    private int _statusPending;
    private readonly System.Windows.Forms.Timer _clockTimer;
    private string _activeKey = "dashboard";

    public bool LoggedOut { get; private set; }

    public MainForm(AppServices services)
    {
        _services = services;
        var pharmacyName = PharmacyName();

        Text = $"{pharmacyName} - نظام إدارة الصيدلية";
        Size = new Size(1360, 840);
        MinimumSize = new Size(1100, 700);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        KeyPreview = true;
        RightToLeft = RightToLeft.Yes;
        // Keep Arabic text direction without mirroring docks. Krypton’s client panel
        // paints over controls when RightToLeftLayout pushes them outside the window.
        RightToLeftLayout = false;
        Font = AppTheme.FontRegular(10f);
        BackColor = AppTheme.CanvasBg;
        PaletteMode = PaletteMode.Microsoft365Blue;

        var sidebar = BuildSidebar(pharmacyName);
        var header = BuildHeader();
        var status = BuildStatusBar();

        _contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(AppTheme.SpaceMd)
        };

        var workspace = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg };
        workspace.Controls.Add(_contentHost);
        workspace.Controls.Add(header);
        workspace.Controls.Add(status);

        // KryptonForm keeps an internal panel above the client area. Dock children inside it
        // so the panel cannot cover the workspace.
        var host = InternalPanel ?? (Control)this;
        host.Controls.Add(workspace);
        host.Controls.Add(sidebar);

        _services.SyncCoordinator.StatusChanged += OnSyncStatusChanged;
        UpdateSyncStatus(_services.SyncCoordinator.GetCurrentStatus());

        _clockTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        _clockTimer.Tick += (_, _) => _lblDate.Text = FormatToday();
        _clockTimer.Start();
        _lblDate.Text = FormatToday();

        NavigateTo("dashboard");
        AppTheme.PolishText(this);
        LayoutChrome();
    }

    private Panel BuildSidebar(string pharmacyName)
    {
        var sidebar = new Panel
        {
            Dock = DockStyle.Right,
            Width = 300,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(12, 18, 12, 12)
        };

        var brand = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = AppTheme.SidebarBg };
        var mark = new PharmacyMark
        {
            Size = new Size(42, 42),
            Location = new Point(188, 8),
            BackColor = AppTheme.SidebarBg
        };
        brand.Resize += (_, _) =>
            mark.Location = new Point(Math.Max(8, brand.ClientSize.Width - 50), 8);
        _lblPharmacyName = new Label
        {
            Text = pharmacyName,
            Font = AppTheme.FontHeading(14f),
            ForeColor = Color.White,
            Dock = DockStyle.Top,
            Padding = new Padding(8, 2, 56, 2),
            TextAlign = ContentAlignment.MiddleRight
        };
        _lblPharmacyName.Height = _lblPharmacyName.Font.Height + 8;
        var brandSubtitle = new Label
        {
            Text = "نظام إدارة الصيدلية",
            Font = AppTheme.FontRegular(11f),
            ForeColor = AppTheme.SidebarMuted,
            Dock = DockStyle.Top,
            Padding = new Padding(8, 0, 56, 2),
            TextAlign = ContentAlignment.MiddleRight
        };
        brandSubtitle.Height = brandSubtitle.Font.Height + 6;
        brand.Height = _lblPharmacyName.Height + brandSubtitle.Height + 28;
        brand.Controls.Add(brandSubtitle);
        brand.Controls.Add(_lblPharmacyName);
        brand.Controls.Add(mark);

        var nav = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.SidebarBg, Padding = new Padding(0, 12, 0, 0) };
        var isAdmin = _services.CurrentUser?.Role == UserRoles.Admin;
        AddNav(nav, "settings", "\uE713", "الإعدادات", isAdmin);
        AddNav(nav, "reports", "\uE9D2", "التقارير", isAdmin);
        AddNav(nav, "suppliers", "\uE716", "الموردون", isAdmin);
        AddNav(nav, "purchases", "\uE7B8", "المشتريات", isAdmin);
        AddNav(nav, "customers", "\uE77B", "العملاء", true);
        AddNav(nav, "inventory", "\uE8F1", "المخزون", true);
        AddNav(nav, "pos", "\uE7BF", "نقطة البيع", true);
        AddNav(nav, "dashboard", "\uE80F", "لوحة التحكم", true);

        var logout = new SidebarNavItem
        {
            Dock = DockStyle.Bottom,
            Glyph = "\uE7E8",
            Label = "تسجيل الخروج",
            RightToLeft = RightToLeft.Yes
        };
        logout.Click += (_, _) =>
        {
            LoggedOut = true;
            Close();
        };

        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(logout);
        sidebar.Controls.Add(brand);
        return sidebar;
    }

    private Panel BuildHeader()
    {
        _header = new Panel
        {
            Dock = DockStyle.Top,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        _header.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, _header.Height - 1, _header.Width, _header.Height - 1);
        };

        _titleHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, RightToLeft = RightToLeft.No };
        _lblPageTitle = new Label
        {
            Text = "لوحة التحكم",
            Font = AppTheme.FontHeading(16f),
            ForeColor = AppTheme.TextPrimary,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblPageTitle.Height = _lblPageTitle.Font.Height + 8;
        _lblPageSubtitle = new Label
        {
            Text = "ملخص تشغيل الصيدلية",
            Font = AppTheme.FontRegular(11f),
            ForeColor = AppTheme.TextMuted,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblPageSubtitle.Height = _lblPageSubtitle.Font.Height + 6;
        _titleHost.Controls.Add(_lblPageTitle);
        _titleHost.Controls.Add(_lblPageSubtitle);

        _profileHost = new Panel { Dock = DockStyle.Right, BackColor = Color.White, RightToLeft = RightToLeft.No };
        _lblDate = new Label
        {
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextMuted,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblDate.Height = _lblDate.Font.Height + 4;
        _lblUserRole = new Label
        {
            Text = _services.CurrentUser?.Role == UserRoles.Admin ? "مدير النظام" : "كاشير",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblUserRole.Height = _lblUserRole.Font.Height + 4;
        _lblUserName = new Label
        {
            Text = _services.CurrentUser?.FullName ?? "مستخدم",
            Font = AppTheme.FontBold(12f),
            ForeColor = AppTheme.TextPrimary,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblUserName.Height = _lblUserName.Font.Height + 6;
        _profileHost.Controls.Add(_lblUserName);
        _profileHost.Controls.Add(_lblUserRole);
        _profileHost.Controls.Add(_lblDate);

        _btnHelp = new KryptonButton { Text = "مساعدة" };
        AppTheme.StyleSecondaryButton(_btnHelp, 10.5f);
        _btnHelp.Click += (_, _) => ShowHelp();
        _helpHost = new Panel
        {
            Dock = DockStyle.Left,
            Width = _btnHelp.Width + 24,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _helpHost.Controls.Add(_btnHelp);

        _header.Controls.Add(_titleHost);
        _header.Controls.Add(_profileHost);
        _header.Controls.Add(_helpHost);
        var block = Math.Max(_lblPageTitle.Height + _lblPageSubtitle.Height, _lblUserName.Height + _lblUserRole.Height + _lblDate.Height);
        _header.Height = Math.Max(block, _btnHelp.Height) + _header.Padding.Vertical + 8;
        _header.Resize += (_, _) => LayoutChrome();
        _btnHelp.SizeChanged += (_, _) => LayoutChrome();
        return _header;
    }

    private Panel BuildStatusBar()
    {
        _statusBar = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var font = AppTheme.FontRegular(10.5f);
        _statusBar.Height = font.Height + 18;
        _statusBar.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _statusBar.Width, 0);
        };
        _lblStatus = new Label
        {
            Text = "جاهز بانتظار البيع",
            Font = font,
            ForeColor = AppTheme.PrimaryDark,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblDatabase = new Label
        {
            Text = "قاعدة البيانات متصلة",
            Font = font,
            ForeColor = AppTheme.TextMuted,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = false,
            Padding = new Padding(8, 0, 8, 0)
        };
        _lblStatus.Cursor = Cursors.Hand;
        _lblStatus.Click += (_, _) => OpenPendingSync();
        _statusTip.SetToolTip(_lblStatus, _lblStatus.Text);
        _statusTip.SetToolTip(_lblDatabase, _lblDatabase.Text);
        _statusBar.Controls.Add(_lblStatus);
        _statusBar.Controls.Add(_lblDatabase);
        _statusBar.Resize += (_, _) => LayoutChrome();
        return _statusBar;
    }

    private void LayoutChrome()
    {
        if (_header is null || _statusBar is null || _btnHelp is null)
            return;

        _helpHost.Width = _btnHelp.Width + 24;
        _btnHelp.Left = 12;
        _btnHelp.Top = Math.Max(0, (_helpHost.ClientSize.Height - _btnHelp.Height) / 2);

        var profileText = Math.Max(MeasureLabel(_lblUserName), Math.Max(MeasureLabel(_lblUserRole), MeasureLabel(_lblDate)));
        _profileHost.Width = profileText + 12;
        var profileBlock = _lblUserName.Height + _lblUserRole.Height + _lblDate.Height;
        var profileY = Math.Max(0, (_profileHost.ClientSize.Height - profileBlock) / 2);
        var profileW = _profileHost.ClientSize.Width;
        _lblUserName.SetBounds(0, profileY, profileW, _lblUserName.Height);
        _lblUserRole.SetBounds(0, profileY + _lblUserName.Height, profileW, _lblUserRole.Height);
        _lblDate.SetBounds(0, profileY + _lblUserName.Height + _lblUserRole.Height, profileW, _lblDate.Height);

        var titleBlock = _lblPageTitle.Height + _lblPageSubtitle.Height;
        var titleY = Math.Max(0, (_titleHost.ClientSize.Height - titleBlock) / 2);
        var titleW = Math.Max(80, _titleHost.ClientSize.Width);
        _lblPageTitle.SetBounds(0, titleY, titleW, _lblPageTitle.Height);
        _lblPageSubtitle.SetBounds(0, titleY + _lblPageTitle.Height, titleW, _lblPageSubtitle.Height);

        var dbWidth = MeasureLabel(_lblDatabase) + 8;
        var barH = _statusBar.ClientSize.Height;
        _lblDatabase.SetBounds(12, 0, dbWidth, barH);
        var statusX = _lblDatabase.Right + 16;
        _lblStatus.SetBounds(statusX, 0, Math.Max(48, _statusBar.ClientSize.Width - statusX - 12), barH);
    }

    private static int MeasureLabel(Label label)
    {
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        return TextRenderer.MeasureText(label.Text, label.Font, new Size(int.MaxValue, int.MaxValue), flags).Width
            + label.Padding.Horizontal + 8;
    }

    private void AddNav(Panel parent, string key, string glyph, string label, bool visible)
    {
        if (!visible) return;
        var item = new SidebarNavItem
        {
            Dock = DockStyle.Top,
            Glyph = glyph,
            Label = label,
            RightToLeft = RightToLeft.Yes,
            Tag = key,
            AccessibleName = label,
            Name = $"nav_{key}"
        };
        item.Click += (_, _) => NavigateTo(key);
        parent.Controls.Add(item);
        item.BringToFront();
        _navItems[key] = item;
    }

    public void NavigateTo(string key)
    {
        if (!_navItems.ContainsKey(key)) return;
        if (key != _activeKey
            && _activeKey == "settings"
            && _screens.TryGetValue("settings", out var current)
            && current is SettingsControl settings
            && settings.HasUnsavedChanges)
        {
            var answer = KryptonMessageBox.Show(this,
                "توجد تغييرات غير محفوظة في الإعدادات. مغادرة الشاشة تُبقي آخر نسخة محفوظة عند العودة. هل تريد المتابعة؟",
                "تغييرات غير محفوظة",
                KryptonMessageBoxButtons.YesNo,
                KryptonMessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
                return;
        }

        _activeKey = key;
        foreach (var item in _navItems.Values)
        {
            item.Active = item.Tag as string == key;
            item.Invalidate();
        }

        (_lblPageTitle.Text, _lblPageSubtitle.Text) = key switch
        {
            "dashboard" => ("لوحة التحكم", "ملخص تشغيل الصيدلية"),
            "pos" => ("نقطة البيع", "مسح الباركود أو البحث عن الدواء"),
            "inventory" => ("المخزون", "الأدوية والتشغيلات والصلاحية"),
            "purchases" => ("المشتريات", "فواتير الشراء وتوريد المخزون"),
            "customers" => ("العملاء", "حسابات العملاء والديون والدفعات"),
            "suppliers" => ("الموردون", "حسابات الموردين والمستحقات والدفعات"),
            "reports" => ("التقارير", "المبيعات والمشتريات والأرباح"),
            "settings" => ("الإعدادات", "الصيدلية والمزامنة والنسخ الاحتياطي"),
            _ => ("لوحة التحكم", "ملخص تشغيل الصيدلية")
        };
        var titleSize = key == "settings" ? 18f : 16f;
        _lblPageTitle.Font = AppTheme.FontHeading(titleSize);
        _lblPageTitle.Height = _lblPageTitle.Font.Height + 6;
        _lblPageSubtitle.Height = _lblPageSubtitle.Font.Height + 4;
        var chrome = Math.Max(_lblPageTitle.Height + _lblPageSubtitle.Height, _lblUserName.Height + _lblUserRole.Height + _lblDate.Height);
        _header.Height = Math.Max(chrome, _btnHelp.Height) + _header.Padding.Vertical + 4;
        LayoutChrome();

        var screenKey = key;
        if (!_screens.TryGetValue(screenKey, out var screen))
        {
            screen = screenKey switch
            {
                "dashboard" => new DashboardControl(_services),
                "pos" => new PosControl(_services),
                "inventory" => new InventoryControl(_services),
                "purchases" => new PurchasesControl(_services),
                "suppliers" => new SuppliersControl(_services),
                "customers" => new CustomersControl(_services),
                "reports" => new ReportsControl(_services),
                "settings" => new SettingsControl(_services, RefreshBrandHeader),
                _ => new DashboardControl(_services)
            };
            screen.Dock = DockStyle.Fill;
            _screens[screenKey] = screen;
        }

        _contentHost.SuspendLayout();
        _contentHost.Controls.Clear();
        _contentHost.Controls.Add(screen);
        _contentHost.ResumeLayout();

        AppTheme.PolishText(screen);
        if (screen is IRefreshableScreen refreshable)
            refreshable.RefreshData();
    }

    private void RefreshBrandHeader()
    {
        var name = PharmacyName();
        _lblPharmacyName.Text = name;
        Text = $"{name} - نظام إدارة الصيدلية";
    }

    private string PharmacyName() =>
        string.IsNullOrWhiteSpace(_services.CurrentSettings.PharmacyName)
            ? "صيدلية الشفاء"
            : _services.CurrentSettings.PharmacyName;

    private void ShowHelp()
    {
        KryptonMessageBox.Show(this,
            $"{PharmacyName()}\nنظام إدارة الصيدلية\n\nامسح الباركود أو ابحث عن الدواء في نقطة البيع.\nالمشتريات تحدّث المخزون، والتقارير تغطي أي فترة.\nالتطبيق يعمل دون إنترنت ويُزامن العمليات عند عودة الاتصال.",
            "مساعدة",
            KryptonMessageBoxButtons.OK,
            KryptonMessageBoxIcon.Information);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_activeKey == "pos" && _screens.TryGetValue("pos", out var ctrl) && ctrl is PosControl pos)
        {
            if (pos.HandleShortcut(keyData))
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void OnSyncStatusChanged(SyncStatusSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => UpdateSyncStatus(snapshot)); }
        catch { /* closing */ }
    }

    private void UpdateSyncStatus(SyncStatusSnapshot s)
    {
        string text;
        Color color;
        if (s.IsSyncing)
        {
            text = s.PendingCount > 0
                ? $"جارٍ المزامنة. عمليات بانتظار الرفع: {s.PendingCount}"
                : "جارٍ المزامنة";
            color = AppTheme.Info;
        }
        else if (!s.IsOnline)
        {
            text = $"غير متصل. عمليات بانتظار المزامنة: {s.PendingCount}";
            color = AppTheme.Warning;
        }
        else if (s.PendingCount == 0 && s.DeadLetterCount == 0)
        {
            text = "جاهز بانتظار البيع";
            color = AppTheme.PrimaryDark;
        }
        else if (s.DeadLetterCount > 0)
        {
            text = $"جاهز. بانتظار الرفع: {s.PendingCount}. متعثرة: {s.DeadLetterCount}";
            color = AppTheme.PrimaryDark;
        }
        else
        {
            text = $"جاهز. عمليات بانتظار الرفع: {s.PendingCount} — انقر لفتح المزامنة";
            color = AppTheme.PrimaryDark;
        }

        _statusPending = s.PendingCount + s.DeadLetterCount;
        if (_statusPending > 0 && !s.IsSyncing && text.Contains("بانتظار", StringComparison.Ordinal) && !text.Contains("انقر", StringComparison.Ordinal))
            text += " — انقر لفتح المزامنة";

        _lblStatus.Text = text;
        _lblStatus.ForeColor = color;
        _lblStatus.AutoEllipsis = false;
        _lblStatus.Cursor = _statusPending > 0 ? Cursors.Hand : Cursors.Default;
        _statusTip.SetToolTip(_lblStatus, _statusPending > 0 ? text + "\nيفتح تبويب المزامنة داخل الإعدادات." : text);
        LayoutChrome();
    }

    private void OpenPendingSync()
    {
        if (_statusPending <= 0)
            return;
        if (_activeKey != "settings")
            NavigateTo("settings");
        if (_activeKey == "settings"
            && _screens.TryGetValue("settings", out var screen)
            && screen is SettingsControl settings)
            settings.ShowSyncTab();
    }

    private static string FormatToday() =>
        DateTime.Now.ToString("dddd  yyyy/MM/dd", CultureInfo.GetCultureInfo("ar-EG"));

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _clockTimer.Stop();
        _clockTimer.Dispose();
        _services.SyncCoordinator.StatusChanged -= OnSyncStatusChanged;
        base.OnFormClosed(e);
    }
}
