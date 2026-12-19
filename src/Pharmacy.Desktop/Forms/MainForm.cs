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
    private readonly Dictionary<string, SidebarNavSection> _navSections = new();
    private readonly Dictionary<string, bool> _sectionExpanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UserControl> _screens = new();
    private FlowLayoutPanel _navPanel = null!;
    private KryptonTextBox _txtNavSearch = null!;
    private Label _lblNavEmpty = null!;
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

        // Prefer daily home even if All[] starts with admin keys (sidebar visual order).
        var allowedHome = AppNavKeys.ResolveFor(_services.CurrentUser);
        var homePreference = new[] { AppNavKeys.Dashboard, AppNavKeys.Pos, AppNavKeys.Customers };
        var home = homePreference.FirstOrDefault(k => CanOpenNav(k, allowedHome))
            ?? AppNavKeys.All.Select(x => x.Key).FirstOrDefault(k => CanOpenNav(k, allowedHome))
            ?? AppNavKeys.Dashboard;
        NavigateTo(home);
        _expandSectionOnNavigate = true;
        AppTheme.PolishText(this);
        LayoutChrome();
    }

    private Panel BuildSidebar(string pharmacyName)
    {
        const int sidebarW = 300;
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

        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = 52,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(0, 4, 0, 8),
            RightToLeft = RightToLeft.No
        };
        _txtNavSearch = new KryptonTextBox
        {
            Dock = DockStyle.Fill,
            Name = "nav_search",
            MaxLength = NavSearchMaxLength
        };
        StyleNavSearch(_txtNavSearch);
        _txtNavSearch.CueHint.CueHintText = "ابحث في القائمة";
        _txtNavSearch.RightToLeft = RightToLeft.Yes;
        _txtNavSearch.MaxLength = NavSearchMaxLength;
        _txtNavSearch.TextChanged += (_, _) => ApplyNavLayout();
        searchHost.Controls.Add(_txtNavSearch);

        // Flow top→bottom in add order (Dock.Top + BringToFront was reversing headers vs items).
        _navPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.SidebarBg,
            Padding = new Padding(0, 4, 0, 8),
            RightToLeft = RightToLeft.No,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        _navPanel.Resize += (_, _) => StretchNavChildren();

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
        AddNavSection(_navPanel, "daily", "التشغيل اليومي");
        AddNav(_navPanel, AppNavKeys.Dashboard, "\uE80F", "لوحة التحكم");
        AddNav(_navPanel, AppNavKeys.Pos, "\uE7BF", "نقطة البيع");
        AddNav(_navPanel, AppNavKeys.QuickReturn, "\uE7A7", "مرتجع سريع");
        AddNav(_navPanel, AppNavKeys.DebtCollection, "\uE8CB", "تحصيل ديون العملاء");
        AddNav(_navPanel, AppNavKeys.Customers, "\uE77B", "العملاء");
        AddNav(_navPanel, AppNavKeys.Cashbox, "\uE8C7", "الصندوق");

        AddNavSection(_navPanel, "stock", "المخزون والتوريد");
        AddNav(_navPanel, AppNavKeys.Inventory, "\uE8F1", "المخزون");
        AddNav(_navPanel, AppNavKeys.InventoryCount, "\uE9D9", "الجرد");
        AddNav(_navPanel, AppNavKeys.Purchases, "\uE7B8", "المشتريات");
        AddNav(_navPanel, AppNavKeys.PurchaseReturn, "\uE7A7", "مرتجع للموردين");
        AddNav(_navPanel, AppNavKeys.Suppliers, "\uE716", "الموردون");

        AddNavSection(_navPanel, "admin", "الإدارة");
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

        sidebar.Controls.Add(_navPanel);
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

    private static bool CanOpenQuickReturn(HashSet<string> allowed) =>
        allowed.Contains(AppNavKeys.QuickReturn) || allowed.Contains(AppNavKeys.Pos);

    private static bool CanOpenDebtCollection(HashSet<string> allowed) =>
        allowed.Contains(AppNavKeys.DebtCollection) || allowed.Contains(AppNavKeys.Customers);

    private static bool CanOpenNav(string key, HashSet<string> allowed) => key switch
    {
        AppNavKeys.QuickReturn => CanOpenQuickReturn(allowed),
        AppNavKeys.DebtCollection => CanOpenDebtCollection(allowed),
        AppNavKeys.PurchaseReturn => CanOpenPurchaseReturn(allowed),
        _ => allowed.Contains(key)
    };

    private static bool CanOpenPurchaseReturn(HashSet<string> allowed) =>
        allowed.Contains(AppNavKeys.PurchaseReturn) || allowed.Contains(AppNavKeys.Purchases);

    private const int NavSearchMaxLength = 20;

    private static readonly (string Id, string Title, string[] Keys)[] NavSections =
    [
        ("daily", "التشغيل اليومي", AppNavKeys.DailyOpsKeys),
        ("stock", "المخزون والتوريد", AppNavKeys.StockSupplyKeys),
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
        parent.Controls.Add(item);
        _navItems[key] = item;
    }

    private void AddNavSection(Control parent, string id, string title)
    {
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
        _sectionExpanded[id] = false;
    }

    private void ToggleSection(string id)
    {
        if (!_sectionExpanded.ContainsKey(id))
            return;
        _sectionExpanded[id] = !_sectionExpanded[id];
        ApplyNavLayout();
    }

    private void StretchNavChildren()
    {
        if (_navPanel is null) return;
        var w = Math.Max(40, _navPanel.ClientSize.Width - 4);
        foreach (Control c in _navPanel.Controls)
            c.Width = w;
    }

    private static void StyleNavSearch(KryptonTextBox txt)
    {
        var font = AppTheme.FontRegular(10.5f);
        txt.StateCommon.Border.Rounding = 8;
        txt.StateCommon.Border.Width = 1;
        txt.StateCommon.Border.Color1 = Color.FromArgb(51, 65, 85);
        txt.StateActive.Border.Color1 = AppTheme.Primary;
        txt.StateCommon.Back.Color1 = Color.FromArgb(30, 41, 59);
        txt.StateCommon.Content.Font = font;
        txt.StateCommon.Content.Color1 = Color.White;
        txt.StateCommon.Content.Padding = new Padding(10, 6, 10, 6);
        txt.AlwaysActive = false;
        AppTheme.ProtectInputBorders(txt);
    }

    private static bool MatchesQuery(string text, string query) =>
        text.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void ApplyNavLayout()
    {
        if (_navPanel is null || _txtNavSearch is null)
            return;

        var allowed = AppNavKeys.ResolveFor(_services.CurrentUser);
        var query = _txtNavSearch.Text.Trim();
        if (query.Length > NavSearchMaxLength)
            query = query[..NavSearchMaxLength];
        var searching = query.Length > 0;
        var anyMatch = false;

        _navPanel.SuspendLayout();
        foreach (var (id, title, keys) in NavSections)
        {
            var permitted = keys.Where(k => CanOpenNav(k, allowed)).ToArray();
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

            var showChildren = sectionVisible && (searching || _sectionExpanded[id]);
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
        var allowed = AppNavKeys.ResolveFor(_services.CurrentUser);
        if (!string.IsNullOrEmpty(_activeKey) && !CanOpenNav(_activeKey, allowed))
        {
            var homePreference = new[] { AppNavKeys.Dashboard, AppNavKeys.Pos, AppNavKeys.Customers };
            var fallback = homePreference.FirstOrDefault(k => CanOpenNav(k, allowed))
                ?? AppNavKeys.All.Select(x => x.Key).FirstOrDefault(k => CanOpenNav(k, allowed));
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
        var allowed = AppNavKeys.ResolveFor(_services.CurrentUser);
        if (!CanOpenNav(key, allowed))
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
        if (_expandSectionOnNavigate && !string.IsNullOrEmpty(parent.Id))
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
            "dashboard" => ("لوحة التحكم", "ملخص تشغيل الصيدلية"),
            "pos" => ("نقطة البيع", "مسح الباركود أو البحث عن الدواء"),
            "quick-return" => ("مرتجع سريع", "إرجاع أصناف مدفوعة بالكامل مع خصم دين اختياري"),
            "customer-debt-collection" => ("تحصيل ديون العملاء", "تحصيل الدين المستحق دون اختيار فاتورة"),
            "inventory" => ("المخزون", "الأدوية والتشغيلات والصلاحية"),
            "inventory-count" => ("الجرد", "مطابقة الكمية الدفترية مع الفعلي وتسوية الفروقات"),
            "purchases" => ("المشتريات", "فواتير الشراء وتوريد المخزون"),
            "purchase-return" => ("مرتجع للموردين", "اختيار فاتورة مشتريات ثم تسجيل المرتجع من تفاصيلها"),
            "customers" => ("العملاء", "حسابات العملاء والديون والدفعات"),
            "cashbox" => ("الصندوق", "رصيد الصندوق والسندات والمطابقة اليومية"),
            "suppliers" => ("الموردون", "حسابات الموردين والمستحقات والدفعات"),
            "reports" => ("التقارير", "المبيعات والمشتريات والأرباح"),
            "accounting" => ("المحاسبة", "القوائم المالية وميزان المراجعة وسلامة القيود"),
            "users" => ("المستخدمون", "الحسابات والصلاحيات وسجل النشاط"),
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
                "quick-return" => new QuickSaleReturnControl(_services),
                "customer-debt-collection" => new CustomerDebtCollectionControl(_services),
                "inventory" => new InventoryControl(_services),
                "inventory-count" => new InventoryCountControl(_services),
                "purchases" => new PurchasesControl(_services),
                "purchase-return" => new SupplierReturnControl(_services),
                "suppliers" => new SuppliersControl(_services),
                "customers" => new CustomersControl(_services),
                "cashbox" => new CashboxControl(_services),
                "reports" => new ReportsControl(_services),
                "accounting" => new AccountingControl(_services),
                "users" => new UsersControl(_services),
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
