using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class CustomerOpeningDebtTests
{
    [Fact]
    public void ZeroOpeningDebt_CreatesCustomerOnly()
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "بدون دين", OpeningDebtMinor = 0 });

        Assert.Equal(0, customer.BalanceMinor);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebts;"));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'CustomerOpeningDebt';"));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(0, Account(fx, AccountCodes.Receivables));
        Assert.Equal(0, Account(fx, AccountCodes.Cash));
    }

    [Fact]
    public void PositiveOpeningDebt_PostsReceivableAndEquity_WithoutTouchingCashSalesOrStock()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 8_000);
        var cashBefore = cashbox.GetSnapshot().CurrentBalanceMinor;
        var equityBefore = Account(fx, AccountCodes.OpeningEquity);
        var salesBefore = Count(fx, "SELECT COUNT(*) FROM Sales;");
        var stockBefore = Count(fx, "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches;");
        var paymentsBefore = Count(fx, "SELECT COUNT(*) FROM SalePayments;");

        var customer = fx.SaveCustomer(new Customer
        {
            Name = "دين سابق",
            OpeningDebtMinor = 500_000,
            ClientRequestId = "open-debt-1"
        });

        Assert.Equal(500_000, customer.BalanceMinor);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(500_000, Count(fx, "SELECT AmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(0, Count(fx, "SELECT PaidAmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(500_000, Account(fx, AccountCodes.Receivables));
        Assert.Equal(equityBefore - 500_000, Account(fx, AccountCodes.OpeningEquity));
        Assert.Equal(cashBefore, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(salesBefore, Count(fx, "SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(stockBefore, Count(fx, "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches;"));
        Assert.Equal(paymentsBefore, Count(fx, "SELECT COUNT(*) FROM SalePayments;"));
        Assert.Equal(0, Account(fx, AccountCodes.Sales));
        Assert.Equal(0, Account(fx, AccountCodes.Cogs));
        Assert.Equal(0, Account(fx, AccountCodes.Inventory));

        var account = fx.Sales.GetCustomerAccount(customer.Id);
        Assert.NotNull(account.OpeningDebt);
        Assert.Equal(500_000, account.OpeningDebt!.RemainingMinor);
        Assert.Equal(500_000, account.Customer.BalanceMinor);
        AssertBalanced(fx);
        Assert.True(Reports(fx).CheckIntegrity().Ok);
        Assert.DoesNotContain(Reports(fx).GetFinancialHealth(), f => f.Code == "AR_CACHE");
    }

    [Fact]
    public void NegativeOpeningDebt_IsRejected()
    {
        using var fx = new TestDatabaseFixture();
        var ex = Assert.Throws<ArgumentException>(() => fx.SaveCustomer(new Customer
        {
            Name = "سالب",
            OpeningDebtMinor = -100
        }));
        Assert.Contains("سالب", ex.Message);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM Customers WHERE Name = 'سالب';"));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebts;"));
    }

    [Fact]
    public void DuplicateRegistrationRequest_ReturnsSameCustomer_AndPostsOnce()
    {
        using var fx = new TestDatabaseFixture();
        var first = fx.SaveCustomer(new Customer
        {
            Name = "مكرر",
            OpeningDebtMinor = 12_000,
            ClientRequestId = "same-request"
        });
        var second = fx.SaveCustomer(new Customer
        {
            Name = "مكرر مرة أخرى",
            OpeningDebtMinor = 99_000,
            ClientRequestId = "same-request"
        });

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("مكرر", second.Name);
        Assert.Equal(12_000, second.BalanceMinor);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM Customers WHERE DeletedAtUtc IS NULL;"));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebts;"));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'CustomerOpeningDebt';"));

        var zeroFirst = fx.SaveCustomer(new Customer { Name = "صفر", ClientRequestId = "zero-request" });
        var zeroSecond = fx.SaveCustomer(new Customer { Name = "صفر آخر", OpeningDebtMinor = 5_000, ClientRequestId = "zero-request" });
        Assert.Equal(zeroFirst.Id, zeroSecond.Id);
        Assert.Equal(0, zeroSecond.BalanceMinor);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebts WHERE CustomerId = @Id;", zeroFirst.Id));
    }

    [Fact]
    public void EditingCustomer_DoesNotChangeOpeningDebt()
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "قبل التعديل", OpeningDebtMinor = 7_500 });
        customer.Name = "بعد التعديل";
        customer.OpeningDebtMinor = 1;
        customer.Phone = "777";
        var updated = fx.SaveCustomer(customer);

        Assert.Equal("بعد التعديل", updated.Name);
        Assert.Equal(7_500, updated.BalanceMinor);
        Assert.Equal(7_500, Count(fx, "SELECT AmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebts;"));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'CustomerOpeningDebt';"));
    }

    [Fact]
    public void EditingCustomer_CanRecordOpeningDebtOnce_WhenNoneExists()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 3_000);
        var cashBefore = cashbox.GetSnapshot().CurrentBalanceMinor;
        var customer = fx.SaveCustomer(new Customer { Name = "عميل قديم" });
        Assert.Equal(0, customer.BalanceMinor);

        customer.Name = "عميل قديم محدّث";
        customer.OpeningDebtMinor = 6_000;
        customer.ClientRequestId = "edit-open-1";
        var updated = fx.SaveCustomer(customer);

        Assert.Equal("عميل قديم محدّث", updated.Name);
        Assert.Equal(6_000, updated.BalanceMinor);
        Assert.Equal(6_000, Count(fx, "SELECT AmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(6_000, Account(fx, AccountCodes.Receivables));
        Assert.Equal(cashBefore, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'CustomerOpeningDebt';"));

        updated.OpeningDebtMinor = 9_000;
        updated.ClientRequestId = "edit-open-2";
        var again = fx.SaveCustomer(updated);
        Assert.Equal(6_000, again.BalanceMinor);
        Assert.Equal(6_000, Count(fx, "SELECT AmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'CustomerOpeningDebt';"));
        Assert.True(Reports(fx).CheckIntegrity().Ok);
    }

    [Fact]
    public void PaymentAgainstOpeningDebt_ReducesRemainingAndCachedBalance_AndRaisesCash()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 1_000);
        var customer = fx.SaveCustomer(new Customer { Name = "محصّل", OpeningDebtMinor = 10_000 });
        var debtId = Text(fx, "SELECT Id FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id);
        var accounts = new CustomerAccountService(fx.Customers, fx.Sales);

        var payment = accounts.CollectPaymentForOpeningDebt(
            customer.Id, debtId, 4_000, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "pay-open-1");

        Assert.Equal(4_000, payment.AmountMinor);
        Assert.Contains(payment.Allocations, a => a.OpeningDebtId == debtId && a.AmountMinor == 4_000);
        Assert.Equal(4_000, Count(fx, "SELECT PaidAmountMinor FROM CustomerOpeningDebts WHERE Id = @Id;", debtId));
        Assert.Equal(6_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(6_000, fx.Sales.GetCustomerAccount(customer.Id).OpeningDebt!.RemainingMinor);
        Assert.Equal(5_000, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(6_000, Account(fx, AccountCodes.Receivables));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations;"));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM CustomerOpeningDebtPaymentAllocations;"));

        var replay = accounts.CollectPaymentForOpeningDebt(
            customer.Id, debtId, 4_000, PaymentMethods.Cash, fx.Admin.Id, clientRequestId: "pay-open-1");
        Assert.Equal(payment.Id, replay.Id);
        Assert.Equal(6_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(5_000, cashbox.GetSnapshot().CurrentBalanceMinor);
        AssertBalanced(fx);
        Assert.True(Reports(fx).CheckIntegrity().Ok);
    }

    [Fact]
    public void InvoicePaymentAllocation_RemainsUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 0);
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "فاتورة ودين", OpeningDebtMinor = 3_000 });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 2_000 }]
        });
        var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
        accounts.CollectPaymentForSale(customer.Id, sale.Id, 2_000, PaymentMethods.Cash, fx.Admin.Id);

        Assert.Equal(2_000, Count(fx, "SELECT PaidAmountMinor FROM Sales WHERE Id = @Id;", sale.Id));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;", sale.Id));
        Assert.Equal(0, Count(fx, "SELECT PaidAmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(3_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(3_000, fx.Sales.GetCustomerAccount(customer.Id).OpeningDebt!.RemainingMinor);
    }

    [Fact]
    public void CashboxOpening_DoesNotCountOpeningDebtTwice_WhetherOpenedBeforeOrAfter()
    {
        using var before = new TestDatabaseFixture();
        var cashboxBefore = Box(before);
        before.SaveCustomer(new Customer { Name = "قبل الفتح", OpeningDebtMinor = 9_000 });
        var preview = cashboxBefore.PreviewOpening(0);
        Assert.Equal(9_000, preview.ReceivablesDerivedMinor);
        Assert.Equal(9_000, preview.LedgerReceivablesMinor);
        Assert.Equal(0, preview.OpeningReceivablesMinor);
        Open(before, cashboxBefore, 0);
        Assert.Equal(9_000, Account(before, AccountCodes.Receivables));
        Assert.Equal(0, cashboxBefore.GetSnapshot().CurrentBalanceMinor);
        Assert.True(Reports(before).CheckIntegrity().Ok);

        using var after = new TestDatabaseFixture();
        var cashboxAfter = Box(after);
        Open(after, cashboxAfter, 2_000);
        after.SaveCustomer(new Customer { Name = "بعد الفتح", OpeningDebtMinor = 9_000 });
        Assert.Equal(9_000, Account(after, AccountCodes.Receivables));
        Assert.Equal(2_000, cashboxAfter.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(9_000, cashboxAfter.PreviewOpening(2_000).ReceivablesDerivedMinor);
        Assert.True(Reports(after).CheckIntegrity().Ok);
        Assert.DoesNotContain(Reports(after).GetFinancialHealth(), f => f.Code == "AR_CACHE");
    }

    [Fact]
    public void QuickReturnDebtCancellation_DoesNotReduceOpeningDebt()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 5_000);
        var paidMed = Seed(fx);
        var creditMed = fx.SaveMedicine(new Medicine { ArabicName = "صنف آجل", SalePriceMinor = 2_000, IsActive = true });
        fx.AdjustBatch(creditMed.Id, "LOT-C", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 400, StockMovementTypes.PurchaseIn);
        var customer = fx.SaveCustomer(new Customer { Name = "مرتجع ودين افتتاحي", OpeningDebtMinor = 8_000 });
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 2_000,
            Items = [new SaleCheckoutItemRequest { MedicineId = paidMed.Id, Quantity = 1, UnitPriceMinor = 2_000 }]
        });
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 2_000 }]
        });

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع سريع",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });

        Assert.Equal(2_000, posted.DebtCancelledMinor);
        Assert.Equal(0, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == unpaid.Id).CollectibleRemainingMinor);
        Assert.Equal(8_000, Count(fx, "SELECT AmountMinor - PaidAmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id;", customer.Id));
        Assert.Equal(8_000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    private static CashboxRepository Box(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static AccountingReportRepository Reports(TestDatabaseFixture fx) => new(fx.Factory);

    private static void Open(TestDatabaseFixture fx, CashboxRepository cashbox, long counted) =>
        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });

    private static Medicine Seed(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "صنف دين", SalePriceMinor = 2_000, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 400, StockMovementTypes.PurchaseIn);
        return med;
    }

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

    private static string Text(TestDatabaseFixture fx, string sql, string id)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }
}
