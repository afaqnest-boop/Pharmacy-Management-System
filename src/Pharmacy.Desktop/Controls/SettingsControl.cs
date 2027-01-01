using Pharmacy.Core.Security;
using System.Diagnostics;
using System.Drawing.Printing;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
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
    private readonly CurrencyPicker _currency;
    private readonly KryptonTextBox _txtFooter = new();
    private readonly KryptonComboBox _cmbPaperFormat = new();
    private readonly KryptonComboBox _cmbPrinter = new();

    // Sales controls
    private readonly KryptonNumericUpDown _numDiscountAlert = new();
    private readonly KryptonNumericUpDown _numExpiryAlertDays = new();
    private readonly KryptonNumericUpDown _numMaxShortage = new();
    private readonly KryptonComboBox _cmbCreditLimitMode = new();

    // Cloud Sync
    private readonly KryptonTextBox _txtCloudUrl = new();
    private readonly KryptonTextBox _txtCloudToken = new();
    private readonly KryptonTextBox _txtPairingToken = new();
    private readonly KryptonCheckBox _chkSyncEnabled = new();
    private readonly Label _lblSyncIdentity = new();
    private readonly Label _lblSyncStats = new();
    private readonly Label _lblSyncFeedback = new();
    private Label _lblBackupHint = null!;
    private readonly KryptonDataGridView _gridOutbox = new();
    private KryptonButton _btnSyncNow = null!;
    private KryptonButton _btnRetryDead = null!;
    private KryptonButton _btnToggleToken = null!;
    private GridPagerBar _outboxPager = null!;
    private const int OutboxPageSize = GridPaging.PageSize;
    private string _storedCloudToken = string.Empty;
    private bool _cloudTokenDirty;
    private bool _tokenVisible;

    private readonly PharmacyTabHost _tabs;
    private KryptonButton _btnSaveProfile = null!;
    private KryptonButton _btnSaveSync = null!;
    private Label _lblSaveState = null!;
    private ProfileSnapshot _baseline = ProfileSnapshot.Empty;
    private bool _saving;

    public SettingsControl(AppServices services, Action onSettingsSaved)
    {
        services.RequireScreen(AppNavKeys.Settings);
        _services = services;
        _onSettingsSaved = onSettingsSaved;
        _currency = new CurrencyPicker(AccessPolicy.IsAdmin(services.CurrentUser));

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        // No right padding so the RTL tab strip can sit against the sidebar edge.
        Padding = new Padding(12, 2, 0, 2);

        _tabs = new PharmacyTabHost(emphasized: true) { Dock = DockStyle.Fill };
        _tabs.SetBeforeSelect(ConfirmTabChange);
        _tabs.AddPage(TabTitles[0], BuildProfileTab());
        _tabs.AddPage(TabTitles[1], BuildCloudSyncTab());
        _tabs.AddPage(TabTitles[2], BuildBackupTab());
        _tabs.AlignTabsForArabic();

        Controls.Add(_tabs);

        _services.SyncCoordinator.StatusChanged += OnSyncStatusChanged;
        HandleDestroyed += (_, _) => _services.SyncCoordinator.StatusChanged -= OnSyncStatusChanged;
    }

    private void OnSyncStatusChanged(Pharmacy.Core.Sync.SyncStatusSnapshot _)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(RefreshSyncOutbox);
    }

    public static readonly string[] TabTitles = ["بيانات الصيدلية", "المزامنة", "النسخ الاحتياطي"];

    public void ShowTab(int index) => _tabs.SelectPage(index);

    public void ShowSyncTab() => ShowTab(1);

    public void HighlightSync()
    {
        ShowSyncTab();
        AttentionFlash.Figure(_lblSyncStats);
    }

    public void HighlightBackup()
    {
        ShowTab(2);
        AttentionFlash.Figure(_lblBackupHint);
    }

    public CurrencyPicker CurrencyForTests => _currency;

    public bool HasUnsavedChanges => !_saving && CaptureProfile() != _baseline;

    private Panel BuildProfileTab()
    {
        var tab = new PageScrollPanel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg };
        var card = AppTheme.CreateCardPanel(new Padding(20, 16, 20, 16));

        AppTheme.StyleTextBox(_txtPharmacyName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        AppTheme.StyleTextBox(_txtFooter);
        _txtAddress.CueHint.CueHintText = "حي…، المدينة";
        _txtPhone.CueHint.CueHintText = "07xxxxxxxx";
        _txtAddress.CueHint.Font = _txtPhone.CueHint.Font = AppTheme.FontRegular(10.5f);

        _cmbPaperFormat.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbPaperFormat.Items.AddRange(["إيصال حراري 80 مم", "ورق A5", "ورق A4"]);
        StyleSettingsCombo(_cmbPaperFormat);

        _cmbPrinter.DropDownStyle = ComboBoxStyle.DropDownList;
        StyleSettingsCombo(_cmbPrinter);

        _numDiscountAlert.DecimalPlaces = 1;
        _numDiscountAlert.Minimum = 1;
        _numDiscountAlert.Maximum = SaleAlertRules.MaxDiscountAlertPercent;
        _numDiscountAlert.Value = SaleAlertRules.DefaultDiscountAlertPercent;
        AppTheme.StyleNumericField(_numDiscountAlert);
        _numDiscountAlert.AccessibleName = "حد تنبيه الخصم بالنسبة المئوية، ولا يتجاوزه الكاشير إلا بموافقة المدير";

        _numExpiryAlertDays.DecimalPlaces = 0;
        _numExpiryAlertDays.Minimum = 1;
        _numExpiryAlertDays.Maximum = SaleAlertRules.MaxExpiryAlertDays;
        _numExpiryAlertDays.Value = SaleAlertRules.DefaultExpiryAlertDays;
        AppTheme.StyleNumericField(_numExpiryAlertDays);
        _numExpiryAlertDays.AccessibleName = "مدة تنبيه قرب انتهاء الصلاحية بالأيام";

        _numMaxShortage.DecimalPlaces = 0;
        _numMaxShortage.Minimum = 0;
        _numMaxShortage.Maximum = SaleShortageRules.MaxQuantityLimit;
        _numMaxShortage.Value = SaleShortageRules.DefaultMaxQuantity;
        AppTheme.StyleNumericField(_numMaxShortage);
        _numMaxShortage.AccessibleName = "أقصى كمية تباع فوق الرصيد بالحبة";

        _cmbCreditLimitMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbCreditLimitMode.Items.AddRange(["تحذير مع إمكانية الإتمام", "منع البيع الآجل فوق الحد"]);
        _cmbCreditLimitMode.SelectedIndex = 0;
        StyleSettingsCombo(_cmbCreditLimitMode);
        _cmbCreditLimitMode.AccessibleName = "عند تجاوز حد ائتمان العميل";

        var captionH = AppTheme.FontBold(10.5f).Height + 4;
        var fieldH = AppTheme.InputHeight();
        var rowH = captionH + fieldH + 16;
        const int rows = 6;
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = rowH * rows,
            ColumnCount = 2,
            RowCount = rows,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        for (var i = 0; i < rows; i++)
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, rowH));

        AddTableField(table, "اسم الصيدلية (يظهر على الفواتير) *", _txtPharmacyName, 0, 0, captionH, fieldH);
        AddTableField(table, "رقم الهاتف", _txtPhone, 1, 0, captionH, fieldH);
        AddTableField(table, "العنوان", _txtAddress, 0, 1, captionH, fieldH);
        AddTableField(table, "العملة *", _currency, 1, 1, captionH, fieldH);
        AddTableField(table, "رسالة أسفل الفاتورة", _txtFooter, 0, 2, captionH, fieldH);
        AddTableField(table, "ورق إيصالات البيع ومرتجعها", _cmbPaperFormat, 1, 2, captionH, fieldH);
        AddTableField(table, "الطابعة (الافتراضي: طابعة ويندوز الافتراضية)", _cmbPrinter, 0, 3, captionH, fieldH);
        AddTableField(table, "تنبيه الخصم وسقف الكاشير (%)", _numDiscountAlert, 1, 3, captionH, fieldH);
        AddTableField(table, "تنبيه قرب انتهاء الصلاحية قبل (يوم)", _numExpiryAlertDays, 0, 4, captionH, fieldH);
        AddTableField(table, "عند تجاوز حد ائتمان العميل", _cmbCreditLimitMode, 1, 4, captionH, fieldH);
        AddTableField(table, "أقصى بيع فوق الرصيد للدواء (حبة، 0 = منع)", _numMaxShortage, 0, 5, captionH, fieldH);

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
        FitPage(tab, card);
        return tab;
    }

    /// <summary>Combo text starts at the right edge, like the text boxes; the arrow stays on the left.</summary>
    private static void StyleSettingsCombo(KryptonComboBox combo)
    {
        AppTheme.StyleCombo(combo);
        combo.RightToLeft = RightToLeft.Yes;
    }

    /// <summary>
    /// Every settings page uses the full width under the tabs and scrolls when the window is too short,
    /// so the save button can always be reached.
    /// </summary>
    private static void FitPage(PageScrollPanel tab, Control content)
    {
        void Fit()
        {
            var gap = tab.VerticalScroll.Visible ? 8 : 0;
            content.Width = Math.Max(520, tab.ClientSize.Width - gap);
            tab.AutoScrollMinSize = new Size(0, content.Height);
        }
        content.Location = Point.Empty;
        tab.ClientSizeChanged += (_, _) => Fit();
        content.SizeChanged += (_, _) => Fit();
        tab.HandleCreated += (_, _) => tab.BeginInvoke(Fit);
    }

    private Panel BuildCloudSyncTab()
    {
        // Dock.None stack + AutoScroll: docked Fill/Top children of the tab break page scroll.
        var tab = new PageScrollPanel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg
        };

        // Caption, input, and the 4 + 8 padding of the field host.
        var fieldStack = AppTheme.CaptionHeight() + SyncInputHeight + 12;
        var pairH = SyncInputHeight + 16;
        var btnH = Math.Max(34, AppTheme.InputHeight() - 4);
        var identityH = AppTheme.FontRegular(10.5f).Height + 6;
        var statsH = AppTheme.FontBold(10.5f).Height + 6;
        var feedbackH = AppTheme.FontRegular(10.5f).Height + 8;
        var checkH = AppTheme.FontRegular(10.5f).Height + 14;
        var actionsH = btnH + 12;
        var configPad = 28;
        int ConfigHeight() => identityH + statsH + (_lblSyncFeedback.Text.Length > 0 ? feedbackH : 0) + pairH + (fieldStack * 2) + checkH + actionsH + configPad;
        // Starting height only; LayoutStack sizes the queue card to the rows on the current page.
        const int queueH = 480;
        const int stackGap = 10;

        var stack = new Panel
        {
            Location = Point.Empty,
            Width = 800,
            Height = ConfigHeight() + stackGap + queueH,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.Yes
        };

        var configCard = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 10));
        configCard.Dock = DockStyle.Top;
        configCard.Height = ConfigHeight();

        _lblSyncIdentity.Font = AppTheme.FontRegular(10.5f);
        _lblSyncIdentity.ForeColor = AppTheme.TextMuted;
        _lblSyncIdentity.Dock = DockStyle.Top;
        _lblSyncIdentity.Height = identityH;
        _lblSyncIdentity.RightToLeft = RightToLeft.Yes;
        _lblSyncIdentity.TextAlign = ContentAlignment.MiddleRight;

        _lblSyncStats.Font = AppTheme.FontBold(10.5f);
        _lblSyncStats.ForeColor = AppTheme.PrimaryDark;
        _lblSyncStats.Dock = DockStyle.Top;
        _lblSyncStats.Height = statsH;
        _lblSyncStats.RightToLeft = RightToLeft.Yes;
        _lblSyncStats.TextAlign = ContentAlignment.MiddleRight;

        _lblSyncFeedback.Font = AppTheme.FontRegular(10.5f);
        _lblSyncFeedback.ForeColor = AppTheme.TextMuted;
        _lblSyncFeedback.Dock = DockStyle.Top;
        _lblSyncFeedback.Height = feedbackH;
        _lblSyncFeedback.RightToLeft = RightToLeft.Yes;
        _lblSyncFeedback.TextAlign = ContentAlignment.MiddleRight;
        _lblSyncFeedback.Text = "";
        _lblSyncFeedback.Visible = false;

        var pairRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = pairH,
            BackColor = AppTheme.PrimaryLight,
            Padding = new Padding(10, 8, 10, 8),
            RightToLeft = RightToLeft.No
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
            Text = "الربط السريع",
            Dock = DockStyle.Right,
            Width = TextRenderer.MeasureText("الربط السريع", AppTheme.FontBold(10.5f)).Width + 28,
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.Yes
        };
        pairRow.Controls.Add(pairingFrame);
        pairRow.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 8, BackColor = AppTheme.PrimaryLight });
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
            Padding = new Padding(4, 2, 4, 2),
            RightToLeft = RightToLeft.No
        };
        // Krypton clips the last Arabic letter of a mirrored check box, so a label carries the text.
        _chkSyncEnabled.Text = "";
        _chkSyncEnabled.AccessibleName = "تفعيل المزامنة التلقائية عند توفر الإنترنت";
        AppTheme.StyleCheck(_chkSyncEnabled);
        _chkSyncEnabled.AutoSize = false;
        _chkSyncEnabled.Width = 28;
        _chkSyncEnabled.Dock = DockStyle.Right;
        var checkLabel = new Label
        {
            Text = PopupStyle.Rtl("تفعيل المزامنة التلقائية عند توفر الإنترنت"),
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Right,
            Width = TextRenderer.MeasureText("تفعيل المزامنة التلقائية عند توفر الإنترنت", AppTheme.FontRegular(10.5f)).Width + 28,
            TextAlign = ContentAlignment.MiddleRight,
            Cursor = Cursors.Hand
        };
        checkLabel.Click += (_, _) => _chkSyncEnabled.Checked = !_chkSyncEnabled.Checked;
        checkRow.Controls.Add(checkLabel);
        checkRow.Controls.Add(_chkSyncEnabled);

        var actionsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = actionsH,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.White,
            Padding = new Padding(0, 6, 0, 2),
            // Krypton clips the last letter of button text in a mirrored table.
            RightToLeft = RightToLeft.No
        };
        actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));
        actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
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

        // Left to right columns: the last one is the rightmost.
        actionsRow.Controls.Add(_btnRetryDead, 0, 0);
        actionsRow.Controls.Add(_btnSyncNow, 1, 0);
        actionsRow.Controls.Add(_btnSaveSync, 2, 0);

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

        var gap = new Panel
        {
            Dock = DockStyle.Top,
            Height = stackGap,
            BackColor = AppTheme.CanvasBg
        };

        var queueTitle = new Label
        {
            Text = PopupStyle.Rtl("قائمة انتظار المزامنة (تسجل محلياً وترفع عند الاتصال)"),
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight() + 4,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.Yes
        };

        _outboxPager = new GridPagerBar();
        _outboxPager.PageChanged += (_, _) => RefreshSyncOutbox();

        ConfigureOutboxGrid();
        tab.ForwardGridWheel(_gridOutbox);
        // Fill first, then Bottom, then Top — the card is sized so the grid shows its whole page.
        queueCard.Controls.Add(_gridOutbox);
        queueCard.Controls.Add(_outboxPager);
        queueCard.Controls.Add(queueTitle);

        // Dock.Top inside stack: last added sits highest.
        stack.Controls.Add(queueCard);
        stack.Controls.Add(gap);
        stack.Controls.Add(configCard);
        tab.Controls.Add(stack);

        void LayoutStack()
        {
            var configH = ConfigHeight();
            configCard.Height = configH;
            var rows = Math.Max(1, _gridOutbox.Rows.GetRowCount(DataGridViewElementStates.Visible));
            var queueCardH = queueCard.Padding.Vertical + queueTitle.Height + _outboxPager.Height
                             + AppTheme.GridHeightForRows(_gridOutbox, rows);
            queueCard.Height = queueCardH;
            stack.Height = configH + stackGap + queueCardH;
        }
        FitPage(tab, stack);
        stack.SizeChanged += (_, _) => LayoutStack();
        _lblSyncFeedback.TextChanged += (_, _) =>
        {
            _lblSyncFeedback.Visible = _lblSyncFeedback.Text.Length > 0;
            LayoutStack();
        };
        _gridOutbox.RowsAdded += (_, _) => LayoutStack();
        _gridOutbox.RowsRemoved += (_, _) => LayoutStack();
        tab.HandleCreated += (_, _) => tab.BeginInvoke(LayoutStack);
        return tab;
    }

    private static void StyleSyncTextBox(KryptonTextBox txt, string cue)
    {
        AppTheme.StyleTextBox(txt);
        txt.RightToLeft = RightToLeft.Yes;
        txt.CueHint.CueHintText = cue;
        txt.CueHint.Font = AppTheme.FontRegular(10.5f);
        txt.AlwaysActive = false;
    }

    /// <summary>A Krypton text box is a little taller than InputHeight; less room cuts its bottom border.</summary>
    private static int SyncInputHeight => AppTheme.InputHeight() + 6;

    /// <summary>Holds a sync text box at the standard input height, with the same rounded border as the other pages.</summary>
    private static Panel FrameSyncInput(KryptonTextBox txt)
    {
        var shell = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            MinimumSize = new Size(0, AppTheme.InputHeight())
        };
        txt.Dock = DockStyle.Fill;
        shell.Controls.Add(txt);
        return shell;
    }

    private void ConfigureOutboxGrid()
    {
        _gridOutbox.Dock = DockStyle.Fill;
        AppTheme.StyleDataGrid(_gridOutbox);
        _gridOutbox.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _gridOutbox.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        AppTheme.UseHorizontalGridScroll(_gridOutbox);
        _gridOutbox.AllowUserToResizeRows = false;
        _gridOutbox.AllowUserToOrderColumns = false;
        _gridOutbox.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        // The grid is mirrored, so "left" is the right edge.
        _gridOutbox.RightToLeft = RightToLeft.Yes;
        _gridOutbox.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridOutbox.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridOutbox.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _gridOutbox.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _gridOutbox.Columns.Clear();

        // Fixed readable RTL widths; Error fills leftover so text is not clipped.
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Seq",
            HeaderText = "#",
            Width = 70,
            MinimumWidth = 64,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Resizable = DataGridViewTriState.False,
            DefaultCellStyle =
            {
                Alignment = DataGridViewContentAlignment.MiddleCenter,
                Padding = new Padding(4, 0, 4, 0)
            }
        });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Type",
            HeaderText = "الكيان",
            Width = 150,
            MinimumWidth = 130,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None
        });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Op",
            HeaderText = "العملية",
            Width = 120,
            MinimumWidth = 110,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None
        });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Status",
            HeaderText = "الحالة",
            Width = 150,
            MinimumWidth = 140,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None
        });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Retries",
            HeaderText = "المحاولات",
            Width = 120,
            MinimumWidth = 110,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter }
        });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Created",
            HeaderText = "وقت التسجيل",
            Width = 200,
            MinimumWidth = 190,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Resizable = DataGridViewTriState.False,
            DefaultCellStyle =
            {
                Alignment = DataGridViewContentAlignment.MiddleCenter,
                Padding = new Padding(6, 0, 6, 0),
                WrapMode = DataGridViewTriState.False
            }
        });
        _gridOutbox.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Error",
            HeaderText = "آخر خطأ",
            MinimumWidth = 160,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });

        _gridOutbox.CellFormatting += GridOutboxOnCellFormatting;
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
            Text = PopupStyle.Rtl(label),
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

    private Control BuildTokenFieldHost()
    {
        var host = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            // Krypton clips the last letter of a button inside a mirrored panel.
            RightToLeft = RightToLeft.No,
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
        host.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 8, BackColor = Color.White });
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
        if (e.RowIndex < 0)
            return;

        var row = _gridOutbox.Rows[e.RowIndex];
        var statusKey = row.Tag as string ?? "";
        Color rowBack;
        Color statusFore;
        Color statusBack;

        if (statusKey is SyncOutboxStatus.Synced)
        {
            rowBack = AppTheme.PrimaryLight;
            statusFore = AppTheme.PrimaryDark;
            statusBack = Color.FromArgb(167, 243, 208);
        }
        else if (statusKey is SyncOutboxStatus.DeadLetter)
        {
            rowBack = Color.FromArgb(254, 242, 242);
            statusFore = Color.FromArgb(153, 27, 27);
            statusBack = Color.FromArgb(254, 226, 226);
        }
        else
        {
            // Pending / InFlight / unknown → awaiting
            rowBack = Color.FromArgb(255, 251, 235);
            statusFore = Color.FromArgb(146, 64, 14);
            statusBack = Color.FromArgb(254, 243, 199);
        }

        row.DefaultCellStyle.BackColor = rowBack;
        row.DefaultCellStyle.SelectionBackColor = Color.FromArgb(
            Math.Max(0, rowBack.R - 18),
            Math.Max(0, rowBack.G - 18),
            Math.Max(0, rowBack.B - 18));
        row.DefaultCellStyle.SelectionForeColor = AppTheme.TextPrimary;

        if (_gridOutbox.Columns[e.ColumnIndex].Name == "Status")
        {
            e.CellStyle.ForeColor = statusFore;
            e.CellStyle.BackColor = statusBack;
            e.CellStyle.SelectionForeColor = statusFore;
            e.CellStyle.SelectionBackColor = statusBack;
            e.CellStyle.Font = AppTheme.FontBold(9.5f);
            e.FormattingApplied = true;
        }
    }

    private Panel BuildBackupTab()
    {
        var tab = new PageScrollPanel { Dock = DockStyle.Fill, BackColor = AppTheme.CanvasBg };

        var card = AppTheme.CreateCardPanel(new Padding(20, 18, 20, 20));
        card.RightToLeft = RightToLeft.No;

        var titleFont = AppTheme.FontBold(12f);
        var captionFont = AppTheme.FontBold(10.5f);
        var bodyFont = AppTheme.FontRegular(10.5f);
        var pathFont = AppTheme.FontRegular(10f);

        var title = MakeBackupLabel(
            "\u200Fالنسخ الاحتياطي لقاعدة البيانات",
            titleFont,
            AppTheme.TextPrimary,
            ContentAlignment.MiddleRight,
            titleFont.Height + 12);

        var pathCaption = MakeBackupLabel(
            "\u200Fمسار قاعدة البيانات المحلية",
            captionFont,
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            AppTheme.CaptionHeight(10.5f));

        var dbPath = _services.ConnectionFactory.DatabasePath;
        var pathValue = MakeBackupLabel(
            PopupStyle.Ltr(dbPath),
            pathFont,
            AppTheme.TextPrimary,
            ContentAlignment.TopRight,
            pathFont.Height + 8);
        pathValue.Padding = new Padding(4, 2, 4, 8);

        var hint = MakeBackupLabel(
            PopupStyle.Rtl("يقوم النظام تلقائياً بأخذ نسخة احتياطية يومية صامتة، ويحتفظ بآخر 14 نسخة في مجلد النسخ الاحتياطي."),
            bodyFont,
            AppTheme.TextPrimary,
            ContentAlignment.TopRight,
            bodyFont.Height + 12);
        hint.Padding = new Padding(4, 4, 4, 10);
        _lblBackupHint = hint;

        var actionsCaption = MakeBackupLabel(
            "\u200Fالإجراءات",
            captionFont,
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            AppTheme.CaptionHeight(10.5f));

        // Same button size and spacing as the actions on the sync page.
        var actionBtnH = Math.Max(34, AppTheme.InputHeight() - 4);
        var actionsRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 8,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.White,
            Padding = new Padding(0, 4, 0, 4),
            RightToLeft = RightToLeft.No
        };
        for (var i = 0; i < 3; i++)
            actionsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        actionsRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var btnOpenDir = new KryptonButton { Text = "فتح مجلد النسخ التلقائية", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
        AppTheme.StyleSecondaryButton(btnOpenDir, 10f);
        btnOpenDir.Click += (_, _) =>
        {
            var dir = _services.ConnectionFactory.AutoBackupDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        };

        var btnRestore = new KryptonButton { Text = "استعادة نسخة احتياطية", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
        AppTheme.StyleDangerButton(btnRestore, 10f);
        btnRestore.Click += (_, _) => RestoreManualBackup();

        var btnBackup = new KryptonButton { Text = "إنشاء نسخة احتياطية الآن", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
        AppTheme.StylePrimaryButton(btnBackup, 10f);
        btnBackup.Click += (_, _) => CreateManualBackup();

        // Left to right columns: the last one is the rightmost.
        actionsRow.Controls.Add(btnOpenDir, 0, 0);
        actionsRow.Controls.Add(btnRestore, 1, 0);
        actionsRow.Controls.Add(btnBackup, 2, 0);

        // Dock.Top stack: last added = top → title, path caption, path, hint, actions caption, buttons.
        card.Controls.Add(actionsRow);
        card.Controls.Add(actionsCaption);
        card.Controls.Add(hint);
        card.Controls.Add(pathValue);
        card.Controls.Add(pathCaption);
        card.Controls.Add(title);

        void FitCard() => card.Height = card.Controls.Cast<Control>().Sum(c => c.Height) + card.Padding.Vertical;
        foreach (var text in new[] { pathValue, hint })
        {
            PopupStyle.AutoHeight(text);
            text.SizeChanged += (_, _) => FitCard();
        }
        FitCard();

        tab.Controls.Add(card);
        FitPage(tab, card);
        return tab;
    }

    private static Label MakeBackupLabel(
        string text,
        Font font,
        Color color,
        ContentAlignment align,
        int height) => new()
    {
        Text = text,
        Font = font,
        ForeColor = color,
        Dock = DockStyle.Top,
        Height = Math.Max(height, font.Height + 8),
        AutoSize = false,
        AutoEllipsis = false,
        RightToLeft = RightToLeft.No,
        TextAlign = align,
        Padding = new Padding(4, 0, 4, 0),
        BackColor = Color.White
    };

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
            Text = PopupStyle.Rtl(label),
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
        _currency.Load(s.CustomCurrencies, s.CurrencySymbol);
        _txtFooter.Text = s.ReceiptFooter;
        _cmbPaperFormat.SelectedIndex = s.PrinterFormat switch { PrinterFormats.A5 => 1, PrinterFormats.A4 => 2, _ => 0 };

        _cmbPrinter.Items.Clear();
        _cmbPrinter.Items.Add("(طابعة ويندوز الافتراضية تلقائياً)");
        foreach (string p in PrinterSettings.InstalledPrinters) _cmbPrinter.Items.Add(p);
        var idx = string.IsNullOrWhiteSpace(s.PrinterName) ? 0 : _cmbPrinter.Items.IndexOf(s.PrinterName);
        _cmbPrinter.SelectedIndex = idx >= 0 ? idx : 0;

        _numDiscountAlert.Value = Math.Clamp(SaleAlertRules.NormalizeDiscountAlertPercent(s.DiscountAlertPercent),
            _numDiscountAlert.Minimum, _numDiscountAlert.Maximum);
        _numExpiryAlertDays.Value = Math.Clamp(SaleAlertRules.NormalizeExpiryAlertDays(s.ExpiryAlertDays),
            (int)_numExpiryAlertDays.Minimum, (int)_numExpiryAlertDays.Maximum);
        _numMaxShortage.Value = SaleShortageRules.NormalizeMaxQuantity(s.MaxSaleShortageQuantity);
        _cmbCreditLimitMode.SelectedIndex = CustomerCreditRules.NormalizeMode(s.CreditLimitMode) == CustomerCreditRules.ModeBlock ? 1 : 0;

        _txtCloudUrl.Text = s.CloudBaseUrl;
        SetCloudTokenDisplay(s.CloudApiToken);
        _chkSyncEnabled.Checked = s.SyncEnabled;
        _baseline = CaptureProfile();
        _lblSaveState.Text = "";

        RefreshSyncOutbox();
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

        _lblSyncIdentity.Text = PopupStyle.Rtl(
            $"معرف الصيدلية: {state.PharmacyId}   |   كود الجهاز: {state.DeviceCode}   |   آخر مزامنة ناجحة: {(string.IsNullOrEmpty(state.LastSuccessfulSyncAtUtc) ? "لم تتم بعد" : UtcClock.FormatLocalDateTime(state.LastSuccessfulSyncAtUtc))}");
        _lblSyncStats.Text = PopupStyle.Rtl($"بانتظار الرفع: {pending}   |   تمت مزامنتها: {synced}   |   مرفوضة: {dead}"
            + (snap.IsSyncing ? "   |   جاري المزامنة…" : ""));

        if (_btnRetryDead is not null)
            _btnRetryDead.Enabled = dead > 0;

        _outboxPager.Bind(total);

        // Newest first (repo ORDER BY SeqNo DESC). Page index # is display-only — not SeqNo.
        // Note: duplicate-looking rows are separate Outbox events; do not auto-delete from DB.
        var items = _services.SyncRepo.GetRecentOutboxItems(OutboxPageSize, _outboxPager.Offset);
        _gridOutbox.Rows.Clear();
        var displayNo = _outboxPager.Offset;
        foreach (var item in items)
        {
            displayNo++;
            var rowIndex = _gridOutbox.Rows.Add(
                displayNo,
                ArabicAggregate(item.AggregateType),
                ArabicOperation(item.Operation),
                ArabicOutboxStatus(item.Status),
                item.RetryCount,
                UtcClock.FormatLocalDateTime(item.CreatedAtUtc),
                string.IsNullOrWhiteSpace(item.LastError) ? "-" : item.LastError);
            _gridOutbox.Rows[rowIndex].Tag = item.Status;
        }
        _gridOutbox.ClearSelection();

    }

    private void SetSyncFeedback(string message, Color color)
    {
        var isError = color == AppTheme.SidebarBg;
        _lblSyncFeedback.Text = string.IsNullOrEmpty(message) ? "" : PopupStyle.Rtl(isError ? "خطأ: " + message : message);
        _lblSyncFeedback.ForeColor = isError ? Color.White : color;
        _lblSyncFeedback.BackColor = isError ? AppTheme.SidebarBg : Color.White;
    }

    private void SaveProfileAndCloudSettings(KryptonButton source)
    {
        var name = _txtPharmacyName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowSaveResult("اسم الصيدلية مطلوب.", false);
            KryptonMessageBox.Show(this, "اسم الصيدلية مطلوب ولا يمكن أن يكون فارغاً.", "تحقق",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
            _txtPharmacyName.Focus();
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
            s.CurrencySymbol = _currency.SelectedSymbol;
            s.CustomCurrencies = _currency.CustomCurrencies;
            s.ReceiptFooter = _txtFooter.Text.Trim();
            s.PrinterFormat = _cmbPaperFormat.SelectedIndex switch { 1 => PrinterFormats.A5, 2 => PrinterFormats.A4, _ => PrinterFormats.Thermal80mm };
            s.PrinterName = _cmbPrinter.SelectedIndex <= 0 ? string.Empty : (_cmbPrinter.SelectedItem?.ToString() ?? string.Empty);
            s.CloudBaseUrl = _txtCloudUrl.Text.Trim();
            s.CloudApiToken = ResolveCloudTokenForSave();
            s.SyncEnabled = _chkSyncEnabled.Checked;
            s.DiscountAlertPercent = _numDiscountAlert.Value;
            s.ExpiryAlertDays = (int)_numExpiryAlertDays.Value;
            s.MaxSaleShortageQuantity = (int)_numMaxShortage.Value;
            s.CreditLimitMode = _cmbCreditLimitMode.SelectedIndex == 1 ? CustomerCreditRules.ModeBlock : CustomerCreditRules.ModeWarn;

            _services.Settings.SaveSettings(s, actingUserId: _services.RequireUserId());
            _services.RefreshSettings();
            _services.SyncCoordinator.NotifyLocalChange();
            _onSettingsSaved();
            SetCloudTokenDisplay(s.CloudApiToken);
            _currency.Load(_services.CurrentSettings.CustomCurrencies, _services.CurrentSettings.CurrencySymbol);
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
        _lblSaveState.Text = string.IsNullOrEmpty(text) ? "" : PopupStyle.Rtl(success ? text : "خطأ: " + text);
        _lblSaveState.ForeColor = success ? AppTheme.PrimaryDark : Color.White;
        _lblSaveState.BackColor = success || string.IsNullOrEmpty(text) ? Color.White : AppTheme.SidebarBg;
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
        _currency.SelectedSymbol,
        CurrencyCatalog.Serialize(_currency.CustomCurrencies),
        _txtFooter.Text.Trim(),
        _cmbPaperFormat.SelectedIndex,
        _cmbPrinter.SelectedIndex,
        _txtCloudUrl.Text.Trim(),
        ResolveCloudTokenForSave(),
        _chkSyncEnabled.Checked,
        _numDiscountAlert.Value,
        (int)_numExpiryAlertDays.Value,
        _cmbCreditLimitMode.SelectedIndex,
        (int)_numMaxShortage.Value);

    private readonly record struct ProfileSnapshot(
        string Name,
        string Phone,
        string Address,
        string Currency,
        string CustomCurrencies,
        string Footer,
        int Paper,
        int Printer,
        string Url,
        string Token,
        bool Sync,
        decimal DiscountAlert,
        int ExpiryDays,
        int CreditMode,
        int MaxShortage)
    {
        public static ProfileSnapshot Empty { get; } = new("", "", "", "", "", "", -1, -1, "", "", false, 0, 0, -1, 0);
    }

    private void ApplyPairingToken()
    {
        if (!_services.Settings.TryApplyPairingToken(_txtPairingToken.Text, out var err, _services.RequireUserId()))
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
            _services.Settings.SaveSettings(s, actingUserId: _services.RequireUserId());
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
            _services.BackupService.CreateBackup(sfd.FileName, _services.RequireUserId());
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
            // The database file is replaced: no notification or search query may have it open meanwhile.
            using (_services.Notifications.Pause())
            using (_services.Search.Pause())
                _services.BackupService.RestoreBackup(ofd.FileName, _services.RequireUserId());
            _services.Notifications.RequestRefresh();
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
        SyncAggregateTypes.SupplierOpeningBalance => "رصيد افتتاحي لمورد",
        SyncAggregateTypes.Customer => "عميل",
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
