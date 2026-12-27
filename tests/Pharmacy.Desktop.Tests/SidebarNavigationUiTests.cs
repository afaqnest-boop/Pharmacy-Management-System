using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class SidebarNavigationUiTests
{
    [Fact]
    public void Search_FiltersPermittedScreens_AndClearingRestoresCollapseState()
    {
        Run(services =>
        {
            using var main = Show(services);
            var search = Find<Krypton.Toolkit.KryptonTextBox>(main, "nav_search");
            Assert.Equal("nav_search", search.Name);
            Assert.Equal(20, search.MaxLength);
            main.SetNavSearchForTests("abcdefghijklmnopqrstuvwxyz");
            Assert.Equal("abcdefghijklmnopqrst", search.Text);
            main.SetNavSearchForTests("");
            Assert.True(main.IsNavSectionExpandedForTests("المبيعات والمرتجعات"));
            Assert.False(main.IsNavSectionExpandedForTests("العملاء والصندوق"));
            Assert.False(main.IsNavSectionExpandedForTests("المخزون"));
            Assert.False(main.IsNavSectionExpandedForTests("المشتريات والموردون"));
            Assert.False(main.IsNavSectionExpandedForTests("الإدارة"));
            Assert.True(Nav(main, "nav_dashboard").Visible);
            Assert.True(Nav(main, "nav_pos").Visible);
            Assert.False(Nav(main, "nav_settings").Visible);

            main.SetNavSearchForTests("تحصيل");
            Application.DoEvents();
            Assert.True(Nav(main, "nav_customer-debt-collection").Visible);
            Assert.False(Nav(main, "nav_inventory").Visible);
            Assert.False(main.NavEmptyVisibleForTests);

            main.SetNavSearchForTests("المشتريات والموردون");
            Application.DoEvents();
            Assert.True(Nav(main, "nav_suppliers").Visible);
            Assert.True(Nav(main, "nav_purchases").Visible);
            Assert.False(Nav(main, "nav_inventory").Visible);
            Assert.False(Nav(main, "nav_pos").Visible);

            main.SetNavSearchForTests("شاشة غير موجودة");
            Application.DoEvents();
            Assert.True(main.NavEmptyVisibleForTests);
            Assert.False(Nav(main, "nav_dashboard").Visible);

            main.SetNavSearchForTests("");
            Application.DoEvents();
            Assert.False(main.NavEmptyVisibleForTests);
            Assert.True(main.IsNavSectionExpandedForTests("المبيعات والمرتجعات"));
            Assert.False(main.IsNavSectionExpandedForTests("الإدارة"));
            Assert.True(Nav(main, "nav_dashboard").Visible);
            Assert.True(Nav(main, "nav_pos").Visible);
            Assert.False(Nav(main, "nav_settings").Visible);
        });
    }

    [Fact]
    public void CollapsingASection_MovesFollowingSectionsUp_AndNavigateToExpandsTheParent()
    {
        Run(services =>
        {
            using var main = Show(services);
            var stock = Section(main, "المخزون");
            var inventory = Nav(main, "nav_inventory");
            Assert.False(inventory.Visible);
            Assert.True(Nav(main, "nav_quick-return").Visible);
            Assert.True(Nav(main, "nav_quick-return").Top > Nav(main, "nav_pos").Top);
            var expandedTop = stock.Top;

            main.ToggleNavSectionForTests("المبيعات والمرتجعات");
            Application.DoEvents();
            Assert.False(Nav(main, "nav_quick-return").Visible);
            Assert.True(Nav(main, "nav_pos").Visible);
            Assert.True(stock.Top < expandedTop);

            main.ToggleNavSectionForTests("المخزون");
            Application.DoEvents();
            Assert.True(inventory.Visible);
            Assert.True(Nav(main, "nav_inventory-count").Top > inventory.Top);

            main.ToggleNavSectionForTests("المخزون");
            Application.DoEvents();
            Assert.False(inventory.Visible);
            main.NavigateTo(AppNavKeys.Inventory);
            Application.DoEvents();
            Assert.True(main.IsNavSectionExpandedForTests("المخزون"));
            Assert.True(inventory.Visible);
            Assert.True(inventory.Active);
        });
    }

    [Fact]
    public void PermissionReload_ShowsItemsOmittedAtLogin_AndHidesEmptySections()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var cashier = services.Users.Create(
                "stock-nav",
                "1234",
                "مخزن القائمة",
                UserRoles.Cashier,
                allowedTabs: AppNavKeys.Inventory,
                actingUserId: admin.Id);
            services.CurrentUser = cashier;

            using var main = Show(services);
            Assert.True(Section(main, "المخزون").Visible);
            Assert.False(main.IsNavSectionExpandedForTests("المخزون"));
            main.ToggleNavSectionForTests("المخزون");
            Application.DoEvents();
            Assert.True(Nav(main, "nav_inventory").Visible);
            Assert.False(Nav(main, "nav_settings").Visible);
            Assert.False(Section(main, "الإدارة").Visible);
            Assert.False(Section(main, "المبيعات والمرتجعات").Visible);
            Assert.False(Nav(main, "nav_pos").Visible);
            Assert.False(Divider(main).Visible);
            Assert.False(Nav(main, "nav_quick-return").Visible);

            main.NavigateTo(AppNavKeys.Settings);
            Application.DoEvents();
            Assert.False(main.Controls.OfType<Control>().SelectMany(Flatten).OfType<Pharmacy.Desktop.Controls.SettingsControl>().Any());

            cashier.AllowedTabs = AppNavKeys.Serialize([AppNavKeys.Inventory, AppNavKeys.Settings, AppNavKeys.Pos]);
            services.CurrentUser = cashier;
            main.ReloadNavigationForCurrentUser();
            Application.DoEvents();

            // The Settings tab alone is not enough: the screen also requires the Admin role.
            Assert.False(Section(main, "الإدارة").Visible);
            Assert.True(Section(main, "المبيعات والمرتجعات").Visible);
            Assert.True(Divider(main).Visible);
            Assert.False(Nav(main, "nav_settings").Visible);
            main.ToggleNavSectionForTests("الإدارة");
            main.ToggleNavSectionForTests("العملاء والصندوق");
            Application.DoEvents();
            Assert.False(Nav(main, "nav_settings").Visible);
            Assert.False(Nav(main, "nav_users").Visible);
            main.NavigateTo(AppNavKeys.Settings);
            Application.DoEvents();
            Assert.False(main.Controls.OfType<Control>().SelectMany(Flatten).OfType<Pharmacy.Desktop.Controls.SettingsControl>().Any());
            Assert.True(Nav(main, "nav_pos").Visible);
            Assert.True(Nav(main, "nav_quick-return").Visible);
            Assert.False(Nav(main, "nav_customers").Visible);
            Assert.False(Nav(main, "nav_customer-debt-collection").Visible);
        });
    }

    [Fact]
    public void CustomersPermission_StillShowsDebtCollection_WithoutGrantingInvoiceScreens()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var cashier = services.Users.Create(
                "debt-nav",
                "1234",
                "محصل القائمة",
                UserRoles.Cashier,
                allowedTabs: AppNavKeys.Customers,
                actingUserId: admin.Id);
            services.CurrentUser = cashier;

            using var main = Show(services);
            Assert.True(Section(main, "العملاء والصندوق").Visible);
            Assert.False(Nav(main, "nav_customers").Visible);
            main.ToggleNavSectionForTests("العملاء والصندوق");
            Application.DoEvents();
            Assert.True(Nav(main, "nav_customers").Visible);
            Assert.True(Nav(main, "nav_customer-debt-collection").Visible);
            Assert.False(Nav(main, "nav_pos").Visible);
            Assert.False(Nav(main, "nav_quick-return").Visible);

            main.SetNavSearchForTests("تحصيل");
            Application.DoEvents();
            Assert.True(Nav(main, "nav_customer-debt-collection").Visible);
            Assert.False(Nav(main, "nav_settings").Visible);
        });
    }

    [Fact]
    public void ExpandedSections_AreRememberedPerUser_AndKeepTheHiddenSidebarPreference()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            ShellPreferences.SetSidebarHidden(admin.Id, true);
            using (var first = Show(services))
            {
                first.ToggleNavSectionForTests("المبيعات والمرتجعات");
                first.ToggleNavSectionForTests("المخزون");
            }
            Assert.True(ShellPreferences.IsSidebarHidden(admin.Id));

            ShellPreferences.SetSidebarHidden(admin.Id, false);
            using (var second = Show(services))
            {
                Assert.False(second.IsNavSectionExpandedForTests("المبيعات والمرتجعات"));
                Assert.True(second.IsNavSectionExpandedForTests("المخزون"));
                Assert.True(Nav(second, "nav_inventory-count").Visible);
            }

            services.CurrentUser = services.Users.Create(
                "other-nav", "1234", "مستخدم آخر", UserRoles.Cashier, actingUserId: admin.Id);
            using var other = Show(services);
            Assert.True(other.IsNavSectionExpandedForTests("المبيعات والمرتجعات"));
            Assert.False(other.IsNavSectionExpandedForTests("المخزون"));
        });
    }

    [Fact]
    public void Sections_CoverEveryScreenOnce_InTheCanonicalOrder()
    {
        string[] sections =
        [
            .. AppNavKeys.PinnedKeys, .. AppNavKeys.SalesKeys, .. AppNavKeys.CustomersCashKeys,
            .. AppNavKeys.InventoryKeys, .. AppNavKeys.PurchasingKeys, .. AppNavKeys.AdminKeys
        ];
        Assert.Equal(AppNavKeys.All.Select(x => x.Key), sections);
    }

    private static Panel Divider(Control root) => Find<Panel>(root, "nav_pinned_divider");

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

    private static SidebarNavSection Section(Control root, string title) =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<SidebarNavSection>().Single(item => item.Name == $"nav_section_{title}");

    private static T Find<T>(Control root, string name) where T : Control =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<T>().Single(item => item.Name == name);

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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_sidebar_nav_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار قائمة التنقل.");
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
