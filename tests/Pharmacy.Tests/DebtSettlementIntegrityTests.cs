using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class DebtSettlementIntegrityTests
{
    [Fact]
    public void StatusFromSettlement_CountsDebtDeductionsAsSettled()
    {
        Assert.Equal(SalePaymentStatuses.Unpaid, SalePaymentRules.StatusFromSettlement(1000, 0, 0));
        Assert.Equal(SalePaymentStatuses.Unpaid, SalePaymentRules.StatusFromSettlement(1000, 0, 400));
        Assert.Equal(SalePaymentStatuses.Partial, SalePaymentRules.StatusFromSettlement(1000, 200, 400));
        Assert.Equal(SalePaymentStatuses.Paid, SalePaymentRules.StatusFromSettlement(1000, 600, 400));
        Assert.Equal(SalePaymentStatuses.Paid, SalePaymentRules.StatusFromSettlement(1000, 0, 1000));
        Assert.Equal(SalePaymentStatuses.Paid, SalePaymentRules.StatusFromSettlement(1000, 1000, 0));
    }

    [Fact]
    public void Void_IsRejected_WhenAQuickReturnDeductedPartOfTheInvoiceDebt_AndNothingMoves()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, unpaid, creditMed) = DebtWithPartialDeduction(fx, invoice: 1000, deduction: 400);
        var stockBefore = fx.Medicines.GetById(creditMed.Id)!.TotalQuantity;
        var journalsBefore = Count(fx, "SELECT COUNT(*) FROM JournalEntries;");

        Assert.Equal(600, Balance(fx, customer.Id));
        Assert.True(fx.Sales.HasPostedReturn(unpaid.Id));

        var ex = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(unpaid.Id, "خطأ", fx.Admin.Id));
        Assert.Equal(SaleVoidRules.HasDebtDeductionMessage, ex.Message);

        var fresh = fx.Sales.GetById(unpaid.Id)!;
        Assert.Equal(SaleStatuses.Completed, fresh.Status);
        Assert.Equal(600, Balance(fx, customer.Id));
        Assert.Equal(stockBefore, fx.Medicines.GetById(creditMed.Id)!.TotalQuantity);
        Assert.Equal(journalsBefore, Count(fx, "SELECT COUNT(*) FROM JournalEntries;"));
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void Void_OfAnUntouchedUnpaidInvoice_RemovesExactlyItsOwnDebt()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء آجل", "BC-VOID1", price: 500);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون إلغاء" });
        var keep = Unpaid(fx, customer, med, 2, 500);
        var cancel = Unpaid(fx, customer, med, 1, 500);
        Assert.Equal(1500, Balance(fx, customer.Id));

        fx.Sales.VoidSale(cancel.Id, "خطأ إدخال", fx.Admin.Id);

        Assert.Equal(1000, Balance(fx, customer.Id));
        Assert.Equal(SaleStatuses.Voided, fx.Sales.GetById(cancel.Id)!.Status);
        Assert.Equal(1000, fx.Sales.GetCustomerAccount(customer.Id).OutstandingSales.Single().CollectibleRemainingMinor);
        Assert.Equal(keep.Id, fx.Sales.GetCustomerAccount(customer.Id).OutstandingSales.Single().Id);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void PartialDeductionThenPayment_ClearsTheInvoice_AndMarksItPaid()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, unpaid, _) = DebtWithPartialDeduction(fx, invoice: 1000, deduction: 400);
        Assert.Equal(SalePaymentStatuses.Unpaid, StoredStatus(fx, unpaid.Id));
        Assert.Equal(600, fx.Sales.GetById(unpaid.Id)!.CollectibleRemainingMinor);

        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 600,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = unpaid.Id, AmountMinor = 600 }]
        });

        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, unpaid.Id));
        var sale = fx.Sales.GetById(unpaid.Id)!;
        Assert.Equal(SalePaymentStatuses.Paid, sale.PaymentStatus);
        Assert.Equal(600, sale.PaidAmountMinor);
        Assert.Equal(0, sale.CollectibleRemainingMinor);
        Assert.Equal(0, Balance(fx, customer.Id));
        var account = fx.Sales.GetCustomerAccount(customer.Id);
        Assert.Empty(account.OutstandingSales);
        Assert.DoesNotContain(fx.Sales.GetSalesForCustomer(customer.Id, outstandingOnly: true), s => s.Id == unpaid.Id);
        Assert.Throws<InvalidOperationException>(() => fx.Sales.CollectOutstandingDebt(customer.Id, 1, PaymentMethods.Cash, fx.Admin.Id));
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void PartialDeductionThenLumpSumCollection_AlsoMarksThePaidOffInvoicePaid()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, unpaid, _) = DebtWithPartialDeduction(fx, invoice: 1000, deduction: 400);

        fx.Sales.CollectOutstandingDebt(customer.Id, 600, PaymentMethods.Cash, fx.Admin.Id);

        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, unpaid.Id));
        Assert.Equal(0, Balance(fx, customer.Id));
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void FullDeduction_MarksTheInvoicePaid_WithoutRecordingMoney_AndBlocksItsCancellation()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, unpaid, _) = DebtWithPartialDeduction(fx, invoice: 400, deduction: 400);

        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, unpaid.Id));
        var sale = fx.Sales.GetById(unpaid.Id)!;
        Assert.Equal(0, sale.PaidAmountMinor);
        Assert.Equal(0, sale.CollectibleRemainingMinor);
        Assert.Equal(0, Balance(fx, customer.Id));
        Assert.Empty(fx.Sales.GetCustomerAccount(customer.Id).OutstandingSales);

        var ex = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(unpaid.Id, "خطأ", fx.Admin.Id));
        Assert.Equal(SaleVoidRules.HasDebtDeductionMessage, ex.Message);
        Assert.Equal(0, Balance(fx, customer.Id));
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void InvoiceReturn_ThatCancelsTheRemainingDebt_MarksTheInvoicePaid_AndCannotBeVoided()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء مرتجع فاتورة", "BC-RETD", price: 500);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون مرتجع" });
        var sale = Unpaid(fx, customer, med, 2, 500);

        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع زبون",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 2 }]
        });

        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, sale.Id));
        Assert.Equal(0, fx.Sales.GetById(sale.Id)!.CollectibleRemainingMinor);
        Assert.Equal(0, Balance(fx, customer.Id));
        var ex = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "خطأ", fx.Admin.Id));
        Assert.Equal(SaleVoidRules.HasReturnMessage, ex.Message);
        Assert.Equal(0, Balance(fx, customer.Id));
    }

    [Fact]
    public void DirectPayment_ThatClearsAPartialInvoice_MarksItPaid()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, "دواء جزئي", "BC-PART", price: 1000);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون جزئي" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 300,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        Assert.Equal(SalePaymentStatuses.Partial, StoredStatus(fx, sale.Id));

        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 700,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 700 }]
        });

        Assert.Equal(SalePaymentStatuses.Paid, StoredStatus(fx, sale.Id));
        Assert.Equal(0, Balance(fx, customer.Id));
    }

    [Fact]
    public void OlderInvoiceSettledByDeduction_WithAStaleStoredStatus_ReadsAsPaid_WithoutRewritingTheRow()
    {
        using var fx = new TestDatabaseFixture();
        var (customer, unpaid, _) = DebtWithPartialDeduction(fx, invoice: 400, deduction: 400);
        Exec(fx, "UPDATE Sales SET PaymentStatus = 'Unpaid' WHERE Id = @Id;", unpaid.Id);

        Assert.Equal(SalePaymentStatuses.Paid, fx.Sales.GetById(unpaid.Id)!.PaymentStatus);
        Assert.Equal(SalePaymentStatuses.Paid, fx.Sales.GetCustomerAccount(customer.Id).Sales.Single(s => s.Id == unpaid.Id).PaymentStatus);
        Assert.DoesNotContain(fx.Sales.GetSalesForCustomer(customer.Id, outstandingOnly: true), s => s.Id == unpaid.Id);
        Assert.Equal(SalePaymentStatuses.Unpaid, StoredStatus(fx, unpaid.Id));
    }

    private static (Customer Customer, Sale Unpaid, Medicine CreditMed) DebtWithPartialDeduction(
        TestDatabaseFixture fx, long invoice, long deduction)
    {
        var paidMed = Seed(fx, "دواء مدفوع", "BC-PAIDD", price: deduction);
        var creditMed = Seed(fx, "دواء آجل", "BC-CREDD", price: invoice);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون خصم" });
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = deduction,
            Items = [new SaleCheckoutItemRequest { MedicineId = paidMed.Id, Quantity = 1, UnitPriceMinor = deduction }]
        });
        var unpaid = Unpaid(fx, customer, creditMed, 1, invoice);

        var posted = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "خصم من الدين",
            ApplyDebtCancellation = true,
            CustomerId = customer.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = paidMed.Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(deduction, posted.DebtCancelledMinor);
        Assert.Contains(posted.Sales, s => s.SaleId == unpaid.Id && s.DebtCancelledMinor == deduction && s.MerchandiseValueMinor == 0);
        return (customer, unpaid, creditMed);
    }

    private static Medicine Seed(TestDatabaseFixture fx, string name, string barcode, long price)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = name, Barcode = barcode, SalePriceMinor = price, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 100, StockMovementTypes.PurchaseIn);
        return fx.Medicines.GetById(med.Id)!;
    }

    private static Sale Unpaid(TestDatabaseFixture fx, Customer customer, Medicine med, int qty, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static long Balance(TestDatabaseFixture fx, string customerId) => fx.Customers.GetById(customerId)!.BalanceMinor;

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

    private static void Exec(TestDatabaseFixture fx, string sql, string id)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        cmd.ExecuteNonQuery();
    }
}
