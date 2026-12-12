using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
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
    private SupplierAccount _account = new();

    public SupplierAccountForm(AppServices services, string supplierId)
    {
        _services = services;
        _supplierId = supplierId;

        Text = "حساب المورد";
        Size = new Size(980, 700);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 72,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 10, 16, 10),
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = Color.White
        };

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

        var outstandingHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var payBar = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White, Padding = new Padding(12) };
        var btnPay = new KryptonButton { Text = "تسجيل دفعة على الفاتورة المحددة", Dock = DockStyle.Right, Width = 280 };
        AppTheme.StyleSuccessButton(btnPay, 10f);
        btnPay.Click += (_, _) => CollectPayment();
        payBar.Controls.Add(btnPay);
        outstandingHost.Controls.Add(_gridOutstanding);
        outstandingHost.Controls.Add(payBar);

        _gridPayments = CreateGrid();
        _gridPayments.Columns.Add("Date", "التاريخ");
        _gridPayments.Columns.Add("Amount", "المبلغ");
        _gridPayments.Columns.Add("Method", "طريقة الدفع");
        _gridPayments.Columns.Add("Alloc", "التخصيص على الفواتير");
        _gridPayments.Columns.Add("Notes", "ملاحظات");

        tabs.AddPage("كل المشتريات", WrapGrid(_gridPurchases));
        tabs.AddPage("الفواتير المستحقة", outstandingHost);
        tabs.AddPage("سجل الدفعات", WrapGrid(_gridPayments));

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.White, Padding = new Padding(16, 10, 16, 10) };
        var btnClose = new KryptonButton { Text = "إغلاق", Dock = DockStyle.Left, Width = 110 };
        AppTheme.StyleSecondaryButton(btnClose, 10f);
        btnClose.Click += (_, _) => Close();
        footer.Controls.Add(btnClose);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(tabs);
        host.Controls.Add(footer);
        host.Controls.Add(_lblSummary);

        LoadAccount();
    }

    private static KryptonDataGridView CreateGrid()
    {
        var g = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(g);
        return g;
    }

    private static Panel WrapGrid(Control grid)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8) };
        p.Controls.Add(grid);
        return p;
    }

    private void LoadAccount()
    {
        _account = _services.SupplierAccounts.GetAccount(_supplierId);
        var s = _account.Supplier;
        var cur = _services.CurrentSettings.CurrencySymbol;
        Text = $"حساب المورد: {s.Name}";
        _lblSummary.Text =
            $"{s.Name}" +
            (string.IsNullOrWhiteSpace(s.Phone) ? "" : $"  |  هاتف: {s.Phone}") +
            $"\nإجمالي المشتريات: {Money.Format(s.TotalPurchasesMinor, cur)}" +
            $"  ·  المدفوع: {Money.Format(s.TotalPaidMinor, cur)}" +
            $"  ·  المستحق: {Money.Format(s.BalanceMinor, cur)}";

        _gridPurchases.Rows.Clear();
        foreach (var p in _account.Purchases)
        {
            _gridPurchases.Rows.Add(
                p.InvoiceNumber,
                UtcClock.FormatLocalDateTime(p.PurchaseDateUtc),
                Money.Format(p.TotalCostMinor, cur),
                Money.Format(p.PaidAmountMinor, cur),
                Money.Format(p.RemainingMinor, cur),
                PurchaseReceivingRules.DescribePaymentStatus(p.PaymentStatus));
            _gridPurchases.Rows[^1].Tag = p.Id;
        }

        _gridOutstanding.Rows.Clear();
        foreach (var p in _account.OutstandingPurchases)
        {
            _gridOutstanding.Rows.Add(
                p.Id,
                p.InvoiceNumber,
                UtcClock.FormatLocalDateTime(p.PurchaseDateUtc),
                Money.Format(p.TotalCostMinor, cur),
                Money.Format(p.PaidAmountMinor, cur),
                Money.Format(p.RemainingMinor, cur),
                PurchaseReceivingRules.DescribePaymentStatus(p.PaymentStatus));
        }

        _gridPayments.Rows.Clear();
        foreach (var pay in _account.Payments)
        {
            var alloc = string.Join("، ", pay.Allocations.Select(a =>
                $"{a.PurchaseInvoiceNumber ?? a.PurchaseId}: {Money.Format(a.AmountMinor, cur)}"));
            _gridPayments.Rows.Add(
                UtcClock.FormatLocalDateTime(pay.PaidAtUtc),
                Money.Format(pay.AmountMinor, cur),
                PurchasePaymentRules.DescribePaymentMethod(pay.PaymentMethod),
                string.IsNullOrWhiteSpace(alloc) ? "-" : alloc,
                pay.Notes ?? "-");
        }
    }

    private void OpenSelectedPurchase(KryptonDataGridView grid)
    {
        if (grid.SelectedRows.Count == 0) return;
        var purchaseId = grid.SelectedRows[0].Tag as string;
        if (string.IsNullOrWhiteSpace(purchaseId)) return;
        var purchase = _services.Purchases.GetById(purchaseId);
        if (purchase is null) return;

        var cur = _services.CurrentSettings.CurrencySymbol;
        KryptonMessageBox.Show(this,
            $"فاتورة {purchase.InvoiceNumber}\n{UtcClock.FormatLocalDateTime(purchase.PurchaseDateUtc)}\n\n" +
            $"الصافي: {Money.Format(purchase.TotalCostMinor, cur)}\n" +
            $"المدفوع: {Money.Format(purchase.PaidAmountMinor, cur)}\n" +
            $"المتبقي: {Money.Format(purchase.RemainingMinor, cur)}\n" +
            PurchaseReceivingRules.DescribePaymentStatus(purchase.PaymentStatus),
            "تفاصيل فاتورة المشتريات",
            KryptonMessageBoxButtons.OK,
            KryptonMessageBoxIcon.Information);
    }

    private void CollectPayment()
    {
        if (_gridOutstanding.SelectedRows.Count == 0)
        {
            KryptonMessageBox.Show(this, "اختر فاتورة مستحقة أولاً.", "تنبيه",
                KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
            return;
        }

        var purchaseId = _gridOutstanding.SelectedRows[0].Cells["Id"].Value?.ToString();
        var purchase = _account.OutstandingPurchases.FirstOrDefault(p => p.Id == purchaseId);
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
