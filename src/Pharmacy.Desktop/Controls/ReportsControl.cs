using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class ReportsControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;

    private readonly KryptonDateTimePicker _dtFrom;
    private readonly KryptonDateTimePicker _dtTo;
    private readonly KryptonComboBox _cmbReportType;

    private readonly Label _lblKpi1Val;
    private readonly Label _lblKpi1Sub;
    private readonly Label _lblKpi2Val;
    private readonly Label _lblKpi2Sub;
    private readonly Label _lblKpi3Val;
    private readonly Label _lblKpi3Sub;
    private readonly Label _lblKpi4Val;
    private readonly Label _lblKpi4Sub;

    private readonly KryptonDataGridView _gridMain;
    private readonly Label _lblTableTitle;
    private string _currentSummaryLine = "";

    public ReportsControl(AppServices services)
    {
        _services = services;

        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.Yes;
        Padding = new Padding(16);

        // Pre-instantiate grid so button event handlers never see an uninitialized reference
        _gridMain = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridMain);

        // 1. Filter Bar Card
        var filterCard = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 10));
        filterCard.Dock = DockStyle.Top;
        var inputH = AppTheme.InputHeight();
        var row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = inputH * 2 + 18,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.White,
            WrapContents = true
        };
        filterCard.Height = row1.Height + 68;

        _cmbReportType = new KryptonComboBox
        {
            Width = 360,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(8, 6, 0, 0)
        };
        _cmbReportType.Items.AddRange([
            "ملخص المبيعات والمشتريات والأرباح",
            "تقرير المبيعات التفصيلي",
            "تقرير المشتريات التفصيلي",
            "أكثر الأدوية مبيعاً خلال الفترة",
            "تقرير النواقص وتنبيهات الصلاحية"
        ]);
        AppTheme.StyleCombo(_cmbReportType);
        _cmbReportType.SelectedIndex = 0;
        _cmbReportType.SelectedIndexChanged += (_, _) => RunReport();

        _dtFrom = new KryptonDateTimePicker
        {
            Width = 188,
            Format = DateTimePickerFormat.Short,
            Value = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
            Margin = new Padding(8, 6, 0, 0)
        };
        AppTheme.StyleDate(_dtFrom);

        _dtTo = new KryptonDateTimePicker
        {
            Width = 188,
            Format = DateTimePickerFormat.Short,
            Value = DateTime.Today,
            Margin = new Padding(8, 6, 0, 0)
        };
        AppTheme.StyleDate(_dtTo);

        var btnRun = new KryptonButton { Text = "عرض التقرير", Size = new Size(120, 34), Margin = new Padding(10, 4, 0, 0) };
        AppTheme.StylePrimaryButton(btnRun, 9.5f);
        btnRun.Click += (_, _) => RunReport();

        var btnPrint = new KryptonButton { Text = "طباعة التقرير", Size = new Size(115, 34), Margin = new Padding(6, 4, 0, 0) };
        AppTheme.StyleSecondaryButton(btnPrint, 9.5f);
        btnPrint.Click += (_, _) =>
        {
            var title = _cmbReportType.SelectedItem?.ToString() ?? "تقرير الصيدلية";
            var sub = $"الفترة من {_dtFrom.Value:yyyy/MM/dd} إلى {_dtTo.Value:yyyy/MM/dd} - {_services.CurrentSettings.PharmacyName}";
            ReportExportHelper.PrintGridPreview(_gridMain, title, sub, _currentSummaryLine, FindForm());
        };

        var btnExport = new KryptonButton { Text = "تصدير جدول", Size = new Size(140, 34), Margin = new Padding(6, 4, 0, 0) };
        AppTheme.StyleSuccessButton(btnExport, 9.5f);
        btnExport.Click += (_, _) => ReportExportHelper.ExportGridToCsv(_gridMain, "pharmacy_report", FindForm());

        row1.Controls.Add(MakeInlineLabel("نوع التقرير:"));
        row1.Controls.Add(_cmbReportType);
        row1.Controls.Add(MakeInlineLabel("من:"));
        row1.Controls.Add(_dtFrom);
        row1.Controls.Add(MakeInlineLabel("إلى:"));
        row1.Controls.Add(_dtTo);
        row1.Controls.Add(btnRun);
        row1.Controls.Add(btnPrint);
        row1.Controls.Add(btnExport);

        // Quick date range presets row
        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 40,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.White,
            WrapContents = false
        };

        row2.Controls.Add(MakeInlineLabel("فترات سريعة:"));
        row2.Controls.Add(MakePresetButton("اليوم", () => SetRange(DateTime.Today, DateTime.Today)));
        row2.Controls.Add(MakePresetButton("آخر 7 أيام", () => SetRange(DateTime.Today.AddDays(-6), DateTime.Today)));
        row2.Controls.Add(MakePresetButton("هذا الشهر", () => SetRange(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), DateTime.Today)));
        row2.Controls.Add(MakePresetButton("الشهر الماضي", () =>
        {
            var firstPrev = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
            SetRange(firstPrev, firstPrev.AddMonths(1).AddDays(-1));
        }));
        row2.Controls.Add(MakePresetButton("هذا العام", () => SetRange(new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today)));

        filterCard.Controls.Add(row2);
        filterCard.Controls.Add(row1);

        // 2. KPI Summary Row
        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 150,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 10, 0, 10)
        };
        for (var i = 0; i < 4; i++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        var (c1, v1, s1) = AppTheme.CreateKpiCard("إجمالي المبيعات في الفترة", "0.00", "0 فاتورة", AppTheme.Primary);
        var (c2, v2, s2) = AppTheme.CreateKpiCard("إجمالي المشتريات في الفترة", "0.00", "0 فاتورة", AppTheme.Info);
        var (c3, v3, s3) = AppTheme.CreateKpiCard("صافي الربح التقديري", "0.00", "المبيعات - تكلفة البضاعة", AppTheme.Success);
        var (c4, v4, s4) = AppTheme.CreateKpiCard("صافي التدفق النقدي", "0.00", "المبيعات - المشتريات", AppTheme.Warning);

        _lblKpi1Val = v1; _lblKpi1Sub = s1;
        _lblKpi2Val = v2; _lblKpi2Sub = s2;
        _lblKpi3Val = v3; _lblKpi3Sub = s3;
        _lblKpi4Val = v4; _lblKpi4Sub = s4;

        kpiRow.Height = c1.Height + 20;
        c1.Dock = DockStyle.Fill; c1.Margin = new Padding(6, 0, 0, 0);
        c2.Dock = DockStyle.Fill; c2.Margin = new Padding(6, 0, 6, 0);
        c3.Dock = DockStyle.Fill; c3.Margin = new Padding(6, 0, 6, 0);
        c4.Dock = DockStyle.Fill; c4.Margin = new Padding(0, 0, 6, 0);

        kpiRow.Controls.Add(c1, 0, 0);
        kpiRow.Controls.Add(c2, 1, 0);
        kpiRow.Controls.Add(c3, 2, 0);
        kpiRow.Controls.Add(c4, 3, 0);

        // 3. Report Grid Card
        var tableCard = AppTheme.CreateCardPanel(new Padding(14));
        tableCard.Dock = DockStyle.Fill;

        _lblTableTitle = new Label
        {
            Text = "تفاصيل التقرير",
            Font = AppTheme.FontBold(12f),
            ForeColor = AppTheme.TextPrimary,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(12f),
            RightToLeft = RightToLeft.No,
            TextAlign = ContentAlignment.MiddleRight
        };

        tableCard.Controls.Add(_gridMain);
        tableCard.Controls.Add(_lblTableTitle);

        Controls.Add(tableCard);
        Controls.Add(kpiRow);
        Controls.Add(filterCard);
    }

    private static Label MakeInlineLabel(string text)
    {
        var font = AppTheme.FontBold(10.5f);
        var width = TextRenderer.MeasureText(text, font).Width + 12;
        return new Label
        {
            Text = text,
            Font = font,
            ForeColor = AppTheme.TextMuted,
            AutoSize = false,
            Width = width,
            Height = AppTheme.InputHeight(),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Margin = new Padding(4, 4, 4, 0)
        };
    }

    private KryptonButton MakePresetButton(string text, Action onClick)
    {
        var btn = new KryptonButton { Text = text, Size = new Size(105, 36), Margin = new Padding(6, 2, 0, 0) };
        AppTheme.StyleSecondaryButton(btn, 9f);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void SetRange(DateTime from, DateTime to)
    {
        _dtFrom.Value = from;
        _dtTo.Value = to;
        RunReport();
    }

    public void RefreshData() => RunReport();

    private void RunReport()
    {
        var from = _dtFrom.Value.Date;
        var to = _dtTo.Value.Date;
        if (to < from)
        {
            (from, to) = (to, from);
            _dtFrom.Value = from;
            _dtTo.Value = to;
        }

        var cur = _services.CurrentSettings.CurrencySymbol;
        var financial = _services.Reports.GetFinancialSummary(from, to);

        _lblKpi1Val.Text = Money.Format(financial.TotalSalesMinor, cur);
        _lblKpi1Sub.Text = $"{financial.SalesInvoiceCount} فاتورة بيع";

        _lblKpi2Val.Text = Money.Format(financial.TotalPurchasesMinor, cur);
        _lblKpi2Sub.Text = $"{financial.PurchaseInvoiceCount} فاتورة شراء";

        _lblKpi3Val.Text = Money.Format(financial.GrossProfitMinor, cur);
        _lblKpi3Sub.Text = $"تكلفة البضاعة المباعة: {Money.Format(financial.CostOfGoodsSoldMinor, cur)}";

        _lblKpi4Val.Text = Money.Format(financial.NetCashFlowMinor, cur);
        _lblKpi4Sub.Text = financial.NetCashFlowMinor >= 0 ? "فائض نقدي في الفترة" : "المشتريات أكبر من المبيعات";

        _currentSummaryLine = $"المبيعات: {Money.Format(financial.TotalSalesMinor, cur)}  |  المشتريات: {Money.Format(financial.TotalPurchasesMinor, cur)}  |  الأرباح: {Money.Format(financial.GrossProfitMinor, cur)}";

        _gridMain.Columns.Clear();
        _gridMain.Rows.Clear();

        switch (_cmbReportType.SelectedIndex)
        {
            case 0: // Daily Financial Breakdown
                _lblTableTitle.Text = $"الملخص اليومي للمبيعات والمشتريات والأرباح ({from:yyyy/MM/dd} - {to:yyyy/MM/dd})";
                _gridMain.Columns.Add("Date", "التاريخ");
                _gridMain.Columns.Add("SalesCount", "عدد فواتير البيع");
                _gridMain.Columns.Add("Sales", "إجمالي المبيعات");
                _gridMain.Columns.Add("PurchasesCount", "عدد فواتير الشراء");
                _gridMain.Columns.Add("Purchases", "إجمالي المشتريات");
                _gridMain.Columns.Add("Profit", "صافي الربح التقديري");
                foreach (var d in financial.DailyBreakdown)
                {
                    _gridMain.Rows.Add(
                        d.DateKey,
                        d.SalesCount,
                        Money.Format(d.SalesMinor, cur),
                        d.PurchasesCount,
                        Money.Format(d.PurchasesMinor, cur),
                        Money.Format(d.ProfitMinor, cur));
                }
                break;

            case 1: // Detailed Sales
                var salesRep = _services.Reports.GetSalesReport(from, to, includeVoided: true);
                _lblTableTitle.Text = $"تقرير المبيعات التفصيلي ({salesRep.InvoiceCount} فاتورة مكتملة | {salesRep.TotalUnitsSold} وحدة)";
                _gridMain.Columns.Add("Inv", "رقم الفاتورة");
                _gridMain.Columns.Add("Date", "التاريخ والوقت");
                _gridMain.Columns.Add("Customer", "المشتري");
                _gridMain.Columns.Add("Cashier", "الصيدلي");
                _gridMain.Columns.Add("Units", "الكمية");
                _gridMain.Columns.Add("Discount", "الخصم");
                _gridMain.Columns.Add("Net", "الصافي");
                _gridMain.Columns.Add("Profit", "الربح التقديري");
                _gridMain.Columns.Add("Status", "الحالة");
                foreach (var r in salesRep.Rows)
                {
                    _gridMain.Rows.Add(
                        r.InvoiceNumber,
                        UtcClock.FormatLocalDateTime(r.SaleDateUtc),
                        r.CustomerName,
                        r.CashierName,
                        r.TotalUnits,
                        Money.Format(r.DiscountMinor, cur),
                        Money.Format(r.NetTotalMinor, cur),
                        Money.Format(r.EstimatedProfitMinor, cur),
                        r.Status == "Completed" ? "مكتملة" : "ملغاة");
                }
                break;

            case 2: // Detailed Purchases
                var purRep = _services.Reports.GetPurchasesReport(from, to);
                _lblTableTitle.Text = $"تقرير المشتريات التفصيلي ({purRep.InvoiceCount} فاتورة | {purRep.TotalUnitsPurchased} وحدة)";
                _gridMain.Columns.Add("Inv", "رقم الفاتورة");
                _gridMain.Columns.Add("Date", "التاريخ والوقت");
                _gridMain.Columns.Add("Supplier", "المورد");
                _gridMain.Columns.Add("Ref", "مرجع المورد");
                _gridMain.Columns.Add("User", "المسجل");
                _gridMain.Columns.Add("Units", "عدد الوحدات");
                _gridMain.Columns.Add("Total", "إجمالي التكلفة");
                foreach (var r in purRep.Rows)
                {
                    _gridMain.Rows.Add(
                        r.InvoiceNumber,
                        UtcClock.FormatLocalDateTime(r.PurchaseDateUtc),
                        r.SupplierName,
                        r.SupplierInvoiceRef,
                        r.RecordedByName,
                        r.TotalUnits,
                        Money.Format(r.TotalCostMinor, cur));
                }
                break;

            case 3: // Top Selling Medicines
                _lblTableTitle.Text = $"أكثر الأدوية مبيعاً ({from:yyyy/MM/dd} - {to:yyyy/MM/dd})";
                _gridMain.Columns.Add("Med", "اسم الدواء");
                _gridMain.Columns.Add("Qty", "الكمية المباعة");
                _gridMain.Columns.Add("Rev", "إجمالي المبيعات");
                _gridMain.Columns.Add("Profit", "إجمالي الربح التقديري");
                foreach (var m in financial.TopMedicines)
                {
                    _gridMain.Rows.Add(
                        m.ArabicName,
                        m.TotalQuantitySold,
                        Money.Format(m.TotalRevenueMinor, cur),
                        Money.Format(m.TotalProfitMinor, cur));
                }
                break;

            case 4: // Low Stock & Expiry Alerts
                var lowStock = _services.Reports.GetLowStockAlerts();
                var expiry = _services.Reports.GetExpiryAlerts(90);
                _lblTableTitle.Text = $"تنبيهات المخزون ({lowStock.Count} نواقص | {expiry.Count} تشغيلة قريبة/منتهية الصلاحية)";
                _gridMain.Columns.Add("AlertType", "نوع التنبيه");
                _gridMain.Columns.Add("Medicine", "اسم الدواء");
                _gridMain.Columns.Add("Detail", "التفاصيل / التشغيلة");
                _gridMain.Columns.Add("Qty", "الكمية الحالية");
                _gridMain.Columns.Add("Note", "المطلوب / المتبقي");

                foreach (var ls in lowStock)
                {
                    var idx = _gridMain.Rows.Add("نقص مخزون", ls.ArabicName, ls.Category ?? "-", ls.CurrentQuantity, $"حد الطلب: {ls.ReorderLevel}");
                    _gridMain.Rows[idx].DefaultCellStyle.ForeColor = AppTheme.Warning;
                }
                foreach (var ex in expiry)
                {
                    var label = ex.IsExpired ? "منتهي الصلاحية" : "قريب الانتهاء";
                    var note = ex.IsExpired ? $"منتهي منذ {-ex.DaysUntilExpiry} يوم" : $"متبقي {ex.DaysUntilExpiry} يوم";
                    var idx = _gridMain.Rows.Add(label, ex.ArabicName, $"تشغيلة {ex.BatchNumber} ({ex.ExpiryDate})", ex.QuantityRemaining, note);
                    _gridMain.Rows[idx].DefaultCellStyle.ForeColor = ex.IsExpired ? AppTheme.Danger : AppTheme.Warning;
                }
                break;
        }
    }
}
