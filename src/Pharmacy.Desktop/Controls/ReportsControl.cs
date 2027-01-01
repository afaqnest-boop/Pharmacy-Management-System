using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class ReportsControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;

    private readonly WesternDateField _dtFromDate;
    private readonly WesternTimeField _tmFromTime;
    private readonly WesternDateField _dtToDate;
    private readonly WesternTimeField _tmToTime;
    private readonly ReportTypeChooser _reportType;
    private readonly Panel _typeHost;
    private readonly Label _typeCaption;
    private readonly KryptonComboBox _cmbEmployee;
    private readonly Panel _employeeHost;

    private readonly Label _lblKpi1Val;
    private readonly Label _lblKpi1Sub;
    private readonly Label _lblKpi2Val;
    private readonly Label _lblKpi2Sub;
    private readonly Label _lblKpi3Val;
    private readonly Label _lblKpi3Sub;
    private readonly Label _lblKpi4Val;
    private readonly Label _lblKpi4Sub;

    private readonly KryptonDataGridView _gridMain;
    private readonly Label _lblTableTitle;
    private readonly Panel _scrollBody;
    private readonly Panel _filterCard;
    private readonly TableLayoutPanel _kpiRow;
    private readonly Panel _tableCard;
    private CapturedGridPager _pager = null!;

    public ReportsControl(AppServices services)
    {
        services.RequireScreen(AppNavKeys.Reports);
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);
        // Dock.Fill children eat AutoScroll — stack with Dock.Top inside a body instead.
        AutoScroll = true;

        _gridMain = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridMain);
        // Fill squeezes many columns → ellipsis; fixed widths + horizontal scroll instead.
        _gridMain.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _gridMain.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        AppTheme.UseHorizontalGridScroll(_gridMain);
        _gridMain.ShowCellToolTips = true;
        _gridMain.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _gridMain.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _gridMain.MouseEnter += (_, _) =>
        {
            if (!_gridMain.Focused && _gridMain.CanFocus)
                _gridMain.Focus();
        };
        GridCopyHelper.Attach(_gridMain, openOnDoubleClick: true);
        ApplyGridRtlAlignment();

        const int actionBtnH = 42;
        const int actionGap = 10;
        var inputH = AppTheme.InputHeight();
        var captionH = AppTheme.CaptionHeight(10.5f);

        // —— Filter card ——
        _filterCard = AppTheme.CreateCardPanel(new Padding(16, 14, 16, 14));
        var filterCard = _filterCard;
        filterCard.Dock = DockStyle.Top;
        filterCard.RightToLeft = RightToLeft.No;

        var filterTitle = MakeRtlLabel(
            "\u200Fإعداد التقرير",
            AppTheme.FontBold(12f),
            AppTheme.TextPrimary,
            ContentAlignment.MiddleRight,
            AppTheme.CaptionHeight(12f));

        // Row 1: report type (full width stack)
        _typeCaption = MakeRtlLabel(
            "\u200Fنوع التقرير",
            AppTheme.FontBold(10.5f),
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            captionH);

        _reportType = new ReportTypeChooser
        {
            Dock = DockStyle.Top,
            Margin = Padding.Empty
        };
        _reportType.SelectedIndexChanged += (_, _) =>
        {
            SyncEmployeeFilterVisibility();
            RunReport();
        };

        _typeHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = captionH + _reportType.Height + 8,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _typeHost.Controls.Add(_reportType);
        _typeHost.Controls.Add(_typeCaption);
        _typeHost.Resize += (_, _) => LayoutReportTypeOptions();
        _reportType.SizeChanged += (_, _) => LayoutReportTypeOptions();

        // Employee filter (sales / discounts / employee report)
        var employeeCaption = MakeRtlLabel(
            "\u200Fالموظف",
            AppTheme.FontBold(10.5f),
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            captionH);

        _cmbEmployee = new KryptonComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = Padding.Empty,
            Height = inputH
        };
        AppTheme.StyleCombo(_cmbEmployee);
        LoadEmployeeFilterItems();
        _cmbEmployee.SelectedIndexChanged += (_, _) => RunReport();

        _employeeHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = captionH + inputH + 8,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Visible = false
        };
        _employeeHost.Controls.Add(_cmbEmployee);
        _employeeHost.Controls.Add(employeeCaption);

        // Row 2: period — two identical RTL rows (من / إلى), fixed widths
        var rangeCaption = MakeRtlLabel(
            "\u200Fالتاريخ والوقت",
            AppTheme.FontBold(10.5f),
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            captionH);

        var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var dayEndTime = new DateTime(DateTime.Today.Year, DateTime.Today.Month, DateTime.Today.Day, 23, 59, 0);

        var labelW = 78;
        const int periodGap = 8;
        var pickerH = AppTheme.InputHeight();
        EnsureWesternDigitCulture();

        _dtFromDate = new WesternDateField { Value = monthStart };
        _tmFromTime = new WesternTimeField { Value = monthStart };
        _dtToDate = new WesternDateField { Value = DateTime.Today };
        _tmToTime = new WesternTimeField { Value = dayEndTime };
        var dateW = _dtFromDate.Width;
        var timeW = _tmFromTime.Width;
        // Room for the side padding every label gets; without it the second word wraps out of sight.
        labelW = Math.Max(labelW, TextRenderer.MeasureText("إلى تاريخ", AppTheme.FontBold(10f)).Width + 36);

        // RightToLeft=Yes → column 0 is physical right. Same geometry for both rows.
        var periodTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 2,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(0, 2, 0, 2),
            Margin = Padding.Empty
        };
        periodTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelW));
        periodTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dateW + periodGap));
        periodTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelW));
        periodTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, timeW + periodGap));
        periodTable.RowStyles.Add(new RowStyle(SizeType.Absolute, pickerH + 10));
        periodTable.RowStyles.Add(new RowStyle(SizeType.Absolute, pickerH + 10));

        void AddPeriodCell(Control control, int col, int row, int cellW)
        {
            control.Dock = DockStyle.None;
            control.Margin = new Padding(0, 4, periodGap, 4);
            control.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            if (control is Label lbl)
            {
                lbl.Width = cellW;
                lbl.Height = pickerH;
                lbl.Margin = new Padding(0, 4, 4, 4);
            }
            periodTable.Controls.Add(control, col, row);
        }

        AddPeriodCell(MakePeriodLabel("من تاريخ", labelW, pickerH), 0, 0, labelW);
        AddPeriodCell(_dtFromDate, 1, 0, dateW);
        AddPeriodCell(MakePeriodLabel("ساعة", labelW, pickerH), 2, 0, labelW);
        AddPeriodCell(_tmFromTime, 3, 0, timeW);

        AddPeriodCell(MakePeriodLabel("إلى تاريخ", labelW, pickerH), 0, 1, labelW);
        AddPeriodCell(_dtToDate, 1, 1, dateW);
        AddPeriodCell(MakePeriodLabel("ساعة", labelW, pickerH), 2, 1, labelW);
        AddPeriodCell(_tmToTime, 3, 1, timeW);

        var periodRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = (pickerH + 10) * 2 + 8,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = Padding.Empty
        };
        periodTable.Dock = DockStyle.Right;
        periodRow.Controls.Add(periodTable);

        // Row 3: actions
        var actionsCaption = MakeRtlLabel(
            "\u200Fالإجراءات",
            AppTheme.FontBold(10.5f),
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            captionH);

        var btnExport = new KryptonButton { Text = "تصدير جدول", Margin = new Padding(actionGap, 0, 0, 0) };
        AppTheme.StyleSecondaryButton(btnExport, 10f);
        FitActionButton(btnExport, actionBtnH);
        btnExport.Click += (_, _) =>
        {
            _pager.ShowAll();
            try
            {
                if (ReportExportHelper.ExportGridToCsv(_gridMain, "pharmacy_report", FindForm()))
                    _services.LogExport(string.IsNullOrWhiteSpace(_reportType.SelectedText) ? "تقرير الصيدلية" : _reportType.SelectedText, _gridMain.Rows.Count);
            }
            finally { _pager.ShowPage(); }
        };

        var btnPrint = new KryptonButton { Text = "طباعة التقرير", Margin = new Padding(actionGap, 0, 0, 0) }.AsPrint();
        AppTheme.StyleSecondaryButton(btnPrint, 10f);
        FitActionButton(btnPrint, actionBtnH);
        btnPrint.Click += (_, _) =>
        {
            var title = string.IsNullOrWhiteSpace(_reportType.SelectedText) ? "تقرير الصيدلية" : _reportType.SelectedText;
            var (fromPrint, toPrint) = GetSelectedRange();
            var sub = $"الفترة من {FormatRange(fromPrint)} إلى {FormatRange(toPrint)} - {_services.CurrentSettings.PharmacyName}";
            _pager.ShowAll();
            try { ReportExportHelper.PrintGridPreview(_gridMain, title, sub, _services.PrintContext, FindForm()); }
            finally { _pager.ShowPage(); }
        };

        var btnRun = new KryptonButton { Text = "عرض التقرير", Margin = new Padding(actionGap, 0, 0, 0) };
        AppTheme.StylePrimaryButton(btnRun, 10f);
        FitActionButton(btnRun, actionBtnH);
        btnRun.Click += (_, _) => RunReport();

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.None,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        actionsFlow.Controls.Add(btnExport);
        actionsFlow.Controls.Add(btnPrint);
        actionsFlow.Controls.Add(btnRun);

        var actionsRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 8,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            AutoScroll = true
        };
        actionsRow.Controls.Add(actionsFlow);
        actionsRow.Resize += (_, _) => AlignFlowRight(actionsRow, actionsFlow);

        // Row 3: quick presets
        var presetsCaption = MakeRtlLabel(
            "\u200Fفترات سريعة",
            AppTheme.FontBold(10.5f),
            AppTheme.TextMuted,
            ContentAlignment.MiddleRight,
            captionH);

        var presetsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };

        var presetBtns = new[]
        {
            MakePresetButton("اليوم", () => SetDayRange(DateTime.Today, DateTime.Today), actionBtnH - 4),
            MakePresetButton("آخر 7 أيام", () => SetDayRange(DateTime.Today.AddDays(-6), DateTime.Today), actionBtnH - 4),
            MakePresetButton("هذا الشهر", () => SetDayRange(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), DateTime.Today), actionBtnH - 4),
            MakePresetButton("الشهر الماضي", () =>
            {
                var firstPrev = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
                SetDayRange(firstPrev, firstPrev.AddMonths(1).AddDays(-1));
            }, actionBtnH - 4),
            MakePresetButton("هذا العام", () => SetDayRange(new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today), actionBtnH - 4)
        };
        // Add left-to-right so last (هذا العام) is left; first (اليوم) is rightmost after reverse add:
        for (var i = presetBtns.Length - 1; i >= 0; i--)
            presetsFlow.Controls.Add(presetBtns[i]);

        var presetsRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 4,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            AutoScroll = true
        };
        presetsFlow.Dock = DockStyle.None;
        presetsRow.Controls.Add(presetsFlow);
        presetsRow.Resize += (_, _) => AlignFlowRight(presetsRow, presetsFlow);

        // Dock.Top stack: last added = top
        filterCard.Controls.Add(presetsRow);
        filterCard.Controls.Add(presetsCaption);
        filterCard.Controls.Add(actionsRow);
        filterCard.Controls.Add(actionsCaption);
        filterCard.Controls.Add(periodRow);
        filterCard.Controls.Add(rangeCaption);
        filterCard.Controls.Add(_employeeHost);
        filterCard.Controls.Add(_typeHost);
        filterCard.Controls.Add(filterTitle);
        RelayoutFilterCard();
        SyncEmployeeFilterVisibility();

        // —— KPI row ——
        _kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 12, 0, 12),
            RightToLeft = RightToLeft.Yes
        };
        var kpiRow = _kpiRow;
        for (var i = 0; i < 4; i++)
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        var (c1, v1, s1) = AppTheme.CreateKpiCard("إجمالي المبيعات في الفترة", "0.00", "0 فاتورة", AppTheme.Primary);
        var (c2, v2, s2) = AppTheme.CreateKpiCard("إجمالي خصومات المبيعات", "0.00", "لا توجد خصومات", AppTheme.Warning);
        var (c3, v3, s3) = AppTheme.CreateKpiCard("صافي الربح التقديري", "0.00", "المبيعات - تكلفة البضاعة", AppTheme.Success);
        var (c4, v4, s4) = AppTheme.CreateKpiCard("إجمالي المشتريات في الفترة", "0.00", "0 فاتورة شراء", AppTheme.Info);

        _lblKpi1Val = v1; _lblKpi1Sub = s1;
        _lblKpi2Val = v2; _lblKpi2Sub = s2;
        _lblKpi3Val = v3; _lblKpi3Sub = s3;
        _lblKpi4Val = v4; _lblKpi4Sub = s4;
        PolishKpiLabels(c1, c2, c3, c4);

        kpiRow.Height = c1.Height + kpiRow.Padding.Vertical;
        c1.Dock = DockStyle.Fill; c1.Margin = new Padding(0, 0, 8, 0);
        c2.Dock = DockStyle.Fill; c2.Margin = new Padding(4, 0, 4, 0);
        c3.Dock = DockStyle.Fill; c3.Margin = new Padding(4, 0, 4, 0);
        c4.Dock = DockStyle.Fill; c4.Margin = new Padding(8, 0, 0, 0);

        // With RightToLeft=Yes on table: col 0 is physical right.
        kpiRow.Controls.Add(c1, 0, 0);
        kpiRow.Controls.Add(c2, 1, 0);
        kpiRow.Controls.Add(c3, 2, 0);
        kpiRow.Controls.Add(c4, 3, 0);

        // —— Grid card ——
        _tableCard = AppTheme.CreateCardPanel(new Padding(14, 12, 14, 14));
        var tableCard = _tableCard;
        tableCard.Dock = DockStyle.Top;
        tableCard.Height = 420;
        tableCard.RightToLeft = RightToLeft.No;
        tableCard.MinimumSize = new Size(0, 280);

        _lblTableTitle = MakeRtlLabel(
            "\u200Fتفاصيل التقرير",
            AppTheme.FontBold(12f),
            AppTheme.TextPrimary,
            ContentAlignment.MiddleRight,
            AppTheme.CaptionHeight(12f));
        _lblTableTitle.Padding = new Padding(4, 0, 4, 8);

        tableCard.Controls.Add(_gridMain);
        _pager = CapturedGridPager.Attach(tableCard, _gridMain);
        tableCard.Controls.Add(_lblTableTitle);

        _scrollBody = new Panel
        {
            Location = Point.Empty,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        // Dock.Top stack inside body: last added = top
        _scrollBody.Controls.Add(tableCard);
        _scrollBody.Controls.Add(kpiRow);
        _scrollBody.Controls.Add(filterCard);
        Controls.Add(_scrollBody);

        Resize += (_, _) => LayoutScrollBody();
        HandleCreated += (_, _) => LayoutScrollBody();
        _gridMain.RowsAdded += (_, _) => RequestScrollBodyLayout();
        _gridMain.RowsRemoved += (_, _) => RequestScrollBodyLayout();
        _gridMain.ColumnWidthChanged += (_, _) => RequestScrollBodyLayout();
        _gridMain.MouseWheel += (_, e) =>
        {
            if (e is HandledMouseEventArgs handled)
                handled.Handled = true;
            if (!VerticalScroll.Visible)
                return;
            var max = Math.Max(0, DisplayRectangle.Height - ClientSize.Height);
            AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Clamp(-AutoScrollPosition.Y - e.Delta, 0, max));
        };
        LayoutScrollBody();
    }

    private bool _scrollBodyLayoutQueued;

    private void RequestScrollBodyLayout()
    {
        if (_scrollBodyLayoutQueued || !IsHandleCreated)
            return;
        _scrollBodyLayoutQueued = true;
        BeginInvoke(() =>
        {
            _scrollBodyLayoutQueued = false;
            LayoutScrollBody();
        });
    }

    protected override Point ScrollToControl(Control activeControl) =>
        activeControl == _gridMain ? DisplayRectangle.Location : base.ScrollToControl(activeControl);

    /// <summary>Table card height that shows one full page (up to ten rows) without a grid scrollbar.</summary>
    private int TableCardHeightForPage()
    {
        if (_tableCard is null)
            return 0;
        var rows = Math.Min(_gridMain.Rows.GetRowCount(DataGridViewElementStates.Visible), GridPaging.PageSize);
        return _tableCard.Padding.Vertical + _lblTableTitle.Height + AppTheme.GridHeightForRows(_gridMain, rows, _pager.Bar.Height);
    }

    private static void AlignFlowRight(Panel host, FlowLayoutPanel flow)
    {
        flow.PerformLayout();
        var needed = flow.PreferredSize.Width;
        var avail = host.ClientSize.Width;
        flow.Height = Math.Max(flow.PreferredSize.Height, host.ClientSize.Height);
        if (needed <= avail)
        {
            flow.Width = needed;
            flow.Left = Math.Max(0, avail - needed);
            host.AutoScrollMinSize = Size.Empty;
        }
        else
        {
            flow.Width = needed;
            flow.Left = 0;
            host.AutoScrollMinSize = new Size(needed, 0);
        }
    }

    private void LayoutScrollBody()
    {
        if (!IsHandleCreated || _scrollBody is null || _filterCard is null || _kpiRow is null || _tableCard is null)
            return;

        var pad = Padding;
        var viewW = Math.Max(320, ClientSize.Width - pad.Horizontal);
        if (VerticalScroll.Visible)
            viewW = Math.Max(320, ClientSize.Width - pad.Horizontal - SystemInformation.VerticalScrollBarWidth);

        LayoutReportTypeOptions();
        RefreshFilterCardHeight();

        var chromeH = _filterCard.Height + _kpiRow.Height;
        var viewH = Math.Max(0, ClientSize.Height - pad.Vertical);
        // Fill remaining viewport when tall; keep a usable min height so the page can scroll when short.
        var tableH = Math.Max(Math.Max(280, viewH - chromeH), TableCardHeightForPage());
        _tableCard.Height = tableH;

        _scrollBody.Width = viewW;
        _scrollBody.Height = chromeH + tableH;
        _scrollBody.Location = Point.Empty;
        AutoScrollMinSize = new Size(0, _scrollBody.Height);
    }

    private void ApplyGridRtlAlignment()
    {
        _gridMain.RightToLeft = RightToLeft.Yes;
        _gridMain.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridMain.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridMain.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridMain.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _gridMain.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _gridMain.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _gridMain.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0)
                e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        };
    }

    private static void PolishKpiLabels(params Panel[] cards)
    {
        foreach (var card in cards)
        {
            foreach (Control c in card.Controls)
            {
                if (c is not Label lbl)
                    continue;
                lbl.RightToLeft = RightToLeft.No;
                lbl.TextAlign = ContentAlignment.MiddleRight;
                lbl.AutoEllipsis = false;
                if (!lbl.Text.StartsWith('\u200F'))
                    lbl.Text = "\u200F" + lbl.Text;
            }
        }
    }

    private static Label MakeRtlLabel(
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
        BackColor = Color.White,
        Padding = new Padding(2, 0, 2, 0)
    };

    private static Label MakeChipLabel(string text)
    {
        var font = AppTheme.FontBold(10f);
        return new Label
        {
            Text = "\u200F" + text,
            Font = font,
            ForeColor = AppTheme.TextMuted,
            AutoSize = false,
            Width = TextRenderer.MeasureText(text, font).Width + 16,
            Height = AppTheme.InputHeight(),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Margin = new Padding(8, 0, 0, 0),
            BackColor = Color.White
        };
    }

    private static Label MakePeriodLabel(string text, int width, int height)
    {
        var font = AppTheme.FontBold(10f);
        return new Label
        {
            Text = "\u200F" + text,
            Font = font,
            ForeColor = AppTheme.TextMuted,
            AutoSize = false,
            Width = width,
            Height = height,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Margin = Padding.Empty,
            BackColor = Color.White
        };
    }

    private KryptonButton MakePresetButton(string text, Action onClick, int height)
    {
        var btn = new KryptonButton
        {
            Text = text,
            Margin = new Padding(8, 0, 0, 0)
        };
        AppTheme.StyleSecondaryButton(btn, 9.5f);
        FitActionButton(btn, height, minWidth: 100);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(
            btn.Text,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        var pad = new Padding(16, 6, 16, 6);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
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
    }

    private void SetDayRange(DateTime fromDay, DateTime toDay)
    {
        // من 00:00 إلى 23:59 لليوم المحدد
        _dtFromDate.Value = fromDay.Date;
        _tmFromTime.Value = fromDay.Date; // 00:00
        _dtToDate.Value = toDay.Date;
        _tmToTime.Value = toDay.Date.AddHours(23).AddMinutes(59);
        RunReport();
    }

    private (DateTime From, DateTime To) GetSelectedRange()
    {
        var from = _dtFromDate.Value.Date + _tmFromTime.Value.TimeOfDay;
        var to = _dtToDate.Value.Date + _tmToTime.Value.TimeOfDay;
        // قص الثواني لتسهيل التعامل (الدقة بالدقيقة)
        from = new DateTime(from.Year, from.Month, from.Day, from.Hour, from.Minute, 0);
        to = new DateTime(to.Year, to.Month, to.Day, to.Hour, to.Minute, 0);
        if (to < from)
        {
            (from, to) = (to, from);
            ApplyRangeToPickers(from, to);
        }
        return (from, to);
    }

    private void ApplyRangeToPickers(DateTime from, DateTime to)
    {
        _dtFromDate.Value = from.Date;
        _tmFromTime.Value = from;
        _dtToDate.Value = to.Date;
        _tmToTime.Value = to;
    }

    private static string FormatRange(DateTime value) =>
        value.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private void LoadEmployeeFilterItems()
    {
        _cmbEmployee.Items.Clear();
        _cmbEmployee.Items.Add(new EmployeeComboItem(string.Empty, "جميع الموظفين"));
        foreach (var user in _services.Users.GetAll(includeInactive: true)
                     .OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var status = user.IsActive ? "" : " (موقوف)";
            var label = HumanIdRules.FormatNameWithCode(user.FullName, user.Code) + status;
            _cmbEmployee.Items.Add(new EmployeeComboItem(user.Id, label));
        }

        _cmbEmployee.SelectedIndex = 0;
    }

    private void SyncEmployeeFilterVisibility()
    {
        // Visible for sales detail, discounts, and employee summary.
        var show = _reportType.SelectedIndex is 1 or 2 or 3;
        if (_employeeHost.Visible == show)
            return;
        _employeeHost.Visible = show;
        RelayoutFilterCard();
    }

    private void RelayoutFilterCard()
    {
        if (_filterCard is null)
            return;

        LayoutReportTypeOptions();
        RefreshFilterCardHeight();
        LayoutScrollBody();
    }

    private void RefreshFilterCardHeight()
    {
        if (_filterCard is null)
            return;

        var contentH = 0;
        foreach (Control c in _filterCard.Controls)
        {
            if (c.Visible)
                contentH += c.Height;
        }

        _filterCard.Height = contentH + _filterCard.Padding.Vertical + 12;
    }

    private bool _layoutingReportTypes;

    private void LayoutReportTypeOptions()
    {
        if (_layoutingReportTypes || _typeHost is null || _reportType is null || _typeCaption is null)
            return;

        _layoutingReportTypes = true;
        try
        {
            var width = Math.Max(80, _typeHost.ClientSize.Width);
            if (_reportType.Width != width)
                _reportType.Width = width;
            var hostH = _typeCaption.Height + _reportType.Height + 8;
            if (_typeHost.Height != hostH)
                _typeHost.Height = hostH;
        }
        finally
        {
            _layoutingReportTypes = false;
        }
    }

    private string? GetSelectedCashierUserId()
    {
        if (_cmbEmployee.SelectedItem is EmployeeComboItem item && !string.IsNullOrWhiteSpace(item.Id))
            return item.Id;
        return null;
    }

    private string EmployeeTitleSuffix()
    {
        if (_cmbEmployee.SelectedItem is EmployeeComboItem item && !string.IsNullOrWhiteSpace(item.Id))
            return $" | الموظف: {item.DisplayName}";
        return "";
    }

    private static string DescribePaymentMethod(string method) => method switch
    {
        "Card" => "بطاقة",
        "BankTransfer" => "تحويل بنكي",
        "Other" => "أخرى",
        _ => "نقدي"
    };

    private sealed class EmployeeComboItem(string id, string displayName)
    {
        public string Id { get; } = id;
        public string DisplayName { get; } = displayName;
        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// Best-effort: reduce native digit substitution for controls that honor CurrentCulture.
    /// </summary>
    private static void EnsureWesternDigitCulture()
    {
        var current = System.Globalization.CultureInfo.CurrentCulture;
        if (current.NumberFormat.DigitSubstitution == System.Globalization.DigitShapes.None)
            return;

        var latin = (System.Globalization.CultureInfo)current.Clone();
        latin.NumberFormat.DigitSubstitution = System.Globalization.DigitShapes.None;
        System.Globalization.CultureInfo.CurrentCulture = latin;
        System.Globalization.CultureInfo.CurrentUICulture = latin;
    }

    /// <summary>Same as choosing the report's tile.</summary>
    public void ShowReport(int index) => _reportType.SelectIndex(index);

    public int SelectedReportForTests => _reportType.SelectedIndex;

    public void RefreshData() => RunReport();

    private void RunReport()
    {
        var (from, to) = GetSelectedRange();

        var cur = _services.CurrentSettings.CurrencySymbol;
        var financial = _services.Reports.GetFinancialSummary(from, to);

        SetKpi(_lblKpi1Val, Money.Format(financial.TotalSalesMinor, cur));
        SetKpi(_lblKpi1Sub, financial.ReturnCount > 0
            ? $"{financial.SalesInvoiceCount} فاتورة بيع · {financial.ReturnCount} مرتجع"
            : $"{financial.SalesInvoiceCount} فاتورة بيع");

        SetKpi(_lblKpi2Val, Money.Format(financial.TotalSalesDiscountsMinor, cur));
        SetKpi(_lblKpi2Sub, financial.DiscountedSalesCount > 0
            ? $"{financial.DiscountedSalesCount} فاتورة عليها خصم"
            : "لا توجد خصومات في الفترة");

        SetKpi(_lblKpi3Val, Money.Format(financial.GrossProfitMinor, cur));
        SetKpi(_lblKpi3Sub, financial.UnsellableLossMinor > 0
            ? $"تكلفة البضاعة: {Money.Format(financial.CostOfGoodsSoldMinor, cur)} · خسارة المرتجعات غير القابلة للبيع: {Money.Format(financial.UnsellableLossMinor, cur)}"
            : $"تكلفة البضاعة: {Money.Format(financial.CostOfGoodsSoldMinor, cur)}");

        SetKpi(_lblKpi4Val, Money.Format(financial.TotalPurchasesMinor, cur));
        SetKpi(_lblKpi4Sub, financial.TotalPurchaseDiscountsMinor > 0
            ? $"{financial.PurchaseInvoiceCount} شراء | خصم موردين: {Money.Format(financial.TotalPurchaseDiscountsMinor, cur)}"
            : $"{financial.PurchaseInvoiceCount} فاتورة شراء");

        _gridMain.Columns.Clear();
        _gridMain.Rows.Clear();

        switch (_reportType.SelectedIndex)
        {
            case 0:
                _lblTableTitle.Text = $"\u200Fالملخص اليومي للمبيعات والخصومات والمشتريات ({FormatRange(from)} - {FormatRange(to)})";
                _gridMain.Columns.Add("Date", "التاريخ");
                _gridMain.Columns.Add("SalesCount", "فواتير البيع");
                _gridMain.Columns.Add("Sales", "صافي المبيعات");
                _gridMain.Columns.Add("Discounts", "خصومات المبيعات");
                _gridMain.Columns.Add("PurchasesCount", "فواتير الشراء");
                _gridMain.Columns.Add("Purchases", "إجمالي المشتريات");
                _gridMain.Columns.Add("PurchaseReturns", "مرتجعات المشتريات");
                _gridMain.Columns.Add("Returns", "مرتجعات");
                _gridMain.Columns.Add("Credit", "قيمة المرتجعات");
                _gridMain.Columns.Add("Debt", "إلغاء الدين");
                _gridMain.Columns.Add("Refund", "المبالغ المرتجعة");
                _gridMain.Columns.Add("Loss", "خسارة المرتجعات غير القابلة للبيع");
                _gridMain.Columns.Add("Profit", "صافي الربح التقديري");
                foreach (var d in financial.DailyBreakdown)
                {
                    _gridMain.Rows.Add(
                        d.DateKey,
                        d.SalesCount,
                        Money.Format(d.SalesMinor, cur),
                        Money.Format(d.SalesDiscountsMinor, cur),
                        d.PurchasesCount,
                        Money.Format(d.PurchasesMinor, cur),
                        Money.Format(d.PurchaseReturnCreditMinor, cur),
                        d.ReturnCount,
                        Money.Format(d.MerchandiseCreditMinor, cur),
                        Money.Format(d.DebtCancelledMinor, cur),
                        Money.Format(d.RefundMinor, cur),
                        Money.Format(d.UnsellableLossMinor, cur),
                        Money.Format(d.ProfitMinor, cur));
                }
                break;

            case 1:
                var salesRep = _services.Reports.GetSalesReport(from, to, includeVoided: true, cashierUserId: GetSelectedCashierUserId());
                _lblTableTitle.Text =
                    $"\u200Fتقرير المبيعات التفصيلي ({salesRep.InvoiceCount} فاتورة | خصومات: {Money.Format(salesRep.TotalDiscountsMinor, cur)}{EmployeeTitleSuffix()})";
                _gridMain.Columns.Add("Inv", "رقم الفاتورة");
                _gridMain.Columns.Add("Date", "التاريخ والوقت");
                _gridMain.Columns.Add("Customer", "المشتري");
                _gridMain.Columns.Add("Cashier", "الصيدلي");
                _gridMain.Columns.Add("Units", "الكمية");
                _gridMain.Columns.Add("Subtotal", "المجموع");
                _gridMain.Columns.Add("Discount", "الخصم");
                _gridMain.Columns.Add("Reason", "سبب الخصم");
                _gridMain.Columns.Add("Net", "الصافي");
                _gridMain.Columns.Add("Profit", "الربح التقديري");
                _gridMain.Columns.Add("Account", "الحساب المالي");
                _gridMain.Columns.Add("Status", "الحالة");
                foreach (var r in salesRep.Rows)
                {
                    _gridMain.Rows.Add(
                        r.InvoiceNumber,
                        UtcClock.FormatLocalDateTime(r.SaleDateUtc),
                        HumanIdRules.FormatNameWithCode(r.CustomerName, r.CustomerCode),
                        HumanIdRules.FormatNameWithCode(r.CashierName, r.CashierCode),
                        r.TotalUnits,
                        Money.Format(r.SubtotalMinor, cur),
                        Money.Format(r.DiscountMinor, cur),
                        string.IsNullOrWhiteSpace(r.DiscountReason) ? "-" : r.DiscountReason,
                        Money.Format(r.NetTotalMinor, cur),
                        Money.Format(r.EstimatedProfitMinor, cur),
                        r.PaidAmountMinor > 0
                            ? FinancialAccountDisplay.AccountColumn(r.FinancialAccountId, r.FinancialAccountNameAr, r.FinancialAccountIsActive)
                            : "—",
                        r.Status == "Completed" ? "مكتملة" : "ملغاة");
                }
                break;

            case 2:
                var discountRep = _services.Reports.GetSalesReport(from, to, includeVoided: false, cashierUserId: GetSelectedCashierUserId());
                var discounted = discountRep.Rows.Where(r => r.DiscountMinor > 0).ToList();
                _lblTableTitle.Text =
                    $"\u200Fتقرير الخصومات ({discounted.Count} فاتورة | إجمالي الخصم: {Money.Format(discountRep.TotalDiscountsMinor, cur)}{EmployeeTitleSuffix()})";
                _gridMain.Columns.Add("Inv", "رقم الفاتورة");
                _gridMain.Columns.Add("Date", "التاريخ والوقت");
                _gridMain.Columns.Add("Customer", "المشتري");
                _gridMain.Columns.Add("Cashier", "الصيدلي");
                _gridMain.Columns.Add("Subtotal", "المجموع قبل الخصم");
                _gridMain.Columns.Add("Discount", "قيمة الخصم");
                _gridMain.Columns.Add("Reason", "سبب الخصم");
                _gridMain.Columns.Add("Net", "الصافي بعد الخصم");
                foreach (var r in discounted)
                {
                    _gridMain.Rows.Add(
                        r.InvoiceNumber,
                        UtcClock.FormatLocalDateTime(r.SaleDateUtc),
                        HumanIdRules.FormatNameWithCode(r.CustomerName, r.CustomerCode),
                        HumanIdRules.FormatNameWithCode(r.CashierName, r.CashierCode),
                        Money.Format(r.SubtotalMinor, cur),
                        Money.Format(r.DiscountMinor, cur),
                        string.IsNullOrWhiteSpace(r.DiscountReason) ? "-" : r.DiscountReason,
                        Money.Format(r.NetTotalMinor, cur));
                }
                break;

            case 3:
            {
                var cashierId = GetSelectedCashierUserId();
                if (!string.IsNullOrWhiteSpace(cashierId))
                {
                    // موظف محدد: تفصيل بكل فاتورة باعها (مبيعات / خصم / مقبوضات)
                    var empSales = _services.Reports.GetSalesReport(from, to, includeVoided: true, cashierUserId: cashierId);
                    var posted = _services.Reports.GetEmployeeSalesReport(from, to, cashierId)
                        .Rows.FirstOrDefault(row => row.CashierUserId == cashierId);
                    var returnNote = posted is null || posted.ReturnCount == 0
                        ? ""
                        : $" | مرتجعات سجلها: {posted.ReturnCount} | إلغاء دين: {Money.Format(posted.DebtCancelledMinor, cur)} | مبالغ مرتجعة: {Money.Format(posted.RefundMinor, cur)}";
                    _lblTableTitle.Text =
                        $"\u200Fتفاصيل فواتير الموظف ({empSales.Rows.Count} فاتورة | مبيعات: {Money.Format(empSales.TotalSalesMinor, cur)} | خصومات: {Money.Format(empSales.TotalDiscountsMinor, cur)} | مقبوضات: {Money.Format(empSales.TotalCollectedMinor, cur)}{returnNote}{EmployeeTitleSuffix()})";
                    _gridMain.Columns.Add("Inv", "رقم الفاتورة");
                    _gridMain.Columns.Add("Date", "التاريخ والوقت");
                    _gridMain.Columns.Add("Customer", "المشتري");
                    _gridMain.Columns.Add("Units", "الكمية");
                    _gridMain.Columns.Add("Subtotal", "المجموع");
                    _gridMain.Columns.Add("Discount", "الخصم");
                    _gridMain.Columns.Add("Reason", "سبب الخصم");
                    _gridMain.Columns.Add("Net", "الصافي");
                    _gridMain.Columns.Add("Collected", "المقبوض");
                    _gridMain.Columns.Add("Remaining", "المتبقي");
                    _gridMain.Columns.Add("Method", "طريقة الدفع");
                    _gridMain.Columns.Add("Account", "الحساب المالي");
                    _gridMain.Columns.Add("Status", "الحالة");
                    foreach (var r in empSales.Rows)
                    {
                        _gridMain.Rows.Add(
                            r.InvoiceNumber,
                            UtcClock.FormatLocalDateTime(r.SaleDateUtc),
                            HumanIdRules.FormatNameWithCode(r.CustomerName, r.CustomerCode),
                            r.TotalUnits,
                            Money.Format(r.SubtotalMinor, cur),
                            Money.Format(r.DiscountMinor, cur),
                            string.IsNullOrWhiteSpace(r.DiscountReason) ? "-" : r.DiscountReason,
                            Money.Format(r.NetTotalMinor, cur),
                            Money.Format(r.PaidAmountMinor, cur),
                            Money.Format(r.RemainingMinor, cur),
                            DescribePaymentMethod(r.PaymentMethod),
                            r.PaidAmountMinor > 0
                                ? FinancialAccountDisplay.AccountColumn(r.FinancialAccountId, r.FinancialAccountNameAr, r.FinancialAccountIsActive)
                                : "—",
                            r.Status == "Completed" ? "مكتملة" : "ملغاة");
                    }
                }
                else
                {
                    var empRep = _services.Reports.GetEmployeeSalesReport(from, to);
                    _lblTableTitle.Text =
                        $"\u200Fتقرير الموظفين ({empRep.EmployeeCount} موظف | مبيعات: {Money.Format(empRep.TotalNetSalesMinor, cur)} | خصومات: {Money.Format(empRep.TotalDiscountsMinor, cur)} | مقبوضات: {Money.Format(empRep.TotalCollectedMinor, cur)})";
                    _gridMain.Columns.Add("Code", "الرمز");
                    _gridMain.Columns.Add("Emp", "الموظف");
                    _gridMain.Columns.Add("Invoices", "عدد الفواتير");
                    _gridMain.Columns.Add("DiscCount", "فواتير بخصم");
                    _gridMain.Columns.Add("Subtotal", "المجموع قبل الخصم");
                    _gridMain.Columns.Add("Discounts", "إجمالي الخصومات");
                    _gridMain.Columns.Add("Net", "صافي المبيعات");
                    _gridMain.Columns.Add("Collected", "المقبوضات");
                    _gridMain.Columns.Add("Remaining", "المتبقي على العملاء");
                    _gridMain.Columns.Add("Returns", "مرتجعات");
                    _gridMain.Columns.Add("Credit", "قيمة المرتجعات");
                    _gridMain.Columns.Add("Refund", "المبالغ المرتجعة");
                    _gridMain.Columns.Add("Debt", "إلغاء الدين");
                    _gridMain.Columns.Add("Loss", "خسارة المرتجعات غير القابلة للبيع");
                    _gridMain.Columns.Add("Profit", "الربح التقديري");
                    foreach (var r in empRep.Rows)
                    {
                        _gridMain.Rows.Add(
                            string.IsNullOrWhiteSpace(r.CashierCode) ? "—" : r.CashierCode,
                            r.CashierName,
                            r.InvoiceCount,
                            r.DiscountedInvoiceCount,
                            Money.Format(r.SubtotalMinor, cur),
                            Money.Format(r.DiscountsMinor, cur),
                            Money.Format(r.NetSalesMinor, cur),
                            Money.Format(r.CollectedMinor, cur),
                            Money.Format(r.RemainingMinor, cur),
                            r.ReturnCount,
                            Money.Format(r.MerchandiseCreditMinor, cur),
                            Money.Format(r.RefundMinor, cur),
                            Money.Format(r.DebtCancelledMinor, cur),
                            Money.Format(r.UnsellableLossMinor, cur),
                            Money.Format(r.EstimatedProfitMinor, cur));
                    }
                }
                break;
            }

            case 4:
                var purRep = _services.Reports.GetPurchasesReport(from, to);
                _lblTableTitle.Text =
                    $"\u200Fتقرير المشتريات التفصيلي ({purRep.InvoiceCount} فاتورة | خصومات: {Money.Format(purRep.TotalDiscountsMinor, cur)}" +
                    (purRep.TotalFreeUnits > 0 ? $" | وحدات مشتراة: {purRep.TotalUnitsPurchased - purRep.TotalFreeUnits} | مجانية: {purRep.TotalFreeUnits}" : "") +
                    (purRep.ReturnCount > 0 ? $" | مرتجعات المشتريات: {Money.Format(purRep.MerchandiseCreditMinor, cur)}" : "") + ")";
                _gridMain.Columns.Add("Inv", "رقم الفاتورة");
                _gridMain.Columns.Add("Date", "التاريخ والوقت");
                _gridMain.Columns.Add("Supplier", "المورد");
                _gridMain.Columns.Add("Ref", "مرجع المورد");
                _gridMain.Columns.Add("User", "المسجل");
                _gridMain.Columns.Add("Units", "الوحدات المشتراة");
                _gridMain.Columns.Add("Free", "الوحدات المجانية");
                _gridMain.Columns.Add("Subtotal", "قبل الخصم");
                _gridMain.Columns.Add("Discount", "الخصم");
                _gridMain.Columns.Add("Total", "صافي التكلفة");
                foreach (var r in purRep.Rows)
                {
                    _gridMain.Rows.Add(
                        r.InvoiceNumber,
                        UtcClock.FormatLocalDateTime(r.PurchaseDateUtc),
                        HumanIdRules.FormatNameWithCode(r.SupplierName, r.SupplierCode),
                        r.SupplierInvoiceRef,
                        HumanIdRules.FormatNameWithCode(r.RecordedByName, r.RecordedByCode),
                        r.PurchasedUnits,
                        r.FreeUnits,
                        Money.Format(r.SubtotalMinor, cur),
                        Money.Format(r.DiscountMinor, cur),
                        Money.Format(r.TotalCostMinor, cur));
                }
                break;

            case 5:
                _lblTableTitle.Text = $"\u200Fأكثر الأدوية مبيعاً ({FormatRange(from)} - {FormatRange(to)})";
                _gridMain.Columns.Add("Code", "الرمز");
                _gridMain.Columns.Add("Med", "اسم الدواء");
                _gridMain.Columns.Add("Qty", "الكمية المباعة");
                _gridMain.Columns.Add("Rev", "إجمالي المبيعات");
                _gridMain.Columns.Add("Profit", "إجمالي الربح التقديري");
                foreach (var m in financial.TopMedicines)
                {
                    _gridMain.Rows.Add(
                        string.IsNullOrWhiteSpace(m.Code) ? "—" : m.Code,
                        m.ArabicName,
                        m.TotalQuantitySold,
                        Money.Format(m.TotalRevenueMinor, cur),
                        Money.Format(m.TotalProfitMinor, cur));
                }
                break;

            case 6:
                var lowStock = _services.Reports.GetLowStockAlerts();
                var expiry = _services.Reports.GetExpiryAlerts(_services.CurrentSettings.ExpiryAlertDays);
                _lblTableTitle.Text =
                    $"\u200Fتنبيهات المخزون ({lowStock.Count} نواقص | {expiry.Count} تشغيلة قريبة/منتهية الصلاحية)";
                _gridMain.Columns.Add("AlertType", "نوع التنبيه");
                _gridMain.Columns.Add("Code", "الرمز");
                _gridMain.Columns.Add("Medicine", "اسم الدواء");
                _gridMain.Columns.Add("Detail", "التفاصيل / التشغيلة");
                _gridMain.Columns.Add("Qty", "الكمية الحالية");
                _gridMain.Columns.Add("Note", "المطلوب / المتبقي");

                foreach (var ls in lowStock)
                {
                    var idx = _gridMain.Rows.Add("نقص مخزون", string.IsNullOrWhiteSpace(ls.Code) ? "—" : ls.Code, ls.ArabicName, ls.Category ?? "-", ls.CurrentQuantity, $"حد الطلب: {ls.ReorderLevel}");
                    _gridMain.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Warning;
                }
                foreach (var ex in expiry)
                {
                    var label = ex.IsExpired ? "منتهي الصلاحية" : "قريب الانتهاء";
                    var note = ex.IsExpired ? $"منتهي منذ {-ex.DaysUntilExpiry} يوم" : $"متبقي {ex.DaysUntilExpiry} يوم";
                    var idx = _gridMain.Rows.Add(label, string.IsNullOrWhiteSpace(ex.MedicineCode) ? "—" : ex.MedicineCode, ex.ArabicName, $"تشغيلة {ex.BatchNumber} ({ex.ExpiryDate})", ex.QuantityRemaining, note);
                    _gridMain.Rows[idx].DefaultCellStyle.ForeColor = ex.IsExpired ? AppTheme.Danger : AppTheme.Warning;
                }
                break;

            case 7:
            {
                var aging = _services.PartyStatements.GetCustomerAging(to.Date);
                _lblTableTitle.Text =
                    $"\u200Fأعمار ديون العملاء حتى {aging.AsOfLocalDate:yyyy/MM/dd} ({aging.Rows.Count} عميل | الإجمالي: {Money.Format(aging.TotalMinor, cur)})";
                _gridMain.Columns.Add("Code", "الرمز");
                _gridMain.Columns.Add("Customer", "العميل");
                _gridMain.Columns.Add("Phone", "الهاتف");
                _gridMain.Columns.Add("D0", "0-30");
                _gridMain.Columns.Add("D31", "31-60");
                _gridMain.Columns.Add("D61", "61-90");
                _gridMain.Columns.Add("D90", "+90");
                _gridMain.Columns.Add("Total", "الإجمالي");
                _gridMain.Columns.Add("LastPayment", "آخر دفعة");
                foreach (var row in aging.Rows)
                {
                    _gridMain.Rows.Add(
                        string.IsNullOrWhiteSpace(row.CustomerCode) ? "—" : row.CustomerCode,
                        row.CustomerName,
                        string.IsNullOrWhiteSpace(row.Phone) ? "—" : row.Phone,
                        Money.Format(row.CurrentMinor, cur),
                        Money.Format(row.Days31To60Minor, cur),
                        Money.Format(row.Days61To90Minor, cur),
                        Money.Format(row.Over90Minor, cur),
                        Money.Format(row.TotalMinor, cur),
                        CustomerDebtReportsForm.LastPaymentText(row, aging.AsOfLocalDate));
                }
                break;
            }

            case 8:
            {
                var log = _services.PartyStatements.GetCustomerCollectionLog(from, to);
                _lblTableTitle.Text =
                    $"\u200Fسجل تحصيل ديون العملاء ({log.PaymentCount} تحصيل | الإجمالي: {Money.Format(log.TotalMinor, cur)})";
                _gridMain.Columns.Add("Inv", "رقم السند");
                _gridMain.Columns.Add("Date", "التاريخ");
                _gridMain.Columns.Add("Customer", "العميل");
                _gridMain.Columns.Add("Account", "الحساب المالي");
                _gridMain.Columns.Add("Emp", "الموظف");
                _gridMain.Columns.Add("Collected", "المبلغ");
                _gridMain.Columns.Add("Detail", "التوزيع / الملاحظة");
                foreach (var row in log.Rows)
                {
                    var alloc = string.IsNullOrWhiteSpace(row.AllocationText) ? "" : row.AllocationText;
                    if (!string.IsNullOrWhiteSpace(row.Notes))
                        alloc = string.IsNullOrWhiteSpace(alloc) ? row.Notes! : alloc + " · " + row.Notes;
                    _gridMain.Rows.Add(
                        string.IsNullOrWhiteSpace(row.PaymentNumber) ? "—" : row.PaymentNumber,
                        UtcClock.FormatLocalDateTime(row.PaidAtUtc),
                        HumanIdRules.FormatNameWithCode(row.CustomerName, row.CustomerCode),
                        FinancialAccountDisplay.AccountColumn(row.FinancialAccountId, row.FinancialAccountNameAr, row.FinancialAccountIsActive),
                        HumanIdRules.FormatNameWithCode(row.EmployeeName, row.EmployeeCode),
                        Money.Format(row.AmountMinor, cur),
                        string.IsNullOrWhiteSpace(alloc) ? "—" : alloc);
                }
                break;
            }
            case 9 or 10 or 11:
                ShowBonuses(_services.Reports.GetSupplierBonusReport(from, to), _reportType.SelectedIndex, cur);
                break;
            case 12:
                ShowQuickReturns(_services.Reports.GetQuickReturnsReport(from, to), cur);
                break;
            case 13:
                ShowSupplierReturns(_services.Reports.GetSupplierReturnsReport(from, to), cur);
                break;
        }

        FinalizeReportGrid();
        _pager.Capture(resetPage: true);
    }

    /// <summary>For titles: Money.Format isolates its text, which turns the order of a title with several amounts around.</summary>
    private static string PlainMoney(long minor, string cur) =>
        "\u200E" + Money.FormatPlain(minor, cur).Replace(' ', '\u00A0') + "\u200F";

    private void ShowQuickReturns(ReturnItemsReport report, string cur)
    {
        _lblTableTitle.Text =
            $"\u202B{ReportTypeChooser.Titles[12]} ({report.ReturnCount} مرتجع | الوحدات: {report.Units} | القيمة: {PlainMoney(report.ValueMinor, cur)} | المردود للعملاء: {PlainMoney(report.PaidBackMinor, cur)})\u202C";
        AddReportColumns(("Inv", "رقم المرتجع"), ("Date", "التاريخ والوقت"), ("Med", "اسم الدواء"), ("Batch", "التشغيلة"), ("Expiry", "الصلاحية"),
            ("Qty", "الكمية"), ("Value", "القيمة"), ("State", "حالة البضاعة"), ("Settled", "التسوية"), ("Customer", "العميل"),
            ("Reason", "سبب المرتجع"), ("Emp", "الموظف"));
        foreach (var row in report.Rows)
            _gridMain.Rows.Add(row.ReturnNumber, UtcClock.FormatLocalDateTime(row.ReturnDateUtc), row.MedicineName,
                OrDash(row.BatchNumber), OrDash(row.ExpiryDate), row.Quantity, Money.Format(row.ValueMinor, cur),
                ReturnsLogDetailForm.DispositionLabel(row.Disposition)
                    + (row.Disposition == SaleReturnDispositions.Resellable ? "" : " · " + ReturnsLogDetailForm.WriteOffLabel(row.WriteOffReason)),
                SettlementText(row),
                row.PartyName is null ? "—" : HumanIdRules.FormatNameWithCode(row.PartyName, row.PartyCode),
                row.Reason, HumanIdRules.FormatNameWithCode(row.EmployeeName, row.EmployeeCode));
    }

    private void ShowSupplierReturns(ReturnItemsReport report, string cur)
    {
        var cancelled = report.CancellationCount > 0 ? $"، منها {report.CancellationCount} إلغاء فاتورة" : "";
        _lblTableTitle.Text =
            $"\u202B{ReportTypeChooser.Titles[13]} ({report.ReturnCount} مرتجع{cancelled} | الوحدات: {report.Units} | القيمة: {PlainMoney(report.ValueMinor, cur)})\u202C";
        AddReportColumns(("Inv", "رقم المرتجع"), ("Date", "التاريخ والوقت"), ("Supplier", "المورد"), ("Med", "اسم الدواء"), ("Qty", "الكمية"),
            ("Free", "منها مجاني"), ("Value", "القيمة"), ("Settled", "التسوية"), ("Kind", "النوع"), ("Invoice", "فاتورة الشراء"),
            ("Batch", "التشغيلة"), ("Expiry", "الصلاحية"), ("Reason", "سبب المرتجع"), ("Emp", "الموظف"));
        foreach (var row in report.Rows)
            _gridMain.Rows.Add(row.ReturnNumber, UtcClock.FormatLocalDateTime(row.ReturnDateUtc),
                HumanIdRules.FormatNameWithCode(row.PartyName ?? "", row.PartyCode), row.MedicineName,
                row.Quantity, row.FreeQuantity, Money.Format(row.ValueMinor, cur), SettlementText(row),
                row.IsInvoiceCancellation ? "إلغاء فاتورة" : "مرتجع", OrDash(row.InvoiceNumber), OrDash(row.BatchNumber), OrDash(row.ExpiryDate),
                row.Reason, HumanIdRules.FormatNameWithCode(row.EmployeeName, row.EmployeeCode));
    }

    /// <summary>How the whole document was settled. No amounts: they would repeat on each of its lines.</summary>
    private static string SettlementText(ReturnItemRow row)
    {
        var parts = new List<string>();
        if (row.DebtCancelledMinor > 0)
            parts.Add("خصم من الدين");
        if (row.SupplierCreditMinor > 0)
            parts.Add(SupplierCreditRules.AccountLabel);
        if (row.RefundMinor > row.SupplierCreditMinor)
            parts.Add(FinancialAccountDisplay.AccountColumn(row.FinancialAccountId, row.FinancialAccountNameAr, row.FinancialAccountIsActive));
        return parts.Count == 0 ? "—" : string.Join(" + ", parts);
    }

    private static string OrDash(string? text) => string.IsNullOrWhiteSpace(text) ? "—" : text;

    private void AddReportColumns(params (string Name, string Header)[] columns)
    {
        foreach (var (name, header) in columns)
            _gridMain.Columns.Add(name, header);
    }

    /// <summary>Free goods from suppliers by medicine, by supplier or line by line; the totals are the same in all three.</summary>
    private void ShowBonuses(SupplierBonusReport report, int index, string cur)
    {
        string Plain(long minor) => PlainMoney(minor, cur);
        _lblTableTitle.Text =
            $"\u202B{ReportTypeChooser.Titles[index]} (المشترى: {report.PurchasedUnits} | المجاني: {report.FreeUnits} | قيمة المجاني: {Plain(report.BonusValueMinor)} | المدفوع للموردين: {Plain(report.PaidToSuppliersMinor)})\u202C";

        void Columns(params (string Name, string Header)[] columns) => AddReportColumns(columns);

        switch (index)
        {
            case 9:
                Columns(("Code", "الرمز"), ("Med", "اسم الدواء"), ("Purchased", "المشترى"), ("Free", "المجاني"), ("Received", "إجمالي المستلم"),
                    ("Value", "قيمة المشتريات"), ("Price", "سعر شراء الوحدة"), ("Cost", "التكلفة الفعلية للوحدة"), ("Bonus", "قيمة المجاني"),
                    ("Sold", "الكمية المباعة"), ("Rev", "المبيعات"), ("SoldCost", "تكلفة المباع"), ("Profit", "الربح الإجمالي"));
                foreach (var row in report.Medicines)
                    _gridMain.Rows.Add(string.IsNullOrWhiteSpace(row.Code) ? "—" : row.Code, row.ArabicName,
                        row.PurchasedUnits, row.FreeUnits, row.ReceivedUnits,
                        Money.Format(row.PurchaseValueMinor, cur), Money.Format(row.PurchasePriceMinor, cur),
                        Money.Format(row.EffectiveCostMinor, cur), Money.Format(row.BonusValueMinor, cur),
                        row.SoldUnits, Money.Format(row.RevenueMinor, cur), Money.Format(row.CostOfSoldMinor, cur), Money.Format(row.ProfitMinor, cur));
                break;
            case 10:
                Columns(("Supplier", "المورد"), ("Invoices", "فواتير فيها مجاني"), ("Purchased", "المشترى"), ("Free", "المجاني"),
                    ("Received", "إجمالي المستلم"), ("Value", "قيمة المشتريات"), ("Bonus", "قيمة المجاني"));
                foreach (var row in report.Suppliers)
                    _gridMain.Rows.Add(HumanIdRules.FormatNameWithCode(row.SupplierName, row.SupplierCode), row.BonusInvoiceCount,
                        row.PurchasedUnits, row.FreeUnits, row.ReceivedUnits,
                        Money.Format(row.PurchaseValueMinor, cur), Money.Format(row.BonusValueMinor, cur));
                break;
            default:
                Columns(("Inv", "رقم الفاتورة"), ("Date", "التاريخ والوقت"), ("Supplier", "المورد"), ("Med", "اسم الدواء"), ("Batch", "التشغيلة"),
                    ("Purchased", "المشترى"), ("Free", "المجاني"), ("Received", "إجمالي المستلم"), ("Value", "قيمة المشترى"), ("Bonus", "قيمة المجاني"));
                foreach (var row in report.Lines)
                    _gridMain.Rows.Add(row.InvoiceNumber, UtcClock.FormatLocalDateTime(row.PurchaseDateUtc),
                        HumanIdRules.FormatNameWithCode(row.SupplierName, row.SupplierCode), row.MedicineName, row.BatchNumber,
                        row.PurchasedUnits, row.FreeUnits, row.ReceivedUnits,
                        Money.Format(row.PurchaseValueMinor, cur), Money.Format(row.BonusValueMinor, cur));
                break;
        }
    }

    private void FinalizeReportGrid()
    {
        _gridMain.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _gridMain.ScrollBars = AppTheme.GridScrollBars(_gridMain);
        _gridMain.ShowCellToolTips = true;

        foreach (DataGridViewColumn col in _gridMain.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            col.SortMode = DataGridViewColumnSortMode.NotSortable;
            col.MinimumWidth = 80;
            col.Resizable = DataGridViewTriState.True;

            // Size to content then lock width — avoids RTL ellipsis on long INV-/date values.
            var minPreferred = ResolveReportColumnWidth(col.Name, col.HeaderText);
            col.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
            var contentW = col.Width;
            col.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            col.Width = Math.Max(minPreferred, contentW + 16);

            // LTR codes/dates read clearer when anchored away from RTL clip edge.
            if (col.Name is "Inv" or "Invoice" or "Date")
                col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        }

        // Full text on hover when still long.
        foreach (DataGridViewRow row in _gridMain.Rows)
        {
            foreach (DataGridViewCell cell in row.Cells)
            {
                if (cell.Value is not null)
                    cell.ToolTipText = cell.Value.ToString();
            }
        }
    }

    private static int ResolveReportColumnWidth(string name, string header)
    {
        // Floor widths; FinalizeReportGrid grows further from actual cell content.
        return name switch
        {
            "Inv" or "Invoice" => 240,
            "Date" => 210,
            "Customer" or "Supplier" or "Med" or "Medicine" or "Emp" => 170,
            "Cashier" or "User" => 150,
            "Reason" or "Detail" or "Note" or "Ref" or "AlertType" => 160,
            "Subtotal" or "Discount" or "Discounts" or "Net" or "Collected" or "Remaining"
                or "Profit" or "Sales" or "Purchases" or "Total" or "Rev" or "Paid" => 140,
            "Method" or "Status" => 120,
            "D0" or "D31" or "D61" or "D90" => 110,
            "Phone" => 120,
            "Units" or "Qty" or "Invoices" or "DiscCount" or "SalesCount" or "PurchasesCount" => 100,
            _ => Math.Max(120, TextRenderer.MeasureText(header, AppTheme.FontBold(10.5f)).Width + 36)
        };
    }

    private static void SetKpi(Label lbl, string text)
    {
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Text = "\u200F" + text;
    }
}
