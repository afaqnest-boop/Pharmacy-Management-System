using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>The figures behind «تقارير المخزون», always checked against the batches and the ledger themselves.</summary>
public sealed class InventoryReportTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const long Price = 100_000;
    private static readonly DateTime Today = DateTime.Today;

    [Fact]
    public void Stock_CountsEveryBatch_AndKeepsExpiredUnitsOutOfWhatCanBeSold()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, "باراسيتامول", minimum: 10);
        Adjust(fx, med, "NEW", 200, 20, 500);
        Adjust(fx, med, "SOON", 0, 7, 400);
        Adjust(fx, med, "OLD", -1, 5, 300);

        var stock = One(fx, med);
        Assert.Equal((27, 5, 32, 3), (stock.SellableQuantity, stock.ExpiredQuantity, stock.Quantity, stock.BatchCount));
        Assert.Equal((12_800L, 1_500L, 14_300L), (stock.SellableValueMinor, stock.ExpiredValueMinor, stock.ValueMinor));
        // What sales would bring is another figure: the sellable units at the selling price.
        Assert.Equal(27 * 150_000L, stock.ExpectedRevenueMinor);
        // The last day of sale is not an expired day.
        Assert.Equal(Day(0), stock.NearestExpiry);
        Assert.Equal(StockLevel.Available, stock.Level);
        Assert.Equal(["OLD", "SOON", "NEW"], fx.Reports.GetStock().Batches.Select(b => b.BatchNumber));
        AssertReconciled(fx);
    }

    [Theory]
    [InlineData(-1, "منتهي الصلاحية")]
    [InlineData(0, "خلال 30 يوماً")]
    [InlineData(30, "خلال 30 يوماً")]
    [InlineData(31, "خلال 60 يوماً")]
    [InlineData(90, "خلال 90 يوماً")]
    [InlineData(180, "خلال 180 يوماً")]
    [InlineData(181, "أكثر من 180 يوماً")]
    public void ExpiryPeriods_AreJudgedByDaysLeft(int days, string label) =>
        Assert.Equal(label, InventoryReportRules.ExpiryLabel(InventoryReportRules.DaysToExpiry(Day(days), Today)));

    [Fact]
    public void LowAndOutOfStock_AgreeWithTheAlertsAlreadyInUse()
    {
        using var fx = new TestDatabaseFixture();
        var low = Medicine(fx, "ناقص", minimum: 10);
        Adjust(fx, low, "L", 100, 10, 100);
        var expiredOnly = Medicine(fx, "منتهٍ كله", minimum: 5);
        Adjust(fx, expiredOnly, "X", -3, 50, 100);
        var never = Medicine(fx, "لم يدخل", minimum: 0);
        var fine = Medicine(fx, "متوفر", minimum: 10);
        Adjust(fx, fine, "F", 100, 11, 100);
        var stopped = Medicine(fx, "موقوف", minimum: 10);
        stopped.IsActive = false;
        fx.SaveMedicine(stopped);

        var medicines = fx.Reports.GetStock().Medicines;
        Assert.Equal(fx.Reports.GetLowStockAlerts().Select(a => (a.MedicineId, a.CurrentQuantity)).Order(),
            medicines.Where(m => m.NeedsStock).Select(m => (m.Item.MedicineId, m.SellableQuantity)).Order());
        Assert.Equal([expiredOnly.Id, low.Id, never.Id], medicines.Where(m => m.NeedsStock).Select(m => m.Item.MedicineId).OrderBy(id => id == expiredOnly.Id ? 0 : id == low.Id ? 1 : 2));
        Assert.Equal((StockLevel.Out, 50), (One(fx, expiredOnly).Level, One(fx, expiredOnly).ExpiredQuantity));
        Assert.Equal(StockLevel.Low, One(fx, low).Level);
        Assert.DoesNotContain(medicines, m => m.Item.MedicineId == stopped.Id);
    }

    /// <summary>Everything that moves stock, one after the other, in one pharmacy.</summary>
    [Fact]
    public void Movements_ShowEveryChange_AndTheirBalancesEndAtTheRealStock()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, "أموكسيسيلين", minimum: 10);
        var supplier = fx.SaveSupplier(new Supplier { Name = "شركة الدواء" });
        var purchase = Receive(fx, supplier, null, Line(med, 100, 50, "B1", 200));
        Receive(fx, supplier, null, Line(med, 20, 0, "B2", 300));
        // Entered last, dated first: balances must not follow the date.
        var late = Receive(fx, supplier, Today.AddDays(-20), Line(med, 30, 0, "B2", 300));

        new SupplierAccountService(fx.Suppliers, fx.Purchases).PostReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "sup", Reason = "زائد عن الحاجة",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = purchase.Items[0].Id, Quantity = 10, FreeQuantity = 5 }]
        });

        var sale = Sell(fx, med, 40);
        var voided = Sell(fx, med, 3, onCredit: true);
        fx.Sales.VoidSale(voided.Id, "خطأ في البيع", fx.Admin.Id);
        var checkout = new SalesCheckoutService(fx.Sales);
        var item = checkout.GetSaleReturnWorkspace(sale.Id)!.Sale.Items[0];
        checkout.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "ret", Reason = "لم يعد يحتاجه", RefundMethod = "Cash",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = item.Id, ResellableQuantity = 4, WriteOffQuantity = 2, WriteOffReason = SaleReturnWriteOffReasons.Damaged }]
        });
        Adjust(fx, med, "B2", 300, -5, Price, "نقص عند الترتيب");
        var b1 = fx.Medicines.GetBatchesForMedicine(med.Id).Single(b => b.BatchNumber == "B1");
        fx.Medicines.WriteOffBatch(b1.Id, 6, StockMovementTypes.DamagedWriteOff, "انكسرت", fx.Admin.Id);
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        var counted = session.Lines.Single(l => l.BatchNumber == "B1");
        counts.ArmLine(session.Id, counted.Id, fx.Admin.Id);
        counts.AcceptLineEdit(session.Id, counted.Id, counted.DisplayBookQty - 3, "ناقص على الرف", fx.Admin.Id);
        counts.Complete(session.Id, fx.Admin.Id);

        var rows = fx.Reports.GetStockMovements(Today.AddDays(-30), Today);
        Assert.Equal(Scalar(fx, "SELECT COUNT(*) FROM StockMovements;"), rows.Count);
        Assert.Equal(rows.Count, rows.Select(r => r.MovementId).Distinct().Count());
        Assert.All(rows, r =>
        {
            Assert.NotEqual("", r.DocumentNumber);
            Assert.Equal(fx.Admin.FullName, r.EmployeeName);
            Assert.NotEqual(r.MovementType, InventoryReportRules.MovementLabel(r.MovementType));
            Assert.Equal(r.BalanceAfter, r.BalanceBefore + r.QuantityIn - r.QuantityOut);
        });
        foreach (var type in new[]
                 {
                     StockMovementTypes.PurchaseIn, StockMovementTypes.PurchaseBonusIn, StockMovementTypes.SaleOut, StockMovementTypes.SaleVoidIn,
                     StockMovementTypes.SaleReturnIn, StockMovementTypes.SaleReturnWriteOff, StockMovementTypes.PurchaseReturnOut,
                     StockMovementTypes.PurchaseBonusReturnOut, StockMovementTypes.Adjustment, StockMovementTypes.DamagedWriteOff
                 })
            Assert.Contains(rows, r => r.MovementType == type);

        // Each batch: from nothing to what is on the shelf, with no gap between one line and the next.
        foreach (var batch in fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true))
            AssertChain(InOrder(fx, rows.Where(r => r.BatchId == batch.Id)), batch.QuantityRemaining);

        // The statement of the medicine does the same over all its batches.
        var statement = fx.Reports.GetStockMovements(Today.AddDays(-30), Today, med.Id);
        Assert.Equal(rows.Count, statement.Count);
        AssertChain(statement, One(fx, med).Quantity);
        // A period that starts later opens with the balance of that time.
        var recent = fx.Reports.GetStockMovements(Today, Today, med.Id);
        Assert.Equal(statement.Count - 1, recent.Count);
        Assert.DoesNotContain(recent, r => r.ReferenceId == late.Id);
        Assert.Equal(One(fx, med).Quantity, recent[^1].BalanceAfter);

        var adjustments = fx.Reports.GetStockMovements(Today, Today, adjustmentsOnly: true);
        Assert.Equal([-3, -6, -5], adjustments.Select(a => a.Quantity));
        Assert.Equal((session.Id, "InventoryCount"), (adjustments[0].ReferenceId, adjustments[0].ReferenceType));
        Assert.Contains("انكسرت", adjustments[1].Notes);
        Assert.StartsWith("ADJ", adjustments[2].DocumentNumber);
        Assert.Equal((50, 45), (adjustments[2].BalanceBefore, adjustments[2].BalanceAfter));

        var count = Assert.Single(fx.Reports.GetStockCounts(Today, Today));
        Assert.Equal((counted.DisplayBookQty, counted.DisplayBookQty - 3, -3), (count.SystemQuantity, count.CountedQuantity, count.Difference));
        Assert.Equal(-3 * b1.UnitCostMinor, count.DifferenceValueMinor);
        Assert.Equal((session.Id, fx.Admin.FullName), (count.SessionId, count.EmployeeName));
        AssertReconciled(fx);
    }

    [Fact]
    public void Counts_LeaveOutLinesNotCountedAndCancelledSessions()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, "دواء", 0);
        Adjust(fx, med, "A", 100, 5, 100);
        Adjust(fx, med, "B", 100, 5, 100);
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        counts.ArmLine(session.Id, session.Lines[0].Id, fx.Admin.Id);
        counts.AcceptLineEdit(session.Id, session.Lines[0].Id, 5, null, fx.Admin.Id);
        Assert.Equal(0, Assert.Single(fx.Reports.GetStockCounts(Today, Today)).Difference);
        Assert.Empty(fx.Reports.GetStockCounts(Today.AddDays(-9), Today.AddDays(-1)));
        counts.Cancel(session.Id, fx.Admin.Id);
        Assert.Empty(fx.Reports.GetStockCounts(Today, Today));
    }

    [Fact]
    public void Demand_SeparatesFastSlowAndStagnant_NetOfReturns()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var (fast, slow, still, fresh) = (Medicine(fx, "سريع", 20), Medicine(fx, "بطيء", 5), Medicine(fx, "راكد", 5), Medicine(fx, "وصل حديثاً", 5));
        Receive(fx, supplier, Today.AddDays(-200), Line(fast, 100, 0), Line(slow, 100, 0), Line(still, 40, 0));
        Receive(fx, supplier, null, Line(fresh, 30, 0));
        Sell(fx, fast, 90);
        var few = Sell(fx, slow, 6);
        var checkout = new SalesCheckoutService(fx.Sales);
        checkout.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = few.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "r", Reason = "زائد", RefundMethod = "Cash",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = checkout.GetById(few.Id)!.Items[0].Id, ResellableQuantity = 2 }]
        });

        var demand = fx.Reports.GetDemand(90);
        Assert.Equal([fast.Id], Ids(InventoryReportRules.Fast(demand)));
        Assert.Equal([slow.Id], Ids(InventoryReportRules.Slow(demand)));
        Assert.Equal([still.Id], Ids(InventoryReportRules.Stagnant(demand, 90)));
        var sold = demand.Single(d => d.Stock.Item.MedicineId == slow.Id);
        Assert.Equal((4, 90, 4m / 90), (sold.SoldQuantity, sold.KnownDays, sold.DailyUse));
        Assert.NotNull(sold.LastSaleUtc);
        Assert.Equal((1, null), (demand.Single(d => d.Stock.Item.MedicineId == fresh.Id).KnownDays, demand.Single(d => d.Stock.Item.MedicineId == fresh.Id).DailyUse));
        var idle = InventoryReportRules.Stagnant(demand, 90)[0];
        Assert.Equal((40, 40 * Price), (idle.Stock.Quantity, idle.Stock.ValueMinor));

        // 10 left, minimum 20, one a day: 20 + 30 days of use - 10.
        var row = demand.Single(d => d.Stock.Item.MedicineId == fast.Id);
        Assert.True(InventoryReportRules.IsOrderDue(row, 30));
        Assert.Equal(10, row.DaysLeft);
        Assert.Equal(40, InventoryReportRules.SuggestedOrder(row.Stock.SellableQuantity, row.Stock.Item.MinimumLevel, row.DailyUse, 30));
        Assert.Single(demand, d => InventoryReportRules.IsOrderDue(d, 30));
        Assert.Equal(0, Scalar(fx, $"SELECT COUNT(*) - 2 FROM Purchases;"));
    }

    [Theory]
    [InlineData(4, 10, null, 16)] // sales unknown: twice the minimum
    [InlineData(4, 10, 0.0, 6)] // not selling: back to the minimum
    [InlineData(4, 10, 0.5, 21)]
    [InlineData(50, 10, 0.5, 0)]
    public void SuggestedOrder_CoversTheMinimumAndTheComingSales(int sellable, int minimum, double? daily, int expected) =>
        Assert.Equal(expected, InventoryReportRules.SuggestedOrder(sellable, minimum, (decimal?)daily, 30));

    [Fact]
    public void FreeGoods_AreStockedButNeverOwed()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, "صنف العرض", 0);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد العروض" });
        var purchase = Receive(fx, supplier, null, Line(med, 100, 50));

        var line = Assert.Single(fx.Reports.GetPurchaseLines(Today, Today));
        Assert.Equal((100, 50, 150), (line.PurchasedUnits, line.FreeUnits, line.ReceivedUnits));
        Assert.Equal((100 * Price, 66_666L, 66_666L), (line.PurchaseValueMinor, line.EffectiveCostMinor, line.StockUnitCostMinor));
        Assert.Equal(100 * Price, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        var batch = Assert.Single(fx.Reports.GetStock().Batches);
        Assert.Equal((150, 66_666L, supplier.Id), (batch.Quantity, batch.UnitCostMinor, batch.SupplierId));
        Assert.Equal((batch.BatchId, purchase.Id), (line.BatchId, line.PurchaseId));

        // Sent back whole: gone from the free goods report, still told by the purchases report.
        new SupplierAccountService(fx.Suppliers, fx.Purchases).PostReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "all", Reason = "تالف",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = purchase.Items[0].Id, Quantity = 100, FreeQuantity = 50 }]
        });
        Assert.Empty(fx.Reports.GetSupplierBonusReport(Today, Today).Lines);
        line = Assert.Single(fx.Reports.GetPurchaseLines(Today, Today));
        Assert.Equal((150, 50, 150, 0, 0L), (line.DeliveredUnits, line.DeliveredFreeUnits, line.ReturnedUnits, line.ReceivedUnits, line.PurchaseValueMinor));
        Assert.Null(One(fx, med).Item.SupplierId);
        AssertReconciled(fx);
    }

    [Fact]
    public void Supplier_IsTheLastOneWhoDelivered()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, "دواء", 0);
        var (first, second) = (fx.SaveSupplier(new Supplier { Name = "الأول" }), fx.SaveSupplier(new Supplier { Name = "الثاني" }));
        Receive(fx, first, Today.AddDays(-9), Line(med, 5, 0, "A"));
        Receive(fx, second, Today.AddDays(-2), Line(med, 5, 0, "B"));
        var stock = fx.Reports.GetStock();
        Assert.Equal(["الأول", "الثاني"], stock.Batches.OrderBy(b => b.BatchNumber).Select(b => b.SupplierName));
        Assert.Equal(second.Id, Assert.Single(stock.Medicines).Item.SupplierId);
        Assert.Single(fx.Reports.GetPurchaseLines(Today.AddDays(-3), Today));
    }

    /// <summary>Three years of a busy pharmacy: 2,000 medicines and 300,000 movements. A wide limit, for slow machines.</summary>
    [Fact]
    public void LargeHistory_IsReadQuickly()
    {
        using var fx = new TestDatabaseFixture();
        Value(fx, """
            INSERT INTO Medicines (Id, ArabicName, Code, ReorderLevel, SalePriceMinor, CreatedAtUtc, UpdatedAtUtc)
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2000)
            SELECT 'med-' || i, 'دواء ' || i, 'T-' || i, 10, 1000, '2024-01-01T00:00:00.000Z', '2024-01-01T00:00:00.000Z' FROM n;
            INSERT INTO MedicineBatches (Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining, UnitCostMinor, CreatedAtUtc, UpdatedAtUtc)
            SELECT 'bat-' || Id, Id, 'B', '2099-01-01', 150, 700, CreatedAtUtc, UpdatedAtUtc FROM Medicines;
            INSERT INTO StockMovements (Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType, QuantityDelta, UnitCostMinor, ReferenceType, OccurredAtUtc, MovementSeq)
            WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 299999)
            SELECT 'mov-' || i, 'p', 'd', 'med-' || (i % 2000 + 1), 'bat-med-' || (i % 2000 + 1), 'SaleOut', 1, 700, 'Sale',
                   strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now', '-' || ((299999 - i) / 280) || ' days'), 1000 + i FROM n;
            """);
        fx.Reports.GetStock();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var month = fx.Reports.GetStockMovements(Today.AddDays(-30), Today);
        var monthTime = watch.ElapsedMilliseconds;
        watch.Restart();
        var one = fx.Reports.GetStockMovements(Today.AddYears(-4), Today, "med-7");
        var oneTime = watch.ElapsedMilliseconds;
        watch.Restart();
        fx.Reports.GetDemand(90);
        var demandTime = watch.ElapsedMilliseconds;
        Assert.InRange(month.Count, 8_000, 9_000);
        Assert.Equal((150, 0, 150), (one.Count, one[0].BalanceBefore, one[^1].BalanceAfter));
        Assert.True(monthTime < 6_000 && oneTime < 1_000 && demandTime < 4_000, $"{monthTime} {oneTime} {demandTime}");
        output.WriteLine($"month {monthTime} ms, one medicine {oneTime} ms, demand {demandTime} ms");
    }

    [Fact]
    public void Migration46_AddsIndexesOnly()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, "دواء", 0);
        Adjust(fx, med, "A", 100, 5, 100);
        const string state = "SELECT (SELECT group_concat(Id || QuantityDelta || MovementSeq) FROM StockMovements) || (SELECT group_concat(Id || QuantityRemaining) FROM MedicineBatches);";
        var before = Value(fx, state);
        Value(fx, "DROP INDEX IX_StockMovements_OccurredAt; DROP INDEX IX_PurchaseItems_Batch; DELETE FROM SchemaMigrations WHERE Version >= 46;");
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();
        Assert.Equal(1, Scalar(fx, $"SELECT COUNT(*) FROM SchemaMigrations WHERE Version = {DatabaseInitializer.InventoryReportsMigrationVersion};"));
        Assert.Equal(2, Scalar(fx, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('IX_StockMovements_OccurredAt', 'IX_PurchaseItems_Batch');"));
        Assert.Equal(before, Value(fx, state));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>Stock report = batches = stock movements = inventory account.</summary>
    private static void AssertReconciled(TestDatabaseFixture fx)
    {
        var stock = fx.Reports.GetStock();
        Assert.Equal(Scalar(fx, "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches;"), stock.Medicines.Sum(m => m.Quantity));
        Assert.Equal(Scalar(fx, "SELECT COALESCE(SUM(QuantityDelta), 0) FROM StockMovements;"), stock.Batches.Sum(b => b.Quantity));
        Assert.Equal(fx.Reports.GetInventoryValueMinor(), stock.Medicines.Sum(m => m.ValueMinor));
        Assert.Equal(fx.Reports.GetInventoryValueMinor(), stock.Batches.Sum(b => b.ValueMinor));
        Assert.Equal(fx.Reports.GetInventoryValueMinor(), Scalar(fx, $"""
            SELECT COALESCE(SUM(l.DebitMinor - l.CreditMinor), 0) FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId WHERE a.Code = '{AccountCodes.Inventory}';
            """));
    }

    private static void AssertChain(IReadOnlyList<StockMovementRow> rows, int onHand)
    {
        Assert.Equal(0, rows[0].BalanceBefore);
        for (var i = 1; i < rows.Count; i++)
            Assert.Equal(rows[i - 1].BalanceAfter, rows[i].BalanceBefore);
        Assert.Equal(onHand, rows[^1].BalanceAfter);
    }

    private static List<StockMovementRow> InOrder(TestDatabaseFixture fx, IEnumerable<StockMovementRow> rows) =>
        rows.OrderBy(r => Scalar(fx, $"SELECT MovementSeq FROM StockMovements WHERE Id = '{r.MovementId}';")).ToList();

    private static IEnumerable<string> Ids(IEnumerable<MedicineDemand> demand) => demand.Select(d => d.Stock.Item.MedicineId);
    private static MedicineStock One(TestDatabaseFixture fx, Medicine med) => fx.Reports.GetStock().Medicines.Single(m => m.Item.MedicineId == med.Id);
    private static string Day(int fromToday) => Today.AddDays(fromToday).ToString("yyyy-MM-dd");

    private static Medicine Medicine(TestDatabaseFixture fx, string name, int minimum) =>
        fx.SaveMedicine(new Medicine { ArabicName = name, SalePriceMinor = 150_000, DefaultPurchasePriceMinor = 90_000, ReorderLevel = minimum, IsActive = true });

    private static void Adjust(TestDatabaseFixture fx, Medicine med, string batch, int days, int quantity, long cost, string? notes = null) =>
        fx.AdjustBatch(med.Id, batch, Day(days), quantity, cost, StockMovementTypes.Adjustment, notes);

    private static PurchaseCreateItemRequest Line(Medicine med, int purchased, int free, string batch = "B1", int days = 240) => new()
    {
        MedicineId = med.Id, BatchNumber = batch, ExpiryDate = Day(days), Quantity = purchased, FreeQuantity = free, UnitCostMinor = Price
    };

    private static Purchase Receive(TestDatabaseFixture fx, Supplier supplier, DateTime? day, params PurchaseCreateItemRequest[] items) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, PaidAmountMinor = 0,
            PurchaseDateUtcOverride = day?.AddHours(12).ToUniversalTime(), Items = [.. items]
        });

    private static Sale Sell(TestDatabaseFixture fx, Medicine med, int quantity, bool onCredit = false) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id, PaidAmountMinor = onCredit ? 0 : quantity * 150_000L,
            CustomerId = onCredit ? fx.SaveCustomer(new Customer { Name = "عميل" }).Id : null,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = quantity, UnitPriceMinor = 150_000 }]
        });

    private static long Scalar(TestDatabaseFixture fx, string sql) => Convert.ToInt64(Value(fx, sql));

    private static object? Value(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
