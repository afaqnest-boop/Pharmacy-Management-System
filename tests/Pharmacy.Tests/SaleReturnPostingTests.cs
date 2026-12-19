using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class SaleReturnPostingTests
{
    [Fact]
    public void ResellableReturn_RestoresOriginalBatch_WithoutChangingItsCost()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 2500);
        var sale = Sell(fx, admin, med, qty: 4, price: 4000);
        var before = Batch(fx, med.Id);
        var posted = Return(fx, admin, sale, sale.Items[0].Id, resellable: 1, refundMethod: PaymentMethods.Cash);

        var after = Batch(fx, med.Id);
        Assert.Equal(before.Qty + 1, after.Qty);
        Assert.Equal(before.Cost, after.Cost);
        Assert.Equal(2500, posted.Items.Single().UnitCostMinor);
        var movements = Movements(fx, posted.Id);
        var inbound = Assert.Single(movements);
        Assert.Equal(StockMovementTypes.SaleReturnIn, inbound.Type);
        Assert.Equal(1, inbound.Delta);
        Assert.Equal(before.BatchId, inbound.BatchId);
        Assert.True(inbound.Seq > 0);
    }

    [Fact]
    public void WriteOffReturn_DoesNotIncreaseSellableStock_AndRecordsBothMovements()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 800);
        var sale = Sell(fx, admin, med, qty: 3, price: 1500);
        var before = Batch(fx, med.Id);
        var posted = Return(fx, admin, sale, sale.Items[0].Id, writeOff: 2, reason: SaleReturnWriteOffReasons.Damaged, refundMethod: PaymentMethods.Cash);

        var after = Batch(fx, med.Id);
        Assert.Equal(before.Qty, after.Qty);
        Assert.Equal(before.Cost, after.Cost);
        var movements = Movements(fx, posted.Id).OrderBy(m => m.Seq).ToList();
        Assert.Equal(2, movements.Count);
        Assert.Equal(StockMovementTypes.SaleReturnIn, movements[0].Type);
        Assert.Equal(2, movements[0].Delta);
        Assert.Equal(StockMovementTypes.SaleReturnWriteOff, movements[1].Type);
        Assert.Equal(-2, movements[1].Delta);
        Assert.True(movements[1].Seq > movements[0].Seq);
        Assert.Equal(SaleReturnWriteOffReasons.Damaged, posted.Items.Single().WriteOffReason);
    }

    [Fact]
    public void MixedReturn_RestoresOnlyTheResellableQuantity()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 500);
        var sale = Sell(fx, admin, med, qty: 4, price: 1000);
        var before = Batch(fx, med.Id);
        var posted = Return(fx, admin, sale, sale.Items[0].Id, resellable: 2, writeOff: 1, reason: SaleReturnWriteOffReasons.Unfit, refundMethod: PaymentMethods.Cash);

        Assert.Equal(before.Qty + 2, Batch(fx, med.Id).Qty);
        Assert.Equal(2, posted.Items.Count);
        Assert.Equal(3, Movements(fx, posted.Id).Count);
        Assert.Equal(4, sale.Items[0].Quantity);
    }

    [Fact]
    public void ExpiredBatch_RejectsResellable_AndAllowsWriteOff()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 700);
        var sale = Sell(fx, admin, med, qty: 2, price: 2000);
        Expire(fx, sale.Items[0].BatchId!);
        var before = Batch(fx, med.Id);

        var rejected = Assert.Throws<ArgumentException>(() =>
            Return(fx, admin, sale, sale.Items[0].Id, resellable: 1, writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged));
        Assert.Equal(SaleReturnRules.ExpiredResellableMessage, rejected.Message);
        Assert.Equal(before.Qty, Batch(fx, med.Id).Qty);
        Assert.Equal(0, ReturnCount(fx, sale.Id));

        var posted = Return(fx, admin, sale, sale.Items[0].Id, writeOff: 1, reason: SaleReturnWriteOffReasons.Expired, refundMethod: PaymentMethods.Cash);
        Assert.Equal(before.Qty, Batch(fx, med.Id).Qty);
        Assert.Equal(SaleReturnWriteOffReasons.Expired, posted.Items.Single().WriteOffReason);
    }

    [Fact]
    public void ReturnQuantity_CannotExceedSold_IncludingPreviousReturns()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var sale = Sell(fx, admin, med, qty: 5, price: 1000);
        Return(fx, admin, sale, sale.Items[0].Id, resellable: 3, refundMethod: PaymentMethods.Cash);

        var tooMany = Assert.Throws<ArgumentException>(() =>
            Return(fx, admin, sale, sale.Items[0].Id, resellable: 3, refundMethod: PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.ExceedsSoldMessage, tooMany.Message);
        Return(fx, admin, sale, sale.Items[0].Id, resellable: 2, refundMethod: PaymentMethods.Cash);
        Assert.Equal(5, ReturnedQuantity(fx, sale.Items[0].Id));
    }

    [Fact]
    public void VoidedInvoice_AndUnknownInvoiceOrLine_AreRejected()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "ملغى" });
        var unpaid = Unpaid(fx, admin, med, customer, 1, 500);
        fx.Sales.VoidSale(unpaid.Id, "قبل المرتجع", admin.Id);

        var voided = Assert.Throws<InvalidOperationException>(() =>
            Return(fx, admin, unpaid, unpaid.Items[0].Id, writeOff: 1, reason: SaleReturnWriteOffReasons.Unfit));
        Assert.Equal(SalesRepository.ReturnVoidedInvoiceMessage, voided.Message);

        var missing = Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.PostSaleReturn(Request(admin, "missing-sale", "req-missing", [new SaleReturnQuantityRequest
            {
                SaleItemId = unpaid.Items[0].Id,
                WriteOffQuantity = 1,
                WriteOffReason = SaleReturnWriteOffReasons.Unfit
            }])));
        Assert.Equal(SaleVoidRules.NotFoundMessage, missing.Message);

        var open = Sell(fx, admin, med, qty: 1, price: 500);
        var otherLine = Assert.Throws<ArgumentException>(() =>
            Return(fx, admin, open, unpaid.Items[0].Id, resellable: 1));
        Assert.Equal("بند الفاتورة غير موجود في الفاتورة الأصلية.", otherLine.Message);
        Assert.Equal(0, ReturnCount(fx, open.Id));
    }

    [Fact]
    public void PartialPayment_CancelsDebtBeforeRefund_AndLeavesOriginalPaymentUntouched()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 300);
        var customer = fx.SaveCustomer(new Customer { Name = "جزئي" });
        var sale = Unpaid(fx, admin, med, customer, 2, 5000);
        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 4000,
            RecordedByUserId = admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 4000 }]
        });
        var paymentsBefore = PaymentRows(fx, sale.Id);
        Assert.Equal(6000, fx.Customers.GetById(customer.Id)!.BalanceMinor);

        var posted = Return(fx, admin, sale, sale.Items[0].Id, resellable: 2, refundMethod: PaymentMethods.Card);

        Assert.Equal(6000, posted.DebtCancelledMinor);
        Assert.Equal(4000, posted.RefundMinor);
        Assert.Equal(PaymentMethods.Card, posted.RefundMethod);
        Assert.Equal(4000, fx.Sales.GetById(sale.Id)!.PaidAmountMinor);
        Assert.Equal(paymentsBefore, PaymentRows(fx, sale.Id));
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void RefundAboveMoneyStillHeld_IsRejected()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var sale = Sell(fx, admin, med, qty: 1, price: 10000);
        InsertPriorRefund(fx, sale.Id, admin.Id, refund: 9000);
        var qty = Batch(fx, med.Id).Qty;

        var ex = Assert.Throws<ArgumentException>(() =>
            Return(fx, admin, sale, sale.Items[0].Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, ex.Message);
        Assert.Equal(qty, Batch(fx, med.Id).Qty);
        Assert.Equal(1, ReturnCount(fx, sale.Id));
    }

    [Fact]
    public void WalkInReturn_IsARefund_AndDoesNotCancelDebt()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var sale = Sell(fx, admin, med, qty: 2, price: 1500);
        Assert.Null(sale.CustomerId);
        Assert.Equal(3000, sale.PaidAmountMinor);

        var missingMethod = Assert.Throws<ArgumentException>(() =>
            Return(fx, admin, sale, sale.Items[0].Id, resellable: 2));
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage, missingMethod.Message);

        var posted = Return(fx, admin, sale, sale.Items[0].Id, resellable: 2, refundMethod: PaymentMethods.Cash);
        Assert.Equal(0, posted.DebtCancelledMinor);
        Assert.Equal(3000, posted.RefundMinor);
        Assert.Equal(PaymentMethods.Cash, posted.RefundMethod);
        Assert.Equal(3000, fx.Sales.GetById(sale.Id)!.PaidAmountMinor);
    }

    [Fact]
    public void UnpaidReturn_DoesNotRequireARefundMethod()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "آجل" });
        var sale = Unpaid(fx, admin, med, customer, 1, 2500);
        var posted = Return(fx, admin, sale, sale.Items[0].Id, writeOff: 1, reason: SaleReturnWriteOffReasons.Unfit, refundMethod: PaymentMethods.Cash);
        Assert.Equal(2500, posted.DebtCancelledMinor);
        Assert.Equal(0, posted.RefundMinor);
        Assert.Null(posted.RefundMethod);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void CustomerCannotPayDebtAlreadyCancelled()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "بعد المرتجع" });
        var sale = Unpaid(fx, admin, med, customer, 2, 4000);
        Return(fx, admin, sale, sale.Items[0].Id, resellable: 1);
        var account = fx.Sales.GetCustomerAccount(customer.Id);
        var open = Assert.Single(account.OutstandingSales);
        Assert.Equal(4000, open.CollectibleRemainingMinor);
        Assert.Equal(8000, open.RemainingMinor);
        Assert.Equal(4000, account.Customer.BalanceMinor);

        var rejected = Assert.Throws<ArgumentException>(() => fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 8000,
            RecordedByUserId = admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 8000 }]
        }));
        Assert.Equal("مبلغ الدفعة أكبر من المتبقي على الفاتورة.", rejected.Message);

        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 4000,
            RecordedByUserId = admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 4000 }]
        });
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(4000, fx.Sales.GetById(sale.Id)!.PaidAmountMinor);
        Assert.Empty(fx.Sales.GetCustomerAccount(customer.Id).OutstandingSales);
    }

    [Fact]
    public void DuplicateClientRequest_DoesNotRepeatStockDebtOrOutbox()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "تكرار" });
        var sale = Unpaid(fx, admin, med, customer, 2, 1000);
        var request = Request(admin, sale.Id, "same-request", [Line(sale.Items[0].Id, resellable: 1)]);
        var first = fx.Sales.PostSaleReturn(request);
        var qty = Batch(fx, med.Id).Qty;
        var balance = fx.Customers.GetById(customer.Id)!.BalanceMinor;
        var activity = ActivityCount(fx, UserActivityActions.SaleReturnRecorded);
        var outbox = OutboxCount(fx, SyncAggregateTypes.SaleReturn);

        var second = fx.Sales.PostSaleReturn(request);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.ReturnNumber, second.ReturnNumber);
        Assert.Equal(qty, Batch(fx, med.Id).Qty);
        Assert.Equal(balance, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(activity, ActivityCount(fx, UserActivityActions.SaleReturnRecorded));
        Assert.Equal(outbox, OutboxCount(fx, SyncAggregateTypes.SaleReturn));
        Assert.Equal(1, ReturnCount(fx, sale.Id));
    }

    [Fact]
    public async Task ConcurrentReturns_CannotOverReturnTheLine()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var sale = Sell(fx, admin, med, qty: 1, price: 1000);
        var before = Batch(fx, med.Id).Qty;
        Exception? firstError = null;
        Exception? secondError = null;

        var first = Task.Run(() =>
        {
            try { Return(fx, admin, sale, sale.Items[0].Id, resellable: 1, refundMethod: PaymentMethods.Cash, requestId: "race-a"); }
            catch (Exception ex) { firstError = ex; }
        });
        var second = Task.Run(() =>
        {
            try { Return(fx, admin, sale, sale.Items[0].Id, resellable: 1, refundMethod: PaymentMethods.Cash, requestId: "race-b"); }
            catch (Exception ex) { secondError = ex; }
        });
        await Task.WhenAll(first, second);

        var failure = Assert.Single(new[] { firstError, secondError }, e => e is not null);
        Assert.Equal(SaleReturnRules.ExceedsSoldMessage, failure!.Message);
        Assert.Equal(1, ReturnedQuantity(fx, sale.Items[0].Id));
        Assert.Equal(before + 1, Batch(fx, med.Id).Qty);
    }

    [Fact]
    public async Task ConcurrentPaymentAndReturn_CannotBothConsumeTheSameDebt()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "سباق الدين" });
        var sale = Unpaid(fx, admin, med, customer, 1, 10000);
        Exception? paymentError = null;
        Exception? returnError = null;

        var payment = Task.Run(() =>
        {
            try
            {
                fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
                {
                    CustomerId = customer.Id,
                    AmountMinor = 10000,
                    RecordedByUserId = admin.Id,
                    ClientRequestId = "pay-race",
                    Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 10000 }]
                });
            }
            catch (Exception ex) { paymentError = ex; }
        });
        var returning = Task.Run(() =>
        {
            try { Return(fx, admin, sale, sale.Items[0].Id, resellable: 1, refundMethod: PaymentMethods.Cash, requestId: "return-race"); }
            catch (Exception ex) { returnError = ex; }
        });
        await Task.WhenAll(payment, returning);

        var stored = fx.Sales.GetById(sale.Id)!;
        var debt = DebtCancelled(fx, sale.Id);
        Assert.Equal(10000, debt + stored.PaidAmountMinor);
        Assert.True(debt == 0 || stored.PaidAmountMinor == 0);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.True(paymentError is not null || returnError is not null || debt == 0);
    }

    [Fact]
    public void FailureAfterTheDocumentIsStaged_RollsBackTheWholeReturn()
    {
        foreach (var fault in new[] { "stock", "activity", "outbox" })
        {
            using var fx = new TestDatabaseFixture();
            var admin = fx.Admin;
            var med = Seed(fx, cost: 100);
            var customer = fx.SaveCustomer(new Customer { Name = "تراجع " + fault });
            var sale = Unpaid(fx, admin, med, customer, 1, 900);
            var qty = Batch(fx, med.Id).Qty;
            var balance = fx.Customers.GetById(customer.Id)!.BalanceMinor;
            SalesRepository.ReturnPostingFaultForTests = fault;
            try
            {
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    Return(fx, admin, sale, sale.Items[0].Id, resellable: 1));
                Assert.Contains("التراجع", ex.Message);
            }
            finally
            {
                SalesRepository.ReturnPostingFaultForTests = null;
            }

            Assert.Equal(0, ReturnCount(fx, sale.Id));
            Assert.Equal(qty, Batch(fx, med.Id).Qty);
            Assert.Equal(balance, fx.Customers.GetById(customer.Id)!.BalanceMinor);
            Assert.Equal(0, ActivityCount(fx, UserActivityActions.SaleReturnRecorded));
            Assert.Equal(0, OutboxCount(fx, SyncAggregateTypes.SaleReturn));
        }
    }

    [Fact]
    public void ReturnedInvoice_CannotBeVoided_AndAnInvoiceWithoutReturnsStillCan()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "إلغاء بعد مرتجع" });
        var returned = Unpaid(fx, admin, med, customer, 1, 700);
        var clear = Unpaid(fx, admin, med, customer, 1, 700);
        Return(fx, admin, returned, returned.Items[0].Id, writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged);

        var blocked = Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.VoidSale(returned.Id, "بعد المرتجع", admin.Id));
        Assert.Equal(SaleVoidRules.HasReturnMessage, blocked.Message);
        Assert.Equal(SaleStatuses.Completed, fx.Sales.GetById(returned.Id)!.Status);

        fx.Sales.VoidSale(clear.Id, "بلا مرتجع", admin.Id);
        Assert.Equal(SaleStatuses.Voided, fx.Sales.GetById(clear.Id)!.Status);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void ZeroQuantityPortion_IsNotStored()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var sale = Sell(fx, admin, med, qty: 2, price: 1000);
        var other = fx.SaveMedicine(new Medicine { ArabicName = "سطر ثان", SalePriceMinor = 1000, IsActive = true });
        fx.AdjustBatch(other.Id, "B2", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 5, 100, StockMovementTypes.PurchaseIn);
        var two = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = 2000,
            Items =
            [
                new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 },
                new SaleCheckoutItemRequest { MedicineId = other.Id, Quantity = 1, UnitPriceMinor = 1000 }
            ]
        });
        var posted = fx.Sales.PostSaleReturn(Request(admin, two.Id, "skip-zero",
        [
            Line(two.Items[0].Id, resellable: 0),
            Line(two.Items[1].Id, resellable: 1)
        ], PaymentMethods.Cash));
        Assert.Single(posted.Items);
        Assert.Equal(two.Items[1].Id, posted.Items[0].SaleItemId);
        _ = sale;
    }

    [Fact]
    public void CustomerAccount_DisplaysCollectibleDebt_WithoutRewritingTheInvoice()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, cost: 100);
        var customer = fx.SaveCustomer(new Customer { Name = "عرض الدين" });
        var untouched = Unpaid(fx, admin, med, customer, 2, 5000);
        var partial = Unpaid(fx, admin, med, customer, 2, 5000);
        var cleared = Unpaid(fx, admin, med, customer, 2, 5000);
        Return(fx, admin, partial, partial.Items[0].Id, resellable: 1);
        Return(fx, admin, cleared, cleared.Items[0].Id, resellable: 2);

        var account = fx.Sales.GetCustomerAccount(customer.Id);
        var byId = account.Sales.ToDictionary(s => s.Id);

        Assert.Equal(10_000, byId[untouched.Id].RemainingMinor);
        Assert.Equal(10_000, byId[untouched.Id].CollectibleRemainingMinor);
        Assert.Contains(account.OutstandingSales, s => s.Id == untouched.Id);

        Assert.Equal(10_000, byId[partial.Id].RemainingMinor);
        Assert.Equal(5_000, byId[partial.Id].CollectibleRemainingMinor);
        Assert.Equal(0, byId[partial.Id].PaidAmountMinor);
        Assert.NotEqual(SalePaymentStatuses.Paid, byId[partial.Id].PaymentStatus);
        Assert.Contains(account.OutstandingSales, s => s.Id == partial.Id && s.CollectibleRemainingMinor == 5_000);

        Assert.Equal(10_000, byId[cleared.Id].RemainingMinor);
        Assert.Equal(0, byId[cleared.Id].CollectibleRemainingMinor);
        Assert.Equal(0, byId[cleared.Id].PaidAmountMinor);
        Assert.NotEqual(SalePaymentStatuses.Paid, byId[cleared.Id].PaymentStatus);
        Assert.DoesNotContain(account.OutstandingSales, s => s.Id == cleared.Id);

        Assert.Equal(15_000, account.Customer.BalanceMinor);
        Assert.Equal(account.Customer.BalanceMinor, account.Sales.Sum(s => s.CollectibleRemainingMinor));
    }

    private static Medicine Seed(TestDatabaseFixture fx, long cost)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء مرتجع", SalePriceMinor = 1000, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, cost, StockMovementTypes.PurchaseIn);
        return med;
    }

    private static Sale Sell(TestDatabaseFixture fx, User admin, Medicine med, int qty, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = qty * price,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static Sale Unpaid(TestDatabaseFixture fx, User admin, Medicine med, Customer customer, int qty, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static SaleReturnRecord Return(
        TestDatabaseFixture fx,
        User admin,
        Sale sale,
        string saleItemId,
        int resellable = 0,
        int writeOff = 0,
        string? reason = null,
        string? refundMethod = null,
        string? requestId = null) =>
        fx.Sales.PostSaleReturn(Request(admin, sale.Id, requestId ?? Guid.NewGuid().ToString("D"),
            [Line(saleItemId, resellable, writeOff, reason)], refundMethod));

    private static SaleReturnRequest Request(User admin, string saleId, string requestId, List<SaleReturnQuantityRequest> lines, string? refundMethod = null) =>
        new()
        {
            SaleId = saleId,
            ActingUserId = admin.Id,
            ClientRequestId = requestId,
            Reason = "مرتجع زبون",
            RefundMethod = refundMethod,
            Lines = lines
        };

    private static SaleReturnQuantityRequest Line(string saleItemId, int resellable = 0, int writeOff = 0, string? reason = null) =>
        new()
        {
            SaleItemId = saleItemId,
            ResellableQuantity = resellable,
            WriteOffQuantity = writeOff,
            WriteOffReason = reason
        };

    private readonly record struct BatchState(string BatchId, int Qty, long Cost);

    private static BatchState Batch(TestDatabaseFixture fx, string medicineId)
    {
        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true));
        return new BatchState(batch.Id, batch.QuantityRemaining, batch.UnitCostMinor);
    }

    private static void Expire(TestDatabaseFixture fx, string batchId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE MedicineBatches SET ExpiryDate = @Expiry WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Expiry", DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@Id", batchId);
        cmd.ExecuteNonQuery();
    }

    private readonly record struct MovementRow(string Type, int Delta, string? BatchId, long Seq);

    private static List<MovementRow> Movements(TestDatabaseFixture fx, string returnId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT MovementType, QuantityDelta, BatchId, MovementSeq
            FROM StockMovements
            WHERE ReferenceType = 'SaleReturn' AND ReferenceId = @Id
            ORDER BY MovementSeq;
            """;
        cmd.Parameters.AddWithValue("@Id", returnId);
        var rows = new List<MovementRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add(new MovementRow(reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3)));
        return rows;
    }

    private static int ReturnCount(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SaleReturns WHERE SaleId = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int ReturnedQuantity(TestDatabaseFixture fx, string saleItemId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SUM(Quantity), 0) FROM SaleReturnItems WHERE SaleItemId = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleItemId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static long DebtCancelled(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SUM(DebtCancelledMinor), 0) FROM SaleReturns WHERE SaleId = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static List<(string Id, long Amount, string Method)> PaymentRows(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, p.AmountMinor, p.PaymentMethod
            FROM SalePayments p
            INNER JOIN SalePaymentAllocations a ON a.PaymentId = p.Id
            WHERE a.SaleId = @Id
            ORDER BY p.CreatedAtUtc, p.Id;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);
        var rows = new List<(string, long, string)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add((reader.GetString(0), reader.GetInt64(1), reader.GetString(2)));
        return rows;
    }

    private static void InsertPriorRefund(TestDatabaseFixture fx, string saleId, string userId, long refund)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO SaleReturns (
                Id, SaleId, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc,
                RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor,
                RefundMinor, RefundMethod)
            VALUES (
                'prior-refund', @SaleId, 'RET-PRIOR-1', 'prior-refund',
                '2026-12-01T00:00:00.000Z', '2026-12-01T00:00:00.000Z',
                @UserId, 'مبلغ مرتجع سابق', @Refund, 0, @Refund, 'Cash');
            """;
        cmd.Parameters.AddWithValue("@SaleId", saleId);
        cmd.Parameters.AddWithValue("@UserId", userId);
        cmd.Parameters.AddWithValue("@Refund", refund);
        cmd.ExecuteNonQuery();
    }

    private static int ActivityCount(TestDatabaseFixture fx, string action)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM UserActivityLogs WHERE Action = @Action;";
        cmd.Parameters.AddWithValue("@Action", action);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int OutboxCount(TestDatabaseFixture fx, string aggregateType)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SyncOutbox WHERE AggregateType = @Type;";
        cmd.Parameters.AddWithValue("@Type", aggregateType);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
