using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Search;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Desktop.Controls;

/// <summary>Turns the inventory figures into the rows of one report. Reads only, and touches no control, so it can run in the background.</summary>
public sealed class InventoryReportBuilder(ReportRepository reports)
{
    /// <summary>One column over the records of a report.</summary>
    /// <param name="Total">Null when the column is not added up.</param>
    private sealed record Column<T>(string Key, string Header, ReportCellKind Kind, float Weight, Func<T, object?> Value, bool Total);

    private static Column<T> Text<T>(string key, string header, float weight, Func<T, string?> value) =>
        new(key, header, ReportCellKind.Text, weight, value, false);
    private static Column<T> Number<T>(string key, string header, Func<T, long?> value, bool total = false, float weight = 0.8f) =>
        new(key, header, ReportCellKind.Number, weight, r => value(r), total);
    private static Column<T> Amount<T>(string key, string header, Func<T, long?> value, bool total = false) =>
        new(key, header, ReportCellKind.Money, 1.25f, r => value(r), total);
    private static Column<T> When<T>(string key, string header, Func<T, string?> value) =>
        new(key, header, ReportCellKind.DateTime, 1.45f, value, false);

    public InventoryReportResult Build(InventoryReportRequest request)
    {
        var match = new Matcher(request.Search);
        switch (request.Report.Kind)
        {
            case InventoryReportKind.Balances:
            {
                var stock = reports.GetStock();
                var level = stock.Medicines.Where(m => request.Level is null || m.Level == request.Level).Select(m => m.Item).ToHashSet();
                return request.View == 1
                    ? BatchBalances(Batches(stock, request, match).Where(b => level.Contains(b.Item) && (!request.WithExpiredOnly || b.IsExpired)))
                    : MedicineBalances(Medicines(stock, request, match).Where(m => (request.Level is null || m.Level == request.Level)
                        && (!request.WithExpiredOnly || m.ExpiredQuantity > 0)));
            }
            case InventoryReportKind.Value:
            {
                var stock = reports.GetStock();
                return request.View switch
                {
                    1 => CategoryValues(Batches(stock, request, match)),
                    2 => BatchValues(Batches(stock, request, match).OrderByDescending(b => b.ValueMinor)),
                    // A name that leads to one batch should not add the others in, so the medicines are built from the batches left.
                    _ => MedicineValues(Batches(stock, request, match).GroupBy(b => b.Item).Select(g => new MedicineStock(g.Key, g.ToList()))
                        .OrderByDescending(m => m.ValueMinor))
                };
            }
            case InventoryReportKind.LowStock:
                return LowStock(Demand(request, match).Where(d => d.Stock.NeedsStock).OrderBy(d => d.Stock.SellableQuantity), InventoryReportRules.DefaultCoverDays);
            case InventoryReportKind.OutOfStock:
                return OutOfStock(Demand(request, match).Where(d => d.Stock.Item.IsListed && d.Stock.Level == StockLevel.Out)
                    .OrderByDescending(d => d.SoldQuantity), InventoryReportRules.DefaultCoverDays);
            case InventoryReportKind.Expiry:
                return Expiry(Batches(reports.GetStock(), request, match).Where(b => ExpiryMatches(b, request.ExpiryDays)));
            case InventoryReportKind.Movements or InventoryReportKind.Adjustments:
            {
                var items = reports.GetStockItems();
                var adjustments = request.Report.Kind == InventoryReportKind.Adjustments;
                var rows = reports.GetStockMovements(request.From, request.To, adjustmentsOnly: adjustments)
                    .Where(r => (request.MovementType is null || r.MovementType == request.MovementType)
                        && (request.EmployeeId is null || r.EmployeeId == request.EmployeeId)
                        && ItemMatches(items[r.MedicineId], request) && match.Is(items[r.MedicineId], r.BatchNumber, r.DocumentNumber));
                return adjustments ? Adjustments(rows, items) : Movements(rows, items);
            }
            case InventoryReportKind.Statement:
                return request.MedicineId is null
                    ? Table(Array.Empty<StockMovementRow>(), StatementColumns, MovementLine, "اكتب اسم الدواء أو رمزه في خانة البحث ثم اختره من القائمة.")
                    : Table(reports.GetStockMovements(request.From, request.To, request.MedicineId)
                        .Where(r => request.MovementType is null || r.MovementType == request.MovementType), StatementColumns, MovementLine,
                        "لا توجد حركات لهذا الدواء في هذه الفترة.");
            case InventoryReportKind.Fast:
                return Selling(Chosen(InventoryReportRules.Fast(reports.GetDemand(request.Days)), request, match));
            case InventoryReportKind.Slow:
                return Selling(Chosen(InventoryReportRules.Slow(reports.GetDemand(request.Days)), request, match));
            case InventoryReportKind.Stagnant:
                return Stagnant(Chosen(InventoryReportRules.Stagnant(reports.GetDemand(request.Days), request.Days), request, match));
            case InventoryReportKind.Reorder:
                return Reorder(Chosen(reports.GetDemand(request.Days), request, match).Where(d => InventoryReportRules.IsOrderDue(d, request.CoverDays))
                    .OrderBy(d => d.Stock.SellableQuantity > 0).ThenBy(d => d.DaysLeft ?? int.MaxValue), request.CoverDays);
            case InventoryReportKind.Counts:
            {
                var items = reports.GetStockItems();
                return Counts(reports.GetStockCounts(request.From, request.To)
                    .Where(r => (!request.DifferencesOnly || r.Difference != 0) && (request.EmployeeId is null || r.EmployeeId == request.EmployeeId)
                        && ItemMatches(items[r.MedicineId], request) && match.Is(items[r.MedicineId], r.BatchNumber, r.SessionNumber)), items);
            }
            default:
            {
                var items = reports.GetStockItems();
                bool Wanted(BonusLineRow r) => (request.SupplierId is null || r.SupplierId == request.SupplierId)
                    && (request.Category is null || Category(items[r.MedicineId]) == request.Category)
                    && match.Is(items[r.MedicineId], r.BatchNumber, r.InvoiceNumber);
                return request.Report.Kind == InventoryReportKind.Purchases
                    ? Purchases(reports.GetPurchaseLines(request.From, request.To).Where(Wanted))
                    : FreeGoods(reports.GetSupplierBonusReport(request.From, request.To).Lines.Where(Wanted));
            }
        }
    }

    // ── Rows ────────────────────────────────────────────────────────────────

    public static string Category(StockItem item) => string.IsNullOrWhiteSpace(item.Category) ? "بدون فئة" : item.Category.Trim();

    private static bool ItemMatches(StockItem item, InventoryReportRequest request) =>
        request.Category is null || Category(item) == request.Category;

    /// <summary>A medicine belongs to its last supplier, a batch to the one it came from.</summary>
    private static IEnumerable<MedicineStock> Medicines(StockSnapshot stock, InventoryReportRequest request, Matcher match)
    {
        var batches = stock.Batches.ToLookup(b => b.Item.MedicineId);
        return stock.Medicines.Where(m => ItemMatches(m.Item, request) && (request.SupplierId is null || m.Item.SupplierId == request.SupplierId)
            && (match.Is(m.Item) || batches[m.Item.MedicineId].Any(b => match.Is(m.Item, b.BatchNumber))));
    }

    private static IEnumerable<StockBatch> Batches(StockSnapshot stock, InventoryReportRequest request, Matcher match) =>
        stock.Batches.Where(b => ItemMatches(b.Item, request) && (request.SupplierId is null || b.SupplierId == request.SupplierId)
            && match.Is(b.Item, b.BatchNumber));


    private IEnumerable<MedicineDemand> Demand(InventoryReportRequest request, Matcher match) =>
        Chosen(reports.GetDemand(InventoryReportRules.DefaultAnalysisDays), request, match);

    private static IEnumerable<MedicineDemand> Chosen(IEnumerable<MedicineDemand> demand, InventoryReportRequest request, Matcher match) =>
        demand.Where(d => ItemMatches(d.Stock.Item, request)
            && (request.SupplierId is null || d.Stock.Item.SupplierId == request.SupplierId) && match.Is(d.Stock.Item));

    private static bool ExpiryMatches(StockBatch batch, int period)
    {
        var days = InventoryReportRules.DaysToExpiry(batch.ExpiryDate, DateTime.Today);
        return period switch
        {
            0 => true,
            < 0 => days < 0,
            > 180 => days > 180,
            _ => days >= 0 && days <= period
        };
    }

    // ── Reports ─────────────────────────────────────────────────────────────

    private static Column<T>[] Item<T>(Func<T, StockItem> item, bool category = false, bool barcode = false) =>
    [
        Text<T>("Code", "الرمز", 0.9f, r => item(r).Code),
        Text<T>("Medicine", "اسم الدواء", 2.4f, r => item(r).Name),
        .. barcode ? new[] { Text<T>("Barcode", "الباركود", 1.3f, r => item(r).Barcode) } : [],
        .. category ? new[] { Text<T>("Category", "الفئة", 1.1f, r => Category(item(r))) } : []
    ];

    private static InventoryReportLine Medicine(StockItem item, bool dimmed = false) => new([]) { MedicineId = item.MedicineId, Dimmed = dimmed };
    private static InventoryReportLine Batch(StockBatch b) => new([]) { MedicineId = b.Item.MedicineId, BatchId = b.BatchId, Dimmed = b.IsExpired };

    private static InventoryReportResult MedicineBalances(IEnumerable<MedicineStock> rows) => Table(rows,
    [
        .. Item<MedicineStock>(m => m.Item, category: true, barcode: true),
        Number<MedicineStock>("Sellable", "المتاح للبيع", m => m.SellableQuantity, total: true),
        Number<MedicineStock>("Expired", "منتهي الصلاحية", m => m.ExpiredQuantity, total: true),
        Number<MedicineStock>("Batches", "التشغيلات", m => m.BatchCount),
        Text<MedicineStock>("Expiry", "أقرب صلاحية", 1.1f, m => m.NearestExpiry),
        Amount<MedicineStock>("Cost", "متوسط تكلفة الوحدة", m => m.Quantity == 0 ? null : m.UnitCostMinor),
        Amount<MedicineStock>("Price", "سعر البيع", m => m.Item.SalePriceMinor),
        Amount<MedicineStock>("Value", "قيمة المخزون", m => m.ValueMinor, total: true),
        Text<MedicineStock>("Supplier", "آخر مورد", 1.4f, m => m.Item.SupplierName),
        Text<MedicineStock>("Level", "الحالة", 0.8f, m => InventoryReportRules.LevelLabel(m.Level))
    ], m => Medicine(m.Item, m.Level == StockLevel.Out));

    private static InventoryReportResult BatchBalances(IEnumerable<StockBatch> rows) => Table(rows,
    [
        .. Item<StockBatch>(b => b.Item, category: true, barcode: true),
        Text<StockBatch>("Batch", "التشغيلة", 1.1f, b => b.BatchNumber),
        Text<StockBatch>("Expiry", "الصلاحية", 1.1f, b => b.ExpiryDate),
        Number<StockBatch>("Sellable", "المتاح للبيع", b => b.SellableQuantity, total: true),
        Number<StockBatch>("Expired", "منتهي الصلاحية", b => b.ExpiredQuantity, total: true),
        Amount<StockBatch>("Cost", "تكلفة الوحدة", b => b.UnitCostMinor),
        Amount<StockBatch>("Price", "سعر البيع", b => b.Item.SalePriceMinor),
        Amount<StockBatch>("Value", "قيمة المخزون", b => b.ValueMinor, total: true),
        Text<StockBatch>("Supplier", "المورد", 1.4f, b => b.SupplierName)
    ], Batch);

    private static Column<T>[] Values<T>(Func<T, StockTotals> totals) =>
    [
        Number<T>("Sellable", "المتاح للبيع", r => totals(r).SellableQuantity, total: true),
        Number<T>("Expired", "منتهي الصلاحية", r => totals(r).ExpiredQuantity, total: true),
        Amount<T>("Cost", "متوسط تكلفة الوحدة", r => totals(r).UnitCostMinor),
        Amount<T>("SellableValue", "قيمة الصالح للبيع", r => totals(r).SellableValueMinor, total: true),
        Amount<T>("ExpiredValue", "قيمة المنتهي", r => totals(r).ExpiredValueMinor, total: true),
        Amount<T>("Value", "إجمالي القيمة بالتكلفة", r => totals(r).ValueMinor, total: true),
        Amount<T>("Revenue", "الإيراد المتوقع عند البيع", r => totals(r).ExpectedRevenueMinor, total: true)
    ];

    private static InventoryReportResult MedicineValues(IEnumerable<MedicineStock> rows) =>
        Table(rows, [.. Item<MedicineStock>(m => m.Item, category: true), .. Values<MedicineStock>(m => m)], m => Medicine(m.Item));

    private static InventoryReportResult CategoryValues(IEnumerable<StockBatch> batches) => Table(
        batches.GroupBy(b => Category(b.Item)).Select(g => (Name: g.Key, Medicines: g.Select(b => b.Item).Distinct().Count(), Totals: new StockTotals(g.ToList())))
            .OrderByDescending(g => g.Totals.ValueMinor),
        [
            Text<(string Name, int Medicines, StockTotals Totals)>("Category", "الفئة", 1.6f, g => g.Name),
            Number<(string Name, int Medicines, StockTotals Totals)>("Medicines", "الأدوية", g => g.Medicines, total: true),
            .. Values<(string Name, int Medicines, StockTotals Totals)>(g => g.Totals)
        ], _ => new InventoryReportLine([]));

    private static InventoryReportResult BatchValues(IEnumerable<StockBatch> rows) => Table(rows,
    [
        .. Item<StockBatch>(b => b.Item, category: true),
        Text<StockBatch>("Batch", "التشغيلة", 1.1f, b => b.BatchNumber),
        Text<StockBatch>("Expiry", "الصلاحية", 1.1f, b => b.ExpiryDate),
        Number<StockBatch>("Sellable", "المتاح للبيع", b => b.SellableQuantity, total: true),
        Number<StockBatch>("Expired", "منتهي الصلاحية", b => b.ExpiredQuantity, total: true),
        Amount<StockBatch>("Cost", "تكلفة الوحدة", b => b.UnitCostMinor),
        Amount<StockBatch>("Value", "إجمالي القيمة بالتكلفة", b => b.ValueMinor, total: true),
        Amount<StockBatch>("Revenue", "الإيراد المتوقع عند البيع", b => b.ExpectedRevenueMinor, total: true)
    ], Batch);

    private static long Suggest(MedicineDemand d, int coverDays) =>
        InventoryReportRules.SuggestedOrder(d.Stock.SellableQuantity, d.Stock.Item.MinimumLevel, d.DailyUse, coverDays);

    private static InventoryReportResult LowStock(IEnumerable<MedicineDemand> rows, int coverDays) => Table(rows,
    [
        .. Item<MedicineDemand>(d => d.Stock.Item, category: true),
        Number<MedicineDemand>("Sellable", "الكمية الحالية", d => d.Stock.SellableQuantity),
        Number<MedicineDemand>("Minimum", "الحد الأدنى", d => d.Stock.Item.MinimumLevel),
        Number<MedicineDemand>("Suggested", "كمية الطلب المقترحة", d => Suggest(d, coverDays), weight: 1f),
        Text<MedicineDemand>("Supplier", "آخر مورد", 1.6f, d => d.Stock.Item.SupplierName),
        Text<MedicineDemand>("Level", "الحالة", 0.8f, d => InventoryReportRules.LevelLabel(d.Stock.Level))
    ], d => Medicine(d.Stock.Item, d.Stock.Level == StockLevel.Out), "لا توجد أدوية ناقصة. كل الأصناف فوق حدها الأدنى.");

    private static InventoryReportResult OutOfStock(IEnumerable<MedicineDemand> rows, int coverDays) => Table(rows,
    [
        .. Item<MedicineDemand>(d => d.Stock.Item, category: true),
        Number<MedicineDemand>("Expired", "منتهي على الرف", d => d.Stock.ExpiredQuantity, total: true),
        Number<MedicineDemand>("Sold", "المباع في 90 يوماً", d => d.SoldQuantity, weight: 1f),
        When<MedicineDemand>("LastSale", "آخر بيع", d => d.LastSaleUtc),
        Number<MedicineDemand>("Suggested", "كمية الطلب المقترحة", d => Suggest(d, coverDays), weight: 1f),
        Text<MedicineDemand>("Supplier", "آخر مورد", 1.6f, d => d.Stock.Item.SupplierName)
    ], d => Medicine(d.Stock.Item), "لا توجد أدوية نافدة.");

    private static InventoryReportResult Expiry(IEnumerable<StockBatch> rows) => Table(rows,
    [
        .. Item<StockBatch>(b => b.Item),
        Text<StockBatch>("Batch", "التشغيلة", 1.1f, b => b.BatchNumber),
        Text<StockBatch>("Expiry", "تاريخ الصلاحية", 1.1f, b => b.ExpiryDate),
        Number<StockBatch>("DaysLeft", "الأيام المتبقية", b => InventoryReportRules.DaysToExpiry(b.ExpiryDate, DateTime.Today)),
        Text<StockBatch>("Band", "الفترة", 1.2f, b => InventoryReportRules.ExpiryLabel(InventoryReportRules.DaysToExpiry(b.ExpiryDate, DateTime.Today))),
        Number<StockBatch>("Qty", "الكمية", b => b.Quantity, total: true),
        Amount<StockBatch>("Cost", "تكلفة الوحدة", b => b.UnitCostMinor),
        Amount<StockBatch>("Value", "إجمالي التكلفة", b => b.ValueMinor, total: true),
        Text<StockBatch>("Supplier", "المورد", 1.5f, b => b.SupplierName)
    ], Batch, "لا توجد تشغيلات في فترة الصلاحية المختارة.");

    private static InventoryReportLine MovementLine(StockMovementRow r) => new([])
    {
        MedicineId = r.MedicineId, BatchId = r.BatchId, DocumentType = r.ReferenceType, DocumentId = r.ReferenceId
    };

    private static Column<StockMovementRow>[] MovementEnd =>
    [
        Text<StockMovementRow>("Document", "رقم المستند", 1.5f, r => r.DocumentNumber),
        Text<StockMovementRow>("Employee", "الموظف", 1.1f, r => r.EmployeeName),
        Text<StockMovementRow>("Notes", "ملاحظات", 1.7f, r => r.Notes)
    ];

    private static InventoryReportResult Movements(IEnumerable<StockMovementRow> rows, IReadOnlyDictionary<string, StockItem> items) => Table(rows,
    [
        When<StockMovementRow>("At", "التاريخ والوقت", r => r.OccurredAtUtc),
        Text<StockMovementRow>("Medicine", "اسم الدواء", 2f, r => items[r.MedicineId].Name),
        Text<StockMovementRow>("Batch", "التشغيلة", 1.1f, r => r.BatchNumber),
        Text<StockMovementRow>("Type", "نوع الحركة", 1.4f, r => InventoryReportRules.MovementLabel(r.MovementType)),
        Number<StockMovementRow>("In", "كمية داخلة", r => r.QuantityIn, total: true),
        Number<StockMovementRow>("Out", "كمية خارجة", r => r.QuantityOut, total: true),
        Number<StockMovementRow>("Before", "الرصيد قبل", r => r.BalanceBefore),
        Number<StockMovementRow>("After", "الرصيد بعد", r => r.BalanceAfter),
        .. MovementEnd
    ], MovementLine, "لا توجد حركات في هذه الفترة.");

    private static Column<StockMovementRow>[] StatementColumns =>
    [
        When<StockMovementRow>("At", "التاريخ والوقت", r => r.OccurredAtUtc),
        Text<StockMovementRow>("Type", "نوع الحركة", 1.5f, r => InventoryReportRules.MovementLabel(r.MovementType)),
        Text<StockMovementRow>("Batch", "التشغيلة", 1.1f, r => r.BatchNumber),
        Number<StockMovementRow>("In", "كمية داخلة", r => r.QuantityIn, total: true),
        Number<StockMovementRow>("Out", "كمية خارجة", r => r.QuantityOut, total: true),
        Number<StockMovementRow>("After", "رصيد الدواء بعدها", r => r.BalanceAfter, weight: 1f),
        .. MovementEnd
    ];

    private static InventoryReportResult Adjustments(IEnumerable<StockMovementRow> rows, IReadOnlyDictionary<string, StockItem> items) => Table(rows,
    [
        When<StockMovementRow>("At", "التاريخ والوقت", r => r.OccurredAtUtc),
        Text<StockMovementRow>("Medicine", "اسم الدواء", 2f, r => items[r.MedicineId].Name),
        Text<StockMovementRow>("Batch", "التشغيلة", 1.1f, r => r.BatchNumber),
        Text<StockMovementRow>("Type", "نوع التسوية", 1.5f, r => InventoryReportRules.MovementLabel(r.MovementType)),
        Number<StockMovementRow>("Before", "الكمية الأصلية", r => r.BalanceBefore),
        Number<StockMovementRow>("After", "الكمية بعد التسوية", r => r.BalanceAfter),
        Number<StockMovementRow>("Difference", "الفرق", r => r.Quantity, total: true),
        Amount<StockMovementRow>("Value", "تكلفة الفرق", r => r.ValueMinor, total: true),
        Text<StockMovementRow>("Notes", "السبب", 1.8f, r => r.Notes),
        Text<StockMovementRow>("Employee", "الموظف", 1.1f, r => r.EmployeeName),
        Text<StockMovementRow>("Document", "رقم المستند", 1.5f, r => r.DocumentNumber)
    ], MovementLine, "لا توجد تسويات في هذه الفترة.");

    private static InventoryReportResult Selling(IEnumerable<MedicineDemand> rows) => Table(rows,
    [
        .. Item<MedicineDemand>(d => d.Stock.Item, category: true),
        Number<MedicineDemand>("Sold", "الكمية المباعة", d => d.SoldQuantity, total: true),
        Amount<MedicineDemand>("Revenue", "المبيعات", d => d.RevenueMinor, total: true),
        Daily,
        Number<MedicineDemand>("Sellable", "المتاح للبيع", d => d.Stock.SellableQuantity, total: true),
        Number<MedicineDemand>("DaysLeft", "يكفي (يوماً)", d => d.DaysLeft),
        Amount<MedicineDemand>("Value", "قيمة المخزون", d => d.Stock.ValueMinor, total: true),
        When<MedicineDemand>("LastSale", "آخر بيع", d => d.LastSaleUtc)
    ], d => Medicine(d.Stock.Item, d.Stock.Level == StockLevel.Out), "لا توجد مبيعات تكفي لهذا التصنيف خلال المدة المختارة.");

    private static Column<MedicineDemand> Daily => new("Daily", "متوسط البيع اليومي", ReportCellKind.Decimal, 1f, d => d.DailyUse, false);

    private static InventoryReportResult Stagnant(IEnumerable<MedicineDemand> rows) => Table(rows,
    [
        .. Item<MedicineDemand>(d => d.Stock.Item, category: true),
        Number<MedicineDemand>("Qty", "الكمية المتبقية", d => d.Stock.Quantity, total: true),
        Number<MedicineDemand>("Expired", "منها منتهي", d => d.Stock.ExpiredQuantity, total: true),
        Amount<MedicineDemand>("Value", "قيمة المخزون", d => d.Stock.ValueMinor, total: true),
        Text<MedicineDemand>("Expiry", "أقرب صلاحية", 1.1f, d => d.Stock.NearestExpiry),
        When<MedicineDemand>("LastSale", "آخر بيع", d => d.LastSaleUtc),
        Text<MedicineDemand>("Supplier", "آخر مورد", 1.5f, d => d.Stock.Item.SupplierName)
    ], d => Medicine(d.Stock.Item), "لا توجد أدوية راكدة خلال المدة المختارة.");

    private static InventoryReportResult Reorder(IEnumerable<MedicineDemand> rows, int coverDays) => Table(rows,
    [
        .. Item<MedicineDemand>(d => d.Stock.Item),
        Number<MedicineDemand>("Sellable", "المتاح للبيع", d => d.Stock.SellableQuantity),
        Number<MedicineDemand>("Minimum", "الحد الأدنى", d => d.Stock.Item.MinimumLevel),
        Number<MedicineDemand>("Sold", "المباع في المدة", d => d.SoldQuantity),
        Daily,
        Number<MedicineDemand>("DaysLeft", "يكفي (يوماً)", d => d.DaysLeft),
        Number<MedicineDemand>("Suggested", "الكمية المقترحة", d => Suggest(d, coverDays), weight: 1f),
        Text<MedicineDemand>("Reason", "سبب الاقتراح", 1.7f, d => Reason(d)),
        Text<MedicineDemand>("Supplier", "آخر مورد", 1.5f, d => d.Stock.Item.SupplierName)
    ], d => Medicine(d.Stock.Item, d.Stock.Level == StockLevel.Out), "لا توجد أدوية تحتاج إلى طلب الآن.");

    private static string Reason(MedicineDemand d)
    {
        var why = d.Stock.Level == StockLevel.Out ? "نفد" : d.Stock.NeedsStock ? "وصل إلى الحد الأدنى" : "سينفد قبل مدة التغطية";
        return d.DailyUse is null ? why + " · المبيعات لا تكفي لحساب الاستهلاك" : why;
    }

    private static InventoryReportResult Counts(IEnumerable<StockCountRow> rows, IReadOnlyDictionary<string, StockItem> items) => Table(rows,
    [
        When<StockCountRow>("At", "وقت العد", r => r.CountedAtUtc),
        Text<StockCountRow>("Document", "رقم الجرد", 1.2f, r => r.SessionNumber),
        Text<StockCountRow>("Medicine", "اسم الدواء", 2f, r => items[r.MedicineId].Name),
        Text<StockCountRow>("Batch", "التشغيلة", 1.1f, r => r.BatchNumber),
        Number<StockCountRow>("System", "كمية النظام", r => r.SystemQuantity),
        Number<StockCountRow>("Counted", "الكمية الفعلية", r => r.CountedQuantity),
        Number<StockCountRow>("Difference", "الفرق", r => r.Difference, total: true),
        Amount<StockCountRow>("Value", "تكلفة الفرق", r => r.DifferenceValueMinor, total: true),
        Text<StockCountRow>("Employee", "المسؤول عن الجرد", 1.3f, r => r.EmployeeName),
        Text<StockCountRow>("State", "حالة الجرد", 1f, r => Pharmacy.Core.Inventory.InventoryCountRules.DescribeStatus(r.SessionStatus)),
        Text<StockCountRow>("Notes", "ملاحظات", 1.4f, r => r.Notes)
    ], r => new InventoryReportLine([]) { MedicineId = r.MedicineId, BatchId = r.BatchId, DocumentType = "InventoryCount", DocumentId = r.SessionId },
        "لا توجد أصناف معدودة في هذه الفترة.");

    private static Column<BonusLineRow>[] PurchaseStart =>
    [
        Text<BonusLineRow>("Document", "رقم الفاتورة", 1.6f, r => r.InvoiceNumber),
        When<BonusLineRow>("At", "التاريخ والوقت", r => r.PurchaseDateUtc),
        Text<BonusLineRow>("Supplier", "المورد", 1.5f, r => r.SupplierName),
        Text<BonusLineRow>("Medicine", "اسم الدواء", 2f, r => r.MedicineName),
        Text<BonusLineRow>("Batch", "التشغيلة", 1.1f, r => r.BatchNumber)
    ];

    private static InventoryReportLine PurchaseLine(BonusLineRow r) => new([])
    {
        MedicineId = r.MedicineId, BatchId = r.BatchId, DocumentType = "Purchase", DocumentId = r.PurchaseId, Dimmed = r.ReceivedUnits == 0
    };

    private static InventoryReportResult Purchases(IEnumerable<BonusLineRow> rows) => Table(rows,
    [
        .. PurchaseStart,
        Text<BonusLineRow>("Expiry", "الصلاحية", 1.1f, r => r.ExpiryDate),
        Number<BonusLineRow>("Delivered", "الكمية المستلمة", r => r.DeliveredUnits, total: true),
        Number<BonusLineRow>("Free", "منها مجاني", r => r.DeliveredFreeUnits, total: true),
        Number<BonusLineRow>("Returned", "المرتجع", r => r.ReturnedUnits, total: true),
        Number<BonusLineRow>("Net", "الصافي", r => r.ReceivedUnits, total: true),
        Amount<BonusLineRow>("Cost", "تكلفة الوحدة", r => r.StockUnitCostMinor),
        Amount<BonusLineRow>("Value", "صافي القيمة", r => r.PurchaseValueMinor, total: true)
    ], PurchaseLine, "لا توجد مشتريات في هذه الفترة.");

    private static InventoryReportResult FreeGoods(IEnumerable<BonusLineRow> rows) => Table(rows,
    [
        .. PurchaseStart,
        Number<BonusLineRow>("Purchased", "المشترى", r => r.PurchasedUnits, total: true),
        Number<BonusLineRow>("Free", "المجاني", r => r.FreeUnits, total: true),
        Number<BonusLineRow>("Received", "إجمالي المستلم", r => r.ReceivedUnits, total: true),
        Amount<BonusLineRow>("Value", "القيمة المستحقة", r => r.PurchaseValueMinor, total: true),
        Amount<BonusLineRow>("Price", "سعر شراء الوحدة", r => r.PurchasedUnits == 0 ? null : r.PurchasePriceMinor),
        Amount<BonusLineRow>("Cost", "التكلفة الفعلية للوحدة", r => r.EffectiveCostMinor)
    ], PurchaseLine, "لا توجد بضاعة مجانية مسجلة في هذه الفترة.");

    /// <param name="line">The records a row leads to; its values are filled in here.</param>
    private static InventoryReportResult Table<T>(
        IEnumerable<T> rows, IReadOnlyList<Column<T>> columns, Func<T, InventoryReportLine> line, string empty = "لا توجد نتائج لهذه الخيارات.")
    {
        var totals = new long[columns.Count];
        var lines = new List<InventoryReportLine>();
        foreach (var row in rows)
        {
            var values = new object?[columns.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = columns[i].Value(row);
                if (columns[i].Total && values[i] is long amount)
                    totals[i] += amount;
            }
            lines.Add(line(row) with { Values = values });
        }
        return new InventoryReportResult
        {
            Columns = columns.Select(c => new InventoryReportColumn(c.Key, c.Header, c.Kind, c.Weight)).ToList(),
            Lines = lines,
            Totals = columns.Select((c, i) => c.Total ? (object?)totals[i] : null).ToList(),
            EmptyMessage = empty
        };
    }

    /// <summary>The search box over a report. Names repeat on many rows, so each text is normalised once.</summary>
    private sealed class Matcher(string search)
    {
        private readonly bool _all = SearchText.Terms(search).Count == 0;
        private readonly Dictionary<(string, string?, string?), bool> _known = [];

        public bool Is(StockItem item, string? batch = null, string? document = null)
        {
            if (_all)
                return true;
            var key = (item.MedicineId, batch, document);
            if (!_known.TryGetValue(key, out var matches))
                _known[key] = matches = SearchText.MatchTier(search,
                    SearchText.Document(item.Name, item.ScientificName, item.Code, item.Barcode, batch, document)) is not null;
            return matches;
        }
    }
}
