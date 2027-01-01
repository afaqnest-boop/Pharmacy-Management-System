using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class SensitiveScreenAccessUiTests
{
    private static readonly string[] Sensitive = [AppNavKeys.Reports, AppNavKeys.Settings, AppNavKeys.Users];

    [Fact]
    public void Admin_OpensReportsSettingsAndUsers()
    {
        Run(services =>
        {
            using var main = Show(services);
            // Settings last: leaving it with unsaved edits would prompt.
            var screens = new (string Key, Type Screen)[]
            {
                (AppNavKeys.Reports, typeof(ReportsControl)),
                (AppNavKeys.Users, typeof(UsersControl)),
                (AppNavKeys.Settings, typeof(SettingsControl))
            };
            foreach (var (key, type) in screens)
            {
                Assert.True(services.CanOpenScreen(key));
                main.NavigateTo(key);
                Application.DoEvents();
                Assert.Contains(main.Controls.OfType<Control>().SelectMany(Flatten), c => c.GetType() == type);
            }
        });
    }

    [Fact]
    public void Cashier_WithSensitiveTabsInMemory_CannotOpenTheScreens_OrConstructThem()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var cashier = services.Users.Create("c-ui", "1234", "كاشير", UserRoles.Cashier,
                allowedTabs: AppNavKeys.Pos, actingUserId: admin.Id);
            cashier.AllowedTabs = AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Reports, AppNavKeys.Settings, AppNavKeys.Users]);
            services.CurrentUser = cashier;

            using var main = Show(services);
            foreach (var key in Sensitive)
            {
                Assert.False(services.CanOpenScreen(key));
                main.NavigateTo(key);
                Application.DoEvents();
            }
            var all = main.Controls.OfType<Control>().SelectMany(Flatten).ToList();
            Assert.DoesNotContain(all, c => c is ReportsControl or SettingsControl or UsersControl);
            Assert.False(all.OfType<SidebarNavItem>().Single(i => i.Name == "nav_settings").Visible);

            Assert.Throws<UnauthorizedAccessException>(() => new ReportsControl(services));
            Assert.Throws<UnauthorizedAccessException>(() => new SettingsControl(services, () => { }));
            Assert.Throws<UnauthorizedAccessException>(() => new UsersControl(services));
        });
    }

    [Fact]
    public void StaleSignedInAdmin_DemotedInTheDatabase_IsBlockedFromSensitiveScreens()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var second = services.Users.Create("admin-ui2", "1234", "مدير ثان", UserRoles.Admin, actingUserId: admin.Id);
            services.Users.Update(second.Id, second.FullName, UserRoles.Cashier, true,
                allowedTabs: AppNavKeys.Pos, actingUserId: admin.Id);
            services.CurrentUser = second; // in-memory copy still says Admin with all tabs

            Assert.True(AccessPolicy.CanOpen(second, AppNavKeys.Settings));
            using var main = Show(services);
            foreach (var key in Sensitive)
            {
                Assert.False(services.CanOpenScreen(key));
                main.NavigateTo(key);
                Application.DoEvents();
            }
            Assert.DoesNotContain(main.Controls.OfType<Control>().SelectMany(Flatten),
                c => c is ReportsControl or SettingsControl or UsersControl);
            Assert.Throws<UnauthorizedAccessException>(() => new UsersControl(services));
        });
    }

    [Fact]
    public void UserEditor_OffersSensitiveTabsToAdminsOnly_AndUsersNeedsExplicitConfirmation()
    {
        Run(services =>
        {
            using var editor = new UserEditorForm(services);
            editor.SetRoleForTests(UserRoles.Cashier);
            foreach (var key in new[] { AppNavKeys.Settings, AppNavKeys.Users })
            {
                Assert.False(editor.IsTabEnabled(key));
                Assert.False(editor.IsTabChecked(key));
            }
            Assert.True(editor.IsTabEnabled(AppNavKeys.Pos));
            // The manager grants these on purpose; notifications can be granted or taken away like a tab.
            foreach (var key in new[] { AppNavKeys.Inventory, AppNavKeys.InventoryCount, AppNavKeys.Accounting, AppNavKeys.Reports, AppNavKeys.InventoryReports, AppNavKeys.CashierBoxes })
            {
                Assert.True(editor.IsTabEnabled(key));
                Assert.False(editor.IsTabChecked(key));
            }
            Assert.True(editor.IsTabEnabled(AppNavKeys.Notifications));
            Assert.True(editor.IsTabChecked(AppNavKeys.Notifications));

            foreach (var (role, _) in UserRoles.All)
            {
                editor.SetRoleForTests(role);
                Assert.Equal(AppNavKeys.NewUserDefaults(role).Order(), AppNavKeys.Permissions.Select(x => x.Key).Where(editor.IsTabChecked).Order());
                Assert.All(AppNavKeys.Permissions, x => Assert.Equal(AccessPolicy.IsTabAssignableTo(role, x.Key), editor.IsTabEnabled(x.Key)));
            }

            editor.SetRoleForTests(UserRoles.Admin);
            foreach (var key in Sensitive)
                Assert.True(editor.IsTabEnabled(key));

            editor.SetTabChecked(AppNavKeys.Users, false);
            editor.SetTabChecked(AppNavKeys.Settings, true);
            Assert.False(editor.IsTabChecked(AppNavKeys.Users));

            editor.SetTabChecked(AppNavKeys.Users, true);
            editor.SetFieldsForTests("admin-new", "مدير جديد", "1234");
            string? asked = null;
            editor.ConfirmForTests = text =>
            {
                asked = text;
                return false;
            };
            editor.SaveForTests();
            Assert.Equal(UserEditorForm.GrantUsersConfirmation, asked);
            Assert.Null(editor.SavedUser);
            Assert.DoesNotContain(services.Users.GetAll(), u => u.Username == "admin-new");

            editor.ConfirmForTests = _ => true;
            editor.SaveForTests();
            var saved = Assert.Single(services.Users.GetAll(), u => u.Username == "admin-new");
            Assert.True(services.Users.CanOpenScreen(saved.Id, AppNavKeys.Users));

            using var withoutUsers = new UserEditorForm(services);
            withoutUsers.SetRoleForTests(UserRoles.Admin);
            withoutUsers.SetTabChecked(AppNavKeys.Users, false);
            withoutUsers.SetFieldsForTests("admin-nousers", "مدير بلا مستخدمين", "1234");
            withoutUsers.ConfirmForTests = _ => throw new InvalidOperationException("لا يجب طلب التأكيد");
            withoutUsers.SaveForTests();
            var noUsers = Assert.Single(services.Users.GetAll(), u => u.Username == "admin-nousers");
            Assert.True(services.Users.CanOpenScreen(noUsers.Id, AppNavKeys.Settings));
            Assert.False(services.Users.CanOpenScreen(noUsers.Id, AppNavKeys.Users));
        });
    }

    [Fact]
    public void GrantedScreens_OpenFromTheEditor_ForEveryRole()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            string[] granted = [AppNavKeys.Accounting, AppNavKeys.Reports, AppNavKeys.InventoryReports, AppNavKeys.CashierBoxes];
            foreach (var (role, _) in UserRoles.All.Where(r => r.Key != UserRoles.Admin))
            {
                services.CurrentUser = admin;
                using (var editor = new UserEditorForm(services))
                {
                    editor.SetRoleForTests(role);
                    foreach (var key in granted)
                        editor.SetTabChecked(key, true);
                    editor.SetFieldsForTests("g-" + role, "موظف", "1234");
                    editor.SaveForTests();
                }
                services.CurrentUser = services.Users.Authenticate("g-" + role, "1234");
                using var main = Show(services);
                foreach (var key in granted)
                {
                    main.NavigateTo(key);
                    Application.DoEvents();
                    Assert.True(key == main.ActiveScreenForTests, $"{role} {key}");
                }
            }
        });
    }

    [Fact]
    public void InventoryButtons_FollowTheRole_AndASavedRoleIsShownAgain()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            string[] Buttons(string role)
            {
                services.CurrentUser = services.Users.Create("inv-" + role, "1234", "موظف", role,
                    allowedTabs: AppNavKeys.Inventory, actingUserId: admin.Id);
                using (var editor = new UserEditorForm(services, services.CurrentUser))
                    Assert.True(editor.IsTabChecked(AppNavKeys.Inventory));
                using var screen = new InventoryControl(services);
                return Flatten(screen).OfType<Krypton.Toolkit.KryptonButton>().Select(b => b.Text.Trim('\u200F')).ToArray();
            }

            var cashier = Buttons(UserRoles.Cashier);
            Assert.DoesNotContain("تعديل الكمية", cashier);
            var keeper = Buttons(UserRoles.Warehouse);
            Assert.Contains("تعديل الكمية", keeper);
            Assert.DoesNotContain("تعديل البيانات", keeper);
            Assert.DoesNotContain("+ دواء جديد", keeper);
            var assistant = Buttons(UserRoles.AssistantManager);
            Assert.Contains("تعديل الكمية", assistant);
            Assert.Contains("تعديل البيانات", assistant);
        });
    }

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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_sensitive_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار صلاحيات الشاشات.");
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
