using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Services;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Financial accounts with ledger-based balances, per-account history, and admin management.</summary>
public sealed class FinancialAccountsPanel : UserControl
{
    private static readonly Color InactiveText = Color.FromArgb(148, 163, 184);

    private readonly AppServices _services;
    private readonly KryptonDataGridView _accountsGrid = new();
    private readonly KryptonDataGridView _historyGrid = new();
    private readonly Label _accountsSummary = new();
    private readonly Label _historyTitle = new();
    private readonly KryptonButton _btnNew = new() { Text = "حساب جديد" };
    private readonly KryptonButton _btnEdit = new() { Text = "تعديل" };
    private const string StopText = "إيقاف";
    private const string ActivateText = "تفعيل";
    /// <summary>Stops an active account, or puts a stopped one back into use.</summary>
    private readonly KryptonButton _btnToggle = new() { Text = StopText };
    private readonly KryptonButton _btnTransfer = new() { Text = "تحويل بين الحسابات" };
    private readonly KryptonButton _btnRates = new() { Text = "أسعار الصرف" };
    private readonly KryptonButton _btnPrintHistory = new KryptonButton { Text = "طباعة الكشف" }.AsPrint();
    private readonly KryptonCheckBox _chkInactive = new() { Text = "إظهار الموقوفة" };
    private readonly ToolTip _tips = new();
    private List<FinancialAccount> _accounts = [];
    private ReportPeriod? _period;
    private bool _loading;
    private CapturedGridPager _accountsPager = null!;
    private CapturedGridPager _historyPager = null!;

    /// <summary>Raised after a transfer is posted from this panel.</summary>
    public event EventHandler? TransferPosted;

    public FinancialAccountsPanel(AppServices services)
    {
        _services = services;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;

        ConfigureGrid(_accountsGrid);
        _accountsGrid.SelectionChanged += (_, _) =>
        {
            UpdateButtons();
            LoadHistory();
        };
        // The selection is reported before the current row moves, and the stop button must follow the row.
        _accountsGrid.CurrentCellChanged += (_, _) => UpdateButtons();
        _accountsGrid.CellFormatting += FormatInactiveRow;
        ConfigureGrid(_historyGrid);

        foreach (var btn in new[] { _btnNew, _btnEdit, _btnToggle, _btnTransfer, _btnRates, _btnPrintHistory })
            AppTheme.StyleToolbarButton(btn);
        AppTheme.StyleToolbarButton(_btnNew, emphasize: true);
        AppTheme.StyleCheck(_chkInactive, 10f);
        _chkInactive.AutoSize = true;
        _chkInactive.Margin = new Padding(12, 6, 5, 0);
        _btnNew.Click += (_, _) => CreateAccount();
        _btnEdit.Click += (_, _) => EditAccount();
        _btnToggle.Click += (_, _) =>
        {
            if (SelectedAccount() is { IsActive: false })
                ActivateAccount();
            else
                DeactivateAccount();
        };
        _btnTransfer.Click += (_, _) => TransferFromSelected();
        _btnRates.Click += (_, _) =>
        {
            using var form = new SaleRatesForm(_services);
            form.ShowDialog(FindForm());
        };
        _btnPrintHistory.Click += (_, _) => PrintHistory();
        _chkInactive.CheckedChanged += (_, _) => RefreshData();

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = _btnNew.Height + 10,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            Padding = new Padding(0, 2, 0, 4),
            RightToLeft = RightToLeft.No
        };
        toolbar.Controls.AddRange([_btnNew, _btnEdit, _btnToggle, _btnTransfer, _btnRates, _chkInactive]);

        var accountsCard = BuildSection(_accountsSummary, _accountsGrid, toolbar);
        var historyBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = _btnPrintHistory.Height + 10,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            Padding = new Padding(0, 2, 0, 4),
            RightToLeft = RightToLeft.No
        };
        historyBar.Controls.Add(_btnPrintHistory);
        var historyCard = BuildSection(_historyTitle, _historyGrid, historyBar);
        _accountsPager = CapturedGridPager.Attach(accountsCard, _accountsGrid);
        _historyPager = CapturedGridPager.Attach(historyCard, _historyGrid);
        _accountsPager.PageChanged += (_, _) =>
        {
            UpdateButtons();
            LoadHistory();
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.CanvasBg,
            RightToLeft = RightToLeft.No
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        accountsCard.Margin = new Padding(0, 0, 0, 6);
        historyCard.Margin = new Padding(0, 6, 0, 0);
        layout.Controls.Add(accountsCard, 0, 0);
        layout.Controls.Add(historyCard, 0, 1);
        Controls.Add(layout);
        GridPageScrollHost.Wrap(this, null, _accountsGrid, _historyGrid);
    }

    /// <summary>Uses the accounting screen period instead of a second date bar. Without one the whole history is listed.</summary>
    public void SetPeriod(ReportPeriod period)
    {
        _period = period;
        LoadHistory();
    }

    public void RefreshData()
    {
        var user = _services.CurrentUser;
        if (user is null)
            return;

        var selectedId = SelectedAccount()?.Id;
        var cur = _services.CurrentSettings.CurrencySymbol;
        _accounts = _services.FinancialAccounts.List(user, includeInactive: _chkInactive.Checked);

        _loading = true;
        try
        {
            _accountsGrid.DataSource = _accounts.Select(a => new
            {
                رمز_الحساب = string.IsNullOrWhiteSpace(a.Code) ? "—" : a.Code,
                الحساب = a.NameAr,
                النوع = FinancialAccountKinds.DisplayName(a.Kind),
                رمز_الدفتر = FinancialAccountRules.DisplayCode(a.AccountCode),
                الرصيد_الحالي = Money.Format(a.NativeBalanceMinor, a.CurrencyCode ?? cur),
                القيمة_الدفترية = Money.Format(a.BalanceMinor, cur),
                الحالة = a.IsActive ? "نشط" : "موقوف",
                الافتراضي_لطريقة = a.DefaultPaymentMethod is null ? "—" : SalePaymentRules.DescribePaymentMethod(a.DefaultPaymentMethod)
            }).ToList();

            if (_accountsGrid.Columns["القيمة_الدفترية"] is { } book)
                book.Visible = _accounts.Any(a => a.IsForeign);
            _accountsPager.Capture();
            var index = selectedId is null ? 0 : Math.Max(0, _accounts.FindIndex(a => a.Id == selectedId));
            if (index >= 0 && _accounts.Count > 0)
            {
                _accountsPager.GoToIndex(index);
                var visible = index - _accountsPager.Offset;
                if (visible >= 0 && visible < _accountsGrid.Rows.Count)
                {
                    _accountsGrid.ClearSelection();
                    _accountsGrid.Rows[visible].Selected = true;
                    _accountsGrid.CurrentCell = _accountsGrid.Rows[visible].Cells[0];
                }
            }
        }
        finally
        {
            _loading = false;
        }

        _accountsSummary.Text = "\u200Fالأرصدة محسوبة من دفتر اليومية · " + _accounts.Count + " حسابات · اختر حساباً لعرض حركاته";
        UpdateButtons();
        LoadHistory();
    }

    private void UpdateButtons()
    {
        var canManage = FinancialAccountService.CanManage(_services.CurrentUser);
        var selected = SelectedAccount();
        _btnNew.Enabled = _btnRates.Enabled = canManage;
        _btnEdit.Enabled = canManage && selected is not null;
        _btnToggle.Text = selected is { IsActive: false } ? ActivateText : StopText;
        _btnToggle.Enabled = canManage && (selected is { IsActive: false } or { IsSystem: false });
        _btnTransfer.Enabled = FinancialTransferService.CanTransfer(_services.CurrentUser);
        _tips.SetToolTip(_btnToggle, selected switch
        {
            null => string.Empty,
            { IsActive: false } => "يعيد الحساب الموقوف إلى الاستخدام.",
            { IsSystem: true } => "حسابات النظام الأساسية لا يمكن إيقافها.",
            _ => "يُشترط أن يكون الرصيد صفراً وألا يكون الحساب افتراضياً أو مرتبطاً بصندوق."
        });
    }

    private void CreateAccount()
    {
        var user = _services.CurrentUser;
        if (user is null)
            return;
        using var form = FinancialAccountEditorForm.ForCreate(
            _accounts.Count == 0 ? _services.FinancialAccounts.List(user) : _accounts,
            _services.CurrentSettings.CurrencySymbol,
            user.Id,
            _services.FinancialAccounts.Create,
            ExchangeUi.Foreign(_services.CurrentSettings),
            _services.FinancialAccounts.LastRate);
        if (form.ShowDialog(FindForm()) == DialogResult.OK)
            RefreshAndSelect(form.Result?.Id);
    }

    private void EditAccount()
    {
        var user = _services.CurrentUser;
        var account = SelectedAccount();
        if (user is null || account is null)
            return;
        using var form = FinancialAccountEditorForm.ForEdit(
            account,
            _accounts,
            _services.CurrentSettings.CurrencySymbol,
            user.Id,
            _services.FinancialAccounts.Update);
        if (form.ShowDialog(FindForm()) == DialogResult.OK)
            RefreshAndSelect(account.Id);
    }

    private void DeactivateAccount()
    {
        var user = _services.CurrentUser;
        var account = SelectedAccount();
        if (user is null || account is null)
            return;

        var cur = _services.CurrentSettings.CurrencySymbol;
        var reason = FinancialAccountRules.DeactivationBlockReason(account, cur);
        if (reason is not null)
        {
            AppTheme.ShowRtlMessage(FindForm(), reason, "لا يمكن إيقاف الحساب", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var answer = AppTheme.ShowRtlMessage(FindForm(),
            $"إيقاف الحساب «{account.NameAr}»؟{Environment.NewLine}لن يُحذف أي قيد، وسيبقى الحساب ظاهراً في ميزان المراجعة وكشف الحساب.",
            "تأكيد الإيقاف", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
            return;

        try
        {
            _services.FinancialAccounts.Deactivate(new FinancialAccountDeactivateRequest
            {
                Id = account.Id,
                ExpectedRowVersion = account.RowVersion,
                ActingUserId = user.Id
            });
            _chkInactive.Checked = true;
        }
        catch (InvalidOperationException ex)
        {
            AppTheme.ShowRtlMessage(FindForm(), ex.Message, "لا يمكن إيقاف الحساب", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        RefreshAndSelect(account.Id);
    }

    private void ActivateAccount()
    {
        if (_services.CurrentUser is not { } user || SelectedAccount() is not { } account)
            return;
        try
        {
            _services.FinancialAccounts.Activate(new FinancialAccountActivateRequest
            {
                Id = account.Id,
                ExpectedRowVersion = account.RowVersion,
                ActingUserId = user.Id
            });
        }
        catch (InvalidOperationException ex)
        {
            AppTheme.ShowRtlMessage(FindForm(), ex.Message, "لا يمكن تفعيل الحساب", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        RefreshAndSelect(account.Id);
    }

    public KryptonButton ToggleButtonForTests => _btnToggle;

    private void TransferFromSelected()
    {
        var source = SelectedAccount();
        if (FinancialTransfersPanel.ShowTransferDialog(FindForm(), _services, source is { IsActive: true } ? source.Id : null) is null)
            return;
        RefreshAndSelect(source?.Id);
        TransferPosted?.Invoke(this, EventArgs.Empty);
    }

    public bool ShowAccount(string accountId)
    {
        if (_accounts.All(a => a.Id != accountId))
            _chkInactive.Checked = true;
        RefreshAndSelect(accountId);
        var shown = AttentionFlash.Row(_accountsGrid, _accountsPager, _accounts.FindIndex(a => a.Id == accountId));
        UpdateButtons();
        LoadHistory();
        return shown;
    }

    public string? SelectedAccountIdForTests => SelectedAccount()?.Id;

    private void RefreshAndSelect(string? id)
    {
        RefreshData();
        var index = id is null ? -1 : _accounts.FindIndex(a => a.Id == id);
        if (index >= 0)
        {
            _accountsPager.GoToIndex(index);
            var visible = index - _accountsPager.Offset;
            if (visible >= 0 && visible < _accountsGrid.Rows.Count)
                _accountsGrid.CurrentCell = _accountsGrid.Rows[visible].Cells[0];
        }
        // The grid can report the change before its current row is set.
        UpdateButtons();
        LoadHistory();
    }

    private void FormatInactiveRow(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        var absolute = _accountsPager.AbsoluteIndex(e.RowIndex);
        if (e.RowIndex < 0 || absolute >= _accounts.Count || _accounts[absolute].IsActive || e.CellStyle is null)
            return;
        e.CellStyle.ForeColor = InactiveText;
        // The selected row has a light background too.
        e.CellStyle.SelectionForeColor = AppTheme.TextMuted;
    }

    private void LoadHistory()
    {
        if (_loading)
            return;
        var user = _services.CurrentUser;
        var account = SelectedAccount();
        if (user is null || account is null)
        {
            _historyGrid.DataSource = null;
            _historyGrid.Rows.Clear();
            _historyPager.Capture(resetPage: true);
            _historyTitle.Text = "\u200Fكشف الحساب";
            _btnPrintHistory.Enabled = false;
            return;
        }

        var cur = _services.CurrentSettings.CurrencySymbol;
        var lines = _period is null
            ? _services.FinancialAccounts.GetHistory(user, account.Id)
            : _services.FinancialAccounts.GetHistory(user, account.Id, _period);
        string Side(LedgerLineRow row, long baseMinor) => account.IsForeign
            ? Money.Format(baseMinor > 0 ? Math.Abs(row.ForeignMinor) : 0, account.CurrencyCode)
            : Money.Format(baseMinor, cur);
        _historyGrid.DataSource = lines.Select(r => new
        {
            التاريخ = UtcClock.FormatLocalDateTime(r.EntryDateUtc),
            القيد = r.EntryNumber,
            البيان = r.Description,
            مدين = Side(r, r.DebitMinor),
            دائن = Side(r, r.CreditMinor),
            الرصيد = account.IsForeign ? Money.Format(r.ForeignRunningMinor, account.CurrencyCode) : Money.Format(r.RunningBalanceMinor, cur),
            القيمة_الدفترية = Money.Format(r.RunningBalanceMinor, cur),
            الموظف = r.ResponsibleName
        }).ToList();
        // Only a foreign account has a book value that differs from its balance.
        if (_historyGrid.Columns["القيمة_الدفترية"] is { } book)
            book.Visible = account.IsForeign;
        _historyPager.Capture(resetPage: true);
        _btnPrintHistory.Enabled = lines.Count > 0;
        var shortCode = string.IsNullOrWhiteSpace(account.Code) ? "" : $"{account.Code} · ";
        _historyTitle.Text = "\u200Fكشف حساب: " + account.NameAr + " (" + shortCode + FinancialAccountRules.DisplayCode(account.AccountCode) + ")"
            + (account.IsActive ? "" : " · موقوف") + " · " + lines.Count + " حركة" + (_period is null ? "" : " · " + _period.Describe());
    }

    private void PrintHistory()
    {
        if (SelectedAccount() is not { } account)
            return;
        var period = _period is null ? "كل الحركات" : "الفترة " + _period.Describe();
        ReportExportHelper.PrintLog(this, _historyGrid, _historyPager, "كشف حساب: " + account.NameAr,
            $"{period} - {_services.CurrentSettings.PharmacyName}", _services.PrintContext);
    }

    private FinancialAccount? SelectedAccount()
    {
        var row = _accountsGrid.CurrentRow?.Index ?? -1;
        var absolute = row < 0 ? -1 : _accountsPager.AbsoluteIndex(row);
        return absolute >= 0 && absolute < _accounts.Count ? _accounts[absolute] : null;
    }

    private static void ConfigureGrid(KryptonDataGridView grid)
    {
        AppTheme.StyleDataGrid(grid);
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        GridCopyHelper.Attach(grid, openOnDoubleClick: true);
    }

    private static Control BuildSection(Label title, Control body, Control? toolbar)
    {
        var card = AppTheme.CreateCardPanel(new Padding(8));
        card.Dock = DockStyle.Fill;
        title.Dock = DockStyle.Top;
        title.Height = 32;
        title.TextAlign = ContentAlignment.MiddleRight;
        title.Font = AppTheme.FontBold(10.5f);
        title.ForeColor = AppTheme.TextPrimary;
        card.Controls.Add(body);
        if (toolbar is not null)
            card.Controls.Add(toolbar);
        card.Controls.Add(title);
        return card;
    }
}
