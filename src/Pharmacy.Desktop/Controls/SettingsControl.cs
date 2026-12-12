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
    private readonly Label _lblSyncFeedback = new();
    private readonly KryptonDataGridView _gridOutbox = new();
    private KryptonButton _btnSyncNow = null!;
    private KryptonButton _btnRetryDead = null!;
    private KryptonButton _btnToggleToken = null!;
    private KryptonButton _btnShowMoreOutbox = null!;
    private const int OutboxPageSize = 10;
    private int _outboxVisibleLimit = OutboxPageSize;
    private string _storedCloudToken = string.Empty;
    private bool _cloudTokenDirty;
    private bool _tokenVisible;

    // Users
    private readonly KryptonDataGridView _gridUsers = new();
    private List<User> _users = [];
    private readonly PharmacyTabHost _tabs;
    private KryptonButton _btnSaveProfile = null!;
    private KryptonButton _btnSaveSync = null!;
    private Label _lblSaveState = null!;
    private ProfileSnapshot _baseline = ProfileSnapshot.Empty;
    private bool _saving;

    public SettingsControl(AppServices services, Action onSettingsSaved)
    {
        _services = services;
        _onSettingsSaved = onSettingsSaved;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        // No right padding so the RTL tab strip can sit against the sidebar edge.
        Padding = new Padding(12, 2, 0, 2);

        _tabs = new PharmacyTabHost(emphasized: true) { Dock = DockStyle.Fill };
        _tabs.SetBeforeSelect(ConfirmTabChange);
        _tabs.AddPage("بيانات الصيدلية", BuildProfileTab());
        _tabs.AddPage("المزامنة", BuildCloudSyncTab());
        _tabs.AddPage("المستخدمون", BuildUsersTab());
        _tabs.AddPage("النسخ الاحتياطي", BuildBackupTab());

        Controls.Add(_tabs);

        _services.SyncCoordinator.StatusChanged += OnSyncStatusChanged;
        HandleDestroyed += (_, _) => _services.SyncCoordinator.StatusChanged -= OnSyncStatusChanged;
    }

    private void OnSyncStatusChanged(Pharmacy.Core.Sync.SyncStatusSnapshot _)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(RefreshSyncOutbox);
    }

    public void ShowSyncTab() => _tabs.SelectPage(1);

    public bool HasUnsavedChanges => !_saving && CaptureProfile() != _baseline;

    private Panel BuildProfileTab()
    {
        var tab = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, Padding = new Padding(0), RightToLeft = RightToLeft.No };
        var card = AppTheme.CreateCardPanel(new Padding(20, 16, 20, 16));

        AppTheme.StyleTextBox(_txtPharmacyName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        AppTheme.StyleTextBox(_txtCurrency);
        AppTheme.StyleTextBox(_txtFooter);
        _txtAddress.CueHint.CueHintText = "حي…، المدينة";
        _txtPhone.CueHint.CueHintText = "07xxxxxxxx";

        _cmbPaperFormat.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbPaperFormat.Items.AddRange(["إيصال حراري 80 مم", "فاتورة مختصرة على ورق A5"]);
        AppTheme.StyleCombo(_cmbPaperFormat);

        _cmbPrinter.DropDownStyle = ComboBoxStyle.DropDownList;
        AppTheme.StyleCombo(_cmbPrinter);

        var captionH = AppTheme.FontBold(10.5f).Height + 4;
        var fieldH = AppTheme.InputHeight();
        var rowH = captionH + fieldH + 16;
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = rowH * 4,
            ColumnCount = 2,
            RowCount = 4,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        for (var i = 0; i < 4; i++)
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, rowH));

        AddTableField(table, "اسم الصيدلية (يظهر على الفواتير) *", _txtPharmacyName, 0, 0, captionH, fieldH);
        AddTableField(table, "رقم الهاتف", _txtPhone, 1, 0, captionH, fieldH);
        AddTableField(table, "العنوان", _txtAddress, 0, 1, captionH, fieldH);
        AddTableField(table, "رمز العملة *", _txtCurrency, 1, 1, captionH, fieldH);
        AddTableField(table, "رسالة أسفل الفاتورة", _txtFooter, 0, 2, captionH, fieldH);
        AddTableField(table, "حجم ورق الفاتورة المختصرة", _cmbPaperFormat, 1, 2, captionH, fieldH);
        AddTableField(table, "الطابعة (الافتراضي: طابعة ويندوز الافتراضية)", _cmbPrinter, 0, 3, captionH, fieldH);

        _btnSaveProfile = new KryptonButton { Text = "حفظ الإعدادات" };
        AppTheme.StylePrimaryButton(_btnSaveProfile, 10.5f);
        _btnSaveProfile.Click += (_, _) => SaveProfileAndCloudSettings(_btnSaveProfile);
        _lblSaveState = new Label
        {
            ForeColor = AppTheme.PrimaryDark,
            Font = AppTheme.FontBold(10.5f),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false
        };
        var saveRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = _btnSaveProfile.Height + 18,
            BackColor = Color.White,
            Padding = new Padding(12, 10, 12, 4),
            RightToLeft = RightToLeft.No
        };
        saveRow.Controls.Add(_lblSaveState);
        saveRow.Controls.Add(_btnSaveProfile);
        saveRow.Resize += (_, _) =>
        {
            _btnSaveProfile.Top = saveRow.Padding.Top;
            _btnSaveProfile.Left = Math.Max(saveRow.Padding.Left, saveRow.Width - saveRow.Padding.Right - _btnSaveProfile.Width);
            var gap = 20;
            _lblSaveState.SetBounds(
                saveRow.Padding.Left,
                saveRow.Padding.Top,
                Math.Max(40, _btnSaveProfile.Left - saveRow.Padding.Left - gap),
                _btnSaveProfile.Height);
        };

        card.Height = table.Height + saveRow.Height + card.Padding.Vertical;
        card.Controls.Add(saveRow);
        card.Controls.Add(table);
        tab.Controls.Add(card);
        tab.Resize += (_, _) => PlaceContentCard(tab, card, 920);
        return tab;
    }

    private static void PlaceContentCard(Control host, Control card, int maxWidth)
    {
        var width = Math.Min(maxWidth, Math.Max(520, host.ClientSize.Width));
        card.Width = width;
        card.Top = 0;
        card.Left = Math.Max(0, host.ClientSize.Width - width);
    }

    private Panel BuildCloudSyncTab()
    {
        // Dock.None stack + AutoScroll: docked Fill/Top children of the tab break page scroll.
        var tab = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(4),
            RightToLeft = RightToLeft.Yes,
            AutoScroll = true
        };

        var fieldStack = AppTheme.FieldStackHeight() + 10;
        var pairH = AppTheme.InputHeight() + 28;
        var btnH = Math.Max(34, AppTheme.InputHeight() - 4);
        var identityH = AppTheme.FontRegular(9f).Height + 6;
        var statsH = AppTheme.FontBold(9.5f).Height + 6;
        var feedbackH = AppTheme.FontRegular(9.5f).Height + 8;
        var checkH = 32;
        var actionsH = btnH + 12;
        var configPad = 28;
        var configH = identityH + statsH + feedbackH + pairH + (fieldStack * 2) + checkH + actionsH + configPad;
        const int queueH = 400;
        const int stackGap = 10;

        var stack = new Panel
        {
            Location = Point.Empty,
            Width = 800,
            Height = configH + stackGap + queueH,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes
        };

        var configCard = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 10));
        configCard.Dock = DockStyle.Top;
        configCard.Height = configH;
        configCard.MinimumSize = new Size(0, configH);

        _lblSyncIdentity.Font = AppTheme.FontRegular(9f);
        _lblSyncIdentity.ForeColor = AppTheme.TextMuted;
        _lblSyncIdentity.Dock = DockStyle.Top;
        _lblSyncIdentity.Height = identityH;
        _lblSyncIdentity.RightToLeft = RightToLeft.Yes;
        _lblSyncIdentity.TextAlign = ContentAlignment.MiddleRight;

        _lblSyncStats.Font = AppTheme.FontBold(9.5f);
        _lblSyncStats.ForeColor = AppTheme.PrimaryDark;
        _lblSyncStats.Dock = DockStyle.Top;
        _lblSyncStats.Height = statsH;
        _lblSyncStats.RightToLeft = RightToLeft.Yes;
        _lblSyncStats.TextAlign = ContentAlignment.MiddleRight;

        _lblSyncFeedback.Font = AppTheme.FontRegular(9.5f);
        _lblSyncFeedback.ForeColor = AppTheme.TextMuted;
        _lblSyncFeedback.Dock = DockStyle.Top;
        _lblSyncFeedback.Height = feedbackH;
        _lblSyncFeedback.RightToLeft = RightToLeft.Yes;
        _lblSyncFeedback.TextAlign = ContentAlignment.MiddleRight;
        _lblSyncFeedback.Text = "";

        var pairRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = pairH,
            BackColor = AppTheme.PrimaryLight,
            Padding = new Padding(10, 8, 10, 8),
            RightToLeft = RightToLeft.Yes
        };
        StyleSyncTextBox(_txtPairingToken, "الصق رمز الربط هنا…");
        var pairingFrame = FrameSyncInput(_txtPairingToken);
        pairingFrame.Dock = DockStyle.Fill;
        var btnPair = new KryptonButton { Text = "تطبيق رمز الربط السريع", Dock = DockStyle.Left, Width = 175 };
        AppTheme.StylePrimaryButton(btnPair, 9f);
        UniformSyncActionButton(btnPair, btnH, 175);
        btnPair.Click += (_, _) => ApplyPairingToken();
        var lblPair = new Label
        {
            Text = "الربط السريع:",
            Dock = DockStyle.Right,
            Width = 120,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.Yes
        };
        pairRow.Controls.Add(pairingFrame);
        pairRow.Controls.Add(btnPair);
        pairRow.Controls.Add(lblPair);

        StyleSyncTextBox(_txtCloudUrl, "https://cloud.example/");
        // URL is Latin/LTR — RTL cue text can look like a broken «U».
        _txtCloudUrl.RightToLeft = RightToLeft.No;
        _txtCloudUrl.TextAlign = HorizontalAlignment.Left;
        StyleSyncTextBox(_txtCloudToken, "مفتاح الأمان…");
        _txtCloudToken.UseSystemPasswordChar = true;
        _txtCloudToken.TextChanged += (_, _) =>
        {
            if (_txtCloudToken.Focused)
                _cloudTokenDirty = true;
        };

        var urlField = BuildStackedSyncField("رابط الخادم (HTTPS)", FrameSyncInput(_txtCloudUrl), fieldStack);
        var tokenField = BuildStackedSyncField("مفتاح الأمان (مشفّر محلياً)", BuildTokenFieldHost(), fieldStack);

        var checkRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = checkH,
            BackColor = Color.White,
            Padding = new Padding(4, 4, 4, 0),
            RightToLeft = RightToLeft.Yes
        };
        _chkSyncEnabled.Text = "تفعيل المزامنة التلقائية عند توفر الإنترنت";
        _chkSyncEnabled.Dock = DockStyle.Fill;
        AppTheme.StyleCheck(_chkSyncEnabled);
        checkRow.Controls.Add(_chkSyncEnabled);

        var actionsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = actionsH,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.White,
            Padding = new Padding(0, 6, 0, 2),
            RightToLeft = RightToLeft.Yes
        };
        actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));
        actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));
        actionsRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _btnSaveSync = new KryptonButton { Text = "حفظ إعدادات السحابة", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
        AppTheme.StylePrimaryButton(_btnSaveSync, 10f);
        UniformSyncActionButton(_btnSaveSync, btnH, 140);
        _btnSaveSync.Click += (_, _) => SaveCloudSettings();

        _btnSyncNow = new KryptonButton { Text = "مزامنة الآن", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
        AppTheme.StyleSuccessButton(_btnSyncNow, 10f);
        UniformSyncActionButton(_btnSyncNow, btnH, 120);
        _btnSyncNow.Click += async (_, _) => await RunSyncNowAsync();

        _btnRetryDead = new KryptonButton { Text = "إعادة محاولة المرفوضة", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0), Enabled = false };
        AppTheme.StyleSecondaryButton(_btnRetryDead, 10f);
        UniformSyncActionButton(_btnRetryDead, btnH, 150);
        _btnRetryDead.Click += async (_, _) => await RetryDeadLettersAsync();

        // RTL columns: col0 = rightmost.
        actionsRow.Controls.Add(_btnSaveSync, 0, 0);
        actionsRow.Controls.Add(_btnSyncNow, 1, 0);
        actionsRow.Controls.Add(_btnRetryDead, 2, 0);

        // Dock.Top: last added = topmost.
        configCard.Controls.Add(actionsRow);
        configCard.Controls.Add(checkRow);
        configCard.Controls.Add(tokenField);
        configCard.Controls.Add(urlField);
        configCard.Controls.Add(pairRow);
        configCard.Controls.Add(_lblSyncFeedback);
        configCard.Controls.Add(_lblSyncStats);
        configCard.Controls.Add(_lblSyncIdentity);

        var queueCard = AppTheme.CreateCardPanel(new Padding(12));
        queueCard.Dock = DockStyle.Top;
        queueCard.Height = queueH;
        queueCard.MinimumSize = new Size(0, queueH);

        var gap = new Panel
        {
            Dock = DockStyle.Top,
            Height = stackGap,
            BackColor = AppTheme.CanvasBg
        };

        var queueTitle = new Label
        {
            Text = "قائمة انتظار المزامنة (تُسجَّل محلياً وتُرفع عند الاتصال)",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 28,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.Yes
        };

        _btnShowMoreOutbox = new KryptonButton
        {
            Text = "إظهار المزيد",
            Dock = DockStyle.Bottom,
            Height = btnH,
            Visible = false
        };
        AppTheme.StyleSecondaryButton(_btnShowMoreOutbox, 9.5f);
        UniformSyncActionButton(_btnShowMoreOutbox, btnH, 160);
        _btnShowMoreOutbox.Click += (_, _) => ShowMoreOutboxRows();

        ConfigureOutboxGrid();
        // Fill first, then Bottom, then Top — grid keeps the remaining viewport and scrolls.
        queueCard.Controls.Add(_gridOutbox);
        queueCard.Controls.Add(_btnShowMoreOutbox);
        queueCard.Controls.Add(queueTitle);

        // Dock.Top inside stack: last added sits highest.
        stack.Controls.Add(queueCard);
        stack.Controls.Add(gap);
        stack.Controls.Add(configCard);
        tab.Controls.Add(stack);

        void LayoutStack()
        {
            var w = Math.Max(320, tab.ClientSize.Width - tab.Padding.Horizontal);
            // Reserve scrollbar gutter so content width is stable when scroll appears.
            w = Math.Max(280, w - SystemInformation.VerticalScrollBarWidth);
            stack.Width = w;
            configCard.Height = configH;
            queueCard.Height = queueH;
            stack.Height = configH + stackGap + queueH;
            tab.AutoScrollMinSize = new Size(0, stack.Height + 8);
        }
        tab.Resize += (_, _) => LayoutStack();
        tab.HandleCreated += (_, _) => tab.BeginInvoke(LayoutStack);
        return tab;
    }

    private static void StyleSyncTextBox(KryptonTextBox txt, string cue)
    {
        AppTheme.StyleTextBox(txt);
        if (txt.RightToLeft != RightToLeft.No)
            txt.RightToLeft = RightToLeft.Yes;
        txt.CueHint.CueHintText = cue;
        txt.AlwaysActive = false;
    }

    /// <summary>
    /// Painted 4-side frame + inset bounds (not Dock.Fill) so Krypton cannot cover the top stroke.
    /// </summary>
    private static Panel FrameSyncInput(KryptonTextBox txt)
    {
        AppTheme.HideInputBorder(txt);
        try { txt.TextBox.BorderStyle = BorderStyle.None; } catch { /* designer/runtime */ }

        var shell = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            MinimumSize = new Size(0, AppTheme.InputHeight())
        };
        txt.Dock = DockStyle.None;
        const int inset = 5;
        void LayoutInner()
        {
            var w = Math.Max(8, shell.ClientSize.Width - inset * 2);
            var h = Math.Max(8, shell.ClientSize.Height - inset * 2);
            txt.SetBounds(inset, inset, w, h);
        }
        void PaintFrame(object? _, PaintEventArgs e)
        {
            var focused = txt.ContainsFocus;
            var color = focused ? AppTheme.Primary : AppTheme.InputBorder;
            var rect = new Rectangle(1, 1, Math.Max(2, shell.ClientSize.Width - 3), Math.Max(2, shell.ClientSize.Height - 3));
            using var pen = new Pen(color, 2f);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            e.Graphics.DrawRectangle(pen, rect);
        }
        shell.Paint += PaintFrame;
        shell.Resize += (_, _) => LayoutInner();
        shell.HandleCreated += (_, _) => LayoutInner();
        txt.Enter += (_, _) => shell.Invalidate();
        txt.Leave += (_, _) => shell.Invalidate();
        shell.Controls.Add(txt);
        return shell;
    }

    private void ConfigureOutboxGrid()
    {
        _gridOutbox.Dock = DockStyle.Fill;
        AppTheme.StyleDataGrid(_gridOutbox);
        _gridOutbox.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _gridOutbox.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        _gridOutbox.ScrollBars = ScrollBars.Both;
        _gridOutbox.ColumnHeadersHeight = 40;
        _gridOutbox.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _gridOutbox.RowTemplate.Height = 36;
        _gridOutbox.AllowUserToResizeRows = false;
        _gridOutbox.Columns.Clear();
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn { Name = "Seq", HeaderText = "#", Width = 56, MinimumWidth = 48, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn { Name = "Type", HeaderText = "الكيان", Width = 110, MinimumWidth = 90, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn { Name = "Op", HeaderText = "العملية", Width = 90, MinimumWidth = 80, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "الحالة", Width = 120, MinimumWidth = 100, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn { Name = "Retries", HeaderText = "المحاولات", Width = 90, MinimumWidth = 80, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn { Name = "Created", HeaderText = "وقت التسجيل", Width = 150, MinimumWidth = 130, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Error",
            HeaderText = "آخر خطأ",
            Width = 280,
            MinimumWidth = 160,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None
        });
        _gridOutbox.CellFormatting += GridOutboxOnCellFormatting;
        // Ensure wheel/bar scroll reaches the grid even when a cell is not editing.
        _gridOutbox.Enter += (_, _) => _gridOutbox.Focus();
        _gridOutbox.MouseEnter += (_, _) =>
        {
            if (!_gridOutbox.ContainsFocus)
                _gridOutbox.Focus();
        };
    }

    private static void UniformSyncActionButton(KryptonButton btn, int height, int minWidth)
    {
        btn.AutoSize = false;
        btn.MinimumSize = new Size(minWidth, height);
        btn.Height = height;
        if (btn.Dock == DockStyle.None && btn.Width < minWidth)
            btn.Width = minWidth;
    }

    private static Panel BuildStackedSyncField(string label, Control ctrl, int height)
    {
        var captionH = AppTheme.CaptionHeight();
        var fieldH = AppTheme.InputHeight();
        ctrl.MinimumSize = new Size(ctrl.MinimumSize.Width, fieldH);
        ctrl.Dock = DockStyle.Fill;
        ctrl.Margin = new Padding(0);

        var host = new Panel
        {
            Dock = DockStyle.Top,
            Height = height,
            BackColor = Color.White,
            Padding = new Padding(4, 4, 4, 8),
            RightToLeft = RightToLeft.Yes
        };
        // Fill first, then Top caption (last-added docks first) — leaves room for full 4-side border.
        host.Controls.Add(ctrl);
        host.Controls.Add(new Label
        {
            Text = label,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = captionH,
            RightToLeft = RightToLeft.Yes,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(0, 0, 0, 2)
        });
        return host;
    }

    private void ShowMoreOutboxRows()
    {
        _outboxVisibleLimit += OutboxPageSize;
        RefreshSyncOutbox();
    }

    private Control BuildTokenFieldHost()
    {
        var host = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            MinimumSize = new Size(0, AppTheme.InputHeight())
        };
        _btnToggleToken = new KryptonButton
        {
            Text = "إظهار",
            Dock = DockStyle.Left,
            Width = 72,
            Margin = new Padding(0)
        };
        AppTheme.StyleSecondaryButton(_btnToggleToken, 9f);
        UniformSyncActionButton(_btnToggleToken, AppTheme.InputHeight(), 72);
        _btnToggleToken.Click += (_, _) => ToggleCloudTokenVisibility();

        var framed = FrameSyncInput(_txtCloudToken);
        framed.Dock = DockStyle.Fill;
        host.Controls.Add(framed);
        host.Controls.Add(_btnToggleToken);
        return host;
    }

    private void ToggleCloudTokenVisibility()
    {
        _tokenVisible = !_tokenVisible;
        _txtCloudToken.UseSystemPasswordChar = !_tokenVisible;
        _btnToggleToken.Text = _tokenVisible ? "إخفاء" : "إظهار";
        _txtCloudToken.Focus();
    }

    private void GridOutboxOnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _gridOutbox.Columns[e.ColumnIndex].Name != "Status")
            return;

        var statusText = e.Value?.ToString() ?? "";
        var row = _gridOutbox.Rows[e.RowIndex];
        if (statusText.Contains("بانتظار", StringComparison.Ordinal) || statusText.Contains("قيد", StringComparison.Ordinal))
        {
            e.CellStyle.ForeColor = AppTheme.TextMuted;
            e.CellStyle.Font = AppTheme.FontBold(9.5f);
            row.DefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        }
        else if (statusText.Contains("تمت", StringComparison.Ordinal) || statusText.Contains("نجاح", StringComparison.Ordinal))
        {
            e.CellStyle.ForeColor = AppTheme.PrimaryDark;
            e.CellStyle.Font = AppTheme.FontBold(9.5f);
            row.DefaultCellStyle.BackColor = AppTheme.PrimaryLight;
        }
        else if (statusText.Contains("مرفوضة", StringComparison.Ordinal))
        {
            e.CellStyle.ForeColor = Color.White;
            e.CellStyle.BackColor = AppTheme.SidebarBg;
            e.CellStyle.Font = AppTheme.FontBold(9.5f);
            row.DefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
        }
    }

    private Panel BuildUsersTab()
    {
        var tab = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, Padding = new Padding(4), RightToLeft = RightToLeft.Yes };
        var card = AppTheme.CreateCardPanel(new Padding(14));
        card.Dock = DockStyle.Fill;

        var intro = new Label
        {
            Text = "إدارة حسابات وصلاحيات الموظفين",
            Font = AppTheme.FontBold(12f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = AppTheme.FontBold(12f).Height + 10,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false
        };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = AppTheme.InputHeight() + 8, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.White };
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
        card.Controls.Add(intro);
        tab.Controls.Add(card);
        return tab;
    }

    private Panel BuildBackupTab()
    {
        var tab = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg, Padding = new Padding(4), RightToLeft = RightToLeft.Yes };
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
        => AddTableField(table, label, ctrl, col, row, AppTheme.FontBold(10.5f).Height + 4, AppTheme.InputHeight());

    private static void AddTableField(
        TableLayoutPanel table,
        string label,
        Control ctrl,
        int col,
        int row,
        int captionHeight,
        int fieldHeight)
    {
        ctrl.Height = fieldHeight;
        ctrl.MinimumSize = new Size(ctrl.MinimumSize.Width, fieldHeight);
        ctrl.Dock = DockStyle.Top;
        ctrl.Margin = new Padding(0, 6, 0, 0);
        var p = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 2, 12, 8),
            BackColor = Color.White
        };
        p.Controls.Add(ctrl);
        p.Controls.Add(new Label
        {
            Text = label,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = captionHeight,
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = false,
            Padding = new Padding(0, 0, 0, 2)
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
        SetCloudTokenDisplay(s.CloudApiToken);
        _chkSyncEnabled.Checked = s.SyncEnabled;
        _baseline = CaptureProfile();
        _lblSaveState.Text = "";

        RefreshSyncOutbox();
        RefreshUsers();
    }

    private void SetCloudTokenDisplay(string token)
    {
        _storedCloudToken = token ?? string.Empty;
        _cloudTokenDirty = false;
        _tokenVisible = false;
        _txtCloudToken.UseSystemPasswordChar = true;
        if (_btnToggleToken is not null)
            _btnToggleToken.Text = "إظهار";
        _txtCloudToken.Text = MaskCloudToken(_storedCloudToken);
    }

    private static string MaskCloudToken(string token)
    {
        if (string.IsNullOrEmpty(token))
            return string.Empty;
        if (token.Length <= 4)
            return new string('•', Math.Max(6, token.Length));
        return new string('•', Math.Max(8, token.Length - 4)) + token[^4..];
    }

    private string ResolveCloudTokenForSave()
    {
        if (!_cloudTokenDirty)
            return _storedCloudToken.Trim();
        var typed = _txtCloudToken.Text.Trim();
        // Ignore unchanged mask text so we never overwrite the real secret with bullets.
        if (typed == MaskCloudToken(_storedCloudToken))
            return _storedCloudToken.Trim();
        return typed;
    }

    private void RefreshSyncOutbox()
    {
        if (IsDisposed) return;

        var state = _services.Settings.GetSyncState();
        var (pending, dead, synced) = _services.SyncRepo.GetOutboxCounts();
        var snap = _services.SyncCoordinator.GetCurrentStatus();
        var total = pending + dead + synced;

        _lblSyncIdentity.Text =
            $"معرف الصيدلية: {state.PharmacyId}   |   كود الجهاز: {state.DeviceCode}   |   آخر مزامنة ناجحة: {(string.IsNullOrEmpty(state.LastSuccessfulSyncAtUtc) ? "لم تتم بعد" : UtcClock.FormatLocalDateTime(state.LastSuccessfulSyncAtUtc))}";
        _lblSyncStats.Text = $"بانتظار الرفع: {pending}   |   تمت مزامنتها: {synced}   |   مرفوضة: {dead}"
            + (snap.IsSyncing ? "   |   جاري المزامنة…" : "");

        if (_btnRetryDead is not null)
            _btnRetryDead.Enabled = dead > 0;

        if (_outboxVisibleLimit < OutboxPageSize)
            _outboxVisibleLimit = OutboxPageSize;
        if (total > 0 && _outboxVisibleLimit > total)
            _outboxVisibleLimit = Math.Max(OutboxPageSize, total);

        var items = _services.SyncRepo.GetRecentOutboxItems(_outboxVisibleLimit);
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
                string.IsNullOrWhiteSpace(item.LastError) ? "-" : item.LastError);
        }

        UpdateOutboxShowMoreButton(total, items.Count);
    }

    private void UpdateOutboxShowMoreButton(int total, int shown)
    {
        if (_btnShowMoreOutbox is null)
            return;

        var remaining = Math.Max(0, total - shown);
        _btnShowMoreOutbox.Visible = remaining > 0;
        if (remaining <= 0)
            return;

        _btnShowMoreOutbox.Enabled = true;
        _btnShowMoreOutbox.Text = $"إظهار المزيد ({remaining} متبقية)";
    }

    private void SetSyncFeedback(string message, Color color)
    {
        _lblSyncFeedback.Text = message;
        _lblSyncFeedback.ForeColor = color;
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

    private void SaveProfileAndCloudSettings(KryptonButton source)
    {
        var name = _txtPharmacyName.Text.Trim();
        var currency = _txtCurrency.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowSaveResult("اسم الصيدلية مطلوب.", false);
            KryptonMessageBox.Show(this, "اسم الصيدلية مطلوب ولا يمكن أن يكون فارغاً.", "تحقق",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            _txtPharmacyName.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(currency))
        {
            ShowSaveResult("رمز العملة مطلوب.", false);
            KryptonMessageBox.Show(this, "رمز العملة مطلوب. أبقِ الرمز الحالي أو اكتب رمزاً جديداً.", "تحقق",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            _txtCurrency.Focus();
            return;
        }

        _btnSaveProfile.Enabled = false;
        _btnSaveSync.Enabled = false;
        _saving = true;
        try
        {
            var s = _services.Settings.GetSettings();
            s.PharmacyName = name;
            s.Phone = _txtPhone.Text.Trim();
            s.Address = _txtAddress.Text.Trim();
            s.CurrencySymbol = currency;
            s.ReceiptFooter = _txtFooter.Text.Trim();
            s.PrinterFormat = _cmbPaperFormat.SelectedIndex == 1 ? PrinterFormats.A5 : PrinterFormats.Thermal80mm;
            s.PrinterName = _cmbPrinter.SelectedIndex <= 0 ? string.Empty : (_cmbPrinter.SelectedItem?.ToString() ?? string.Empty);
            s.CloudBaseUrl = _txtCloudUrl.Text.Trim();
            s.CloudApiToken = ResolveCloudTokenForSave();
            s.SyncEnabled = _chkSyncEnabled.Checked;

            _services.Settings.SaveSettings(s);
            _services.RefreshSettings();
            _services.SyncCoordinator.NotifyLocalChange();
            _onSettingsSaved();
            SetCloudTokenDisplay(s.CloudApiToken);
            _baseline = CaptureProfile();
            RefreshSyncOutbox();
            ShowSaveResult("تم حفظ الإعدادات", true);
            KryptonMessageBox.Show(this, "تم حفظ الإعدادات.", "تم الحفظ",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            ShowSaveResult("تعذر حفظ الإعدادات.", false);
            KryptonMessageBox.Show(this, ex.Message, "تعذر حفظ الإعدادات",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
        finally
        {
            _saving = false;
            _btnSaveProfile.Enabled = true;
            _btnSaveSync.Enabled = true;
            _ = source;
        }
    }

    private void ShowSaveResult(string text, bool success)
    {
        _lblSaveState.Text = text;
        _lblSaveState.ForeColor = success ? AppTheme.PrimaryDark : AppTheme.SidebarBg;
    }

    private bool ConfirmTabChange(int from, int to)
    {
        if (from == to || !HasUnsavedChanges)
            return true;
        var answer = KryptonMessageBox.Show(this,
            "توجد تغييرات غير محفوظة. الانتقال يبقيها في الحقول دون حفظها. هل تريد المتابعة؟",
            "تغييرات غير محفوظة",
            KryptonMessageBoxButtons.YesNo,
            KryptonMessageBoxIcon.Warning);
        return answer == DialogResult.Yes;
    }

    private ProfileSnapshot CaptureProfile() => new(
        _txtPharmacyName.Text.Trim(),
        _txtPhone.Text.Trim(),
        _txtAddress.Text.Trim(),
        _txtCurrency.Text.Trim(),
        _txtFooter.Text.Trim(),
        _cmbPaperFormat.SelectedIndex,
        _cmbPrinter.SelectedIndex,
        _txtCloudUrl.Text.Trim(),
        ResolveCloudTokenForSave(),
        _chkSyncEnabled.Checked);

    private readonly record struct ProfileSnapshot(
        string Name,
        string Phone,
        string Address,
        string Currency,
        string Footer,
        int Paper,
        int Printer,
        string Url,
        string Token,
        bool Sync)
    {
        public static ProfileSnapshot Empty { get; } = new("", "", "", "", "", -1, -1, "", "", false);
    }

    private void ApplyPairingToken()
    {
        if (!_services.Settings.TryApplyPairingToken(_txtPairingToken.Text, out var err))
        {
            SetSyncFeedback(err, AppTheme.SidebarBg);
            KryptonMessageBox.Show(this, err, "خطأ في رمز الربط", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            return;
        }

        _txtPairingToken.Clear();
        RefreshData();
        _services.SyncCoordinator.NotifyLocalChange();
        SetSyncFeedback("تم تطبيق رمز الربط وحفظ الإعدادات محلياً (التوكن مشفّر).", AppTheme.PrimaryDark);
        KryptonMessageBox.Show(this,
            "تم تفعيل الربط السحابي بنجاح. التوكن محفوظ مشفّراً محلياً، وستبدأ المزامنة التلقائية عند توفر الإنترنت.",
            "تم الربط", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
    }

    private void SaveCloudSettings()
    {
        var url = _txtCloudUrl.Text.Trim();
        var token = ResolveCloudTokenForSave();
        var enabled = _chkSyncEnabled.Checked;

        if (enabled || !string.IsNullOrWhiteSpace(url) || !string.IsNullOrWhiteSpace(token))
        {
            if (!IsValidCloudUrl(url))
            {
                const string msg = "أدخل رابط خادم صالحاً يبدأ بـ HTTPS (أو http://localhost للتطوير).";
                SetSyncFeedback(msg, AppTheme.SidebarBg);
                KryptonMessageBox.Show(this, msg, "رابط غير صالح", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
                _txtCloudUrl.Focus();
                return;
            }

            if (enabled && string.IsNullOrWhiteSpace(token))
            {
                const string msg = "مفتاح الأمان مطلوب عند تفعيل المزامنة التلقائية.";
                SetSyncFeedback(msg, AppTheme.SidebarBg);
                KryptonMessageBox.Show(this, msg, "مفتاح الأمان", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
                _txtCloudToken.Focus();
                return;
            }
        }

        _btnSaveSync.Enabled = false;
        _saving = true;
        try
        {
            var s = _services.Settings.GetSettings();
            s.CloudBaseUrl = url;
            s.CloudApiToken = token;
            s.SyncEnabled = enabled;
            _services.Settings.SaveSettings(s);
            _services.RefreshSettings();
            _services.SyncCoordinator.NotifyLocalChange();
            _onSettingsSaved();
            SetCloudTokenDisplay(token);
            _baseline = CaptureProfile();
            RefreshSyncOutbox();
            SetSyncFeedback("تم حفظ إعدادات السحابة بنجاح.", AppTheme.PrimaryDark);
            KryptonMessageBox.Show(this, "تم حفظ إعدادات السحابة. مفتاح الأمان مخزَّن مشفّراً على هذا الجهاز.",
                "تم الحفظ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            SetSyncFeedback("تعذر حفظ إعدادات السحابة.", AppTheme.SidebarBg);
            KryptonMessageBox.Show(this, ex.Message, "تعذر الحفظ", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
        finally
        {
            _saving = false;
            _btnSaveSync.Enabled = true;
        }
    }

    private static bool IsValidCloudUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;
        if (!Uri.TryCreate(rawUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var uri))
            return false;
        var isLocal = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1";
        return uri.Scheme == Uri.UriSchemeHttps || (isLocal && uri.Scheme == Uri.UriSchemeHttp);
    }

    private async Task RunSyncNowAsync()
    {
        _btnSyncNow.Enabled = false;
        SetSyncFeedback("جاري المزامنة…", AppTheme.TextMuted);
        try
        {
            var before = _services.SyncRepo.GetOutboxCounts();
            var status = await _services.SyncCoordinator.SyncNowAsync().ConfigureAwait(true);
            RefreshSyncOutbox();
            var after = _services.SyncRepo.GetOutboxCounts();

            if (!status.IsCloudConfigured)
            {
                var msg = status.LastError ?? "لم يتم إعداد المزامنة. احفظ رابط HTTPS ومفتاح الأمان أولاً.";
                SetSyncFeedback(msg, AppTheme.SidebarBg);
                KryptonMessageBox.Show(this, msg, "المزامنة", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
                return;
            }

            if (!status.IsOnline)
            {
                var msg = status.LastError ?? "لا يتوفر اتصال بالإنترنت. ستُرفع العمليات تلقائياً عند عودة الاتصال.";
                SetSyncFeedback(msg, AppTheme.SidebarBg);
                KryptonMessageBox.Show(this, msg, "بدون إنترنت", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
                return;
            }

            var uploaded = Math.Max(0, before.PendingCount - after.PendingCount);
            if (!string.IsNullOrWhiteSpace(status.LastError) && uploaded == 0 && after.PendingCount > 0)
            {
                SetSyncFeedback(status.LastError, AppTheme.SidebarBg);
                KryptonMessageBox.Show(this, status.LastError, "فشل المزامنة", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
                return;
            }

            var msgOk = uploaded > 0
                ? $"اكتملت المزامنة. رُفع {uploaded} عنصراً. بانتظار: {after.PendingCount} — مرفوضة: {after.DeadLetterCount}."
                : after.PendingCount == 0
                    ? "لا توجد عناصر بانتظار الرفع. المزامنة محدّثة."
                    : $"انتهت المحاولة. بانتظار: {after.PendingCount} — مرفوضة: {after.DeadLetterCount}.";
            SetSyncFeedback(msgOk, AppTheme.PrimaryDark);
            KryptonMessageBox.Show(this, msgOk, "نتيجة المزامنة", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            RefreshSyncOutbox();
            SetSyncFeedback(ex.Message, AppTheme.SidebarBg);
            KryptonMessageBox.Show(this, ex.Message, "فشل المزامنة", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Error);
        }
        finally
        {
            _btnSyncNow.Enabled = true;
        }
    }

    private async Task RetryDeadLettersAsync()
    {
        var dead = _services.SyncRepo.GetOutboxCounts().DeadLetterCount;
        if (dead <= 0)
        {
            SetSyncFeedback("لا توجد عناصر مرفوضة لإعادة المحاولة.", AppTheme.TextMuted);
            return;
        }

        _btnRetryDead.Enabled = false;
        SetSyncFeedback($"إعادة جدولة {dead} عنصراً مرفوضاً…", AppTheme.TextMuted);
        try
        {
            _services.SyncRepo.RetryAllDeadLetters();
            RefreshSyncOutbox();
            await RunSyncNowAsync().ConfigureAwait(true);
        }
        finally
        {
            RefreshSyncOutbox();
        }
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
        AppTheme.StyleCombo(cmbRole);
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
        var host = AppTheme.ClientHost(dlg);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        dlg.AcceptButton = btnSave;

        AppTheme.PolishText(dlg);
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
        var host = AppTheme.ClientHost(dlg);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        dlg.AcceptButton = btnOk;

        AppTheme.PolishText(dlg);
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
