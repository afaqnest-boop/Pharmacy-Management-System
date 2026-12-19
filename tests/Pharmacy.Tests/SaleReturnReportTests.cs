using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Tests;

public sealed class SaleReturnReportTests
{
    [Fact]
    public void SameDayReturn_AdjustsRevenueCogsAndProfit_AndShowsWriteOffLossOnce()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Stock(fx, admin, "دواء الربح", 3_000);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون التقرير" });
        var sale = Sell(fx, admin, med, customer.Id, 2, 10_000, paid: 0);

        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع",
            Lines =
            [
                new SaleReturnQuantityRequest
                {
                    SaleItemId = sale.Items[0].Id,
                    ResellableQuantity = 1,
                    WriteOffQuantity = 1,
                    WriteOffReason = SaleReturnWriteOffReasons.Damaged
                }
            ]
        });

        var report = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(1, report.SalesInvoiceCount);
        Assert.Equal(1, report.ReturnCount);
        Assert.Equal(20_000, report.MerchandiseCreditMinor);
        Assert.Equal(0, report.TotalSalesMinor);
        Assert.Equal(3_000, report.CogsReversedMinor);
        Assert.Equal(3_000, report.CostOfGoodsSoldMinor);
        Assert.Equal(-3_000, report.GrossProfitMinor);
        Assert.Equal(3_000, report.UnsellableLossMinor);
        Assert.Equal(20_000, report.DebtCancelledMinor);
        Assert.Equal(0, report.RefundMinor);
        Assert.Empty(report.RefundsByMethod);

        var day = Assert.Single(report.DailyBreakdown);
        Assert.Equal(1, day.SalesCount);
        Assert.Equal(1, day.ReturnCount);
        Assert.Equal(0, day.SalesMinor);
        Assert.Equal(-3_000, day.ProfitMinor);
        Assert.Equal(3_000, day.UnsellableLossMinor);
        Assert.Equal(20_000, day.DebtCancelledMinor);
        Assert.Equal(0, day.RefundMinor);

        var invoice = Assert.Single(fx.Reports.GetSalesReport(DateTime.Today, DateTime.Today).Rows);
        Assert.Equal(20_000, invoice.NetTotalMinor);
        Assert.Equal(0, invoice.PaidAmountMinor);
        Assert.Equal(20_000, invoice.RemainingMinor);
        var stored = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(SaleStatuses.Completed, stored.Status);
        Assert.Equal(SalePaymentStatuses.Unpaid, stored.PaymentStatus);
        Assert.Equal(20_000, stored.NetTotalMinor);
        Assert.Equal(0, stored.PaidAmountMinor);
    }

    [Fact]
    public void NextDayReturn_ChangesOnlyTheReturnDay()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Stock(fx, admin, "دواء الغد", 1_000);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون الغد" });
        var yesterday = DateTime.Today.AddDays(-1);
        var sale = Sell(fx, admin, med, customer.Id, 1, 5_000, paid: 0, when: yesterday.AddHours(12));
        fx.Sales.PostSaleReturn(ReturnOf(admin, sale, resellable: 1));

        var originalDay = fx.Reports.GetFinancialSummary(yesterday, yesterday);
        Assert.Equal(5_000, originalDay.TotalSalesMinor);
        Assert.Equal(4_000, originalDay.GrossProfitMinor);
        Assert.Equal(0, originalDay.ReturnCount);
        Assert.Equal(1, originalDay.SalesInvoiceCount);
        Assert.Equal(5_000, Assert.Single(fx.Reports.GetSalesReport(yesterday, yesterday).Rows).NetTotalMinor);

        var returnDay = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(0, returnDay.SalesInvoiceCount);
        Assert.Equal(1, returnDay.ReturnCount);
        Assert.Equal(-5_000, returnDay.TotalSalesMinor);
        Assert.Equal(-1_000, returnDay.CostOfGoodsSoldMinor);
        Assert.Equal(-4_000, returnDay.GrossProfitMinor);
        Assert.Equal(0, returnDay.UnsellableLossMinor);
        Assert.Empty(fx.Reports.GetSalesReport(DateTime.Today, DateTime.Today).Rows);

        var dashToday = fx.Reports.GetDashboardSummary(DateTime.Today);
        var dashYesterday = fx.Reports.GetDashboardSummary(yesterday);
        Assert.Equal(0, dashToday.TodaySalesCount);
        Assert.Equal(1, dashToday.TodayReturnCount);
        Assert.Equal(-5_000, dashToday.TodaySalesMinor);
        Assert.Equal(1, dashYesterday.TodaySalesCount);
        Assert.Equal(0, dashYesterday.TodayReturnCount);
        Assert.Equal(5_000, dashYesterday.TodaySalesMinor);
        Assert.Equal(4_000, dashYesterday.TodayProfitMinor);
    }

    [Fact]
    public void Refund_IsCashOutflowByMethod_AndDebtCancellationIsNot()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Stock(fx, admin, "دواء النقد", 1_000);
        var walkIn = Sell(fx, admin, med, customerId: null, 1, 5_000, paid: 5_000, method: PaymentMethods.Card);
        fx.Sales.PostSaleReturn(ReturnOf(admin, walkIn, resellable: 1, method: PaymentMethods.Cash));

        var report = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(0, report.DebtCancelledMinor);
        Assert.Equal(5_000, report.RefundMinor);
        var cash = Assert.Single(report.RefundsByMethod);
        Assert.Equal(PaymentMethods.Cash, cash.Method);
        Assert.Equal(5_000, cash.AmountMinor);
        Assert.Equal(5_000, fx.Reports.GetSalesReport(DateTime.Today, DateTime.Today).TotalCollectedMinor);
        Assert.Equal(0, report.TotalPurchasesMinor);

        var customer = fx.SaveCustomer(new Customer { Name = "زبون الدين" });
        var credit = Sell(fx, admin, med, customer.Id, 1, 4_000, paid: 0);
        fx.Sales.PostSaleReturn(ReturnOf(admin, credit, resellable: 1));
        var both = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        Assert.Equal(4_000, both.DebtCancelledMinor);
        Assert.Equal(5_000, both.RefundMinor);
        Assert.Equal(5_000, fx.Reports.GetSalesReport(DateTime.Today, DateTime.Today).TotalCollectedMinor);
    }

    [Fact]
    public void Refund_IsAttributedToTheUserWhoPostedIt()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var cashier = fx.Users.Create("cashier-report", "1234", "كاشير المبيعات", UserRoles.Cashier, actingUserId: admin.Id);
        var med = Stock(fx, admin, "دواء الموظف", 1_000);
        var sale = Sell(fx, cashier, med, customerId: null, 1, 8_000, paid: 8_000);
        fx.Sales.PostSaleReturn(ReturnOf(admin, sale, resellable: 1, method: PaymentMethods.Card));

        var rows = fx.Reports.GetEmployeeSalesReport(DateTime.Today, DateTime.Today).Rows;
        var seller = Assert.Single(rows, row => row.CashierUserId == cashier.Id);
        Assert.Equal(8_000, seller.NetSalesMinor);
        Assert.Equal(8_000, seller.CollectedMinor);
        Assert.Equal(0, seller.RefundMinor);
        Assert.Equal(0, seller.ReturnCount);

        var poster = Assert.Single(rows, row => row.CashierUserId == admin.Id);
        Assert.Equal(-8_000, poster.NetSalesMinor);
        Assert.Equal(0, poster.CollectedMinor);
        Assert.Equal(8_000, poster.RefundMinor);
        Assert.Equal(0, poster.DebtCancelledMinor);
        Assert.Equal(1, poster.ReturnCount);
        Assert.Equal(PaymentMethods.Card, Assert.Single(fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today).RefundsByMethod).Method);
    }

    [Fact]
    public void TopMedicines_UseReturnDateQuantityAndStoredValue()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Stock(fx, admin, "دواء الترتيب", 1_000);
        var yesterday = DateTime.Today.AddDays(-1);
        var sale = Sell(fx, admin, med, customerId: null, 4, 5_000, paid: 20_000, when: yesterday.AddHours(10));
        fx.Sales.PostSaleReturn(ReturnOf(admin, sale, resellable: 1, method: PaymentMethods.Cash));

        var original = fx.Reports.GetFinancialSummary(yesterday, yesterday);
        Assert.Equal(4, Assert.Single(original.TopMedicines).TotalQuantitySold);
        Assert.Equal(20_000, original.TopMedicines[0].TotalRevenueMinor);

        var returned = fx.Reports.GetFinancialSummary(yesterday, DateTime.Today);
        var medicine = Assert.Single(returned.TopMedicines);
        Assert.Equal(3, medicine.TotalQuantitySold);
        Assert.Equal(15_000, medicine.TotalRevenueMinor);
        Assert.Equal(12_000, medicine.TotalProfitMinor);

        var todayOnly = fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today);
        var returnedOnly = Assert.Single(todayOnly.TopMedicines);
        Assert.Equal(-1, returnedOnly.TotalQuantitySold);
        Assert.Equal(-5_000, returnedOnly.TotalRevenueMinor);
    }

    [Fact]
    public void DiscountAndPurchaseReports_IgnoreReturns()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Stock(fx, admin, "دواء الخصم", 1_000);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون الخصم" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            DiscountMinor = 1_000,
            DiscountReason = "خصم",
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 5_000 }]
        });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الخصم" });
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "P1",
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = 500
                }
            ]
        });
        fx.Sales.PostSaleReturn(ReturnOf(admin, sale, resellable: 1));

        var sales = fx.Reports.GetSalesReport(DateTime.Today, DateTime.Today);
        Assert.Equal(1_000, sales.TotalDiscountsMinor);
        Assert.Equal(9_000, Assert.Single(sales.Rows).NetTotalMinor);
        var purchases = fx.Reports.GetPurchasesReport(DateTime.Today, DateTime.Today);
        Assert.Equal(1, purchases.InvoiceCount);
        Assert.Equal(500, purchases.TotalPurchasesMinor);
        Assert.Equal(500, fx.Reports.GetFinancialSummary(DateTime.Today, DateTime.Today).TotalPurchasesMinor);
    }

    private static Medicine Stock(TestDatabaseFixture fx, User admin, string name, long cost)
    {
        var medicine = fx.SaveMedicine(new Medicine { ArabicName = name, SalePriceMinor = 5_000, IsActive = true });
        fx.AdjustBatch(medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, cost, StockMovementTypes.PurchaseIn);
        _ = admin;
        return medicine;
    }

    private static Sale Sell(
        TestDatabaseFixture fx,
        User cashier,
        Medicine medicine,
        string? customerId,
        int quantity,
        long price,
        long paid,
        string? method = null,
        DateTime? when = null) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = cashier.Id,
            CustomerId = customerId,
            PaidAmountMinor = paid,
            PaymentMethod = method ?? PaymentMethods.Cash,
            SaleDateUtcOverride = when?.ToUniversalTime(),
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = quantity, UnitPriceMinor = price }]
        });

    private static SaleReturnRequest ReturnOf(User admin, Sale sale, int resellable, string? method = null) =>
        new()
        {
            SaleId = sale.Id,
            ActingUserId = admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع",
            RefundMethod = method,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = resellable }]
        };
}
