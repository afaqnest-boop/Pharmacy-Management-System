using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class CustomerPaymentDialogDebtTests
{
    [Fact]
    public void PaymentDialog_SuggestsOnlyCollectibleDebt()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_payment_dialog_{Guid.NewGuid():N}.db");
        long untouched = 0;
        long partial = 0;
        long cleared = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                var admin = services.Users.Authenticate("admin", "1234")!;
                services.CurrentUser = admin;
                var med = services.MedicineRegistration.RegisterOrUpdate(new Medicine
                {
                    ArabicName = "دواء الدين",
                    SalePriceMinor = 5000,
                    IsActive = true
                }, admin.Id);
                services.Medicines.AddOrAdjustBatch(
                    med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    20, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
                var customer = services.Customers.Save(new Customer { Name = "زبون الحوار" }, admin.Id);

                var open = Unpaid(services, admin, med, customer, 2, 5000);
                var half = Unpaid(services, admin, med, customer, 2, 5000);
                var full = Unpaid(services, admin, med, customer, 2, 5000);
                services.SalesCheckout.PostSaleReturn(ReturnRequest(admin, half, 1));
                services.SalesCheckout.PostSaleReturn(ReturnRequest(admin, full, 2));

                var account = services.CustomerAccounts.GetAccount(customer.Id);
                untouched = Suggest(services, customer, account.Sales.Single(s => s.Id == open.Id));
                partial = Suggest(services, customer, account.Sales.Single(s => s.Id == half.Id));
                cleared = Suggest(services, customer, account.Sales.Single(s => s.Id == full.Id));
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
        Assert.Equal(10_000, untouched);
        Assert.Equal(5_000, partial);
        Assert.Equal(0, cleared);
        TryDelete(dbPath);
    }

    private static long Suggest(AppServices services, Customer customer, Sale sale)
    {
        using var dialog = new CustomerPaymentDialog(services, customer, sale);
        return dialog.SuggestedAmountMinor;
    }

    private static Sale Unpaid(AppServices services, User admin, Medicine med, Customer customer, int qty, long price) =>
        services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static SaleReturnRequest ReturnRequest(User admin, Sale sale, int quantity) =>
        new()
        {
            SaleId = sale.Id,
            ActingUserId = admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = quantity }]
        };

    private static void TryDelete(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var file = path + suffix;
                if (File.Exists(file)) File.Delete(file);
            }
            catch
            {
                // The test assertion does not depend on deleting the temporary file.
            }
        }
    }
}
