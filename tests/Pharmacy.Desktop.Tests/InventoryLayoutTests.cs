using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;
using Xunit;

namespace Pharmacy.Desktop.Tests;

public sealed class InventoryLayoutTests
{
    [Theory]
    [InlineData(1500, true)]
    [InlineData(1100, false)]
    public void Screen_KeepsStockStatusActionsAndBatchesTogether(int width, bool showsCategory)
    {
        Run(services =>
        {
            var userId = services.CurrentUser!.Id;
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء أول", SalePriceMinor = 200 }, userId);
            services.Medicines.AddOrAdjustBatch(med.Id, "L-1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 100, StockMovementTypes.Adjustment, null, userId);

            using var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, 0), Size = new Size(width, 800) };
            using var screen = new InventoryControl(services) { Dock = DockStyle.Fill };
            host.Controls.Add(screen);
            host.Show();
            screen.RefreshData();
            Application.DoEvents();

            var grids = Flatten(screen).OfType<DataGridView>().ToList();
            var medicines = grids.Single(g => g.Columns.Contains("ArabicName"));
            var batches = grids.Single(g => g.Columns.Contains("BatchNumber"));
            Assert.True(medicines.Columns["Stock"]!.Displayed && medicines.Columns["Status"]!.Displayed);
            Assert.Equal(showsCategory, medicines.Columns["Category"]!.Visible);

            // The first medicine opens by itself, with its batches beside the list rather than below it.
            Assert.Single(medicines.SelectedRows);
            Assert.Equal("L-1", batches.Rows[0].Cells["BatchNumber"].Value);
            Assert.True(batches.RectangleToScreen(batches.ClientRectangle).Right <= medicines.RectangleToScreen(medicines.ClientRectangle).Left);

            var buttons = Flatten(screen).OfType<KryptonButton>().Where(b => b.Visible).ToList();
            Assert.All(new[] { "تعديل البيانات", "تعديل الكمية", "حذف الدواء" }, t => Assert.True(buttons.Single(b => b.Text == t).Enabled));
            Assert.Contains("دواء جديد", Assert.Single(buttons, b => b.StateCommon.Back.Color1 == AppTheme.Primary).Text);

            screen.SearchForTests("لا يوجد");
            Assert.Empty(batches.Rows);
            Assert.False(buttons.Single(b => b.Text == "حذف الدواء").Enabled);
        });
    }

    [Fact]
    public void SelectingAMedicine_KeepsThePageScrollPosition()
    {
        Run(services =>
        {
            var userId = services.CurrentUser!.Id;
            for (var i = 0; i < 10; i++)
            {
                var med = services.Medicines.Save(new Medicine { ArabicName = $"دواء {i}", SalePriceMinor = 200 }, userId);
                for (var b = 0; b <= i % 3; b++)
                    services.Medicines.AddOrAdjustBatch(med.Id, $"L-{i}-{b}", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 100, StockMovementTypes.Adjustment, null, userId);
            }

            using var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, 0), Size = new Size(1100, 500) };
            using var screen = new InventoryControl(services) { Dock = DockStyle.Fill };
            host.Controls.Add(screen);
            host.Show();
            screen.RefreshData();
            Application.DoEvents();

            var page = Flatten(screen).OfType<GridPageScrollHost>().Single();
            var grid = Flatten(screen).OfType<DataGridView>().Single(g => g.Columns.Contains("ArabicName"));
            page.ScrollBy(180);
            var position = page.AutoScrollPosition;
            Assert.Equal(-180, position.Y);
            var height = page.Content.Height;
            for (var row = 9; row >= 5; row--)
            {
                grid.Focus();
                grid.CurrentCell = grid.Rows[row].Cells["ArabicName"];
                Application.DoEvents();
                Assert.Equal(position, page.AutoScrollPosition);
                Assert.Equal(height, page.Content.Height);
            }

            // Fewer rows still shorten the page, which then has nothing left to scroll to.
            screen.SearchForTests("دواء 3");
            Application.DoEvents();
            Assert.True(page.Content.Height < height);
        });
    }

    [Fact]
    public void Filter_SeparatesShortageNearExpiryAndExpired()
    {
        Run(services =>
        {
            var userId = services.CurrentUser!.Id;
            void Add(string name, int reorder, params (int Quantity, int Days)[] batches)
            {
                var med = services.Medicines.Save(new Medicine { ArabicName = name, SalePriceMinor = 100, ReorderLevel = reorder }, userId);
                foreach (var (quantity, days) in batches)
                    services.Medicines.AddOrAdjustBatch(med.Id, $"B{days}", DateTime.Today.AddDays(days).ToString("yyyy-MM-dd"), quantity, 50, StockMovementTypes.Adjustment, null, userId);
            }
            Add("سليم", 5, (50, 400));
            Add("ناقص", 20, (10, 400));
            Add("نافد", 5);
            Add("قريب", 5, (50, 30));
            Add("ينتهي اليوم", 5, (50, 0));
            Add("منتهي فقط", 5, (50, -10));
            Add("منتهي وسليم", 5, (50, -10), (50, 400));
            Add("منتهي وقريب", 5, (50, -10), (50, 30));

            using var screen = new InventoryControl(services);
            screen.RefreshData();
            var filter = Flatten(screen).OfType<KryptonComboBox>().Single();
            var grid = Flatten(screen).OfType<DataGridView>().Single(g => g.Columns.Contains("ArabicName"));
            string[] Names(int option)
            {
                filter.SelectedIndex = option;
                return grid.Rows.Cast<DataGridViewRow>().Select(r => r.Cells["ArabicName"].Value!.ToString()!).Order(StringComparer.Ordinal).ToArray();
            }
            static string[] Sorted(params string[] names) => names.Order(StringComparer.Ordinal).ToArray();

            Assert.Equal(8, Names(0).Length);
            Assert.Equal(Sorted("ناقص", "نافد", "منتهي فقط"), Names(1));
            Assert.Equal(Sorted("منتهي فقط", "منتهي وسليم", "منتهي وقريب"), Names(3));
            Assert.Equal(Sorted("قريب", "ينتهي اليوم", "منتهي وقريب"), Names(2));

            // In this list the status speaks of the batch that is about to expire.
            var both = grid.Rows.Cast<DataGridViewRow>().Single(r => (string)r.Cells["ArabicName"].Value! == "منتهي وقريب");
            Assert.Equal("قريب الانتهاء", both.Cells["Status"].Value);
            Assert.Equal(DateTime.Today.AddDays(30).ToString("yyyy-MM-dd"), both.Cells["NearestExpiry"].Value);
        });
    }

    private static IEnumerable<Control> Flatten
(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_inventory_layout_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار شاشة المخزون.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); } catch { /* best-effort */ }
        }
    }
}
