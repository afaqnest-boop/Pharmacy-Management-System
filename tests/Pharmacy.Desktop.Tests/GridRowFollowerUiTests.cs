using System.Reflection;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

/// <summary>Moving through a table with the arrow keys moves the page with the selected row.</summary>
public sealed class GridRowFollowerUiTests
{
    [Theory]
    [InlineData(AppNavKeys.Customers)]
    [InlineData(AppNavKeys.Suppliers)]
    [InlineData(AppNavKeys.Cashbox)]
    [InlineData(AppNavKeys.Inventory)]
    [InlineData(AppNavKeys.SalesLog)]
    [InlineData(AppNavKeys.ReturnsLog)]
    [InlineData(AppNavKeys.InventoryReports)]
    [InlineData(AppNavKeys.Reports)]
    public void ArrowKeys_KeepTheSelectedRowInSight(string key)
    {
        RunWithServices(demo: true, services =>
        {
            using var main = OpenMain(services);
            main.NavigateTo(key);
            Settle();
            // A report of one day is too short to need scrolling.
            if (key == AppNavKeys.Reports)
                Flatten(main.ScreenForTests).OfType<Krypton.Toolkit.KryptonButton>().Single(b => b.Text.Contains("الشهر الماضي")).PerformClick();
            Settle();
            var grid = Flatten(main.ScreenForTests).OfType<DataGridView>().Where(g => g.Visible && g.Rows.Count > 0)
                .OrderByDescending(g => g.Rows.Count).First();
            ScrollableControl? page = null;
            for (var parent = grid.Parent; parent is not null && page is null; parent = parent.Parent)
                page = parent is ScrollableControl { AutoScroll: true, VerticalScroll.Visible: true } found ? found : null;
            Assert.True(page is not null, "الشاشة لا تحتاج تمريراً، فلا يثبت الاختبار شيئاً.");

            grid.Focus();
            grid.CurrentCell = grid.Rows[0].Cells.Cast<DataGridViewCell>().First(c => c.Visible);
            Settle();
            // Some pages already move to the table when it takes the focus, so each starts again from its top.
            page!.AutoScrollPosition = Point.Empty;
            Settle();
            for (var i = 1; i < grid.Rows.Count; i++)
            {
                Arrow(grid, Keys.Down);
                Assert.Equal(i, grid.CurrentCell!.RowIndex);
                AssertInSight(page, grid, $"{key} down {i}");
            }
            Assert.True(-page.AutoScrollPosition.Y > 0, $"{key}: لم تتحرك الصفحة، الصفوف {grid.Rows.Count}، الصفحة {page.GetType().Name} {page.ClientSize} من {page.DisplayRectangle}، الجدول {grid.Size}");
            for (var i = grid.Rows.Count - 2; i >= 0; i--)
            {
                Arrow(grid, Keys.Up);
                AssertInSight(page, grid, $"{key} up {i}");
            }
            // The column titles come back with the first row.
            Assert.True(page.RectangleToClient(grid.RectangleToScreen(grid.ClientRectangle)).Top >= 0, $"{key}: عناوين الأعمدة مخفية");
        });
    }

    private static void Arrow(DataGridView grid, Keys key)
    {
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(grid, [new KeyEventArgs(key)]);
        Settle();
    }

    private static void AssertInSight(ScrollableControl page, DataGridView grid, string step)
    {
        var row = page.RectangleToClient(grid.RectangleToScreen(grid.GetRowDisplayRectangle(grid.CurrentCell!.RowIndex, false)));
        Assert.True(row.Height > 0 && row.Top >= 0 && row.Bottom <= page.ClientSize.Height, $"{step}: {row} / {page.ClientSize}");
    }

    private static void Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_follow_{Guid.NewGuid():N}.db");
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
