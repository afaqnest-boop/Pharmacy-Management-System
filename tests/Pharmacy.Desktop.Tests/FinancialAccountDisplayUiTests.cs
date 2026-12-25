using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class FinancialAccountDisplayUiTests
{
    [Fact]
    public void Receipts_PrintTheArabicAccountName_AndNeverPrintIdsOrBankNumbers()
    {
        var sale = new Sale
        {
            InvoiceNumber = "INV-ACC",
            PaidAmountMinor = 1500,
            PaymentMethod = PaymentMethods.BankTransfer,
            PaymentStatus = SalePaymentStatuses.Paid,
            FinancialAccountId = "fin-secret-id",
            FinancialAccountNameAr = "بنك الإيصال",
            FinancialAccountIsActive = true
        };
        var saleLines = SaleReceiptPaymentLines.Lines(sale);
        Assert.Contains(saleLines, line => line.Label == "الحساب المالي:" && line.Value == "بنك الإيصال");
        Assert.DoesNotContain(saleLines, line => line.Value.Contains("fin-secret-id"));

        var historical = SaleReceiptPaymentLines.Lines(new Sale
        {
            PaidAmountMinor = 1500,
            PaymentMethod = PaymentMethods.BankTransfer
        });
        Assert.Contains(historical, line => line.Value == "تحويل بنكي");
        Assert.DoesNotContain(historical, line => line.Label == "الحساب المالي:");

        var refund = ReturnReceiptLayout.Lines(new ReturnReceiptDocument
        {
            ReturnNumber = "RET-ACC",
            InvoiceNumber = "INV-ACC",
            RefundMinor = 1500,
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = "fin-secret-id",
            FinancialAccountNameAr = "بنك الإيصال"
        }, thermal: true, "ر.ي");
        Assert.Contains(refund, line => line == "الحساب المالي: بنك الإيصال");
        Assert.DoesNotContain(refund, line => line.Contains("fin-secret-id"));
        Assert.Equal((315, ReturnReceiptLayout.PageSize(true, 1).HeightHundredths), ReturnReceiptLayout.PageSize(true, 1));
        Assert.Equal((583, 827), ReturnReceiptLayout.PageSize(false, 1));

        var historicalRefund = ReturnReceiptLayout.Lines(new ReturnReceiptDocument
        {
            ReturnNumber = "RET-OLD",
            InvoiceNumber = "INV-OLD",
            RefundMinor = 1500,
            RefundMethod = PaymentMethods.BankTransfer
        }, thermal: false, "ر.ي");
        Assert.Contains(historicalRefund, line => line.StartsWith("طريقة الرد: تحويل بنكي"));
        Assert.DoesNotContain(historicalRefund, line => line.StartsWith("الحساب المالي:"));

        var voucher = CashVoucherReceiptLayout.Lines(new CashVoucherReceiptDocument
        {
            VoucherNumber = "RCV-ACC",
            VoucherType = CashVoucherTypes.Receipt,
            VoucherDateUtc = "2026-12-25T12:00:00Z",
            AmountMinor = 900,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = "fin-secret-id",
            FinancialAccountNameAr = "بنك الإيصال",
            CategoryNameAr = "إيراد",
            Description = "قبض",
            ResponsibleName = "مدير"
        }, true, "ر.ي");
        Assert.Contains(voucher, line => line == "الحساب المالي: بنك الإيصال");
        Assert.DoesNotContain(voucher, line => line.Contains("fin-secret-id"));
        Assert.DoesNotContain(voucher, line => line.Contains("123456"));
    }

    [Fact]
    public void InvoiceAndCustomerHistory_ShowTheSelectedAccountName()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var bank = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
            {
                NameAr = "بنك الشاشة عرض",
                Kind = FinancialAccountKinds.Bank,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                ActingUserId = admin.Id
            });
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء العرض", SalePriceMinor = 1000, IsActive = true }, admin.Id);
            services.Medicines.AddOrAdjustBatch(med.Id, "UI-D", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 5, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            var customer = services.Customers.Save(new Customer { Name = "عميل الشاشة" }, admin.Id);
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 1000,
                PaymentMethod = PaymentMethods.BankTransfer,
                FinancialAccountId = bank.Id,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });

            using var detail = new InvoiceDetailForm(services, sale.Id);
            Assert.Contains("بنك الشاشة عرض", detail.HeaderText);
            Assert.DoesNotContain(bank.Id, detail.HeaderText);
            Assert.True(detail.HeaderTextIsFullyVisible);

            var payment = services.Sales.GetPaymentsForCustomer(customer.Id).Single();
            Assert.Equal("بنك الشاشة عرض", payment.FinancialAccountNameAr);

            var receipt = SaleReceiptPaymentLines.Lines(services.SalesCheckout.GetById(sale.Id)!);
            Assert.Contains(receipt, line => line.Value == "بنك الشاشة عرض");
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_fa_display_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        try { File.Delete(dbPath); } catch { }
    }
}
