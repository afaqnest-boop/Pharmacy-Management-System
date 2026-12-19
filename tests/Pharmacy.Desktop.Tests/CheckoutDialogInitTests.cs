using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

/// <summary>
/// Regression: CheckoutDialog used to NRE on F9 because ReloadCustomers fired
/// SelectedIndexChanged → UpdateBalance before _numPaid / _lblBalanceVal existed.
/// </summary>
public sealed class CheckoutDialogInitTests
{
    [Fact]
    public void CheckoutDialog_Constructor_DoesNotThrow_WhenOpeningWithWalkInCartTotals()
    {
        Exception? failure = null;
        CheckoutDialog? dialog = null;
        AppServices? services = null;

        var thread = new Thread(() =>
        {
            try
            {
                services = new AppServices(Path.Combine(Path.GetTempPath(), $"pharmacy_checkout_ui_{Guid.NewGuid():N}.db"));
                // Reproduce the POS cart scenario: Panadol × 2 @ 3.00 = 6.00
                var net = Money.FromDecimal(6.00m);
                dialog = new CheckoutDialog(services, net, 0, net, "ر.ي");
                Assert.Equal(DialogResult.None, dialog.DialogResult);
                Assert.Null(dialog.CustomerId);
                Assert.Equal(0, dialog.CustomerMatchCount);
                Assert.Equal(net, dialog.PaidAmountMinor);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                dialog?.Dispose();
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    [Fact]
    public void WalkInCheckout_AfterDialogWouldOpen_PersistsSaleAndDeductsStock_OnlyOnConfirmPath()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_checkout_flow_{Guid.NewGuid():N}.db");
        try
        {
            using var services = new AppServices(dbPath);
            var admin = services.Users.Authenticate("admin", "1234")!;
            services.CurrentUser = admin;

            var med = services.MedicineRegistration.RegisterOrUpdate(new Medicine
            {
                ArabicName = "Panadol",
                Strength = "500mg",
                Unit = "Tablets",
                SalePriceMinor = Money.FromDecimal(3.00m),
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                med.Id, "PAN-A", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                50, Money.FromDecimal(2.00m), StockMovementTypes.PurchaseIn, "stock", admin.Id);

            var beforeQty = services.Medicines.GetById(med.Id)!.TotalQuantity;
            var beforeSales = services.Sales.GetRecent(20).Count;

            // Opening the dialog alone must not mutate inventory / sales (constructor regression path).
            Exception? ctorFailure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var net = Money.FromDecimal(6.00m);
                    using var dlg = new CheckoutDialog(services, net, 0, net, "ر.ي");
                    Assert.Equal(net, dlg.PaidAmountMinor);
                }
                catch (Exception ex)
                {
                    ctorFailure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(ctorFailure);

            Assert.Equal(beforeQty, services.Medicines.GetById(med.Id)!.TotalQuantity);
            Assert.Equal(beforeSales, services.Sales.GetRecent(20).Count);

            // Completing the sale (service path after dialog OK) updates stock once.
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = Money.FromDecimal(6.00m),
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Items =
                [
                    new SaleCheckoutItemRequest
                    {
                        MedicineId = med.Id,
                        Quantity = 2,
                        UnitPriceMinor = Money.FromDecimal(3.00m)
                    }
                ]
            });

            Assert.Equal(Money.FromDecimal(6.00m), sale.NetTotalMinor);
            Assert.Equal(beforeQty - 2, services.Medicines.GetById(med.Id)!.TotalQuantity);
            Assert.Equal(beforeSales + 1, services.Sales.GetRecent(20).Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void CheckoutDialog_SearchesCustomersByName_InsteadOfListingEveryone()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            CheckoutDialog? dialog = null;
            try
            {
                services = new AppServices(Path.Combine(Path.GetTempPath(), $"pharmacy_checkout_search_{Guid.NewGuid():N}.db"));
                var admin = services.Users.Authenticate("admin", "1234")!;
                services.CurrentUser = admin;
                var ahmed = services.Customers.Save(new Customer { Name = "Ahmed Senan", Phone = "777111" }, admin.Id);
                services.Customers.Save(new Customer { Name = "سارة علي", Phone = "777222" }, admin.Id);

                dialog = new CheckoutDialog(services, 8000, 0, 8000, "ر.ي");
                Assert.Null(dialog.CustomerId);
                dialog.SearchCustomersForTests("");
                Assert.Equal(0, dialog.CustomerMatchCount);

                dialog.SearchCustomersForTests("Ahmed");
                Assert.Equal(1, dialog.CustomerMatchCount);
                dialog.SelectCustomerMatchForTests(0);
                Assert.Equal(ahmed.Id, dialog.CustomerId);
                Assert.Equal("Ahmed Senan", dialog.CustomerName);
                Assert.Equal(0, dialog.CustomerMatchCount);

                dialog.SearchCustomersForTests("سارة");
                Assert.Null(dialog.CustomerId);
                Assert.Equal(1, dialog.CustomerMatchCount);

                dialog.ClearCustomerForTests();
                Assert.Null(dialog.CustomerId);
                Assert.Equal(0, dialog.CustomerMatchCount);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                dialog?.Dispose();
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }
}
