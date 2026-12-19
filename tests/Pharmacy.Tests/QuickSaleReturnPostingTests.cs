using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class QuickSaleReturnPostingTests
{
    [Fact]
    public void Refund_UsesOriginalSalePrice_AfterCatalogPriceChanges()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء السعر", "BC-PRICE", cost: 200, price: 400);
        Sell(fx, med, 2, 400);
        med.SalePriceMinor = 900;
        fx.Medicines.Save(med, fx.Admin.Id);

        var posted = Post(fx, med.Id, resellable: 2, refundMethod: PaymentMethods.Cash);

        Assert.Equal(800, posted.MerchandiseValueMinor);
        Assert.Equal(800, posted.RefundMinor);
        Assert.Equal(0, posted.DebtCancelledMinor);
        Assert.Equal(400, posted.Items.Sum(item => item.ValueMinor) / 2);
    }

    [Fact]
    public void Refund_UsesDiscountedOriginalLineValue()
    {
        using var fx = new TestDatabaseFixture();
        var first = Seed(fx, "دواء الخصم أ", "BC-DA", cost: 100, price: 1000);
        var second = Seed(fx, "دواء الخصم ب", "BC-DB", cost: 100, price: 1000);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1500,
            DiscountMinor = 500,
            DiscountReason = "خصم تجريبي",
            Items =
            [
                new SaleCheckoutItemRequest { MedicineId = first.Id, Quantity = 1, UnitPriceMinor = 1000 },
                new SaleCheckoutItemRequest { MedicineId = second.Id, Quantity = 1, UnitPriceMinor = 1000 }
            ]
        });

        var posted = Post(fx, first.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        Assert.Equal(750, posted.MerchandiseValueMinor);
        Assert.Equal(750, posted.RefundMinor);
    }

    [Fact]
    public void Allocation_TakesTheOldestRemainingSaleFirst()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء الترتيب", "BC-OLD", cost: 100, price: 500);
        Sell(fx, med, 1, 400);
        Sell(fx, med, 1, 700);

        var first = Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        Assert.Equal(400, first.RefundMinor);

        var second = Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        Assert.Equal(700, second.RefundMinor);
    }

    [Fact]
    public void Quantity_CannotExceedRemainingSold_IncludingInvoiceAndQuickReturns()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء الحد", "BC-LIM", cost: 100, price: 500);
        var sale = Sell(fx, med, 3, 500);
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع فاتورة",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });

        var tooMany = Assert.Throws<ArgumentException>(() => Post(fx, med.Id, resellable: 3, refundMethod: PaymentMethods.Cash));
        Assert.Equal(QuickSaleReturnRules.ExceedsSoldMessage, tooMany.Message);

        Post(fx, med.Id, resellable: 2, refundMethod: PaymentMethods.Cash);
        var again = Assert.Throws<ArgumentException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(QuickSaleReturnRules.ExceedsSoldMessage, again.Message);

        var workspace = fx.Sales.GetSaleReturnWorkspace(sale.Id)!;
        Assert.Equal(0, workspace.Lines[0].RemainingQuantity);
    }

    [Fact]
    public void QuickReturn_BlocksVoid_AndReducesLaterInvoiceReturn()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء التوافق", "BC-INV", cost: 100, price: 500);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون آجل" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 1000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 500 }]
        });

        Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        var voided = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "بعد المرتجع السريع", fx.Admin.Id));
        Assert.Equal(SaleVoidRules.HasReturnMessage, voided.Message);
        Assert.True(fx.Sales.HasPostedReturn(sale.Id));

        var workspace = fx.Sales.GetSaleReturnWorkspace(sale.Id)!;
        Assert.Equal(1, workspace.Lines[0].RemainingQuantity);
        var tooMany = Assert.Throws<ArgumentException>(() => fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع فاتورة",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 2 }]
        }));
        Assert.Equal(SaleReturnRules.ExceedsSoldMessage, tooMany.Message);
    }

    [Fact]
    public void ResellableReturn_RestoresOriginalBatchCost_WriteOffDoesNotIncreaseStock()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء المخزون", "BC-STK", cost: 250, price: 600);
        Sell(fx, med, 3, 600);
        var before = Batch(fx, med.Id);

        var resellable = Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        Assert.Equal(before.Qty + 1, Batch(fx, med.Id).Qty);
        Assert.Equal(before.Cost, Batch(fx, med.Id).Cost);
        Assert.Equal(250, resellable.Items.Single().UnitCostMinor);

        var writeOff = Post(fx, med.Id, writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged, refundMethod: PaymentMethods.Cash);
        Assert.Equal(before.Qty + 1, Batch(fx, med.Id).Qty);
        var movements = Movements(fx, writeOff.Id);
        Assert.Equal(2, movements.Count);
        Assert.Equal(StockMovementTypes.SaleReturnIn, movements[0].Type);
        Assert.Equal(StockMovementTypes.SaleReturnWriteOff, movements[1].Type);
    }

    [Fact]
    public void UnpaidSale_IsRejected_AndLeavesCustomerDebtUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء الدين", "BC-DBT", cost: 100, price: 1000);
        var customer = fx.SaveCustomer(new Customer { Name = "مدين" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 1000 }]
        });
        var before = SnapshotDebt(fx, customer.Id, sale.Id);

        var rejected = Assert.Throws<ArgumentException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(QuickSaleReturnRules.UnpaidOrPartialMessage, rejected.Message);
        AssertDebtUnchanged(fx, customer.Id, sale.Id, before);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM QuickSaleReturns;"));
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'QuickSaleReturn';"));
    }

    [Fact]
    public void PartiallyPaidSale_IsRejected_AndLeavesPaymentAllocationsUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء جزئي", "BC-PART", cost: 100, price: 1000);
        var customer = fx.SaveCustomer(new Customer { Name = "مدين جزئي" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 400,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 1000 }]
        });
        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 300,
            RecordedByUserId = fx.Admin.Id,
            PaymentMethod = PaymentMethods.Cash,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 300 }]
        });
        var before = SnapshotDebt(fx, customer.Id, sale.Id);
        Assert.Equal(700, before.PaidAmountMinor);
        Assert.Equal(1300, before.BalanceMinor);

        var rejected = Assert.Throws<ArgumentException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(QuickSaleReturnRules.UnpaidOrPartialMessage, rejected.Message);
        AssertDebtUnchanged(fx, customer.Id, sale.Id, before);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM QuickSaleReturns;"));
    }

    [Fact]
    public void FullyPaidSale_RefundsMoneyOnly_AndDoesNotChangeOtherOutstandingDebt()
    {
        using var fx = new TestDatabaseFixture();
        var credit = Seed(fx, "دواء آجل", "BC-CR", cost: 100, price: 1000);
        var paidMed = Seed(fx, "دواء مدفوع", "BC-PD", cost: 100, price: 500);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون مختلط" });
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = credit.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var paid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 500,
            Items = [new SaleCheckoutItemRequest { MedicineId = paidMed.Id, Quantity = 1, UnitPriceMinor = 500 }]
        });
        var unpaidBefore = SnapshotDebt(fx, customer.Id, unpaid.Id);
        var paidBefore = SnapshotDebt(fx, customer.Id, paid.Id);

        var posted = Post(fx, paidMed.Id, resellable: 1, refundMethod: PaymentMethods.Cash);

        Assert.Equal(500, posted.RefundMinor);
        Assert.Equal(0, posted.DebtCancelledMinor);
        Assert.Equal(paid.Id, posted.Allocations.Single().SaleId);
        Assert.Equal(0, Count(fx, """
            SELECT COUNT(*) FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE e.SourceType = 'QuickSaleReturn' AND e.SourceId = @Id AND a.Code = '1200';
            """, posted.Id));
        AssertDebtUnchanged(fx, customer.Id, unpaid.Id, unpaidBefore);
        Assert.Equal(paidBefore.BalanceMinor, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(paidBefore.PaidAmountMinor, ScalarSale(fx, paid.Id, "PaidAmountMinor"));
        Assert.Equal(paidBefore.PaymentStatus, TextSale(fx, paid.Id, "PaymentStatus"));
        Assert.Equal(paidBefore.CollectibleRemainingMinor, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == paid.Id).CollectibleRemainingMinor);
        Assert.Equal(paidBefore.AllocationCount, Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;", paid.Id));
        Assert.Equal(paidBefore.AllocationTotalMinor, Count(fx, "SELECT COALESCE(SUM(AmountMinor), 0) FROM SalePaymentAllocations WHERE SaleId = @Id;", paid.Id));
    }

    [Fact]
    public void SalePaidLater_BecomesEligible_WithoutChangingTheRecordedPayment()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء السداد", "BC-PAY", cost: 100, price: 1000);
        var customer = fx.SaveCustomer(new Customer { Name = "سدد لاحقاً" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 1000,
            RecordedByUserId = fx.Admin.Id,
            PaymentMethod = PaymentMethods.Cash,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 1000 }]
        });
        var before = SnapshotDebt(fx, customer.Id, sale.Id);
        Assert.Equal(0, before.BalanceMinor);
        Assert.Equal("Paid", before.PaymentStatus);

        var posted = Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);

        Assert.Equal(1000, posted.RefundMinor);
        Assert.Equal(0, posted.DebtCancelledMinor);
        Assert.Equal(before.BalanceMinor, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(before.PaidAmountMinor, ScalarSale(fx, sale.Id, "PaidAmountMinor"));
        Assert.Equal(before.PaymentStatus, TextSale(fx, sale.Id, "PaymentStatus"));
        Assert.Equal(before.CollectibleRemainingMinor, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == sale.Id).CollectibleRemainingMinor);
        Assert.Equal(before.AllocationCount, Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;", sale.Id));
        Assert.Equal(before.AllocationTotalMinor, Count(fx, "SELECT COALESCE(SUM(AmountMinor), 0) FROM SalePaymentAllocations WHERE SaleId = @Id;", sale.Id));
    }

    [Fact]
    public void OlderUnpaidSale_IsSkipped_WhenALaterFullyPaidSaleCanCoverTheQuantity()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء التخطي", "BC-SKIP", cost: 100, price: 500);
        var customer = fx.SaveCustomer(new Customer { Name = "آجل ثم نقدي" });
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 400 }]
        });
        var paid = Sell(fx, med, 1, 700);
        var unpaidBefore = SnapshotDebt(fx, customer.Id, unpaid.Id);

        var option = fx.Sales.FindQuickReturnMedicineByBarcode("BC-SKIP");
        Assert.Equal(1, option!.RemainingQuantity);

        var posted = Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        Assert.Equal(700, posted.RefundMinor);
        Assert.Equal(paid.Id, posted.Allocations.Single().SaleId);
        AssertDebtUnchanged(fx, customer.Id, unpaid.Id, unpaidBefore);

        var again = Assert.Throws<ArgumentException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(QuickSaleReturnRules.UnpaidOrPartialMessage, again.Message);
        AssertDebtUnchanged(fx, customer.Id, unpaid.Id, unpaidBefore);
    }

    [Fact]
    public void DebtCancellation_RequiresCustomer_AndLeavesBalancesUnchangedWhenMissing()
    {
        using var fx = new TestDatabaseFixture();
        var paidMed = Seed(fx, "دواء الرد", "BC-REQ", cost: 100, price: 1000);
        var creditMed = Seed(fx, "دواء الآجل", "BC-REQ2", cost: 100, price: 800);
        var customer = fx.SaveCustomer(new Customer { Name = "مطلوب" });
        Sell(fx, paidMed, 1, 1000);
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 800 }]
        });
        var before = SnapshotDebt(fx, customer.Id, unpaid.Id);

        var missing = Assert.Throws<ArgumentException>(() => fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "بدون عميل",
            ApplyDebtCancellation = true,
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        }));
        Assert.Equal(QuickSaleReturnRules.CustomerRequiredMessage, missing.Message);
        AssertDebtUnchanged(fx, customer.Id, unpaid.Id, before);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM QuickSaleReturns;"));
    }

    [Fact]
    public void UncheckedDebtOption_RefundsCash_AndDoesNotChangeCustomerDebt()
    {
        using var fx = new TestDatabaseFixture();
        var paidMed = Seed(fx, "دواء نقدي", "BC-OFF", cost: 100, price: 1000);
        var creditMed = Seed(fx, "دواء دين", "BC-OFF2", cost: 100, price: 700);
        var customer = fx.SaveCustomer(new Customer { Name = "بدون خصم" });
        Sell(fx, paidMed, 1, 1000);
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 700 }]
        });
        var before = SnapshotDebt(fx, customer.Id, unpaid.Id);

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "رد نقدي",
            ApplyDebtCancellation = false,
            CustomerId = customer.Id,
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });

        Assert.Equal(1000, posted.RefundMinor);
        Assert.Equal(0, posted.DebtCancelledMinor);
        Assert.False(posted.ApplyDebtCancellation);
        AssertDebtUnchanged(fx, customer.Id, unpaid.Id, before);
    }

    [Fact]
    public void PartialDebtCancellation_ReducesDebtOnly_AndNeedsNoCashRefund()
    {
        using var fx = new TestDatabaseFixture();
        var paidMed = Seed(fx, "دواء جزئي الدين", "BC-PARTD", cost: 100, price: 400);
        var creditMed = Seed(fx, "دواء قائم", "BC-PARTD2", cost: 100, price: 1000);
        var customer = fx.SaveCustomer(new Customer { Name = "دين أكبر" });
        Sell(fx, paidMed, 1, 400);
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var allocationsBefore = Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;", unpaid.Id);

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "خصم جزئي",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });

        Assert.Equal(400, posted.MerchandiseValueMinor);
        Assert.Equal(400, posted.DebtCancelledMinor);
        Assert.Equal(0, posted.RefundMinor);
        Assert.Null(posted.RefundMethod);
        Assert.Equal(600, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(600, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == unpaid.Id).CollectibleRemainingMinor);
        Assert.Equal(0, ScalarSale(fx, unpaid.Id, "PaidAmountMinor"));
        Assert.Equal(allocationsBefore, Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;", unpaid.Id));
        Assert.Equal(unpaid.Id, posted.Sales.Single(s => s.DebtCancelledMinor > 0).SaleId);
    }

    [Fact]
    public void FullDebtCancellation_ClearsOutstandingDebt_WhenReturnCoversIt()
    {
        using var fx = new TestDatabaseFixture();
        var paidMed = Seed(fx, "دواء كامل", "BC-FULLD", cost: 100, price: 1000);
        var creditMed = Seed(fx, "دواء مسدد بالمرتجع", "BC-FULLD2", cost: 100, price: 600);
        var customer = fx.SaveCustomer(new Customer { Name = "دين مساو" });
        Sell(fx, paidMed, 1, 1000);
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 600 }]
        });

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "خصم كامل مع باق",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });

        Assert.Equal(1000, posted.MerchandiseValueMinor);
        Assert.Equal(600, posted.DebtCancelledMinor);
        Assert.Equal(400, posted.RefundMinor);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(0, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == unpaid.Id).CollectibleRemainingMinor);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void ReturnExceedingDebt_RefundsRemainder_AndDoesNotTouchAnotherCustomer()
    {
        using var fx = new TestDatabaseFixture();
        var paidMed = Seed(fx, "دواء الفائض", "BC-EXC", cost: 100, price: 1000);
        var creditMed = Seed(fx, "دواء عميل أ", "BC-EXC2", cost: 100, price: 300);
        var otherMed = Seed(fx, "دواء عميل ب", "BC-EXC3", cost: 100, price: 900);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل أ" });
        var other = fx.SaveCustomer(new Customer { Name = "عميل ب" });
        Sell(fx, paidMed, 1, 1000);
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 300 }]
        });
        var otherSale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = other.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = otherMed.Id, Quantity = 1, UnitPriceMinor = 900 }]
        });
        var otherBefore = SnapshotDebt(fx, other.Id, otherSale.Id);

        var preview = fx.Sales.PreviewQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            Reason = "معاينة",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(1000, preview.MerchandiseValueMinor);
        Assert.Equal(300, preview.DebtReliefMinor);
        Assert.Equal(700, preview.RefundMinor);
        Assert.Equal(0, preview.RemainingDebtMinor);

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "فائض بعد الدين",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });

        Assert.Equal(300, posted.DebtCancelledMinor);
        Assert.Equal(700, posted.RefundMinor);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(0, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == unpaid.Id).CollectibleRemainingMinor);
        AssertDebtUnchanged(fx, other.Id, otherSale.Id, otherBefore);
        Assert.DoesNotContain(posted.Sales, sale => sale.SaleId == otherSale.Id && sale.DebtCancelledMinor > 0);
    }

    [Fact]
    public void CashCardAndBankRefunds_PostOnce_AndCashRefundReducesCashbox()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 0,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        var med = Seed(fx, "دواء الصندوق", "BC-CASH", cost: 100, price: 1000);
        Sell(fx, med, 1, 1000, PaymentMethods.Cash);
        Sell(fx, med, 1, 1000, PaymentMethods.Card);
        Sell(fx, med, 1, 1000, PaymentMethods.BankTransfer);

        var cashBefore = cashbox.GetSnapshot().CurrentBalanceMinor;
        var cashReturn = Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash);
        Assert.Equal(cashBefore - 1000, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(1, JournalCount(fx, cashReturn.Id));

        var afterCash = cashbox.GetSnapshot().CurrentBalanceMinor;
        Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Card);
        Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.BankTransfer);
        Assert.Equal(afterCash, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void DuplicateClientRequest_DoesNotRepeatStockDebtOrJournal()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء التكرار", "BC-DUP", cost: 100, price: 500);
        Sell(fx, med, 2, 500);
        var request = Request(fx, med.Id, 1, PaymentMethods.Cash, "same-quick");
        var first = fx.Sales.PostQuickSaleReturn(request);
        var qty = Batch(fx, med.Id).Qty;
        var second = fx.Sales.PostQuickSaleReturn(request);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(qty, Batch(fx, med.Id).Qty);
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM QuickSaleReturns;"));
        Assert.Equal(1, JournalCount(fx, first.Id));
        Assert.Equal(1, Count(fx, "SELECT COUNT(*) FROM SyncOutbox WHERE AggregateType = 'QuickSaleReturn';"));
    }

    [Fact]
    public void Cashier_CannotPost_AndFaultRollsBackTheWholeReturn()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء الصلاحية", "BC-AUTH", cost: 100, price: 500);
        Sell(fx, med, 1, 500);
        var cashier = fx.Users.Create("cashier-quick", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        var denied = Assert.Throws<InvalidOperationException>(() => fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = cashier.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "محاولة",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = med.Id, ResellableQuantity = 1 }]
        }));
        Assert.Contains("صلاحية", denied.Message);

        var qty = Batch(fx, med.Id).Qty;
        SalesRepository.QuickReturnPostingFaultForTests = "stock";
        try
        {
            Assert.Throws<InvalidOperationException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        }
        finally
        {
            SalesRepository.QuickReturnPostingFaultForTests = null;
        }

        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM QuickSaleReturns;"));
        Assert.Equal(qty, Batch(fx, med.Id).Qty);
    }

    [Fact]
    public void Reports_IncludeQuickReturns_AndClosedPeriodOrEmptyCashRejectTheRefund()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء التقرير", "BC-REP", cost: 300, price: 1000);
        Sell(fx, med, 3, 1000);
        Post(fx, med.Id, resellable: 1, writeOff: 1, reason: SaleReturnWriteOffReasons.Unfit, refundMethod: PaymentMethods.Cash);

        var report = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(1, report.ReturnCount);
        Assert.Equal(2000, report.MerchandiseCreditMinor);
        Assert.Equal(2000, report.RefundMinor);
        Assert.Equal(300, report.CogsReversedMinor);
        Assert.Equal(300, report.UnsellableLossMinor);
        var dashboard = fx.Reports.GetDashboardSummary(DateTime.Today);
        Assert.Equal(1, dashboard.TodayReturnCount);
        Assert.Equal(2000, dashboard.TodayRefundMinor);

        using (var conn = fx.Factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE AppSettings SET Value = @Day WHERE Key = @Key;";
            cmd.Parameters.AddWithValue("@Day", DateTime.Today.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@Key", AccountingSettingKeys.ClosedThroughBusinessDate);
            cmd.ExecuteNonQuery();
        }

        var closed = Assert.Throws<InvalidOperationException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(LedgerWriter.ClosedPeriodMessage, closed.Message);
    }

    [Fact]
    public void CashRefund_CannotMakeCashboxNegative()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 0,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        var med = Seed(fx, "دواء السالب", "BC-NEG", cost: 100, price: 1000);
        Sell(fx, med, 1, 1000);
        cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 1000,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-rent",
            Description = "تصفير الصندوق",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal(0, cashbox.GetSnapshot().CurrentBalanceMinor);

        var rejected = Assert.Throws<InvalidOperationException>(() => Post(fx, med.Id, resellable: 1, refundMethod: PaymentMethods.Cash));
        Assert.Equal(LedgerWriter.NegativeCashMessage, rejected.Message);
        Assert.Equal(0, Count(fx, "SELECT COUNT(*) FROM QuickSaleReturns;"));
    }

    [Fact]
    public void MultipleMedicines_ShareOneReturnDocument()
    {
        using var fx = new TestDatabaseFixture();
        var first = Seed(fx, "دواء أول", "BC-M1", cost: 100, price: 400);
        var second = Seed(fx, "دواء ثان", "BC-M2", cost: 100, price: 600);
        Sell(fx, first, 1, 400);
        Sell(fx, second, 1, 600);

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "صنفان",
            RefundMethod = PaymentMethods.Cash,
            Lines =
            [
                new QuickSaleReturnMedicineRequest { MedicineId = first.Id, ResellableQuantity = 1 },
                new QuickSaleReturnMedicineRequest { MedicineId = second.Id, ResellableQuantity = 1 }
            ]
        });

        Assert.StartsWith("QRET-", posted.ReturnNumber);
        Assert.Equal(1000, posted.RefundMinor);
        Assert.Equal(2, posted.Items.Count);
        Assert.Equal(2, posted.Allocations.Count);
        var found = fx.Sales.FindQuickReturnMedicineByBarcode("BC-M1");
        Assert.Equal(0, found!.RemainingQuantity);
    }

    [Fact]
    public void FreshDatabase_AppliesMigration20()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 20 AND Name = 'QuickSaleReturns';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 21 AND Name = 'QuickSaleReturnOptionalDebt';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'QuickSaleReturns';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'QuickSaleReturnAllocations';"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'QuickSaleReturnSales';"));
    }

    private static Medicine Seed(TestDatabaseFixture fx, string name, string barcode, long cost, long price)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = name, Barcode = barcode, SalePriceMinor = price, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, cost, StockMovementTypes.PurchaseIn);
        return fx.Medicines.GetById(med.Id)!;
    }

    private static Sale Sell(TestDatabaseFixture fx, Medicine med, int qty, long price, string method = PaymentMethods.Cash) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = qty * price,
            PaymentMethod = method,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static QuickSaleReturnRecord Post(
        TestDatabaseFixture fx,
        string medicineId,
        int resellable = 0,
        int writeOff = 0,
        string? reason = null,
        string? refundMethod = null) =>
        fx.Sales.PostQuickSaleReturn(Request(fx, medicineId, resellable, refundMethod, Guid.NewGuid().ToString("D"), writeOff, reason));

    private static QuickSaleReturnRequest Request(
        TestDatabaseFixture fx,
        string medicineId,
        int resellable,
        string? refundMethod,
        string requestId,
        int writeOff = 0,
        string? reason = null) =>
        new()
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = requestId,
            Reason = "مرتجع سريع",
            RefundMethod = refundMethod,
            Lines =
            [
                new QuickSaleReturnMedicineRequest
                {
                    MedicineId = medicineId,
                    ResellableQuantity = resellable,
                    WriteOffQuantity = writeOff,
                    WriteOffReason = reason
                }
            ]
        };

    private static (int Qty, long Cost) Batch(TestDatabaseFixture fx, string medicineId)
    {
        var batch = Assert.Single(fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true));
        return (batch.QuantityRemaining, batch.UnitCostMinor);
    }

    private static List<(string Type, int Delta)> Movements(TestDatabaseFixture fx, string returnId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT MovementType, QuantityDelta FROM StockMovements
            WHERE ReferenceType = 'QuickSaleReturn' AND ReferenceId = @Id
            ORDER BY MovementSeq;
            """;
        cmd.Parameters.AddWithValue("@Id", returnId);
        var rows = new List<(string, int)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add((reader.GetString(0), reader.GetInt32(1)));
        return rows;
    }

    private static DebtSnapshot SnapshotDebt(TestDatabaseFixture fx, string customerId, string saleId)
    {
        var account = fx.Sales.GetCustomerAccount(customerId);
        var sale = account.Sales.Single(item => item.Id == saleId);
        return new DebtSnapshot(
            fx.Customers.GetById(customerId)!.BalanceMinor,
            sale.PaidAmountMinor,
            sale.PaymentStatus,
            sale.CollectibleRemainingMinor,
            Count(fx, "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;", saleId),
            Count(fx, "SELECT COALESCE(SUM(AmountMinor), 0) FROM SalePaymentAllocations WHERE SaleId = @Id;", saleId));
    }

    private static void AssertDebtUnchanged(TestDatabaseFixture fx, string customerId, string saleId, DebtSnapshot before)
    {
        var after = SnapshotDebt(fx, customerId, saleId);
        Assert.Equal(before.BalanceMinor, after.BalanceMinor);
        Assert.Equal(before.PaidAmountMinor, after.PaidAmountMinor);
        Assert.Equal(before.PaymentStatus, after.PaymentStatus);
        Assert.Equal(before.CollectibleRemainingMinor, after.CollectibleRemainingMinor);
        Assert.Equal(before.AllocationCount, after.AllocationCount);
        Assert.Equal(before.AllocationTotalMinor, after.AllocationTotalMinor);
    }

    private static long ScalarSale(TestDatabaseFixture fx, string saleId, string column) =>
        Count(fx, $"SELECT {column} FROM Sales WHERE Id = @Id;", saleId);

    private static string TextSale(TestDatabaseFixture fx, string saleId, string column)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {column} FROM Sales WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    private static long JournalCount(TestDatabaseFixture fx, string returnId) =>
        Count(fx, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'QuickSaleReturn' AND SourceId = @Id;", returnId);

    private readonly record struct DebtSnapshot(
        long BalanceMinor,
        long PaidAmountMinor,
        string PaymentStatus,
        long CollectibleRemainingMinor,
        long AllocationCount,
        long AllocationTotalMinor);

    private static long Count(TestDatabaseFixture fx, string sql, string? id = null)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
