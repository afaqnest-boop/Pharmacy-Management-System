using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class PartiallyPaidInvoiceReturnTests
{
    [Fact]
    public void Routes_SendOnlyPartiallyPaidInvoicesToTheInvoiceReturn()
    {
        Assert.True(SaleReturnRoutes.UsesInvoiceReturn(SaleStatuses.Completed, 10_000, 4_000));
        Assert.False(SaleReturnRoutes.UsesInvoiceReturn(SaleStatuses.Completed, 10_000, 0));
        Assert.False(SaleReturnRoutes.UsesInvoiceReturn(SaleStatuses.Completed, 10_000, 10_000));
        Assert.False(SaleReturnRoutes.UsesInvoiceReturn(SaleStatuses.Voided, 10_000, 4_000));
        Assert.Equal(SaleVoidRules.PartiallyPaidMessage, SaleVoidRules.CollectedRejectionMessage(10_000, 4_000));
        Assert.Equal(SaleVoidRules.CollectedMoneyMessage, SaleVoidRules.CollectedRejectionMessage(10_000, 10_000));
    }

    [Fact]
    public void MoneySplit_CreditsDebtFirst_AndNeverRefundsMoreThanWasCollected()
    {
        var part = SaleReturnRules.AllocateMoney(5_000, 10_000, 4_000, 0, 0, null);
        Assert.Equal(5_000, part.DebtReliefMinor);
        Assert.Equal(0, part.RefundMinor);
        Assert.Equal(1_000, part.RemainingDebtAfterMinor);
        Assert.Null(part.RefundMethod);

        var all = SaleReturnRules.AllocateMoney(10_000, 10_000, 4_000, 0, 0, PaymentMethods.Cash);
        Assert.Equal(6_000, all.DebtReliefMinor);
        Assert.Equal(4_000, all.RefundMinor);
        Assert.Equal(0, all.RemainingCollectedAfterMinor);

        var noMethod = Assert.Throws<ArgumentException>(() => SaleReturnRules.AllocateMoney(10_000, 10_000, 4_000, 0, 0, null));
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage, noMethod.Message);

        // Debt already cleared by a «خصم من الدين» elsewhere: only the 4,000 actually collected may come back.
        var tooMuch = Assert.Throws<ArgumentException>(() => SaleReturnRules.AllocateMoney(5_000, 10_000, 4_000, 6_000, 0, PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, tooMuch.Message);
    }

    [Fact]
    public void ReturnOfPartOfAPartiallyPaidInvoice_OnlyReducesItsDebt_AndRestocksTheOriginalBatch()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, sale, med) = PartiallyPaid(fx);
        var batchId = sale.Items[0].BatchId!;
        var batchBefore = BatchQty(fx, batchId);
        var journalsBefore = Count(fx, "SELECT COUNT(*) FROM JournalEntries;");
        Assert.Equal(6_000, Balance(fx, customer.Id));
        Assert.Equal(SalePaymentStatuses.Partial, StoredStatus(fx, sale.Id));

        var posted = Return(fx, sale, quantity: 1, method: null);

        Assert.Equal(5_000, posted.MerchandiseValueMinor);
        Assert.Equal(5_000, posted.DebtCancelledMinor);
        Assert.Equal(0, posted.RefundMinor);
        Assert.Null(posted.RefundMethod);
        Assert.Equal(1_000, Balance(fx, customer.Id));
        var fresh = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(4_000, fresh.PaidAmountMinor);
        Assert.Equal(1_000, fresh.CollectibleRemainingMinor);
        Assert.Equal(SalePaymentStatuses.Partial, fresh.PaymentStatus);
        Assert.Equal(batchBefore + 1, BatchQty(fx, batchId));
        Assert.Equal(batchId, Assert.Single(posted.Items).BatchId);
        Assert.Equal(1, Count(fx, $"SELECT COUNT(*) FROM StockMovements WHERE ReferenceType = 'SaleReturn' AND ReferenceId = '{posted.Id}' AND BatchId = '{batchId}';"));
        Assert.Equal(journalsBefore + 1, Count(fx, "SELECT COUNT(*) FROM JournalEntries;"));
        Assert.Contains(fx.Sales.GetCustomerAccount(customer.Id).OutstandingSales, s => s.Id == sale.Id && s.CollectibleRemainingMinor == 1_000);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
        _ = med;
    }

    [Fact]
    public void ReturnOfTheWholePartiallyPaidInvoice_ClearsTheDebt_AndRefundsOnlyTheExcess()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, sale, _) = PartiallyPaid(fx);

        var noMethod = Assert.Throws<ArgumentException>(() => Return(fx, sale, quantity: 2, method: null));
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage, noMethod.Message);
        Assert.Equal(6_000, Balance(fx, customer.Id));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM SaleReturns;"));

        var posted = Return(fx, sale, quantity: 2, method: PaymentMethods.Cash);

        Assert.Equal(10_000, posted.MerchandiseValueMinor);
        Assert.Equal(6_000, posted.DebtCancelledMinor);
        Assert.Equal(4_000, posted.RefundMinor);
        Assert.Equal(PaymentMethods.Cash, posted.RefundMethod);
        Assert.Equal(0, Balance(fx, customer.Id));
        var fresh = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(SalePaymentStatuses.Paid, fresh.PaymentStatus);
        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, sale.Id));
        Assert.Equal(0, fresh.CollectibleRemainingMinor);
        Assert.Empty(fx.Sales.GetCustomerAccount(customer.Id).OutstandingSales);

        var report = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(6_000, report.DebtCancelledMinor);
        Assert.Equal(4_000, report.RefundMinor);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void Refund_AboveWhatThePharmacyCollected_IsRejected_AndNothingMoves()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, sale, _) = PartiallyPaid(fx);
        DeductDebtThroughQuickReturn(fx, customer, 6_000);
        Assert.Equal(0, Balance(fx, customer.Id));
        Assert.Equal(0, fx.Sales.GetById(sale.Id)!.CollectibleRemainingMinor);

        var batchId = sale.Items[0].BatchId!;
        var batchBefore = BatchQty(fx, batchId);
        var journalsBefore = Count(fx, "SELECT COUNT(*) FROM JournalEntries;");
        var statusBefore = StoredStatus(fx, sale.Id);

        var one = Assert.Throws<ArgumentException>(() => Return(fx, sale, quantity: 1, method: PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, one.Message);
        var all = Assert.Throws<ArgumentException>(() => Return(fx, sale, quantity: 2, method: PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, all.Message);

        Assert.Equal(0, Balance(fx, customer.Id));
        Assert.Equal(batchBefore, BatchQty(fx, batchId));
        Assert.Equal(journalsBefore, Count(fx, "SELECT COUNT(*) FROM JournalEntries;"));
        Assert.Equal(statusBefore, StoredStatus(fx, sale.Id));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM SaleReturns;"));
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void PartiallyPaidInvoice_CannotBeVoided_BeforeOrAfterAReturn()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, sale, _) = PartiallyPaid(fx);
        var before = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "إلغاء", fx.Admin.Id));
        Assert.Equal(SaleVoidRules.PartiallyPaidMessage, before.Message);

        Return(fx, sale, quantity: 1, method: null);
        var after = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "إلغاء", fx.Admin.Id));
        Assert.Equal(SaleVoidRules.HasReturnMessage, after.Message);
        Assert.Equal(SaleStatuses.Completed, fx.Sales.GetById(sale.Id)!.Status);
        Assert.Equal(1_000, Balance(fx, customer.Id));
    }

    [Theory]
    [InlineData("stock")]
    [InlineData("activity")]
    [InlineData("outbox")]
    [InlineData("journal")]
    public void PartiallyPaidReturn_RollsBackStockDebtStatusAndJournal_Together(string fault)
    {
        using var fx = new TestDatabaseFixture();
        var (customer, sale, _) = PartiallyPaid(fx);
        var batchId = sale.Items[0].BatchId!;
        var batchBefore = BatchQty(fx, batchId);
        var journalsBefore = Count(fx, "SELECT COUNT(*) FROM JournalEntries;");
        var movementsBefore = Count(fx, "SELECT COUNT(*) FROM StockMovements;");
        var outboxBefore = Count(fx, "SELECT COUNT(*) FROM SyncOutbox;");

        SalesRepository.ReturnPostingFaultForTests = fault;
        try
        {
            Assert.Throws<InvalidOperationException>(() => Return(fx, sale, quantity: 2, method: PaymentMethods.Cash));
        }
        finally
        {
            SalesRepository.ReturnPostingFaultForTests = null;
        }

        Assert.Equal(batchBefore, BatchQty(fx, batchId));
        Assert.Equal(6_000, Balance(fx, customer.Id));
        Assert.Equal(SalePaymentStatuses.Partial, StoredStatus(fx, sale.Id));
        Assert.Equal(journalsBefore, Count(fx, "SELECT COUNT(*) FROM JournalEntries;"));
        Assert.Equal(movementsBefore, Count(fx, "SELECT COUNT(*) FROM StockMovements;"));
        Assert.Equal(outboxBefore, Count(fx, "SELECT COUNT(*) FROM SyncOutbox;"));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM SaleReturns;"));

        var posted = Return(fx, sale, quantity: 2, method: PaymentMethods.Cash);
        Assert.Equal(4_000, posted.RefundMinor);
        Assert.Equal(0, Balance(fx, customer.Id));
        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, sale.Id));
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void QuickReturn_BoundToAnInvoice_TakesOnlyFromThatInvoice_UpToItsRemaining()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء الربط", "BC-BIND", price: 500, cost: 100);
        var other = Seed(fx, "دواء آخر", "BC-OTHER", price: 300, cost: 50);
        var older = Paid(fx, med, 2, 500);
        var newer = Paid(fx, med, 3, 500);
        var unrelated = Paid(fx, other, 1, 300);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون جزئي" });
        var partial = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 200,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 500 }]
        });

        var tooMany = Assert.Throws<ArgumentException>(() => fx.Sales.PreviewQuickSaleReturn(Quick(fx, med.Id, 4, newer.Id)));
        Assert.Equal(QuickSaleReturnRules.ExceedsInvoiceRemainingMessage, tooMany.Message);

        var bound = fx.Sales.PostQuickSaleReturn(Quick(fx, med.Id, 3, newer.Id));
        Assert.All(bound.Allocations, allocation => Assert.Equal(newer.Id, allocation.SaleId));
        Assert.Equal(3, bound.Allocations.Sum(allocation => allocation.Quantity));
        Assert.Equal(1_500, bound.RefundMinor);

        var exceeds = Assert.Throws<ArgumentException>(() => fx.Sales.PreviewQuickSaleReturn(Quick(fx, med.Id, 1, newer.Id)));
        Assert.Equal(QuickSaleReturnRules.ExceedsInvoiceRemainingMessage, exceeds.Message);

        var partialSource = Assert.Throws<ArgumentException>(() => fx.Sales.PreviewQuickSaleReturn(Quick(fx, med.Id, 1, partial.Id)));
        Assert.Equal(QuickSaleReturnRules.SourceInvoiceNotFullyPaidMessage, partialSource.Message);

        var wrongInvoice = Assert.Throws<ArgumentException>(() => fx.Sales.PreviewQuickSaleReturn(Quick(fx, med.Id, 1, unrelated.Id)));
        Assert.Equal(QuickSaleReturnRules.SourceInvoiceNotFoundMessage, wrongInvoice.Message);

        var automatic = fx.Sales.PreviewQuickSaleReturn(Quick(fx, med.Id, 1, sourceSaleId: null));
        Assert.Equal(older.Id, Assert.Single(automatic.Allocations).SaleId);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    private static QuickSaleReturnRequest Quick(TestDatabaseFixture fx, string medicineId, int quantity, string? sourceSaleId) => new()
    {
        ActingUserId = fx.Admin.Id,
        ClientRequestId = Guid.NewGuid().ToString("D"),
        Reason = "مرتجع",
        RefundMethod = PaymentMethods.Cash,
        Lines = [new QuickSaleReturnMedicineRequest { MedicineId = medicineId, ResellableQuantity = quantity, SourceSaleId = sourceSaleId }]
    };

    private static (Customer Customer, Sale Sale, Medicine Med) PartiallyPaid(TestDatabaseFixture fx)
    {
        var med = Seed(fx, "دواء مدفوع جزئياً", "BC-PARTRET", price: 5_000, cost: 2_000);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون مدفوع جزئياً" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 4_000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 5_000 }]
        });
        return (customer, sale, med);
    }

    private static void DeductDebtThroughQuickReturn(TestDatabaseFixture fx, Customer customer, long amount)
    {
        var credit = Seed(fx, "دواء الخصم", "BC-DEDUCT", price: amount, cost: 10);
        Paid(fx, credit, 1, amount);
        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "خصم من الدين",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = credit.Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(amount, posted.DebtCancelledMinor);
    }

    private static SaleReturnRecord Return(TestDatabaseFixture fx, Sale sale, int quantity, string? method) =>
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع فاتورة مدفوعة جزئياً",
            RefundMethod = method,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = quantity }]
        });

    private static Sale Paid(TestDatabaseFixture fx, Medicine med, int qty, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = qty * price,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static Medicine Seed(TestDatabaseFixture fx, string name, string barcode, long price, long cost)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = name, Barcode = barcode, SalePriceMinor = price, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, cost, StockMovementTypes.PurchaseIn);
        return fx.Medicines.GetById(med.Id)!;
    }

    private static long Balance(TestDatabaseFixture fx, string customerId) => fx.Customers.GetById(customerId)!.BalanceMinor;

    private static long BatchQty(TestDatabaseFixture fx, string batchId) =>
        Count(fx, $"SELECT QuantityRemaining FROM MedicineBatches WHERE Id = '{batchId}';");

    private static string StoredStatus(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PaymentStatus FROM Sales WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    private static long Count(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
