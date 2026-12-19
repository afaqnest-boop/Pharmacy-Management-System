using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class ReturnReceiptTests
{
    [Fact]
    public void BothLayouts_ListEachPortion_AndOmitRefundMethodWhenNothingIsRefunded()
    {
        var document = Sample(refund: 0, method: null);
        var thermal = ReturnReceiptLayout.Lines(document, thermal: true, "ر.ي");
        var a5 = ReturnReceiptLayout.Lines(document, thermal: false, "ر.ي");

        Assert.Equal((315, ReturnReceiptLayout.PageSize(true, 2).HeightHundredths), ReturnReceiptLayout.PageSize(true, 2));
        Assert.Equal((583, 827), ReturnReceiptLayout.PageSize(false, 2));
        Assert.Contains("حراري 80مم", thermal);
        Assert.Contains("A5", a5);
        foreach (var lines in new[] { thermal, a5 })
        {
            Assert.Contains("سند مرتجع", lines);
            Assert.DoesNotContain(lines, line => line.Contains("فاتورة بيع"));
            Assert.Contains(lines, line => line.Contains("رقم المرتجع: RET-1"));
            Assert.Contains(lines, line => line.Contains("فاتورة أصلية: INV-1"));
            Assert.Contains(lines, line => line.Contains("العميل: زبون"));
            Assert.Contains(lines, line => line.Contains("سجّله: مدير"));
            Assert.Contains(lines, line => line.Contains("بانادول") && line.Contains("A-1") && line.Contains("قابلة للبيع") && line.Contains("—"));
            Assert.Contains(lines, line => line.Contains("بانادول") && line.Contains("B-2") && line.Contains("غير قابلة للبيع") && line.Contains("تالف"));
            Assert.Contains(lines, line => line.StartsWith("قيمة البضاعة:"));
            Assert.Contains(lines, line => line.StartsWith("إلغاء الدين:"));
            Assert.Contains(lines, line => line.StartsWith("المبلغ المرتجع:"));
            Assert.DoesNotContain(lines, line => line.StartsWith("طريقة الرد:"));
        }
    }

    [Fact]
    public void RefundLayout_ShowsTheSelectedMethod()
    {
        var lines = ReturnReceiptLayout.Lines(Sample(refund: 1_500, method: PaymentMethods.BankTransfer), thermal: true, "ر.ي");
        Assert.Contains(lines, line => line.StartsWith("طريقة الرد: تحويل بنكي"));
    }

    [Fact]
    public void PostedReturn_ExposesAReprintableDocument()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_return_receipt_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                var admin = services.Users.Authenticate("admin", "1234")!;
                services.CurrentUser = admin;
                var medicine = services.MedicineRegistration.RegisterOrUpdate(new Medicine
                {
                    ArabicName = "دواء السند",
                    SalePriceMinor = 5_000,
                    IsActive = true
                }, admin.Id);
                services.Medicines.AddOrAdjustBatch(
                    medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    10, 1_000, StockMovementTypes.PurchaseIn, null, admin.Id);
                var customer = services.Customers.Save(new Customer { Name = "زبون السند" }, admin.Id);
                var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
                {
                    CashierUserId = admin.Id,
                    CustomerId = customer.Id,
                    PaidAmountMinor = 0,
                    Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 5_000 }]
                });

                using var form = new SaleReturnForm(services, sale.Id)
                {
                    ConfirmForTests = _ => true,
                    ReturnReason = "مرتجع"
                };
                form.SetQuantities(sale.Items[0].Id, 0, 1, "منتهي");
                form.RequestPost();

                Assert.NotNull(form.PostedReceipt);
                Assert.Equal(form.PostedReturnNumber, form.PostedReceipt.ReturnNumber);
                Assert.Equal(sale.InvoiceNumber, form.PostedReceipt.InvoiceNumber);
                Assert.Equal(0, form.PostedReceipt.RefundMinor);
                var lines = ReturnReceiptLayout.Lines(form.PostedReceipt, thermal: false, "ر.ي");
                Assert.Contains("سند مرتجع", lines);
                Assert.Contains(lines, line => line.Contains("غير قابلة للبيع") && line.Contains("منتهي"));
                Assert.DoesNotContain(lines, line => line.StartsWith("طريقة الرد:"));

                using var detail = new SaleReturnDetailForm(
                    services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns.Single(),
                    "ر.ي",
                    form.PostedReceipt,
                    services.CurrentSettings);
                Assert.True(detail.CanPrint);
                Assert.Equal("طباعة السند", detail.PrintButtonText);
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)));
        Assert.True(failure is null, failure?.ToString());
        TryDelete(dbPath);
    }

    private static ReturnReceiptDocument Sample(long refund, string? method) =>
        new()
        {
            ReturnNumber = "RET-1",
            ReturnDateUtc = "2026-12-15T12:00:00.000Z",
            InvoiceNumber = "INV-1",
            CustomerName = "زبون",
            RecordedByName = "مدير",
            MerchandiseValueMinor = 3_000,
            DebtCancelledMinor = 3_000 - refund,
            RefundMinor = refund,
            RefundMethod = method,
            Lines =
            [
                new ReturnReceiptLine
                {
                    MedicineName = "بانادول",
                    BatchNumber = "A-1",
                    ExpiryDate = "2027-01-01",
                    Quantity = 1,
                    Disposition = SaleReturnDispositions.Resellable
                },
                new ReturnReceiptLine
                {
                    MedicineName = "بانادول",
                    BatchNumber = "B-2",
                    ExpiryDate = "2027-06-01",
                    Quantity = 1,
                    Disposition = SaleReturnDispositions.WriteOff,
                    WriteOffReason = SaleReturnWriteOffReasons.Damaged
                }
            ]
        };

    private static void TryDelete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var file = path + suffix;
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch
            {
                // The assertion does not depend on deleting the temporary file.
            }
        }
    }
}
