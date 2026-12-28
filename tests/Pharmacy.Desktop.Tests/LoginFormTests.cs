using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class LoginFormTests
{
    [Fact]
    public void Login_KeepsTypedCharacters_AndAcceptsOnlyTheExactCase()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_login_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                var admin = services.Users.Authenticate("admin", "1234")!;
                var user = services.Users.Create("MixedCase", "Password123", "مستخدم", UserRoles.Cashier, actingUserId: admin.Id);

                using var form = new LoginForm(services);
                form.Show();
                Application.DoEvents();
                var fields = Flatten(form).OfType<LoginFieldShell>().Select(f => f.Input).ToList();
                var name = fields.Single(f => f.PasswordChar == '\0');
                var password = fields.Single(f => f.PasswordChar != '\0');
                var button = Flatten(form).OfType<KryptonButton>().Single(b => b.Text == "تسجيل الدخول");
                Assert.All(fields, f => Assert.Equal(CharacterCasing.Normal, f.CharacterCasing));

                foreach (var (typedName, typedPassword) in new[]
                         { ("mixedcase", "Password123"), ("MIXEDCASE", "Password123"), ("MixedCase", "password123"), ("MixedCase", "Password123 ") })
                {
                    name.Text = typedName;
                    password.Text = typedPassword;
                    button.PerformClick();
                    Assert.Null(form.AuthenticatedUser);
                    Assert.Equal((typedName, typedPassword), (name.Text, password.Text));
                    Assert.NotEqual('\0', password.PasswordChar);
                }

                name.Text = "MixedCase";
                password.Text = "Password123";
                button.PerformClick();
                Assert.Equal(user.Id, form.AuthenticatedUser?.Id);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)));
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.OfType<Control>().SelectMany(c => Flatten(c).Prepend(c));
}
