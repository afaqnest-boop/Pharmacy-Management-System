using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class CustomerDebtCollectionTests
{
    [Fact]
    public void OldestFirst_PaysOlderInvoiceBeforeNewerInvoice()
    {
        using var fx = Opened();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "ترتيب الدين" });
        var older = Unpaid(fx, med, customer, 1_000);
        var newer = Unpaid(fx, med, customer, 2_000);
        var accounts = Accounts(fx);

        var payment = accounts.CollectOutstandingDebt(customer.Id, 1_500, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "old-first");

        Assert.Equal(2, payment.Allocations.Count);
        Assert.Equal(1_000, payment.Allocations.Single(a => a.SaleId == older.Id).AmountMinor);
        Assert.Equal(500, payment.Allocations.Single(a => a.SaleId == newer.Id).AmountMinor);
        Assert.Equal(0, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == older.Id).CollectibleRemainingMinor);
        Assert.Equal(1_500, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == newer.Id).CollectibleRemainingMinor);
        Assert.Equal(1_500, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void MixedOpeningDebtAndInvoices_FollowsDocumentDate_AndSupportsPartialAndFullPayment()
    {
        using var fx = Opened();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "دين مختلط", OpeningDebtMinor = 3_000 });
        var sale = Unpaid(fx, med, customer, 2_000);
        var accounts = Accounts(fx);

        accounts.CollectOutstandingDebt(customer.Id, 3_500, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "mix-1");
        var mid = fx.Sales.GetCustomerAccount(customer.Id);
        Assert.Equal(0, mid.OpeningDebt!.RemainingMinor);
        Assert.Equal(1_500, mid.Sales.Single(s => s.Id == sale.Id).CollectibleRemainingMinor);
        Assert.Equal(1_500, mid.Customer.BalanceMinor);

        accounts.CollectOutstandingDebt(customer.Id, 1_500, PaymentMethods.BankTransfer, fx.Admin.Id, clientRequestId: "mix-2");
        var done = fx.Sales.GetCustomerAccount(customer.Id);
        Assert.Equal(0, done.Customer.BalanceMinor);
        Assert.Equal(0, done.OpeningDebt!.RemainingMinor);
        Assert.Empty(done.OutstandingSales);
        Assert.Equal(2, done.Payments.Count);
    }

    [Fact]
    public void ReturnedInvoice_CollectsOnlyCollectibleRemaining()
    {
        using var fx = Opened();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "بعد مرتجع" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 1_000 }]
        });
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع جزئي",
            Lines =
            [
                new SaleReturnQuantityRequest
                {
                    SaleItemId = sale.Items[0].Id,
                    ResellableQuantity = 1
                }
            ]
        });

        var account = fx.Sales.GetCustomerAccount(customer.Id);
        Assert.Equal(1_000, account.OutstandingSales.Single().CollectibleRemainingMinor);
        Assert.Throws<ArgumentException>(() =>
            Accounts(fx).CollectOutstandingDebt(customer.Id, 1_500, PaymentMethods.Cash, fx.Admin.Id));

        Accounts(fx).CollectOutstandingDebt(customer.Id, 1_000, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "after-return");
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(1_000, Count(fx, "SELECT PaidAmountMinor FROM Sales WHERE Id = @Id;", sale.Id));
    }

    [Fact]
    public void ZeroNegativeOverpaymentAndEmptyDebt_AreRejected()
    {
        using var fx = Opened();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "رفض المبلغ" });
        Unpaid(fx, med, customer, 1_000);
        var accounts = Accounts(fx);

        Assert.Throws<ArgumentException>(() => accounts.CollectOutstandingDebt(customer.Id, 0, PaymentMethods.Cash, fx.Admin.Id));
        Assert.Throws<ArgumentException>(() => accounts.CollectOutstandingDebt(customer.Id, -50, PaymentMethods.Cash, fx.Admin.Id));
        Assert.Throws<ArgumentException>(() => accounts.CollectOutstandingDebt(customer.Id, 1_001, PaymentMethods.Cash, fx.Admin.Id));
        Assert.Equal(1_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);

        var clear = fx.SaveCustomer(new Customer { Name = "بلا دين" });
        Assert.Throws<InvalidOperationException>(() => accounts.CollectOutstandingDebt(clear.Id, 100, PaymentMethods.Cash, fx.Admin.Id));
    }

    [Fact]
    public void DuplicateRequest_ReturnsTheSamePayment()
    {
        using var fx = Opened();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "طلب مكرر" });
        Unpaid(fx, med, customer, 2_000);
        var accounts = Accounts(fx);

        var first = accounts.CollectOutstandingDebt(customer.Id, 800, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "same-collect");
        var second = accounts.CollectOutstandingDebt(customer.Id, 800, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "same-collect");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1_200, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM SalePayments WHERE ClientRequestId = 'same-collect';"));
    }

    [Fact]
    public void PaymentMethods_PostTheMatchingAccount_AndCashMovesOnlyForCash()
    {
        using var fx = Opened();
        var cashbox = Box(fx);
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "طرق الدفع" });
        Unpaid(fx, med, customer, 4_000);
        var accounts = Accounts(fx);
        var cashBefore = cashbox.GetSnapshot().CurrentBalanceMinor;
        var stockBefore = fx.Medicines.GetBatchesForMedicine(med.Id).Sum(b => b.QuantityRemaining);

        accounts.CollectOutstandingDebt(customer.Id, 1_000, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "cash-1");
        accounts.CollectOutstandingDebt(customer.Id, 1_000, PaymentMethods.Card, fx.Admin.Id, clientRequestId: "card-1");
        accounts.CollectOutstandingDebt(customer.Id, 1_000, PaymentMethods.BankTransfer, fx.Admin.Id, clientRequestId: "bank-1");
        accounts.CollectOutstandingDebt(customer.Id, 1_000, PaymentMethods.Other, fx.Admin.Id, clientRequestId: "other-1");

        Assert.Equal(cashBefore + 1_000, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(1_000, Account(fx, AccountCodes.CardClearing));
        Assert.Equal(1_000, Account(fx, AccountCodes.Bank));
        Assert.Equal(1_000, Account(fx, AccountCodes.OtherClearing));
        Assert.Equal(0, Account(fx, AccountCodes.Receivables));
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM Sales WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(4_000, Count(fx, "SELECT NetTotalMinor FROM Sales WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(4_000, Count(fx, "SELECT PaidAmountMinor FROM Sales WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(stockBefore, fx.Medicines.GetBatchesForMedicine(med.Id).Sum(b => b.QuantityRemaining));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM JournalLines l INNER JOIN Accounts a ON a.Id = l.AccountId WHERE a.Code IN ('4100','5100') AND l.JournalEntryId IN (SELECT Id FROM JournalEntries WHERE SourceType = 'SalePayment');"));
        AssertBalanced(fx);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
        Assert.DoesNotContain(new AccountingReportRepository(fx.Factory).GetFinancialHealth(), f => f.Code == "AR_CACHE");
        Assert.Equal(4, Count(fx, "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = 'CustomerPaymentRecorded';"));
        Assert.Equal(4, Count(fx, "SELECT COUNT(*) FROM SyncOutbox WHERE AggregateType = 'SalePayment';"));
    }

    [Fact]
    public void Authorization_AllowsCollectionPermission_AndKeepsInvoicePaymentOnCustomersTab()
    {
        using var fx = Opened();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "صلاحية التحصيل" });
        var sale = Unpaid(fx, med, customer, 1_000);
        var collector = fx.Users.Create("collector", "1234", "محصّل", UserRoles.Cashier, allowedTabs: AppNavKeys.DebtCollection, actingUserId: fx.Admin.Id);
        var stockOnly = fx.Users.Create("stock-only", "1234", "مخزن", UserRoles.Cashier, allowedTabs: AppNavKeys.Inventory, actingUserId: fx.Admin.Id);
        var accounts = Accounts(fx);

        Assert.Throws<InvalidOperationException>(() =>
            accounts.CollectOutstandingDebt(customer.Id, 400, PaymentMethods.Cash, stockOnly.Id));
        Assert.Throws<InvalidOperationException>(() =>
            fx.Customers.Save(new Customer { Name = "عميل جديد" }, collector.Id));
        Assert.Throws<InvalidOperationException>(() =>
            accounts.CollectPaymentForSale(customer.Id, sale.Id, 200, PaymentMethods.Cash, collector.Id));

        accounts.CollectOutstandingDebt(customer.Id, 400, PaymentMethods.Cash, collector.Id, clientRequestId: "collector-1");
        Assert.Equal(600, fx.Customers.GetById(customer.Id)!.BalanceMinor);

        accounts.CollectPaymentForSale(customer.Id, sale.Id, 600, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "invoice-1");
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        OperationAuthorization.Require(collector, PharmacyOperation.CustomerDebtCollect);
        Assert.Throws<InvalidOperationException>(() => OperationAuthorization.Require(collector, PharmacyOperation.CustomerWrite));
    }

    private static TestDatabaseFixture Opened()
    {
        var fx = new TestDatabaseFixture();
        OpenBox(fx, Box(fx), 20_000);
        return fx;
    }

    private static CustomerAccountService Accounts(TestDatabaseFixture fx) => new(fx.Customers, fx.Sales);

    private static CashboxRepository Box(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static void OpenBox(TestDatabaseFixture fx, CashboxRepository cashbox, long counted) =>
        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });

    private static Medicine Seed(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء تحصيل", SalePriceMinor = 2_000, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 40, 400, StockMovementTypes.PurchaseIn);
        return med;
    }

    private static Sale Unpaid(TestDatabaseFixture fx, Medicine med, Customer customer, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = price }]
        });

    private static long Account(TestDatabaseFixture fx, string code)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, code);
    }

    private static void AssertBalanced(TestDatabaseFixture fx)
    {
        Assert.Equal(0, Count(fx, """
            SELECT COUNT(*) FROM (
                SELECT JournalEntryId FROM JournalLines
                GROUP BY JournalEntryId
                HAVING SUM(DebitMinor) <> SUM(CreditMinor) OR COUNT(*) < 2)
            """));
    }

    private static long Count(TestDatabaseFixture fx, string sql, string? id = null)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
