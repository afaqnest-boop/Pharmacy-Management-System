using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SupplierAccountForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _supplierId;
    private readonly Label _lblSummary;
    private readonly KryptonDataGridView _gridPurchases;
    private readonly KryptonDataGridView _gridOutstanding;
    private readonly KryptonDataGridView _gridPayments;
    private readonly KryptonButton _btnPay = new() { Text = "تسجيل دفعة على الفاتورة المحددة" };
    private readonly KryptonButton _btnPrintPayment = new KryptonButton { Text = "طباعة سند الدفعة المحددة", Visible = false }.AsPrint();
    private readonly KryptonButton _btnReceiveCredit = new() { Text = "استلام الرصيد", Visible = false };
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private readonly PartyStatementPanel _statement;
    private readonly Panel _payBar = new();
    private readonly Panel _footer = new();
    private readonly PharmacyTabHost _tabs = new() { Dock = DockStyle.Fill };
    private SupplierAccount _account = new();
    private CapturedGridPager _purchasesPager = null!;
    private CapturedGridPager _outstandingPager = null!;
    private CapturedGridPager _paymentsPager = null!;
    private readonly DateRangeFilter _invoicesPeriod;
    private readonly DateRangeFilter _paymentsPeriod;
    private readonly KryptonButton _btnPrintInvoices;
    private readonly KryptonButton _btnPrintOutstanding;
    private readonly KryptonButton _btnPrintPayments;
    private List<PurchasePayment> _shownPayments = [];
    private int _outstandingCount;
    private const string OpeningRowPrefix = "opening:";

    public int OutstandingRowCount => _outstandingCount;
    public bool CanReceiveCredit { get; private set; }
    public string SummaryText => PopupStyle.Plain(_lblSummary.Text);

    public SupplierAccountForm(AppServices services, string supplierId)
    {
        _services = services;
        _supplierId = supplierId;

        Text = "حساب المورد";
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

        _gridPurchases = CreateGrid();
        _gridPurchases.Columns.Add("Inv", "رقم الفاتورة");
        _gridPurchases.Columns.Add("Date", "التاريخ");
        _gridPurchases.Columns.Add("Total", "الصافي");
        _gridPurchases.Columns.Add("Paid", "المدفوع");
        _gridPurchases.Columns.Add("Remain", "المتبقي");
        _gridPurchases.Columns.Add("Status", "حالة الدفع");
        _gridPurchases.CellDoubleClick += (_, _) => OpenSelectedPurchase(_gridPurchases);

        _gridOutstanding = CreateGrid();
        _gridOutstanding.Columns.Add("Id", "Id");
        _gridOutstanding.Columns["Id"]!.Visible = false;
        _gridOutstanding.Columns.Add("Inv", "رقم الفاتورة");
        _gridOutstanding.Columns.Add("Date", "التاريخ");
        _gridOutstanding.Columns.Add("Total", "الصافي");
        _gridOutstanding.Columns.Add("Paid", "المدفوع");
        _gridOutstanding.Columns.Add("Remain", "المتبقي");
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

        var purchasesHost = WrapGrid(_gridPurchases);
        _purchasesPager = CapturedGridPager.Attach(purchasesHost, _gridPurchases, hideWhenSinglePage: true);
        var paymentsHost = WrapGrid(_gridPayments);
        _paymentsPager = CapturedGridPager.Attach(paymentsHost, _gridPayments, hideWhenSinglePage: true);
        _btnPrintInvoices = PopupStyle.PrintButton("طباعة السجل", () => PrintLog(_gridPurchases, _purchasesPager, "سجل المشتريات", _invoicesPeriod));
        _invoicesPeriod = new DateRangeFilter("الكل", _btnPrintInvoices);
        _invoicesPeriod.RangeChanged += (_, _) => ShowInvoices();
        purchasesHost.Controls.Add(_invoicesPeriod);
        _btnPrintPayments = PopupStyle.PrintButton("طباعة السجل", () => PrintLog(_gridPayments, _paymentsPager, "سجل الدفعات", _paymentsPeriod));
        _paymentsPeriod = new DateRangeFilter("الكل", _btnPrintPayments);
        _paymentsPeriod.RangeChanged += (_, _) => ShowPayments();
        paymentsHost.Controls.Add(_paymentsPeriod);
        _statement = new PartyStatementPanel(_services, supplier: true, _supplierId);
        tabs.AddPage("كل المشتريات", purchasesHost);
        tabs.AddPage("الفواتير المستحقة", outstandingHost);
        tabs.AddPage("سجل الدفعات", paymentsHost);
        tabs.AddPage("كشف الحساب", _statement);
        tabs.UseDialogLayout();
        // The receipt button belongs to the payments tab.
        paymentsHost.VisibleChanged += (_, _) => _btnPrintPayment.Visible = paymentsHost.Visible && _shownPayments.Count > 0;
        PopupStyle.PrepareGrid(_gridPurchases, openOnDoubleClick: false);
        PopupStyle.PrepareGrid(_gridOutstanding, openOnDoubleClick: true);
        PopupStyle.PrepareGrid(_gridPayments, openOnDoubleClick: true);
        // Each tab scrolls on its own page; the summary above and the pay bar stay pinned.
        GridPageScrollHost[] tabScrolls =
        [
            GridPageScrollHost.Wrap(purchasesHost, null, _gridPurchases),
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
        AppTheme.StylePrimaryButton(_btnReceiveCredit, 10f);
        FitActionButton(_btnReceiveCredit, btnH, minWidth: 160);
        _btnReceiveCredit.Click += (_, _) => ReceiveCredit();
        _footer.Controls.Add(_btnReceiveCredit);
        _footer.Controls.Add(_btnClose);
        _footer.Controls.Add(_btnPrintPayment);
        _footer.Resize += (_, _) =>
        {
            _btnClose.Top = _footer.Padding.Top;
            _btnClose.Left = _footer.Padding.Left;
            _btnPrintPayment.Top = _footer.Padding.Top;
            _btnReceiveCredit.Location = new Point(_btnClose.Right + 12, _footer.Padding.Top);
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

    /// <summary>Call before showing the window: it opens on what is still owed.</summary>
    public void HighlightDue() => Shown += (_, _) =>
    {
        _tabs.SelectPage(1);
        if (_outstandingCount > 0)
            AttentionFlash.List(_gridOutstanding);
        else
            AttentionFlash.Figure(_lblSummary);
    };

    /// <summary>Call before showing the window: it points at the balances at the top.</summary>
    public void HighlightSummary() => Shown += (_, _) => AttentionFlash.Figure(_lblSummary);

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
        var width = Math.Max(minWidth, textW + pad.Horizontal + 16);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Character;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    private void LoadAccount()
    {
        _account = _services.SupplierAccounts.GetAccount(_supplierId);
        var s = _account.Supplier;
        var cur = _services.CurrentSettings.CurrencySymbol;
        Text = string.IsNullOrWhiteSpace(s.Code) ? "حساب المورد" : $"حساب المورد ({s.Code})";
        _lblSummary.Text = PopupStyle.Rtl(
            $"{HumanIdRules.FormatNameWithCode(s.Name, s.Code)}" +
            (string.IsNullOrWhiteSpace(s.Phone) ? "" : $"  |  هاتف: {s.Phone}") +
            $"\nإجمالي المشتريات: {Money.Format(s.TotalPurchasesMinor, cur)}" +
            $"  ·  المدفوع: {Money.Format(s.TotalPaidMinor, cur)}" +
            $"  ·  المستحق: {ExchangeUi.DebtText(s, cur)}" +
            (s.Credits.Count > 0 ? $"  ·  لك عند المورد: {SupplierCreditRules.Describe(s.Credits, cur)}" : "") +
            (s.ForeignDebts.Count > 0 ? $"  ·  قيمته الدفترية: {Money.Format(s.BalanceMinor, cur)}" : "") +
            string.Concat(_account.OpeningBalances.Select(o =>
                $"\nالرصيد الافتتاحي: {Money.Format(o.NativeAmountMinor, o.CurrencyCode ?? cur)}  ·  المتبقي منه: {Money.Format(o.NativeRemainingMinor, o.CurrencyCode ?? cur)}")));

        CanReceiveCredit = _btnReceiveCredit.Visible = s.Credits.Count > 0;

        _gridOutstanding.Rows.Clear();
        _outstandingCount = 0;
        foreach (var due in _account.OpeningBalances.Where(o => o.RemainingMinor > 0))
        {
            _gridOutstanding.Rows.Add(
                OpeningRowPrefix + due.Id,
                SupplierOpeningBalance.DisplayName,
                UtcClock.FormatLocalDateTime(due.CreatedAtUtc),
                Money.Format(due.NativeAmountMinor, due.CurrencyCode ?? cur),
                Money.Format(due.NativePaidMinor, due.CurrencyCode ?? cur),
                Money.Format(due.NativeRemainingMinor, due.CurrencyCode ?? cur),
                PurchaseReceivingRules.DescribePaymentStatus(
                    PurchasePaymentRules.StatusFromAmounts(due.AmountMinor, due.PaidAmountMinor)));
            _outstandingCount++;
        }
        foreach (var p in _account.OutstandingPurchases)
        {
            _gridOutstanding.Rows.Add(
                p.Id,
                p.InvoiceNumber,
                UtcClock.FormatLocalDateTime(p.PurchaseDateUtc),
                Money.Format(p.NativeTotalMinor, p.CurrencyCode ?? cur),
                Money.Format(p.NativePaidMinor, p.CurrencyCode ?? cur),
                Money.Format(p.NativeRemainingMinor, p.CurrencyCode ?? cur),
                PurchaseReceivingRules.DescribeStatus(p));
            _outstandingCount++;
        }

        ShowGrid(_gridOutstanding, _outstandingPager);
        _btnPrintOutstanding.Enabled = _outstandingPager.TotalCount > 0;
        _invoicesPeriod.SetStart(_account.Purchases.Select(p => p.PurchaseDateUtc));
        _paymentsPeriod.SetStart(_account.Payments.Select(p => p.PaidAtUtc));
        ShowInvoices();
        ShowPayments();
    }

    private void ShowInvoices()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _gridPurchases.Rows.Clear();
        foreach (var p in _account.Purchases.Where(p => _invoicesPeriod.Contains(p.PurchaseDateUtc)))
        {
            _gridPurchases.Rows.Add(
                p.InvoiceNumber,
                UtcClock.FormatLocalDateTime(p.PurchaseDateUtc),
                Money.Format(p.NativeTotalMinor, p.CurrencyCode ?? cur),
                Money.Format(p.NativePaidMinor, p.CurrencyCode ?? cur),
                Money.Format(p.NativeRemainingMinor, p.CurrencyCode ?? cur),
                PurchaseReceivingRules.DescribeStatus(p));
            _gridPurchases.Rows[^1].Tag = p.Id;
        }

        ShowGrid(_gridPurchases, _purchasesPager);
        _btnPrintInvoices.Enabled = _purchasesPager.TotalCount > 0;
    }

    private void ShowPayments()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _shownPayments = _account.Payments.Where(p => _paymentsPeriod.Contains(p.PaidAtUtc)).ToList();
        _gridPayments.Rows.Clear();
        foreach (var pay in _shownPayments)
        {
            var alloc = string.Join("، ", pay.Allocations.Select(a =>
                $"{a.PurchaseInvoiceNumber ?? a.PurchaseId}: {Money.Format(a.ForeignMinor ?? a.AmountMinor, pay.DebtCurrencyCode ?? cur)}"));
            _gridPayments.Rows.Add(
                string.IsNullOrWhiteSpace(pay.PaymentNumber) ? "-" : pay.PaymentNumber,
                UtcClock.FormatLocalDateTime(pay.PaidAtUtc),
                pay.IsCrossCurrency
                    ? $"{Money.Format(pay.NativePaidMinor, pay.PaidCurrencyCode ?? cur)} عن {Money.Format(pay.NativeDebtMinor, pay.DebtCurrencyCode ?? cur)}"
                    : Money.Format(pay.NativeDebtMinor, pay.DebtCurrencyCode ?? cur),
                PurchasePaymentRules.DescribePaymentMethod(pay.PaymentMethod),
                FinancialAccountDisplay.AccountColumn(pay.FinancialAccountId, pay.FinancialAccountNameAr, pay.FinancialAccountIsActive),
                string.IsNullOrWhiteSpace(alloc) ? "-" : alloc,
                pay.Notes ?? "-");
            _gridPayments.Rows[^1].Tag = pay.Id;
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
        var party = _account.Supplier;
        var dates = period is null ? "حتى " + DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "الفترة " + period.Period.Describe();
        ReportExportHelper.PrintLog(this, grid, pager, $"{title} - {HumanIdRules.FormatNameWithCode(party.Name, party.Code)}",
            $"{dates} - {_services.CurrentSettings.PharmacyName}", _services.PrintContext);
    }

    private void OpenSelectedPurchase(KryptonDataGridView grid)
    {
        if (grid.SelectedRows.Count == 0) return;
        var purchaseId = grid.SelectedRows[0].Tag as string;
        if (string.IsNullOrWhiteSpace(purchaseId)) return;
        using var detail = new PurchaseDetailForm(_services, purchaseId);
        AppTheme.PolishText(detail);
        detail.ShowDialog(this);
        LoadAccount();
    }

    private void PrintSelectedPayment()
    {
        if (_gridPayments.SelectedRows.Count == 0
            || _account.Payments.FirstOrDefault(p => p.Id == _gridPayments.SelectedRows[0].Tag as string) is not { } payment)
            return;
        payment.SupplierName ??= _account.Supplier.Name;
        payment.SupplierCode ??= _account.Supplier.Code;
        ReceiptPrinter.Preview(PrintDocuments.SupplierPayment(payment, _services.PrintContext), this);
    }

    private void ReceiveCredit()
    {
        using var dlg = new SupplierCreditReceiptForm(_services, _account.Supplier);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) != DialogResult.OK)
            return;
        _services.SyncCoordinator.NotifyLocalChange();
        LoadAccount();
        _statement.Reload();
    }

    private void CollectPayment()
    {
        if (_gridOutstanding.SelectedRows.Count == 0)
        {
            AppTheme.ShowRtlMessage(this, "اختر فاتورة مستحقة أولاً.", "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var rowId = _gridOutstanding.SelectedRows[0].Cells["Id"].Value?.ToString();
        if (rowId is not null && rowId.StartsWith(OpeningRowPrefix, StringComparison.Ordinal))
        {
            var opening = _account.OpeningBalances.FirstOrDefault(o => OpeningRowPrefix + o.Id == rowId);
            if (opening is not { RemainingMinor: > 0 }) return;
            using var openingDlg = new SupplierPaymentDialog(_services, _account.Supplier, opening);
            AppTheme.PolishText(openingDlg);
            if (openingDlg.ShowDialog(this) == DialogResult.OK)
            {
                _services.SyncCoordinator.NotifyLocalChange();
                LoadAccount();
            }
            return;
        }

        var purchase = _account.OutstandingPurchases.FirstOrDefault(p => p.Id == rowId);
        if (purchase is null) return;

        using var dlg = new SupplierPaymentDialog(_services, _account.Supplier, purchase);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            LoadAccount();
        }
    }
}
