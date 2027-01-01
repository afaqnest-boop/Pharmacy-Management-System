using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class AccessPolicyTests
{
    private static readonly string[] Sensitive = [AppNavKeys.Reports, AppNavKeys.Settings, AppNavKeys.Users];
    private static readonly string[] AdminOnly = [AppNavKeys.CashierBoxes, AppNavKeys.Accounting, AppNavKeys.Users, AppNavKeys.Settings];

    private static User Of(string role, params string[] tabs) =>
        new() { Role = role, IsActive = true, AllowedTabs = tabs.Length == 0 ? null : AppNavKeys.Serialize(tabs) };

    [Fact]
    public void AnyTab_CanBeAddedToAnyRole_ExceptTheManagersOwn()
    {
        foreach (var (role, _) in UserRoles.All.Where(r => r.Key != UserRoles.Admin))
        {
            var everything = AppNavKeys.Serialize(AppNavKeys.Permissions.Select(x => x.Key));
            var stored = AppNavKeys.Parse(UserRepository.NormalizeAllowedTabs(role, everything));
            foreach (var (key, _) in AppNavKeys.Permissions)
            {
                var allowed = !AdminOnly.Contains(key)
                    && (key is not (AppNavKeys.Reports or AppNavKeys.InventoryReports) || role == UserRoles.AssistantManager);
                Assert.True(allowed == stored.Contains(key), $"{role} {key}");
                if (key != AppNavKeys.Notifications)
                    Assert.True(allowed == AccessPolicy.CanOpen(Of(role, key), key), $"{role} opens {key}");
            }
            // The preset of a role holds nothing the role may not have.
            Assert.All(AppNavKeys.NewUserDefaults(role), key => Assert.True(AccessPolicy.IsTabAssignableTo(role, key)));
        }
    }

    [Fact]
    public void EachRole_MayDoItsOwnWork_AndNothingMore()
    {
        PharmacyOperation[] managers =
        [
            PharmacyOperation.SaleVoid, PharmacyOperation.SaleReturn, PharmacyOperation.QuickSaleReturn, PharmacyOperation.InventoryWrite,
            PharmacyOperation.StockAdjust, PharmacyOperation.InventoryCountManage, PharmacyOperation.PurchaseReturn,
            PharmacyOperation.CashPaymentWrite, PharmacyOperation.CashVoucherReverse, PharmacyOperation.CashReconciliationApprove
        ];
        PharmacyOperation[] adminOnly =
        [
            PharmacyOperation.UserAdmin, PharmacyOperation.SettingsWrite, PharmacyOperation.CashboxOpen, PharmacyOperation.AccountingReports,
            PharmacyOperation.FinancialAccountsView, PharmacyOperation.FinancialAccountsManage, PharmacyOperation.FinancialAccountsTransfer
        ];
        var granted = new Dictionary<string, PharmacyOperation[]>
        {
            [UserRoles.Cashier] = [],
            [UserRoles.DebtCollector] = [],
            [UserRoles.Warehouse] = [PharmacyOperation.StockAdjust, PharmacyOperation.InventoryCountManage],
            [UserRoles.Purchasing] = [PharmacyOperation.PurchaseReturn],
            [UserRoles.AssistantManager] = managers,
            [UserRoles.Admin] = [.. managers, .. adminOnly]
        };
        Assert.Equal(UserRoles.All.Select(r => r.Key).Order(), granted.Keys.Order());
        foreach (var (role, operations) in granted)
        {
            // Even with every tab, the role decides.
            var user = Of(role, AppNavKeys.All.Select(x => x.Key).ToArray());
            foreach (var operation in managers.Concat(adminOnly))
                Assert.True(operations.Contains(operation) == OperationAuthorization.IsAllowed(user, operation), $"{role} {operation}");
        }

        Assert.False(OperationAuthorization.IsAllowed(Of(UserRoles.Warehouse, AppNavKeys.Pos), PharmacyOperation.StockAdjust));
        Assert.False(OperationAuthorization.IsAllowed(Of(UserRoles.Purchasing, AppNavKeys.Suppliers), PharmacyOperation.PurchaseReturn));
        Assert.True(OperationAuthorization.IsAllowed(Of(UserRoles.DebtCollector), PharmacyOperation.CustomerDebtCollect));
        Assert.False(OperationAuthorization.IsAllowed(null, PharmacyOperation.SaleCheckout));
        Assert.False(AccessPolicy.SeesStock(Of(UserRoles.Cashier)));
        Assert.True(AccessPolicy.SeesStock(Of(UserRoles.Warehouse)));
    }

    [Fact]
    public void Roles_AreStored_AndAnUnknownOneIsACashier()
    {
        using var fx = new TestDatabaseFixture();
        foreach (var (role, _) in UserRoles.All)
        {
            var created = fx.Users.Create("r-" + role, "1234", "موظف", role, actingUserId: fx.Admin.Id);
            var loaded = fx.Users.Authenticate("r-" + role, "1234")!;
            Assert.Equal(role, loaded.Role);
            Assert.Equal(AppNavKeys.DefaultsCsvForRole(role), loaded.AllowedTabs);
        }
        Assert.Equal(UserRoles.Cashier, fx.Users.Create("r-x", "1234", "موظف", "Owner", actingUserId: fx.Admin.Id).Role);
        // The assistant manager cannot create or promote users.
        var assistant = fx.Users.Authenticate("r-" + UserRoles.AssistantManager, "1234")!;
        Assert.Throws<InvalidOperationException>(() => fx.Users.Create("r-y", "1234", "موظف", UserRoles.Admin, actingUserId: assistant.Id));
    }

    [Fact]
    public void WarehouseKeeper_AdjustsStock_ButNotPrices()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = fx.SaveMedicine(new Medicine { ArabicName = "دواء", SalePriceMinor = 800, IsActive = true });
        var keeper = fx.Users.Create("keeper", "1234", "أمين", UserRoles.Warehouse, actingUserId: fx.Admin.Id);
        var cashier = fx.Users.Create("till", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        void Adjust(User user) => fx.Medicines.AddOrAdjustBatch(medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 5, 400,
            StockMovementTypes.Adjustment, actingUserId: user.Id);
        Adjust(keeper);
        Assert.Throws<InvalidOperationException>(() => Adjust(cashier));
        Assert.Throws<InvalidOperationException>(() => fx.Medicines.SoftDelete(medicine.Id, keeper.Id));
    }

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
        // «My shift» belongs to cashiers on shifts, not to the manager.
        foreach (var (key, _) in AppNavKeys.All)
            Assert.Equal(key != AppNavKeys.MyShift, AccessPolicy.CanOpen(legacyAdmin, key));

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
