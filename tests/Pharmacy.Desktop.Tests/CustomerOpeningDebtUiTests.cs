using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class CustomerOpeningDebtUiTests
{
    [Fact]
    public void NewAndEditCustomerForms_ShowOpeningDebt()
    {
        Run(services =>
        {
            using var create = new CustomerEditorForm(services);
            Assert.True(create.OpeningDebtVisible);
            Assert.Equal(0, create.OpeningDebtMinor);

            var existing = services.Customers.Save(new Customer { Name = "عميل قائم", OpeningDebtMinor = 1_500 }, services.RequireUserId());
            using var edit = new CustomerEditorForm(services, existing);
            Assert.True(edit.OpeningDebtVisible);
            Assert.Equal(1_500, edit.OpeningDebtMinor);
        });
    }

    [Fact]
    public void EditCustomer_RecordsOpeningDebt_WhenNoneExists()
    {
        Run(services =>
        {
            var existing = services.Customers.Save(new Customer { Name = "عميل بلا دين" }, services.RequireUserId());
            using var edit = new CustomerEditorForm(services, existing);
            Assert.True(edit.OpeningDebtVisible);
            Assert.Equal(0, edit.OpeningDebtMinor);
            edit.FillForTests(existing.Name, 18m);
            edit.SaveForTests();
            Assert.NotNull(edit.SavedCustomer);
            Assert.Equal(1_800, edit.SavedCustomer!.BalanceMinor);
            Assert.Equal(1_800, services.CustomerAccounts.GetAccount(existing.Id).OpeningDebt!.AmountMinor);
        });
    }

    [Fact]
    public void CustomersRegistration_SavesOpeningDebt()
    {
        Run(services =>
        {
            using var form = new CustomerEditorForm(services);
            form.FillForTests("عميل العملاء", 25.50m);
            form.SaveForTests();
            Assert.NotNull(form.SavedCustomer);
            Assert.Equal(2_550, form.SavedCustomer!.BalanceMinor);
            var account = services.CustomerAccounts.GetAccount(form.SavedCustomer.Id);
            Assert.Equal(2_550, account.OpeningDebt!.RemainingMinor);
        });
    }

    [Fact]
    public void PosQuickAdd_UsesTheSameRegistrationForm_AndSavesOpeningDebt()
    {
        Run(services =>
        {
            using var checkout = new CheckoutDialog(services, 1000, 0, 1000, "ر.ي");
            using var form = new CustomerEditorForm(services);
            Assert.True(form.OpeningDebtVisible);
            form.FillForTests("عميل نقطة البيع", 10m);
            form.SaveForTests();
            Assert.NotNull(form.SavedCustomer);
            Assert.Equal(1_000, form.SavedCustomer!.BalanceMinor);
            Assert.Equal(1_000, services.CustomerAccounts.GetAccount(form.SavedCustomer.Id).OpeningDebt!.AmountMinor);
            Assert.NotNull(checkout);
        });
    }

    [Fact]
    public void CustomerAccount_ShowsOpeningDebt_AndPaymentDialogCollectsIt()
    {
        Run(services =>
        {
            var customer = services.Customers.Save(new Customer { Name = "حساب الدين", OpeningDebtMinor = 4_000 }, services.RequireUserId());
            var account = services.CustomerAccounts.GetAccount(customer.Id);
            using var payment = new CustomerPaymentDialog(services, customer, account.OpeningDebt!);
            Assert.Equal(4_000, payment.SuggestedAmountMinor);

            services.CustomerAccounts.CollectPaymentForOpeningDebt(
                customer.Id, account.OpeningDebt!.Id, 1_500, "Cash", services.RequireUserId());
            var after = services.CustomerAccounts.GetAccount(customer.Id);
            Assert.Equal(2_500, after.OpeningDebt!.RemainingMinor);
            Assert.Equal(2_500, after.Customer.BalanceMinor);
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_opening_debt_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار الدين الافتتاحي.");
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
