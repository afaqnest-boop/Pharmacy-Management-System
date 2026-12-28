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
    private readonly KryptonButton _btnPrintPayment = new() { Text = "طباعة سند الدفعة المحددة", Visible = false };
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private readonly Panel _payBar = new();
    private readonly Panel _footer = new();
    private SupplierAccount _account = new();
    private CapturedGridPager _purchasesPager = null!;
    private CapturedGridPager _outstandingPager = null!;
    private CapturedGridPager _paymentsPager = null!;
    private int _outstandingCount;
    private const string OpeningRowPrefix = "opening:";

    public int OutstandingRowCount => _outstandingCount;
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

        var tabs = new PharmacyTabHost { Dock = DockStyle.Fill };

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
        _payBar.Resize += (_, _) =>
        {
            _btnPay.Top = (_payBar.ClientSize.Height - _btnPay.Height) / 2;
            _btnPay.Left = _payBar.ClientSize.Width - _payBar.Padding.Right - _btnPay.Width;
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
        var statementPanel = new PartyStatementPanel(_services, supplier: true, _supplierId);
        tabs.AddPage("كل المشتريات", purchasesHost);
        tabs.AddPage("الفواتير المستحقة", outstandingHost);
        tabs.AddPage("سجل الدفعات", paymentsHost);
        tabs.AddPage("كشف الحساب", statementPanel);
        tabs.UseDialogLayout();
        // The receipt button belongs to the payments tab.
        paymentsHost.VisibleChanged += (_, _) => _btnPrintPayment.Visible = paymentsHost.Visible && _account.Payments.Count > 0;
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
            (s.ForeignDebts.Count > 0 ? $"  ·  قيمته الدفترية: {Money.Format(s.BalanceMinor, cur)}" : "") +
            string.Concat(_account.OpeningBalances.Select(o =>
                $"\nالرصيد الافتتاحي: {Money.Format(o.NativeAmountMinor, o.CurrencyCode ?? cur)}  ·  المتبقي منه: {Money.Format(o.NativeRemainingMinor, o.CurrencyCode ?? cur)}")));

        _gridPurchases.Rows.Clear();
        foreach (var p in _account.Purchases)
        {
            _gridPurchases.Rows.Add(
                p.InvoiceNumber,
                UtcClock.FormatLocalDateTime(p.PurchaseDateUtc),
                Money.Format(p.NativeTotalMinor, p.CurrencyCode ?? cur),
                Money.Format(p.NativePaidMinor, p.CurrencyCode ?? cur),
                Money.Format(p.NativeRemainingMinor, p.CurrencyCode ?? cur),
                PurchaseReceivingRules.DescribePaymentStatus(p.PaymentStatus));
            _gridPurchases.Rows[^1].Tag = p.Id;
        }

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
                PurchaseReceivingRules.DescribePaymentStatus(p.PaymentStatus));
            _outstandingCount++;
        }

        _gridPayments.Rows.Clear();
        foreach (var pay in _account.Payments)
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

        foreach (var grid in new[] { _gridPurchases, _gridOutstanding, _gridPayments })
        {
            foreach (DataGridViewColumn col in grid.Columns)
            {
                col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
                col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            }
        }

        PopupStyle.FitColumns(_gridPurchases);
        PopupStyle.FitColumns(_gridOutstanding);
        PopupStyle.FitColumns(_gridPayments, "Account", "Alloc", "Notes");
        _purchasesPager.Capture(resetPage: true);
        _outstandingPager.Capture(resetPage: true);
        _paymentsPager.Capture(resetPage: true);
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
        ReceiptPrinter.PrintOrPreview(PrintDocuments.SupplierPayment(payment, _services.PrintContext), previewOnly: true, this);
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
