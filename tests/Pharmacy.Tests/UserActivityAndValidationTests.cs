using Pharmacy.Core.Entities;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class UserActivityAndValidationTests
{
    [Fact]
    public void CreateUser_RejectsDuplicateUsername_AndShortPassword()
    {
        using var fx = new TestDatabaseFixture();
        fx.Users.Create("cashier1", "1234", "كاشير تجريبي", UserRoles.Cashier, actingUserId: fx.Admin.Id);

        Assert.Throws<ArgumentException>(() =>
            fx.Users.Create("cashier1", "1234", "مكرر", UserRoles.Cashier, actingUserId: fx.Admin.Id));

        Assert.Throws<ArgumentException>(() =>
            fx.Users.Create("cashier2", "12", "قصير", UserRoles.Cashier));
    }

    [Fact]
    public void CannotDeactivateLastActiveAdmin()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        Assert.Throws<InvalidOperationException>(() =>
            fx.Users.Update(admin.Id, admin.FullName, admin.Role, isActive: false, actingUserId: admin.Id));
    }

    [Fact]
    public void ActivityLog_RecordsAndPagesNewestFirst()
    {
        using var fx = new TestDatabaseFixture();
        var activity = new UserActivityRepository(fx.Factory);
        var admin = fx.Users.Authenticate("admin", "1234")!;

        for (var i = 0; i < 12; i++)
            activity.Log(admin.Id, UserActivityActions.Login, $"دخول {i}");

        Assert.Equal(12, activity.CountForUser(admin.Id));
        var page = activity.GetRecentForUser(admin.Id, 10);
        Assert.Equal(10, page.Count);
        Assert.Equal("دخول 11", page[0].Details);
    }

    [Fact]
    public void CreateUser_StoresJobDescription_AndAllowedTabs()
    {
        using var fx = new TestDatabaseFixture();
        var tabs = AppNavKeys.Serialize([AppNavKeys.Dashboard, AppNavKeys.Pos, AppNavKeys.Inventory]);
        var user = fx.Users.Create(
            "pharm1",
            "1234",
            "صيدلي مناوب",
            UserRoles.Cashier,
            "مناوبة صباحية",
            tabs,
            fx.Admin.Id);

        Assert.Equal("مناوبة صباحية", user.JobDescription);
        Assert.Contains(AppNavKeys.Pos, user.AllowedTabs!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AppNavKeys.Settings, user.AllowedTabs!, StringComparison.OrdinalIgnoreCase);

        var loaded = fx.Users.Authenticate("pharm1", "1234")!;
        Assert.Equal("مناوبة صباحية", loaded.JobDescription);
        var allowed = AppNavKeys.ResolveFor(loaded);
        Assert.Contains(AppNavKeys.Pos, allowed);
        Assert.DoesNotContain(AppNavKeys.Settings, allowed);
    }

    [Fact]
    public void AdminDefaults_IncludeAllNavTabs()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var allowed = AppNavKeys.ResolveFor(admin);
        foreach (var (key, _) in AppNavKeys.All.Where(x => x.Key != AppNavKeys.MyShift))
            Assert.Contains(key, allowed);
    }
}
