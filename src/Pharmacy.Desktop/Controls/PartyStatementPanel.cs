using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Reports;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class PartyStatementPanel : UserControl
{
    private readonly AppServices _services;
    private readonly bool _supplier;
    private readonly string _partyId;
    private readonly WesternDateField _dtFrom;
    private readonly WesternDateField _dtTo;
    private readonly KryptonDataGridView _grid;
    private readonly Label _lblSummary;
    private readonly CapturedGridPager _pager;
    private readonly KryptonComboBox _cmbCurrency = new() { Width = 130, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly IReadOnlyList<string> _currencies;
    private PartyStatement _statement = new();

    public PartyStatement Statement => _statement;
    public int LineCount => _statement.Lines.Count;
    public string SummaryText => PopupStyle.Plain(_lblSummary.Text);

    public PartyStatementPanel(AppServices services, bool supplier, string partyId)
    {
        _services = services;
        _supplier = supplier;
        _partyId = partyId;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(8);

        var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _dtFrom = PopupStyle.DateField(monthStart);
        _dtTo = PopupStyle.DateField(DateTime.Today);

        // Debts in different currencies never share one running balance.
        _currencies = supplier ? services.PartyStatements.GetSupplierForeignCurrencies(partyId) : [];
        AppTheme.StyleCombo(_cmbCurrency);
        _cmbCurrency.Items.Add(services.CurrentSettings.CurrencySymbol);
        foreach (var currency in _currencies)
            _cmbCurrency.Items.Add(currency);
        _cmbCurrency.SelectedIndex = 0;
        Control[] currencyFilter = _currencies.Count == 0 ? [] : [PopupStyle.Caption("العملة"), _cmbCurrency];

        var toolbar = PopupStyle.FilterBar(
            start: [PopupStyle.Caption("من"), _dtFrom, PopupStyle.Caption("إلى"), _dtTo, .. currencyFilter, PopupStyle.Button("عرض الكشف", Reload, primary: true)],
            end: [PopupStyle.Button("طباعة الكشف", Print), PopupStyle.Button("\u202Bتصدير CSV\u202C", Export)]);

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            Padding = new Padding(8, 4, 8, 6),
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };
        PopupStyle.AutoHeight(_lblSummary);

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.Columns.Add("Date", "التاريخ");
        _grid.Columns.Add("Kind", "النوع");
        _grid.Columns.Add("Ref", "المرجع");
        _grid.Columns.Add("Desc", "البيان");
        _grid.Columns.Add("Debit", "مدين");
        _grid.Columns.Add("Credit", "دائن");
        _grid.Columns.Add("Refund", "الرد");
        _grid.Columns.Add("Balance", "الرصيد الجاري");
        foreach (DataGridViewColumn col in _grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }

        var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        host.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(host, _grid, hideWhenSinglePage: true);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: true);

        Controls.Add(host);
        Controls.Add(_lblSummary);
        Controls.Add(toolbar);
        GridPageScrollHost.Wrap(host, null, _grid);
        _cmbCurrency.SelectedIndexChanged += (_, _) => Reload();
        Reload();
    }

    public void Reload()
    {
        var from = _dtFrom.Value.Date;
        var to = _dtTo.Value.Date;
        _statement = _supplier
            ? _services.PartyStatements.GetSupplierStatement(_partyId, from, to, Currency)
            : _services.PartyStatements.GetCustomerStatement(_partyId, from, to);

        var cur = Currency ?? _services.CurrentSettings.CurrencySymbol;
        _lblSummary.Text = PopupStyle.Rtl(
            $"رصيد أول المدة: {Money.Format(_statement.OpeningBalanceMinor, cur)}" +
            $"  ·  مدين الفترة: {Money.Format(_statement.PeriodDebitMinor, cur)}" +
            $"  ·  دائن الفترة: {Money.Format(_statement.PeriodCreditMinor, cur)}" +
            $"  ·  الرد: {Money.Format(_statement.PeriodRefundMinor, cur)}" +
            $"  ·  رصيد آخر المدة: {Money.Format(_statement.ClosingBalanceMinor, cur)}" +
            (_statement.SupplierCreditMinor > 0 ? $"\nلك عند المورد: {Money.Format(_statement.SupplierCreditMinor, cur)}" : ""));

        _grid.Rows.Clear();
        foreach (var line in _statement.Lines)
        {
            var dateText = line.Kind == PartyStatementKinds.Opening
                ? from.ToString("yyyy/MM/dd")
                : UtcClock.FormatLocalDateTime(line.OccurredAtUtc);
            _grid.Rows.Add(
                dateText,
                line.KindLabel,
                line.Reference,
                line.Description,
                line.DebitMinor == 0 ? "—" : Money.Format(line.DebitMinor, cur),
                line.CreditMinor == 0 ? "—" : Money.Format(line.CreditMinor, cur),
                line.RefundMinor == 0 ? "—" : Money.Format(line.RefundMinor, cur),
                Money.Format(line.RunningBalanceMinor, cur));
        }

        PopupStyle.FitColumns(_grid, "Kind", "Desc");
        _pager.Capture(resetPage: true);
    }

    private string? Currency => _cmbCurrency.SelectedIndex > 0 ? _currencies[_cmbCurrency.SelectedIndex - 1] : null;

    public void SelectCurrencyForTests(string currency) => _cmbCurrency.SelectedIndex = _currencies.ToList().IndexOf(currency) + 1;

    public void SetPeriodForTests(DateTime from, DateTime to)
    {
        _dtFrom.Value = from.Date;
        _dtTo.Value = to.Date;
        Reload();
    }

    private void Export()
    {
        _pager.ShowAll();
        try
        {
            if (ReportExportHelper.ExportGridToCsv(
                _grid,
                _supplier ? "supplier_statement" : "customer_statement",
                FindForm()))
                _services.LogExport(
                    $"{(_supplier ? "كشف حساب المورد" : "كشف حساب العميل")} {HumanIdRules.FormatNameWithCode(_statement.PartyName, _statement.PartyCode)}",
                    _grid.Rows.Count);
        }
        finally
        {
            _pager.ShowPage();
        }
    }

    /// <summary>The period totals and closing balance of the statement itself.</summary>
    private string[] PrintTotals()
    {
        var cur = Currency ?? _services.CurrentSettings.CurrencySymbol;
        return ["الإجمالي", "", "", "", Money.FormatPlain(_statement.PeriodDebitMinor, cur), Money.FormatPlain(_statement.PeriodCreditMinor, cur),
            Money.FormatPlain(_statement.PeriodRefundMinor, cur), Money.FormatPlain(_statement.ClosingBalanceMinor, cur)];
    }

    private void Print()
    {
        var title = _supplier ? "كشف حساب المورد" : "كشف حساب العميل";
        var subtitle =
            $"{HumanIdRules.FormatNameWithCode(_statement.PartyName, _statement.PartyCode)} · من {_dtFrom.Value:yyyy/MM/dd} إلى {_dtTo.Value:yyyy/MM/dd} - {_services.CurrentSettings.PharmacyName}";
        _pager.ShowAll();
        try { ReportExportHelper.PrintGridPreview(_grid, title, subtitle, SummaryText, _services.PrintContext, FindForm(), PrintTotals()); }
        finally { _pager.ShowPage(); }
    }
}
