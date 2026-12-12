using Krypton.Toolkit;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop;

internal static class Program
{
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
            ApplicationConfiguration.Initialize();

            using var kryptonManager = new KryptonManager();
            AppTheme.ApplyGlobalKryptonPalette(kryptonManager);

            using var services = new AppServices();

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

            while (true)
            {
                using var login = new LoginForm(services);
                if (login.ShowDialog() != DialogResult.OK || login.AuthenticatedUser is null)
                    break;

                services.CurrentUser = login.AuthenticatedUser;

                // Optional 1-step welcome card on very first launch (zero-config experience)
                if (!services.CurrentSettings.FirstRunCompleted)
                {
                    using var welcome = new FirstRunWelcomeForm(services);
                    welcome.ShowDialog();
                }

                using var main = new MainForm(services);
                Application.Run(main);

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

    private static void LogAndShowFatal(Exception ex)
    {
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
