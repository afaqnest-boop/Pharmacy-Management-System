using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>All notifications the signed-in user may see, active and resolved, with filters.</summary>
public sealed class NotificationCenterForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _userId;
    private readonly KryptonDataGridView _grid = new();
    private readonly GridPagerBar _pager = new();
    private readonly KryptonComboBox _cmbState;
    private readonly KryptonComboBox _cmbSeverity;
    private readonly KryptonComboBox _cmbCategory;
    private readonly KryptonButton _btnOpen;
    private readonly KryptonButton _btnRead;
    private readonly KryptonButton _btnAllRead;
    private readonly KryptonButton _btnPrint;
    private readonly DateRangeFilter _period = new("الكل");
    private IReadOnlyList<Notification> _page = [];
    private int _loadVersion;

    /// <summary>Notification whose screen the user asked for; the caller navigates after the window closes.</summary>
    public Notification? Chosen { get; private set; }

    /// <summary>The latest load, for tests.</summary>
    public Task LoadTask { get; private set; } = Task.CompletedTask;
    public int TotalForTests => _pager.TotalCount;
    public IReadOnlyList<Notification> PageForTests => _page;

    public NotificationCenterForm(AppServices services)
    {
        _services = services;
        _userId = services.RequireUserId();

        Text = "مركز الإشعارات";
        Size = PopupStyle.FormSize(1200, 700);
        MinimumSize = PopupStyle.FormSize(1040, 480);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;

        _cmbState = Combo(new("النشطة", new NotificationQuery(NotificationStates.Active)),
            new("النشطة غير المقروءة", new NotificationQuery(NotificationStates.Active, UnreadOnly: true)),
            new("المحلولة", new NotificationQuery(NotificationStates.Resolved)),
            new("كل السجل", new NotificationQuery()));
        _cmbSeverity = Combo([new("كل المستويات", null),
            .. Enum.GetValues<NotificationSeverity>().Select(s => new Choice(NotificationRules.SeverityLabel(s), s))]);
        _cmbCategory = Combo([new("كل الأقسام", null),
            .. new[] { NotificationCategories.Inventory, NotificationCategories.Financial, NotificationCategories.Operations }
                .Select(c => new Choice(NotificationRules.CategoryLabel(c), c))]);

        ConfigureGrid();
        _pager.PageChanged += (_, _) => Reload(resetPage: false);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(16), RightToLeft = RightToLeft.No };
        body.Controls.Add(_grid);
        body.Controls.Add(_pager);
        body.Controls.Add(_period);
        body.Controls.Add(BuildFilters());
        if (_services.DesktopAlerts.Problem is { } problem)
            body.Controls.Add(new Label
            {
                Name = "desktop_alerts_problem",
                Dock = DockStyle.Top,
                Height = AppTheme.FontRegular(10f).Height + 12,
                Text = "\u200F" + problem + " تبقى الإشعارات ظاهرة داخل البرنامج.",
                Font = AppTheme.FontRegular(10f),
                ForeColor = AppTheme.PrimaryDark,
                TextAlign = ContentAlignment.MiddleRight,
                RightToLeft = RightToLeft.No
            });

        var btnClose = new KryptonButton { Text = "إغلاق" };
        btnClose.Click += (_, _) => Close();
        _btnAllRead = new KryptonButton { Text = "تحديد الكل كمقروء" };
        _btnAllRead.Click += (_, _) => MarkRead(null);
        _btnRead = new KryptonButton { Text = "تحديد كمقروء" };
        _btnRead.Click += (_, _) => { if (Selected is { } item) MarkRead(item); };
        _btnOpen = new KryptonButton { Text = "فتح الشاشة" };
        _btnOpen.Click += (_, _) => OpenSelected();
        _btnPrint = new KryptonButton { Text = "طباعة السجل" };
        _btnPrint.Click += (_, _) => LoadTask = PrintAsync();
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Padding = new Padding(16, 14, 16, 14),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        foreach (var button in new[] { btnClose, _btnPrint, _btnAllRead, _btnRead, _btnOpen })
        {
            if (button == _btnOpen)
                AppTheme.StylePrimaryButton(button, 10f);
            else
                AppTheme.StyleSecondaryButton(button, 10f);
            var width = Math.Max(128, TextRenderer.MeasureText(button.Text, AppTheme.FontBold(10.5f)).Width + 56);
            button.MinimumSize = new Size(width, 46);
            button.Size = button.MinimumSize;
            button.Margin = new Padding(0, 0, 10, 0);
            footer.Controls.Add(button);
        }
        footer.Height = 46 + 32;

        var shell = AppTheme.ClientHost(this);
        shell.Controls.Add(body);
        shell.Controls.Add(footer);
        CancelButton = btnClose;

        foreach (var combo in new[] { _cmbState, _cmbSeverity, _cmbCategory })
            combo.SelectedIndexChanged += (_, _) => Reload(resetPage: true);
        _period.RangeChanged += (_, _) => Reload(resetPage: true);
        UpdateButtons();
        Load += (_, _) => Reload(resetPage: true);
    }

    public void FilterForTests(int state, int severity = 0, int category = 0)
    {
        _cmbState.SelectedIndex = state;
        _cmbSeverity.SelectedIndex = severity;
        _cmbCategory.SelectedIndex = category;
    }

    public void SelectForTests(int row) => _grid.CurrentCell = _grid.Rows[row].Cells[0];
    public void MarkSelectedReadForTests() => _btnRead.PerformClick();
    public void OpenSelectedForTests() => OpenSelected();

    private Notification? Selected =>
        _grid.CurrentRow is { Index: >= 0 } row && row.Index < _page.Count ? _page[row.Index] : null;

    private NotificationQuery Query() => ((NotificationQuery)((Choice)_cmbState.SelectedItem!).Value!) with
    {
        Severity = ((Choice)_cmbSeverity.SelectedItem!).Value as NotificationSeverity?,
        Category = ((Choice)_cmbCategory.SelectedItem!).Value as string,
        // Until the user picks dates nothing is left out, so an old alert that is still active is always listed.
        LocalFrom = _period.IsCustom ? _period.Period.From : null,
        LocalTo = _period.IsCustom ? _period.Period.To : null
    };

    private void Reload(bool resetPage) => LoadTask = LoadAsync(resetPage, markRead: false, item: null);

    private void MarkRead(Notification? item) => LoadTask = LoadAsync(resetPage: false, markRead: true, item);

    /// <summary>Reads off the UI thread. When filters change quickly only the last answer is shown.</summary>
    private async Task LoadAsync(bool resetPage, bool markRead, Notification? item)
    {
        var version = ++_loadVersion;
        var query = Query();
        var size = _pager.PageSize;
        var offset = resetPage ? 0 : _pager.Offset;
        try
        {
            var result = await _services.Notifications.RunAsync(service =>
            {
                if (markRead && item is null)
                    service.MarkAllRead(_userId);
                else if (markRead)
                    service.MarkRead(_userId, item!.Id);
                var total = service.Count(_userId, query);
                // Reading or resolving may have emptied the last page.
                var from = total == 0 ? 0 : Math.Min(offset, (total - 1) / size * size);
                return new Page(total, service.List(_userId, query, size, from), service.OldestRaisedAt(_userId, query with { LocalFrom = null, LocalTo = null }));
            });
            if (result is null || version != _loadVersion || IsDisposed)
                return;
            Show(result, resetPage);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                AppTheme.ShowRtlMessage(this, ex.Message, "تعذر تحميل الإشعارات", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Show(Page result, bool resetPage)
    {
        var selectedId = Selected?.Id;
        _pager.Bind(result.Total, resetToFirstPage: resetPage);
        _page = result.Items;
        _period.SetStart(result.OldestRaisedAt is { } oldest ? [oldest] : []);
        _grid.Rows.Clear();
        foreach (var item in _page)
        {
            var row = _grid.Rows[_grid.Rows.Add(
                [.. Cells(item)])];
            row.Cells["Severity"].Style.ForeColor = NotificationVisuals.Accent(item.Severity);
            if (!item.IsRead)
                foreach (var name in new[] { "Severity", "Title", "Read" })
                    row.Cells[name].Style.Font = _unreadFont;
        }
        var index = Math.Max(0, _page.ToList().FindIndex(i => i.Id == selectedId));
        if (_page.Count > 0)
            _grid.CurrentCell = _grid.Rows[index].Cells[0];
        UpdateButtons();
    }

    private static string[] Cells(Notification item) =>
    [
        NotificationRules.SeverityLabel(item.Severity),
        item.Title,
        item.Message,
        UtcClock.FormatLocalDateTime(item.RaisedAtUtc),
        item.IsRead ? "مقروء" : "غير مقروء",
        item.State == NotificationStates.Active ? "نشط" : "حُلّ " + UtcClock.FormatLocalDate(item.ResolvedAtUtc ?? "")
    ];

    /// <summary>Every notification of the current filters, not only the page on screen.</summary>
    public async Task<ReportTable?> BuildLogTableAsync()
    {
        var query = Query();
        var filters = string.Join(" · ", new[] { _cmbState, _cmbSeverity, _cmbCategory }.Select(c => c.Text));
        var period = "الفترة " + _period.Period.Describe();
        var items = await _services.Notifications.RunAsync(service => service.List(_userId, query, -1));
        return items is null ? null : new ReportTable
        {
            Title = "سجل الإشعارات",
            Subtitle = $"{period} · {filters} - {_services.CurrentSettings.PharmacyName}",
            SummaryLine = $"عدد الإشعارات: {items.Count}",
            Landscape = true,
            Columns = [new("المستوى", 0.7f), new("العنوان", 1.6f), new("التفاصيل", 3f), new("الوقت", 1.1f), new("القراءة", 0.8f), new("الحالة", 1f)],
            Rows = items.Select(i => (IReadOnlyList<string>)Cells(i)).ToList()
        };
    }

    private async Task PrintAsync()
    {
        try
        {
            if (await BuildLogTableAsync() is { } table && !IsDisposed)
                ReportExportHelper.PrintTablePreview(table, _services.PrintContext, this);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                AppTheme.ShowRtlMessage(this, ex.Message, "تعذرت الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public DateRangeFilter PeriodForTests => _period;

    private readonly Font _unreadFont = AppTheme.FontBold(10.5f);

    private void UpdateButtons()
    {
        var item = Selected;
        _btnPrint.Enabled = _pager.TotalCount > 0;
        _btnRead.Enabled = item is { IsRead: false };
        _btnAllRead.Enabled = _page.Any(i => !i.IsRead);
        _btnOpen.Enabled = item is not null
            && NotificationRules.TargetScreen(item.Type, item.EntityId) is { } screen
            && _services.CanOpenScreen(screen);
    }

    private void OpenSelected()
    {
        if (Selected is not { } item || !_btnOpen.Enabled)
            return;
        Chosen = item;
        Close();
    }

    private TableLayoutPanel BuildFilters()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = AppTheme.InputHeight() + 14,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 0, 0, 12)
        };
        foreach (var combo in new[] { _cmbState, _cmbSeverity, _cmbCategory })
        {
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            combo.Margin = new Padding(8, 0, 0, 0);
            bar.Controls.Add(combo);
        }
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));

        var alerts = Combo(new("إشعارات ويندوز: الحرجة والتحذيرات", DesktopAlertLevel.Important),
            new("إشعارات ويندوز: الحرجة فقط", DesktopAlertLevel.CriticalOnly),
            new("إشعارات ويندوز: متوقفة", DesktopAlertLevel.Off));
        alerts.Name = "desktop_alerts";
        alerts.Margin = Padding.Empty;
        alerts.SelectedIndex = (int)ShellPreferences.GetDesktopAlerts(_userId);
        alerts.SelectedIndexChanged += (_, _) =>
            ShellPreferences.SetDesktopAlerts(_userId, (DesktopAlertLevel)((Choice)alerts.SelectedItem!).Value!);
        bar.Controls.Add(alerts, 4, 0);
        return bar;
    }

    private void ConfigureGrid()
    {
        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _grid.RowTemplate.MinimumHeight = 40;
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;

        void Add(string name, string header, int width, bool fill = false)
        {
            var column = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                Width = width,
                MinimumWidth = Math.Min(width, 90),
                SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
            };
            // MiddleLeft is the right edge in a right-to-left grid.
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            column.DefaultCellStyle.Padding = new Padding(10, 4, 10, 4);
            column.DefaultCellStyle.WrapMode = name is "Title" or "Message" ? DataGridViewTriState.True : DataGridViewTriState.False;
            _grid.Columns.Add(column);
        }

        Add("Severity", "المستوى", 100);
        Add("Title", "العنوان", 270);
        Add("Message", "التفاصيل", 260, fill: true);
        Add("Date", "الوقت", 195);
        Add("Read", "القراءة", 115);
        Add("State", "الحالة", 160);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenSelected(); };
        _grid.SelectionChanged += (_, _) => UpdateButtons();
    }

    private static KryptonComboBox Combo(params Choice[] choices)
    {
        var combo = new KryptonComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        AppTheme.StyleCombo(combo);
        combo.RightToLeft = RightToLeft.Yes;
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
        combo.Items.AddRange(choices);
        combo.SelectedIndex = 0;
        return combo;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _unreadFont.Dispose();
        base.Dispose(disposing);
    }

    private sealed record Page(int Total, IReadOnlyList<Notification> Items, string? OldestRaisedAt);

    private sealed record Choice(string Label, object? Value)
    {
        public override string ToString() => Label;
    }
}
