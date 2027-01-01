using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Data.Database;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop;

internal static class Program
{
    private static AppServices? _services;

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogAndShowFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) LogAndShowFatal(ex);
        };

        try
        {
            if (args.Contains("--seed-demo", StringComparer.OrdinalIgnoreCase))
            {
                var seedDb = ResolveDbPath(args) ?? SqliteConnectionFactory.GetDemoDatabasePath();
                var report = DemoSeedService.Run(seedDb);
                Console.WriteLine("Demo seed DB: " + report.DatabasePath);
                Console.WriteLine(
                    $"Inserted: users={report.UsersInserted} meds={report.MedicinesInserted} batches={report.BatchesInserted} " +
                    $"customers={report.CustomersInserted} suppliers={report.SuppliersInserted} purchases={report.PurchasesInserted} " +
                    $"sales={report.SalesInserted} adj={report.AdjustmentsInserted} outbox={report.OutboxInserted} activity={report.ActivityInserted}");
                foreach (var (k, v) in report.TotalsAfter.OrderBy(kv => kv.Key))
                    Console.WriteLine($"  {k}={v}");
                Console.WriteLine("Login: admin / 1234");
                Console.WriteLine("Open: " + SqliteConnectionFactory.GetDemoDesktopLaunchCommand());
                return 0;
            }

            ApplicationConfiguration.Initialize();

            using var kryptonManager = new KryptonManager();
            AppTheme.ApplyGlobalKryptonPalette(kryptonManager);

            // Prefer --demo (path resolved in-process) over --db to avoid launcher path-splitting.
            var dbPath = args.Contains("--demo", StringComparer.OrdinalIgnoreCase)
                ? SqliteConnectionFactory.GetDemoDatabasePath()
                : ResolveDbPath(args);
            using var services = new AppServices(dbPath);
            _services = services;

            // Demo DB: skip first-run wizard and quiet sync status (local trial only).
            if (args.Contains("--demo", StringComparer.OrdinalIgnoreCase))
            {
                var s = services.Settings.GetSettings();
                var dirty = false;
                if (!s.FirstRunCompleted)
                {
                    s.FirstRunCompleted = true;
                    dirty = true;
                }
                if (string.IsNullOrWhiteSpace(s.CurrencySymbol))
                {
                    s.CurrencySymbol = Pharmacy.Core.Common.Money.DefaultSymbol;
                    dirty = true;
                }
                if (string.IsNullOrWhiteSpace(s.PharmacyName))
                {
                    s.PharmacyName = "صيدلية الشفاء";
                    dirty = true;
                }
                if (s.SyncEnabled)
                {
                    s.SyncEnabled = false;
                    dirty = true;
                }
                if (dirty)
                {
                    var demoAdmin = services.Users.Authenticate("admin", "1234")
                        ?? throw new InvalidOperationException("المستخدم غير محدد.");
                    services.Settings.SaveSettings(s, enqueueSync: false, actingUserId: demoAdmin.Id);
                    services.RefreshSettings();
                }
            }

            if (args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase))
            {
                using var loginTest = new LoginForm(services);
                loginTest.CreateControl();
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                using var mainTest = new MainForm(services);
                mainTest.NavigateTo("pos");
                mainTest.NavigateTo("inventory");
                mainTest.NavigateTo("purchases");
                mainTest.NavigateTo("reports");
                mainTest.NavigateTo("settings");
                mainTest.NavigateTo("dashboard");
                return 0;
            }

            services.DesktopAlerts.Attach(new WindowsToastPlatform(
                SqliteConnectionFactory.IsLiveDatabasePath(services.ConnectionFactory.DatabasePath)));

            Application.AddMessageFilter(new AppShortcuts.WindowFilter());
            while (true)
            {
                using var login = new LoginForm(services);
                if (login.ShowDialog() != DialogResult.OK || login.AuthenticatedUser is null)
                    break;

                services.CurrentUser = login.AuthenticatedUser;

                // Optional 1-step welcome card on very first launch (zero-config experience)
                if (!services.CurrentSettings.FirstRunCompleted && services.CanOpenScreen(AppNavKeys.Settings))
                {
                    using var welcome = new FirstRunWelcomeForm(services);
                    welcome.ShowDialog();
                }

                using var main = new MainForm(services);
                Application.Run(main);
                services.LogLogout(programClosed: !main.LoggedOut);

                if (!main.LoggedOut)
                    break;
            }

            return 0;
        }
        catch (Exception ex)
        {
            LogAndShowFatal(ex);
            return 1;
        }
    }

    private static string? ResolveDbPath(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], "--db", StringComparison.OrdinalIgnoreCase))
                continue;

            // Join following tokens until the next flag so paths with spaces
            // still resolve when a launcher splits them (e.g. "C:\Users\Ameer Aldeen\...").
            var parts = new List<string>();
            for (var j = i + 1; j < args.Length; j++)
            {
                if (args[j].StartsWith("--", StringComparison.Ordinal))
                    break;
                parts.Add(args[j]);
            }

            if (parts.Count == 0)
                return null;

            return string.Join(" ", parts);
        }

        return null;
    }

    private static void LogAndShowFatal(Exception ex)
    {
        _services?.Notifications.ReportFailure(NotificationOperations.Application, ex, unhandled: true);
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PharmacyManagement");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "error.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch
        {
            // Ignore logging failures
        }

        MessageBox.Show(
            $"حدث خطأ غير متوقع في النظام:\n{ex.Message}",
            "خطأ في نظام الصيدلية",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error,
            MessageBoxDefaultButton.Button1,
            MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
    }
}
