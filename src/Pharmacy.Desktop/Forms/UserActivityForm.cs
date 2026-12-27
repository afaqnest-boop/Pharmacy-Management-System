using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Read-only activity log of one user or all users, with filters, printing and CSV export.</summary>
public sealed class UserActivityForm : KryptonForm
{
    /// <summary>Characters of details that fit one printed line; longer details continue on the next line.</summary>
    private const int PrintDetailsWidth = 75;
    private const int BarButtonHeight = 46;

    private readonly AppServices _services;
    private readonly KryptonDataGridView _grid = new();
    private readonly KryptonComboBox _cmbUser;
    private readonly KryptonComboBox _cmbAction;
    private readonly WesternDateField _dtFrom;
    private readonly WesternDateField _dtTo;
    private readonly KryptonTextBox _txtSearch = new() { Dock = DockStyle.Fill };
    private readonly GridPagerBar _pager = new();
    private readonly bool _ready;

    /// <param name="user">User selected when the form opens; null shows all users.</param>
    public UserActivityForm(AppServices services, User? user = null)
    {
        services.RequireScreen(AppNavKeys.Users);
        _services = services;

        Text = "سجل النشاط";
        Size = new Size(1120, 700);
        MinimumSize = new Size(900, 520);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(16),
            RightToLeft = RightToLeft.No
        };

        _cmbUser = CreateCombo();
        _cmbUser.Items.Add(new FilterItem(null, "كل المستخدمين"));
        foreach (var item in services.Users.GetAll())
            _cmbUser.Items.Add(new FilterItem(item.Id, HumanIdRules.FormatNameWithCode(item.FullName, item.Code)));
        _cmbUser.SelectedIndex = Math.Max(0, IndexOf(_cmbUser, user?.Id));

        _cmbAction = CreateCombo();
        _cmbAction.Items.Add(new FilterItem(null, "كل العمليات"));
        foreach (var (action, label) in UserActivityLabels.All)
            _cmbAction.Items.Add(new FilterItem(action, label));
        _cmbAction.SelectedIndex = 0;

        _dtFrom = CreateDate(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1));
        _dtTo = CreateDate(DateTime.Today);

        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.CueHint.CueHintText = "التفاصيل، العملية، أو المستخدم";
        _txtSearch.RightToLeft = RightToLeft.Yes;

        _pager.PageChanged += (_, _) => LoadPage();
        ConfigureGrid();
        GridCopyHelper.Attach(_grid, openOnDoubleClick: true);

        body.Controls.Add(_grid);
        body.Controls.Add(_pager);
        body.Controls.Add(BuildFilters());
        var bodyScroll = GridPageScrollHost.Wrap(body, null, _grid);

        var btnClose = new KryptonButton { Text = "إغلاق" };
        var btnExport = new KryptonButton { Text = "\u202Bتصدير CSV\u202C" };
        var btnPrint = new KryptonButton { Text = "طباعة" };
        btnClose.Click += (_, _) => Close();
        btnExport.Click += (_, _) => Run(Export, "تعذر التصدير");
        btnPrint.Click += (_, _) => Run(Print, "تعذرت الطباعة");

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = BarButtonHeight + 32,
            Padding = new Padding(16, 14, 16, 14),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        foreach (var btn in new[] { btnClose, btnExport, btnPrint })
        {
            AppTheme.StyleSecondaryButton(btn, 10f);
            FitBarButton(btn);
            btn.Margin = new Padding(0, 0, 10, 0);
            footer.Controls.Add(btn);
        }

        var shell = AppTheme.ClientHost(this);
        shell.Controls.Add(body);
        shell.Controls.Add(footer);
        CancelButton = btnClose;

        _cmbUser.SelectedIndexChanged += (_, _) => Reload();
        _cmbAction.SelectedIndexChanged += (_, _) => Reload();
        _dtFrom.ValueChanged += (_, _) => Reload();
        _dtTo.ValueChanged += (_, _) => Reload();
        _txtSearch.TextChanged += (_, _) => Reload();
        _ready = true;

        Load += (_, _) => Reload();
        Shown += (_, _) =>
        {
            ApplyArabicGridAlignment();
            bodyScroll.GrowFormToFit(this);
        };
    }

    public UserActivityQuery CurrentQuery() => new()
    {
        UserId = (_cmbUser.SelectedItem as FilterItem)?.Key,
        Action = (_cmbAction.SelectedItem as FilterItem)?.Key,
        LocalFrom = _dtFrom.Value,
        LocalTo = _dtTo.Value,
        Search = _txtSearch.Text
    };

    /// <summary>Applies the filters from the first page.</summary>
    public void Reload()
    {
        if (!_ready)
            return;
        _pager.Bind(_services.UserActivity.Count(CurrentQuery()), resetToFirstPage: true);
        LoadPage();
    }

    /// <summary>Every row matching the filters, not only the page on screen.</summary>
    public ReportTable BuildTable(bool forPrint)
    {
        var entries = _services.UserActivity.Search(CurrentQuery());
        var rows = new List<IReadOnlyList<string>>();
        foreach (var entry in entries)
        {
            var cells = Cells(entry);
            if (!forPrint)
            {
                rows.Add(cells);
                continue;
            }

            var lines = WrapText(cells[3], PrintDetailsWidth);
            // No direction marks here: the printer draws them as visible boxes.
            rows.Add([cells[0], cells[1], cells[2], lines[0], cells[4]]);
            rows.AddRange(lines.Skip(1).Select(line => (IReadOnlyList<string>)["", "", "", line, ""]));
        }

        var query = CurrentQuery();
        var (from, to) = query.LocalFrom <= query.LocalTo ? (query.LocalFrom, query.LocalTo) : (query.LocalTo, query.LocalFrom);
        var search = string.IsNullOrWhiteSpace(query.Search) ? "بدون بحث" : "بحث: " + query.Search.Trim();
        return new ReportTable
        {
            Title = "سجل النشاط",
            Subtitle = $"الفترة من {from:yyyy-MM-dd} إلى {to:yyyy-MM-dd} - {_services.CurrentSettings.PharmacyName}",
            SummaryLine = $"{_cmbUser.SelectedItem}  ·  {_cmbAction.SelectedItem}  ·  {search}  ·  العدد: {entries.Count}",
            Landscape = true,
            Columns =
            [
                new ReportTableColumn("الوقت", 1.4f),
                new ReportTableColumn("المستخدم", 1.7f),
                new ReportTableColumn("العملية", 1.8f),
                new ReportTableColumn("التفاصيل", 5f),
                new ReportTableColumn("النتيجة", 0.8f)
            ],
            Rows = rows
        };
    }

    public void SelectUserForTests(string? userId) => _cmbUser.SelectedIndex = IndexOf(_cmbUser, userId);
    public void SelectActionForTests(string? action) => _cmbAction.SelectedIndex = IndexOf(_cmbAction, action);
    public void SearchForTests(string text) => _txtSearch.Text = text;

    public void SetPeriodForTests(DateTime from, DateTime to)
    {
        _dtFrom.Value = from;
        _dtTo.Value = to;
    }

    public int TotalForTests => _pager.TotalCount;
    public bool IsReadOnlyForTests => _grid.ReadOnly && !_grid.AllowUserToAddRows && !_grid.AllowUserToDeleteRows;

    public IReadOnlyList<string> VisibleActionsForTests() =>
        _grid.Rows.Cast<DataGridViewRow>().Select(r => r.Cells["Action"].Value?.ToString() ?? "").ToList();

    private void LoadPage()
    {
        _grid.Rows.Clear();
        foreach (var entry in _services.UserActivity.Search(CurrentQuery(), _pager.PageSize, _pager.Offset))
        {
            var cells = Cells(entry);
            var row = _grid.Rows[_grid.Rows.Add([.. cells])];
            for (var i = 0; i < cells.Length; i++)
                row.Cells[i].ToolTipText = cells[i];
        }
    }

    private static string[] Cells(UserActivityLog entry) =>
    [
        UtcClock.FormatLocalDateTime(entry.OccurredAtUtc),
        HumanIdRules.FormatNameWithCode(entry.UserFullName, entry.UserCode),
        UserActivityLabels.Label(entry.Action),
        string.IsNullOrWhiteSpace(entry.Details) ? "-" : entry.Details,
        entry.Result
    ];

    private void Export()
    {
        var table = BuildTable(forPrint: false);
        if (!ReportExportHelper.ExportTableToCsv(table, "سجل-النشاط", this))
            return;
        _services.LogExport("سجل النشاط", table.Rows.Count);
        Reload();
    }

    private void Print() => ReportExportHelper.PrintTablePreview(BuildTable(forPrint: true), this);

    private void Run(Action action, string failureTitle)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, failureTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static List<string> WrapText(string text, int width)
    {
        var lines = new List<string>();
        var rest = text.ReplaceLineEndings(" ").Trim();
        while (rest.Length > width)
        {
            var cut = rest.LastIndexOf(' ', width);
            if (cut <= 0)
                cut = width;
            lines.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        lines.Add(rest);
        return lines;
    }

    private TableLayoutPanel BuildFilters()
    {
        var captionH = AppTheme.CaptionHeight(10f);
        var inputH = _txtSearch.PreferredSize.Height; // the text box sizes itself; the others stretch to match
        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 5,
            RowCount = 2,
            Height = captionH + inputH + 16,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 0, 0, 12)
        };
        var dateW = _dtFrom.RequiredWidth + 28;
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW));
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW));
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var fields = new (string Caption, Control Field)[]
        {
            ("المستخدم", _cmbUser), ("العملية", _cmbAction), ("من", _dtFrom), ("إلى", _dtTo), ("بحث", _txtSearch)
        };
        for (var i = 0; i < fields.Length; i++)
        {
            var (caption, field) = fields[i];
            field.MinimumSize = new Size(field.MinimumSize.Width, 0);
            field.Height = inputH;
            field.Margin = new Padding(0, 0, 8, 0);
            host.Controls.Add(new Label
            {
                Text = "\u200F" + caption,
                Font = AppTheme.FontBold(10f),
                ForeColor = AppTheme.TextMuted,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 8, 0),
                TextAlign = ContentAlignment.MiddleRight,
                RightToLeft = RightToLeft.No,
                BackColor = Color.White
            }, i, 0);
            host.Controls.Add(field, i, 1);
        }

        return host;
    }

    private void ConfigureGrid()
    {
        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _grid.RowTemplate.Height = 40;
        _grid.ShowCellToolTips = true;
        _grid.RightToLeft = RightToLeft.Yes;
        ApplyArabicGridAlignment();

        AddColumn("When", "الوقت", 165);
        AddColumn("User", "المستخدم", 200);
        AddColumn("Action", "العملية", 180);
        var details = AddColumn("Details", "التفاصيل", 260);
        details.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        details.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        AddColumn("Result", "النتيجة", 85);
        _grid.RowTemplate.MinimumHeight = 40;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;

        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0)
                return;
            e.CellStyle!.Alignment = DataGridViewContentAlignment.MiddleLeft;
            // Keep date then time in reading order inside the RTL grid; the stored value stays plain.
            if (e.ColumnIndex == 0 && e.Value is string stamp)
            {
                e.Value = "\u202A" + stamp + "\u202C";
                e.FormattingApplied = true;
            }
        };
    }

    private DataGridViewTextBoxColumn AddColumn(string name, string header, int width)
    {
        var column = new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            Width = width,
            MinimumWidth = Math.Min(width, 150),
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        // RTL + MiddleLeft + TextH Near = محاذاة يمين مناسبة للعربية
        column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        column.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        column.DefaultCellStyle.Padding = new Padding(10, 4, 10, 4);
        _grid.Columns.Add(column);
        return column;
    }

    private void ApplyArabicGridAlignment()
    {
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.DataCell.Content.Padding = new Padding(10, 6, 10, 6);
        _grid.StateCommon.HeaderColumn.Content.Padding = new Padding(10, 6, 10, 6);
    }

    private static KryptonComboBox CreateCombo()
    {
        var combo = new KryptonComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 14 };
        AppTheme.StyleCombo(combo);
        combo.RightToLeft = RightToLeft.Yes;
        // Krypton does not mirror the closed box, so Far is what puts the text on the right edge.
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        combo.StateCommon.Item.Content.ShortText.TextH = PaletteRelativeAlign.Near;
        return combo;
    }

    private static WesternDateField CreateDate(DateTime value)
    {
        var field = new WesternDateField { Value = value, Dock = DockStyle.Fill };
        field.MinimumSize = new Size(field.RequiredWidth, 0);
        return field;
    }

    private static void FitBarButton(KryptonButton btn)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var width = Math.Max(128, TextRenderer.MeasureText(btn.Text, font).Width + 56);
        btn.MinimumSize = new Size(width, BarButtonHeight);
        btn.Size = new Size(width, BarButtonHeight);
    }

    private static int IndexOf(KryptonComboBox combo, string? key)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is FilterItem item && item.Key == key)
                return i;
        }

        return -1;
    }

    private sealed record FilterItem(string? Key, string Label)
    {
        public override string ToString() => Label;
    }
}
