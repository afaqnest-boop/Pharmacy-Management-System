using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class PartyStatementAndAgingTests
{
    [Fact]
    public void CustomerStatement_UsesOpeningRunningBalance_AndIncludesDebtCancelAndRefund()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل الكشف", OpeningDebtMinor = 4_000 });
        BackdateOpeningDebt(fx, customer.Id, DateTime.Today.AddDays(-10));

        var oldSale = Sell(fx, med, customer.Id, 2_000, paid: 0, DateTime.Today.AddDays(-8));
        var periodSale = Sell(fx, med, customer.Id, 3_000, paid: 1_000, DateTime.Today.AddDays(-2));
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = periodSale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع جزئي",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = periodSale.Items[0].Id, ResellableQuantity = 1 }]
        });
        new CustomerAccountService(fx.Customers, fx.Sales)
            .CollectOutstandingDebt(customer.Id, 1_500, PaymentMethods.Cash, fx.Admin.Id, notes: "تحصيل كشف", clientRequestId: "stmt-collect");

        var from = DateTime.Today.AddDays(-3);
        var to = DateTime.Today;
        var statement = fx.PartyStatements.GetCustomerStatement(customer.Id, from, to);

        Assert.Equal(6_000, statement.OpeningBalanceMinor);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Opening && l.RunningBalanceMinor == 6_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Invoice && l.Reference == periodSale.InvoiceNumber && l.DebitMinor == 3_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Payment && l.CreditMinor == 1_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.DebtCancel && l.CreditMinor == 2_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Refund && l.RefundMinor == 1_000 && l.DebitMinor == 0 && l.CreditMinor == 0);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Payment && l.CreditMinor == 1_500);
        Assert.DoesNotContain(statement.Lines, l => l.Reference == oldSale.InvoiceNumber);
        Assert.Equal(statement.OpeningBalanceMinor + statement.PeriodDebitMinor - statement.PeriodCreditMinor, statement.ClosingBalanceMinor);
        Assert.Equal(fx.Customers.GetById(customer.Id)!.BalanceMinor, statement.ClosingBalanceMinor);
        Assert.Equal(statement.Lines[^1].RunningBalanceMinor, statement.ClosingBalanceMinor);
    }

    [Fact]
    public void SupplierStatement_IncludesOpeningPurchasesPaymentsReturnsAndRunningBalance()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الكشف", OpeningBalanceMinor = 5_000 });
        BackdateSupplierOpening(fx, supplier.Id, DateTime.Today.AddDays(-12));
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء مورد الكشف", SalePriceMinor = 2_000, DefaultPurchasePriceMinor = 1_000, IsActive = true });

        var oldPurchase = Receive(fx, supplier, med, qty: 4, cost: 1_000, paid: 0, DateTime.Today.AddDays(-9));
        var periodPurchase = Receive(fx, supplier, med, qty: 5, cost: 1_000, paid: 2_000, DateTime.Today.AddDays(-1));
        new SupplierAccountService(fx.Suppliers, fx.Purchases).CollectPaymentForOpeningBalance(
            supplier.Id,
            fx.Suppliers.GetOpeningBalance(supplier.Id)!.Id,
            1_000,
            PaymentMethods.Cash,
            fx.Admin.Id,
            notes: "سداد افتتاحي",
            clientRequestId: "sup-open-pay");

        var item = Assert.Single(fx.Purchases.GetById(periodPurchase.Id)!.Items);
        fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = periodPurchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع مورد",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = item.Id, Quantity = 1 }]
        });

        var statement = fx.PartyStatements.GetSupplierStatement(supplier.Id, DateTime.Today.AddDays(-3), DateTime.Today);
        Assert.Equal(9_000, statement.OpeningBalanceMinor);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Invoice && l.Reference == periodPurchase.InvoiceNumber && l.DebitMinor == 5_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Payment && l.CreditMinor == 2_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.Payment && l.CreditMinor == 1_000);
        Assert.Contains(statement.Lines, l => l.Kind == PartyStatementKinds.DebtCancel && l.CreditMinor == 1_000);
        Assert.DoesNotContain(statement.Lines, l => l.Reference == oldPurchase.InvoiceNumber);
        Assert.Equal(fx.Suppliers.GetById(supplier.Id)!.BalanceMinor, statement.ClosingBalanceMinor);
        Assert.Equal(statement.OpeningBalanceMinor + statement.PeriodDebitMinor - statement.PeriodCreditMinor, statement.ClosingBalanceMinor);
    }

    [Fact]
    public void Aging_UsesCollectibleRemainingAfterDebtCancel_AndOpeningDebtBuckets()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx);
        var recent = fx.SaveCustomer(new Customer { Name = "دين حديث" });
        var old = fx.SaveCustomer(new Customer { Name = "دين قديم", OpeningDebtMinor = 2_500 });
        BackdateOpeningDebt(fx, old.Id, DateTime.Today.AddDays(-40));

        var sale = Sell(fx, med, recent.Id, 1_500, paid: 0, DateTime.Today.AddDays(-5), quantity: 2);
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "إلغاء جزء من الدين",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });

        var aging = fx.PartyStatements.GetCustomerAging(DateTime.Today);
        var recentRow = Assert.Single(aging.Rows, r => r.CustomerId == recent.Id);
        Assert.Equal(1_500, recentRow.CurrentMinor);
        Assert.Equal(0, recentRow.Days31To60Minor);
        Assert.Equal(1_500, recentRow.TotalMinor);

        var oldRow = Assert.Single(aging.Rows, r => r.CustomerId == old.Id);
        Assert.Equal(0, oldRow.CurrentMinor);
        Assert.Equal(2_500, oldRow.Days31To60Minor);
        Assert.Equal(2_500, aging.Rows.Where(r => r.CustomerId == old.Id).Sum(r => r.TotalMinor));
        Assert.Equal(aging.Rows.Sum(r => r.TotalMinor), aging.TotalMinor);
    }

    [Fact]
    public void Aging_ShowsTheLastCollection_NotMoneyTakenWhileSelling()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx);
        var silent = fx.SaveCustomer(new Customer { Name = "لم يسدد" });
        var payer = fx.SaveCustomer(new Customer { Name = "سدد" });
        Sell(fx, med, silent.Id, 2_000, paid: 500, DateTime.Today.AddDays(-10), clientRequestId: "sale-silent");
        Sell(fx, med, payer.Id, 2_000, paid: 0, DateTime.Today.AddDays(-10));
        new CustomerAccountService(fx.Customers, fx.Sales).CollectOutstandingDebt(
            payer.Id, 300, PaymentMethods.Cash, fx.Admin.Id, notes: null, clientRequestId: "pay-now");

        var aging = fx.PartyStatements.GetCustomerAging(DateTime.Today);
        Assert.Null(Assert.Single(aging.Rows, r => r.CustomerId == silent.Id).LastPaymentAtUtc);
        Assert.NotNull(Assert.Single(aging.Rows, r => r.CustomerId == payer.Id).LastPaymentAtUtc);
        // A report for an earlier day does not know the later payment.
        var earlier = fx.PartyStatements.GetCustomerAging(DateTime.Today.AddDays(-1));
        Assert.Null(Assert.Single(earlier.Rows, r => r.CustomerId == payer.Id).LastPaymentAtUtc);
    }

    [Fact]
    public void CollectionLog_ListsLaterCollectionsOnce_AndIgnoresCheckoutAndDuplicateRetry()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل التحصيل" });
        Sell(fx, med, customer.Id, 2_000, paid: 500, DateTime.Today, clientRequestId: "pos-sale-1");
        Sell(fx, med, customer.Id, 3_000, paid: 0, DateTime.Today);

        var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
        var first = accounts.CollectOutstandingDebt(customer.Id, 1_200, PaymentMethods.Cash, fx.Admin.Id, notes: "تحصيل جزئي", clientRequestId: "collect-once");
        var retry = accounts.CollectOutstandingDebt(customer.Id, 1_200, PaymentMethods.Cash, fx.Admin.Id, notes: "تحصيل جزئي", clientRequestId: "collect-once");
        Assert.Equal(first.Id, retry.Id);

        var log = fx.PartyStatements.GetCustomerCollectionLog(DateTime.Today, DateTime.Today, customer.Id);
        var row = Assert.Single(log.Rows);
        Assert.Equal(first.Id, row.PaymentId);
        Assert.Equal(1_200, row.AmountMinor);
        Assert.Equal(fx.Admin.FullName, row.EmployeeName);
        Assert.Contains(Money.DefaultSymbol, row.AllocationText);
        Assert.Equal("تحصيل جزئي", row.Notes);
        Assert.Equal(1, log.PaymentCount);
        Assert.Equal(1_200, log.TotalMinor);
        Assert.DoesNotContain(log.Rows, r => r.AmountMinor == 500);
    }

    private static Medicine Stock(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء الكشف", SalePriceMinor = 3_000, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 40, 400, StockMovementTypes.PurchaseIn);
        return med;
    }

    private static Sale Sell(
        TestDatabaseFixture fx,
        Medicine med,
        string customerId,
        long price,
        long paid,
        DateTime localDay,
        string? clientRequestId = null,
        int quantity = 1) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customerId,
            PaidAmountMinor = paid,
            ClientRequestId = clientRequestId,
            SaleDateUtcOverride = DateTime.SpecifyKind(localDay.Date.AddHours(10), DateTimeKind.Local).ToUniversalTime(),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = quantity, UnitPriceMinor = price }]
        });

    private static Purchase Receive(
        TestDatabaseFixture fx,
        Supplier supplier,
        Medicine medicine,
        int qty,
        long cost,
        long paid,
        DateTime localDay) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = paid,
            PurchaseDateUtcOverride = DateTime.SpecifyKind(localDay.Date.AddHours(9), DateTimeKind.Local).ToUniversalTime(),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicine.Id,
                    BatchNumber = "SUP-" + Guid.NewGuid().ToString("N")[..6],
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = qty,
                    UnitCostMinor = cost
                }
            ]
        });

    private static void BackdateOpeningDebt(TestDatabaseFixture fx, string customerId, DateTime localDay)
    {
        var iso = Pharmacy.Core.Common.UtcClock.ToIso(DateTime.SpecifyKind(localDay.Date.AddHours(8), DateTimeKind.Local).ToUniversalTime());
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE CustomerOpeningDebts SET CreatedAtUtc = @At, UpdatedAtUtc = @At WHERE CustomerId = @Id;";
        cmd.Parameters.AddWithValue("@At", iso);
        cmd.Parameters.AddWithValue("@Id", customerId);
        cmd.ExecuteNonQuery();
    }

    private static void BackdateSupplierOpening(TestDatabaseFixture fx, string supplierId, DateTime localDay)
    {
        var iso = Pharmacy.Core.Common.UtcClock.ToIso(DateTime.SpecifyKind(localDay.Date.AddHours(8), DateTimeKind.Local).ToUniversalTime());
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE SupplierOpeningBalances SET CreatedAtUtc = @At, UpdatedAtUtc = @At WHERE SupplierId = @Id;";
        cmd.Parameters.AddWithValue("@At", iso);
        cmd.Parameters.AddWithValue("@Id", supplierId);
        cmd.ExecuteNonQuery();
    }
}
