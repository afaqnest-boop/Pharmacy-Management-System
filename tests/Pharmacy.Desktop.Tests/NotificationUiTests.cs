using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class NotificationUiTests
{
    [Fact]
    public void Bell_CountsWithoutRestart_AndPopupMarksReadAndNavigates()
    {
        Run(services =>
        {
            Stock(services, "أول", 3);
            using var main = new MainForm(services);
            main.Show();
            WaitFor(() => main.UnreadNotificationsForTests == 1);

            Stock(services, "ثان", 3);
            WaitFor(() => main.UnreadNotificationsForTests == 2);

            var popup = main.OpenNotificationPopupForTests();
            Assert.Equal(2, popup.ListForTests.Items.Count);
            popup.ListForTests.ReadForTests(0);
            WaitFor(() => main.UnreadNotificationsForTests == 1);
            Assert.Equal(2, popup.ListForTests.Items.Count);

            Assert.Empty(Flatten(main).OfType<InventoryControl>());
            popup.ListForTests.OpenForTests(0);
            WaitFor(() => main.UnreadNotificationsForTests == 0 && Flatten(main).OfType<InventoryControl>().Any());
            Assert.False(popup.Visible);
            main.Close();
        });
    }

    [Fact]
    public void Center_FiltersMarksReadAndReturnsTheChosenItem()
    {
        Run(services =>
        {
            Stock(services, "أول", 3);
            Stock(services, "ثان", 0);
            Wait(services.Notifications.RefreshAsync());

            using var center = new NotificationCenterForm(services);
            center.Show();
            Wait(center.LoadTask);
            Assert.Equal(2, center.TotalForTests);

            center.FilterForTests(state: 0, severity: 1);
            Wait(center.LoadTask);
            Assert.Equal(NotificationTypes.OutOfStock, Assert.Single(center.PageForTests).Type);

            center.FilterForTests(state: 1);
            Wait(center.LoadTask);
            Assert.Equal(2, center.TotalForTests);
            center.SelectForTests(0);
            center.MarkSelectedReadForTests();
            Wait(center.LoadTask);
            Assert.Equal(1, center.TotalForTests);

            center.FilterForTests(state: 2);
            Wait(center.LoadTask);
            Assert.Equal(0, center.TotalForTests);

            center.FilterForTests(state: 3);
            Wait(center.LoadTask);
            center.SelectForTests(1);
            var expected = center.PageForTests[1].Id;
            center.OpenSelectedForTests();
            Assert.Equal(expected, center.Chosen?.Id);
        });
    }

    [Fact]
    public void Cashier_WithoutTheScreens_SeesAnEmptyBell()
    {
        Run(services =>
        {
            Stock(services, "أول", 3);
            services.CurrentUser = services.Users.Create("bell-pos", "1234", "كاشير", UserRoles.Cashier,
                allowedTabs: AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Notifications]), actingUserId: services.CurrentUser!.Id);
            using var main = new MainForm(services);
            main.Show();
            Wait(services.Notifications.RefreshAsync());
            Application.DoEvents();
            Assert.Equal(0, main.UnreadNotificationsForTests);
            Assert.Empty(main.OpenNotificationPopupForTests().ListForTests.Items);
            main.Close();
        });
    }

    [Fact]
    public void Bell_IsShownOnlyWithTheNotificationsPermission()
    {
        Run(services =>
        {
            var user = services.CurrentUser = services.Users.Create("no-bell", "1234", "كاشير", UserRoles.Cashier,
                allowedTabs: AppNavKeys.Pos, actingUserId: services.CurrentUser!.Id);
            using var main = new MainForm(services);
            main.Show();
            Application.DoEvents();
            var bell = Assert.Single(main.Controls.Find("notification_bell", true));
            var search = Assert.Single(main.Controls.Find("global_search", true));
            Assert.False(bell.Visible);
            Assert.True(search.Visible);
            Assert.Null(main.OpenNotificationPopupForTests());

            user.AllowedTabs = AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Notifications]);
            main.ReloadNavigationForCurrentUser();
            Assert.True(bell.Visible);
            Assert.False(bell.Bounds.IntersectsWith(search.Bounds));
            Assert.True(search.Right <= search.Parent!.Width);
            main.Close();
        });
    }

    [Fact]
    public void DesktopAlert_IsShownOnceWhileMinimized_AndClickRestoresAndNavigates()
    {
        Run(services =>
        {
            var toasts = new FakeToasts();
            services.DesktopAlerts.Attach(toasts);
            using var main = new MainForm(services);
            main.Show();
            Wait(services.Notifications.RefreshAsync());
            main.WindowState = FormWindowState.Minimized;
            Assert.Empty(toasts.Shown);

            Stock(services, "نافد", 0);
            WaitFor(() => toasts.Shown.Count == 1);
            Assert.Equal(FormWindowState.Minimized, main.WindowState);
            var alert = toasts.Shown[0];
            Assert.Equal(NotificationSeverity.Critical, alert.Severity);
            Wait(services.Notifications.RefreshAsync());
            Pump(300);
            Assert.Single(toasts.Shown);

            // Windows may call back on any thread.
            Task.Run(() => toasts.Click(alert.NotificationId));
            WaitFor(() => Flatten(main).OfType<InventoryControl>().Any());
            Assert.NotEqual(FormWindowState.Minimized, main.WindowState);
            WaitFor(() => main.UnreadNotificationsForTests == 0);

            main.Close();
            Assert.True(toasts.Cleared > 0);
            Stock(services, "بعد الخروج", 0);
            Wait(services.Notifications.RefreshAsync());
            Pump(300);
            Assert.Single(toasts.Shown);
        });
    }

    [Fact]
    public void Sale_ThatEmptiesTheStock_AlertsAtOnce_AndOnlyOnce()
    {
        Run(services =>
        {
            var toasts = new FakeToasts();
            services.DesktopAlerts.Attach(toasts);
            var medicine = Stock(services, "سليم", 11);
            using var main = new MainForm(services);
            main.Show();
            Wait(services.Notifications.RefreshAsync());
            main.WindowState = FormWindowState.Minimized;
            Pump(500);
            toasts.Shown.Clear();

            // Refused sale: rolled back, so no alert.
            Assert.ThrowsAny<Exception>(() => { Sell(services, medicine, 500); });
            Pump(500);
            Assert.Empty(toasts.Shown);

            var clock = System.Diagnostics.Stopwatch.StartNew();
            Sell(services, medicine, 11);
            // The periodic check races with the one the sale started.
            var checks = Enumerable.Range(0, 10).Select(_ => services.Notifications.RefreshAsync()).ToArray();
            WaitFor(() => toasts.Shown.Any(a => a.Title.Contains("سليم")));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
            Wait(Task.WhenAll(checks));
            Wait(services.Notifications.RefreshAsync());
            Pump(500);
            Assert.Equal(NotificationSeverity.Critical, Assert.Single(toasts.Shown, a => a.Title.Contains("سليم")).Severity);
            main.Close();
        });
    }

    [Fact]
    public void HeldBackWarning_IsShownWhenTheIntervalEnds_WhileCriticalIsNotHeld()
    {
        Run(services =>
        {
            var toasts = new FakeToasts();
            using var notifier = new DesktopNotifier(services.Notifications, _ => DesktopAlertLevel.Important, TimeSpan.FromSeconds(3));
            notifier.Attach(toasts);
            notifier.Start(services.CurrentUser!.Id);
            Wait(services.Notifications.Start());

            Stock(services, "نافد أول", 0);
            WaitFor(() => toasts.Shown.Any(a => a.Title.Contains("نافد أول")));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Stock(services, "منخفض", 3);
            Stock(services, "نافد ثان", 0);
            WaitFor(() => toasts.Shown.Any(a => a.Title.Contains("نافد ثان")));
            Assert.DoesNotContain(toasts.Shown, a => a.Title.Contains("منخفض"));
            WaitFor(() => toasts.Shown.Any(a => a.Title.Contains("منخفض")));
            Assert.True(clock.Elapsed > TimeSpan.FromSeconds(2.5), $"{clock.Elapsed}");
            Pump(500);
            Assert.Single(toasts.Shown, a => a.Title.Contains("منخفض"));
        });
    }

    [Fact]
    public void DesktopAlert_WaitsForAnOpenDialog_BeforeChangingTheScreen()
    {
        Run(services =>
        {
            var toasts = new FakeToasts();
            services.DesktopAlerts.Attach(toasts);
            Stock(services, "نافد", 0);
            using var main = new MainForm(services);
            main.Show();
            WaitFor(() => toasts.Shown.Count == 1);

            using var dialog = new Form();
            dialog.Shown += (_, _) =>
            {
                toasts.Click(toasts.Shown[0].NotificationId);
                Pump(500);
                Assert.Empty(Flatten(main).OfType<InventoryControl>());
                dialog.Close();
            };
            dialog.ShowDialog(main);
            main.Activate();
            WaitFor(() => Flatten(main).OfType<InventoryControl>().Any());
            main.Close();
        });
    }

    [Fact]
    public void DesktopAlert_FailureOrBlockedByWindows_LeavesTheProgramWorking()
    {
        Run(services =>
        {
            var toasts = new FakeToasts { Blocked = "متوقفة" };
            services.DesktopAlerts.Attach(toasts);
            Stock(services, "أول", 0);
            using var main = new MainForm(services);
            main.Show();
            WaitFor(() => main.UnreadNotificationsForTests == 1);
            Pump(200);
            Assert.Empty(toasts.Shown);
            using (var center = new NotificationCenterForm(services))
            {
                center.Show();
                Wait(center.LoadTask);
                Assert.Contains(Flatten(center), c => c.Name == "desktop_alerts_problem");
            }

            // Allowed again: what was never shown is shown now, and a failing call changes nothing else.
            toasts.Blocked = null;
            toasts.Fails = true;
            Wait(services.Notifications.RefreshAsync());
            WaitFor(() => toasts.Attempts == 1);
            Stock(services, "ثان", 0);
            Wait(services.Notifications.RefreshAsync());
            WaitFor(() => main.UnreadNotificationsForTests == 2);
            main.Close();
        });
    }

    [Fact]
    public void ToastXml_ShowsSeverity_AndEscapesText()
    {
        var critical = System.Xml.Linq.XElement.Parse(WindowsToastPlatform.BuildXml(
            new DesktopAlert(NotificationSeverity.Critical, "A & <B>", "نص", "id-1"), urgent: true));
        var warning = System.Xml.Linq.XElement.Parse(WindowsToastPlatform.BuildXml(
            new DesktopAlert(NotificationSeverity.Warning, "ع", "نص", null), urgent: true));
        Assert.Equal("id-1", critical.Attribute("launch")!.Value);
        Assert.Equal("urgent", critical.Attribute("scenario")!.Value);
        Assert.Contains("حرج: A & <B>", critical.Value);
        Assert.Null(warning.Attribute("scenario"));
        Assert.Contains("تحذير", warning.Value);
        Assert.NotEqual(critical.Element("audio")!.ToString(), warning.Element("audio")!.ToString());
    }

    private static void Sell(AppServices services, Medicine medicine, int quantity) =>
        services.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = services.CurrentUser!.Id,
            PaidAmountMinor = 1000L * quantity,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = quantity, UnitPriceMinor = 1000 }]
        });

    private sealed class FakeToasts : IToastPlatform
    {
        private volatile int _attempts;
        public string? Blocked { get; set; }
        public bool Fails { get; set; }
        public int Attempts => _attempts;
        public int Cleared { get; private set; }
        public List<DesktopAlert> Shown { get; } = [];
        public string? Problem => Blocked;
        public event Action<string?>? Clicked;
        public void Show(DesktopAlert alert)
        {
            _attempts++;
            if (Fails)
                throw new InvalidOperationException("toast");
            Shown.Add(alert);
        }
        public void Clear() => Cleared++;
        public void Click(string? id) => Clicked?.Invoke(id);
        public void Dispose() { }
    }

    private static void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        WaitFor(() => DateTime.UtcNow >= end);
    }

    private static Medicine Stock(AppServices services, string name, int quantity)
    {
        var admin = services.Users.GetAll().First(u => u.Role == UserRoles.Admin).Id;
        var medicine = services.Medicines.Save(new Medicine { ArabicName = name, SalePriceMinor = 1000, ReorderLevel = 10 }, admin);
        var expiry = DateTime.Today.AddYears(2).ToString("yyyy-MM-dd");
        services.Settings.UpdateLastAutoBackupDate(DateTime.Today.ToString("yyyy-MM-dd"));
        services.Medicines.AddOrAdjustBatch(medicine.Id, "LOT", expiry, quantity == 0 ? 20 : quantity, 100, StockMovementTypes.Adjustment, null, admin);
        if (quantity == 0)
            services.Medicines.AddOrAdjustBatch(medicine.Id, "LOT", expiry, -20, 100, StockMovementTypes.Adjustment, null, admin);
        return medicine;
    }

    private static void Wait(Task task) => WaitFor(() => task.IsCompleted);

    private static void WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "انتهت مهلة انتظار تحديث الإشعارات.");
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.OfType<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_notifications_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار الإشعارات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
    }
}
