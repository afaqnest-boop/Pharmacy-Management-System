using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class AccessPolicyTests
{
    private static readonly string[] Sensitive = [AppNavKeys.Reports, AppNavKeys.Settings, AppNavKeys.Users];

    [Fact]
    public void EveryNavKey_HasExactlyOneRule_AndSensitiveScreensRequireAdmin()
    {
        foreach (var (key, _) in AppNavKeys.All)
            Assert.Equal(key, AccessPolicy.RuleFor(key).Key);
        foreach (var key in Sensitive)
        {
            Assert.Equal(UserRoles.Admin, AccessPolicy.RuleFor(key).RequiredRole);
            Assert.True(AccessPolicy.RuleFor(key).RequiresDatabaseCheck);
            Assert.Empty(AccessPolicy.RuleFor(key).AlsoGrantedBy);
        }
    }

    [Fact]
    public void SettingsTab_NoLongerGrantsUsers_Implicitly()
    {
        var admin = new User { Role = UserRoles.Admin, AllowedTabs = AppNavKeys.Settings, IsActive = true };

        Assert.DoesNotContain(AppNavKeys.Users, AppNavKeys.ResolveFor(admin));
        Assert.True(AccessPolicy.CanOpen(admin, AppNavKeys.Settings));
        Assert.False(AccessPolicy.CanOpen(admin, AppNavKeys.Users));
        var ex = Assert.Throws<InvalidOperationException>(() => OperationAuthorization.Require(admin, PharmacyOperation.UserAdmin));
        Assert.Contains("صلاحية", ex.Message);
        OperationAuthorization.Require(admin, PharmacyOperation.SettingsWrite);

        admin.AllowedTabs = AppNavKeys.Serialize([AppNavKeys.Settings, AppNavKeys.Users]);
        Assert.True(AccessPolicy.CanOpen(admin, AppNavKeys.Users));
        OperationAuthorization.Require(admin, PharmacyOperation.UserAdmin);
    }

    [Fact]
    public void Cashier_HoldingSensitiveTabs_IsStillDenied_ByTheRoleCheck()
    {
        var cashier = new User
        {
            Role = UserRoles.Cashier,
            AllowedTabs = AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Reports, AppNavKeys.Settings, AppNavKeys.Users]),
            IsActive = true
        };

        Assert.True(AccessPolicy.CanOpen(cashier, AppNavKeys.Pos));
        Assert.True(AccessPolicy.CanOpen(cashier, AppNavKeys.SalesLog));
        foreach (var key in Sensitive)
        {
            Assert.False(AccessPolicy.CanOpen(cashier, key));
            Assert.Throws<UnauthorizedAccessException>(() => AccessPolicy.RequireOpen(cashier, key));
        }
        Assert.Throws<InvalidOperationException>(() => OperationAuthorization.Require(cashier, PharmacyOperation.SettingsWrite));
        Assert.Throws<InvalidOperationException>(() => OperationAuthorization.Require(cashier, PharmacyOperation.UserAdmin));
    }

    [Fact]
    public void InactiveOrMissingUsers_CanOpenNothing_AndExistingAdminsKeepTheirAccess()
    {
        var legacyAdmin = new User { Role = UserRoles.Admin, AllowedTabs = null, IsActive = true };
        foreach (var (key, _) in AppNavKeys.All)
            Assert.True(AccessPolicy.CanOpen(legacyAdmin, key));

        legacyAdmin.IsActive = false;
        Assert.False(AccessPolicy.CanOpen(legacyAdmin, AppNavKeys.Dashboard));
        Assert.False(AccessPolicy.CanOpen(null, AppNavKeys.Dashboard));
        Assert.False(AccessPolicy.CanOpen(new User { Role = UserRoles.Admin, IsActive = true }, "unknown-screen"));
    }

    [Fact]
    public void SavingACashier_DropsAdminOnlyTabs_SoTheyCannotBeGrantedByAccident()
    {
        using var fx = new TestDatabaseFixture();
        var cashier = fx.Users.Create("c-sens", "1234", "كاشير", UserRoles.Cashier,
            allowedTabs: AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Reports, AppNavKeys.Settings, AppNavKeys.Users]),
            actingUserId: fx.Admin.Id);

        var stored = AppNavKeys.Parse(cashier.AllowedTabs);
        Assert.Contains(AppNavKeys.Pos, stored);
        foreach (var key in Sensitive)
            Assert.DoesNotContain(key, stored);
        Assert.Equal(AppNavKeys.Pos, UserRepository.NormalizeAllowedTabs(UserRoles.Cashier, AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Users])));
        Assert.Contains(AppNavKeys.Users, UserRepository.NormalizeAllowedTabs(UserRoles.Admin, AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Users])));
    }

    [Fact]
    public void LegacyCashierWithStoredSensitiveTabs_IsRejectedByTheDatabaseCheck()
    {
        using var fx = new TestDatabaseFixture();
        var cashier = fx.Users.Create("legacy-c", "1234", "كاشير قديم", UserRoles.Cashier,
            allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        SetStoredTabs(fx, cashier.Id, AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Settings, AppNavKeys.Users, AppNavKeys.Reports]));

        foreach (var key in Sensitive)
            Assert.False(fx.Users.CanOpenScreen(cashier.Id, key));
        Assert.True(fx.Users.CanOpenScreen(cashier.Id, AppNavKeys.Pos));

        var settings = fx.Settings.GetSettings();
        settings.PharmacyName = "محاولة تعديل";
        Assert.Throws<InvalidOperationException>(() => fx.Settings.SaveSettings(settings, enqueueSync: false, actingUserId: cashier.Id));
        Assert.NotEqual("محاولة تعديل", fx.Settings.GetSettings().PharmacyName);
        Assert.Throws<InvalidOperationException>(() =>
            fx.Users.Create("escalate", "1234", "تصعيد", UserRoles.Admin, actingUserId: cashier.Id));
    }

    [Fact]
    public void DatabaseCheck_UsesTheStoredRole_NotAStaleSignedInCopy()
    {
        using var fx = new TestDatabaseFixture();
        var second = fx.Users.Create("admin2", "1234", "مدير ثان", UserRoles.Admin, actingUserId: fx.Admin.Id);
        Assert.True(fx.Users.CanOpenScreen(second.Id, AppNavKeys.Settings));

        fx.Users.Update(second.Id, second.FullName, UserRoles.Cashier, true,
            allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);

        Assert.True(AccessPolicy.CanOpen(second, AppNavKeys.Settings)); // stale in-memory copy still says admin
        Assert.False(fx.Users.CanOpenScreen(second.Id, AppNavKeys.Settings));
        Assert.False(fx.Users.CanOpenScreen(second.Id, AppNavKeys.Users));
        Assert.Throws<InvalidOperationException>(() =>
            fx.Users.Create("again", "1234", "تصعيد", UserRoles.Admin, actingUserId: second.Id));
    }

    [Fact]
    public void LastAdministratorWithUsersAccess_CannotRemoveIt()
    {
        using var fx = new TestDatabaseFixture();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            fx.Users.Update(fx.Admin.Id, fx.Admin.FullName, UserRoles.Admin, true,
                allowedTabs: AppNavKeys.Serialize([AppNavKeys.Dashboard, AppNavKeys.Settings]), actingUserId: fx.Admin.Id));
        Assert.Equal(UserRepository.LastUserAdministratorMessage, ex.Message);
        Assert.True(fx.Users.CanOpenScreen(fx.Admin.Id, AppNavKeys.Users));

        var second = fx.Users.Create("admin3", "1234", "مدير ثالث", UserRoles.Admin, actingUserId: fx.Admin.Id);
        fx.Users.Update(fx.Admin.Id, fx.Admin.FullName, UserRoles.Admin, true,
            allowedTabs: AppNavKeys.Serialize([AppNavKeys.Dashboard, AppNavKeys.Settings]), actingUserId: fx.Admin.Id);
        Assert.False(fx.Users.CanOpenScreen(fx.Admin.Id, AppNavKeys.Users));
        Assert.True(fx.Users.CanOpenScreen(fx.Admin.Id, AppNavKeys.Settings));
        Assert.True(fx.Users.CanOpenScreen(second.Id, AppNavKeys.Users));
    }

    private static void SetStoredTabs(TestDatabaseFixture fx, string userId, string tabs)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Tabs", tabs);
        cmd.Parameters.AddWithValue("@Id", userId);
        cmd.ExecuteNonQuery();
    }
}
