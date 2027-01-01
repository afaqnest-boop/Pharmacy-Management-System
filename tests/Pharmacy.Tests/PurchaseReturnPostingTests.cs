using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class PurchaseReturnPostingTests
{
    [Fact]
    public void FreshDatabase_HasPurchaseReturnTables()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 17 AND Name = 'PurchaseReturns';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'PurchaseReturns';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'PurchaseReturnItems';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'UX_PurchaseReturns_ClientRequestId';"));
    }

    [Fact]
    public void SoleSourceReturn_AfterAPartialSale_LeavesThePurchaseAndItsPaymentUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 500);
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var purchase = Receive(fx, supplier.Id, med.Id, qty: 10, cost: 200, paid: 800, expiryMonths: 6);
        var originalTotal = purchase.TotalCostMinor;
        var originalPaid = purchase.PaidAmountMinor;
        var originalStatus = purchase.PaymentStatus;
        Sell(fx, med.Id, 4, 500);

        var item = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items);
        var returned = Return(fx, purchase.Id, item.Id, 6, PaymentMethods.Cash, "مرتجع بعد البيع");

        Assert.Equal(1_200, returned.MerchandiseValueMinor);
        Assert.Equal(1_200, returned.DebtCancelledMinor);
        Assert.Equal(0, returned.RefundMinor);
        Assert.Null(returned.RefundMethod);
        Assert.Equal(0, BatchQty(fx, med.Id));

        var saved = fx.Purchases.GetById(purchase.Id)!;
        Assert.Equal(originalTotal, saved.TotalCostMinor);
        Assert.Equal(originalPaid, saved.PaidAmountMinor);
        Assert.Equal(originalStatus, saved.PaymentStatus);
        Assert.Equal(1_200, saved.ReturnDebtCancelledMinor);
        Assert.Equal(0, saved.CollectibleRemainingMinor);
        Assert.Single(fx.Purchases.GetPaymentsForSupplier(supplier.Id));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
    }

    [Fact]
    public void CustomerReturnRestoredToTheSamePurchaseBatch_CanStillBeReturnedToTheSupplier()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 500);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد بعد مرتجع الزبون" });
        var purchase = Receive(fx, supplier.Id, med.Id, qty: 6, cost: 200, paid: 1_200, expiryMonths: 6);
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1_000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 500 }]
        });
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع زبون",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 2 }]
        });

        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        var returned = Return(fx, purchase.Id, itemId, 6, PaymentMethods.Cash, "إعادة التشغيلة كاملة");
        Assert.Equal(1_200, returned.RefundMinor);
        Assert.Equal(0, BatchQty(fx, med.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VoidedSale_DoesNotBlockTheSupplierReturnOrTheCancellation(bool cancel)
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 500);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد بعد إلغاء البيع" });
        var customer = fx.SaveCustomer(new Customer { Name = "عميل" });
        var purchase = Receive(fx, supplier.Id, med.Id, qty: 10, cost: 100, paid: 0, expiryMonths: 6);
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 500 }]
        });
        fx.Sales.VoidSale(sale.Id, "خطأ في الفاتورة", fx.Admin.Id);

        if (cancel)
            fx.Purchases.CancelPurchase(purchase.Id, "فاتورة خاطئة", fx.Admin.Id);
        else
            Assert.Equal(1_000, Return(fx, purchase.Id, Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id, 10, null, "إعادة الكل").DebtCancelledMinor);
        Assert.Equal(0, BatchQty(fx, med.Id));
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
    }

    [Fact]
    public void SecondReturn_CannotExceedWhatRemains_AndExpiredStockCanBeReturned()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الصلاحية" });
        var purchase = Receive(fx, supplier.Id, med.Id, qty: 8, cost: 100, paid: 0, expiryMonths: -1);
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;

        var first = Return(fx, purchase.Id, itemId, 3, null, "جزء أول");
        Assert.Equal(300, first.DebtCancelledMinor);
        var second = Return(fx, purchase.Id, itemId, 5, null, "الكمية المنتهية المتبقية");
        Assert.Equal(500, second.DebtCancelledMinor);
        Assert.Equal(0, BatchQty(fx, med.Id));

        var error = Assert.Throws<ArgumentException>(() => Return(fx, purchase.Id, itemId, 1, null, "زيادة"));
        Assert.Equal(PurchaseReturnRules.ExceedsReturnableMessage, error.Message);
    }

    [Fact]
    public void MergedBatch_AndPositiveAdjustment_CannotBeReturned()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد مشترك" });
        var expiry = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");
        var first = Receive(fx, supplier.Id, med.Id, 5, 100, 0, expiry);
        var second = Receive(fx, supplier.Id, med.Id, 5, 100, 0, expiry);
        var firstItem = Assert.Single(fx.Purchases.GetById(first.Id)!.Items).Id;
        var merged = Assert.Throws<ArgumentException>(() => Return(fx, first.Id, firstItem, 1, null, "تشغيلة مشتركة"));
        Assert.Equal(PurchaseReturnRules.ProvenanceBlockedMessage, merged.Message);
        Assert.Equal(10, BatchQty(fx, med.Id));

        var separate = Medicine(fx, salePrice: 100);
        var adjustedPurchase = Receive(fx, supplier.Id, separate.Id, 5, 100, 0, DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"));
        fx.AdjustBatch(separate.Id, "B1", DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"), 2, 100, StockMovementTypes.Adjustment, "جرد");
        var adjustedItem = Assert.Single(fx.Purchases.GetById(adjustedPurchase.Id)!.Items).Id;
        var adjusted = Assert.Throws<ArgumentException>(() => Return(fx, adjustedPurchase.Id, adjustedItem, 1, null, "بعد الجرد"));
        Assert.Equal(PurchaseReturnRules.ProvenanceBlockedMessage, adjusted.Message);
    }

    [Fact]
    public void FullyPaidReturn_RefundsOnlyTheExcess_AndDoesNotRewriteThePayment()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد مدفوع" });
        var purchase = Receive(fx, supplier.Id, med.Id, 10, 100, paid: 1_000, expiryMonths: 4);
        var before = fx.Purchases.GetPaymentsForSupplier(supplier.Id).Single();
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;

        var missing = Assert.Throws<ArgumentException>(() => Return(fx, purchase.Id, itemId, 4, null, "بدون طريقة"));
        Assert.Equal(PurchaseReturnRules.RefundMethodRequiredMessage, missing.Message);

        var returned = Return(fx, purchase.Id, itemId, 4, PaymentMethods.Card, "استرداد");
        Assert.Equal(0, returned.DebtCancelledMinor);
        Assert.Equal(400, returned.RefundMinor);
        Assert.Equal(PaymentMethods.Card, returned.RefundMethod);

        var saved = fx.Purchases.GetById(purchase.Id)!;
        Assert.Equal(1_000, saved.TotalCostMinor);
        Assert.Equal(1_000, saved.PaidAmountMinor);
        Assert.Equal(PurchasePaymentStatuses.Paid, saved.PaymentStatus);
        var after = fx.Purchases.GetPaymentsForSupplier(supplier.Id).Single();
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.AmountMinor, after.AmountMinor);
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
    }

    [Fact]
    public void CancelledDebt_CannotBePaidAgain()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد دين" });
        var purchase = Receive(fx, supplier.Id, med.Id, 10, 100, paid: 0, expiryMonths: 4);
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        Return(fx, purchase.Id, itemId, 10, null, "إلغاء الدين");

        var error = Assert.Throws<ArgumentException>(() => fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = supplier.Id,
            AmountMinor = 100,
            RecordedByUserId = fx.Admin.Id,
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = 100 }]
        }));
        Assert.Equal("لا يوجد رصيد مستحق على هذه الفاتورة.", error.Message);
        Assert.Empty(fx.Purchases.GetPaymentsForSupplier(supplier.Id));
        Assert.Equal(PurchasePaymentStatuses.Unpaid, fx.Purchases.GetById(purchase.Id)!.PaymentStatus);
    }

    [Fact]
    public void CashierAndInactiveAdmin_AreRejected_AndTheSameRequestPostsOnce()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الصلاحية" });
        var purchase = Receive(fx, supplier.Id, med.Id, 4, 100, 0, 6);
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        var cashier = fx.Users.Create("cashier-pr", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        var denied = Assert.Throws<InvalidOperationException>(() => Return(fx, purchase.Id, itemId, 1, null, "كاشير", cashier.Id));
        Assert.Equal("ليست لديك صلاحية لهذه العملية.", denied.Message);

        var extra = fx.Users.Create("admin-off", "1234", "مدير متوقف", UserRoles.Admin, actingUserId: fx.Admin.Id);
        fx.Users.Update(extra.Id, extra.FullName, UserRoles.Admin, isActive: false, actingUserId: fx.Admin.Id);
        var inactive = Assert.Throws<InvalidOperationException>(() => Return(fx, purchase.Id, itemId, 1, null, "متوقف", extra.Id));
        Assert.Equal("المستخدم غير نشط.", inactive.Message);

        var requestId = Guid.NewGuid().ToString("D");
        var first = Return(fx, purchase.Id, itemId, 1, null, "مرة", clientRequestId: requestId);
        var second = Return(fx, purchase.Id, itemId, 1, null, "مرة", clientRequestId: requestId);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(3, BatchQty(fx, med.Id));
    }

    [Fact]
    public void ConcurrentReturns_CannotDriveTheBatchNegative()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد متزامن" });
        var purchase = Receive(fx, supplier.Id, med.Id, 5, 100, 0, 6);
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        Exception? firstError = null;
        Exception? secondError = null;
        PurchaseReturnRecord? first = null;
        PurchaseReturnRecord? second = null;
        var ready = new ManualResetEventSlim(false);

        var a = new Thread(() =>
        {
            ready.Wait();
            try { first = Return(fx, purchase.Id, itemId, 5, null, "أ", clientRequestId: "concurrent-a"); }
            catch (Exception ex) { firstError = ex; }
        });
        var b = new Thread(() =>
        {
            ready.Wait();
            try { second = Return(fx, purchase.Id, itemId, 5, null, "ب", clientRequestId: "concurrent-b"); }
            catch (Exception ex) { secondError = ex; }
        });
        a.Start();
        b.Start();
        ready.Set();
        Assert.True(a.Join(TimeSpan.FromSeconds(20)));
        Assert.True(b.Join(TimeSpan.FromSeconds(20)));

        var winners = new[] { first, second }.Count(item => item is not null);
        var failures = new[] { firstError, secondError }.Count(item => item is not null);
        Assert.Equal(1, winners);
        Assert.Equal(1, failures);
        Assert.Equal(0, BatchQty(fx, med.Id));
    }

    [Fact]
    public void FaultBeforeCommit_RollsTheReturnBack()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد التراجع" });
        var purchase = Receive(fx, supplier.Id, med.Id, 3, 100, 0, 6);
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        PurchaseRepository.ReturnPostingFaultForTests = "stock";
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => Return(fx, purchase.Id, itemId, 1, null, "فشل"));
            Assert.Equal(PurchaseRepository.ReturnFaultMessage, error.Message);
        }
        finally
        {
            PurchaseRepository.ReturnPostingFaultForTests = null;
        }

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM PurchaseReturns;"));
        Assert.Equal(3, BatchQty(fx, med.Id));
        Assert.Equal(300, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
    }

    [Fact]
    public void PostedReturn_IsAnOutboxEvent_AndPurchaseWithNoSupplierIsRejected()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var error = Assert.Throws<ArgumentException>(() => Receive(fx, supplierId: null, med.Id, 2, 100, 0, 4));
        Assert.Equal(PurchaseReceivingRules.SupplierRequiredForBalanceMessage, error.Message);

        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الصادر" });
        var purchase = Receive(fx, supplier.Id, med.Id, 2, 100, 0, 4);
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        var returned = Return(fx, purchase.Id, itemId, 1, null, "صادر");
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, $"SELECT COUNT(*) FROM SyncOutbox WHERE AggregateType = '{SyncAggregateTypes.PurchaseReturn}' AND AggregateId = '{returned.Id}';"));
        Assert.Equal(1L, Scalar(conn, $"SELECT COUNT(*) FROM UserActivityLogs WHERE Action = '{UserActivityActions.PurchaseReturnRecorded}';"));
    }

    [Fact]
    public void PurchaseReport_UsesTheReturnDate_AndKeepsTheInvoiceRow()
    {
        using var fx = new TestDatabaseFixture();
        var med = Medicine(fx, salePrice: 100);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد التقرير" });
        var yesterday = DateTime.Today.AddDays(-1);
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PurchaseDateUtcOverride = yesterday.ToUniversalTime(),
            PaidAmountMinor = 0,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "OLD",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 5,
                    UnitCostMinor = 200
                }
            ]
        });
        var itemId = Assert.Single(fx.Purchases.GetById(purchase.Id)!.Items).Id;
        Return(fx, purchase.Id, itemId, 2, null, "تقرير");

        var originalDay = fx.Reports.GetPurchasesReport(yesterday, yesterday);
        Assert.Equal(1_000, originalDay.TotalPurchasesMinor);
        Assert.Equal(1_000, Assert.Single(originalDay.Rows).TotalCostMinor);
        Assert.Equal(0, originalDay.ReturnCount);

        var today = fx.Reports.GetPurchasesReport(DateTime.Today, DateTime.Today);
        Assert.Equal(-400, today.TotalPurchasesMinor);
        Assert.Equal(1, today.ReturnCount);
        Assert.Empty(today.Rows);

        var both = fx.Reports.GetPurchasesReport(yesterday, DateTime.Today);
        Assert.Equal(600, both.TotalPurchasesMinor);
        Assert.Equal(1_000, Assert.Single(both.Rows).TotalCostMinor);

        var financial = fx.Reports.GetFinancialSummary(yesterday, DateTime.Today);
        Assert.Equal(600, financial.TotalPurchasesMinor);
        Assert.Equal(400, financial.PurchaseReturnCreditMinor);
        Assert.Contains(financial.DailyBreakdown, day => day.PurchaseReturnCreditMinor == 400);

        var dashboard = fx.Reports.GetDashboardSummary();
        Assert.Equal(-400, dashboard.TodayPurchasesMinor);
        Assert.Equal(0, dashboard.TodayPurchasesCount);
    }

    private static Purchase Receive(TestDatabaseFixture fx, string? supplierId, string medicineId, int qty, long cost, long paid, int expiryMonths)
    {
        var expiry = DateTime.Today.AddMonths(expiryMonths).ToString("yyyy-MM-dd");
        return Receive(fx, supplierId, medicineId, qty, cost, paid, expiry, Guid.NewGuid().ToString("N")[..8]);
    }

    private static Purchase Receive(
        TestDatabaseFixture fx,
        string? supplierId,
        string medicineId,
        int qty,
        long cost,
        long paid,
        string expiry,
        string batch = "B1") =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = paid,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicineId,
                    BatchNumber = batch,
                    ExpiryDate = expiry,
                    Quantity = qty,
                    UnitCostMinor = cost
                }
            ]
        });

    private static PurchaseReturnRecord Return(
        TestDatabaseFixture fx,
        string purchaseId,
        string itemId,
        int quantity,
        string? method,
        string reason,
        string? actingUserId = null,
        string? clientRequestId = null) =>
        fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchaseId,
            ActingUserId = actingUserId ?? fx.Admin.Id,
            ClientRequestId = clientRequestId ?? Guid.NewGuid().ToString("D"),
            Reason = reason,
            RefundMethod = method,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = itemId, Quantity = quantity }]
        });

    private static void Sell(TestDatabaseFixture fx, string medicineId, int qty, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = qty * price,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = qty, UnitPriceMinor = price }]
        });

    private static Medicine Medicine(TestDatabaseFixture fx, long salePrice) =>
        fx.SaveMedicine(new Medicine
        {
            ArabicName = "صنف",
            SalePriceMinor = salePrice,
            DefaultPurchasePriceMinor = 100
        });

    private static int BatchQty(TestDatabaseFixture fx, string medicineId) =>
        fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true).Sum(batch => batch.QuantityRemaining);

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
