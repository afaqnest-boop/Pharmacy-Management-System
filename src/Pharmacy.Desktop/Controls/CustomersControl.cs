using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class CustomersControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonDataGridView _grid;
    private readonly Label _kpiTotalVal;
    private readonly Label _kpiDebtorsVal;
    private readonly Label _kpiDebtVal;
    private List<Customer> _customers = [];

    public CustomersControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 96,
            ColumnCount = 3,
            BackColor = AppTheme.CanvasBg
        };
        kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

        var (card1, v1, _) = AppTheme.CreateKpiCard("إجمالي العملاء", "0", "مسجّلون في النظام", AppTheme.Primary);
        var (card2, v2, _) = AppTheme.CreateKpiCard("عملاء لديهم مستحقات", "0", "أرصدة غير مسددة", AppTheme.Warning);
        var (card3, v3, _) = AppTheme.CreateKpiCard("إجمالي الديون", "0", "مجموع الأرصدة المستحقة", AppTheme.Danger);
        _kpiTotalVal = v1;
        _kpiDebtorsVal = v2;
        _kpiDebtVal = v3;
        card1.Dock = DockStyle.Fill;
        card2.Dock = DockStyle.Fill;
        card3.Dock = DockStyle.Fill;
        card1.Margin = new Padding(0, 0, 8, 0);
        card2.Margin = new Padding(4, 0, 4, 0);
        card3.Margin = new Padding(8, 0, 0, 0);
        kpiRow.Controls.Add(card1, 0, 0);
        kpiRow.Controls.Add(card2, 1, 0);
        kpiRow.Controls.Add(card3, 2, 0);

        var toolbar = AppTheme.CreateCardPanel(new Padding(12));
        toolbar.Dock = DockStyle.Top;
        toolbar.Height = 64;
        toolbar.Margin = new Padding(0, 12, 0, 0);

        _txtSearch = new KryptonTextBox { Width = 280, Dock = DockStyle.Right };
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.TextChanged += (_, _) => RefreshData();

        var btnAdd = new KryptonButton { Text = "إضافة عميل", Dock = DockStyle.Left, Width = 120 };
        AppTheme.StylePrimaryButton(btnAdd, 9.5f);
        btnAdd.Click += (_, _) => EditCustomer(null);

        var btnEdit = new KryptonButton { Text = "تعديل", Dock = DockStyle.Left, Width = 90 };
        AppTheme.StyleSecondaryButton(btnEdit, 9.5f);
        btnEdit.Click += (_, _) =>
        {
            var c = SelectedCustomer();
            if (c is not null) EditCustomer(c);
        };

        var btnDetails = new KryptonButton { Text = "عرض التفاصيل", Dock = DockStyle.Left, Width = 130 };
        AppTheme.StyleSuccessButton(btnDetails, 9.5f);
        btnDetails.Click += (_, _) =>
        {
            var c = SelectedCustomer();
            if (c is not null) OpenDetails(c);
        };

        var searchHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(8, 8, 8, 8) };
        searchHost.Controls.Add(_txtSearch);
        searchHost.Controls.Add(new Label
        {
            Text = "بحث بالاسم أو الهاتف",
            Font = AppTheme.FontBold(9f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Right,
            Width = 150,
            TextAlign = ContentAlignment.MiddleRight
        });

        var actions = new Panel { Dock = DockStyle.Left, Width = 360, BackColor = Color.White, Padding = new Padding(4) };
        actions.Controls.Add(btnDetails);
        actions.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6 });
        actions.Controls.Add(btnEdit);
        actions.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6 });
        actions.Controls.Add(btnAdd);

        toolbar.Controls.Add(searchHost);
        toolbar.Controls.Add(actions);

        var gridCard = AppTheme.CreateCardPanel(new Padding(12));
        gridCard.Dock = DockStyle.Fill;
        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        _grid.Columns.Add("Id", "Id");
        _grid.Columns["Id"]!.Visible = false;
        _grid.Columns.Add("Name", "اسم العميل");
        _grid.Columns.Add("Phone", "الهاتف");
        _grid.Columns.Add("Sales", "إجمالي المبيعات");
        _grid.Columns.Add("Paid", "المدفوع");
        _grid.Columns.Add("Balance", "الرصيد المستحق");
        _grid.Columns.Add("Status", "حالة الحساب");
        _grid.CellDoubleClick += (_, _) =>
        {
            var c = SelectedCustomer();
            if (c is not null) OpenDetails(c);
        };
        gridCard.Controls.Add(_grid);

        Controls.Add(gridCard);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });
        Controls.Add(toolbar);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });
        Controls.Add(kpiRow);
    }

    public void RefreshData()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var overview = _services.CustomerAccounts.GetOverview();
        _kpiTotalVal.Text = overview.TotalCustomers.ToString();
        _kpiDebtorsVal.Text = overview.CustomersWithDebt.ToString();
        _kpiDebtVal.Text = Money.Format(overview.TotalOutstandingMinor, cur);

        _customers = _services.CustomerAccounts.Search(_txtSearch.Text).ToList();
        _grid.Rows.Clear();
        foreach (var c in _customers)
        {
            var status = c.BalanceMinor > 0 ? "عليه مستحقات" : "مسدد";
            _grid.Rows.Add(
                c.Id,
                c.Name,
                c.Phone ?? "-",
                Money.Format(c.TotalSalesMinor, cur),
                Money.Format(c.TotalPaidMinor, cur),
                Money.Format(c.BalanceMinor, cur),
                status);
        }
    }

    private Customer? SelectedCustomer()
    {
        if (_grid.SelectedRows.Count == 0) return null;
        var id = _grid.SelectedRows[0].Cells["Id"].Value?.ToString();
        return _customers.FirstOrDefault(c => c.Id == id);
    }

    private void EditCustomer(Customer? existing)
    {
        using var dlg = new CustomerEditorForm(_services, existing);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    private void OpenDetails(Customer customer)
    {
        using var dlg = new CustomerAccountForm(_services, customer.Id);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }
}
