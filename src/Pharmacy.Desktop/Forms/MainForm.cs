using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed partial class MainForm : Form
{
    private readonly AppServices _services;
    private readonly Dictionary<string, SidebarNavItem> _navItems = new();
    private readonly Dictionary<string, SidebarNavSection> _navSections = new();
    private readonly Dictionary<string, bool> _sectionExpanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UserControl> _screens = new();
    private FlowLayoutPanel _navPanel = null!;
    private KryptonTextBox _txtNavSearch = null!;
    private Label _lblNavEmpty = null!;
    private Panel _navPinnedDivider = null!;
    private bool _expandSectionOnNavigate;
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
    private NotificationBell _bell = null!;
    private NotificationSnapshot? _notifications;
    private NotificationPopup? _notificationPopup;
    /// <summary>A clicked Windows alert that waits until the open dialog is closed.</summary>
    private Action? _pendingAlert;
    private Panel _sidebar = null!;
    private Panel _navClip = null!;
    private SidebarScrollBar _navScroll = null!;
    private readonly Dictionary<string, ToolStripMenuItem> _menuItems = new();
    private readonly List<ToolStripMenuItem> _menuGroups = [];
    private ShellIconButton _btnSidebarToggle = null!;
    private ShellIconButton _btnMaximize = null!;
    private ToolStripMenuItem _menuToggleSidebar = null!;
    private readonly ToolTip _statusTip = new() { ShowAlways = true };
    private int _statusPending;
    private readonly System.Windows.Forms.Timer _clockTimer;
    private string _activeKey = "dashboard";

    public bool LoggedOut { get; private set; }

    public const string DemoBannerText = "وضع تجريبي (DEMO) - البيانات غير حقيقية";
    private Panel? _demoBanner;
    public bool DemoBannerVisible => _demoBanner is { Visible: true };

    public MainForm(AppServices services)
    {
        _services = services;
        var pharmacyName = PharmacyName();

        Text = $"{pharmacyName} - نظام إدارة الصيدلية";
        // Restored size must fit the work area so "restore" never runs under the taskbar or off-screen.
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(1100, work.Width), Math.Min(700, work.Height));
        Size = new Size(Math.Min(1360, work.Width - 40), Math.Min(840, work.Height - 40));
        StartPosition = FormStartPosition.CenterScreen;
        // Custom merged title bar replaces the OS/Krypton caption.
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        WindowState = FormWindowState.Maximized;
        KeyPreview = true;
        RightToLeft = RightToLeft.Yes;
        // Keep Arabic text direction without mirroring docks. Krypton’s client panel
        // paints over controls when RightToLeftLayout pushes them outside the window.
        RightToLeftLayout = false;
        Font = AppTheme.FontRegular(10f);
        BackColor = AppTheme.CanvasBg;

        var sidebar = BuildSidebar(pharmacyName);
        _sidebar = sidebar;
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

        var menuBar = BuildMenuBar();
        var titleBar = BuildTitleBar(menuBar);

        // Title bar added last so it spans the full width.
        Controls.Add(workspace);
        Controls.Add(sidebar);
        if (_services.IsDemo)
        {
            // Docked before the title bar so it sits right under it, across the full width.
            _demoBanner = BuildDemoBanner();
            Controls.Add(_demoBanner);
        }
        Controls.Add(titleBar);
        MainMenuStrip = menuBar;

        _services.SyncCoordinator.StatusChanged += OnSyncStatusChanged;
        _services.Notifications.Changed += OnNotificationsChanged;
        _services.DesktopAlerts.Clicked += OnDesktopAlertClicked;
        UpdateSyncStatus(_services.SyncCoordinator.GetCurrentStatus());

        _clockTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        _clockTimer.Tick += (_, _) => _lblDate.Text = FormatToday();
        _clockTimer.Start();
        _lblDate.Text = FormatToday();

        // Prefer daily home even if All[] starts with admin keys (sidebar visual order).
        var homePreference = new[] { AppNavKeys.Dashboard, AppNavKeys.Pos, AppNavKeys.Customers };
        var home = homePreference.FirstOrDefault(CanOpenNav)
            ?? AppNavKeys.All.Select(x => x.Key).FirstOrDefault(CanOpenNav)
            ?? AppNavKeys.Dashboard;
        NavigateTo(home);
        _expandSectionOnNavigate = true;
        ApplySidebarVisibility(ShellPreferences.IsSidebarHidden(_services.CurrentUser?.Id), persist: false);
        AppTheme.PolishText(this);
        LayoutChrome();
    }

    private Panel BuildSidebar(string pharmacyName)
    {
        const int sidebarW = 316;
        var sidebar = new Panel
        {
            Dock = DockStyle.Right,
            Width = sidebarW,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(10, 16, 10, 12),
            RightToLeft = RightToLeft.No
        };

        var nameFont = AppTheme.FontHeading(14f);
        var subFont = AppTheme.FontRegular(10.5f);
        var nameH = TextRenderer.MeasureText(
            "أبجد",
            nameFont,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height + 6;
        var subH = TextRenderer.MeasureText(
            "أبجد",
            subFont,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height + 4;

        var brand = new Panel
        {
            Dock = DockStyle.Top,
            Height = Math.Max(88, nameH + subH + 36),
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(4, 6, 4, 10),
            RightToLeft = RightToLeft.No
        };

        var mark = new PharmacyMark
        {
            Size = new Size(42, 42),
            BackColor = AppTheme.SidebarBg
        };

        _lblPharmacyName = new Label
        {
            Text = "\u200F" + pharmacyName,
            Font = nameFont,
            ForeColor = Color.White,
            AutoSize = false,
            AutoEllipsis = true,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(4, 0, 8, 0)
        };
        var brandSubtitle = new Label
        {
            Text = "\u200Fنظام إدارة الصيدلية",
            Font = subFont,
            ForeColor = AppTheme.SidebarMuted,
            AutoSize = false,
            AutoEllipsis = false,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(4, 0, 8, 0)
        };

        void LayoutBrand()
        {
            var pad = brand.Padding;
            var markX = Math.Max(pad.Left, brand.ClientSize.Width - pad.Right - mark.Width);
            var markY = pad.Top + Math.Max(0, (nameH + subH - mark.Height) / 2);
            mark.Location = new Point(markX, markY);

            var textW = Math.Max(40, markX - pad.Left - 8);
            _lblPharmacyName.SetBounds(pad.Left, pad.Top, textW, nameH);
            brandSubtitle.SetBounds(pad.Left, pad.Top + nameH, textW, subH);
        }

        brand.Controls.Add(brandSubtitle);
        brand.Controls.Add(_lblPharmacyName);
        brand.Controls.Add(mark);
        brand.Resize += (_, _) => LayoutBrand();
        LayoutBrand();

        _txtNavSearch = new KryptonTextBox
        {
            Dock = DockStyle.Top,
            Name = "nav_search",
            MaxLength = NavSearchMaxLength
        };
        StyleNavSearch(_txtNavSearch);
        _txtNavSearch.CueHint.CueHintText = "ابحث في القائمة";
        _txtNavSearch.RightToLeft = RightToLeft.Yes;
        _txtNavSearch.MaxLength = NavSearchMaxLength;
        _txtNavSearch.TextChanged += (_, _) => ApplyNavLayout();

        var searchBoxH = Math.Max(40, _txtNavSearch.PreferredSize.Height);
        _txtNavSearch.Height = searchBoxH;
        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = searchBoxH + 18,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(4, 4, 4, 14),
            RightToLeft = RightToLeft.No
        };
        searchHost.Controls.Add(_txtNavSearch);

        // Flow top→bottom in add order (Dock.Top + BringToFront was reversing headers vs items).
        // Native scrollbar is replaced by SidebarScrollBar; _navPanel is moved inside a clipping host.
        _navPanel = new FlowLayoutPanel
        {
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(0, 4, 0, 8),
            RightToLeft = RightToLeft.No,
            AutoScroll = false,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Width = sidebarW - 24
        };
        _navClip = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.SidebarBg,
            RightToLeft = RightToLeft.No
        };
        _navScroll = new SidebarScrollBar { Dock = DockStyle.Left };
        _navScroll.ValueChanged += () => _navPanel.Top = -_navScroll.Value;
        _navClip.Controls.Add(_navPanel);
        _navClip.Resize += (_, _) => StretchNavChildren();
        _navClip.MouseWheel += OnNavMouseWheel;
        _navPanel.MouseWheel += OnNavMouseWheel;
        var navHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.SidebarBg,
            RightToLeft = RightToLeft.No
        };
        navHost.Controls.Add(_navClip);
        navHost.Controls.Add(_navScroll);

        _lblNavEmpty = new Label
        {
            Name = "nav_empty",
            Height = 48,
            Text = "\u200Fلا توجد شاشات مطابقة.",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.SidebarMuted,
            BackColor = AppTheme.SidebarBg,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Visible = false,
            Margin = new Padding(0, 8, 0, 0),
            Padding = new Padding(10, 0, 12, 0)
        };
        _navPanel.Controls.Add(_lblNavEmpty);

        // Register every screen so collapse, search, and later permission grants keep NavigateTo working.
        AddNav(_navPanel, AppNavKeys.Dashboard, "\uE80F", "لوحة التحكم");
        AddNav(_navPanel, AppNavKeys.Pos, "\uE7BF", "نقطة البيع");
        _navPinnedDivider = new Panel
        {
            Name = "nav_pinned_divider",
            Height = 1,
            BackColor = Color.FromArgb(51, 65, 85),
            Margin = new Padding(0, 8, 0, 0)
        };
        _navPanel.Controls.Add(_navPinnedDivider);

        AddNavSection(_navPanel, "sales");
        AddNav(_navPanel, AppNavKeys.SalesLog, "\uE81C", "سجل المبيعات");
        AddNav(_navPanel, AppNavKeys.QuickReturn, "\uE7A7", "مرتجع سريع");
        AddNav(_navPanel, AppNavKeys.ReturnsLog, "\uE8A5", "سجل المرتجعات");

        AddNavSection(_navPanel, "customers-cash");
        AddNav(_navPanel, AppNavKeys.Customers, "\uE77B", "العملاء");
        AddNav(_navPanel, AppNavKeys.DebtCollection, "\uE8CB", "تحصيل ديون العملاء");
        AddNav(_navPanel, AppNavKeys.Cashbox, "\uE8C7", "الصندوق");
        AddNav(_navPanel, AppNavKeys.MyShift, "\uE121", "ورديتي");
        AddNav(_navPanel, AppNavKeys.CashierBoxes, "\uE8F9", "صناديق الكاشير");

        AddNavSection(_navPanel, "inventory");
        AddNav(_navPanel, AppNavKeys.Inventory, "\uE8F1", "المخزون");
        AddNav(_navPanel, AppNavKeys.InventoryCount, "\uE9D9", "الجرد");
        AddNav(_navPanel, AppNavKeys.SaleShortages, "\uE9F3", "تسوية النقص");
        AddNav(_navPanel, AppNavKeys.InventoryReports, "\uE9F9", "تقارير المخزون");

        AddNavSection(_navPanel, "purchasing");
        AddNav(_navPanel, AppNavKeys.Purchases, "\uE7B8", "المشتريات");
        AddNav(_navPanel, AppNavKeys.PurchaseReturn, "\uE898", "مرتجع للموردين");
        AddNav(_navPanel, AppNavKeys.Suppliers, "\uE716", "الموردون");

        AddNavSection(_navPanel, "admin");
        AddNav(_navPanel, AppNavKeys.Reports, "\uE9D2", "التقارير");
        AddNav(_navPanel, AppNavKeys.Accounting, "\uE8EF", "المحاسبة");
        AddNav(_navPanel, AppNavKeys.Users, "\uE8D7", "المستخدمون");
        AddNav(_navPanel, AppNavKeys.Settings, "\uE713", "الإعدادات");
        ApplyNavLayout();

        var logoutHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = SidebarNavItem.ItemHeight + 10,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(0, 6, 0, 0),
            RightToLeft = RightToLeft.No
        };
        logoutHost.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(51, 65, 85));
            e.Graphics.DrawLine(pen, 8, 0, logoutHost.Width - 8, 0);
        };
        var logout = new SidebarNavItem
        {
            Dock = DockStyle.Fill,
            Glyph = "\uE7E8",
            Label = "تسجيل الخروج"
        };
        logout.Click += (_, _) =>
        {
            LoggedOut = true;
            Close();
        };
        logoutHost.Controls.Add(logout);

        sidebar.Controls.Add(navHost);
        sidebar.Controls.Add(logoutHost);
        sidebar.Controls.Add(searchHost);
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
            Text = "ابحث في كل سجلات الصيدلية",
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
            Text = UserRoles.Title(_services.CurrentUser?.Role),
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
        _statusTip.SetToolTip(_btnHelp, "المساعدة واختصارات لوحة المفاتيح (F1)");
        _bell = new NotificationBell { Name = "notification_bell" };
        _bell.Click += (_, _) => ShowNotificationPopup();
        _statusTip.SetToolTip(_bell, "الإشعارات");
        _helpHost.Controls.Add(_bell);
        _searchEntry = new SearchEntry { Name = "global_search" };
        _searchEntry.Click += (_, _) => ShowSearch();
        _statusTip.SetToolTip(_searchEntry, "بحث شامل في كل السجلات (Ctrl+K)");
        _helpHost.Controls.Add(_searchEntry);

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
        _statusBar.Height = 1 + Math.Max(font.Height + 24, TextRenderer.MeasureText("إلغاء جاهز. عمليات بانتظار الرفع: 2026 — انقر", font).Height + 22);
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
            // RTL base direction keeps counts and colons in Arabic order; Left = the reading edge (right) under RTL.
            RightToLeft = RightToLeft.Yes,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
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

        // The search bar lives on the dashboard; the header keeps one only for users who cannot open it.
        var showsSearch = !CanOpenNav(AppNavKeys.Dashboard);
        _searchEntry.Visible = showsSearch;
        _searchEntry.Compact = _header.ClientSize.Width < 1000;
        var showsBell = NotificationRules.IsGranted(_services.CurrentUser);
        _bell.Visible = showsBell;
        _helpHost.Width = _btnHelp.Width + (showsBell ? _bell.Width + 8 : 0) + (showsSearch ? _searchEntry.Width + 8 : 0) + 24;
        _btnHelp.Left = 12;
        _btnHelp.Top = Math.Max(0, (_helpHost.ClientSize.Height - _btnHelp.Height) / 2);
        _bell.Location = new Point(_btnHelp.Right + 8, Math.Max(0, (_helpHost.ClientSize.Height - _bell.Height) / 2));
        _searchEntry.Location = new Point((showsBell ? _bell : (Control)_btnHelp).Right + 8, Math.Max(0, (_helpHost.ClientSize.Height - _searchEntry.Height) / 2));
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
        // Row 0 is the separator line drawn by the bar's Paint handler.
        var barH = _statusBar.ClientSize.Height - 1;
        var barW = _statusBar.ClientSize.Width;
        // The sync message wins the space: the database label (also in its tooltip) yields first, then the click hint.
        var full = _statusFullText ?? _lblStatus.Text;
        _lblStatus.Text = full;
        var statusNeeded = MeasureLabel(_lblStatus);
        _lblDatabase.Visible = barW - 12 - dbWidth - 16 - 12 >= statusNeeded;
        var statusX = _lblDatabase.Visible ? 12 + dbWidth + 16 : 12;
        var statusW = Math.Max(48, barW - statusX - 12);
        if (statusNeeded > statusW && full.EndsWith(StatusClickHint, StringComparison.Ordinal))
            _lblStatus.Text = full[..^StatusClickHint.Length];
        _lblDatabase.SetBounds(12, 1, dbWidth, barH);
        _lblStatus.SetBounds(statusX, 1, statusW, barH);
    }

    private const string StatusClickHint = " — انقر لفتح المزامنة";
    private string? _statusFullText;

    /// <summary>Text actually drawn in the status bar (may drop the click hint when narrow) and whether it fits without an ellipsis.</summary>
    public (string Text, bool Fits, int LabelHeight, int TextHeight) StatusLabelStateForTests()
    {
        var needed = MeasureLabel(_lblStatus);
        var textH = TextRenderer.MeasureText(_lblStatus.Text, _lblStatus.Font).Height;
        return (_lblStatus.Text, needed <= _lblStatus.Width, _lblStatus.Height, textH);
    }

    public void SetStatusTextForTests(string text)
    {
        _statusFullText = text;
        LayoutChrome();
    }

    private static int MeasureLabel(Label label)
    {
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        return TextRenderer.MeasureText(label.Text, label.Font, new Size(int.MaxValue, int.MaxValue), flags).Width
            + label.Padding.Horizontal + 8;
    }

    private bool CanOpenNav(string key) => AccessPolicy.CanOpen(_services.CurrentUser, key);

    private const int NavSearchMaxLength = 20;

    /// <summary>Has no header in the sidebar and never collapses; its title is used by the top menu only.</summary>
    private const string PinnedSectionId = "pinned";
    private static readonly string[] DefaultExpandedSections = ["sales"];

    // Single source for both the sidebar sections and the top menu groups.
    private static readonly (string Id, string Title, string[] Keys)[] NavSections =
    [
        (PinnedSectionId, "الرئيسية", AppNavKeys.PinnedKeys),
        ("sales", "المبيعات والمرتجعات", AppNavKeys.SalesKeys),
        ("customers-cash", "العملاء والصندوق", AppNavKeys.CustomersCashKeys),
        ("inventory", "المخزون", AppNavKeys.InventoryKeys),
        ("purchasing", "المشتريات والموردون", AppNavKeys.PurchasingKeys),
        ("admin", "الإدارة", AppNavKeys.AdminKeys)
    ];

    private void AddNav(Control parent, string key, string glyph, string label)
    {
        var w = Math.Max(40, parent.ClientSize.Width - 4);
        var item = new SidebarNavItem
        {
            Dock = DockStyle.None,
            Width = w,
            Height = SidebarNavItem.ItemHeight,
            Glyph = glyph,
            Label = label,
            Tag = key,
            AccessibleName = label,
            Name = $"nav_{key}",
            Margin = new Padding(0, SidebarNavItem.ItemGap / 2, 0, SidebarNavItem.ItemGap / 2)
        };
        item.Click += (_, _) => NavigateTo(key);
        _statusTip.SetToolTip(item, label);
        parent.Controls.Add(item);
        _navItems[key] = item;
    }

    private void AddNavSection(Control parent, string id)
    {
        var title = NavSections.Single(s => s.Id == id).Title;
        var w = Math.Max(40, parent.ClientSize.Width - 4);
        var header = new SidebarNavSection
        {
            Width = w,
            Title = title,
            Expanded = false,
            AccessibleName = title,
            Name = $"nav_section_{title}",
            Tag = id
        };
        header.Click += (_, _) => ToggleSection(id);
        parent.Controls.Add(header);
        _navSections[id] = header;
        var expanded = ShellPreferences.GetExpandedSections(_services.CurrentUser?.Id) ?? DefaultExpandedSections;
        _sectionExpanded[id] = expanded.Contains(id);
    }

    private void ToggleSection(string id)
    {
        if (!_sectionExpanded.ContainsKey(id))
            return;
        _sectionExpanded[id] = !_sectionExpanded[id];
        ShellPreferences.SetExpandedSections(
            _services.CurrentUser?.Id,
            _sectionExpanded.Where(x => x.Value).Select(x => x.Key).ToArray());
        ApplyNavLayout();
    }

    private bool _layingOutNav;

    private void StretchNavChildren()
    {
        if (_navPanel is null || _navClip?.Parent is null || _navScroll is null || _layingOutNav) return;
        _layingOutNav = true;
        try
        {
            // Size from the host (clip + bar), not the clip, so showing the bar cannot feed back into this.
            var host = _navClip.Parent.ClientSize;
            var contentH = _navPanel.GetPreferredSize(new Size(Math.Max(40, host.Width - 2), 0)).Height;
            var needBar = contentH > host.Height;
            var w = Math.Max(40, host.Width - (needBar ? _navScroll.Width : 0) - 2);
            foreach (Control c in _navPanel.Controls)
            {
                c.Width = w;
                c.MouseWheel -= OnNavMouseWheel;
                c.MouseWheel += OnNavMouseWheel;
            }

            _navScroll.SetRange(contentH, host.Height);
            _navPanel.SetBounds(0, -_navScroll.Value, w, Math.Max(host.Height, contentH));
        }
        finally
        {
            _layingOutNav = false;
        }
    }

    private void OnNavMouseWheel(object? sender, MouseEventArgs e)
    {
        _navScroll.ScrollByWheel(e.Delta, SidebarNavItem.ItemHeight);
        if (e is HandledMouseEventArgs h)
            h.Handled = true;
    }

    private static void StyleNavSearch(KryptonTextBox txt)
    {
        var font = AppTheme.FontRegular(10.5f);
        txt.StateCommon.Border.Rounding = 10;
        txt.StateCommon.Border.Width = 1;
        txt.StateCommon.Border.DrawBorders = PaletteDrawBorders.All;
        txt.StateCommon.Border.Color1 = Color.FromArgb(51, 65, 85);
        txt.StateActive.Border.Color1 = AppTheme.Primary;
        txt.StateCommon.Back.Color1 = Color.FromArgb(30, 41, 59);
        txt.StateCommon.Content.Font = font;
        txt.StateCommon.Content.Color1 = Color.White;
        txt.StateCommon.Content.Padding = new Padding(12, 8, 12, 8);
        txt.CueHint.Font = font;
        txt.CueHint.Color1 = AppTheme.SidebarMuted;
        txt.CueHint.Padding = new Padding(12, 0, 12, 0);
        txt.AlwaysActive = false;
        AppTheme.ProtectInputBorders(txt);
    }

    private static bool MatchesQuery(string text, string query) =>
        text.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void ApplyNavLayout()
    {
        if (_navPanel is null || _txtNavSearch is null)
            return;

        var query = _txtNavSearch.Text.Trim();
        if (query.Length > NavSearchMaxLength)
            query = query[..NavSearchMaxLength];
        var searching = query.Length > 0;
        var anyMatch = false;

        _navPanel.SuspendLayout();
        foreach (var (id, title, keys) in NavSections)
        {
            var permitted = keys.Where(CanOpenNav).ToArray();
            var sectionMatch = searching && MatchesQuery(title, query);
            var visibleKeys = searching
                ? permitted.Where(k => sectionMatch || (_navItems.TryGetValue(k, out var item) && MatchesQuery(item.Label, query))).ToArray()
                : permitted;
            var sectionVisible = visibleKeys.Length > 0;
            if (sectionVisible)
                anyMatch = true;

            if (_navSections.TryGetValue(id, out var header))
            {
                header.Visible = sectionVisible;
                header.Expanded = searching ? sectionVisible : _sectionExpanded[id];
            }

            var pinned = id == PinnedSectionId;
            if (pinned)
                _navPinnedDivider.Visible = sectionVisible;
            var showChildren = sectionVisible && (searching || pinned || _sectionExpanded[id]);
            foreach (var key in keys)
            {
                if (!_navItems.TryGetValue(key, out var item))
                    continue;
                item.Visible = showChildren && visibleKeys.Contains(key);
            }
        }

        _lblNavEmpty.Visible = searching && !anyMatch;
        StretchNavChildren();
        _navPanel.ResumeLayout();
    }

    /// <summary>
    /// Refresh sidebar visibility after the signed-in user's permissions were edited.
    /// </summary>
    public void ReloadNavigationForCurrentUser()
    {
        ApplyNavLayout();
        ApplyMenuPermissions();
        LayoutChrome();
        _services.Notifications.RequestRefresh();
        if (!string.IsNullOrEmpty(_activeKey) && !CanOpenNav(_activeKey))
        {
            var homePreference = new[] { AppNavKeys.Dashboard, AppNavKeys.Pos, AppNavKeys.Customers };
            var fallback = homePreference.FirstOrDefault(CanOpenNav)
                ?? AppNavKeys.All.Select(x => x.Key).FirstOrDefault(CanOpenNav);
            if (!string.IsNullOrEmpty(fallback))
                NavigateTo(fallback);
        }
    }

    public void SetNavSearchForTests(string query)
    {
        var text = query ?? "";
        _txtNavSearch.Text = text.Length <= NavSearchMaxLength ? text : text[..NavSearchMaxLength];
    }

    public void ToggleNavSectionForTests(string title)
    {
        var section = NavSections.FirstOrDefault(s => s.Title == title);
        if (!string.IsNullOrEmpty(section.Id))
            ToggleSection(section.Id);
    }

    public bool IsNavSectionExpandedForTests(string title)
    {
        var section = NavSections.FirstOrDefault(s => s.Title == title);
        return !string.IsNullOrEmpty(section.Id) && _sectionExpanded[section.Id];
    }

    public bool NavEmptyVisibleForTests => _lblNavEmpty.Visible;

    public void NavigateTo(string key)
    {
        if (!_navItems.ContainsKey(key)) return;
        if (!_services.CanOpenScreen(key))
            return;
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

        var parent = NavSections.FirstOrDefault(section => section.Keys.Contains(key));
        if (_expandSectionOnNavigate && parent.Id is not null && _sectionExpanded.ContainsKey(parent.Id))
        {
            _sectionExpanded[parent.Id] = true;
            ApplyNavLayout();
        }

        _activeKey = key;
        foreach (var item in _navItems.Values)
        {
            item.Active = item.Tag as string == key;
            item.Invalidate();
        }

        (_lblPageTitle.Text, _lblPageSubtitle.Text) = key switch
        {
            "dashboard" => ("لوحة التحكم", "البحث في كل السجلات وأرقام اليوم"),
            "pos" => ("نقطة البيع", "مسح الباركود أو البحث عن الدواء"),
            "sales-log" => ("سجل المبيعات", "البحث في الفواتير وعرض تفاصيلها وإعادة طباعتها"),
            "quick-return" => ("مرتجع سريع", "إرجاع أصناف مدفوعة بالكامل مع خصم دين اختياري"),
            "returns-log" => ("سجل المرتجعات", "مرتجعات الفواتير والمرتجع السريع ومرتجعات المشتريات"),
            "customer-debt-collection" => ("تحصيل ديون العملاء", "تحصيل الدين المستحق دون اختيار فاتورة"),
            "inventory" => ("المخزون", "الأدوية والتشغيلات والصلاحية"),
            "inventory-count" => ("الجرد", "مطابقة الكمية الدفترية مع الفعلي وتسوية الفروقات"),
            "sale-shortages" => ("تسوية النقص", "مبيعات تجاوزت الرصيد وتحتاج تشغيلة"),
            "inventory-reports" => ("تقارير المخزون", "الأرصدة والنواقص والصلاحية وحركة الأدوية والجرد"),
            "purchases" => ("المشتريات", "فواتير الشراء وتوريد المخزون"),
            "purchase-return" => ("مرتجع للموردين", "اختيار فاتورة مشتريات ثم تسجيل المرتجع من تفاصيلها"),
            "customers" => ("العملاء", "حسابات العملاء والديون والدفعات"),
            "cashbox" => ("الصندوق", "رصيد الصندوق والسندات والمطابقة اليومية"),
            "my-shift" => ("ورديتي", "فتح الوردية وعدّ النقد وتسليمه للمدير"),
            "cashier-boxes" => ("صناديق الكاشير", "اعتماد التسليم وصناديق الكاشيرين وتقارير الورديات"),
            "suppliers" => ("الموردون", "حسابات الموردين والمستحقات والدفعات"),
            "reports" => ("التقارير", "المبيعات والمشتريات والأرباح"),
            "accounting" => ("المحاسبة", "القوائم المالية وميزان المراجعة وسلامة القيود"),
            "users" => ("المستخدمون", "الحسابات والصلاحيات وسجل النشاط"),
            "settings" => ("الإعدادات", "الصيدلية والمزامنة والنسخ الاحتياطي"),
            _ => ("لوحة التحكم", "ابحث في كل سجلات الصيدلية")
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
                "dashboard" => CreateDashboard(),
                "pos" => new PosControl(_services),
                "sales-log" => new SalesHistoryPanel(_services),
                "quick-return" => new QuickSaleReturnControl(_services),
                "returns-log" => new ReturnsLogControl(_services),
                "customer-debt-collection" => new CustomerDebtCollectionControl(_services),
                "inventory" => new InventoryControl(_services),
                "inventory-count" => new InventoryCountControl(_services),
                "sale-shortages" => new SaleShortagesControl(_services),
                "inventory-reports" => CreateInventoryReports(),
                "purchases" => new PurchasesControl(_services),
                "purchase-return" => new SupplierReturnControl(_services),
                "suppliers" => new SuppliersControl(_services),
                "customers" => new CustomersControl(_services),
                "cashbox" => new CashboxControl(_services),
                "my-shift" => new MyShiftControl(_services),
                "cashier-boxes" => new CashierBoxesControl(_services),
                "reports" => new ReportsControl(_services),
                "accounting" => new AccountingControl(_services),
                "users" => new UsersControl(_services),
                "settings" => new SettingsControl(_services, RefreshBrandHeader),
                _ => CreateDashboard()
            };
            // Start at the final size, so the screen is not laid out once at its default size and again when shown.
            screen.Size = _contentHost.DisplayRectangle.Size;
            screen.Dock = DockStyle.Fill;
            _screens[screenKey] = screen;
        }

        _contentHost.SuspendLayout();
        _contentHost.Controls.Clear();
        _contentHost.Controls.Add(screen);
        _contentHost.ResumeLayout();

        foreach (var (menuKey, menuItem) in _menuItems)
            menuItem.Checked = menuKey == key;

        AppTheme.PolishText(screen);
        if (screen is IRefreshableScreen refreshable)
            refreshable.RefreshData();
    }

    // Painted rather than a Label: AppTheme.PolishText resets labels to left-to-right, which misorders "(DEMO)" and "-".
    private static Panel BuildDemoBanner()
    {
        var back = Color.FromArgb(253, 230, 138);
        var line = Color.FromArgb(217, 119, 6);
        var text = Color.FromArgb(120, 53, 15);
        var font = AppTheme.FontBold(11f);
        var banner = new Panel
        {
            Dock = DockStyle.Top,
            Height = TextRenderer.MeasureText(DemoBannerText, font).Height + 14,
            BackColor = back,
            Name = "demo_banner",
            AccessibleName = DemoBannerText,
            AccessibleRole = AccessibleRole.Alert
        };
        banner.Paint += (_, e) =>
        {
            using var pen = new Pen(line, 2);
            e.Graphics.DrawLine(pen, 0, banner.Height - 1, banner.Width, banner.Height - 1);
            TextRenderer.DrawText(e.Graphics, "\u26A0  " + DemoBannerText, font, banner.ClientRectangle, text,
                TextFormatFlags.RightToLeft | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };
        banner.Resize += (_, _) => banner.Invalidate();
        return banner;
    }

    private MenuStrip BuildMenuBar()
    {
        var font = AppTheme.FontRegular(10.5f);
        var menu = new MenuStrip
        {
            Dock = DockStyle.Top,
            RightToLeft = RightToLeft.Yes,
            Font = font,
            BackColor = AppTheme.SidebarBg,
            ForeColor = AppTheme.SidebarText,
            Renderer = new DarkMenuRenderer(),
            Padding = new Padding(8, 3, 8, 3),
            Name = "main_menu"
        };

        var file = new ToolStripMenuItem("ملف") { Font = font };
        var exit = new ToolStripMenuItem("خروج") { Font = font };
        foreach (var (text, keys, shown) in new[]
                 {
                     ("جديد", Keys.Control | Keys.N, "Ctrl+N"), ("حفظ", Keys.Control | Keys.S, "Ctrl+S"), ("طباعة", Keys.Control | Keys.P, "Ctrl+P"),
                     ("تصدير", Keys.Control | Keys.E, "Ctrl+E"), ("تحديث البيانات", Keys.F5, "F5")
                 })
        {
            var command = new ToolStripMenuItem(text) { Font = font, ShortcutKeyDisplayString = shown };
            command.Click += (_, _) => RunShortcut(keys);
            file.DropDownItems.Add(command);
        }
        file.DropDownItems.Add(new ToolStripSeparator());
        exit.Click += (_, _) =>
        {
            var answer = KryptonMessageBox.Show(this,
                "هل تريد الخروج من التطبيق؟",
                "خروج",
                KryptonMessageBoxButtons.YesNo,
                KryptonMessageBoxIcon.Question);
            if (answer == DialogResult.Yes)
                Close();
        };
        file.DropDownItems.Add(exit);
        menu.Items.Add(file);

        foreach (var (_, title, keys) in NavSections)
        {
            var group = new ToolStripMenuItem(title) { Font = font };
            foreach (var key in keys)
            {
                if (!_navItems.TryGetValue(key, out var nav))
                    continue;
                var item = new ToolStripMenuItem(nav.Label) { Font = font, Tag = key };
                if (AppShortcuts.Screens.FirstOrDefault(s => s.Key == key) is { Key: not null } shortcut)
                    item.ShortcutKeyDisplayString = $"Alt+{shortcut.Digit}";
                item.Click += (_, _) => NavigateTo(key);
                group.DropDownItems.Add(item);
                _menuItems[key] = item;
            }
            group.DropDown.RightToLeft = RightToLeft.Yes;
            group.DropDownOpening += (_, _) => ApplyMenuPermissions();
            menu.Items.Add(group);
            _menuGroups.Add(group);
        }
        file.DropDown.RightToLeft = RightToLeft.Yes;

        var view = new ToolStripMenuItem("عرض") { Font = font };
        _menuToggleSidebar = new ToolStripMenuItem("إخفاء القائمة الجانبية") { Font = font, Name = "menu_toggle_sidebar" };
        _menuToggleSidebar.ShortcutKeyDisplayString = "Ctrl+B";
        _menuToggleSidebar.Click += (_, _) => ToggleSidebar();
        view.DropDownItems.Add(_menuToggleSidebar);
        var shortcuts = new ToolStripMenuItem("اختصارات لوحة المفاتيح") { Font = font, ShortcutKeyDisplayString = "F1" };
        shortcuts.Click += (_, _) => ShowHelp();
        view.DropDownItems.Add(shortcuts);
        view.DropDown.RightToLeft = RightToLeft.Yes;
        menu.Items.Add(view);

        ApplyMenuPermissions();
        return menu;
    }

    private const int TitleBarHeight = 40;

    /// <summary>
    /// Single dark row: mark + sidebar toggle + menus on the right, window buttons on the left.
    /// Empty space drags the window; double-click toggles maximize.
    /// </summary>
    private Panel BuildTitleBar(MenuStrip menu)
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top,
            Height = TitleBarHeight,
            BackColor = AppTheme.SidebarBg,
            RightToLeft = RightToLeft.No,
            Name = "title_bar"
        };

        var markHost = new Panel { Dock = DockStyle.Right, Width = 48, BackColor = AppTheme.SidebarBg };
        var mark = new PharmacyMark { Size = new Size(26, 26), BackColor = AppTheme.SidebarBg };
        mark.Location = new Point(10, (TitleBarHeight - mark.Height) / 2);
        markHost.Controls.Add(mark);

        _btnSidebarToggle = new ShellIconButton
        {
            Name = "sidebar_toggle",
            Size = new Size(36, 32),
            BackColor = AppTheme.SidebarBg,
            GlyphColor = AppTheme.SidebarText,
            HotBackColor = AppTheme.SidebarHover,
            DownBackColor = Color.FromArgb(51, 65, 85)
        };
        _btnSidebarToggle.Click += (_, _) => ToggleSidebar();
        var toggleHost = new Panel { Dock = DockStyle.Right, Width = 44, BackColor = AppTheme.SidebarBg };
        _btnSidebarToggle.Location = new Point(4, (TitleBarHeight - _btnSidebarToggle.Height) / 2);
        toggleHost.Controls.Add(_btnSidebarToggle);

        ShellIconButton Caption(string glyph, string tip, bool isClose = false)
        {
            var b = new ShellIconButton
            {
                Glyph = glyph,
                Size = new Size(46, TitleBarHeight),
                Dock = DockStyle.Left,
                BackColor = AppTheme.SidebarBg,
                GlyphColor = AppTheme.SidebarText,
                FlatHover = true,
                HotBackColor = isClose ? Color.FromArgb(196, 43, 28) : AppTheme.SidebarHover,
                DownBackColor = isClose ? Color.FromArgb(150, 30, 20) : Color.FromArgb(51, 65, 85),
                HotGlyphColor = isClose ? Color.White : Color.Empty,
                AccessibleName = tip
            };
            _statusTip.SetToolTip(b, tip);
            return b;
        }

        var btnClose = Caption("\uE8BB", "إغلاق", isClose: true);
        btnClose.Click += (_, _) => Close();
        _btnMaximize = Caption("\uE922", "تكبير");
        _btnMaximize.Click += (_, _) => ToggleMaximize();
        var btnMinimize = Caption("\uE921", "تصغير");
        btnMinimize.Click += (_, _) => WindowState = FormWindowState.Minimized;
        var captionHost = new Panel { Dock = DockStyle.Left, Width = 46 * 3, BackColor = AppTheme.SidebarBg };
        // Dock.Left stacks in reverse add order: close ends up far left (RTL caption order).
        captionHost.Controls.Add(btnMinimize);
        captionHost.Controls.Add(_btnMaximize);
        captionHost.Controls.Add(btnClose);

        menu.Dock = DockStyle.Fill;
        menu.AutoSize = false;
        menu.GripStyle = ToolStripGripStyle.Hidden;
        var itemH = TextRenderer.MeasureText("أبجد", menu.Font).Height + 8;
        var padY = Math.Max(0, (TitleBarHeight - itemH) / 2);
        menu.Padding = new Padding(4, padY, 4, Math.Max(0, TitleBarHeight - itemH - padY));

        bar.Controls.Add(menu);
        bar.Controls.Add(toggleHost);
        bar.Controls.Add(markHost);
        bar.Controls.Add(captionHost);

        // The OS move loop swallows the second click, so detect double-click by timing.
        var lastDown = DateTime.MinValue;
        var lastPos = Point.Empty;
        void DragOrMaximize(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left)
                return;
            var now = DateTime.UtcNow;
            var pos = Cursor.Position;
            var slop = SystemInformation.DoubleClickSize;
            var isDouble = (now - lastDown).TotalMilliseconds <= SystemInformation.DoubleClickTime
                           && Math.Abs(pos.X - lastPos.X) <= slop.Width
                           && Math.Abs(pos.Y - lastPos.Y) <= slop.Height;
            lastDown = now;
            lastPos = pos;
            if (isDouble)
            {
                lastDown = DateTime.MinValue;
                ToggleMaximize();
                return;
            }
            ReleaseCapture();
            SendMessage(Handle, WmNcLButtonDown, HtCaption, IntPtr.Zero);
        }

        bar.MouseDown += (_, e) => DragOrMaximize(e);
        markHost.MouseDown += (_, e) => DragOrMaximize(e);
        mark.MouseDown += (_, e) => DragOrMaximize(e);
        toggleHost.MouseDown += (_, e) => DragOrMaximize(e);
        menu.MouseDown += (_, e) =>
        {
            if (menu.GetItemAt(e.Location) is null)
                DragOrMaximize(e);
        };
        return bar;
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;

    private const int ResizeBorder = 5;

    protected override CreateParams CreateParams
    {
        get
        {
            // Custom title bar: keep the real caption/frame styles so the taskbar minimize/restore
            // animation and snap work. WM_NCCALCSIZE (see WndProc) removes the non-client area,
            // so nothing of the OS caption or frame is ever drawn.
            const int WsCaption = 0x00C00000;
            const int WsThickFrame = 0x00040000;
            const int WsMinimizeBox = 0x00020000;
            const int WsMaximizeBox = 0x00010000;
            const int WsSysMenu = 0x00080000;
            var cp = base.CreateParams;
            cp.Style |= WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu;
            return cp;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_btnMaximize is null)
            return;
        var maximized = WindowState == FormWindowState.Maximized;
        Padding = maximized ? Padding.Empty : new Padding(ResizeBorder);
        _btnMaximize.Glyph = maximized ? "\uE923" : "\uE922";
        _btnMaximize.AccessibleName = maximized ? "استعادة" : "تكبير";
        _statusTip.SetToolTip(_btnMaximize, maximized ? "استعادة" : "تكبير");
        _btnMaximize.Invalidate();
    }

    private const int WmNcCalcSize = 0x83;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcCalcSize && m.WParam != IntPtr.Zero)
        {
            // Client area = whole window: no OS caption or frame is drawn.
            // A maximized thick-frame window overhangs the monitor by the frame width,
            // so clamp the client to the monitor work area (keeps the taskbar visible).
            if (IsHandleCreated && IsZoomed(Handle))
            {
                var proposed = Rectangle.FromLTRB(
                    System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0),
                    System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4),
                    System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 8),
                    System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 12));
                var work = Screen.FromRectangle(proposed).WorkingArea;
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 0, work.Left);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 4, work.Top);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 8, work.Right);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 12, work.Bottom);
            }
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
        if (m.Msg != WmNcHitTest || WindowState != FormWindowState.Normal)
            return;
        var screen = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
        var p = PointToClient(screen);
        var left = p.X <= ResizeBorder;
        var right = p.X >= ClientSize.Width - ResizeBorder;
        var top = p.Y <= ResizeBorder;
        var bottom = p.Y >= ClientSize.Height - ResizeBorder;
        var hit = (top, bottom, left, right) switch
        {
            (true, _, true, _) => 13,  // HTTOPLEFT
            (true, _, _, true) => 14,  // HTTOPRIGHT
            (_, true, true, _) => 16,  // HTBOTTOMLEFT
            (_, true, _, true) => 17,  // HTBOTTOMRIGHT
            (true, _, _, _) => 12,     // HTTOP
            (_, true, _, _) => 15,     // HTBOTTOM
            (_, _, true, _) => 10,     // HTLEFT
            (_, _, _, true) => 11,     // HTRIGHT
            _ => 0
        };
        if (hit != 0)
            m.Result = hit;
    }

    private const int WmNcHitTest = 0x84;
    private const int WmNcLButtonDown = 0xA1;
    private static readonly IntPtr HtCaption = 2;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private void ApplyMenuPermissions()
    {
        foreach (var (key, item) in _menuItems)
            item.Visible = CanOpenNav(key);
        foreach (var group in _menuGroups)
            group.Visible = group.DropDownItems.OfType<ToolStripMenuItem>().Any(i => CanOpenNav((string)i.Tag!));
    }

    private void ToggleSidebar() => ApplySidebarVisibility(_sidebar.Visible, persist: true);

    private void ApplySidebarVisibility(bool hidden, bool persist)
    {
        _sidebar.Visible = !hidden;
        // ClosePane / OpenPane glyphs.
        _btnSidebarToggle.Glyph = hidden ? "\uE8A0" : "\uE89F";
        _btnSidebarToggle.AccessibleName = hidden ? "إظهار القائمة" : "إخفاء القائمة";
        _statusTip.SetToolTip(_btnSidebarToggle, hidden ? "إظهار القائمة" : "إخفاء القائمة");
        _btnSidebarToggle.Invalidate();
        _menuToggleSidebar.Text = hidden ? "إظهار القائمة الجانبية" : "إخفاء القائمة الجانبية";
        if (persist)
            ShellPreferences.SetSidebarHidden(_services.CurrentUser?.Id, hidden);
    }

    public bool SidebarVisibleForTests => _sidebar.Visible;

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

    private void ShowHelp() => ShortcutsForm.Open(this);

    /// <summary>True when the key was used.</summary>
    private bool RunShortcut(Keys keyData)
    {
        if (keyData == Keys.F1)
        {
            ShowHelp();
            return true;
        }
        if (AppShortcuts.ScreenFor(keyData) is { } screenKey)
        {
            if (CanOpenNav(screenKey))
                NavigateTo(screenKey);
            return true;
        }
        if (!_screens.TryGetValue(_activeKey, out var screen))
            return false;
        if (keyData == Keys.F5)
        {
            RefreshScreen(screen);
            return true;
        }
        // The sale is saved by F9, which first takes the quantity being typed.
        if (keyData == (Keys.Control | Keys.S) && screen is PosControl pos)
            return pos.HandleShortcut(Keys.F9);

        var result = keyData == (Keys.Control | Keys.S)
            ? AppShortcuts.Press(screen, ShortcutKind.Save)
            : AppShortcuts.Handle(screen, keyData) ?? AppShortcuts.HandleRow(screen, keyData);
        switch (result)
        {
            case null:
                return false;
            case ShortcutResult.Missing when keyData == (Keys.Control | Keys.F):
                ShowSearch();
                break;
            case ShortcutResult.Missing when AppShortcuts.IsOnce(keyData):
                ShowNote("هذا الاختصار غير متاح في هذه الشاشة");
                break;
            case ShortcutResult.Disabled when AppShortcuts.IsOnce(keyData) || keyData == Keys.F2:
                ShowNote("هذا الأمر غير متاح الآن، وقد يلزم تحديد صف من الجدول أولاً");
                break;
        }
        return true;
    }

    private void RefreshScreen(UserControl screen)
    {
        // Reading these again would drop what is typed and not saved yet.
        if (screen is InventoryCountControl or CustomerDebtCollectionControl or PurchasesControl { EntryOpen: true } or SettingsControl { HasUnsavedChanges: true })
        {
            ShowNote("لم يُحدَّث حتى لا يضيع ما كتبته ولم تحفظه");
            return;
        }
        if (screen is not IRefreshableScreen refreshable)
            return;
        refreshable.RefreshData();
        ShowNote("تم تحديث البيانات");
    }

    private System.Windows.Forms.Timer? _noteTimer;

    /// <summary>A few seconds in the status bar, so that a key that cannot work now is not silent.</summary>
    private void ShowNote(string text)
    {
        if (_noteTimer is null)
        {
            _noteTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _noteTimer.Tick += (_, _) =>
            {
                _noteTimer.Stop();
                UpdateSyncStatus(_services.SyncCoordinator.GetCurrentStatus());
            };
            Disposed += (_, _) => _noteTimer.Dispose();
        }
        _noteTimer.Stop();
        _statusFullText = text;
        _lblStatus.ForeColor = AppTheme.TextPrimary;
        LayoutChrome();
        _noteTimer.Start();
    }

    public string StatusTextForTests => _statusFullText ?? "";

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.B))
        {
            ToggleSidebar();
            return true;
        }
        if (keyData == (Keys.Control | Keys.K))
        {
            ShowSearch();
            return true;
        }
        if (_activeKey == "pos" && _screens.TryGetValue("pos", out var ctrl) && ctrl is PosControl pos)
        {
            if (pos.HandleShortcut(keyData))
                return true;
        }
        // Bit 30: the key is being held down.
        if ((msg.LParam.ToInt64() & (1L << 30)) != 0 && AppShortcuts.IsOnce(keyData))
            return true;
        if (RunShortcut(keyData))
            return true;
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
            text = $"جاهز. عمليات بانتظار الرفع: {s.PendingCount}{StatusClickHint}";
            color = AppTheme.PrimaryDark;
        }

        _statusPending = s.PendingCount + s.DeadLetterCount;
        if (_statusPending > 0 && !s.IsSyncing && text.Contains("بانتظار", StringComparison.Ordinal) && !text.Contains("انقر", StringComparison.Ordinal))
            text += StatusClickHint;

        _statusFullText = text;
        _lblStatus.Text = text;
        _lblStatus.ForeColor = color;
        _lblStatus.AutoEllipsis = true;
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

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_services.CurrentUser is { } user)
            _services.DesktopAlerts.Start(user.Id);
        _ = _services.Notifications.Start();
    }

    /// <summary>
    /// Also runs when a dialog closes, which covers the operations saved in dialogs. Costs two key lookups when
    /// nothing was saved.
    /// </summary>
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _services.Notifications.RequestRefresh();
        if (_pendingAlert is not null)
            BeginInvoke(RunPendingAlert);
    }

    /// <param name="notificationId">Null for a summary alert, which opens the notification center.</param>
    private void OnDesktopAlertClicked(string? notificationId)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => _ = OpenDesktopAlertAsync(notificationId)); }
        catch { /* closing */ }
    }

    private async Task OpenDesktopAlertAsync(string? notificationId)
    {
        RestoreFromAlert();
        if (_services.CurrentUser?.Id is not { } userId)
            return;
        try
        {
            if (notificationId is null)
                _pendingAlert = OpenNotificationCenter;
            // Permission is checked again now, not when the alert was shown.
            else if (await _services.Notifications.RunAsync(s => s.Find(userId, notificationId)) is { } item)
                _pendingAlert = () => OpenNotification(item);
        }
        catch (Exception ex)
        {
            // The window is open and the bell still lists the notification.
            System.Diagnostics.Trace.TraceWarning("Alert not opened: " + ex.Message);
        }
        RunPendingAlert();
    }

    /// <summary>Changing the screen behind an open dialog would lose the user's place, so it waits for the dialog.</summary>
    private void RunPendingAlert()
    {
        if (IsDisposed || _pendingAlert is not { } open || !IsWindowEnabled(Handle))
            return;
        _pendingAlert = null;
        open();
    }

    private void RestoreFromAlert()
    {
        // Unlike WindowState.Normal, this returns a maximized window to maximized.
        if (WindowState == FormWindowState.Minimized)
            ShowWindow(Handle, 9 /* SW_RESTORE */);
        SetForegroundWindow(GetLastActivePopup(Handle));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    private void OnNotificationsChanged(NotificationSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => ShowNotificationState(snapshot)); }
        catch { /* closing */ }
    }

    private void ShowNotificationState(NotificationSnapshot snapshot)
    {
        if (IsDisposed || snapshot.UserId != _services.CurrentUser?.Id)
            return;
        _notifications = snapshot;
        _bell.UnreadCount = snapshot.UnreadCount;
        _notificationPopup?.SetSnapshot(snapshot);
    }

    private void ShowNotificationPopup()
    {
        if (!NotificationRules.IsGranted(_services.CurrentUser))
            return;
        if (_notificationPopup is null)
        {
            _notificationPopup = new NotificationPopup();
            _notificationPopup.ItemOpened += OpenNotification;
            _notificationPopup.ReadRequested += item => _ = MarkNotificationsReadAsync(item);
            _notificationPopup.AllReadRequested += () => _ = MarkNotificationsReadAsync(null);
            _notificationPopup.CenterRequested += OpenNotificationCenter;
        }
        // Shows what is already loaded; a refresh running in the background updates it in place.
        _notificationPopup.SetSnapshot(_notifications);
        _notificationPopup.ShowUnder(_bell);
        _ = _services.Notifications.RefreshAsync();
    }

    /// <param name="item">Null marks every notification the user can see.</param>
    private async Task MarkNotificationsReadAsync(Notification? item)
    {
        if (_services.CurrentUser?.Id is not { } userId)
            return;
        try
        {
            var snapshot = await _services.Notifications.RunAsync(service =>
            {
                if (item is null)
                    service.MarkAllRead(userId);
                else
                    service.MarkRead(userId, item.Id);
                return service.GetSnapshot(userId);
            });
            if (snapshot is not null)
                ShowNotificationState(snapshot);
        }
        catch (Exception)
        {
            // Stays unread; the next refresh shows the stored state.
        }
    }

    private void OpenNotificationCenter()
    {
        if (!NotificationRules.IsGranted(_services.CurrentUser))
            return;
        Notification? chosen;
        using (var center = new NotificationCenterForm(_services))
        {
            center.ShowDialog(this);
            chosen = center.Chosen;
        }
        _ = _services.Notifications.RefreshAsync();
        if (chosen is not null)
            OpenNotification(chosen);
    }

    public int UnreadNotificationsForTests => _bell.UnreadCount;
    public NotificationPopup OpenNotificationPopupForTests()
    {
        ShowNotificationPopup();
        return _notificationPopup!;
    }
    public void OpenNotificationForTests(Notification item) => OpenNotification(item);

    private static string FormatToday() =>
        DateTime.Now.ToString("dddd  yyyy/MM/dd", CultureInfo.GetCultureInfo("ar-EG"));

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _clockTimer.Stop();
        _clockTimer.Dispose();
        _services.SyncCoordinator.StatusChanged -= OnSyncStatusChanged;
        _services.Notifications.Changed -= OnNotificationsChanged;
        _services.DesktopAlerts.Clicked -= OnDesktopAlertClicked;
        _services.DesktopAlerts.Stop();
        _services.Notifications.Stop();
        _notificationPopup?.Dispose();
        _searchForm?.Dispose();
        base.OnFormClosed(e);
    }
}
