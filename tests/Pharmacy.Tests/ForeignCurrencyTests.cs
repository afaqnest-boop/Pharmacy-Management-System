using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Foreign cash boxes, currency transfers, supplier debts and collections in a foreign currency. Amounts are written in whole units.</summary>
public sealed class ForeignCurrencyTests
{
    private const string Sar = "ر.س";
    private const string Usd = "$";

    // ── Migration 35 ────────────────────────────────────────────────────────

    [Fact]
    public void Migration35_KeepsExistingRowsInTheBaseCurrency_AndRunsOnce()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "قديم", OpeningBalanceMinor = M(500) });
        PayOpening(fx, supplier, M(200), null, null, null);
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, "DELETE FROM SchemaMigrations WHERE Version >= 35;");
        }

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        var opening = Assert.Single(fx.Suppliers.GetOpeningBalances(supplier.Id));
        Assert.Null(opening.CurrencyCode);
        Assert.Equal(M(300), opening.RemainingMinor);
        Assert.Empty(fx.Suppliers.GetById(supplier.Id)!.ForeignDebts);
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 35;"));
        Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM JournalLines WHERE CurrencyCode IS NOT NULL OR ForeignMinor IS NOT NULL;"));
    }

    // ── Accounts and transfers ──────────────────────────────────────────────

    [Fact]
    public void SellingRiyals_AtABetterRate_BooksTheGain_AndReversalRestoresBothBoxes()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(1_000_000));
        var box = Box(fx, Sar, 1_000, 400);
        var cash = Cash(fx);

        var transfer = Transfers(fx).Create(Move(fx, box, cash, M(1_000), M(410_000)));

        Assert.Equal((0L, 0L), Balances(fx, box));
        Assert.Equal(M(1_410_000), Cash(fx).BalanceMinor);
        Assert.Equal(M(10_000), Income(fx));

        Transfers(fx).Reverse(new FinancialTransferReverseRequest
        {
            TransferId = transfer.Id, Reason = "خطأ", ClientRequestId = "rev", ActingUserId = fx.Admin.Id
        });
        Assert.Equal((M(400_000), M(1_000)), Balances(fx, box));
        Assert.Equal(M(1_000_000), Cash(fx).BalanceMinor);
        Assert.Equal(0, Income(fx));
        AssertHealthy(fx);
    }

    [Fact]
    public void OutflowsLeaveAtTheAverageCost_AndTheBoxCannotGoNegative()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(1_000_000));
        var box = Box(fx, Sar, 100, 400);
        Transfers(fx).Create(Move(fx, Cash(fx), box, M(42_000), M(100)));
        Assert.Equal((M(82_000), M(200)), Balances(fx, box));

        Transfers(fx).Create(Move(fx, box, Cash(fx), M(50), M(20_500)));
        Assert.Equal((M(61_500), M(150)), Balances(fx, box));
        Assert.Equal(0, Income(fx));

        Assert.ThrowsAny<Exception>(() => Transfers(fx).Create(Move(fx, box, Cash(fx), M(151), M(60_000))));
        Assert.Equal((M(61_500), M(150)), Balances(fx, box));
        AssertHealthy(fx);
    }

    [Fact]
    public void ForeignBox_IsCountedInItsOwnCurrency()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000));
        var box = Box(fx, Sar, 100, 400);
        var cashboxes = new CashboxRepository(fx.Factory, fx.UnitOfWork);

        var count = cashboxes.RecordCount(new CashCountRequest
        {
            CountedMinor = M(90), FinancialAccountId = box.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "count"
        });
        Assert.Equal(M(100), count.ExpectedMinor);
        Assert.Equal(-M(10), count.DifferenceMinor);
        Assert.Equal(Sar, count.CurrencyCode);
        cashboxes.Approve(count.Id, fx.Admin.Id);

        Assert.Equal((M(36_000), M(90)), Balances(fx, box));
        Assert.Equal(M(10_000), Cash(fx).BalanceMinor);
        AssertHealthy(fx);
    }

    // ── Vouchers ────────────────────────────────────────────────────────────

    [Fact]
    public void Vouchers_OnARiyalBox_MoveItsBalance_AppearInItsStatement_AndReverse()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000));
        var box = Box(fx, Sar, 100, 400);
        var cashboxes = new CashboxRepository(fx.Factory, fx.UnitOfWork);

        var receipt = cashboxes.PostVoucher(Voucher(fx, CashVoucherTypes.Receipt, box, 50, 410));
        Assert.Equal((M(20_500), Sar, (long?)M(50), (decimal?)410m), (receipt.AmountMinor, receipt.CurrencyCode, receipt.ForeignMinor, receipt.ExchangeRate));
        Assert.Equal((M(60_500), M(150)), Balances(fx, box));

        // Leaves at the average cost; the gap from the voucher rate is an exchange gain.
        var payment = cashboxes.PostVoucher(Voucher(fx, CashVoucherTypes.Payment, box, 150, 410));
        Assert.Equal((0L, 0L), Balances(fx, box));
        Assert.Equal(M(1_000), Income(fx));

        var statement = cashboxes.GetStatement(ReportPeriod.Days(DateTime.Today, DateTime.Today), foreignCashAccountId: box.Id);
        Assert.Equal((Sar, 0L), (statement.CurrencyCode, statement.ClosingMinor));
        Assert.Equal(("وارد", M(50)), Assert.Single(statement.Rows, r => r.ReferenceNumber == receipt.VoucherNumber) is var i ? (i.Direction, i.AmountMinor) : default);
        Assert.Equal(("صادر", M(150)), Assert.Single(statement.Rows, r => r.ReferenceNumber == payment.VoucherNumber) is var o ? (o.Direction, o.AmountMinor) : default);
        Assert.DoesNotContain(cashboxes.GetStatement(DateTime.Today, DateTime.Today).Rows, r => r.SourceId == receipt.Id);

        var reversal = cashboxes.ReverseVoucher(new CashVoucherReverseRequest
        {
            VoucherId = payment.Id, Reason = "خطأ", ActingUserId = fx.Admin.Id, ClientRequestId = "rev"
        });
        Assert.Equal((Sar, (long?)M(150)), (reversal.CurrencyCode, reversal.ForeignMinor));
        Assert.Equal((M(60_500), M(150)), Balances(fx, box));
        Assert.Equal(0, Income(fx));
        Assert.Equal((decimal?)410m, cashboxes.ListVouchers().Single(v => v.Id == receipt.Id).ExchangeRate);
        Assert.Equal(M(10_000), Cash(fx).BalanceMinor);
        AssertHealthy(fx);
    }

    [Fact]
    public void Vouchers_RefuseOverdraft_MissingAmounts_AndACashierRate()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000));
        var box = Box(fx, Sar, 100, 400);
        var cashboxes = new CashboxRepository(fx.Factory, fx.UnitOfWork);

        Assert.Throws<InvalidOperationException>(() => cashboxes.PostVoucher(Voucher(fx, CashVoucherTypes.Payment, box, 101, 400)));
        Assert.Throws<ArgumentException>(() => cashboxes.PostVoucher(Voucher(fx, CashVoucherTypes.Receipt, box, 10, 0)));
        Assert.Throws<ArgumentException>(() => cashboxes.PostVoucher(Voucher(fx, CashVoucherTypes.Receipt, Cash(fx), 10, 400)));
        var baseOnly = Voucher(fx, CashVoucherTypes.Receipt, box, 10, 400);
        (baseOnly.AmountMinor, baseOnly.ForeignMinor) = (M(4_000), null);
        Assert.Throws<ArgumentException>(() => cashboxes.PostVoucher(baseOnly));

        var cashier = fx.Users.Create("fx-cashier", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        CashVoucherRequest ByCashier(decimal rate)
        {
            var request = Voucher(fx, CashVoucherTypes.Receipt, box, 10, rate);
            request.ActingUserId = cashier.Id;
            return request;
        }
        Assert.Throws<InvalidOperationException>(() => cashboxes.PostVoucher(ByCashier(400)));
        SetRate(fx, 400);
        Assert.Throws<InvalidOperationException>(() => cashboxes.PostVoucher(ByCashier(390)));
        Assert.Equal((M(40_000), M(100)), Balances(fx, box));
        cashboxes.PostVoucher(ByCashier(400));
        Assert.Equal((M(44_000), M(110)), Balances(fx, box));
        AssertHealthy(fx);
    }

    [Fact]
    public void Voucher_WithATypedCategory_AddsItOnce_AndReusesKnownNames()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000));
        var cashboxes = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        CashVoucher Post(string type, string? category) => cashboxes.PostVoucher(new CashVoucherRequest
        {
            VoucherType = type, AmountMinor = M(100), CategoryName = category, Description = "سند",
            ActingUserId = fx.Admin.Id, ClientRequestId = Guid.NewGuid().ToString("D")
        });

        var first = Post(CashVoucherTypes.Payment, "  ضيافة   الموظفين ");
        Assert.Equal("ضيافة الموظفين", first.CategoryNameAr);
        Assert.Equal(first.CategoryId, Post(CashVoucherTypes.Payment, "ضيافة الموظفين").CategoryId);
        Assert.Equal("cat-rent", Post(CashVoucherTypes.Payment, "إيجار").CategoryId);
        Assert.NotEqual(first.CategoryId, Post(CashVoucherTypes.Receipt, "ضيافة الموظفين").CategoryId);
        Assert.Equal(AccountCodes.OtherExpense, Assert.Single(cashboxes.ListCategories(VoucherCategoryKinds.Payment), c => c.NameAr == "ضيافة الموظفين").AccountCode);
        Assert.Equal(AccountCodes.OtherIncome, Assert.Single(cashboxes.ListCategories(VoucherCategoryKinds.Receipt), c => c.NameAr == "ضيافة الموظفين").AccountCode);
        Assert.Throws<ArgumentException>(() => Post(CashVoucherTypes.Payment, "  "));
        Assert.Throws<ArgumentException>(() => Post(CashVoucherTypes.Payment, new string('ا', 61)));
        AssertHealthy(fx);
    }

    private static CashVoucherRequest Voucher(TestDatabaseFixture fx, string type, FinancialAccount account, decimal amount, decimal rate) => new()
    {
        VoucherType = type, ForeignMinor = M(amount), ExchangeRate = rate, FinancialAccountId = account.Id, Description = "سند",
        CategoryId = new CashboxRepository(fx.Factory, fx.UnitOfWork).ListCategories(type)[0].Id,
        ActingUserId = fx.Admin.Id, ClientRequestId = Guid.NewGuid().ToString("D")
    };

    // ── Collections ─────────────────────────────────────────────────────────

    [Fact]
    public void Checkout_PaidInRiyals_GivesChangeFromTheBaseCashbox()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(50_000));
        var box = Box(fx, Sar, 0, 0);
        SetRate(fx, 400);
        var med = Stock(fx, 38_000);

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            FinancialAccountId = box.Id,
            ForeignTenderedMinor = M(100),
            ExchangeRate = 400,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = M(38_000) }]
        });

        Assert.Equal(M(38_000), sale.PaidAmountMinor);
        Assert.Equal(M(2_000), sale.ChangeAmountMinor);
        Assert.Equal(SalePaymentStatuses.Paid, sale.PaymentStatus);
        Assert.Contains("100", sale.ForeignPaidText);
        Assert.Equal((M(40_000), M(100)), Balances(fx, box));
        Assert.Equal(M(48_000), Cash(fx).BalanceMinor);
        Assert.Equal(400m, Rate(fx, Sar));
        AssertHealthy(fx);

        // The customer brings it back and gets riyals at today's rate, which the box holds at its average cost.
        SetRate(fx, 380);
        Assert.Throws<InvalidOperationException>(() => Refund(M(95)));
        Refund(M(100));
        Assert.Equal((0L, 0L), Balances(fx, box));
        AssertHealthy(fx);

        void Refund(long foreign) =>
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "ret", Reason = "إرجاع",
            RefundMethod = PaymentMethods.Cash, FinancialAccountId = box.Id, RefundForeignMinor = foreign,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });
    }

    [Fact]
    public void SaleRate_IsTheManagers_AndNoOtherRateIsAccepted()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(50_000));
        var box = Box(fx, Sar, 0, 0);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل", OpeningDebtMinor = M(30_000) });
        var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
        void Collect(decimal rate) => accounts.CollectOutstandingDebt(customer.Id, M(4_000), PaymentMethods.Cash, fx.Admin.Id,
            financialAccountId: box.Id, foreignMinor: M(10), exchangeRate: rate);

        Assert.Contains("لم يحدد المدير", Assert.Throws<InvalidOperationException>(() => Collect(400)).Message);
        SetRate(fx, 400);
        Assert.Throws<InvalidOperationException>(() => Collect(450));
        Assert.Equal(M(30_000), fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Collect(400);
        Assert.Equal(M(26_000), fx.Customers.GetById(customer.Id)!.BalanceMinor);

        Assert.ThrowsAny<Exception>(() => new FinancialAccountRepository(fx.Factory, fx.UnitOfWork).SetSaleRates(new Dictionary<string, decimal> { [Sar] = 500 }, "not-a-manager"));
        Assert.Equal(400m, new FinancialAccountRepository(fx.Factory, fx.UnitOfWork).SaleRates()[Sar]);
        SetRate(fx, 0);
        Assert.Empty(new FinancialAccountRepository(fx.Factory, fx.UnitOfWork).SaleRates());
    }

    private static void SetRate(TestDatabaseFixture fx, decimal rate) =>
        new FinancialAccountRepository(fx.Factory, fx.UnitOfWork).SetSaleRates(new Dictionary<string, decimal> { [Sar] = rate }, fx.Admin.Id);

    [Fact]
    public void Checkout_InRiyals_ThatDoesNotDivideEvenly_IsStillFullyPaid()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(50_000));
        var box = Box(fx, Sar, 0, 0);
        var med = Stock(fx, 1_000);
        const decimal rate = 427;
        SetRate(fx, rate);

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            FinancialAccountId = box.Id,
            ForeignTenderedMinor = ExchangeRules.ForeignFor(M(1_000), rate),
            ExchangeRate = rate,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = M(1_000) }]
        });

        Assert.Equal(M(1_000), sale.PaidAmountMinor);
        Assert.Equal(0, sale.ChangeAmountMinor);
        AssertHealthy(fx);
    }

    [Fact]
    public void CustomerDebt_IsCollectedInRiyals()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(50_000));
        var box = Box(fx, Sar, 0, 0);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل", OpeningDebtMinor = M(30_000) });
        var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
        SetRate(fx, 400);

        var part = accounts.CollectOutstandingDebt(customer.Id, M(20_000), PaymentMethods.Cash, fx.Admin.Id,
            financialAccountId: box.Id, foreignMinor: M(50), exchangeRate: 400);
        Assert.Equal(0, part.ChangeMinor);
        Assert.Equal(M(10_000), fx.Customers.GetById(customer.Id)!.BalanceMinor);

        var rest = accounts.CollectOutstandingDebt(customer.Id, M(10_000), PaymentMethods.Cash, fx.Admin.Id,
            financialAccountId: box.Id, foreignMinor: M(30), exchangeRate: 400);
        Assert.Equal(M(2_000), rest.ChangeMinor);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal((M(32_000), M(80)), Balances(fx, box));
        Assert.Equal(M(48_000), Cash(fx).BalanceMinor);
        AssertHealthy(fx);
    }

    [Fact]
    public void ForeignBox_NeedsItsForeignAmount_AndTheBaseCashboxRefusesOne()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(50_000));
        var box = Box(fx, Sar, 0, 0);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل", OpeningDebtMinor = M(30_000) });
        var accounts = new CustomerAccountService(fx.Customers, fx.Sales);

        Assert.Throws<ArgumentException>(() => accounts.CollectOutstandingDebt(
            customer.Id, M(100), PaymentMethods.Cash, fx.Admin.Id, financialAccountId: box.Id));
        Assert.Throws<ArgumentException>(() => accounts.CollectOutstandingDebt(
            customer.Id, M(100), PaymentMethods.Cash, fx.Admin.Id, foreignMinor: M(1), exchangeRate: 400));
        Assert.Equal(M(30_000), fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    // ── Supplier debts ──────────────────────────────────────────────────────

    [Fact]
    public void OpeningDebts_AreOnePerCurrency_AndEachIsPaidOnItsOwn()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(1_000_000));
        var supplier = fx.SaveSupplier(new Supplier
        {
            Name = "مورد",
            OpeningBalanceMinor = M(5_000),
            ForeignOpenings =
            [
                new SupplierForeignOpening { CurrencyCode = Sar, AmountMinor = M(1_000), ExchangeRate = 400 },
                new SupplierForeignOpening { CurrencyCode = Usd, AmountMinor = M(100), ExchangeRate = 1_500 }
            ]
        });
        Assert.Equal(M(5_000 + 400_000 + 150_000), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        // 1,000 riyals recorded at 400; 500 of them paid in base money at 410.
        var payment = PayOpening(fx, supplier, M(500), Sar, null, M(205_000));

        Assert.Equal(M(200_000), payment.AmountMinor);
        Assert.Equal(410m, payment.ExchangeRate);
        var saved = fx.Suppliers.GetById(supplier.Id)!;
        Assert.Equal(M(5_000 + 200_000 + 150_000), saved.BalanceMinor);
        Assert.Equal(M(5_000), saved.BaseCurrencyDebtMinor);
        Assert.Equal(M(500), saved.ForeignDebts.Single(d => d.CurrencyCode == Sar).ForeignMinor);
        Assert.Equal(M(100), saved.ForeignDebts.Single(d => d.CurrencyCode == Usd).ForeignMinor);
        Assert.Equal(M(795_000), Cash(fx).BalanceMinor);
        Assert.Equal(-M(5_000), Income(fx));

        // Too much, and the same currency twice, are refused.
        Assert.Throws<ArgumentException>(() => PayOpening(fx, supplier, M(501), Sar, null, M(205_000)));
        saved.ForeignOpenings = [new SupplierForeignOpening { CurrencyCode = Sar, AmountMinor = M(1), ExchangeRate = 400 }];
        Assert.Throws<InvalidOperationException>(() => fx.SaveSupplier(saved));
        AssertHealthy(fx);
    }

    [Fact]
    public void RiyalDebt_PaidFromTheRiyalBox_UsesTheBoxAverageCost()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000));
        var box = Box(fx, Sar, 600, 390);
        var supplier = Owe(fx, Sar, 1_000, 400);

        PayOpening(fx, supplier, M(500), Sar, box, null);

        Assert.Equal((M(39_000), M(100)), Balances(fx, box));
        Assert.Equal(M(5_000), Income(fx));
        Assert.Equal(M(200_000), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertHealthy(fx);
    }

    [Fact]
    public void BaseDebt_IsPaidFromTheRiyalBox_AndDollarDebtToo()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000));
        var box = Box(fx, Sar, 1_000, 400);
        var supplier = fx.SaveSupplier(new Supplier
        {
            Name = "مورد", OpeningBalanceMinor = M(41_000),
            ForeignOpenings = [new SupplierForeignOpening { CurrencyCode = Usd, AmountMinor = M(100), ExchangeRate = 1_500 }]
        });

        PayOpening(fx, supplier, M(41_000), null, box, M(100));
        Assert.Equal(M(1_000), Income(fx));
        PayOpening(fx, supplier, M(100), Usd, box, M(380));

        Assert.Equal(M(1_000 - 2_000), Income(fx));
        Assert.Equal((M(208_000), M(520)), Balances(fx, box));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Empty(fx.Suppliers.GetById(supplier.Id)!.ForeignDebts);
        AssertHealthy(fx);
    }

    [Fact]
    public void CrossCurrencyPayment_NeedsThePaidAmount_AndOneCurrencyPerPayment()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(1_000_000));
        var supplier = Owe(fx, Sar, 100, 400);

        Assert.Throws<ArgumentException>(() => PayOpening(fx, supplier, M(10), Sar, null, null));
        Assert.Throws<ArgumentException>(() => PayOpening(fx, supplier, M(10), null, null, null));
        Assert.Throws<ArgumentException>(() => PayOpening(fx, supplier, M(10), Usd, null, M(4_000)));
        Assert.Equal(M(40_000), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertHealthy(fx);
    }

    [Fact]
    public void RiyalInvoice_StocksAtBaseCost_AndClearsToZeroAfterPaymentsAndReturn()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(1_000_000));
        var box = Box(fx, Sar, 1_000, 400);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد السعودية" });
        var med = fx.SaveMedicine(new Medicine { ArabicName = "مستورد", SalePriceMinor = M(5_000) });

        var purchase = Buy(fx, supplier, med, qty: 10, cost: 10, Sar, 400, paid: 20, box);

        Assert.Equal(M(100), purchase.ForeignTotalMinor);
        Assert.Equal(M(40_000), purchase.TotalCostMinor);
        Assert.Equal(M(80), purchase.NativeRemainingMinor);
        Assert.Equal(M(4_000), purchase.Items[0].UnitCostMinor);
        Assert.Equal(M(100), purchase.Items[0].ForeignLineTotalMinor);
        Assert.Equal(M(32_000), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        // One returned unit cancels its share of the riyal debt.
        fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id, ActingUserId = fx.Admin.Id, ClientRequestId = "pret", Reason = "تالف",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = purchase.Items[0].Id, Quantity = 1 }]
        });
        var after = fx.Purchases.GetById(purchase.Id)!;
        Assert.Equal(M(70), after.NativeRemainingMinor);
        Assert.Equal(M(28_000), fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        var service = new SupplierAccountService(fx.Suppliers, fx.Purchases);
        service.CollectPaymentForPurchase(supplier.Id, purchase.Id, M(30), PaymentMethods.Cash, fx.Admin.Id,
            financialAccountId: box.Id, debtCurrencyCode: Sar);
        service.CollectPaymentForPurchase(supplier.Id, purchase.Id, M(40), PaymentMethods.Cash, fx.Admin.Id,
            debtCurrencyCode: Sar, paidMinor: M(17_000));

        after = fx.Purchases.GetById(purchase.Id)!;
        Assert.Equal(0, after.NativeRemainingMinor);
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Empty(service.GetAccount(supplier.Id).OutstandingPurchases);
        Assert.Equal(-M(1_000), Income(fx));

        var statement = fx.PartyStatements.GetSupplierStatement(supplier.Id, DateTime.Today, DateTime.Today, Sar);
        Assert.Equal(Sar, statement.CurrencyCode);
        Assert.Equal(M(100), statement.PeriodDebitMinor);
        Assert.Equal(0, statement.ClosingBalanceMinor);
        Assert.Single(fx.PartyStatements.GetSupplierStatement(supplier.Id, DateTime.Today, DateTime.Today).Lines);
        AssertHealthy(fx);
    }

    [Theory]
    [InlineData(3, 3.33, 427.35, 1.11)]
    [InlineData(7, 0.07, 139.7, 0.01)]
    [InlineData(1, 999.99, 0.35, 333.33)]
    public void UnevenRates_NeverLeaveADebtBehind(int qty, double cost, double rate, double step)
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, M(10_000_000));
        var supplier = fx.SaveSupplier(new Supplier { Name = "كسور" });
        var med = fx.SaveMedicine(new Medicine { ArabicName = "كسور", SalePriceMinor = M(5_000) });
        var purchase = Buy(fx, supplier, med, qty, (decimal)cost, Sar, (decimal)rate, paid: 0, null);
        var service = new SupplierAccountService(fx.Suppliers, fx.Purchases);

        for (var i = 0; i < 100 && fx.Purchases.GetById(purchase.Id)!.NativeRemainingMinor is > 0 and var left; i++)
        {
            var part = Math.Min(left, Money.FromDecimal((decimal)step));
            service.CollectPaymentForPurchase(supplier.Id, purchase.Id, part, PaymentMethods.Cash, fx.Admin.Id,
                debtCurrencyCode: Sar, paidMinor: ExchangeRules.ToBase(part, (decimal)rate));
        }

        var done = fx.Purchases.GetById(purchase.Id)!;
        Assert.Equal((0L, 0L), (done.NativeRemainingMinor, done.CollectibleRemainingMinor));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertHealthy(fx);
    }

    // ── Opening day and guards ──────────────────────────────────────────────

    [Fact]
    public void OpeningTheCashbox_AfterSupplierOpeningBalances_DoesNotChangePayables()
    {
        using var fx = new TestDatabaseFixture();
        fx.SaveSupplier(new Supplier
        {
            Name = "مورد", OpeningBalanceMinor = M(5_000),
            ForeignOpenings = [new SupplierForeignOpening { CurrencyCode = Sar, AmountMinor = M(10), ExchangeRate = 400 }]
        });
        var preview = new CashboxRepository(fx.Factory, fx.UnitOfWork).PreviewOpening(0);
        Assert.Equal(M(9_000), preview.PayablesDerivedMinor);
        Assert.DoesNotContain(preview.Discrepancies, d => d.Contains("مورد"));

        OpenCashbox(fx, 0);
        var payables = new AccountingReportRepository(fx.Factory).GetTrialBalance().Single(r => r.AccountCode == AccountCodes.Payables);
        Assert.Equal(M(9_000), Math.Abs(payables.DebitMinor - payables.CreditMinor));
        AssertHealthy(fx);
    }

    [Fact]
    public void Settings_KeepTheBaseCurrencyAndUsedCurrencies_WhileForeignRecordsExist()
    {
        using var fx = new TestDatabaseFixture();
        var settings = fx.Settings.GetSettings();
        settings.CustomCurrencies = [new CurrencyOption("ليرة", "ل.ت")];
        fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id);
        Owe(fx, "ل.ت", 100, 10);

        settings = fx.Settings.GetSettings();
        settings.CurrencySymbol = Sar;
        Assert.Contains("العملة الأساسية", Assert.Throws<InvalidOperationException>(() => fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id)).Message);

        settings = fx.Settings.GetSettings();
        settings.CustomCurrencies = [];
        Assert.Contains("ليرة", Assert.Throws<InvalidOperationException>(() => fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id)).Message);

        settings = fx.Settings.GetSettings();
        settings.PharmacyName = "اسم جديد";
        fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id);
        Assert.Equal("اسم جديد", fx.Settings.GetSettings().PharmacyName);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static long M(decimal units) => Money.FromDecimal(units);

    private static FinancialTransferRepository Transfers(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static FinancialAccount Box(TestDatabaseFixture fx, string currency, decimal opening, decimal rate) =>
        new FinancialAccountRepository(fx.Factory, fx.UnitOfWork).Create(new FinancialAccountCreateRequest
        {
            NameAr = "صندوق " + currency, Kind = FinancialAccountKinds.Cash, CurrencyCode = currency,
            OpeningBalanceMinor = M(opening), ExchangeRate = rate,
            ClientRequestId = Guid.NewGuid().ToString("D"), ActingUserId = fx.Admin.Id
        });

    private static FinancialAccount Cash(TestDatabaseFixture fx) =>
        new FinancialAccountRepository(fx.Factory).List().Single(a => a.AccountCode == AccountCodes.Cash);

    private static (long Base, long Foreign) Balances(TestDatabaseFixture fx, FinancialAccount account)
    {
        var current = new FinancialAccountRepository(fx.Factory).GetById(account.Id)!;
        return (current.BalanceMinor, current.ForeignBalanceMinor);
    }

    private static FinancialTransferRequest Move(TestDatabaseFixture fx, FinancialAccount from, FinancialAccount to, long sent, long received) => new()
    {
        FromFinancialAccountId = from.Id, ToFinancialAccountId = to.Id, AmountMinor = sent, ReceivedMinor = received,
        ClientRequestId = Guid.NewGuid().ToString("D"), ActingUserId = fx.Admin.Id
    };

    private static void OpenCashbox(TestDatabaseFixture fx, long counted) =>
        new CashboxRepository(fx.Factory, fx.UnitOfWork).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted, ActingUserId = fx.Admin.Id, ClientRequestId = "open"
        });

    private static Medicine Stock(TestDatabaseFixture fx, decimal price)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء", SalePriceMinor = M(price) });
        fx.AdjustBatch(med.Id, "B1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 100, StockMovementTypes.Adjustment);
        return med;
    }

    private static Supplier Owe(TestDatabaseFixture fx, string currency, decimal amount, decimal rate) => fx.SaveSupplier(new Supplier
    {
        Name = "دائن", ForeignOpenings = [new SupplierForeignOpening { CurrencyCode = currency, AmountMinor = M(amount), ExchangeRate = rate }]
    });

    private static Purchase Buy(
        TestDatabaseFixture fx, Supplier supplier, Medicine med, int qty, decimal cost, string currency, decimal rate, decimal paid, FinancialAccount? from) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, CurrencyCode = currency, ExchangeRate = rate,
            PaidAmountMinor = M(paid), FinancialAccountId = from?.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id, BatchNumber = "F1", ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = qty, UnitCostMinor = M(cost), UnitSalePriceMinor = med.SalePriceMinor
                }
            ]
        });

    /// <summary>Pays the opening balance in <paramref name="debtCurrency"/>, or the first one when the test passes a currency the supplier does not have.</summary>
    private static PurchasePayment PayOpening(
        TestDatabaseFixture fx, Supplier supplier, long amount, string? debtCurrency, FinancialAccount? from, long? paid)
    {
        var openings = fx.Suppliers.GetOpeningBalances(supplier.Id);
        var opening = openings.FirstOrDefault(o => o.CurrencyCode == debtCurrency) ?? openings[0];
        return new SupplierAccountService(fx.Suppliers, fx.Purchases).CollectPaymentForOpeningBalance(
            supplier.Id, opening.Id, amount, PaymentMethods.Cash, fx.Admin.Id,
            financialAccountId: from?.Id, debtCurrencyCode: debtCurrency, paidMinor: paid);
    }

    /// <summary>Net exchange result: gains minus losses.</summary>
    private static long Income(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        return Scalar(conn, """
            SELECT COALESCE(SUM(l.CreditMinor - l.DebitMinor), 0) FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId WHERE a.Code IN ('4960', '5910');
            """);
    }

    private static decimal Rate(TestDatabaseFixture fx, string currency)
    {
        using var conn = fx.Factory.OpenConnection();
        return Pharmacy.Data.Accounting.ForeignLedger.LoadRates(conn, null)[currency];
    }

    private static void AssertHealthy(TestDatabaseFixture fx)
    {
        var report = new AccountingReportRepository(fx.Factory).CheckIntegrity();
        Assert.True(report.Ok, string.Join("\n", report.Findings.Where(f => f.IsError).Select(f => f.ToString())));
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM (SELECT 1 FROM JournalLines GROUP BY JournalEntryId HAVING SUM(DebitMinor) <> SUM(CreditMinor));"));
        // The payables ledger always equals what the supplier cards say.
        Assert.Equal(
            Scalar(conn, "SELECT COALESCE(SUM(BalanceMinor), 0) FROM Suppliers;"),
            Scalar(conn, "SELECT COALESCE(SUM(l.CreditMinor - l.DebitMinor), 0) FROM JournalLines l INNER JOIN Accounts a ON a.Id = l.AccountId WHERE a.Code = '2100';"));
    }

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
