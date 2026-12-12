using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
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
    private CustomerAccount _account = new();

    public CustomerAccountForm(AppServices services, string customerId)
    {
        _services = services;
        _customerId = customerId;

        Text = "حساب العميل";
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
        _gridOutstanding.Columns.Add("Status", "حالة الدفع");

        var outstandingHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var payBar = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White, Padding = new Padding(12) };
        var btnPay = new KryptonButton { Text = "تسجيل دفعة على الفاتورة المحددة", Dock = DockStyle.Right, Width = 260 };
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

        tabs.AddPage("كل المبيعات", WrapGrid(_gridSales));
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
        _account = _services.CustomerAccounts.GetAccount(_customerId);
        var c = _account.Customer;
        var cur = _services.CurrentSettings.CurrencySymbol;
        Text = $"حساب العميل: {c.Name}";
        _lblSummary.Text =
            $"{c.Name}" +
            (string.IsNullOrWhiteSpace(c.Phone) ? "" : $"  |  هاتف: {c.Phone}") +
            $"\nإجمالي المبيعات: {Money.Format(c.TotalSalesMinor, cur)}" +
            $"  ·  المدفوع: {Money.Format(c.TotalPaidMinor, cur)}" +
            $"  ·  المستحق: {Money.Format(c.BalanceMinor, cur)}";

        _gridSales.Rows.Clear();
        foreach (var s in _account.Sales)
        {
            _gridSales.Rows.Add(
                s.InvoiceNumber,
                UtcClock.FormatLocalDateTime(s.SaleDateUtc),
                Money.Format(s.NetTotalMinor, cur),
                Money.Format(s.PaidAmountMinor, cur),
                Money.Format(s.RemainingMinor, cur),
                SalePaymentRules.DescribePaymentStatus(s.PaymentStatus));
            _gridSales.Rows[^1].Tag = s.Id;
        }

        _gridOutstanding.Rows.Clear();
        foreach (var s in _account.OutstandingSales)
        {
            _gridOutstanding.Rows.Add(
                s.Id,
                s.InvoiceNumber,
                UtcClock.FormatLocalDateTime(s.SaleDateUtc),
                Money.Format(s.NetTotalMinor, cur),
                Money.Format(s.PaidAmountMinor, cur),
                Money.Format(s.RemainingMinor, cur),
                SalePaymentRules.DescribePaymentStatus(s.PaymentStatus));
        }

        _gridPayments.Rows.Clear();
        foreach (var p in _account.Payments)
        {
            var alloc = string.Join("، ", p.Allocations.Select(a =>
                $"{a.SaleInvoiceNumber ?? a.SaleId}: {Money.Format(a.AmountMinor, cur)}"));
            _gridPayments.Rows.Add(
                UtcClock.FormatLocalDateTime(p.PaidAtUtc),
                Money.Format(p.AmountMinor, cur),
                SalePaymentRules.DescribePaymentMethod(p.PaymentMethod),
                string.IsNullOrWhiteSpace(alloc) ? "-" : alloc,
                p.Notes ?? "-");
        }
    }

    private void OpenSelectedSale(KryptonDataGridView grid)
    {
        if (grid.SelectedRows.Count == 0) return;
        var saleId = grid.SelectedRows[0].Tag as string;
        if (string.IsNullOrWhiteSpace(saleId)) return;
        var sale = _services.Sales.GetById(saleId);
        if (sale is null) return;

        var cur = _services.CurrentSettings.CurrencySymbol;
        var lines = string.Join("\n", sale.Items.Select(i =>
            $"• {i.MedicineArabicName} × {i.Quantity} = {Money.Format(i.LineTotalMinor, cur)}"));
        KryptonMessageBox.Show(this,
            $"فاتورة {sale.InvoiceNumber}\n{UtcClock.FormatLocalDateTime(sale.SaleDateUtc)}\n\n{lines}\n\n" +
            $"الصافي: {Money.Format(sale.NetTotalMinor, cur)}\n" +
            $"المدفوع: {Money.Format(sale.PaidAmountMinor, cur)}\n" +
            $"المتبقي: {Money.Format(sale.RemainingMinor, cur)}\n" +
            SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus),
            "تفاصيل الفاتورة",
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

        var saleId = _gridOutstanding.SelectedRows[0].Cells["Id"].Value?.ToString();
        var sale = _account.OutstandingSales.FirstOrDefault(s => s.Id == saleId);
        if (sale is null) return;

        using var dlg = new CustomerPaymentDialog(_services, _account.Customer, sale);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            LoadAccount();
        }
    }
}
