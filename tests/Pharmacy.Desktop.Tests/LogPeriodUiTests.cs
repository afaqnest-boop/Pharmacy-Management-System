using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>Every log has from–to dates without a time, and prints; the reports keep the time beside the date.</summary>
public sealed class LogPeriodUiTests
{
    [Fact]
    public void Logs_HaveDatesAndPrinting_AndNothingIsCut() => Run(services =>
    {
        var customer = services.Customers.Search("").First(c => services.CustomerAccounts.GetAccount(c.Id).Payments.Count > 0);
        var supplier = services.Suppliers.GetAll().First(s => services.SupplierAccounts.GetAccount(s.Id).Purchases.Count > 0);
        var sessions = new InventoryCountControl(services);
        var logs = new (string Name, Func<Control> Create, string Print, bool Time)[]
        {
            ("cashbox", () => new CashboxControl(services), "طباعة الكشف", false),
            ("shortages", () => new SaleShortagesControl(services), "طباعة", false),
            ("sales", () => new SalesHistoryPanel(services) { Dock = DockStyle.Fill }, "طباعة السجل", false),
            ("returns", () => new ReturnsLogControl(services), "طباعة", false),
            ("purchases", () => new PurchaseLogPanel(services), "طباعة السجل", false),
            ("counts", () => sessions, "طباعة", false),
            ("customer", () => new CustomerAccountForm(services, customer.Id), "طباعة السجل", false),
            ("supplier", () => new SupplierAccountForm(services, supplier.Id), "طباعة السجل", false),
            ("notifications", () => new NotificationCenterForm(services), "طباعة السجل", false),
            ("activity", () => new UserActivityForm(services), "طباعة", false),
            ("reports", () => new ReportsControl(services) { Dock = DockStyle.Fill }, "طباعة التقرير", true),
            ("accounting", () => new AccountingControl(services), "طباعة التقرير", true),
        };
        foreach (var (name, create, print, time) in logs)
        {
            using var control = create();
            using var host = control as Form ?? new Form { Width = 1150, Height = 780 };
            if (control != host)
                host.Controls.Add(control);
            AppTheme.PolishText(host);
            host.Show();
            (control as IRefreshableScreen)?.RefreshData();
            (control as PurchaseLogPanel)?.Reload();
            for (var i = 0; i < 20; i++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Snap(host, name);

            var all = Flatten(host).ToList();
            var fields = all.OfType<WesternEntryField>().Where(f => f.Visible).ToList();
            Assert.True(fields.OfType<WesternDateField>().Count() >= 2, name);
            Assert.Equal(time, fields.OfType<WesternTimeField>().Any());
            foreach (var field in fields)
            {
                Assert.True(field.Width >= field.RequiredWidth, $"{name}: {field.Width} < {field.RequiredWidth}");
                Assert.True(field.Height >= field.Font.Height + 8, name);
                AssertInside(field, name);
            }
            var button = all.OfType<KryptonButton>().First(b => b.Text == print && b.Visible);
            AssertInside(button, name);
            host.Close();
        }
    });

    [Fact]
    public void ChosenDates_LimitTheCashbox_AndSalesPrintEveryMatchingInvoice() => Run(services =>
    {
        using var host = new Form { Width = 1200, Height = 800 };
        var cashbox = new CashboxControl(services);
        host.Controls.Add(cashbox);
        host.Show();
        cashbox.RefreshData();
        var before = cashbox.StatementSummaryForTests;
        cashbox.PeriodForTests.Choose(DateTime.Today.AddYears(-20), DateTime.Today.AddYears(-20));
        Assert.NotEqual(before, cashbox.StatementSummaryForTests);
        // Coming back to the screen keeps the chosen dates.
        cashbox.RefreshData();
        Assert.True(cashbox.PeriodForTests.IsCustom);
        cashbox.PeriodForTests.Reset();
        Assert.Equal(before, cashbox.StatementSummaryForTests);

        var log = new SalesHistoryPanel(services) { Dock = DockStyle.Fill };
        host.Controls.Add(log);
        log.RefreshData();
        Assert.True(log.TotalCount > SalesHistoryPanel.PageSize);
        var table = log.BuildLogTable();
        Assert.Equal(log.TotalCount, table.Rows.Count);
        Assert.Equal(table.Rows.Count, table.Rows.Select(r => r[0]).Distinct().Count());
        Assert.All(table.Rows, r => Assert.Equal(table.Columns.Count, r.Count));

        // Sorting covers every page and the printed log, by amount and not by its text.
        static decimal Amount(string cell) => decimal.Parse(System.Text.RegularExpressions.Regex.Match(cell, @"\d[\d,]*(\.\d+)?").Value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture);
        var net = table.Columns.ToList().FindIndex(c => c.Header == "الصافي");
        log.GoToPage(1);
        log.ClickColumnForTests("Net");
        Assert.Equal(0, log.PageIndex);
        var printed = log.BuildLogTable();
        var amounts = printed.Rows.Select(r => Amount(r[net])).ToList();
        Assert.Equal(amounts.OrderDescending(), amounts);
        Assert.True(amounts[0] > amounts[^1]);
        Assert.Equal(printed.Rows.Take(log.RowCount).Select(r => r[0]), log.CellsForTests("Inv"));
        Assert.Contains("فرز: الصافي", printed.Subtitle);
        log.ClickColumnForTests("Net");
        Assert.Equal(amounts.Order().Take(log.RowCount), log.CellsForTests("Net").Select(Amount));
    });

    [Fact]
    public void PurchaseLog_SortsEveryPage_ByNameAndByAmount_NotByItsText() => Run(services =>
    {
        var id = services.RequireUserId();
        var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء الفرز", SalePriceMinor = 100 }, id);
        void Receive(string supplier, long cost, string? currency = null, decimal rate = 0) => services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = services.Suppliers.Save(new Supplier { Name = supplier }, id).Id, SupplierInvoiceRef = "SORT", RecordedByUserId = id, CurrencyCode = currency, ExchangeRate = rate,
            Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = supplier, ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), Quantity = 1, UnitCostMinor = cost }]
        });
        Receive("باء", 90_000);
        Receive("ألف", 1_000_000);
        Receive("تاء", 10_000, "$", 500);

        using var log = new PurchaseLogPanel(services);
        log.SetPeriod(DateTime.Today, DateTime.Today);
        log.SearchForTests("SORT");
        log.ClickColumnForTests("Supplier");
        Assert.Equal(["ألف", "باء", "تاء"], log.CellsForTests("Supplier"));
        log.ClickColumnForTests("Supplier");
        Assert.Equal(["تاء", "باء", "ألف"], log.CellsForTests("Supplier"));
        // 100 $ is worth 50,000, more than both amounts in the base currency.
        log.ClickColumnForTests("Total");
        Assert.Equal(["تاء", "ألف", "باء"], log.CellsForTests("Supplier"));
        log.ClickColumnForTests("Remaining");
        log.ClickColumnForTests("Remaining");
        Assert.Equal(["باء", "ألف", "تاء"], log.CellsForTests("Supplier"));
    });

    private static void AssertInside(Control control, string name)
    {
        for (var parent = control.Parent; parent is not null and not Form; parent = parent.Parent)
        {
            var bounds = parent.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            Assert.True(bounds.Left >= 0 && bounds.Right <= parent.ClientSize.Width, $"{name}: {control.Text} {bounds} in {parent.GetType().Name} {parent.ClientSize}");
        }
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    /// <summary>Pictures for a person to look at; only when a folder is named.</summary>
    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, "log-" + name + ".png"));
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_log_period_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                DemoSeedService.Run(dbPath);
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.GetAll().First(u => u.Role == UserRoles.Admin);
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "انتهت مهلة اختبار السجلات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(dbPath + suffix); } catch (IOException) { }
    }
}
