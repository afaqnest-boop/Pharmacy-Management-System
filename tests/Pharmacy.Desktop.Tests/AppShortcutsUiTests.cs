using System.Reflection;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>The same keys print, save, search and move through tables on every screen and window.</summary>
public sealed class AppShortcutsUiTests
{
    private const Keys Ctrl = Keys.Control;

    [Fact]
    public void EachScreen_GivesTheKeysToItsOwnButtons()
    {
        RunWithServices(demo: true, services =>
        {
            using var main = OpenMain(services);
            foreach (var (key, kind, caption) in new (string, ShortcutKind, string?)[]
                     {
                         (AppNavKeys.Customers, ShortcutKind.Print, "طباعة"), (AppNavKeys.Customers, ShortcutKind.New, "إضافة عميل"),
                         (AppNavKeys.Customers, ShortcutKind.Export, "تصدير CSV"), (AppNavKeys.Customers, ShortcutKind.Details, "عرض التفاصيل"),
                         (AppNavKeys.Customers, ShortcutKind.Edit, "تعديل"), (AppNavKeys.Customers, ShortcutKind.Save, null),
                         (AppNavKeys.Suppliers, ShortcutKind.Print, "طباعة"), (AppNavKeys.Suppliers, ShortcutKind.New, "إضافة مورد"),
                         (AppNavKeys.Inventory, ShortcutKind.Print, "طباعة"), (AppNavKeys.Inventory, ShortcutKind.New, "+ دواء جديد"),
                         (AppNavKeys.Cashbox, ShortcutKind.Print, "طباعة الكشف"), (AppNavKeys.Cashbox, ShortcutKind.Export, "تصدير CSV"),
                         (AppNavKeys.ReturnsLog, ShortcutKind.Print, "طباعة"), (AppNavKeys.SalesLog, ShortcutKind.NextPage, "التالي"),
                         (AppNavKeys.Reports, ShortcutKind.Print, "طباعة التقرير"), (AppNavKeys.Reports, ShortcutKind.Export, "تصدير جدول"),
                         (AppNavKeys.InventoryReports, ShortcutKind.Print, "طباعة التقرير"), (AppNavKeys.Accounting, ShortcutKind.Print, "طباعة التقرير"),
                         (AppNavKeys.Purchases, ShortcutKind.Save, "حفظ وتحديث المخزون"), (AppNavKeys.InventoryCount, ShortcutKind.Save, "حفظ المسودة"),
                         (AppNavKeys.Settings, ShortcutKind.Save, "حفظ الإعدادات"), (AppNavKeys.Users, ShortcutKind.New, "+ إضافة مستخدم جديد"),
                         (AppNavKeys.QuickReturn, ShortcutKind.Save, null), (AppNavKeys.DebtCollection, ShortcutKind.Save, null)
                     })
            {
                if (main.ActiveScreenForTests != key)
                    main.NavigateTo(key);
                Application.DoEvents();
                var found = AppShortcuts.Find(main.ScreenForTests, kind);
                Assert.True(caption == (found is null ? null : PopupStyle.Plain(found.Text).Trim()), $"{key} {kind}: {found?.Text}");
            }
        });
    }

    [Fact]
    public void List_IsSearchedWalkedAndPagedByKeyboard()
    {
        RunWithServices(demo: true, services =>
        {
            using var main = OpenMain(services);
            Assert.True(main.PressShortcutForTests(Keys.Alt | Keys.D6));
            Assert.Equal(AppNavKeys.Customers, main.ActiveScreenForTests);
            Application.DoEvents();
            var screen = main.ScreenForTests;
            var grid = (DataGridView)Field(screen, "_grid");

            Assert.True(main.PressShortcutForTests(Ctrl | Keys.F));
            Assert.True(((Control)Field(screen, "_txtSearch")).ContainsFocus);
            Assert.True(main.PressShortcutForTests(Ctrl | Keys.Down));
            Assert.True(grid.Focused);
            Assert.Equal(0, grid.CurrentCell!.RowIndex);

            var first = grid.Rows[0].Cells[1].Value;
            Assert.True(main.PressShortcutForTests(Ctrl | Keys.PageDown));
            Assert.NotEqual(first, grid.Rows[0].Cells[1].Value);
            Assert.Equal(0, grid.CurrentCell!.RowIndex);
            Assert.True(main.PressShortcutForTests(Ctrl | Keys.PageUp));
            Assert.Equal(first, grid.Rows[0].Cells[1].Value);

            Assert.True(main.PressShortcutForTests(Keys.F5));
            Assert.Contains("تم تحديث", main.StatusTextForTests);
            Assert.True(main.PressShortcutForTests(Ctrl | Keys.S));
            Assert.Contains("غير متاح", main.StatusTextForTests);
            // Nothing is being looked at in a table, so Enter stays an ordinary key.
            ((Control)Field(screen, "_txtSearch")).Focus();
            Assert.False(main.PressShortcutForTests(Keys.Enter));
        });
    }

    [Fact]
    public void Enter_OpensTheSelectedRow_AndTabsTurn()
    {
        RunWithServices(demo: true, services =>
        {
            using var main = OpenMain(services);
            main.NavigateTo(AppNavKeys.Customers);
            Application.DoEvents();
            main.PressShortcutForTests(Ctrl | Keys.Down);
            Application.DoEvents();
            Form? opened = null;
            using (var timer = new System.Windows.Forms.Timer { Interval = 100 })
            {
                timer.Tick += (_, _) =>
                {
                    if (Application.OpenForms.OfType<CustomerAccountForm>().FirstOrDefault() is not { } form)
                        return;
                    timer.Stop();
                    opened = form;
                    form.Close();
                };
                timer.Start();
                Assert.True(main.PressShortcutForTests(Keys.Enter));
            }
            Assert.NotNull(opened);

            main.NavigateTo(AppNavKeys.Purchases);
            Application.DoEvents();
            var tabs = Flatten(main.ScreenForTests).OfType<PharmacyTabHost>().First();
            tabs.SelectPage(0);
            // Refreshing now would clear the invoice being typed.
            main.PressShortcutForTests(Keys.F5);
            Assert.Contains("لم يُحدَّث", main.StatusTextForTests);
            Assert.True(main.PressShortcutForTests(Ctrl | Keys.Tab));
            Assert.Equal(1, tabs.SelectedPage);
            Assert.True(main.PressShortcutForTests(Ctrl | Keys.Shift | Keys.Tab));
            Assert.Equal(0, tabs.SelectedPage);
        });
    }

    [Fact]
    public void Screens_WithoutPermission_StayClosed()
    {
        RunWithServices(demo: true, services =>
        {
            var cashier = services.Users.GetAll().First(u => !Pharmacy.Core.Security.AccessPolicy.CanOpen(u, AppNavKeys.Accounting));
            services.CurrentUser = cashier;
            using var main = OpenMain(services);
            var before = main.ActiveScreenForTests;
            main.PressShortcutForTests(Keys.Alt | Keys.D0);
            Assert.Equal(before, main.ActiveScreenForTests);
        });
    }

    [Fact]
    public void CtrlS_InWindows_SavesOnlyWhereEnterMay()
    {
        RunWithServices(demo: false, services =>
        {
            services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
            {
                CountedCashMinor = 100_000, ActingUserId = services.RequireUserId(), ClientRequestId = Guid.NewGuid().ToString("D")
            });
            using (var count = new CashCountForm(services, dayClose: false))
            {
                ShowOff(count);
                Assert.True(AppShortcuts.HandleWindow(count, Ctrl | Keys.S));
                var saved = count.LastCount;
                Assert.NotNull(saved);
                AppShortcuts.HandleWindow(count, Ctrl | Keys.S);
                Assert.Same(saved, count.LastCount);
            }
            using (var close = new CashCountForm(services, dayClose: true))
            {
                ShowOff(close);
                Assert.False(AppShortcuts.HandleWindow(close, Ctrl | Keys.S));
                Assert.Null(close.LastCount);
            }

            var times = 0;
            using var fields = new FieldsForm("تجربة", "حفظ", () => times++);
            fields.AddText("الاسم");
            ShowOff(fields);
            Assert.True(AppShortcuts.HandleWindow(fields, Ctrl | Keys.S));
            // Holding the keys down saves once.
            Assert.True(AppShortcuts.HandleWindow(fields, Ctrl | Keys.S, repeated: true));
            Assert.Equal(1, times);

            // A question from outside the program is never answered by a shortcut.
            using var question = new Form();
            var yes = new KryptonButton { Text = "حفظ" };
            yes.Click += (_, _) => times++;
            question.Controls.Add(yes);
            question.AcceptButton = yes;
            ShowOff(question);
            Assert.False(AppShortcuts.HandleWindow(question, Ctrl | Keys.S));
            Assert.Equal(1, times);
        });
    }

    [Fact]
    public void EveryTable_Copies_AndF1ListsTheKeys()
    {
        RunSta(() =>
        {
            using var host = new Form();
            var grid = new KryptonDataGridView();
            AppTheme.StyleDataGrid(grid);
            host.Controls.Add(grid);
            ShowOff(host);
            grid.Columns.Add("A", "الاسم");
            grid.Rows.Add("بنادول");
            grid.Focus();
            Assert.NotNull(grid.ContextMenuStrip);
            var menu = grid.ContextMenuStrip;
            var copied = new List<string>();
            var write = GridCopyHelper.WriteClipboard;
            GridCopyHelper.WriteClipboard = copied.Add;
            try
            {
                grid.CurrentCell = grid.Rows[0].Cells[0];
                typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(grid, [new KeyEventArgs(Ctrl | Keys.C)]);
            }
            finally { GridCopyHelper.WriteClipboard = write; }
            // Once: a second helper on the same table would copy twice.
            Assert.Equal(["بنادول"], copied);
            Assert.Same(menu, grid.ContextMenuStrip);

            using var help = new ShortcutsForm();
            ShowOff(help);
            var list = Flatten(help).OfType<DataGridView>().Single();
            Assert.Equal(AppShortcuts.All.Length, list.Rows.Count);
            Assert.Equal(AppShortcuts.All.Length, AppShortcuts.All.Select(s => (s.Group == "نقطة البيع", s.Keys)).Distinct().Count());

            var opened = 0;
            ShortcutsForm.OpenForTests = () => opened++;
            try
            {
                using var window = new FieldsForm("تجربة", "حفظ", () => { });
                ShowOff(window);
                Assert.True(AppShortcuts.HandleWindow(window, Keys.F1));
                Assert.Equal(1, opened);
            }
            finally { ShortcutsForm.OpenForTests = null; }
        });
    }

    private static MainForm OpenMain(AppServices services)
    {
        var main = new MainForm(services) { StartPosition = FormStartPosition.Manual, Location = new Point(-2600, 0), Size = new Size(1366, 768) };
        main.Show();
        Application.DoEvents();
        return main;
    }

    private static object Field(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void ShowOff(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-2600, 0);
        form.Show();
        Application.DoEvents();
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Assert.True(failure is null, failure?.ToString());
    }

    private static void RunWithServices(bool demo, Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_shortcuts_{Guid.NewGuid():N}.db");
        RunSta(() =>
        {
            if (demo)
                DemoSeedService.Run(dbPath);
            using var services = new AppServices(dbPath);
            services.CurrentUser = services.Users.Authenticate("admin", "1234");
            body(services);
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
    }
}
