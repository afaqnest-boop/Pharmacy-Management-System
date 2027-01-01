using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class SalesControlsAndOpeningBalanceTests
{
    // ── POS alerts ───────────────────────────────────────────────────────────

    [Fact]
    public void NearExpiry_CountsTodayThroughTheAlertWindow_Only()
    {
        var today = new DateTime(2026, 12, 20);
        Assert.True(SaleAlertRules.IsNearExpiry("2026-12-20", today, 90));
        Assert.True(SaleAlertRules.IsNearExpiry("2027-03-20", today, 90));
        Assert.False(SaleAlertRules.IsNearExpiry("2027-03-21", today, 90));
        Assert.False(SaleAlertRules.IsNearExpiry("2026-12-19", today, 90));
        Assert.False(SaleAlertRules.IsNearExpiry(null, today, 90));
        Assert.False(SaleAlertRules.IsNearExpiry("20/12/2026", today, 90));
        Assert.True(SaleAlertRules.IsNearExpiry("2027-01-19", today, 30));
        Assert.False(SaleAlertRules.IsNearExpiry("2027-01-20", today, 30));
        // Invalid windows fall back to the 90-day default.
        Assert.True(SaleAlertRules.IsNearExpiry("2027-03-20", today, 0));
        Assert.Equal(90, SaleAlertRules.DaysUntilExpiry("2027-03-20", today));
        Assert.Contains("اليوم", SaleAlertRules.NearExpiryMessage("دواء", "2026-12-20", 0));
        Assert.Contains("12 يوماً", SaleAlertRules.NearExpiryMessage("دواء", "2027-01-01", 12));
    }

    [Fact]
    public void DiscountThreshold_ComparesExactAmounts_AndDefaultsTo15Percent()
    {
        Assert.Equal(15m, SaleAlertRules.DefaultDiscountAlertPercent);
        Assert.Equal(15m, SaleAlertRules.NormalizeDiscountAlertPercent(0));
        Assert.Equal(100m, SaleAlertRules.NormalizeDiscountAlertPercent(250));
        Assert.False(SaleAlertRules.ExceedsDiscountThreshold(1_500, 10_000, 15));
        Assert.True(SaleAlertRules.ExceedsDiscountThreshold(1_501, 10_000, 15));
        Assert.False(SaleAlertRules.ExceedsDiscountThreshold(0, 10_000, 15));
        Assert.False(SaleAlertRules.ExceedsDiscountThreshold(500, 0, 15));
        Assert.True(SaleAlertRules.ExceedsDiscountThreshold(2_100, 10_000, 20));
        Assert.Equal(15.3m, SaleAlertRules.DiscountPercent(1_530, 10_000));
        Assert.Equal("20%", SaleAlertRules.FormatPercent(20m));
        var message = SaleAlertRules.DiscountThresholdMessage(25m, 15m);
        Assert.Contains("25%", message);
        Assert.Contains("15%", message);
        Assert.Contains("سبب الخصم إلزامي", message);
    }

    [Fact]
    public void Settings_DefaultToNinetyDaysFifteenPercentAndWarn_AndRoundTrip()
    {
        using var fx = new TestDatabaseFixture();
        var defaults = fx.Settings.GetSettings();
        Assert.Equal(90, defaults.ExpiryAlertDays);
        Assert.Equal(15m, defaults.DiscountAlertPercent);
        Assert.Equal(CustomerCreditRules.ModeWarn, defaults.CreditLimitMode);

        defaults.ExpiryAlertDays = 45;
        defaults.DiscountAlertPercent = 20m;
        defaults.CreditLimitMode = CustomerCreditRules.ModeBlock;
        fx.Settings.SaveSettings(defaults, enqueueSync: false, actingUserId: fx.Admin.Id);

        var saved = fx.Settings.GetSettings();
        Assert.Equal(45, saved.ExpiryAlertDays);
        Assert.Equal(20m, saved.DiscountAlertPercent);
        Assert.Equal(CustomerCreditRules.ModeBlock, saved.CreditLimitMode);
    }

    [Fact]
    public void DiscountReason_StaysMandatory_RegardlessOfThreshold()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء خصم", "BC-DISC6", 10_000);
        var error = Assert.Throws<ArgumentException>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            DiscountMinor = 500,
            PaidAmountMinor = 9_500,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 10_000 }]
        }));
        Assert.Equal("أدخل سبب الخصم", error.Message);
    }

    [Fact]
    public void DiscountAboveTheLimit_NeedsAManager_AndTheApprovalIsLogged()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء سقف", "BC-DISC7", 10_000);
        var cashier = fx.Users.Create("till", "Password123", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        var assistant = fx.Users.Create("assistant", "Password123", "مساعد", UserRoles.AssistantManager, actingUserId: fx.Admin.Id);
        Sale Sell(string userId, long discount, string? approver = null) => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = userId, DiscountMinor = discount, DiscountReason = "سبب", DiscountApprovedByUserId = approver,
            PaidAmountMinor = 10_000 - discount,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 10_000 }]
        });

        Sell(cashier.Id, 1_500);
        foreach (var discount in new[] { 1_501L, 10_000L })
            Assert.Contains("موافقة المدير", Assert.Throws<InvalidOperationException>(() => Sell(cashier.Id, discount)).Message);
        foreach (var notManager in new[] { cashier.Id, "لا أحد" })
            Assert.Equal(SaleAlertRules.DiscountApproverInvalidMessage,
                Assert.Throws<InvalidOperationException>(() => Sell(cashier.Id, 2_000, notManager)).Message);

        Assert.Equal(8_000, Sell(cashier.Id, 2_000, assistant.Id).NetTotalMinor);
        var log = new UserActivityRepository(fx.Factory).Search(new UserActivityQuery { Action = UserActivityActions.SaleCompleted }, 1).Single();
        Assert.EndsWith("وافق عليه: مساعد", log.Details);
        Assert.Equal(7_000, Sell(fx.Admin.Id, 3_000).NetTotalMinor);

        // The manager moves the limit in the settings.
        var settings = fx.Settings.GetSettings();
        settings.DiscountAlertPercent = 30m;
        fx.Settings.SaveSettings(settings, enqueueSync: false, actingUserId: fx.Admin.Id);
        Assert.Equal(7_500, Sell(cashier.Id, 2_500).NetTotalMinor);
    }

    // ── Sales log guidance ───────────────────────────────────────────────────

    [Fact]
    public void ActionGuide_PicksTheOnePathPerInvoiceStateAndRole()
    {
        Assert.Equal(SaleActionRoute.ViewOnly, SaleActionGuide.Advise(SaleStatuses.Voided, 1_000, 0, false, true).Route);
        Assert.Equal(SaleActionRoute.AdminRequired, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 0, false, false).Route);
        Assert.Equal(SaleActionRoute.AdminRequired, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 400, false, false).Route);
        Assert.Equal(SaleActionRoute.Void, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 0, false, true).Route);
        Assert.Equal(SaleActionRoute.ViewOnly, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 0, true, true).Route);
        Assert.Equal(SaleActionRoute.InvoiceReturn, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 400, false, true).Route);
        Assert.Equal(SaleActionRoute.QuickReturn, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 1_000, false, true).Route);

        Assert.Contains(SaleReturnRoutes.InvoiceReturnTitle, SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 400, false, true).Text);
        Assert.Contains("مرتجع سريع", SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 1_000, false, true).Text);
        Assert.Contains("المدير", SaleActionGuide.Advise(SaleStatuses.Completed, 1_000, 0, false, false).Text);
    }

    // ── Customer credit limit ────────────────────────────────────────────────

    [Fact]
    public void CreditCheck_OnlyFlagsNewDebtAboveALimit()
    {
        Assert.False(CustomerCreditRules.Evaluate(0, 90_000, 50_000).Exceeds);
        Assert.False(CustomerCreditRules.Evaluate(10_000, 4_000, 6_000).Exceeds);
        var over = CustomerCreditRules.Evaluate(10_000, 4_000, 7_000);
        Assert.True(over.Exceeds);
        Assert.Equal(11_000, over.ProjectedBalanceMinor);
        Assert.Equal(1_000, over.ExcessMinor);
        // Paying in full adds no debt, so a customer already over the limit can still buy for cash.
        Assert.False(CustomerCreditRules.Evaluate(10_000, 15_000, 0).Exceeds);
        Assert.Equal(CustomerCreditRules.ModeWarn, CustomerCreditRules.NormalizeMode(null));
        Assert.Equal(CustomerCreditRules.ModeBlock, CustomerCreditRules.NormalizeMode("block"));
    }

    [Fact]
    public void Migration30_KeepsExistingCustomersWithoutALimit_AndIsIdempotent()
    {
        using var fx = new TestDatabaseFixture();
        var existing = fx.SaveCustomer(new Customer { Name = "عميل قديم" });
        fx.Initializer.Initialize();

        Assert.Equal(0, Count(fx, $"SELECT CreditLimitMinor FROM Customers WHERE Id = '{existing.Id}';"));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 30;"));
        Assert.Equal(2, Count(fx, """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name IN ('SupplierOpeningBalances', 'SupplierOpeningBalancePaymentAllocations');
            """));
        Assert.Equal(0, fx.Customers.GetById(existing.Id)!.CreditLimitMinor);
    }

    [Fact]
    public void CreditLimit_IsSavedOnEdit_AndCannotBeNegative()
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "عميل بحد", CreditLimitMinor = 50_000 });
        Assert.Equal(50_000, fx.Customers.GetById(customer.Id)!.CreditLimitMinor);

        customer.CreditLimitMinor = 0;
        fx.SaveCustomer(customer);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.CreditLimitMinor);

        Assert.Throws<ArgumentException>(() => fx.SaveCustomer(new Customer { Name = "سالب", CreditLimitMinor = -1 }));
    }

    [Fact]
    public void WarnMode_AllowsCreditSaleAboveTheLimit()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء آجل", "BC-WARN6", 5_000);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل تحذير", CreditLimitMinor = 3_000 });

        var sale = CreditSale(fx, customer, med, paid: 1_000);

        Assert.Equal(4_000, sale.CollectibleRemainingMinor);
        Assert.Equal(4_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void BlockMode_RejectsCreditAboveTheLimit_WithoutTouchingStockOrBalance()
    {
        using var fx = new TestDatabaseFixture();
        SetCreditMode(fx, CustomerCreditRules.ModeBlock);
        var med = Seed(fx, "دواء منع", "BC-BLOCK6", 5_000);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل منع", CreditLimitMinor = 3_000 });
        var stockBefore = fx.Medicines.GetById(med.Id)!.TotalQuantity;

        var error = Assert.Throws<InvalidOperationException>(() => CreditSale(fx, customer, med, paid: 1_000));
        Assert.Contains("حد الائتمان", error.Message);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(stockBefore, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM Sales;"));

        // Within the limit, and a fully paid sale, both still go through.
        CreditSale(fx, customer, med, paid: 2_000);
        Assert.Equal(3_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        CreditSale(fx, customer, med, paid: 5_000);
        Assert.Equal(3_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void BlockMode_IgnoresCustomersWithoutALimit()
    {
        using var fx = new TestDatabaseFixture();
        SetCreditMode(fx, CustomerCreditRules.ModeBlock);
        var med = Seed(fx, "دواء بلا حد", "BC-NOLIM6", 5_000);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل بلا حد" });

        CreditSale(fx, customer, med, paid: 0);

        Assert.Equal(5_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    // ── Supplier opening balance ─────────────────────────────────────────────

    [Fact]
    public void ZeroOpeningBalance_CreatesSupplierOnly()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد جديد" });

        Assert.Equal(0, supplier.BalanceMinor);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM SupplierOpeningBalances;"));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'SupplierOpeningBalance';"));
    }

    [Fact]
    public void OpeningBalance_RaisesPayables_AgainstOpeningEquity_AndPassesTheIntegrityCheck()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, 1_000_000);
        var equityBefore = Account(fx, AccountCodes.OpeningEquity);
        var cashBefore = Account(fx, AccountCodes.Cash);

        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد برصيد", OpeningBalanceMinor = 250_000 });

        Assert.Equal(250_000, supplier.BalanceMinor);
        Assert.Equal(250_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        var opening = fx.Suppliers.GetOpeningBalance(supplier.Id)!;
        Assert.Equal(250_000, opening.AmountMinor);
        Assert.Equal(0, opening.PaidAmountMinor);
        Assert.Equal(-250_000, Account(fx, AccountCodes.Payables));
        Assert.Equal(equityBefore + 250_000, Account(fx, AccountCodes.OpeningEquity));
        Assert.Equal(cashBefore, Account(fx, AccountCodes.Cash));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM Purchases;"));
        Assert.Equal(1, Count(fx, $"SELECT COUNT(*) FROM SyncOutbox WHERE AggregateType = 'SupplierOpeningBalance' AND AggregateId = '{opening.Id}';"));

        var report = new AccountingReportRepository(fx.Factory).CheckIntegrity();
        Assert.True(report.Ok);
        Assert.DoesNotContain(report.Findings, f => f.Code is "AP" or "MISSING_SupplierOpeningBalances");
    }

    [Fact]
    public void OpeningBalance_IsRecordedOnce_AndIgnoredOnLaterEdits()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد قديم" });

        supplier.OpeningBalanceMinor = 40_000;
        fx.SaveSupplier(supplier);
        Assert.Equal(40_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        supplier.OpeningBalanceMinor = 99_000;
        supplier.Phone = "0770";
        fx.SaveSupplier(supplier);
        Assert.Equal(40_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM SupplierOpeningBalances;"));
        Assert.Equal(40_000, fx.Suppliers.GetOpeningBalance(supplier.Id)!.AmountMinor);

        Assert.Throws<ArgumentException>(() => fx.SaveSupplier(new Supplier { Name = "سالب", OpeningBalanceMinor = -5 }));
    }

    [Fact]
    public void OpeningBalance_IsPaidThroughSupplierPayments_AndCannotBeOverpaid()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, 1_000_000);
        var service = new SupplierAccountService(fx.Suppliers, fx.Purchases);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد للسداد", OpeningBalanceMinor = 100_000 });
        var other = fx.SaveSupplier(new Supplier { Name = "مورد آخر", OpeningBalanceMinor = 5_000 });
        var opening = service.GetOpeningBalance(supplier.Id)!;
        var otherOpening = service.GetOpeningBalance(other.Id)!;

        var payment = service.CollectPaymentForOpeningBalance(supplier.Id, opening.Id, 30_000, PaymentMethods.Cash, fx.Admin.Id, "دفعة أولى");

        Assert.Equal(70_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(30_000, service.GetOpeningBalance(supplier.Id)!.PaidAmountMinor);
        Assert.Equal(-75_000, Account(fx, AccountCodes.Payables));
        var allocation = Assert.Single(payment.Allocations);
        Assert.Equal(opening.Id, allocation.OpeningBalanceId);

        var account = service.GetAccount(supplier.Id);
        Assert.Equal(70_000, account.OpeningBalance!.RemainingMinor);
        var listed = Assert.Single(account.Payments);
        Assert.Equal(SupplierOpeningBalance.DisplayName, Assert.Single(listed.Allocations).PurchaseInvoiceNumber);

        var over = Assert.Throws<ArgumentException>(() =>
            service.CollectPaymentForOpeningBalance(supplier.Id, opening.Id, 70_001, PaymentMethods.Cash, fx.Admin.Id));
        Assert.Contains("أكبر من المتبقي", over.Message);
        Assert.Throws<InvalidOperationException>(() =>
            service.CollectPaymentForOpeningBalance(supplier.Id, otherOpening.Id, 1_000, PaymentMethods.Cash, fx.Admin.Id));

        service.CollectPaymentForOpeningBalance(supplier.Id, opening.Id, 70_000, PaymentMethods.Cash, fx.Admin.Id);
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(0, service.GetOpeningBalance(supplier.Id)!.RemainingMinor);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
        Assert.DoesNotContain(new AccountingReportRepository(fx.Factory).CheckIntegrity().Findings, f => f.Code == "AP");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static Sale CreditSale(TestDatabaseFixture fx, Customer customer, Medicine med, long paid) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = paid,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = med.SalePriceMinor }]
        });

    private static void SetCreditMode(TestDatabaseFixture fx, string mode)
    {
        var settings = fx.Settings.GetSettings();
        settings.CreditLimitMode = mode;
        fx.Settings.SaveSettings(settings, enqueueSync: false, actingUserId: fx.Admin.Id);
    }

    private static void OpenCashbox(TestDatabaseFixture fx, long counted) =>
        new CashboxRepository(fx.Factory, fx.UnitOfWork).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });

    private static Medicine Seed(TestDatabaseFixture fx, string name, string barcode, long price)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = name, Barcode = barcode, SalePriceMinor = price, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, price / 2, StockMovementTypes.PurchaseIn);
        return fx.Medicines.GetById(med.Id)!;
    }

    private static long Account(TestDatabaseFixture fx, string code)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, code);
    }

    private static long Count(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
