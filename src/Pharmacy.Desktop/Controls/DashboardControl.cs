using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class DashboardControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly MetricCard _cardSales = new() { Dock = DockStyle.Fill, Title = "مبيعات اليوم", Accent = AppTheme.Primary };
    private readonly MetricCard _cardInventory = new() { Dock = DockStyle.Fill, Title = "قيمة المخزون", Accent = AppTheme.Info };
    private readonly MetricCard _cardLowStock = new() { Dock = DockStyle.Fill, Title = "نواقص المخزون", Accent = AppTheme.Warning };
    private readonly MetricCard _cardExpiry = new() { Dock = DockStyle.Fill, Title = "قرب انتهاء الصلاحية", Accent = AppTheme.Danger };
    private readonly LightSalesChart _chart = new() { Dock = DockStyle.Fill };
    private readonly RecentSalesList _recent = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel _cards;
    private readonly TableLayoutPanel _lower;

    public DashboardControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(4, 0, 4, 0);

        _cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg
        };
        for (var i = 0; i < 4; i++)
            _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        _cards.Controls.Add(_cardSales, 0, 0);
        _cards.Controls.Add(_cardInventory, 1, 0);
        _cards.Controls.Add(_cardLowStock, 2, 0);
        _cards.Controls.Add(_cardExpiry, 3, 0);

        _lower = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg
        };
        _lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
        _lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
        _lower.Controls.Add(WrapCard("مبيعات آخر 7 أيام", _chart), 0, 0);
        _lower.Controls.Add(WrapCard("آخر عمليات البيع", _recent), 1, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.CanvasBg
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 136));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(_cards, 0, 0);
        root.Controls.Add(_lower, 0, 1);
        Controls.Add(root);
        Resize += (_, _) => Arrange();
    }

    private static Panel WrapCard(string title, Control body)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CardBg,
            Margin = new Padding(8),
            Padding = new Padding(16, 12, 16, 12)
        };
        card.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, card.Width - 1, card.Height - 1);
            using var path = SidebarNavItem.Rounded(rect, AppTheme.Radius);
            using var border = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawPath(border, path);
        };
        var header = new Label
        {
            Text = title,
            Font = AppTheme.FontBold(12f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = 32,
            TextAlign = ContentAlignment.MiddleRight
        };
        body.Dock = DockStyle.Fill;
        card.Controls.Add(body);
        card.Controls.Add(header);
        return card;
    }

    private void Arrange()
    {
        var narrow = Width < 980;
        if (narrow && _cards.ColumnCount != 2)
        {
            _cards.Controls.Clear();
            _cards.ColumnCount = 2;
            _cards.RowCount = 2;
            _cards.ColumnStyles.Clear();
            _cards.RowStyles.Clear();
            _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            _cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            _cards.Controls.Add(_cardSales, 0, 0);
            _cards.Controls.Add(_cardInventory, 1, 0);
            _cards.Controls.Add(_cardLowStock, 0, 1);
            _cards.Controls.Add(_cardExpiry, 1, 1);
            ((TableLayoutPanel)Controls[0]).RowStyles[0] = new RowStyle(SizeType.Absolute, 250);
        }
        else if (!narrow && _cards.ColumnCount != 4)
        {
            _cards.Controls.Clear();
            _cards.ColumnCount = 4;
            _cards.RowCount = 1;
            _cards.ColumnStyles.Clear();
            _cards.RowStyles.Clear();
            for (var i = 0; i < 4; i++)
                _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            _cards.Controls.Add(_cardSales, 0, 0);
            _cards.Controls.Add(_cardInventory, 1, 0);
            _cards.Controls.Add(_cardLowStock, 2, 0);
            _cards.Controls.Add(_cardExpiry, 3, 0);
            ((TableLayoutPanel)Controls[0]).RowStyles[0] = new RowStyle(SizeType.Absolute, 136);
        }
    }

    public void RefreshData()
    {
        var currency = _services.CurrentSettings.CurrencySymbol;
        var today = DateTime.Today;
        var summary = _services.Reports.GetDashboardSummary(today);
        var inventoryValue = _services.Reports.GetInventoryValueMinor();
        var low = _services.Reports.GetLowStockAlerts();
        var expiring = _services.Reports.GetExpiryAlerts(90);

        _cardSales.Set(
            Money.Format(summary.TodaySalesMinor, currency),
            summary.TodaySalesCount == 0 ? "لا توجد فواتير اليوم" : $"{summary.TodaySalesCount} فاتورة مكتملة");
        _cardInventory.Set(
            Money.Format(inventoryValue, currency),
            "حسب تكلفة الكمية المتبقية");
        _cardLowStock.Set(
            summary.LowStockCount.ToString("N0"),
            low.Count == 0 ? "لا توجد نواقص" : low[0].ArabicName);
        _cardExpiry.Set(
            summary.ExpiringSoonCount.ToString("N0"),
            expiring.Count == 0 ? "لا توجد تشغيلات خلال 90 يوماً" : $"{expiring[0].ArabicName} · {expiring[0].ExpiryDate}");

        var from = today.AddDays(-6);
        var financial = _services.Reports.GetFinancialSummary(from, today);
        var byDay = financial.DailyBreakdown.ToDictionary(p => p.DateKey, p => p.SalesMinor);
        var points = new List<(string Label, long Value)>();
        for (var day = from; day <= today; day = day.AddDays(1))
        {
            byDay.TryGetValue(day.ToString("yyyy-MM-dd"), out var value);
            points.Add((day.ToString("dd/MM"), value));
        }
        _chart.SetPoints(points);

        _recent.SetRows(_services.Sales.GetRecent(6).Select(sale => new RecentSalesList.Row
        {
            Title = string.IsNullOrWhiteSpace(sale.CustomerName) ? sale.InvoiceNumber : $"{sale.InvoiceNumber} · {sale.CustomerName}",
            Detail = sale.Status == SaleStatuses.Voided
                ? "ملغاة"
                : Money.Format(sale.NetTotalMinor, currency),
            When = UtcClock.FormatLocalDateTime(sale.SaleDateUtc)
        }).ToList());
    }
}
