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
    private readonly KryptonDateTimePicker _dtFrom;
    private readonly KryptonDateTimePicker _dtTo;
    private readonly KryptonDataGridView _grid;
    private readonly Label _lblSummary;
    private readonly CapturedGridPager _pager;
    private PartyStatement _statement = new();

    public PartyStatement Statement => _statement;
    public int LineCount => _statement.Lines.Count;
    public string SummaryText => _lblSummary.Text.TrimStart('\u200F');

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
        _dtFrom = CreateDatePicker(monthStart);
        _dtTo = CreateDatePicker(DateTime.Today);

        var btnShow = new KryptonButton { Text = "عرض الكشف" };
        AppTheme.StylePrimaryButton(btnShow, 10f);
        btnShow.Size = new Size(120, 36);
        btnShow.Click += (_, _) => Reload();

        var btnExport = new KryptonButton { Text = "تصدير CSV" };
        AppTheme.StyleSecondaryButton(btnExport, 10f);
        btnExport.Size = new Size(120, 36);
        btnExport.Click += (_, _) => Export();

        var btnPrint = new KryptonButton { Text = "طباعة الكشف" };
        AppTheme.StyleSecondaryButton(btnPrint, 10f);
        btnPrint.Size = new Size(130, 36);
        btnPrint.Click += (_, _) => Print();

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        toolbar.Controls.Add(btnPrint);
        toolbar.Controls.Add(btnExport);
        toolbar.Controls.Add(btnShow);
        toolbar.Controls.Add(_dtTo);
        toolbar.Controls.Add(MakeCaption("إلى"));
        toolbar.Controls.Add(_dtFrom);
        toolbar.Controls.Add(MakeCaption("من"));

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 48,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White
        };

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
        _pager = CapturedGridPager.Attach(host, _grid);

        Controls.Add(host);
        Controls.Add(_lblSummary);
        Controls.Add(toolbar);
        Reload();
    }

    public void Reload()
    {
        var from = _dtFrom.Value.Date;
        var to = _dtTo.Value.Date;
        _statement = _supplier
            ? _services.PartyStatements.GetSupplierStatement(_partyId, from, to)
            : _services.PartyStatements.GetCustomerStatement(_partyId, from, to);

        var cur = _services.CurrentSettings.CurrencySymbol;
        _lblSummary.Text =
            $"\u200Fرصيد أول المدة: {Money.Format(_statement.OpeningBalanceMinor, cur)}" +
            $"  ·  مدين الفترة: {Money.Format(_statement.PeriodDebitMinor, cur)}" +
            $"  ·  دائن الفترة: {Money.Format(_statement.PeriodCreditMinor, cur)}" +
            $"  ·  الرد: {Money.Format(_statement.PeriodRefundMinor, cur)}" +
            $"  ·  رصيد آخر المدة: {Money.Format(_statement.ClosingBalanceMinor, cur)}";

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

        _pager.Capture(resetPage: true);
    }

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
            ReportExportHelper.ExportGridToCsv(
                _grid,
                _supplier ? "supplier_statement" : "customer_statement",
                FindForm());
        }
        finally
        {
            _pager.ShowPage();
        }
    }

    private void Print()
    {
        var title = _supplier ? "كشف حساب المورد" : "كشف حساب العميل";
        var subtitle =
            $"{HumanIdRules.FormatNameWithCode(_statement.PartyName, _statement.PartyCode)} · من {_dtFrom.Value:yyyy/MM/dd} إلى {_dtTo.Value:yyyy/MM/dd} - {_services.CurrentSettings.PharmacyName}";
        _pager.ShowAll();
        try { ReportExportHelper.PrintGridPreview(_grid, title, subtitle, SummaryText, FindForm()); }
        finally { _pager.ShowPage(); }
    }

    private static Label MakeCaption(string text) => new()
    {
        Text = "\u200F" + text,
        AutoSize = true,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextMuted,
        TextAlign = ContentAlignment.MiddleRight,
        Padding = new Padding(8, 8, 4, 0),
        RightToLeft = RightToLeft.No
    };

    private static KryptonDateTimePicker CreateDatePicker(DateTime value) => new()
    {
        Format = DateTimePickerFormat.Custom,
        CustomFormat = "yyyy/MM/dd",
        Value = value.Date,
        Width = 140,
        Height = 32,
        ShowUpDown = false
    };
}
