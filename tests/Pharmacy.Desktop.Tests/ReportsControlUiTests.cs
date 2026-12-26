using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class ReportsControlUiTests
{
    [Fact]
    public void ReportType_ShowsEveryOptionOnACard_AndSelectionRunsTheReport()
    {
        Run(services =>
        {
            using var host = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                Size = new Size(1280, 860)
            };
            using var reports = new ReportsControl(services) { Dock = DockStyle.Fill };
            host.Controls.Add(reports);
            host.Show();
            reports.RefreshData();
            Application.DoEvents();
            host.PerformLayout();
            Application.DoEvents();

            var chooser = Assert.Single(Flatten(reports).OfType<ReportTypeChooser>());
            Assert.Equal(ReportTypeChooser.Titles.Length, chooser.OptionCount);
            Assert.Equal(0, chooser.SelectedIndex);
            Assert.DoesNotContain(Flatten(reports).OfType<KryptonComboBox>(), combo =>
                combo.Items.Cast<object>().Any(item => item?.ToString() == ReportTypeChooser.Titles[0]));

            foreach (var title in ReportTypeChooser.Titles)
            {
                var tile = Flatten(chooser).First(c => c.AccessibleName == title);
                Assert.True(tile.Visible);
                Assert.True(tile.Width > 80 && tile.Height > 28, title + " بلا مساحة ظاهرة.");
                var chooserBounds = chooser.RectangleToScreen(chooser.ClientRectangle);
                var tileBounds = tile.RectangleToScreen(tile.ClientRectangle);
                Assert.True(chooserBounds.Contains(tileBounds), title + " مقصوص داخل بطاقة نوع التقرير.");
            }

            var employeeCombo = Assert.Single(Flatten(reports).OfType<KryptonComboBox>());
            Assert.False(employeeCombo.Visible);

            chooser.TileAt(1).Focus();
            chooser.SelectIndex(1);
            Application.DoEvents();
            Assert.Equal(1, chooser.SelectedIndex);
            Assert.Equal("تقرير المبيعات التفصيلي", chooser.SelectedText);
            Assert.True(employeeCombo.Visible);

            var tableTitle = Flatten(reports).OfType<Label>().First(l => l.Text.Contains("تقرير المبيعات التفصيلي", StringComparison.Ordinal));
            Assert.True(tableTitle.Visible);

            chooser.SelectIndex(0);
            Application.DoEvents();
            Assert.False(employeeCombo.Visible);
        });
    }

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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_reports_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار شاشة التقارير.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
