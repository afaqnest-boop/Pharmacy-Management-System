using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class SupplierReturnNavUiTests
{
    [Fact]
    public void Sidebar_OpensExistingSupplierReturnWorkflow_BelowPurchases()
    {
        Assert.Equal(
            [AppNavKeys.Inventory, AppNavKeys.Purchases, AppNavKeys.PurchaseReturn, AppNavKeys.Suppliers, AppNavKeys.InventoryCount],
            AppNavKeys.StockSupplyKeys);

        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine { ArabicName = "صنف مرتجع مورد", SalePriceMinor = 100 }, admin.Id);
            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد القائمة" }, admin.Id);
            services.Purchases.CreatePurchase(new PurchaseCreateRequest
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

            using var main = Show(services);
            main.ToggleNavSectionForTests("المخزون والتوريد");
            Application.DoEvents();

            var inventory = Nav(main, "nav_inventory");
            var purchases = Nav(main, "nav_purchases");
            var returns = Nav(main, "nav_purchase-return");
            var suppliers = Nav(main, "nav_suppliers");
            var count = Nav(main, "nav_inventory-count");
            Assert.Equal("مرتجع للموردين", returns.Label);
            Assert.True(returns.Visible);
            Assert.True(purchases.Top > inventory.Top);
            Assert.True(returns.Top > purchases.Top);
            Assert.True(suppliers.Top > returns.Top);
            Assert.True(count.Top > suppliers.Top);

            var menu = main.Controls.OfType<Control>().SelectMany(Flatten).OfType<MenuStrip>().Single(m => m.Name == "main_menu");
            var stockMenu = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "المخزون والتوريد");
            Assert.Equal(
                [AppNavKeys.Inventory, AppNavKeys.Purchases, AppNavKeys.PurchaseReturn, AppNavKeys.Suppliers, AppNavKeys.InventoryCount],
                stockMenu.DropDownItems.OfType<ToolStripMenuItem>().Select(i => (string)i.Tag!).ToArray());

            main.SetNavSearchForTests("مرتجع للموردين");
            Application.DoEvents();
            Assert.True(returns.Visible);
            Assert.False(Nav(main, "nav_inventory").Visible);

            main.SetNavSearchForTests("");
            main.NavigateTo(AppNavKeys.PurchaseReturn);
            Application.DoEvents();
            var screen = main.Controls.OfType<Control>().SelectMany(Flatten).OfType<SupplierReturnControl>().Single();
            Assert.True(screen.Visible);
            Assert.True(screen.PurchaseCount >= 1);
            screen.SearchForTests("مورد القائمة");
            Assert.Equal(1, screen.PurchaseCount);
        });
    }

    [Fact]
    public void PurchasesPermission_ShowsSupplierReturnNav_AndCashierWithoutPurchasesCannotOpenIt()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var buyer = services.Users.Create(
                "buyer-nav",
                "1234",
                "مشتريات القائمة",
                UserRoles.Cashier,
                allowedTabs: AppNavKeys.Purchases,
                actingUserId: admin.Id);
            services.CurrentUser = buyer;
            using (var main = Show(services))
            {
                main.ToggleNavSectionForTests("المخزون والتوريد");
                Application.DoEvents();
                Assert.True(Nav(main, "nav_purchase-return").Visible);
                main.NavigateTo(AppNavKeys.PurchaseReturn);
                Application.DoEvents();
                Assert.Contains(main.Controls.OfType<Control>().SelectMany(Flatten), c => c is SupplierReturnControl);
            }

            var cashier = services.Users.Create(
                "pos-nav",
                "1234",
                "كاشير القائمة",
                UserRoles.Cashier,
                allowedTabs: AppNavKeys.Pos,
                actingUserId: admin.Id);
            services.CurrentUser = cashier;
            using var cashierMain = Show(services);
            Assert.False(Nav(cashierMain, "nav_purchase-return").Visible);
            cashierMain.NavigateTo(AppNavKeys.PurchaseReturn);
            Application.DoEvents();
            Assert.DoesNotContain(cashierMain.Controls.OfType<Control>().SelectMany(Flatten), c => c is SupplierReturnControl);
        });
    }

    private static MainForm Show(AppServices services)
    {
        var main = new MainForm(services)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-2400, -2400),
            Size = new Size(1280, 800)
        };
        main.Show();
        Application.DoEvents();
        return main;
    }

    private static SidebarNavItem Nav(Control root, string name) =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<SidebarNavItem>().Single(item => item.Name == name);

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_supplier_return_nav_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار مرتجع الموردين.");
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
            }
        }
    }
}
