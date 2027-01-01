using System.Reflection;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

/// <summary>Sales of the day, shortages and medicines about to expire on the dashboard.</summary>
public sealed class DashboardFiguresUiTests
{
    [Fact]
    public void EachCard_OpensExactlyWhatItCounts()
    {
        RunWithServices(demo: true, services =>
        {
            var scarce = services.Medicines.Search(activeOnly: true).First(m => m.TotalQuantity > 0);
            scarce.ReorderLevel = scarce.TotalQuantity;
            services.Medicines.Save(scarce, services.RequireUserId());
            using var main = OpenMain(services);
            DashboardCard Card(string key)
            {
                main.NavigateTo(AppNavKeys.Dashboard);
                Application.DoEvents();
                return ((DashboardControl)main.ScreenForTests).Cards.Single(c => c.Figure.Key == key);
            }

            foreach (var (key, filter) in new[] { ("shortages", 1), ("expiry", 2) })
            {
                var card = Card(key);
                var shown = int.Parse(card.Figure.Value);
                Assert.True(shown > 0, key);
                Click(card);
                Assert.Equal(AppNavKeys.Inventory, main.ActiveScreenForTests);
                Assert.Equal((filter, shown), ((InventoryControl)main.ScreenForTests).ListForTests);
            }

            var summary = services.Reports.GetDashboardSummary();
            var sales = Card("sales");
            Assert.Equal(Money.Format(summary.TodaySalesMinor, services.CurrentSettings.CurrencySymbol), sales.Figure.Value);
            Click(sales);
            Assert.Equal(AppNavKeys.SalesLog, main.ActiveScreenForTests);
            Assert.Equal(services.SalesCheckout.CountSearch(new() { LocalFrom = DateTime.Today, LocalTo = DateTime.Today }),
                ((SalesHistoryPanel)main.ScreenForTests).TotalCount);
        });
    }

    [Fact]
    public void EachCard_ShowsOnlyToThoseAllowed()
    {
        RunWithServices(demo: false, services =>
        {
            var admin = services.RequireUserId();
            string[] home = [AppNavKeys.Dashboard];
            var number = 0;
            foreach (var (role, tabs, expected) in new (string, string[], string[])[]
                     {
                         (UserRoles.Cashier, [AppNavKeys.Pos, AppNavKeys.SalesLog], []),
                         (UserRoles.Cashier, [AppNavKeys.Pos, AppNavKeys.Inventory], ["shortages", "expiry"]),
                         (UserRoles.Cashier, [AppNavKeys.Pos, AppNavKeys.TodaySales], ["sales"]),
                         (UserRoles.Cashier, [AppNavKeys.Pos, AppNavKeys.Inventory, AppNavKeys.TodaySales], ["sales", "shortages", "expiry"]),
                         (UserRoles.Cashier, [AppNavKeys.Pos, AppNavKeys.Reports], ["sales"]),
                         (UserRoles.Purchasing, [AppNavKeys.Purchases], []),
                         (UserRoles.Purchasing, [AppNavKeys.Purchases, AppNavKeys.TodaySales], []),
                         (UserRoles.Warehouse, [AppNavKeys.Inventory], ["shortages", "expiry"]),
                         (UserRoles.Warehouse, [AppNavKeys.InventoryCount], []),
                         (UserRoles.AssistantManager, [AppNavKeys.Reports, AppNavKeys.SalesLog], ["sales"]),
                         (UserRoles.AssistantManager, [AppNavKeys.Reports], []),
                         (UserRoles.AssistantManager, [AppNavKeys.SalesLog], []),
                         (UserRoles.AssistantManager, [AppNavKeys.Inventory], ["shortages", "expiry"]),
                         (UserRoles.AssistantManager, [AppNavKeys.Reports, AppNavKeys.SalesLog, AppNavKeys.Inventory], ["sales", "shortages", "expiry"])
                     })
            {
                services.CurrentUser = services.Users.Create($"card{++number}", "1234", $"مستخدم {number}", role,
                    allowedTabs: AppNavKeys.Serialize([.. home, .. tabs]), actingUserId: admin);
                using var main = OpenMain(services);
                Assert.Equal(AppNavKeys.Dashboard, main.ActiveScreenForTests);
                Assert.True(expected.SequenceEqual(Keys(main)), $"{role} [{string.Join(",", tabs)}]: {string.Join(",", Keys(main))}");
                foreach (var card in ((DashboardControl)main.ScreenForTests).Cards.ToList())
                {
                    card.Figure.Open();
                    Assert.Equal(card.Figure.Key == "sales" ? AppNavKeys.SalesLog : AppNavKeys.Inventory, main.ActiveScreenForTests);
                    main.NavigateTo(AppNavKeys.Dashboard);
                }
            }
        });
    }

    [Fact]
    public void Card_Disappears_WhenThePermissionIsTakenAwayWhileSignedIn()
    {
        RunWithServices(demo: false, services =>
        {
            var admin = services.RequireUserId();
            var keeper = services.Users.Create("keeper", "1234", "أمين مخزن", UserRoles.Warehouse,
                allowedTabs: AppNavKeys.Serialize([AppNavKeys.Dashboard, AppNavKeys.Inventory]), actingUserId: admin);
            services.CurrentUser = keeper;
            using var main = OpenMain(services);
            Assert.Equal(["shortages", "expiry"], Keys(main));

            using (var conn = services.ConnectionFactory.OpenConnection())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "UPDATE Users SET AllowedTabs = @tabs WHERE Id = @id;";
                cmd.Parameters.AddWithValue("@tabs", AppNavKeys.Serialize([AppNavKeys.Dashboard]));
                cmd.Parameters.AddWithValue("@id", keeper.Id);
                Assert.Equal(1, cmd.ExecuteNonQuery());
            }
            ((DashboardControl)main.ScreenForTests).RefreshData();
            Assert.Empty(Keys(main));
        });
    }

    private static IEnumerable<string> Keys(MainForm main) => ((DashboardControl)main.ScreenForTests).Cards.Select(c => c.Figure.Key);

    private static void Click(Control control) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [EventArgs.Empty]);

    private static MainForm OpenMain(AppServices services)
    {
        var main = new MainForm(services) { StartPosition = FormStartPosition.Manual, Location = new Point(-2600, 0), Size = new Size(1366, 768) };
        main.Show();
        Application.DoEvents();
        return main;
    }

    private static object Field(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void ShowOff(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-2600, 0);
        form.Show();
        Application.DoEvents();
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Assert.True(failure is null, failure?.ToString());
    }

    private static void RunWithServices(bool demo, Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_dashboard_{Guid.NewGuid():N}.db");
        RunSta(() =>
        {
            if (demo)
                DemoSeedService.Run(dbPath);
            using var services = new AppServices(dbPath);
            services.CurrentUser = services.Users.Authenticate("admin", "1234");
            body(services);
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
    }
}
