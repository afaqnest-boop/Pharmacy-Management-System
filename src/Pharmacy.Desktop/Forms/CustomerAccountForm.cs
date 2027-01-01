using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class CustomerAccountForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _customerId;
    private readonly Label _lblSummary;
    private readonly KryptonDataGridView _gridSales;
    private readonly KryptonDataGridView _gridOutstanding;
    private readonly KryptonDataGridView _gridPayments;
    private readonly KryptonButton _btnPay = new() { Text = "تسجيل دفعة على الفاتورة المحددة" };
    private readonly KryptonButton _btnPrintPayment = new KryptonButton { Text = "طباعة سند الدفعة المحددة", Visible = false }.AsPrint();
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private readonly Panel _payBar = new();
    private readonly Panel _footer = new();
    private readonly PharmacyTabHost _tabs = new() { Dock = DockStyle.Fill };
    private CustomerAccount _account = new();
    private CapturedGridPager _salesPager = null!;
    private CapturedGridPager _outstandingPager = null!;
    private CapturedGridPager _paymentsPager = null!;
    private readonly DateRangeFilter _invoicesPeriod;
    private readonly DateRangeFilter _paymentsPeriod;
    private readonly KryptonButton _btnPrintInvoices;
    private readonly KryptonButton _btnPrintOutstanding;
    private readonly KryptonButton _btnPrintPayments;
    private List<SalePayment> _shownPayments = [];

    public CustomerAccountForm(AppServices services, string customerId)
    {
        _services = services;
        _customerId = customerId;

        Text = "حساب العميل";
        Size = PopupStyle.FormSize(1240, 820);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 10, 16, 10),
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false
        };
        PopupStyle.AutoHeight(_lblSummary);

        var tabs = _tabs;

        _gridSales = CreateGrid();
        _gridSales.Columns.Add("Inv", "رقم الفاتورة");
        _gridSales.Columns.Add("Date", "التاريخ");
        _gridSales.Columns.Add("Total", "الإجمالي");
        _gridSales.Columns.Add("Paid", "المدفوع");
        _gridSales.Columns.Add("Remain", "المتبقي");
        _gridSales.Columns.Add("Status", "حالة الدفع");
        _gridSales.CellDoubleClick += (_, _) => OpenSelectedSale(_gridSales);

        _gridOutstanding = CreateGrid();
        _gridOutstanding.Columns.Add("Id", "Id");
        _gridOutstanding.Columns["Id"]!.Visible = false;
        _gridOutstanding.Columns.Add("Inv", "رقم الفاتورة");
        _gridOutstanding.Columns.Add("Date", "التاريخ");
        _gridOutstanding.Columns.Add("Total", "الإجمالي");
        _gridOutstanding.Columns.Add("Paid", "المدفوع");
        _gridOutstanding.Columns.Add("Remain", "المتبقي");
        _gridOutstanding.Columns.Add("Due", "موعد السداد");
        _gridOutstanding.Columns.Add("Status", "حالة الدفع");

        var outstandingHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8, 8, 8, 0), RightToLeft = RightToLeft.No };
        _payBar.Dock = DockStyle.Bottom;
        _payBar.Height = 58;
        _payBar.BackColor = Color.White;
        _payBar.Padding = new Padding(12);
        _payBar.RightToLeft = RightToLeft.No;
        AppTheme.StylePrimaryButton(_btnPay, 10f);
        FitActionButton(_btnPay, 40, minWidth: 260);
        _btnPay.Click += (_, _) => CollectPayment();
        _payBar.Controls.Add(_btnPay);
        _btnPrintOutstanding = PopupStyle.PrintButton("طباعة المستحقات", () => PrintLog(_gridOutstanding, _outstandingPager, "الفواتير المستحقة", null));
        _btnPrintOutstanding.Size = new Size(TextRenderer.MeasureText(_btnPrintOutstanding.Text, AppTheme.FontBold(10.5f)).Width + 44, 40);
        _payBar.Controls.Add(_btnPrintOutstanding);
        _payBar.Resize += (_, _) =>
        {
            _btnPay.Top = (_payBar.ClientSize.Height - _btnPay.Height) / 2;
            _btnPay.Left = _payBar.ClientSize.Width - _payBar.Padding.Right - _btnPay.Width;
            _btnPrintOutstanding.Location = new Point(_payBar.Padding.Left, _btnPay.Top);
        };
        outstandingHost.Controls.Add(_gridOutstanding);
        _outstandingPager = CapturedGridPager.Attach(outstandingHost, _gridOutstanding, hideWhenSinglePage: true);
        outstandingHost.Controls.Add(_payBar);

        _gridPayments = CreateGrid();
        _gridPayments.Columns.Add("PaymentNumber", "رقم السند");
        _gridPayments.Columns.Add("Date", "التاريخ");
        _gridPayments.Columns.Add("Amount", "المبلغ");
        _gridPayments.Columns.Add("Method", "طريقة الدفع");
        _gridPayments.Columns.Add("Account", "الحساب المالي");
        _gridPayments.Columns.Add("Alloc", "التخصيص على الفواتير");
        _gridPayments.Columns.Add("Notes", "ملاحظات");

        var salesHost = WrapGrid(_gridSales);
        _salesPager = CapturedGridPager.Attach(salesHost, _gridSales, hideWhenSinglePage: true);
        var paymentsHost = WrapGrid(_gridPayments);
        _paymentsPager = CapturedGridPager.Attach(paymentsHost, _gridPayments, hideWhenSinglePage: true);
        _btnPrintInvoices = PopupStyle.PrintButton("طباعة السجل", () => PrintLog(_gridSales, _salesPager, "سجل المبيعات", _invoicesPeriod));
        _invoicesPeriod = new DateRangeFilter("الكل", _btnPrintInvoices);
        _invoicesPeriod.RangeChanged += (_, _) => ShowInvoices();
        salesHost.Controls.Add(_invoicesPeriod);
        _btnPrintPayments = PopupStyle.PrintButton("طباعة السجل", () => PrintLog(_gridPayments, _paymentsPager, "سجل الدفعات", _paymentsPeriod));
        _paymentsPeriod = new DateRangeFilter("الكل", _btnPrintPayments);
        _paymentsPeriod.RangeChanged += (_, _) => ShowPayments();
        paymentsHost.Controls.Add(_paymentsPeriod);
        var statementPanel = new PartyStatementPanel(_services, supplier: false, _customerId);
        tabs.AddPage("كل المبيعات", salesHost);
        tabs.AddPage("الفواتير المستحقة", outstandingHost);
        tabs.AddPage("سجل الدفعات", paymentsHost);
        tabs.AddPage("كشف الحساب", statementPanel);
        tabs.UseDialogLayout();
        // The receipt button belongs to the payments tab.
        paymentsHost.VisibleChanged += (_, _) => _btnPrintPayment.Visible = paymentsHost.Visible && _shownPayments.Count > 0;
        PopupStyle.PrepareGrid(_gridSales, openOnDoubleClick: false);
        PopupStyle.PrepareGrid(_gridOutstanding, openOnDoubleClick: true);
        PopupStyle.PrepareGrid(_gridPayments, openOnDoubleClick: true);
        // Each tab scrolls on its own page; the summary above and the pay bar stay pinned.
        GridPageScrollHost[] tabScrolls =
        [
            GridPageScrollHost.Wrap(salesHost, null, _gridSales),
            GridPageScrollHost.Wrap(outstandingHost, [_payBar], _gridOutstanding),
            GridPageScrollHost.Wrap(paymentsHost, null, _gridPayments)
        ];

        const int btnH = 40;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 28;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(16, 10, 16, 10);
        _footer.RightToLeft = RightToLeft.No;
        AppTheme.StyleSecondaryButton(_btnClose, 10f);
        FitActionButton(_btnClose, btnH, minWidth: 110);
        _btnClose.Click += (_, _) => Close();
        CancelButton = _btnClose;
        AppTheme.StyleSecondaryButton(_btnPrintPayment, 10f);
        FitActionButton(_btnPrintPayment, btnH, minWidth: 220);
        _btnPrintPayment.Click += (_, _) => PrintSelectedPayment();
        _footer.Controls.Add(_btnClose);
        _footer.Controls.Add(_btnPrintPayment);
        _footer.Resize += (_, _) =>
        {
            _btnClose.Top = _footer.Padding.Top;
            _btnClose.Left = _footer.Padding.Left;
            _btnPrintPayment.Top = _footer.Padding.Top;
            PlacePrintButton();
        };
        // It also gets wider once the window's own text style is applied.
        _btnPrintPayment.SizeChanged += (_, _) => PlacePrintButton();
        void PlacePrintButton() => _btnPrintPayment.Left = _footer.ClientSize.Width - _footer.Padding.Right - _btnPrintPayment.Width;

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(tabs);
        host.Controls.Add(_footer);
        host.Controls.Add(_lblSummary);

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            FitActionButton(_btnPay, 40, minWidth: 260);
            FitActionButton(_btnClose, btnH, minWidth: 110);
            foreach (var scroll in tabScrolls)
                scroll.GrowFormToFit(this);
        };

        LoadAccount();
    }

    /// <summary>Call before showing the window: it opens on the payments, at this one.</summary>
    public void HighlightPayment(string paymentId) => Shown += (_, _) =>
    {
        _tabs.SelectPage(2);
        AttentionFlash.Row(_gridPayments, _paymentsPager, _shownPayments.FindIndex(p => p.Id == paymentId));
    };

    private static KryptonDataGridView CreateGrid()
    {
        var g = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(g);
        ApplyGridRtlAlignment(g);
        return g;
    }

    private static void ApplyGridRtlAlignment(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0)
                e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        };
    }

    private static Panel WrapGrid(Control grid)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8) };
        p.Controls.Add(grid);
        return p;
    }

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var pad = new Padding(16, 6, 16, 6);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 28);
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
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    private void LoadAccount()
    {
        _account = _services.CustomerAccounts.GetAccount(_customerId);
        var c = _account.Customer;
        var cur = _services.CurrentSettings.CurrencySymbol;
        Text = string.IsNullOrWhiteSpace(c.Code) ? "حساب العميل" : $"حساب العميل ({c.Code})";
        _lblSummary.Text = PopupStyle.Rtl(
            $"{HumanIdRules.FormatNameWithCode(c.Name, c.Code)}" +
            (string.IsNullOrWhiteSpace(c.Phone) ? "" : $"  |  هاتف: {c.Phone}") +
            (c.CreditLimitMinor > 0
                ? $"  |  حد الائتمان: {Money.Format(c.CreditLimitMinor, cur)}" + (c.BalanceMinor > c.CreditLimitMinor ? " (متجاوز)" : "")
                : "") +
            $"\nإجمالي المبيعات: {Money.Format(c.TotalSalesMinor, cur)}" +
            $"  ·  المدفوع: {Money.Format(c.TotalPaidMinor, cur)}" +
            $"  ·  المستحق: {Money.Format(c.BalanceMinor, cur)}" +
            (_account.OpeningDebt is { RemainingMinor: > 0 } opening
                ? $"\nالدين الافتتاحي المتبقي: {Money.Format(opening.RemainingMinor, cur)}"
                : ""));

        _gridOutstanding.Rows.Clear();
        var openingDebt = _account.OpeningDebt;
        if (openingDebt is not null && openingDebt.RemainingMinor > 0)
        {
            _gridOutstanding.Rows.Add(
                openingDebt.Id,
                "دين افتتاحي",
                UtcClock.FormatLocalDateTime(openingDebt.CreatedAtUtc),
                Money.Format(openingDebt.AmountMinor, cur),
                Money.Format(openingDebt.PaidAmountMinor, cur),
                Money.Format(openingDebt.RemainingMinor, cur),
                "—",
                SalePaymentRules.DescribePaymentStatus(openingDebt.PaymentStatus));
            _gridOutstanding.Rows[^1].Tag = "opening";
        }
        foreach (var s in _account.OutstandingSales)
        {
            _gridOutstanding.Rows.Add(
                s.Id,
                s.InvoiceNumber,
                UtcClock.FormatLocalDateTime(s.SaleDateUtc),
                Money.Format(s.NetTotalMinor, cur),
                Money.Format(s.PaidAmountMinor, cur),
                Money.Format(s.CollectibleRemainingMinor, cur),
                s.DueDate?.Replace('-', '/') ?? "—",
                SalePaymentRules.DescribePaymentStatus(s.PaymentStatus));
            _gridOutstanding.Rows[^1].Tag = "sale";
        }

        ShowGrid(_gridOutstanding, _outstandingPager);
        _btnPrintOutstanding.Enabled = _outstandingPager.TotalCount > 0;
        _invoicesPeriod.SetStart(_account.Sales.Select(s => s.SaleDateUtc));
        _paymentsPeriod.SetStart(_account.Payments.Select(p => p.PaidAtUtc));
        ShowInvoices();
        ShowPayments();
    }

    private void ShowInvoices()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _gridSales.Rows.Clear();
        foreach (var s in _account.Sales.Where(s => _invoicesPeriod.Contains(s.SaleDateUtc)))
        {
            _gridSales.Rows.Add(
                s.InvoiceNumber,
                UtcClock.FormatLocalDateTime(s.SaleDateUtc),
                Money.Format(s.NetTotalMinor, cur),
                Money.Format(s.PaidAmountMinor, cur),
                Money.Format(s.CollectibleRemainingMinor, cur),
                SalePaymentRules.DescribePaymentStatus(s.PaymentStatus));
            _gridSales.Rows[^1].Tag = s.Id;
        }

        ShowGrid(_gridSales, _salesPager);
        _btnPrintInvoices.Enabled = _salesPager.TotalCount > 0;
    }

    private void ShowPayments()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _shownPayments = _account.Payments.Where(p => _paymentsPeriod.Contains(p.PaidAtUtc)).ToList();
        _gridPayments.Rows.Clear();
        foreach (var p in _shownPayments)
        {
            var alloc = string.Join("، ", p.Allocations.Select(a =>
                $"{a.SaleInvoiceNumber ?? a.SaleId}: {Money.Format(a.AmountMinor, cur)}"));
            _gridPayments.Rows.Add(
                string.IsNullOrWhiteSpace(p.PaymentNumber) ? "-" : p.PaymentNumber,
                UtcClock.FormatLocalDateTime(p.PaidAtUtc),
                Money.Format(p.AmountMinor, cur),
                SalePaymentRules.DescribePaymentMethod(p.PaymentMethod),
                FinancialAccountDisplay.AccountColumn(p.FinancialAccountId, p.FinancialAccountNameAr, p.FinancialAccountIsActive),
                string.IsNullOrWhiteSpace(alloc) ? "-" : alloc,
                p.Notes ?? "-");
            _gridPayments.Rows[^1].Tag = p.Id;
        }

        ShowGrid(_gridPayments, _paymentsPager, "Account", "Alloc", "Notes");
        _btnPrintPayments.Enabled = _shownPayments.Count > 0;
        _btnPrintPayment.Visible = _gridPayments.Visible && _shownPayments.Count > 0;
    }

    private static void ShowGrid(KryptonDataGridView grid, CapturedGridPager pager, params string[] textColumns)
    {
        foreach (DataGridViewColumn col in grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }
        PopupStyle.FitColumns(grid, textColumns);
        pager.Capture(resetPage: true);
    }

    private void PrintLog(DataGridView grid, CapturedGridPager pager, string title, DateRangeFilter? period)
    {
        var party = _account.Customer;
        var dates = period is null ? "حتى " + DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "الفترة " + period.Period.Describe();
        ReportExportHelper.PrintLog(this, grid, pager, $"{title} - {HumanIdRules.FormatNameWithCode(party.Name, party.Code)}",
            $"{dates} - {_services.CurrentSettings.PharmacyName}", _services.PrintContext);
    }

    private void OpenSelectedSale(KryptonDataGridView grid)
    {
        if (grid.SelectedRows.Count == 0) return;
        var saleId = grid.SelectedRows[0].Tag as string;
        if (string.IsNullOrWhiteSpace(saleId)) return;
        using var dlg = new InvoiceDetailForm(_services, saleId);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(this);
        if (dlg.Changed)
            LoadAccount();
    }

    private void PrintSelectedPayment()
    {
        if (_gridPayments.SelectedRows.Count == 0
            || _account.Payments.FirstOrDefault(p => p.Id == _gridPayments.SelectedRows[0].Tag as string) is not { } payment)
            return;
        payment.CustomerName ??= _account.Customer.Name;
        payment.CustomerCode ??= _account.Customer.Code;
        ReceiptPrinter.Preview(PrintDocuments.CustomerPayment(payment, _services.PrintContext), this);
    }

    private void CollectPayment()
    {
        if (_gridOutstanding.SelectedRows.Count == 0)
        {
            AppTheme.ShowRtlMessage(this, "اختر فاتورة مستحقة أولاً.", "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var row = _gridOutstanding.SelectedRows[0];
        var selectedId = row.Cells["Id"].Value?.ToString();
        var kind = row.Tag as string;
        CustomerPaymentDialog dlg;
        if (kind == "opening")
        {
            var opening = _account.OpeningDebt;
            if (opening is null || !string.Equals(opening.Id, selectedId, StringComparison.Ordinal))
                return;
            dlg = new CustomerPaymentDialog(_services, _account.Customer, opening);
        }
        else
        {
            var sale = _account.OutstandingSales.FirstOrDefault(s => s.Id == selectedId);
            if (sale is null) return;
            dlg = new CustomerPaymentDialog(_services, _account.Customer, sale);
        }

        using (dlg)
        {
            AppTheme.PolishText(dlg);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _services.SyncCoordinator.NotifyLocalChange();
                LoadAccount();
            }
        }
    }
}
