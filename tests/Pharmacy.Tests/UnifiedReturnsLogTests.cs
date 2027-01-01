using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class UnifiedReturnsLogTests
{
    [Fact]
    public void Log_MergesInvoiceQuickAndPurchaseReturns_OncePerDocument()
    {
        using var fx = new TestDatabaseFixture();
        var posted = SeedThreeKinds(fx);

        var checkout = new SalesCheckoutService(fx.Sales);
        var quick = checkout.GetQuickSaleReturn(posted.Quick.Id);
        Assert.NotNull(quick);
        Assert.Equal(posted.Quick.ReturnNumber, quick!.ReturnNumber);
        Assert.Equal(2, quick.Allocations.Count);
        Assert.NotEmpty(quick.Items);

        var invoice = fx.Sales.GetSaleReturn(posted.Invoice.Id);
        Assert.NotNull(invoice);
        Assert.Equal(posted.Invoice.ReturnNumber, invoice!.ReturnNumber);

        var purchaseReturn = fx.Purchases.GetPurchaseReturn(posted.Purchase.Id);
        Assert.NotNull(purchaseReturn);
        Assert.Equal(posted.Purchase.ReturnNumber, purchaseReturn!.ReturnNumber);

        var log = fx.ReturnsLog.GetLog(Period());
        Assert.Equal(3, log.ReturnCount);
        Assert.Equal(
            new[] { posted.Invoice.ReturnNumber, posted.Quick.ReturnNumber, posted.Purchase.ReturnNumber }
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray(),
            log.Rows.Select(r => r.ReturnNumber).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Contains(log.Rows, r => r.Kind == ReturnsLogKinds.SaleReturn && r.PartyName == "عميل الفاتورة");
        Assert.Contains(log.Rows, r => r.Kind == ReturnsLogKinds.QuickSaleReturn);
        Assert.Contains(log.Rows, r => r.Kind == ReturnsLogKinds.PurchaseReturn && r.PartyName == "مورد السجل");
        Assert.All(log.Rows, r => Assert.False(string.IsNullOrWhiteSpace(r.EmployeeName)));

        var quickRow = Assert.Single(log.Rows, r => r.Kind == ReturnsLogKinds.QuickSaleReturn);
        Assert.Equal(posted.Quick.RefundMinor, quickRow.RefundMinor);
        Assert.Equal(posted.Quick.MerchandiseValueMinor, quickRow.MerchandiseValueMinor);
        Assert.Equal(log.RefundMinor, log.AccountTotals.Sum(t => t.RefundMinor));
        Assert.Equal(3, log.AccountTotals.Sum(t => t.ReturnCount));
        Assert.Equal(
            posted.Invoice.RefundMinor + posted.Quick.RefundMinor + posted.Purchase.RefundMinor,
            log.RefundMinor);
    }

    [Fact]
    public void Log_FiltersByKindPeriodAccountAndSearch()
    {
        using var fx = new TestDatabaseFixture();
        var posted = SeedThreeKinds(fx);
        Backdate(fx, "SaleReturns", posted.Invoice.Id, DateTime.Today.AddDays(-3));

        var today = fx.ReturnsLog.GetLog(new ReturnsLogQuery
        {
            LocalFrom = DateTime.Today,
            LocalTo = DateTime.Today
        });
        Assert.DoesNotContain(today.Rows, r => r.ReturnNumber == posted.Invoice.ReturnNumber);
        Assert.Equal(2, today.ReturnCount);

        var invoices = fx.ReturnsLog.GetLog(Period(kind: ReturnsLogKinds.SaleReturn, from: DateTime.Today.AddDays(-3)));
        Assert.Equal(posted.Invoice.ReturnNumber, Assert.Single(invoices.Rows).ReturnNumber);

        var search = fx.ReturnsLog.GetLog(Period(search: "مورد السجل", from: DateTime.Today.AddDays(-3)));
        Assert.Equal(posted.Purchase.ReturnNumber, Assert.Single(search.Rows).ReturnNumber);

        var byNumber = fx.ReturnsLog.GetLog(Period(search: posted.Quick.ReturnNumber, from: DateTime.Today.AddDays(-3)));
        Assert.Equal(posted.Quick.ReturnNumber, Assert.Single(byNumber.Rows).ReturnNumber);

        Assert.False(string.IsNullOrWhiteSpace(posted.Quick.FinancialAccountId));
        var byAccount = fx.ReturnsLog.GetLog(Period(
            account: posted.Quick.FinancialAccountId,
            from: DateTime.Today.AddDays(-3)));
        Assert.Contains(byAccount.Rows, r => r.Id == posted.Quick.Id);
        Assert.All(byAccount.Rows, r => Assert.Equal(posted.Quick.FinancialAccountId, r.FinancialAccountId));

        var unspecified = fx.ReturnsLog.GetLog(Period(
            account: ReturnsLogKinds.UnspecifiedAccount,
            from: DateTime.Today.AddDays(-3)));
        Assert.All(unspecified.Rows, r => Assert.Null(r.FinancialAccountId));
        Assert.Contains(unspecified.Rows, r => r.Id == posted.Invoice.Id || r.Id == posted.Purchase.Id);
    }

    [Fact]
    public void Reports_ListQuickAndSupplierReturns_Apart_ByMedicine()
    {
        using var fx = new TestDatabaseFixture();
        var posted = SeedThreeKinds(fx);
        var today = DateTime.Today;

        var quick = fx.Reports.GetQuickReturnsReport(today, today);
        Assert.All(quick.Rows, r => Assert.Equal(("دواء المرتجع السريع", posted.Quick.ReturnNumber), (r.MedicineName, r.ReturnNumber)));
        Assert.Equal((1, 2, 1_000L, 1_000L, 0L, 0),
            (quick.ReturnCount, quick.Units, quick.ValueMinor, quick.PaidBackMinor, quick.DebtCancelledMinor, quick.UnsellableUnits));

        // One document with a sellable and a spoiled line: its refund is counted once.
        var medicine = Stock(fx, "دواء تالف", "BC-BAD", 5, 70, 500);
        fx.Sales.CompleteSale(PaidSale(fx, medicine.Id, 3, 500));
        fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id, ClientRequestId = "mixed", Reason = "تالف", RefundMethod = PaymentMethods.Cash,
            Lines =
            [
                new QuickSaleReturnMedicineRequest
                {
                    MedicineId = medicine.Id, ResellableQuantity = 1, WriteOffQuantity = 2, WriteOffReason = SaleReturnWriteOffReasons.Damaged
                }
            ]
        });
        quick = fx.Reports.GetQuickReturnsReport(today, today);
        Assert.Equal((2, 5, 2_500L, 2_500L, 2, 140L),
            (quick.ReturnCount, quick.Units, quick.ValueMinor, quick.PaidBackMinor, quick.UnsellableUnits, quick.UnsellableCostMinor));

        var supplier = fx.Reports.GetSupplierReturnsReport(today, today);
        var line = Assert.Single(supplier.Rows);
        Assert.Equal((posted.Purchase.ReturnNumber, "مورد السجل", "دواء مرتجع المشتريات", "PB1", 2, 200L, false),
            (line.ReturnNumber, line.PartyName, line.MedicineName, line.BatchNumber, line.Quantity, line.ValueMinor, line.IsInvoiceCancellation));
        Assert.Equal((200L, 0L, 0L), (supplier.DebtCancelledMinor, supplier.PaidBackMinor, supplier.SupplierCreditMinor));

        // A cancelled purchase invoice is listed, and marked.
        var wrong = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = fx.SaveSupplier(new Supplier { Name = "مورد آخر" }).Id, RecordedByUserId = fx.Admin.Id, PaidAmountMinor = 500,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicine.Id, BatchNumber = "WRONG", ExpiryDate = today.AddMonths(6).ToString("yyyy-MM-dd"), Quantity = 5, UnitCostMinor = 100
                }
            ]
        });
        fx.Purchases.CancelPurchase(wrong.Id, "فاتورة خاطئة", fx.Admin.Id);
        supplier = fx.Reports.GetSupplierReturnsReport(today, today);
        Assert.Equal((2, 1, 7, 700L, 500L),
            (supplier.ReturnCount, supplier.CancellationCount, supplier.Units, supplier.ValueMinor, supplier.PaidBackMinor));
        Assert.Equal("WRONG", Assert.Single(supplier.Rows, r => r.IsInvoiceCancellation).BatchNumber);

        Backdate(fx, "PurchaseReturns", posted.Purchase.Id, today.AddDays(-3));
        Assert.Equal(1, fx.Reports.GetSupplierReturnsReport(today, today).ReturnCount);
        Assert.Equal(2, fx.Reports.GetSupplierReturnsReport(today.AddDays(-3), today).ReturnCount);
    }

    private static ReturnsLogQuery Period(
        string? kind = null,
        string? account = null,
        string? search = null,
        DateTime? from = null) =>
        new()
        {
            LocalFrom = from ?? DateTime.Today,
            LocalTo = DateTime.Today,
            Kind = kind,
            FinancialAccountId = account,
            Search = search
        };

    private static PostedReturns SeedThreeKinds(TestDatabaseFixture fx)
    {
        var saleMed = Stock(fx, "دواء مرتجع الفاتورة", "BC-INV", 8, 200, 1_000);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل الفاتورة" });
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = saleMed.Id, Quantity = 1, UnitPriceMinor = 1_000 }]
        });
        var invoice = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = unpaid.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع فاتورة للسجل",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = unpaid.Items[0].Id, ResellableQuantity = 1 }]
        });

        var quickMed = Stock(fx, "دواء المرتجع السريع", "BC-QCK", 8, 150, 500);
        fx.Sales.CompleteSale(PaidSale(fx, quickMed.Id, 1, 400));
        fx.Sales.CompleteSale(PaidSale(fx, quickMed.Id, 1, 600));
        var quick = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع سريع للسجل",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = quickMed.Id, ResellableQuantity = 2 }]
        });

        var purchaseMed = Stock(fx, "دواء مرتجع المشتريات", "BC-PUR", 0, 100, 300);
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد السجل" });
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 0,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = purchaseMed.Id,
                    BatchNumber = "PB1",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 4,
                    UnitCostMinor = 100
                }
            ]
        });
        var purchaseReturn = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع مشتريات للسجل",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = purchase.Items[0].Id, Quantity = 2 }]
        });

        return new PostedReturns(invoice, quick, purchaseReturn);
    }

    private static SaleCheckoutRequest PaidSale(TestDatabaseFixture fx, string medicineId, int qty, long price) => new()
    {
        CashierUserId = fx.Admin.Id,
        PaidAmountMinor = qty * price,
        Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = qty, UnitPriceMinor = price }]
    };

    private static Medicine Stock(
        TestDatabaseFixture fx,
        string name,
        string barcode,
        int qty,
        long cost,
        long price)
    {
        var medicine = fx.SaveMedicine(new Medicine
        {
            ArabicName = name,
            Barcode = barcode,
            SalePriceMinor = price,
            IsActive = true
        });
        if (qty > 0)
        {
            fx.AdjustBatch(
                medicine.Id,
                "LOT",
                DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                qty,
                cost,
                StockMovementTypes.PurchaseIn);
        }

        return medicine;
    }

    private static void Backdate(TestDatabaseFixture fx, string table, string id, DateTime localDay)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"UPDATE {table} SET ReturnDateUtc = @When WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@When", UtcClock.ToIso(localDay.Date.AddHours(12).ToUniversalTime()));
        cmd.Parameters.AddWithValue("@Id", id);
        cmd.ExecuteNonQuery();
    }

    private sealed record PostedReturns(SaleReturnRecord Invoice, QuickSaleReturnRecord Quick, PurchaseReturnRecord Purchase);
}
