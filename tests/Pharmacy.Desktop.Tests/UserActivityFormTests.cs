using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Xunit;

namespace Pharmacy.Desktop.Tests;

public sealed class UserActivityFormTests
{
    [Fact]
    public void Form_FiltersAllUsersOrOne_AndExportsEveryMatchingRow()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var mona = services.Users.Create("mona", "1234", "منى", UserRoles.Cashier, actingUserId: admin.Id);
            for (var i = 0; i < 12; i++)
                services.UserActivity.Log(mona.Id, UserActivityActions.SaleCompleted, $"فاتورة INV-{i:D3}");
            services.UserActivity.Log(admin.Id, UserActivityActions.CashboxOpened, string.Join(" ", Enumerable.Repeat("تفصيل", 40)));

            using var all = new UserActivityForm(services);
            all.Reload();
            Assert.True(all.IsReadOnlyForTests);
            Assert.Null(all.CurrentQuery().UserId);
            Assert.Equal(services.UserActivity.Count(new UserActivityQuery()), all.TotalForTests);
            Assert.All(all.VisibleActionsForTests(), label => Assert.DoesNotContain(label, char.IsAsciiLetter));

            using var form = new UserActivityForm(services, mona);
            form.Reload();
            Assert.Equal(12, form.TotalForTests);
            Assert.Equal(10, form.VisibleActionsForTests().Count);
            var table = form.BuildTable();
            Assert.Equal(12, table.Rows.Count);
            Assert.Contains("إتمام بيع", ReportExportHelper.BuildCsv(table));
            Assert.Contains("العدد: 12", table.SummaryLine);

            form.SearchForTests("INV-007");
            Assert.Equal(1, form.TotalForTests);
            form.SearchForTests("");
            form.SelectUserForTests(null);
            form.SelectActionForTests(UserActivityActions.CashboxOpened);
            Assert.Equal(["افتتاح الصندوق"], form.VisibleActionsForTests());

            // Long details wrap inside their printed row, so nothing is cut.
            var printed = form.BuildTable();
            Assert.Single(printed.Rows);
            var words = PrintedLines.Drawn(PrintDocuments.Report(printed, services.PrintContext)).SelectMany(page => page)
                .Sum(line => line.Text.Split("تفصيل").Length - 1);
            Assert.Equal(40, words);

            form.SetPeriodForTests(DateTime.Today.AddDays(-9), DateTime.Today.AddDays(-8));
            Assert.Equal(0, form.TotalForTests);
        });
    }

    [Fact]
    public void Form_IsRefusedToNonAdministrators_AndHelpersLogTheSignedInUser()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            services.LogExport("قائمة العملاء", 5);
            services.LogReprint("INV-1", printed: true);
            services.LogLogout(programClosed: false);
            foreach (var action in new[] { UserActivityActions.DataExported, UserActivityActions.ReceiptReprinted, UserActivityActions.Logout })
                Assert.Equal(1, services.UserActivity.Count(new UserActivityQuery { UserId = admin.Id, Action = action }));

            var before = services.UserActivity.Count(new UserActivityQuery());
            services.CurrentUser = null;
            services.LogLogout(programClosed: true);
            Assert.Equal(before, services.UserActivity.Count(new UserActivityQuery()));

            services.CurrentUser = services.Users.Create("cash1", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            Assert.Throws<UnauthorizedAccessException>(() => new UserActivityForm(services));
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_activity_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار سجل النشاط.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); } catch { /* best-effort */ }
        }
    }
}
