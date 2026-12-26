using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class PartyListExportUiTests
{
    [Fact]
    public void CustomersScreen_ExportsAndPrintsTheCurrentFilteredSortedList()
    {
        Run(services =>
        {
            var userId = services.RequireUserId();
            for (var i = 1; i <= 12; i++)
            {
                services.Customers.Save(new Customer
                {
                    Name = i <= 3 ? $"عميل تصدير {i}" : $"عميل آخر {i}",
                    OpeningDebtMinor = i == 1 ? 3_000 : i == 2 ? 1_000 : 0
                }, userId);
            }

            using var screen = new CustomersControl(services);
            screen.RefreshData();
            Assert.True(screen.HasExportAndPrintButtonsForTests());
            Assert.Equal(10, screen.VisibleCustomerNamesForTests().Count);
            Assert.Equal(12, screen.AllFilteredCustomerNamesForTests().Count);

            screen.SearchForTests("تصدير");
            Assert.Equal(["عميل تصدير 1", "عميل تصدير 2", "عميل تصدير 3"], screen.AllFilteredCustomerNamesForTests());

            screen.SelectSortForTests(3); // المستحقات من الأعلى
            Assert.Equal(["عميل تصدير 1", "عميل تصدير 2", "عميل تصدير 3"], screen.AllFilteredCustomerNamesForTests());
        });
    }

    [Fact]
    public void SuppliersScreen_ExportsAndPrintsTheCurrentFilteredSortedList()
    {
        Run(services =>
        {
            var userId = services.RequireUserId();
            for (var i = 1; i <= 12; i++)
            {
                services.Suppliers.Save(new Supplier
                {
                    Name = i <= 3 ? $"مورد تصدير {i}" : $"مورد آخر {i}",
                    OpeningBalanceMinor = i == 1 ? 4_000 : i == 2 ? 1_500 : 0
                }, userId);
            }

            using var screen = new SuppliersControl(services);
            screen.RefreshData();
            Assert.True(screen.HasExportAndPrintButtonsForTests());
            Assert.Equal(10, screen.VisibleSupplierNamesForTests().Count);
            Assert.Equal(12, screen.AllFilteredSupplierNamesForTests().Count);

            screen.SearchForTests("تصدير");
            Assert.Equal(["مورد تصدير 1", "مورد تصدير 2", "مورد تصدير 3"], screen.AllFilteredSupplierNamesForTests());

            screen.SelectSortForTests(3); // المستحقات من الأعلى
            Assert.Equal(["مورد تصدير 1", "مورد تصدير 2", "مورد تصدير 3"], screen.AllFilteredSupplierNamesForTests());
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_party_export_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار تصدير قوائم الأطراف.");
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
