using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class PurchaseReturnFormTests
{
    [Fact]
    public void Layouts_UseASeparatePurchaseReturnTitle_AndOmitTheMethodWhenNothingIsRefunded()
    {
        var document = new PurchaseReturnReceiptDocument
        {
            ReturnNumber = "PRT-1",
            ReturnDateUtc = "2026-12-15T12:00:00Z",
            PurchaseNumber = "PUR-1",
            SupplierName = "المورد",
            RecordedByName = "مدير",
            MerchandiseValueMinor = 500,
            DebtCancelledMinor = 500,
            RefundMinor = 0,
            Lines =
            [
                new PurchaseReturnReceiptLine
                {
                    MedicineName = "بانادول",
                    BatchNumber = "B-1",
                    ExpiryDate = "2026-01-01",
                    Quantity = 2
                }
            ]
        };

        foreach (var lines in new[]
                 {
                     PrintedLines.Of(document, true, "ر.ي"),
                     PrintedLines.Of(document, false, "ر.ي")
                 })
        {
            Assert.Contains("سند مرتجع مشتريات", lines);
            Assert.DoesNotContain(lines, line => line == "سند مرتجع");
            Assert.Contains(lines, line => line.Contains("فاتورة المشتريات: PUR-1"));
            Assert.Contains(lines, line => line.Contains("المورد: المورد"));
            Assert.Contains(lines, line => line.Contains("بانادول") && line.Contains("B-1") && line.Contains("2026-01-01"));
            Assert.DoesNotContain(lines, line => line.StartsWith("طريقة الرد:"));
        }
    }

    [Fact]
    public void ActiveAdmin_CanPost_AndCashierCannot()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine { ArabicName = "صنف", SalePriceMinor = 100 }, admin.Id);
            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد" }, admin.Id);
            var purchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id,
                RecordedByUserId = admin.Id,
                Items =
                [
                    new PurchaseCreateItemRequest
                    {
                        MedicineId = medicine.Id,
                        BatchNumber = "B1",
                        ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                        Quantity = 4,
                        UnitCostMinor = 100
                    }
                ]
            });

            using var form = new PurchaseReturnForm(services, purchase.Id);
            Assert.True(form.CanPost);
            form.ReturnReason = "تالف من المورد";
            form.SetReturnQuantity(0, 2);
            form.ConfirmForTests = _ => true;
            form.RequestPost();
            Assert.StartsWith("PRT-", form.PostedReceipt!.ReturnNumber);
            using (var full = new PurchaseDetailForm(services, purchase.Id) { StartPosition = FormStartPosition.Manual, Location = new Point(-6000, 0) })
            {
                full.Show();
                Application.DoEvents();
                Assert.True(full.TablesFitForTests);
            }
            Assert.Contains("سند مرتجع مشتريات", PrintedLines.Of(form.PostedReceipt, true, "ر.ي"));
            Assert.Equal(form.ClientRequestId, services.SupplierAccounts.GetReturnWorkspace(purchase.Id)!.Returns.Single().ClientRequestId);

            var cashier = services.Users.Create("cashier-ui", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            services.CurrentUser = cashier;
            using var blocked = new PurchaseReturnForm(services, purchase.Id);
            Assert.False(blocked.CanPost);
            Assert.False(blocked.PostButtonEnabled);
            blocked.SetReturnQuantity(0, 1);
            blocked.ReturnReason = "محاولة";
            blocked.ConfirmForTests = _ => true;
            blocked.RequestPost();
            Assert.Null(blocked.PostedReceipt);
            Assert.Contains("ليست لديك صلاحية", blocked.StatusMessage);

            using var detail = new PurchaseDetailForm(services, purchase.Id);
            Assert.False(detail.CanReturn);
            Assert.Contains(purchase.InvoiceNumber, detail.HeaderText);
            Assert.Contains("غير مدفوعة", detail.HeaderText);

            services.CurrentUser = admin;
            using var rest = new PurchaseReturnForm(services, purchase.Id) { ReturnReason = "الباقي", ConfirmForTests = _ => true };
            rest.SetReturnQuantity(0, 2);
            rest.RequestPost();
            using var returned = new PurchaseDetailForm(services, purchase.Id);
            Assert.Contains("مرتجعة بالكامل", returned.HeaderText);
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_purchase_return_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار مرتجع المشتريات.");
        Assert.True(failure is null, failure?.ToString());
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // The test database is temporary. A locked leftover is not the pharmacy database.
            }
        }
    }
}
