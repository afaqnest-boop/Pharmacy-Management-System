using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class AccountingPostingTests
{
    [Fact]
    public void CashSale_PostsOnce_RaisesCashbox_AndReplayAddsNothing()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        var reports = Reports(fx);
        Open(fx, cashbox, 0);
        var before = cashbox.GetSnapshot().CurrentBalanceMinor;
        var med = Seed(fx, 200);
        var requestId = Guid.NewGuid().ToString("D");
        var sale = Sell(fx, med, 2, 1000, PaymentMethods.Cash, requestId);
        var replay = Sell(fx, med, 2, 1000, PaymentMethods.Cash, requestId);

        Assert.Equal(sale.Id, replay.Id);
        Assert.Equal(before + 2000, cashbox.GetSnapshot().CurrentBalanceMinor);
        AssertPostedOnce(fx, JournalSourceTypes.Sale, sale.Id);
        AssertPostedOnce(fx, JournalSourceTypes.SalePayment, PaymentId(fx, sale.Id));
        AssertBalancedLedger(fx);
        Assert.True(reports.CheckIntegrity().Ok);
        Assert.Equal(cashbox.GetSnapshot().CurrentBalanceMinor, cashbox.GetStatement(DateTime.Today.AddDays(-1), DateTime.Today).ClosingMinor);
    }

    [Fact]
    public void CardAndCreditSales_DoNotChangePhysicalCash()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 5_000);
        var cash = cashbox.GetSnapshot().CurrentBalanceMinor;
        var med = Seed(fx, 200);
        Sell(fx, med, 1, 1000, PaymentMethods.Card);
        var customer = fx.SaveCustomer(new Customer { Name = "آجل" });
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        Assert.Equal(cash, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.True(Account(fx, AccountCodes.CardClearing) > 0);
        Assert.True(Account(fx, AccountCodes.Receivables) >= 1000);
    }

    [Fact]
    public void OtherPayment_NeverTouchesCashbox()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 1_000);
        var cash = cashbox.GetSnapshot().CurrentBalanceMinor;
        var med = Seed(fx, 100);
        Sell(fx, med, 1, 800, PaymentMethods.Other);
        Assert.Equal(cash, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(800, Account(fx, AccountCodes.OtherClearing));
    }

    [Fact]
    public void DebtCancellingReturn_DoesNotChangeCash_CashRefundDoes()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 10_000);
        var med = Seed(fx, 200);
        var customer = fx.SaveCustomer(new Customer { Name = "مرتجع دين" });
        var credit = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 1000 }]
        });
        var cashAfterCredit = cashbox.GetSnapshot().CurrentBalanceMinor;
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = credit.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "إلغاء دين",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = credit.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(cashAfterCredit, cashbox.GetSnapshot().CurrentBalanceMinor);

        var paid = Sell(fx, med, 1, 1000, PaymentMethods.Cash);
        var cashAfterSale = cashbox.GetSnapshot().CurrentBalanceMinor;
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = paid.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "رد نقدي",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = paid.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(cashAfterSale - 1000, cashbox.GetSnapshot().CurrentBalanceMinor);

        var cardSale = Sell(fx, med, 1, 1000, PaymentMethods.Card);
        var cashAfterCard = cashbox.GetSnapshot().CurrentBalanceMinor;
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = cardSale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "رد بطاقة",
            RefundMethod = PaymentMethods.Card,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = cardSale.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(cashAfterCard, cashbox.GetSnapshot().CurrentBalanceMinor);
        AssertBalancedLedger(fx);
    }

    [Fact]
    public void Void_HasZeroCashEffect_AndMirrorsTheSale()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 3_000);
        var cash = cashbox.GetSnapshot().CurrentBalanceMinor;
        var med = Seed(fx, 200);
        var customer = fx.SaveCustomer(new Customer { Name = "إلغاء" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        fx.Sales.VoidSale(sale.Id, "خطأ إدخال", fx.Admin.Id);
        Assert.Equal(cash, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(0, Account(fx, AccountCodes.Receivables));
        AssertPostedOnce(fx, JournalSourceTypes.SaleVoid, sale.Id, JournalPurposes.Reverse);
        AssertBalancedLedger(fx);
    }

    [Fact]
    public void PurchasePaymentAndSupplierCashRefund_MoveCashAndPayables()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 20_000);
        var med = fx.SaveMedicine(new Medicine { ArabicName = "شراء", SalePriceMinor = 500 });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد نقد" });
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 0,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "P1",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 5,
                    UnitCostMinor = 200
                }
            ]
        });
        AssertPostedOnce(fx, JournalSourceTypes.Purchase, purchase.Id);
        var cash = cashbox.GetSnapshot().CurrentBalanceMinor;
        fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = supplier.Id,
            AmountMinor = 400,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = 400 }]
        });
        Assert.Equal(cash - 400, cashbox.GetSnapshot().CurrentBalanceMinor);

        var paid = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 600,
            PaymentMethod = PaymentMethods.Cash,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "P2",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 3,
                    UnitCostMinor = 200
                }
            ]
        });
        var item = Assert.Single(fx.Purchases.GetById(paid.Id)!.Items);
        var cashBeforeRefund = cashbox.GetSnapshot().CurrentBalanceMinor;
        fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = paid.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "استرداد",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = item.Id, Quantity = 3 }]
        });
        Assert.Equal(cashBeforeRefund + 600, cashbox.GetSnapshot().CurrentBalanceMinor);
        AssertBalancedLedger(fx);
        Assert.Equal(600, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
    }

    [Fact]
    public void SupplierLessPaidPurchase_WritesPayment_AndUnpaidWithoutSupplierIsRejected()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "نقدي بلا مورد", SalePriceMinor = 300 });
        Assert.Throws<ArgumentException>(() => fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 0,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "X",
                    ExpiryDate = DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"),
                    Quantity = 2,
                    UnitCostMinor = 100
                }
            ]
        }));

        var paid = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 200,
            PaymentMethod = PaymentMethods.Cash,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "Y",
                    ExpiryDate = DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"),
                    Quantity = 2,
                    UnitCostMinor = 100
                }
            ]
        });
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM PurchasePayments p INNER JOIN PurchasePaymentAllocations a ON a.PaymentId = p.Id WHERE a.PurchaseId = @Id;", id: paid.Id));
        AssertPostedOnce(fx, JournalSourceTypes.Purchase, paid.Id);
    }

    [Fact]
    public void FaultDuringSalePosting_RollsBackDocumentAndJournal()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, 100);
        AccountingPoster.FaultForTests = "sale";
        try
        {
            Assert.Throws<InvalidOperationException>(() => Sell(fx, med, 1, 500, PaymentMethods.Cash));
        }
        finally
        {
            AccountingPoster.FaultForTests = null;
        }

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'Sale';"));
        Assert.Equal(10, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void LedgerNetSalesAndCogs_MatchOperationalFinancialSummary_AfterCutover()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, 250);
        Sell(fx, med, 2, 1000, PaymentMethods.Cash);
        var income = Reports(fx).GetIncomeStatement(DateTime.Today, DateTime.Today);
        var summary = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(summary.TotalSalesMinor, income.NetSalesMinor);
        Assert.Equal(summary.CostOfGoodsSoldMinor, income.CogsMinor);
    }

    [Fact]
    public void ReceivableAndPayableLedger_MatchInvoiceDerivedBalances_AfterOpening()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        var med = Seed(fx, 100);
        var customer = fx.SaveCustomer(new Customer { Name = "ذمم" });
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1500 }]
        });
        var supplier = fx.SaveSupplier(new Supplier { Name = "ذمم مورد" });
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "AP",
                    ExpiryDate = DateTime.Today.AddMonths(5).ToString("yyyy-MM-dd"),
                    Quantity = 4,
                    UnitCostMinor = 200
                }
            ]
        });
        Open(fx, cashbox, 0);
        Assert.Equal(1500, Account(fx, AccountCodes.Receivables));
        Assert.Equal(1500, customer.BalanceMinor == 0 ? fx.Customers.GetById(customer.Id)!.BalanceMinor : fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(-800, Account(fx, AccountCodes.Payables));
        Assert.Equal(800, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.True(Reports(fx).CheckIntegrity().Ok);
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

    private static Medicine Seed(TestDatabaseFixture fx, long cost)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "صنف قيد", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, cost, StockMovementTypes.Adjustment);
        return med;
    }

    private static Sale Sell(TestDatabaseFixture fx, Medicine med, int qty, long price, string method, string? requestId = null) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = qty * price,
            PaymentMethod = method,
            ClientRequestId = requestId,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static void AssertPostedOnce(TestDatabaseFixture fx, string sourceType, string sourceId, string purpose = JournalPurposes.Post)
    {
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = @Type AND SourceId = @Id AND SourcePurpose = @Purpose;", sourceType, sourceId, purpose));
    }

    private static void AssertBalancedLedger(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, """
            SELECT COUNT(*) FROM (
                SELECT JournalEntryId FROM JournalLines
                GROUP BY JournalEntryId
                HAVING SUM(DebitMinor) <> SUM(CreditMinor) OR COUNT(*) < 2)
            """));
        Assert.Equal(0L, Scalar(conn, """
            SELECT COUNT(*) FROM (
                SELECT SourceType, SourceId, SourcePurpose FROM JournalEntries
                GROUP BY SourceType, SourceId, SourcePurpose HAVING COUNT(*) > 1)
            """));
    }

    private static long Account(TestDatabaseFixture fx, string code)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, code);
    }

    private static string PaymentId(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return cmd.ExecuteScalar()!.ToString()!;
    }

    private static long Scalar(SqliteConnection conn, string sql, string? type = null, string? id = null, string? purpose = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (type is not null) cmd.Parameters.AddWithValue("@Type", type);
        if (id is not null) cmd.Parameters.AddWithValue("@Id", id);
        if (purpose is not null) cmd.Parameters.AddWithValue("@Purpose", purpose);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
