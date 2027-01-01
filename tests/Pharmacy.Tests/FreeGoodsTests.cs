using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>
/// Free goods from the supplier: stocked and sold like any other unit, never owed, and always told apart from what was bought.
/// The usual offer here is 100 boxes at 1,000.00 with 50 free: 100,000.00 owed, 150 stocked at 666.66 each.
/// </summary>
public sealed class FreeGoodsTests
{
    private const long Price = 100_000;
    private const long Paid100 = 100 * Price;
    private const long Effective = 66_666;
    private static readonly string Expiry = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");

    [Fact]
    public void Offer_100Plus50_StocksAll_OwesTheHundred_AndSpreadsTheCost()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 100, 50));

        Assert.Equal(Paid100, purchase.TotalCostMinor);
        Assert.Equal(Paid100, purchase.RemainingMinor);
        Assert.Equal(Paid100, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        var item = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items);
        Assert.Equal((150, 100, 50, Effective, Paid100),
            (item.Quantity, item.PurchasedQuantity, item.FreeQuantity, item.UnitCostMinor, item.LineTotalMinor));

        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id));
        Assert.Equal((150, Effective), (batch.QuantityRemaining, batch.UnitCostMinor));
        Assert.Equal([("PurchaseBonusIn", 50L), ("PurchaseIn", 100L)], Movements(fx, purchase.Id));
        // The next invoice is still suggested the price really asked for a box.
        Assert.Equal(Price, fx.Medicines.GetById(med.Id)!.DefaultPurchasePriceMinor);
        AssertBooks(fx);
    }

    [Fact]
    public void PurchaseWithoutFreeGoods_IsRecordedAsBefore()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 100, 0));

        var item = Assert.Single(purchase.Items);
        Assert.Equal((100, 0, Price), (item.Quantity, item.FreeQuantity, item.UnitCostMinor));
        Assert.Equal([("PurchaseIn", 100L)], Movements(fx, purchase.Id));
        Assert.Equal(Price, Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id)).UnitCostMinor);
        Assert.False(fx.Purchases.GetById(purchase.Id)!.KeepsFreeGoods);

        // An ordinary batch still keeps its cost when it is topped up at another price.
        Receive(fx, supplier.Id, Line(med.Id, 10, 0, price: 2 * Price));
        Assert.Equal(Price, Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id)).UnitCostMinor);
    }

    [Fact]
    public void SeveralMedicines_KeepTheirOwnFreeQuantityAndCost()
    {
        using var fx = new TestDatabaseFixture();
        var (first, supplier) = Seed(fx);
        var (second, third) = (Medicine(fx, "الثاني"), Medicine(fx, "الثالث"));
        var purchase = Receive(fx, supplier.Id,
            Line(first.Id, 100, 50), Line(second.Id, 10, 2, price: 600), Line(third.Id, 5, 0, price: 300));

        Assert.Equal(Paid100 + 6_000 + 1_500, purchase.TotalCostMinor);
        Assert.Equal([(150, 50, Effective), (12, 2, 500L), (5, 0, 300L)],
            fx.Purchases.GetById(purchase.Id)!.Items.Select(i => (i.Quantity, i.FreeQuantity, i.UnitCostMinor)));
        AssertBooks(fx);
    }

    [Fact]
    public void DeliveryInTwoParts_IsTwoInvoices_AndTheBatchCarriesTheirAverage()
    {
        // The application has no partial receiving: what arrives later is entered as an invoice of its own.
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        Receive(fx, supplier.Id, Line(med.Id, 60, 0));
        Receive(fx, supplier.Id, Line(med.Id, 40, 50));

        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id));
        Assert.Equal(150, batch.QuantityRemaining);
        // 60 at 1,000.00 and 90 at 444.44: the average is the same 666.66 as one delivery.
        Assert.InRange(batch.UnitCostMinor, Effective - 1, Effective + 1);
        Assert.Equal(Paid100, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        // A later ordinary top-up is averaged too, or the free goods' cost would swallow the new price.
        Receive(fx, supplier.Id, Line(med.Id, 150, 0));
        Assert.InRange(Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id)).UnitCostMinor, 83_332, 83_334);
    }

    [Fact]
    public void Return_CreditsOnlyWhatWasBought_AndTakesBothOutOfStock()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 100, 50));
        var item = purchase.Items[0].Id;

        var record = Return(fx, purchase.Id, "r1", (item, 40, 20));
        Assert.Equal((40 * Price, 40 * Price, 0L), (record.MerchandiseValueMinor, record.DebtCancelledMinor, record.RefundMinor));
        Assert.Equal((60, 20), (record.Items[0].Quantity, record.Items[0].FreeQuantity));
        Assert.Equal([("PurchaseBonusReturnOut", -20L), ("PurchaseReturnOut", -40L)], Movements(fx, record.Id));
        Assert.Equal(90, Stock(fx, med.Id));
        Assert.Equal(60 * Price, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBooks(fx);

        // Free units alone go back for nothing.
        var free = Return(fx, purchase.Id, "r2", (item, 0, 10));
        Assert.Equal((0L, 0L, 0L), (free.MerchandiseValueMinor, free.DebtCancelledMinor, free.RefundMinor));
        Assert.Equal(60 * Price, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(PurchaseReturnRules.FreeExceedsReturnableMessage,
            Assert.Throws<ArgumentException>(() => Return(fx, purchase.Id, "r3", (item, 0, 21))).Message);

        var line = Assert.Single(fx.Purchases.GetPurchaseReturnWorkspace(purchase.Id)!.Lines);
        Assert.Equal((40, 30, 60, 20, 80),
            (line.PreviouslyReturnedQuantity, line.PreviouslyReturnedFreeQuantity, line.ReturnablePurchasedQuantity,
                line.ReturnableFreeQuantity, line.ReturnableQuantity));

        // Ten sold: only eighty minus ten can still go back, whatever they are called.
        Sell(fx, med.Id, 10);
        Assert.Throws<ArgumentException>(() => Return(fx, purchase.Id, "r4", (item, 60, 20)));
        Return(fx, purchase.Id, "r5", (item, 60, 10));
        Assert.Equal(0, Stock(fx, med.Id));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBooks(fx);
    }

    [Fact]
    public void ReturningOnlyWhatWasBought_SaysTheFreeGoodsStayed()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 100, 50));
        Return(fx, purchase.Id, "bought", (purchase.Items[0].Id, 100, 0));

        var saved = fx.Purchases.GetById(purchase.Id)!;
        Assert.True(saved.KeepsFreeGoods);
        Assert.Equal("أُرجع المشترى وبقي المجاني", PurchaseReceivingRules.DescribeStatus(saved));
        Assert.Equal(50, Stock(fx, med.Id));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBooks(fx);
    }

    [Fact]
    public void Sales_UseTheEffectiveCost_SoTheOfferShowsInTheProfit()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        Receive(fx, supplier.Id, Line(med.Id, 100, 50));
        Sell(fx, med.Id, 120);

        var today = DateTime.Today;
        var sales = fx.Reports.GetSalesReport(today, today);
        Assert.Equal(120 * (150_000 - Effective), sales.Rows.Sum(r => r.EstimatedProfitMinor));
        var row = Assert.Single(fx.Reports.GetSupplierBonusReport(today, today).Medicines);
        Assert.Equal((120L, 120 * 150_000L, 120 * Effective, 120 * (150_000 - Effective)),
            (row.SoldUnits, row.RevenueMinor, row.CostOfSoldMinor, row.ProfitMinor));
        Assert.Equal((Price, Effective), (row.PurchasePriceMinor, row.EffectiveCostMinor));
        Assert.Equal(30, Stock(fx, med.Id));
        AssertBooks(fx);

        // All sold: the whole 100,000.00 has become cost, no more and no less (1.00 of it is division remainder).
        Sell(fx, med.Id, 30);
        Assert.Equal(Paid100, AccountBalance(fx, AccountCodes.Cogs));
        AssertBooks(fx);
    }

    [Fact]
    public void SameRequestTwice_PostsOnce_AndAFailureLeavesNothing()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        PurchaseCreateRequest Request(string id, params PurchaseCreateItemRequest[] items) => new()
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, ClientRequestId = id, Items = [.. items]
        };
        var service = new PurchaseReceivingService(fx.Purchases);
        var first = service.Receive(Request("offer", Line(med.Id, 100, 50)));
        Assert.Equal(first.Id, service.Receive(Request("offer", Line(med.Id, 100, 50))).Id);
        Assert.Equal(150, Stock(fx, med.Id));
        Assert.Equal(2, Movements(fx, first.Id).Count);
        Assert.Equal(Paid100, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        var returned = Return(fx, first.Id, "again", (first.Items[0].Id, 1, 1));
        Assert.Equal(returned.Id, Return(fx, first.Id, "again", (first.Items[0].Id, 1, 1)).Id);
        Assert.Equal(148, Stock(fx, med.Id));

        Assert.ThrowsAny<Exception>(() => service.Receive(Request("bad", Line(med.Id, 1, 1, batch: "X"), Line("missing", 1, 1))));
        Assert.ThrowsAny<ArgumentException>(() => service.Receive(Request("negative", Line(med.Id, 1, -1))));
        Assert.ThrowsAny<ArgumentException>(() => service.Receive(Request("empty", Line(med.Id, 0, 0))));
        Assert.Equal(148, Stock(fx, med.Id));
        Assert.Single(fx.Purchases.GetRecent());
        AssertBooks(fx);
    }

    [Fact]
    public void FreeGoodsInAnotherBatch_ShareTheCostOfTheSameMedicine()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 100, 0), Line(med.Id, 0, 50, batch: "FREE"));

        Assert.Equal(Paid100, purchase.TotalCostMinor);
        Assert.All(fx.Medicines.GetBatchesForMedicine(med.Id), b => Assert.Equal(Effective, b.UnitCostMinor));
        Assert.Equal(Price, fx.Medicines.GetById(med.Id)!.DefaultPurchasePriceMinor);
        var report = fx.Reports.GetSupplierBonusReport(DateTime.Today, DateTime.Today);
        Assert.Equal((100L, 50L, 50 * Price), (report.PurchasedUnits, report.FreeUnits, report.BonusValueMinor));
        Assert.True(fx.Purchases.GetPurchaseReturnWorkspace(purchase.Id)!.Lines.All(l => l.ProvenanceEstablished));
        AssertBooks(fx);

        new PurchaseReceivingService(fx.Purchases).Cancel(purchase.Id, "اختبار", fx.Admin.Id);
        Assert.Equal((0, 0L), (Stock(fx, med.Id), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor));
        AssertBooks(fx);
    }

    [Fact]
    public void FreeGoodsAlone_CostNothing_AndOweNothing()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 0, 20));

        Assert.Equal((0L, 0L), (purchase.TotalCostMinor, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor));
        Assert.Equal((20, 0L), (Stock(fx, med.Id), fx.Medicines.GetBatchesForMedicine(med.Id)[0].UnitCostMinor));
        Assert.Equal([("PurchaseBonusIn", 20L)], Movements(fx, purchase.Id));
        // Worth the catalog price in the report, which the free line itself did not change.
        Assert.Equal(20 * 90_000, fx.Reports.GetSupplierBonusReport(DateTime.Today, DateTime.Today).BonusValueMinor);
        AssertBooks(fx);

        new PurchaseReceivingService(fx.Purchases).Cancel(purchase.Id, "اختبار", fx.Admin.Id);
        Assert.Equal(0, Stock(fx, med.Id));
        AssertBooks(fx);
    }

    [Fact]
    public void PacksMixedQuantityAndDiscount_CountTheFreeUnitsInTheirOwnUnit()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        // 2 packs of ten and 3 pieces bought at 1,000 a pack, 1 pack free, and 300 off the invoice.
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, DiscountMinor = 300,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id, BatchNumber = "M", ExpiryDate = Expiry, Quantity = 23, UnitCostMinor = 1_000,
                    PackagingUnitNameAr = "حبة", PriceUnitFactor = 10, FreeQuantity = 1, FreeUnitFactor = 10,
                    PackagingBreakdown = PackagingUnitRules.BreakdownToJson([new("باكت", 10, 2), new("حبة", 1, 3)])
                }
            ]
        });
        Assert.Equal(2_000, purchase.TotalCostMinor);
        var item = Assert.Single(purchase.Items);
        Assert.Equal((33, 10, 2_300L / 33), (item.Quantity, item.FreeQuantity, item.UnitCostMinor));
        AssertBooks(fx);

        var draft = new PurchaseReceivingService(fx.Purchases).PrepareCorrection(purchase.Id, Catalog(fx));
        var copy = Assert.Single(draft.Lines);
        Assert.Equal((23, 10, 2_300L, 300L), (PurchaseReceivingRules.BaseQuantityOf(copy.Item),
            PurchaseReceivingRules.FreeQuantityOf(copy.Item), PurchaseReceivingRules.LineTotalOf(copy.Item), draft.DiscountMinor));

        var record = Return(fx, purchase.Id, "all", (item.Id, 23, 10));
        Assert.Equal(2_000, record.MerchandiseValueMinor);
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBooks(fx);
    }

    [Fact]
    public void Correction_CanAddAForgottenOffer_WithoutChangingTheDebt()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var service = new PurchaseReceivingService(fx.Purchases);
        var original = Receive(fx, supplier.Id, Line(med.Id, 100, 0));

        var draft = service.PrepareCorrection(original.Id, Catalog(fx));
        draft.Lines[0].Item.FreeQuantity = 50;
        var corrected = service.Correct(draft, Request(fx, draft));
        Assert.Equal((150, Effective), (Stock(fx, med.Id), fx.Medicines.GetBatchesForMedicine(med.Id)[0].UnitCostMinor));
        Assert.Equal(Paid100, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        // The replaced invoice is not counted again.
        var report = fx.Reports.GetSupplierBonusReport(DateTime.Today, DateTime.Today);
        Assert.Equal((100L, 50L, Paid100), (report.PurchasedUnits, report.FreeUnits, report.PurchaseValueMinor));

        service.Cancel(corrected.Id, "اختبار", fx.Admin.Id);
        report = fx.Reports.GetSupplierBonusReport(DateTime.Today, DateTime.Today);
        Assert.Equal((0L, 0L, 0L), (report.PurchasedUnits, report.FreeUnits, report.BonusValueMinor));
        Assert.Equal((0, 0L), (Stock(fx, med.Id), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor));
        AssertBooks(fx);
    }

    [Fact]
    public void Correction_AfterASale_KeepsTheOfferInProportion()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var service = new PurchaseReceivingService(fx.Purchases);
        var original = Receive(fx, supplier.Id, Line(med.Id, 100, 50));
        Sell(fx, med.Id, 30);

        var draft = service.PrepareCorrection(original.Id, Catalog(fx));
        Assert.Equal((80, 40, Price), (draft.Lines[0].Item.Quantity, draft.Lines[0].Item.FreeQuantity, draft.Lines[0].Item.UnitCostMinor));
        service.Correct(draft, Request(fx, draft));
        Assert.Equal((120, Effective), (Stock(fx, med.Id), fx.Medicines.GetBatchesForMedicine(med.Id)[0].UnitCostMinor));
        Assert.Equal(Paid100, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBooks(fx);
    }

    [Fact]
    public void ForeignInvoice_OwesThePurchasedPart_InItsOwnCurrency()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, CurrencyCode = "ر.س", ExchangeRate = 400,
            Items = [Line(med.Id, 100, 50, price: 300)]
        });
        Assert.Equal((30_000L, 12_000_000L), (purchase.ForeignTotalMinor, purchase.TotalCostMinor));
        Assert.Equal((150, 80_000L), (Stock(fx, med.Id), fx.Medicines.GetBatchesForMedicine(med.Id)[0].UnitCostMinor));
        AssertBooks(fx);
    }

    [Fact]
    public void Reports_SeparateBoughtFromFree_BySupplierMedicineAndPeriod()
    {
        using var fx = new TestDatabaseFixture();
        var (med, generous) = Seed(fx);
        var other = Medicine(fx, "بلا عرض");
        var plain = fx.SaveSupplier(new Supplier { Name = "مورد بلا عروض" });
        var day = DateTime.Today;
        Receive(fx, generous.Id, day.AddDays(-40), 0, Line(med.Id, 10, 5, batch: "OLD"));
        var current = Receive(fx, generous.Id, day, 30_000, Line(med.Id, 100, 50));
        Receive(fx, plain.Id, day, 0, Line(other.Id, 7, 0, price: 200));

        var report = fx.Reports.GetSupplierBonusReport(day.AddDays(-5), day);
        Assert.Equal((107L, 50L, Paid100 + 1_400, 50 * Price, 30_000L),
            (report.PurchasedUnits, report.FreeUnits, report.PurchaseValueMinor, report.BonusValueMinor, report.PaidToSuppliersMinor));
        Assert.Equal([(med.Id, 100L, 50L), (other.Id, 7L, 0L)], report.Medicines.Select(m => (m.MedicineId, m.PurchasedUnits, m.FreeUnits)));
        Assert.Equal([(generous.Name, 50L, 1), (plain.Name, 0L, 0)], report.Suppliers.Select(s => (s.SupplierName, s.FreeUnits, s.BonusInvoiceCount)));
        Assert.Equal(current.InvoiceNumber, Assert.Single(report.Lines).InvoiceNumber);
        Assert.Equal(55, fx.Reports.GetSupplierBonusReport(day.AddDays(-45), day).FreeUnits);
        Assert.Equal(5, fx.Reports.GetSupplierBonusReport(day.AddDays(-45), day.AddDays(-30)).FreeUnits);

        var purchases = fx.Reports.GetPurchasesReport(day, day);
        Assert.Equal((157, 50, Paid100 + 1_400), (purchases.TotalUnitsPurchased, purchases.TotalFreeUnits, purchases.TotalPurchasesMinor));
        Assert.Equal((100, 50), purchases.Rows.Where(r => r.FreeUnits > 0).Select(r => (r.PurchasedUnits, r.FreeUnits)).Single());
    }

    [Fact]
    public void Migration45_KeepsOldInvoicesReturnsAndStock_AsPurchasedOnly()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var purchase = Receive(fx, supplier.Id, Line(med.Id, 100, 0));
        Return(fx, purchase.Id, "old", (purchase.Items[0].Id, 10, 0));
        Execute(fx, """
            ALTER TABLE PurchaseItems DROP COLUMN FreeQuantity;
            ALTER TABLE PurchaseReturnItems DROP COLUMN FreeQuantity;
            DELETE FROM SchemaMigrations WHERE Version >= 45;
            """);
        const string history = """
            SELECT (SELECT group_concat(Id || Quantity || UnitCostMinor || LineTotalMinor) FROM PurchaseItems)
                || (SELECT group_concat(Id || Quantity || ValueMinor) FROM PurchaseReturnItems)
                || (SELECT group_concat(Id || MovementType || QuantityDelta || UnitCostMinor) FROM StockMovements)
                || (SELECT group_concat(Id || DebitMinor || CreditMinor) FROM JournalLines);
            """;
        var before = Text(fx, history);

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();
        Assert.Equal(1, Scalar(fx, $"SELECT COUNT(*) FROM SchemaMigrations WHERE Version = {DatabaseInitializer.FreeGoodsMigrationVersion};"));
        Assert.Equal(before, Text(fx, history));
        Assert.Equal(0, Scalar(fx, "SELECT (SELECT SUM(FreeQuantity) FROM PurchaseItems) + (SELECT SUM(FreeQuantity) FROM PurchaseReturnItems);"));
        Assert.Equal(90, Assert.Single(fx.Purchases.GetPurchaseReturnWorkspace(purchase.Id)!.Lines).ReturnableQuantity);

        Receive(fx, supplier.Id, Line(med.Id, 100, 50, batch: "NEW"));
        Assert.Equal(240, Stock(fx, med.Id));
        AssertBooks(fx);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static (Medicine, Supplier) Seed(TestDatabaseFixture fx) =>
        (Medicine(fx, "صنف العرض"), fx.SaveSupplier(new Supplier { Name = "مورد العروض" }));

    private static Medicine Medicine(TestDatabaseFixture fx, string name) =>
        fx.SaveMedicine(new Medicine { ArabicName = name, SalePriceMinor = 150_000, DefaultPurchasePriceMinor = 90_000 });

    private static PurchaseCreateItemRequest Line(string medicineId, int purchased, int free, long price = Price, string batch = "B1") => new()
    {
        MedicineId = medicineId, BatchNumber = batch, ExpiryDate = Expiry, Quantity = purchased, FreeQuantity = free, UnitCostMinor = price
    };

    private static Purchase Receive(TestDatabaseFixture fx, string supplierId, params PurchaseCreateItemRequest[] items) =>
        Receive(fx, supplierId, null, 0, items);

    private static Purchase Receive(TestDatabaseFixture fx, string supplierId, DateTime? day, long paid, params PurchaseCreateItemRequest[] items) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId, RecordedByUserId = fx.Admin.Id, PaidAmountMinor = paid,
            PurchaseDateUtcOverride = day is { } d && d != DateTime.Today ? d.AddHours(12).ToUniversalTime() : null, Items = [.. items]
        });

    private static PurchaseReturnRecord Return(TestDatabaseFixture fx, string purchaseId, string requestId, params (string Item, int Purchased, int Free)[] lines) =>
        new SupplierAccountService(fx.Suppliers, fx.Purchases).PostReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchaseId, ActingUserId = fx.Admin.Id, ClientRequestId = requestId, Reason = "اختبار",
            Lines = lines.Select(l => new PurchaseReturnQuantityRequest { PurchaseItemId = l.Item, Quantity = l.Purchased, FreeQuantity = l.Free }).ToList()
        });

    private static PurchaseCreateRequest Request(TestDatabaseFixture fx, PurchaseCorrectionDraft draft) => new()
    {
        SupplierId = draft.SupplierId, RecordedByUserId = fx.Admin.Id, Notes = draft.Notes, DiscountMinor = draft.DiscountMinor,
        PaidAmountMinor = draft.PaidMinor, ClientRequestId = "correct-" + draft.PurchaseId, Items = draft.Lines.Select(l => l.Item).ToList()
    };

    private static Func<string, PurchaseCorrectionMedicine> Catalog(TestDatabaseFixture fx) =>
        id => new PurchaseCorrectionMedicine("حبة", fx.Medicines.GetById(id)!.SalePriceMinor);

    private static void Sell(TestDatabaseFixture fx, string medicineId, int quantity) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id, PaidAmountMinor = quantity * 150_000L,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = quantity, UnitPriceMinor = 150_000 }]
        });

    private static int Stock(TestDatabaseFixture fx, string medicineId) =>
        fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true).Sum(b => b.QuantityRemaining);

    private static List<(string Type, long Quantity)> Movements(TestDatabaseFixture fx, string referenceId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MovementType, QuantityDelta FROM StockMovements WHERE ReferenceId = @Id ORDER BY MovementType;";
        cmd.Parameters.AddWithValue("@Id", referenceId);
        using var reader = cmd.ExecuteReader();
        var list = new List<(string, long)>();
        while (reader.Read())
            list.Add((reader.GetString(0), reader.GetInt64(1)));
        return list;
    }

    /// <summary>The ledger is sound, its inventory is worth what the batches are, and every batch equals its movements.</summary>
    private static void AssertBooks(TestDatabaseFixture fx)
    {
        var report = new AccountingReportRepository(fx.Factory).CheckIntegrity();
        Assert.True(report.Ok, string.Join("\n", report.Findings.Where(f => f.IsError).Select(f => f.ToString())));
        Assert.Equal(Scalar(fx, "SELECT COALESCE(SUM(QuantityRemaining * UnitCostMinor), 0) FROM MedicineBatches;"),
            AccountBalance(fx, AccountCodes.Inventory));
        Assert.Equal(0, Scalar(fx, """
            SELECT COUNT(*) FROM MedicineBatches b WHERE b.QuantityRemaining <>
                (SELECT COALESCE(SUM(m.QuantityDelta), 0) FROM StockMovements m WHERE m.BatchId = b.Id);
            """));
    }

    private static long AccountBalance(TestDatabaseFixture fx, string code) => Scalar(fx, $"""
        SELECT COALESCE(SUM(l.DebitMinor - l.CreditMinor), 0) FROM JournalLines l
        INNER JOIN Accounts a ON a.Id = l.AccountId WHERE a.Code = '{code}';
        """);

    private static long Scalar(TestDatabaseFixture fx, string sql) => Convert.ToInt64(Value(fx, sql));

    private static string Text(TestDatabaseFixture fx, string sql) => (string)Value(fx, sql)!;

    private static void Execute(TestDatabaseFixture fx, string sql) => Value(fx, sql);

    private static object? Value(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
