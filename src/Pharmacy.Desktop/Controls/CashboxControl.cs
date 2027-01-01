using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Services;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class CashboxControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly Label _lblBalanceCaption = new();
    private readonly Label _lblBalance = new();
    private readonly Label _lblStatus = new();
    private readonly Label _lblForeign = new();
    private readonly Label _badgeOpened = new();
    private readonly Label _badgeClose = new();
    private readonly Label _empty = new();
    private readonly KryptonDataGridView _grid = new();
    /// <summary>Which box the statement lists: the main cashbox first, then the foreign ones.</summary>
    private readonly KryptonComboBox _box = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private List<PaymentAccountOption> _foreignBoxes = [];
    private bool _fillingBoxes;
    private readonly KryptonButton _btnOpen = new() { Text = "تهيئة الصندوق" };
    private readonly KryptonButton _btnReceipt = new() { Text = "سند قبض" };
    private readonly KryptonButton _btnPayment = new() { Text = "سند صرف" };
    private readonly KryptonButton _btnTransfer = new() { Text = "تحويل" };
    private readonly KryptonButton _btnCount = new() { Text = "مطابقة النقد" };
    private readonly KryptonButton _btnClose = new() { Text = "إقفال اليوم" };
    private readonly KryptonButton _btnReverse = new() { Text = "عكس سند" };
    private readonly KryptonButton _btnExport = new() { Text = "تصدير CSV" };
    private readonly KryptonButton _btnPrint = new KryptonButton { Text = "طباعة الكشف" }.AsPrint();
    private readonly DateRangeFilter _period = new("آخر 30 يوماً");
    private readonly Panel _header;
    private CapturedGridPager _pager = null!;
    private string _statementSummary = "";
    private List<CashStatementRow> _statementRows = [];

    public CashboxControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(12);

        _header = BuildHeader();
        var toolbar = BuildToolbar();

        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        GridCopyHelper.Attach(_grid, openOnDoubleClick: true);

        _empty.Text = "\u200Fلا توجد حركات في الفترة";
        _empty.Font = AppTheme.FontRegular(11f);
        _empty.ForeColor = AppTheme.TextMuted;
        _empty.BackColor = Color.White;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.RightToLeft = RightToLeft.Yes;
        _empty.Dock = DockStyle.Fill;
        _empty.Visible = false;

        var gridCard = AppTheme.CreateCardPanel(new Padding(8));
        gridCard.Dock = DockStyle.Fill;
        gridCard.Controls.Add(_empty);
        gridCard.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(gridCard, _grid);
        _pager.PageChanged += (_, _) => AlignStatementColumns();

        Controls.Add(gridCard);
        Controls.Add(toolbar);
        Controls.Add(_header);
        GridPageScrollHost.Wrap(this, null, _grid);

        _box.SelectedIndexChanged += (_, _) =>
        {
            if (!_fillingBoxes)
                ShowStatement();
        };
        _period.RangeChanged += (_, _) => ShowStatement();
        _btnOpen.Click += (_, _) => OpenWizard();
        _btnReceipt.Click += (_, _) => OpenVoucher(CashVoucherTypes.Receipt);
        _btnPayment.Click += (_, _) => OpenVoucher(CashVoucherTypes.Payment);
        _btnTransfer.Click += (_, _) => OpenTransfer();
        _btnCount.Click += (_, _) => OpenCount(false);
        _btnClose.Click += (_, _) => OpenCount(true);
        _btnReverse.Click += (_, _) => ReverseSelected();
        _btnExport.Click += (_, _) => ExportStatement();
        _btnPrint.Click += (_, _) => PrintStatement();
    }

    public void RefreshData()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var snap = _services.Cashbox.GetSnapshot();
        var negative = snap.CurrentBalanceMinor < 0;

        _lblBalance.Text = "\u202A" + Money.Format(snap.CurrentBalanceMinor, cur) + "\u202C";
        _lblBalance.ForeColor = negative ? AppTheme.PrimaryDark : AppTheme.TextPrimary;
        var foreign = PaymentAccountUi.Load(_services, PaymentMethods.Cash, allowForeign: true).Where(a => a.CurrencyCode is not null).ToList();
        FillBoxes(foreign);
        _lblForeign.Visible = foreign.Count > 0;
        _lblForeign.Text = PopupStyle.Rtl("صناديق العملات: " + string.Join("  ·  ", foreign.Select(a => $"{a.NameAr}: {Money.Format(a.ForeignBalanceMinor, a.CurrencyCode)}")));
        // An open cashbox already says so in its badge; only the missing opening needs explaining.
        _lblStatus.Text = snap.IsOpened
            ? ""
            : "الصندوق غير مهيأ. اعرض الأرصدة الافتتاحية قبل الاعتماد. لا يُختلق رصيد نقدي تاريخي.";
        _lblStatus.Visible = !snap.IsOpened;

        StyleBadge(_badgeOpened, snap.IsOpened ? "مهيأ" : "غير مهيأ", snap.IsOpened);
        var closedThrough = snap.ClosedThroughBusinessDate?.Trim();
        var hasClose = !string.IsNullOrWhiteSpace(closedThrough);
        _badgeClose.Visible = hasClose;
        if (hasClose)
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            StyleBadge(
                _badgeClose,
                string.Equals(closedThrough, today, StringComparison.Ordinal)
                    ? "اليوم مقفل"
                    : "مغلق حتى " + closedThrough,
                emphasized: false);
        }

        _btnOpen.Visible = true;
        _btnOpen.Enabled = !snap.IsOpened && _services.CurrentUser?.Role == UserRoles.Admin;
        HighlightOpenButton(!snap.IsOpened);
        _btnTransfer.Enabled = FinancialTransferService.CanTransfer(_services.CurrentUser);

        _period.SetStart(DateTime.Today.AddDays(-30), DateTime.Today);
        ShowStatement();
        FitStatusWidth();
    }

    private PaymentAccountOption? ForeignBox => _box.SelectedIndex > 0 && _box.SelectedIndex <= _foreignBoxes.Count ? _foreignBoxes[_box.SelectedIndex - 1] : null;

    private void FillBoxes(List<PaymentAccountOption> foreign)
    {
        var chosen = ForeignBox?.Id;
        _fillingBoxes = true;
        try
        {
            _foreignBoxes = foreign;
            _box.Items.Clear();
            _box.Items.Add("كشف الصندوق الرئيسي");
            foreach (var box in foreign)
                _box.Items.Add("كشف " + PaymentAccountUi.Label(box));
            _box.SelectedIndex = foreign.FindIndex(b => b.Id == chosen) + 1;
            _box.Visible = foreign.Count > 0;
            AppTheme.FitCombo(_box);
        }
        finally
        {
            _fillingBoxes = false;
        }
    }

    public string? StatementCurrencyForTests => ForeignBox?.CurrencyCode;
    public DateRangeFilter PeriodForTests => _period;
    public string StatementSummaryForTests => _statementSummary;
    public void SelectBoxForTests(string financialAccountId) => SelectBox(financialAccountId);

    private void SelectBox(string? financialAccountId) => _box.SelectedIndex = _foreignBoxes.FindIndex(b => b.Id == financialAccountId) + 1;

    private void ShowStatement()
    {
        var statement = _services.Cashbox.GetStatement(_period.Period, ForeignBox?.Id);
        var cur = statement.CurrencyCode ?? _services.CurrentSettings.CurrencySymbol;
        _statementRows = statement.Rows;
        _grid.DataSource = statement.Rows.Select(r => new
        {
            التاريخ = "\u202A" + UtcClock.FormatLocalDateTime(r.EntryDateUtc) + "\u202C",
            المرجع = "\u202A" + (string.IsNullOrWhiteSpace(r.ReferenceNumber) ? "—" : r.ReferenceNumber) + "\u202C",
            الاتجاه = r.Direction,
            المبلغ = Money.Format(r.AmountMinor, cur),
            السبب = r.Reason,
            الطريقة = SalePaymentName(r.PaymentMethod),
            الموظف = r.ResponsibleName,
            الرصيد = Money.Format(r.RunningBalanceMinor, cur)
        }).ToList();
        _statementSummary = "افتتاحي " + Money.Format(statement.OpeningMinor, cur)
            + " · ختامي " + Money.Format(statement.ClosingMinor, cur);
        _pager.Capture(resetPage: true);
        AlignStatementColumns();
        ShowEmptyState(_pager.TotalCount == 0);
    }

    /// <summary>Looks in the statement of every box. False for an older voucher or one that did not move cash.</summary>
    public bool ShowVoucher(string voucherId)
    {
        _period.Reset();
        RefreshData();
        for (var box = 0; box < _box.Items.Count; box++)
        {
            _box.SelectedIndex = box;
            var index = _statementRows.FindIndex(r => r.SourceType == JournalSourceTypes.CashVoucher && r.SourceId == voucherId);
            if (AttentionFlash.Row(_grid, _pager, index))
                return true;
        }
        _box.SelectedIndex = 0;
        return false;
    }

    /// <summary>The balance, or the line that says the cashbox was never opened.</summary>
    public void HighlightState() => AttentionFlash.Figure(_services.Cashbox.GetSnapshot().IsOpened ? _lblBalance : _lblStatus);

    private Panel BuildHeader()
    {
        var header = AppTheme.CreateCardPanel(new Padding(18, 6, 18, 6));
        header.Dock = DockStyle.Top;
        header.AutoSize = true;
        header.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        header.RightToLeft = RightToLeft.Yes;

        var badges = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = Padding.Empty
        };
        PrepareBadge(_badgeOpened);
        PrepareBadge(_badgeClose);
        _badgeClose.Visible = false;

        _lblBalanceCaption.Text = "رصيد الصندوق";
        _lblBalanceCaption.Font = AppTheme.FontRegular(10.5f);
        _lblBalanceCaption.ForeColor = AppTheme.TextMuted;
        _lblBalanceCaption.AutoSize = true;
        _lblBalanceCaption.RightToLeft = RightToLeft.Yes;

        _lblBalance.Font = AppTheme.FontHeading(17f);
        _lblBalance.ForeColor = AppTheme.TextPrimary;
        _lblBalance.AutoSize = true;
        _lblBalance.RightToLeft = RightToLeft.No;
        _lblBalance.UseCompatibleTextRendering = false;

        _lblStatus.Font = AppTheme.FontRegular(10.5f);
        _lblStatus.ForeColor = AppTheme.TextMuted;
        _lblStatus.Dock = DockStyle.Top;
        _lblStatus.AutoSize = false;
        _lblStatus.TextAlign = ContentAlignment.TopRight;
        _lblStatus.RightToLeft = RightToLeft.Yes;
        _lblStatus.UseCompatibleTextRendering = false;
        _lblStatus.Padding = new Padding(0, 6, 0, 2);

        _lblForeign.Font = AppTheme.FontBold(11f);
        _lblForeign.ForeColor = AppTheme.PrimaryDark;
        _lblForeign.Dock = DockStyle.Top;
        _lblForeign.AutoSize = false;
        _lblForeign.Height = AppTheme.CaptionHeight(11f);
        _lblForeign.TextAlign = ContentAlignment.MiddleRight;
        _lblForeign.RightToLeft = RightToLeft.No;
        _lblForeign.Visible = false;

        header.Controls.Add(_lblStatus);
        header.Controls.Add(_lblForeign);
        // One line, from the right: the name, the amount, then the state of the cashbox.
        foreach (var part in new[] { _lblBalanceCaption, _lblBalance, _badgeOpened, _badgeClose })
        {
            part.Anchor = AnchorStyles.None;
            badges.Controls.Add(part);
        }
        header.Controls.Add(badges);
        header.Resize += (_, _) => FitStatusWidth();
        return header;
    }

    private Panel BuildToolbar()
    {
        var toolbar = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 4, 0, 4),
            RightToLeft = RightToLeft.No
        };

        var operations = CreateButtonBar();
        AppTheme.StylePrimaryButton(_btnReceipt, 10f);
        foreach (var btn in new[] { _btnReceipt, _btnPayment, _btnTransfer, _btnCount, _btnClose, _btnReverse, _btnOpen, _btnExport, _btnPrint })
        {
            // As wide as their text, so they take one line and the dates fit on the next.
            if (btn != _btnReceipt)
            {
                AppTheme.StyleToolbarButton(btn);
                btn.MinimumSize = btn.Size = new Size(btn.Width, _btnReceipt.Height);
            }
            btn.Margin = new Padding(8, 4, 0, 4);
            operations.Controls.Add(btn);
        }
        AppTheme.StyleCombo(_box, 10f);
        _box.Width = 280;
        _box.Margin = new Padding(8, 6, 0, 4);
        _box.Visible = false;
        operations.Controls.Add(_box);

        // The dates follow the buttons, so they share the last line instead of taking one of their own.
        _period.BackColor = AppTheme.CanvasBg;
        _period.Dock = DockStyle.None;
        _period.WrapContents = false;
        _period.Padding = Padding.Empty;
        _period.Margin = Padding.Empty;
        operations.Controls.Add(_period);
        toolbar.Controls.Add(operations);

        // The wrapped lines decide the height; left to size itself the bar kept one line and hid the rest.
        toolbar.AutoSize = operations.AutoSize = false;
        void FitLines()
        {
            var lines = operations.Controls.Cast<Control>().Where(c => c.Visible).Select(c => c.Bottom + c.Margin.Bottom).DefaultIfEmpty(0).Max();
            operations.Height = lines + operations.Padding.Bottom;
            toolbar.Height = operations.Height + toolbar.Padding.Vertical;
        }
        operations.Layout += (_, _) => FitLines();
        return toolbar;
    }

    private static FlowLayoutPanel CreateButtonBar() => new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        FlowDirection = FlowDirection.RightToLeft,
        WrapContents = true,
        BackColor = AppTheme.CanvasBg,
        RightToLeft = RightToLeft.No,
        Padding = new Padding(0, 2, 0, 2)
    };

    private static void PrepareBadge(Label badge)
    {
        badge.AutoSize = true;
        badge.Font = AppTheme.FontBold(9.5f);
        badge.Padding = new Padding(10, 5, 10, 5);
        badge.Margin = new Padding(8, 0, 0, 0);
        badge.TextAlign = ContentAlignment.MiddleCenter;
        badge.RightToLeft = RightToLeft.Yes;
    }

    private static void StyleBadge(Label badge, string text, bool emphasized)
    {
        badge.Text = text;
        badge.ForeColor = emphasized ? AppTheme.PrimaryDark : AppTheme.SidebarBg;
        badge.BackColor = emphasized ? AppTheme.PrimaryLight : Color.FromArgb(226, 232, 240);
    }

    private void HighlightOpenButton(bool emphasize)
    {
        var back = emphasize ? AppTheme.PrimaryLight : Color.White;
        var border = emphasize ? AppTheme.Primary : AppTheme.BorderColor;
        _btnOpen.StateCommon.Back.Color1 = back;
        _btnOpen.StateCommon.Back.Color2 = back;
        _btnOpen.StateCommon.Border.Color1 = border;
        _btnOpen.StateCommon.Border.Color2 = border;
        _btnOpen.StateCommon.Content.ShortText.Color1 = emphasize ? AppTheme.PrimaryDark : AppTheme.TextPrimary;
        _btnOpen.StateNormal.Back.Color1 = _btnOpen.StateNormal.Back.Color2 = back;
        _btnOpen.StateNormal.Border.Color1 = _btnOpen.StateNormal.Border.Color2 = border;
        _btnOpen.StateNormal.Content.ShortText.Color1 = emphasize ? AppTheme.PrimaryDark : AppTheme.TextPrimary;
    }

    private void AlignStatementColumns()
    {
        if (_grid.Columns.Count == 0)
            return;

        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            column.DefaultCellStyle.Alignment = column.Name switch
            {
                "التاريخ" or "المرجع" or "الاتجاه" or "المبلغ" or "الرصيد" or "الطريقة" => DataGridViewContentAlignment.MiddleCenter,
                _ => DataGridViewContentAlignment.MiddleRight
            };
        }

        if (_grid is KryptonDataGridView krypton)
            AppTheme.FitArabicGridColumns(krypton);
    }

    private void ShowEmptyState(bool empty)
    {
        _empty.Visible = empty;
        if (empty)
        {
            _grid.ClearSelection();
            _grid.CurrentCell = null;
            _empty.BringToFront();
        }
        else
        {
            _grid.BringToFront();
        }

        _pager.Bar.BringToFront();
    }

    private void FitStatusWidth()
    {
        var width = Math.Max(160, _header.ClientSize.Width - _header.Padding.Horizontal);
        _lblStatus.Width = width;
        var measured = TextRenderer.MeasureText(
            _lblStatus.Text,
            _lblStatus.Font,
            new Size(width, int.MaxValue),
            TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        _lblStatus.Height = Math.Max(measured.Height + _lblStatus.Padding.Vertical + 6, AppTheme.CaptionHeight(10.5f));
    }

    private void ExportStatement()
    {
        _pager.ShowAll();
        try
        {
            if (ReportExportHelper.ExportGridToCsv(_grid, "cashbox_statement", FindForm()))
                _services.LogExport("كشف الصندوق", _grid.Rows.Count);
        }
        finally { _pager.ShowPage(); }
    }

    private void PrintStatement()
    {
        var title = ForeignBox is { } box ? "كشف " + PaymentAccountUi.Label(box) : "كشف الصندوق";
        var subtitle = $"الفترة {_period.Period.Describe()} - {_services.CurrentSettings.PharmacyName}";
        ReportExportHelper.PrintLog(this, _grid, _pager, title, subtitle, _services.PrintContext);
    }

    private void OpenWizard()
    {
        using var dlg = new CashboxOpeningWizard(_services);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }

    private void OpenVoucher(string type)
    {
        using var dlg = new CashVoucherForm(_services, type, ForeignBox?.Id);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK && dlg.PostedVoucher is not null)
            ReceiptPrinter.PreviewCashVoucher(CashVoucherReceiptDocument.From(dlg.PostedVoucher), _services.CurrentSettings, FindForm());
        if (dlg.PostedVoucher is not null && _period.Period.To.Date < DateTime.Today)
            _period.Reset();
        RefreshData();
        // Leave the new voucher in view: the statement moves to the box it was recorded on.
        if (dlg.PostedVoucher is { PaymentMethod: PaymentMethods.Cash } posted)
            SelectBox(posted.FinancialAccountId);
    }

    private void OpenTransfer()
    {
        if (!FinancialTransferService.CanTransfer(_services.CurrentUser))
        {
            AppTheme.ShowRtlMessage(this, "التحويل بين الحسابات المالية متاح للمدير من المحاسبة.", "الصندوق", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        FinancialTransfersPanel.ShowTransferDialog(FindForm(), _services, FinancialAccountPaymentRules.SharedCashboxAccountId);
        RefreshData();
    }

    private void OpenCount(bool dayClose)
    {
        using var dlg = new CashCountForm(_services, dayClose);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }

    private void ReverseSelected()
    {
        using var dlg = new CashVoucherReverseForm(_services);
        AppTheme.PolishText(dlg);
        if (!dlg.HasReversibleVoucher)
        {
            AppTheme.ShowRtlMessage(this, "لا توجد سندات لعكسها.", "الصندوق", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        dlg.ShowDialog(FindForm());
        RefreshData();
    }

    private static string SalePaymentName(string? method) => method switch
    {
        PaymentMethods.Cash => "نقدي",
        PaymentMethods.Card => "بطاقة",
        PaymentMethods.BankTransfer => "تحويل بنكي",
        PaymentMethods.Other => "أخرى",
        _ => method ?? ""
    };
}
