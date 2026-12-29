using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Correcting and cancelling saved purchase invoices, and the invoice log of a period.</summary>
public sealed class PurchaseCorrectionTests
{
    private static readonly string Expiry = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");

    [Fact]
    public void Correction_ReplacesTheInvoice_AndLeavesOnlyTheDifferenceInMoneyAndDebt()
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var original = Receive(fx, supplier.Id, paid: 400, discount: 100, notes: "ملاحظة", items: Line(med.Id, 10, 200));
        var cashBefore = Cash(fx);

        var draft = service.PrepareCorrection(original.Id, Catalog(fx));
        Assert.Equal(100, draft.DiscountMinor);
        Assert.Equal(400, draft.PaidMinor);
        Assert.Equal(PaymentMethods.Cash, draft.PaymentMethod);
        Assert.Empty(draft.KeptMedicines);
        Assert.Equal($"ملاحظة - تصحيح الفاتورة {original.InvoiceNumber}", draft.Notes);
        Assert.Equal(10, Stock(fx, med.Id));

        // The unit cost was 150, not 200.
        var request = Request(fx, draft);
        request.Items[0].UnitCostMinor = 150;
        var corrected = service.Correct(draft, request);

        Assert.Equal(1_400, corrected.TotalCostMinor);
        Assert.Equal(1_000, corrected.RemainingMinor);
        Assert.Equal(1_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(cashBefore, Cash(fx));
        Assert.Equal(10, Stock(fx, med.Id));
        Assert.Equal(150, Assert.Single(fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true)).UnitCostMinor);

        var old = fx.Purchases.GetById(original.Id)!;
        Assert.Equal(1_900, old.TotalCostMinor);
        Assert.Equal(1_900, old.ReturnedValueMinor);
        Assert.False(old.IsCancelled);
        Assert.Equal(0, old.CollectibleRemainingMinor);

        // Saving again with the same request posts nothing more.
        Assert.Equal(corrected.Id, service.Correct(draft, request).Id);
        Assert.Equal(10, Stock(fx, med.Id));

        // The new invoice shares its batch with the returned one and can still be corrected or cancelled.
        service.Cancel(corrected.Id, "اختبار", fx.Admin.Id);
        Assert.Equal(0, Stock(fx, med.Id));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBalanced(fx);
    }

    [Fact]
    public void Correction_AfterASale_CopiesOnlyWhatIsStillThere()
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var original = Receive(fx, supplier.Id, paid: 0, discount: 200, items: Line(med.Id, 10, 200));
        Sell(fx, med.Id, 4);

        var draft = service.PrepareCorrection(original.Id, Catalog(fx));
        Assert.Equal(6, Assert.Single(draft.Lines).Item.Quantity);
        Assert.Equal(120, draft.DiscountMinor);
        Assert.Equal(["صنف"], draft.KeptMedicines);

        var corrected = service.Correct(draft, Request(fx, draft));
        Assert.Equal(1_080, corrected.TotalCostMinor);
        Assert.Equal(6, Stock(fx, med.Id));
        // Unchanged copy: the supplier is owed exactly what was owed before.
        Assert.Equal(1_800, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBalanced(fx);
    }

    [Fact]
    public void FailedCorrection_LeavesTheOriginalUntouched()
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var original = Receive(fx, supplier.Id, paid: 0, discount: 0, items: Line(med.Id, 10, 200));
        var draft = service.PrepareCorrection(original.Id, Catalog(fx));

        var broken = Request(fx, draft);
        broken.Items[0].MedicineId = "missing";
        Assert.ThrowsAny<Exception>(() => service.Correct(draft, broken));
        Assert.Equal(10, Stock(fx, med.Id));
        Assert.Empty(fx.Purchases.GetPurchaseReturnWorkspace(original.Id)!.Returns);

        // Sold between opening the copy and saving it.
        Sell(fx, med.Id, 1);
        Assert.Equal(PurchaseReturnRules.ExceedsReturnableMessage,
            Assert.Throws<ArgumentException>(() => service.Correct(draft, Request(fx, draft))).Message);
        Assert.Equal(9, Stock(fx, med.Id));
        Assert.Single(fx.Purchases.GetRecent());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void Copy_KeepsPacksMixedQuantitiesAndTotals(int soldUnits)
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var other = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var original = Receive(fx, supplier.Id, paid: 0, discount: 0, items:
        [
            new PurchaseCreateItemRequest
            {
                MedicineId = med.Id, BatchNumber = "P", ExpiryDate = Expiry, Quantity = 3, UnitCostMinor = 1_000,
                PackagingUnitNameAr = "باكت", PackagingFactor = 10
            },
            new PurchaseCreateItemRequest
            {
                MedicineId = other.Id, BatchNumber = "M", ExpiryDate = Expiry, Quantity = 23, UnitCostMinor = 1_000,
                PackagingUnitNameAr = "حبة", PackagingFactor = 1, PriceUnitFactor = 10,
                PackagingBreakdown = PackagingUnitRules.BreakdownToJson([new("باكت", 10, 2), new("حبة", 1, 3)])
            }
        ]);
        if (soldUnits > 0)
            Sell(fx, med.Id, soldUnits);

        var draft = service.PrepareCorrection(original.Id, Catalog(fx));
        var packs = draft.Lines[0].Item;
        Assert.Equal(30 - soldUnits, PurchaseReceivingRules.BaseQuantityOf(packs));
        Assert.Equal(1_000, packs.UnitCostMinor);
        Assert.Equal((30 - soldUnits) * 100, PurchaseReceivingRules.LineTotalOf(packs));
        Assert.Equal(soldUnits == 0, draft.Lines[0].Breakdown is null);
        Assert.Equal(500, PurchaseReceivingRules.BaseSalePriceOf(packs));
        var mixed = draft.Lines[1].Item;
        Assert.Equal(2_300, PurchaseReceivingRules.LineTotalOf(mixed));
        Assert.Equal("باكت", draft.Lines[1].PriceUnitName);

        service.Correct(draft, Request(fx, draft));
        Assert.Equal(original.TotalCostMinor, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBalanced(fx);
    }

    [Fact]
    public void Cancellation_ReversesStockDebtAndMoney_AndKeepsTheInvoiceInTheLog()
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var cashBefore = Cash(fx);
        var purchase = Receive(fx, supplier.Id, paid: 500, discount: 0, items: Line(med.Id, 10, 200));

        var preview = service.PreviewCancellation(purchase.Id);
        Assert.Equal((1_500, 500), (preview.DebtReliefMinor, preview.RefundMinor));
        var record = service.Cancel(purchase.Id, "أُدخلت مرتين", fx.Admin.Id);
        Assert.Equal("إلغاء الفاتورة: أُدخلت مرتين", record.ReturnReason);

        Assert.Equal(0, Stock(fx, med.Id));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(cashBefore, Cash(fx));
        var logged = Assert.Single(service.GetForPeriod(DateTime.Today, DateTime.Today));
        Assert.True(logged.IsCancelled);
        Assert.Equal("ملغاة", PurchaseReceivingRules.DescribeStatus(logged));
        Assert.Equal(PurchaseCorrectionRules.AlreadyCancelledMessage,
            Assert.Throws<InvalidOperationException>(() => service.Cancel(purchase.Id, "ثانية", fx.Admin.Id)).Message);
        Assert.Equal(PurchaseCorrectionRules.AlreadyCancelledMessage,
            Assert.Throws<InvalidOperationException>(() => service.PrepareCorrection(purchase.Id, Catalog(fx))).Message);
        AssertBalanced(fx);
    }

    [Fact]
    public void RiyalInvoice_IsCorrectedInItsOwnCurrency_AndCancelsToZero()
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد السعودية" });
        var accounts = new FinancialAccountRepository(fx.Factory, fx.UnitOfWork);
        var box = accounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "صندوق ريال", Kind = FinancialAccountKinds.Cash, CurrencyCode = "ر.س",
            OpeningBalanceMinor = 100_000, ExchangeRate = 400, ClientRequestId = "box", ActingUserId = fx.Admin.Id
        });
        var original = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, CurrencyCode = "ر.س", ExchangeRate = 400,
            DiscountMinor = 500, PaidAmountMinor = 2_000, FinancialAccountId = box.Id, Items = Line(med.Id, 10, 1_000)
        });

        var draft = service.PrepareCorrection(original.Id, Catalog(fx));
        Assert.Equal(("ر.س", 400m, 500L, 2_000L, 1_000L),
            (draft.CurrencyCode, draft.ExchangeRate, draft.DiscountMinor, draft.PaidMinor, draft.Lines[0].Item.UnitCostMinor));
        var request = Request(fx, draft);
        request.CurrencyCode = draft.CurrencyCode;
        request.ExchangeRate = draft.ExchangeRate;
        request.Items[0].UnitCostMinor = 900;
        var corrected = service.Correct(draft, request);

        Assert.Equal(8_500, corrected.ForeignTotalMinor);
        Assert.Equal(6_500, corrected.NativeRemainingMinor);
        Assert.Equal(0, fx.Purchases.GetById(original.Id)!.NativeRemainingMinor);
        Assert.Equal(original.ForeignTotalMinor, fx.Purchases.GetById(original.Id)!.NativeReturnedMinor);
        Assert.Equal(98_000, accounts.GetById(box.Id)!.ForeignBalanceMinor);

        service.Cancel(corrected.Id, "اختبار", fx.Admin.Id);
        Assert.Equal(100_000, accounts.GetById(box.Id)!.ForeignBalanceMinor);
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBalanced(fx);
    }

    [Fact]
    public void Cancellation_IsRefused_AfterASale_ForACashier_AndWithSeveralPayingAccounts()
    {
        using var fx = new TestDatabaseFixture();
        var service = new PurchaseReceivingService(fx.Purchases);
        var med = Medicine(fx);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var sold = Receive(fx, supplier.Id, paid: 0, discount: 0, items: Line(med.Id, 10, 200));
        Sell(fx, med.Id, 1);
        Assert.Equal(PurchaseCorrectionRules.CannotCancelMessage,
            Assert.Throws<InvalidOperationException>(() => service.Cancel(sold.Id, "سبب", fx.Admin.Id)).Message);

        var second = Medicine(fx);
        var twice = Receive(fx, supplier.Id, paid: 500, discount: 0, items: Line(second.Id, 10, 200));
        var cashier = fx.Users.Create("cancel-cashier", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => service.Cancel(twice.Id, "سبب", cashier.Id));

        new SupplierAccountService(fx.Suppliers, fx.Purchases).CollectPaymentForPurchase(
            supplier.Id, twice.Id, 300, PaymentMethods.Card, fx.Admin.Id, null, Guid.NewGuid().ToString("D"));
        Assert.Equal(PurchaseCorrectionRules.SeveralAccountsMessage,
            Assert.Throws<InvalidOperationException>(() => service.PreviewCancellation(twice.Id)).Message);
        Assert.Equal(10, Stock(fx, second.Id));
    }

    [Fact]
    public void Log_ShowsBothEndsOfThePeriod_AndCombinesItWithTheSearch()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx);
        var first = fx.SaveSupplier(new Supplier { Name = "شركة الندى" });
        var second = fx.SaveSupplier(new Supplier { Name = "مؤسسة الأمل" });
        Purchase At(DateTime local, string supplierId) => fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId, RecordedByUserId = fx.Admin.Id, PurchaseDateUtcOverride = local.ToUniversalTime(),
            Items = [Line(med.Id, 1, 100)[0]]
        });
        var before = At(new DateTime(2026, 3, 9, 23, 59, 0, DateTimeKind.Local), first.Id);
        var start = At(new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Local), first.Id);
        var end = At(new DateTime(2026, 3, 20, 23, 59, 0, DateTimeKind.Local), second.Id);
        var after = At(new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Local), second.Id);

        var from = new DateTime(2026, 3, 10);
        var to = new DateTime(2026, 3, 20);
        Assert.Equal([end.Id, start.Id], fx.Purchases.GetForPeriod(from, to).Select(p => p.Id));
        Assert.Equal([end.Id, start.Id], fx.Purchases.GetForPeriod(to, from).Select(p => p.Id));
        Assert.Equal([start.Id], fx.Purchases.GetForPeriod(from, to, "الندى").Select(p => p.Id));
        Assert.Empty(fx.Purchases.GetForPeriod(from, to, before.InvoiceNumber));
        Assert.Equal([after.Id], fx.Purchases.GetRecent(50, after.InvoiceNumber).Select(p => p.Id));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static List<PurchaseCreateItemRequest> Line(string medicineId, int quantity, long cost) =>
        [new() { MedicineId = medicineId, BatchNumber = "B1", ExpiryDate = Expiry, Quantity = quantity, UnitCostMinor = cost }];

    private static Purchase Receive(TestDatabaseFixture fx, string supplierId, long paid, long discount, List<PurchaseCreateItemRequest> items, string? notes = null) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId, RecordedByUserId = fx.Admin.Id, PaidAmountMinor = paid, DiscountMinor = discount, Notes = notes, Items = items
        });

    private static PurchaseCreateRequest Request(TestDatabaseFixture fx, PurchaseCorrectionDraft draft) => new()
    {
        SupplierId = draft.SupplierId, RecordedByUserId = fx.Admin.Id, Notes = draft.Notes,
        DiscountMinor = draft.DiscountMinor, PaidAmountMinor = draft.PaidMinor,
        PaymentMethod = draft.PaymentMethod ?? PaymentMethods.Cash, FinancialAccountId = draft.FinancialAccountId,
        ClientRequestId = "correct-" + draft.PurchaseId, Items = draft.Lines.Select(l => l.Item).ToList()
    };

    private static Func<string, PurchaseCorrectionMedicine> Catalog(TestDatabaseFixture fx) =>
        id => new PurchaseCorrectionMedicine("حبة", fx.Medicines.GetById(id)!.SalePriceMinor);

    private static Medicine Medicine(TestDatabaseFixture fx) =>
        fx.SaveMedicine(new Medicine { ArabicName = "صنف", SalePriceMinor = 500, DefaultPurchasePriceMinor = 100 });

    private static void Sell(TestDatabaseFixture fx, string medicineId, int quantity) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id, PaidAmountMinor = quantity * 500,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = quantity, UnitPriceMinor = 500 }]
        });

    private static int Stock(TestDatabaseFixture fx, string medicineId) =>
        fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true).Sum(b => b.QuantityRemaining);

    private static long Cash(TestDatabaseFixture fx) => Scalar(fx, """
        SELECT COALESCE(SUM(l.DebitMinor - l.CreditMinor), 0) FROM JournalLines l
        INNER JOIN Accounts a ON a.Id = l.AccountId INNER JOIN FinancialAccounts f ON f.AccountId = a.Id;
        """);

    private static void AssertBalanced(TestDatabaseFixture fx)
    {
        var report = new AccountingReportRepository(fx.Factory).CheckIntegrity();
        Assert.True(report.Ok, string.Join("\n", report.Findings.Where(f => f.IsError).Select(f => f.ToString())));
        Assert.Equal(0, Scalar(fx, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
    }

    private static long Scalar(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
