using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class ReturnsLogUiTests
{
    [Fact]
    public void ReturnsLogScreen_FiltersPagesAndOpensDetails_WithExportAndPrint()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء سجل الواجهة",
                SalePriceMinor = 500,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                20, 100, StockMovementTypes.PurchaseIn, null, admin.Id);

            var numbers = new List<string>();
            for (var i = 1; i <= 12; i++)
            {
                var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
                {
                    CashierUserId = admin.Id,
                    PaidAmountMinor = 500,
                    Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 500 }]
                });
                var posted = services.SalesCheckout.PostSaleReturn(new SaleReturnRequest
                {
                    SaleId = sale.Id,
                    ActingUserId = admin.Id,
                    ClientRequestId = Guid.NewGuid().ToString("D"),
                    Reason = i <= 3 ? "بحث تصدير" : "مرتجع واجهة",
                    RefundMethod = PaymentMethods.Cash,
                    Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
                });
                numbers.Add(posted.ReturnNumber);
            }

            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد واجهة السجل" }, admin.Id);
            var purchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id,
                RecordedByUserId = admin.Id,
                PaidAmountMinor = 0,
                Items =
                [
                    new PurchaseCreateItemRequest
                    {
                        MedicineId = medicine.Id,
                        BatchNumber = "PB-UI",
                        ExpiryDate = DateTime.Today.AddMonths(4).ToString("yyyy-MM-dd"),
                        Quantity = 3,
                        UnitCostMinor = 100
                    }
                ]
            });
            var purchaseReturn = services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
            {
                PurchaseId = purchase.Id,
                ActingUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Reason = "مرتجع مورد للواجهة",
                Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = purchase.Items[0].Id, Quantity = 1 }]
            });

            using var screen = new ReturnsLogControl(services);
            screen.SetPeriodForTests(DateTime.Today, DateTime.Today);
            screen.Reload();
            Assert.True(screen.HasExportAndPrintButtonsForTests());
            Assert.Equal(10, screen.VisibleReturnNumbersForTests().Count);
            Assert.Equal(13, screen.AllFilteredReturnNumbersForTests().Count);
            Assert.Contains(ReturnsLogKinds.SaleReturn, screen.AllFilteredKindsForTests());
            Assert.Contains(ReturnsLogKinds.PurchaseReturn, screen.AllFilteredKindsForTests());

            // Lowest value first puts the supplier return (100) before the sale returns (500), then last on another click.
            screen.ClickColumnForTests("Merchandise");
            Assert.Equal(purchaseReturn.ReturnNumber, screen.AllFilteredReturnNumbersForTests()[^1]);
            screen.ClickColumnForTests("Merchandise");
            Assert.Equal(purchaseReturn.ReturnNumber, screen.VisibleReturnNumbersForTests()[0]);
            Assert.Equal(13, screen.AllFilteredReturnNumbersForTests().Count);
            screen.ClickColumnForTests("Date");

            screen.SelectKindForTests(1);
            Assert.Equal(12, screen.AllFilteredReturnNumbersForTests().Count);
            Assert.All(screen.AllFilteredKindsForTests(), kind => Assert.Equal(ReturnsLogKinds.SaleReturn, kind));

            screen.SearchForTests("بحث تصدير");
            Assert.Equal(3, screen.AllFilteredReturnNumbersForTests().Count);

            screen.SearchForTests(purchaseReturn.ReturnNumber);
            screen.SelectKindForTests(0);
            Assert.Equal([purchaseReturn.ReturnNumber], screen.AllFilteredReturnNumbersForTests());

            screen.SearchForTests("");
            screen.SelectKindForTests(3);
            Assert.Equal([purchaseReturn.ReturnNumber], screen.AllFilteredReturnNumbersForTests());
            Assert.Contains(purchaseReturn.ReturnNumber, screen.OpenSelectedDetailSummaryForTests());
            Assert.True(screen.SelectedDetailLineCountForTests() > 0);

            screen.SelectKindForTests(1);
            screen.SearchForTests(numbers[0]);
            Assert.Contains(numbers[0], screen.OpenSelectedDetailSummaryForTests());
            Assert.True(screen.SelectedDetailLineCountForTests() > 0);
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_returns_log_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار سجل المرتجعات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var file = dbPath + suffix;
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch
            {
                // Temp cleanup is best-effort.
            }
        }
    }
}
