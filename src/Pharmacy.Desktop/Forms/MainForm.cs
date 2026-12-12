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
        RightToLeftLayout = true;
        Font = AppTheme.FontRegular(10f);
        BackColor = AppTheme.CanvasBg;
        PaletteMode = PaletteMode.Office2010Silver;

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

        Controls.Add(workspace);
        Controls.Add(sidebar);

        _services.SyncCoordinator.StatusChanged += OnSyncStatusChanged;
        UpdateSyncStatus(_services.SyncCoordinator.GetCurrentStatus());

        _clockTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        _clockTimer.Tick += (_, _) => _lblDate.Text = FormatToday();
        _clockTimer.Start();
        _lblDate.Text = FormatToday();

        NavigateTo("dashboard");
    }

    private Panel BuildSidebar(string pharmacyName)
    {
        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 260,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(12, 18, 12, 12)
        };

        var brand = new Panel { Dock = DockStyle.Top, Height = 84, BackColor = AppTheme.SidebarBg };
        _lblPharmacyName = new Label
        {
            Text = pharmacyName,
            Font = AppTheme.FontHeading(16f),
            ForeColor = Color.White,
            Dock = DockStyle.Top,
            Height = 36,
            TextAlign = ContentAlignment.MiddleRight
        };
        brand.Controls.Add(new Label
        {
            Text = "نظام إدارة الصيدلية",
            Font = AppTheme.FontRegular(9f),
            ForeColor = AppTheme.SidebarMuted,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        });
        brand.Controls.Add(_lblPharmacyName);

        var nav = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.SidebarBg, Padding = new Padding(0, 12, 0, 0) };
        var isAdmin = _services.CurrentUser?.Role == UserRoles.Admin;
        AddNav(nav, "settings", "\uE713", "الإعدادات", isAdmin);
        AddNav(nav, "reports", "\uE9D2", "التقارير", isAdmin);
        AddNav(nav, "suppliers", "\uE716", "الموردون", isAdmin);
        AddNav(nav, "purchases", "\uE7B8", "المشتريات", isAdmin);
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
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 78,
            BackColor = Color.White,
            Padding = new Padding(20, 12, 20, 10)
        };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var titles = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        _lblPageTitle = new Label
        {
            Text = "لوحة التحكم",
            Font = AppTheme.FontHeading(18f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 32,
            TextAlign = ContentAlignment.MiddleRight
        };
        _lblPageSubtitle = new Label
        {
            Text = "ملخص تشغيل الصيدلية",
            Font = AppTheme.FontRegular(9.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        };
        titles.Controls.Add(_lblPageSubtitle);
        titles.Controls.Add(_lblPageTitle);

        var profile = new Panel { Dock = DockStyle.Right, Width = 280, BackColor = Color.White };
        _lblDate = new Label
        {
            Font = AppTheme.FontRegular(9f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = 20,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _lblUserRole = new Label
        {
            Text = _services.CurrentUser?.Role == UserRoles.Admin ? "مدير النظام" : "كاشير",
            Font = AppTheme.FontRegular(8.5f),
            ForeColor = AppTheme.PrimaryDark,
            Dock = DockStyle.Top,
            Height = 18,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _lblUserName = new Label
        {
            Text = _services.CurrentUser?.FullName ?? "مستخدم",
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var help = new KryptonButton
        {
            Text = "مساعدة",
            Dock = DockStyle.Left,
            Width = 78,
            Height = 32
        };
        AppTheme.StyleSecondaryButton(help, 9f);
        help.Click += (_, _) => ShowHelp();
        profile.Controls.Add(_lblDate);
        profile.Controls.Add(_lblUserRole);
        profile.Controls.Add(_lblUserName);
        profile.Controls.Add(help);

        header.Controls.Add(titles);
        header.Controls.Add(profile);
        return header;
    }

    private Panel BuildStatusBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            BackColor = Color.White,
            Padding = new Padding(16, 0, 16, 0)
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };
        _lblStatus = new Label
        {
            Text = "جاهز",
            Font = AppTheme.FontRegular(8.5f),
            ForeColor = AppTheme.PrimaryDark,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight
        };
        var db = new Label
        {
            Text = "قاعدة البيانات متصلة",
            Font = AppTheme.FontRegular(8.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Left,
            Width = 180,
            TextAlign = ContentAlignment.MiddleLeft
        };
        bar.Controls.Add(_lblStatus);
        bar.Controls.Add(db);
        return bar;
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
            Tag = key
        };
        item.Click += (_, _) => NavigateTo(key);
        parent.Controls.Add(item);
        item.BringToFront();
        _navItems[key] = item;
    }

    public void NavigateTo(string key)
    {
        if (!_navItems.ContainsKey(key)) return;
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
            "suppliers" => ("الموردون", "الموردون ضمن شاشة المشتريات الحالية"),
            "reports" => ("التقارير", "المبيعات والمشتريات والأرباح"),
            "settings" => ("الإعدادات", "الصيدلية والمزامنة والنسخ الاحتياطي"),
            _ => ("لوحة التحكم", "ملخص تشغيل الصيدلية")
        };

        var screenKey = key == "suppliers" ? "purchases" : key;
        if (!_screens.TryGetValue(screenKey, out var screen))
        {
            screen = screenKey switch
            {
                "dashboard" => new DashboardControl(_services),
                "pos" => new PosControl(_services),
                "inventory" => new InventoryControl(_services),
                "purchases" => new PurchasesControl(_services),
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
        if (s.IsSyncing)
        {
            _lblStatus.Text = $"جارٍ المزامنة...  بانتظار الرفع {s.PendingCount}";
            _lblStatus.ForeColor = AppTheme.Info;
            return;
        }

        if (!s.IsOnline)
        {
            _lblStatus.Text = $"غير متصل. {s.PendingCount} عملية بانتظار المزامنة";
            _lblStatus.ForeColor = AppTheme.Warning;
            return;
        }

        _lblStatus.Text = s.PendingCount == 0 && s.DeadLetterCount == 0
            ? "جاهز. المزامنة محدّثة"
            : $"جاهز. بانتظار الرفع {s.PendingCount}";
        _lblStatus.ForeColor = AppTheme.PrimaryDark;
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
