using System.Collections;
using System.Reflection;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class SalesLogNavigationTests
{
    [Fact]
    public void SalesLog_IsDailyOpsTabAndMenuItem_ListsSales_AndKeepsPosCart()
    {
        Assert.Contains(AppNavKeys.SalesLog, AppNavKeys.DailyOpsKeys);
        Assert.Contains(AppNavKeys.SalesLog, AppNavKeys.CashierDefaults);
        Assert.Contains(AppNavKeys.SalesLog, AppNavKeys.AdminDefaults);
        Assert.Equal("sales-log", AppNavKeys.SalesLog);

        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء السجل",
                Barcode = "556677",
                SalePriceMinor = 500,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 500,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 500 }]
            });

            using var main = new MainForm(services)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                WindowState = FormWindowState.Normal,
                Size = new Size(1280, 800)
            };
            main.Show();
            Application.DoEvents();
            main.ToggleNavSectionForTests("التشغيل اليومي");
            Application.DoEvents();

            var posNav = NavItem(main, "nav_pos");
            var logNav = NavItem(main, "nav_sales-log");
            Assert.True(logNav.Visible);
            Assert.Equal("سجل المبيعات", logNav.Label);
            Assert.True(logNav.Top > posNav.Top);

            var menu = main.Controls.OfType<Control>().SelectMany(Flatten).OfType<MenuStrip>().Single(m => m.Name == "main_menu");
            var daily = menu.Items.OfType<ToolStripMenuItem>().First(i => i.DropDownItems.OfType<ToolStripMenuItem>().Any(x => (string?)x.Tag == AppNavKeys.Pos));
            Assert.Contains("التشغيل", daily.Text);
            Assert.Contains(daily.DropDownItems.OfType<ToolStripMenuItem>(), i => i.Text!.Contains("سجل المبيعات") && (string?)i.Tag == AppNavKeys.SalesLog);

            main.NavigateTo(AppNavKeys.Pos);
            Application.DoEvents();
            var pos = Single<PosControl>(main);
            Assert.DoesNotContain(Flatten(pos), c => c.Text == "سجل المبيعات");
            var quick = Flatten(pos).OfType<KryptonTextBox>().First(t => t.CueHint.CueHintText == "باركود أو اسم الدواء");
            quick.Text = "556677";
            typeof(PosControl).GetMethod("HandleQuickEnter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pos, null);
            Assert.Equal(1, CartCount(pos));

            main.NavigateTo(AppNavKeys.SalesLog);
            Application.DoEvents();
            var log = Single<SalesHistoryPanel>(main);
            Assert.True(log.Visible);
            Assert.Equal(1, log.RowCount);
            Assert.DoesNotContain(Flatten(log), c => c.Text == "إغلاق");

            main.NavigateTo(AppNavKeys.Pos);
            Application.DoEvents();
            Assert.Same(pos, Single<PosControl>(main));
            Assert.Equal(1, CartCount(pos));

            main.NavigateTo(AppNavKeys.Dashboard);
            Application.DoEvents();
            var dashboard = Single<DashboardControl>(main);
            Flatten(dashboard).OfType<KryptonButton>().Single(b => b.Text == "عرض السجل").PerformClick();
            Application.DoEvents();
            Assert.Same(log, Single<SalesHistoryPanel>(main));
            Assert.True(log.Visible);
            Assert.True(NavItem(main, "nav_sales-log").Active);

            main.NavigateTo(AppNavKeys.Pos);
            Application.DoEvents();
            Assert.Equal(1, CartCount(pos));
        });
    }

    [Fact]
    public void SalesLog_PagesTenRows_NewestFirst_AndGatesActionsOnSelection()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء الصفحات",
                Barcode = "998877",
                SalePriceMinor = 100,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                100, 50, StockMovementTypes.PurchaseIn, null, admin.Id);
            string? newest = null;
            for (var i = 0; i < 23; i++)
            {
                newest = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
                {
                    CashierUserId = admin.Id,
                    PaidAmountMinor = 100,
                    Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 100 }]
                }).InvoiceNumber;
            }

            using var host = new Form { Size = new Size(1200, 760), StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400) };
            var log = new SalesHistoryPanel(services) { Dock = DockStyle.Fill };
            host.Controls.Add(log);
            host.Show();
            log.RefreshData();
            Application.DoEvents();

            Assert.Equal(SalesHistoryPanel.PageSize, log.RowCount);
            Assert.Equal(23, log.TotalCount);
            Assert.Equal("عرض 1–10 من 23", log.PagerText);
            Assert.False(log.CanGoPrevious);
            Assert.True(log.CanGoNext);
            Assert.False(log.ActionsEnabled);
            var grid = Flatten(log).OfType<KryptonDataGridView>().Single();
            Assert.Equal(newest, grid.Rows[0].Cells[0].Value);

            log.SelectRow(0);
            Assert.True(log.ActionsEnabled);

            log.GoToPage(1);
            Assert.Equal(SalesHistoryPanel.PageSize, log.RowCount);
            Assert.Equal("عرض 11–20 من 23", log.PagerText);
            Assert.True(log.CanGoPrevious);
            Assert.True(log.CanGoNext);

            log.GoToPage(2);
            Assert.Equal(3, log.RowCount);
            Assert.Equal("عرض 21–23 من 23", log.PagerText);
            Assert.False(log.CanGoNext);
            Assert.False(log.ActionsEnabled);

            Flatten(log).OfType<KryptonTextBox>().Single().Text = "لا يوجد";
            log.Search();
            Assert.Equal(0, log.PageIndex);
            Assert.Equal(0, log.RowCount);
            Assert.True(log.EmptyStateVisible);
        });
    }

    [Fact]
    public void SalesLog_FirstOpen_ShowsOlderInvoices_WithVisibleDateCaptions_AndOutlineButtons()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء قديم",
                Barcode = "445566",
                SalePriceMinor = 100,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 50, StockMovementTypes.PurchaseIn, null, admin.Id);
            foreach (var daysAgo in new[] { 40, 20 })
            {
                services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
                {
                    CashierUserId = admin.Id,
                    PaidAmountMinor = 100,
                    SaleDateUtcOverride = DateTime.UtcNow.Date.AddDays(-daysAgo).AddHours(10),
                    Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 100 }]
                });
            }

            using var host = new Form { Size = new Size(1280, 760), StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400) };
            var log = new SalesHistoryPanel(services) { Dock = DockStyle.Fill };
            host.Controls.Add(log);
            AppTheme.PolishText(log);
            host.Show();
            log.RefreshData();
            Application.DoEvents();

            Assert.Equal(2, log.RowCount);
            Assert.False(log.EmptyStateVisible);

            foreach (var name in new[] { "caption_من", "caption_إلى" })
            {
                var caption = Flatten(log).OfType<Label>().Single(l => l.Name == name);
                Assert.True(caption.Visible);
                Assert.True(caption.Width >= caption.PreferredWidth, name);
                Assert.True(caption.Right <= caption.Parent!.ClientSize.Width && caption.Left >= 0, name);
            }

            var dates = Flatten(log).OfType<WesternDateField>().ToList();
            Assert.Equal(2, dates.Count);
            foreach (var date in dates)
            {
                Assert.Matches(@"^\d{4}/\d{2}/\d{2}$", date.DisplayText);
                Assert.All(date.DisplayText.Where(char.IsDigit), c => Assert.InRange(c, '0', '9'));
                Assert.True(date.Width >= date.RequiredWidth, $"{date.Width} < {date.RequiredWidth}");
            }
            Assert.Equal(DateTime.Today.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture),
                dates.Select(d => d.DisplayText).Max());

            var keyPress = typeof(WesternDateField).GetMethod("OnKeyPress", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void Type(WesternDateField field, string text)
            {
                foreach (var ch in text)
                    keyPress.Invoke(field, [new KeyPressEventArgs(ch)]);
            }
            var typed = dates[0];
            Type(typed, "20250307");
            Assert.True(typed.IsEditing);
            Assert.True(typed.CommitEdit());
            Assert.Equal("2025/03/07", typed.DisplayText);
            Type(typed, "٢٠٢٤/١/٩");
            Assert.True(typed.CommitEdit());
            Assert.Equal(new DateTime(2024, 1, 9), typed.Value);
            Type(typed, "7528/52/22");
            Assert.False(typed.CommitEdit());
            Assert.Equal("2024/01/09", typed.DisplayText);

            Assert.Null(WesternDateField.TryAppend("2026/1", '3'));
            Assert.Null(WesternDateField.TryAppend("2026/0", '0'));
            Assert.Equal("2026/04", WesternDateField.TryAppend("2026/", '4'));
            Assert.Null(WesternDateField.TryAppend("2026/02/2", '9'));
            Assert.Equal("2024/02/29", WesternDateField.TryAppend("2024/02/2", '9'));
            Assert.Equal("2026/02/03", WesternDateField.TryAppend("2026/02/", '3'));
            Assert.Null(WesternDateField.TryAppend("2026/04/3", '1'));
            Assert.Null(WesternDateField.TryAppend("2026/01/0", '0'));
            Assert.Null(WesternDateField.TryAppend("", '7'));
            Assert.Null(WesternDateField.TryAppend("18", '9'));
            Assert.Null(WesternDateField.TryAppend("202", '/'));
            Type(typed, "2026/13");
            Assert.False(typed.CommitEdit());
            Assert.Equal(new DateTime(2024, 1, 9), typed.Value);
            Type(typed, "abc");
            Assert.False(typed.CommitEdit());
            Assert.Equal(new DateTime(2024, 1, 9), typed.Value);
            Type(typed, "1999");
            typeof(WesternDateField).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(typed, [new KeyEventArgs(Keys.Escape)]);
            Assert.False(typed.IsEditing);
            Assert.Equal(new DateTime(2024, 1, 9), typed.Value);

            var show = typeof(WesternDateField).GetMethod("ShowCalendar", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var dropField = typeof(WesternDateField).GetField("_dropDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (var i = 0; i < 3; i++)
            {
                show.Invoke(dates[0], null);
                Application.DoEvents();
                (dropField.GetValue(dates[0]) as ToolStripDropDown)?.Close();
                Application.DoEvents();
            }
            show.Invoke(dates[0], null);
            show.Invoke(dates[0], null);
            Application.DoEvents();
            (dropField.GetValue(dates[0]) as ToolStripDropDown)?.Close();
            Application.DoEvents();

            var buttons = Flatten(log).OfType<KryptonButton>().ToDictionary(b => b.Text);
            var all = new[] { "بحث", "تفاصيل", "إعادة طباعة", "السابق", "التالي" }.Select(t => buttons[t]).ToList();
            Assert.Single(all.Select(b => b.Height).Distinct());
            Assert.All(all, b => Assert.Equal(8, b.StateCommon.Border.Rounding));
            Assert.All(all, b => Assert.Equal(1, b.StateCommon.Border.Width));
            Assert.Single(all.Select(b => b.StateCommon.Content.ShortText.Font!.Size).Distinct());
            Assert.Single(all.Skip(1).Select(b => b.StateDisabled.Back.Color1).Distinct());
            Assert.False(buttons.ContainsKey("إلغاء الفاتورة"));
            Assert.Equal(buttons["تفاصيل"].Width, buttons["إعادة طباعة"].Width);
            Assert.Equal(buttons["السابق"].Width, buttons["التالي"].Width);
            Assert.Single(new[] { buttons["تفاصيل"], buttons["إعادة طباعة"] }
                .Select(b => b.PointToScreen(Point.Empty).Y).Distinct());

            var details = buttons["تفاصيل"];
            Assert.NotEqual(AppTheme.Primary, details.StateCommon.Back.Color1);
            Assert.Equal(AppTheme.TextPrimary, details.StateCommon.Content.ShortText.Color1);
        });
    }

    private static int CartCount(PosControl pos) =>
        ((ICollection)typeof(PosControl).GetField("_cart", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pos)!).Count;

    private static T Single<T>(Control root) where T : Control =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<T>().Single();

    private static SidebarNavItem NavItem(Control root, string name) =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<SidebarNavItem>().First(item => item.Name == name);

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
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_sales_log_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار سجل المبيعات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix); }
            catch (IOException) { }
        }
    }
}
