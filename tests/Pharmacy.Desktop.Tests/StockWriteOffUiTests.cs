using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class StockWriteOffUiTests
{
    [Fact]
    public void WriteOff_StartsFromTheBatch_AndAppearsInTheLog()
    {
        Run(services =>
        {
            var userId = services.RequireUserId();
            var med = services.Medicines.Save(new Medicine { ArabicName = "أموكسيسيلين 500", DefaultPurchasePriceMinor = 10_000, SalePriceMinor = 15_000 }, userId);
            MedicineBatch Add(string number, int days) => services.Medicines.AddOrAdjustBatch(
                med.Id, number, DateTime.Today.AddDays(days).ToString("yyyy-MM-dd"), 10, 7_000, StockMovementTypes.Adjustment, null, userId);
            var expired = Add("EXP-1", -5);
            var valid = Add("OK-1", 300);

            using (var form = new StockWriteOffForm(services, med, expired.Id))
            {
                Show(form, "form-expired");
                Assert.Equal(("منتهي الصلاحية", 10), (form.ReasonForTests, form.QuantityForTests));
                Assert.Contains("700", form.LossForTests);
                form.SaveForTests(10, "منتهي الصلاحية");
                Assert.Equal(DialogResult.OK, form.DialogResult);
            }
            using (var form = new StockWriteOffForm(services, med, valid.Id))
            {
                Show(form, "form-valid");
                Assert.Equal(("", 1), (form.ReasonForTests, form.QuantityForTests));
                form.SaveForTests(2, "تالف", "انكسرت العلبة");
                Assert.Equal(DialogResult.OK, form.DialogResult);
            }

            var left = services.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).ToDictionary(b => b.BatchNumber, b => b.QuantityRemaining);
            Assert.Equal((0, 8), (left["EXP-1"], left["OK-1"]));

            using var log = new StockWriteOffLogForm(services);
            Show(log, "log");
            Assert.Equal(2, log.RowCountForTests);
            Assert.Contains("عدد العمليات: 2", log.SummaryForTests);
            Assert.Contains("840", log.SummaryForTests);
            log.ChoosePeriodForTests(DateTime.Today.AddDays(-9), DateTime.Today.AddDays(-8));
            Assert.Equal(0, log.RowCountForTests);

            using var host = new Form { Size = new Size(1366, 800) };
            using var screen = new InventoryControl(services) { Dock = DockStyle.Fill };
            host.Controls.Add(screen);
            screen.RefreshData();
            Show(host, "inventory");
            var buttons = Flatten(screen).OfType<KryptonButton>().ToList();
            Assert.True(buttons.Single(b => b.Text == "إتلاف").Enabled);
            screen.SearchForTests("لا يوجد");
            Assert.False(buttons.Single(b => b.Text == "إتلاف").Enabled);
            Assert.True(buttons.Single(b => b.Text == "سجل الإتلاف").Enabled);
        });
    }

    private static void Show(Form form, string name)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-4000, 0);
        form.ShowInTaskbar = false;
        form.Show();
        for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
        if (Environment.GetEnvironmentVariable("SHOT_DIR") is { Length: > 0 } dir)
        {
            using var shot = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(shot, new Rectangle(Point.Empty, form.Size));
            shot.Save(Path.Combine(dir, name + ".png"));
        }
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_write_off_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار الإتلاف.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); } catch { /* best-effort */ }
        }
    }
}
