using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class AccountingControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonComboBox _cmb = new();
    private readonly KryptonDataGridView _grid = new();
    private readonly Label _summary = new();
    private readonly FinancialAccountsPanel _financialAccounts;
    private readonly FinancialTransfersPanel _transfers;
    private CapturedGridPager _pager = null!;

    public AccountingControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        Padding = new Padding(12);
        RightToLeft = RightToLeft.No;

        var reportsPage = new Panel { BackColor = AppTheme.CanvasBg };

        var filter = AppTheme.CreateCardPanel(new Padding(12));
        filter.Dock = DockStyle.Top;
        filter.Height = 72;
        AppTheme.StyleCombo(_cmb);
        _cmb.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmb.Items.AddRange([
            "قائمة الدخل", "ميزان المراجعة", "كشف الصندوق", "المصروفات", "فحص السلامة",
            "دفتر الأستاذ", "ملخص الصندوق اليومي", "القنوات غير النقدية", "مسؤولية الموظفين", "فحص الأرصدة التشغيلي"
        ]);
        _cmb.SelectedIndex = 0;
        _cmb.SelectedIndexChanged += (_, _) => RefreshReport();
        _cmb.Dock = DockStyle.Right;
        _cmb.Width = 240;
        _summary.Dock = DockStyle.Fill;
        _summary.TextAlign = ContentAlignment.MiddleRight;
        _summary.Font = AppTheme.FontRegular(10.5f);
        filter.Controls.Add(_summary);
        filter.Controls.Add(_cmb);

        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        var card = AppTheme.CreateCardPanel(new Padding(8));
        card.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(card, _grid);

        reportsPage.Controls.Add(card);
        reportsPage.Controls.Add(filter);
        GridPageScrollHost.Wrap(reportsPage, null, _grid);

        _financialAccounts = new FinancialAccountsPanel(services);
        _transfers = new FinancialTransfersPanel(services);
        _financialAccounts.TransferPosted += (_, _) => _transfers.RefreshData();
        _transfers.TransfersChanged += (_, _) => _financialAccounts.RefreshData();

        var tabs = new PharmacyTabHost();
        tabs.AddPage("التقارير المحاسبية", reportsPage);
        tabs.AddPage("الحسابات المالية", _financialAccounts);
        tabs.AddPage("التحويلات", _transfers);
        tabs.AlignTabsForArabic();
        Controls.Add(tabs);
    }

    public void RefreshData()
    {
        if (_services.CurrentUser is not null)
            Pharmacy.Core.Security.OperationAuthorization.Require(_services.CurrentUser, Pharmacy.Core.Security.PharmacyOperation.AccountingReports);
        RefreshReport();
        _financialAccounts.RefreshData();
        _transfers.RefreshData();
    }

    private void RefreshReport()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var from = DateTime.Today.AddDays(-30);
        var to = DateTime.Today;
        switch (_cmb.SelectedIndex)
        {
            case 1:
                var trial = _services.Cashbox.GetTrialBalance();
                _grid.DataSource = trial.Select(r => new
                {
                    الرمز = r.AccountCode,
                    الحساب = r.AccountNameAr,
                    مدين = Money.Format(r.DebitMinor, cur),
                    دائن = Money.Format(r.CreditMinor, cur),
                    الرصيد = Money.Format(r.BalanceMinor, cur)
                }).ToList();
                _summary.Text = "\u200Fميزان المراجعة من دفتر اليومية";
                break;
            case 2:
                var statement = _services.Cashbox.GetStatement(from, to);
                _grid.DataSource = statement.Rows.Select(r => new
                {
                    التاريخ = UtcClock.FormatLocalDateTime(r.EntryDateUtc),
                    المرجع = string.IsNullOrWhiteSpace(r.ReferenceNumber) ? "—" : r.ReferenceNumber,
                    الاتجاه = r.Direction,
                    المبلغ = Money.Format(r.AmountMinor, cur),
                    السبب = r.Reason,
                    الموظف = r.ResponsibleName
                }).ToList();
                _summary.Text = "\u200Fافتتاحي " + Money.Format(statement.OpeningMinor, cur) + " · ختامي " + Money.Format(statement.ClosingMinor, cur);
                break;
            case 3:
                var income = _services.Cashbox.GetIncomeStatement(from, to);
                _grid.DataSource = income.ExpenseRows.Select(r => new
                {
                    الرمز = r.AccountCode,
                    الحساب = r.AccountNameAr,
                    المبلغ = Money.Format(r.BalanceMinor, cur)
                }).ToList();
                _summary.Text = "\u200Fالمصروفات: " + Money.Format(income.ExpensesMinor, cur);
                break;
            case 4:
                var integrity = _services.Cashbox.CheckIntegrity();
                _grid.DataSource = integrity.Findings.Select(f => new { الرمز = f.Code, البيان = f.Message, خطأ = f.IsError ? "نعم" : "لا" }).ToList();
                _summary.Text = integrity.Ok ? "\u200Fالفحص سليم" : "\u200Fتوجد ملاحظات";
                break;
            case 5:
                var ledger = _services.Cashbox.GetAccountLedger(AccountCodes.Cash, from, to);
                _grid.DataSource = ledger.Select(r => new
                {
                    التاريخ = UtcClock.FormatLocalDateTime(r.EntryDateUtc),
                    القيد = r.EntryNumber,
                    البيان = r.Description,
                    مدين = Money.Format(r.DebitMinor, cur),
                    دائن = Money.Format(r.CreditMinor, cur),
                    الرصيد = Money.Format(r.RunningBalanceMinor, cur),
                    الموظف = r.ResponsibleName
                }).ToList();
                _summary.Text = "\u200Fدفتر أستاذ الصندوق من اليومية";
                break;
            case 6:
                var z = _services.Cashbox.GetDailyCashSummary(DateTime.Today);
                _grid.DataSource = z.InBySource.Select(r => new { الاتجاه = "وارد", المصدر = r.AccountNameAr, المبلغ = Money.Format(r.BalanceMinor, cur) })
                    .Concat(z.OutBySource.Select(r => new { الاتجاه = "صادر", المصدر = r.AccountNameAr, المبلغ = Money.Format(r.BalanceMinor, cur) }))
                    .ToList();
                _summary.Text = "\u200Fافتتاحي " + Money.Format(z.OpeningMinor, cur)
                    + " · متوقع " + Money.Format(z.ExpectedMinor, cur)
                    + (z.CountedMinor is null ? "" : " · معدود " + Money.Format(z.CountedMinor.Value, cur));
                break;
            case 7:
                var channels = _services.Cashbox.GetNonCashSummary(from, to);
                _grid.DataSource = channels.Select(r => new
                {
                    رمز_الحساب = string.IsNullOrWhiteSpace(r.FinancialAccountCode) ? "—" : r.FinancialAccountCode,
                    الحساب = r.AccountNameAr,
                    وارد = Money.Format(r.InMinor, cur),
                    صادر = Money.Format(r.OutMinor, cur),
                    الصافي = Money.Format(r.NetMinor, cur)
                }).ToList();
                _summary.Text = "\u200Fحسابات غير الصندوق: بطاقة وبنك ومحافظ وأخرى";
                break;
            case 8:
                var staff = _services.Cashbox.GetEmployeeCashAccountability(from, to);
                _grid.DataSource = staff.Select(r => new
                {
                    الرمز = string.IsNullOrWhiteSpace(r.EmployeeCode) ? "—" : r.EmployeeCode,
                    الموظف = r.FullName,
                    وارد = Money.Format(r.CashInMinor, cur),
                    صادر = Money.Format(r.CashOutMinor, cur),
                    الحركات = r.MovementCount,
                    فرق_العد = Money.Format(r.CountDifferenceMinor, cur)
                }).ToList();
                _summary.Text = "\u200Fحركات الصندوق حسب الموظف المسؤول";
                break;
            case 9:
                var health = _services.Cashbox.GetFinancialHealth();
                _grid.DataSource = health.Select(f => new { الرمز = f.Code, البيان = f.Message }).ToList();
                _summary.Text = "\u200Fفحص تشغيلي للقراءة فقط دون تصحيح تلقائي";
                break;
            default:
                var pl = _services.Cashbox.GetIncomeStatement(from, to);
                _grid.DataSource = new[]
                {
                    new { البند = "المبيعات", المبلغ = Money.Format(pl.SalesMinor, cur) },
                    new { البند = "الخصم المسموح", المبلغ = Money.Format(pl.SalesDiscountMinor, cur) },
                    new { البند = "المردودات", المبلغ = Money.Format(pl.SalesReturnsMinor, cur) },
                    new { البند = "صافي المبيعات", المبلغ = Money.Format(pl.NetSalesMinor, cur) },
                    new { البند = "تكلفة البضاعة", المبلغ = Money.Format(pl.CogsMinor, cur) },
                    new { البند = "مجمل الربح", المبلغ = Money.Format(pl.GrossProfitMinor, cur) },
                    new { البند = "إيراد الخدمات", المبلغ = Money.Format(pl.ServiceIncomeMinor, cur) },
                    new { البند = "صافي الربح", المبلغ = Money.Format(pl.NetProfitMinor, cur) }
                }.ToList();
                _summary.Text = "\u200Fقائمة الدخل من دفتر اليومية بعد تاريخ القطع";
                break;
        }

        _pager.Capture(resetPage: true);
    }
}
