using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Search;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class GlobalSearchUiTests
{
    // ── The search window ───────────────────────────────────────────────────

    [Fact]
    public void ShortcutOpensOneWindow_TypingListsResults_EnterOpensTheRecord()
    {
        Run(services =>
        {
            var medicine = Stock(services, "بنادول");
            Stock(services, "أموكسيسيلين");
            using var main = Show(services);
            main.NavigateTo(AppNavKeys.Pos);
            Assert.True(main.PressShortcutForTests(Keys.Control | Keys.K));
            var search = main.OpenSearchForTests();
            search.KeepOpenForTests = true;
            Assert.Same(search, main.OpenSearchForTests());
            Assert.NotEqual("", search.ListForTests.Message);

            search.TypeForTests("نادول");
            Assert.True(search.IsSearching);
            WaitFor(() => !search.IsSearching);
            Assert.Equal(medicine.Id, search.ListForTests.Selected?.Id);

            search.PressForTests(Keys.Enter);
            WaitFor(() => search.IsDisposed && main.ActiveScreenForTests == AppNavKeys.Inventory);
            WaitFor(() => ((InventoryControl)main.ScreenForTests).SelectedMedicineIdForTests == medicine.Id);
            main.Close();
        });
    }

    [Fact]
    public void Dashboard_ShowsTheSearchBoxAndFigures_ResultsReplaceThem_AndOpen()
    {
        Run(services =>
        {
            var medicine = Stock(services, "بنادول");
            using var main = Show(services);
            Assert.Equal(AppNavKeys.Dashboard, main.ActiveScreenForTests);
            var dashboard = Assert.IsType<DashboardControl>(main.ScreenForTests);
            var search = dashboard.Search;
            Assert.Equal(["sales", "shortages", "expiry"], dashboard.Cards.Select(c => c.Figure.Key));
            Assert.All(dashboard.Cards, c => Assert.True(c.Visible && c.Top >= search.BoxForTests.Bottom && dashboard.ClientRectangle.Contains(c.Bounds)));
            Assert.False(search.ResultsVisibleForTests);
            Assert.InRange(search.BoxForTests.Left + search.BoxForTests.Width / 2, search.Width / 2 - 1, search.Width / 2 + 1);

            // The shortcut stays on the page instead of opening the window.
            Assert.True(main.PressShortcutForTests(Keys.Control | Keys.K));
            Assert.Null(main.OpenSearchForTests());

            search.TypeForTests("نادول");
            Assert.True(search.ResultsVisibleForTests);
            Assert.All(dashboard.Cards, c => Assert.False(c.Visible));
            WaitFor(() => !search.IsSearching);
            Assert.Equal(medicine.Id, search.ListForTests.Selected?.Id);
            search.PressForTests(Keys.Escape);
            Assert.False(search.ResultsVisibleForTests);

            search.TypeForTests("نادول");
            search.PressForTests(Keys.Enter);
            WaitFor(() => main.ActiveScreenForTests == AppNavKeys.Inventory);
            WaitFor(() => ((InventoryControl)main.ScreenForTests).SelectedMedicineIdForTests == medicine.Id);

            main.NavigateTo(AppNavKeys.Dashboard);
            Assert.False(search.ResultsVisibleForTests);
            main.Close();
        });
    }

    [Fact]
    public void ArrowsMove_TabFilters_ClearAndEscapeWork()
    {
        Run(_ =>
        {
            var asked = new List<(string Text, string? Kind)>();
            using var form = new GlobalSearchForm((text, kind, _) =>
            {
                asked.Add((text, kind));
                return Task.FromResult(new GlobalSearchResponse(text, new[] { SearchKinds.Medicine, SearchKinds.Customer }
                    .Where(k => kind is null || k == kind)
                    .Select(k => new GlobalSearchGroup(GlobalSearchRules.Category(k), [Result(k, k + "1"), Result(k, k + "2")], kind is null)).ToList()));
            });
            form.KeepOpenForTests = true;
            form.Show();
            form.TypeForTests("نص");
            WaitFor(() => !form.IsSearching);
            var list = form.ListForTests;
            Assert.Equal(["الكل", "الأدوية", "العملاء"], form.FiltersForTests);
            Assert.Equal("med1", list.Selected?.Id);
            form.PressForTests(Keys.Up);
            Assert.Equal("med1", list.Selected?.Id);
            form.PressForTests(Keys.Down);
            Assert.Equal("med2", list.Selected?.Id);
            // The row that lists the rest of the category, then the next category.
            form.PressForTests(Keys.Down);
            Assert.Null(list.Selected);
            form.PressForTests(Keys.Down);
            Assert.Equal("cus1", list.Selected?.Id);
            form.PressForTests(Keys.Up);
            form.PressForTests(Keys.Enter);
            WaitFor(() => !form.IsSearching);
            Assert.Equal(SearchKinds.Medicine, form.CategoryForTests);
            Assert.Equal(["med1", "med2"], list.Results.Select(r => r.Id));

            form.PressForTests(Keys.Tab);
            WaitFor(() => !form.IsSearching);
            Assert.Equal(["cus1", "cus2"], list.Results.Select(r => r.Id));
            form.PressForTests(Keys.Tab);
            WaitFor(() => !form.IsSearching);
            Assert.Null(form.CategoryForTests);
            Assert.Equal([("نص", null), ("نص", SearchKinds.Medicine), ("نص", SearchKinds.Customer), ("نص", null)], asked);

            Assert.True(form.ClearVisibleForTests);
            form.ClearForTests();
            Assert.False(form.IsSearching);
            Assert.Empty(list.Results);
            Assert.Empty(form.FiltersForTests);
            form.PressForTests(Keys.Escape);
            WaitFor(() => form.IsDisposed);
        });
    }

    [Fact]
    public void FastTyping_SearchesOnce_AndALateAnswerNeverReplacesANewerOne()
    {
        Run(_ =>
        {
            var answers = new List<(string Text, TaskCompletionSource<GlobalSearchResponse> Answer, CancellationToken Token)>();
            using var form = new GlobalSearchForm((text, _, token) =>
            {
                // Ignores its token on purpose: a slow answer that arrives anyway.
                var answer = new TaskCompletionSource<GlobalSearchResponse>();
                answers.Add((text, answer, token));
                return answer.Task;
            });
            form.KeepOpenForTests = true;
            form.Show();
            foreach (var text in new[] { "بن", "بنا", "بناد" })
                form.TypeForTests(text);
            WaitFor(() => answers.Count == 1);
            Assert.Equal("بناد", answers[0].Text);

            form.TypeForTests("بنادول");
            Assert.True(answers[0].Token.IsCancellationRequested);
            WaitFor(() => answers.Count == 2);
            answers[1].Answer.SetResult(Response("new"));
            WaitFor(() => !form.IsSearching);
            answers[0].Answer.SetResult(Response("old"));
            Pump(100);
            Assert.Equal(["new"], form.ListForTests.Results.Select(r => r.Id));

            // Closing stops the search in progress and nothing is opened by its answer.
            var chosen = 0;
            form.ResultChosen += _ => chosen++;
            form.TypeForTests("آخر نص");
            form.PressForTests(Keys.Enter);
            WaitFor(() => answers.Count == 3);
            form.Close();
            Assert.True(answers[2].Token.IsCancellationRequested);
            answers[2].Answer.SetResult(Response("closed"));
            Pump(100);
            Assert.Equal(0, chosen);
        });
    }

    [Fact]
    public void EnterBeforeTheAnswer_OpensTheBestMatch_LikeAScanner()
    {
        Run(_ =>
        {
            using var form = new GlobalSearchForm(async (text, _, token) =>
            {
                await Task.Delay(50, token);
                return Response("scanned");
            });
            GlobalSearchResult? chosen = null;
            form.ResultChosen += result => chosen = result;
            form.KeepOpenForTests = true;
            form.Show();
            form.TypeForTests("6281234567890");
            form.PressForTests(Keys.Enter);
            WaitFor(() => chosen is not null);
            Assert.Equal("scanned", chosen!.Id);
        });
    }

    [Fact]
    public void NoResults_AndFailure_AreExplained_AndTheNextSearchWorks()
    {
        Run(_ =>
        {
            using var form = new GlobalSearchForm((text, _, _) => text switch
            {
                "خطأ" => Task.FromException<GlobalSearchResponse>(new InvalidOperationException("x")),
                "معطل" => Task.FromException<GlobalSearchResponse>(new UnauthorizedAccessException("x")),
                "فارغ" => Task.FromResult(GlobalSearchResponse.Empty),
                _ => Task.FromResult(Response("ok"))
            });
            form.KeepOpenForTests = true;
            form.Show();
            form.TypeForTests("فارغ");
            WaitFor(() => !form.IsSearching);
            Assert.Contains("فارغ", form.ListForTests.Message);
            form.TypeForTests("خطأ");
            WaitFor(() => !form.IsSearching);
            Assert.Contains("تعذر", form.ListForTests.Message);
            form.TypeForTests("معطل");
            WaitFor(() => !form.IsSearching);
            Assert.Equal("لا يمكنك استخدام البحث", form.ListForTests.Message);
            form.TypeForTests("سليم");
            WaitFor(() => !form.IsSearching);
            Assert.Equal("", form.ListForTests.Message);
            Assert.Single(form.ListForTests.Results);
        });
    }

    // ── Opening results ─────────────────────────────────────────────────────

    [Fact]
    public void Records_OpenOnTheirScreen_InTheirOwnWindow()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!.Id;
            var medicine = Stock(services, "بنادول");
            var customer = services.Customers.Save(new Customer { Name = "أحمد صالح" }, admin);
            var supplier = services.Suppliers.Save(new Supplier { Name = "شركة النور" }, admin);
            var purchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id, RecordedByUserId = admin,
                Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = "P1", ExpiryDate = Expiry, Quantity = 5, UnitCostMinor = 100 }]
            });
            var sale = services.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin, CustomerId = customer.Id, CustomerName = customer.Name, PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });
            var saleReturn = Text(services, $"""
                INSERT INTO SaleReturns (Id, SaleId, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc, RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor, RefundMethod)
                VALUES ('ret1', '{sale.Id}', 'RET-D01-2026-000901', 'q1', '2026-05-01T10:00:00.000Z', '2026-05-01T10:00:00.000Z', '{admin}', 'سبب', 100, 0, 100, 'Cash') RETURNING ReturnNumber;
                """);
            var entry = Text(services, "SELECT EntryNumber FROM JournalEntries WHERE SourceType = 'Sale' LIMIT 1;");
            using var main = Show(services);

            Assert.IsType<CustomerAccountForm>(OpenDialog(main, services, SearchKinds.Customer, "احمد"));
            Assert.Equal(AppNavKeys.Customers, main.ActiveScreenForTests);
            Assert.IsType<SupplierAccountForm>(OpenDialog(main, services, SearchKinds.Supplier, "النور"));
            Assert.Equal(AppNavKeys.Suppliers, main.ActiveScreenForTests);
            Assert.IsType<InvoiceDetailForm>(OpenDialog(main, services, SearchKinds.Sale, sale.InvoiceNumber));
            Assert.Equal(AppNavKeys.SalesLog, main.ActiveScreenForTests);
            Assert.IsType<PurchaseDetailForm>(OpenDialog(main, services, SearchKinds.Purchase, purchase.InvoiceNumber));
            Assert.Equal(AppNavKeys.Purchases, main.ActiveScreenForTests);
            Assert.IsType<ReturnsLogDetailForm>(OpenDialog(main, services, SearchKinds.Return, saleReturn));
            Assert.Equal(AppNavKeys.ReturnsLog, main.ActiveScreenForTests);
            Assert.IsType<CustomerAccountForm>(OpenDialog(main, services, SearchKinds.CustomerPayment, "احمد"));
            Assert.Equal("تفاصيل القيد", OpenDialog(main, services, SearchKinds.JournalEntry, entry).Text);
            Assert.Equal(AppNavKeys.Accounting, main.ActiveScreenForTests);
            main.Close();
        });
    }

    [Fact]
    public void Records_WithoutAWindow_AreSelectedOnTheirScreen()
    {
        Run(services =>
        {
            for (var i = 0; i < 60; i++)
                services.Medicines.Save(new Medicine { ArabicName = $"صنف {i:00}", SalePriceMinor = 100 }, services.CurrentUser!.Id);
            var medicine = Stock(services, "يي آخر القائمة");
            var user = services.Users.Create("sara", "1234", "سارة ناصر", UserRoles.Cashier, actingUserId: services.CurrentUser!.Id);
            using var main = Show(services);

            Open(main, services, SearchKinds.Medicine, "اخر القائمة");
            var inventory = Assert.IsType<InventoryControl>(main.ScreenForTests);
            Assert.Equal(medicine.Id, inventory.SelectedMedicineIdForTests);
            // A filter left on the screen must not hide the next result.
            inventory.SearchForTests("لا شيء");
            var batch = Open(main, services, SearchKinds.Batch, "LOTZ");
            Assert.Equal((medicine.Id, batch.Id), (inventory.SelectedMedicineIdForTests, inventory.SelectedBatchIdForTests));

            Open(main, services, SearchKinds.User, "سارة");
            Assert.Equal(user.Id, Assert.IsType<UsersControl>(main.ScreenForTests).SelectedUserIdForTests);

            var account = Open(main, services, SearchKinds.FinancialAccount, "1110");
            Assert.Equal(account.Id, Assert.IsType<AccountingControl>(main.ScreenForTests).SelectedAccountIdForTests);

            Open(main, services, SearchKinds.Report, "ميزان المراجعة");
            Assert.Equal(1, Assert.IsType<AccountingControl>(main.ScreenForTests).SelectedReportForTests);
            Open(main, services, SearchKinds.Report, "اعمار ديون");
            Assert.Equal(7, Assert.IsType<ReportsControl>(main.ScreenForTests).SelectedReportForTests);
            Open(main, services, SearchKinds.Screen, "الجرد");
            Assert.Equal(AppNavKeys.InventoryCount, main.ActiveScreenForTests);
            main.Close();
        });
    }

    [Fact]
    public void Cashier_StaysWithinTheirScreens()
    {
        Run(services =>
        {
            var medicine = Stock(services, "بنادول");
            var admin = services.CurrentUser!;
            services.CurrentUser = services.Users.Create("pos-only", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: admin.Id);
            using var main = Show(services);
            Open(main, services, SearchKinds.Medicine, "بنادول");
            Assert.Equal(services.Medicines.GetById(medicine.Id)!.Code, Assert.IsType<PosControl>(main.ScreenForTests).QuickSearchForTests);
            Assert.Empty(Find(services, "المحاسبة").Groups);
            Assert.Empty(Find(services, "ميزان المراجعة").Groups);

            // A result made for someone else does not open the screen either, and says why.
            var messages = new List<string>();
            main.SearchMessageForTests = messages.Add;
            main.OpenSearchResultForTests(Result(SearchKinds.Report, SearchCatalog.All.First(d => d.Kind == SearchKinds.Report).Id) with { Screen = AppNavKeys.Reports });
            Assert.Equal(AppNavKeys.Pos, main.ActiveScreenForTests);
            Assert.Equal([Pharmacy.Core.Security.AccessPolicy.DeniedMessage], messages);
            main.Close();
        });
    }

    [Fact]
    public void Catalog_EveryDestinationIsUniqueAndOpens()
    {
        Assert.Equal(SearchCatalog.All.Count, SearchCatalog.All.Select(d => d.Id).Distinct().Count());
        Run(services =>
        {
            using var main = Show(services);
            var pressed = new List<string>();
            var unavailable = new List<string>();
            main.SearchActionForTests = button => pressed.Add(button.Text);
            main.SearchMessageForTests = unavailable.Add;
            // «My shift» opens only for a cashier on shifts.
            foreach (var destination in SearchCatalog.All.Where(d => d.Screen != AppNavKeys.MyShift))
            {
                main.OpenSearchResultForTests(Result(destination.Kind, destination.Id) with { Screen = destination.Screen });
                Assert.Equal(destination.Screen, main.ActiveScreenForTests);
            }
            // The cashbox is set up only once, so that button alone may be off. A renamed button would show up here.
            Assert.All(unavailable, message => Assert.Contains("تهيئة الصندوق", message));
            Assert.Equal(SearchCatalog.All.Count(d => d.Button is not null), pressed.Count + unavailable.Count);
            main.Close();
        });
    }

    [Fact]
    public void Operations_AreFoundByEverydayWords_AndOpenTheirWindow()
    {
        Run(services =>
        {
            string First(string text) => Assert.Single(Find(services, text, SearchKinds.Action).Groups).Results[0].Title;
            Assert.Equal("أسعار الصرف", First("سعر الصرف"));
            Assert.Equal("سند قبض", First("سند قبض"));
            Assert.Equal("إضافة عميل", First("عميل جديد"));
            Assert.Equal("تنبيه الخصم", First("حد الخصم"));
            using var main = Show(services);
            OpenDialog(main, services, SearchKinds.Action, "عميل جديد");
            OpenDialog(main, services, SearchKinds.Action, "سعر الصرف");
            Assert.Equal(AppNavKeys.Accounting, main.ActiveScreenForTests);
            main.Close();
        });
    }

    [Fact]
    public void Operation_IsRefused_ForAUserWhoMayNotCarryItOut()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            services.CurrentUser = services.Users.Create("box", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Cashbox, actingUserId: admin.Id);
            using var main = Show(services);
            Assert.Empty(Find(services, "سند صرف", SearchKinds.Action).Groups);
            Assert.Empty(Find(services, "سعر الصرف", SearchKinds.Action).Groups);
            var messages = new List<string>();
            main.SearchMessageForTests = messages.Add;
            main.SearchActionForTests = _ => Assert.Fail("pressed");
            var payment = SearchCatalog.All.First(d => d.Title == "سند صرف");
            main.OpenSearchResultForTests(Result(SearchKinds.Action, payment.Id) with { Screen = payment.Screen });
            Assert.Equal([Pharmacy.Core.Security.AccessPolicy.DeniedMessage], messages);
            main.Close();
        });
    }

    [Fact]
    public void RecordGoneSinceTheSearch_IsExplained()
    {
        Run(services =>
        {
            using var main = Show(services);
            var messages = new List<string>();
            main.SearchMessageForTests = messages.Add;
            foreach (var (kind, screen) in new[] { (SearchKinds.Customer, AppNavKeys.Customers), (SearchKinds.Medicine, AppNavKeys.Inventory), (SearchKinds.Voucher, AppNavKeys.Cashbox) })
                main.OpenSearchResultForTests(Result(kind, "missing") with { Screen = screen });
            Assert.Equal(3, messages.Count);
            Assert.All(messages, m => Assert.Contains("لم يعد", m));
            main.Close();
        });
    }

    [Theory]
    [InlineData(1100)]
    [InlineData(1360)]
    public void HeaderEntry_IsForUsersWithoutTheDashboard_AndFitsBesideTheTitle(int width)
    {
        Run(services =>
        {
            using (var admin = Show(services))
            {
                Assert.False(Assert.Single(Flatten(admin).OfType<SearchEntry>()).Visible);
                admin.Close();
            }
            services.CurrentUser = services.Users.Create("pos-only", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: services.CurrentUser!.Id);
            using var main = Show(services);
            main.WindowState = FormWindowState.Normal;
            main.Width = width;
            Application.DoEvents();
            var entry = Assert.Single(Flatten(main).OfType<SearchEntry>());
            Assert.True(entry.Visible);
            Assert.True(entry.Right <= entry.Parent!.ClientSize.Width);
            foreach (var other in entry.Parent.Controls.Cast<Control>().Where(c => c != entry && c.Visible))
                Assert.False(entry.Bounds.IntersectsWith(other.Bounds), other.Name);
            main.Close();
        });
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static readonly string Expiry = DateTime.Today.AddYears(2).ToString("yyyy-MM-dd");

    private static GlobalSearchResult Result(string kind, string id) => new(kind, id, id, "", "", "", "", 0);

    private static GlobalSearchResponse Response(string id) =>
        new("", [new GlobalSearchGroup(GlobalSearchRules.Category(SearchKinds.Medicine), [Result(SearchKinds.Medicine, id)], false)]);

    private static MainForm Show(AppServices services)
    {
        // A test that expects a message collects it; any other fails instead of waiting for a click.
        var main = new MainForm(services) { SearchMessageForTests = message => throw new InvalidDataException(message) };
        main.Show();
        Application.DoEvents();
        return main;
    }

    private static GlobalSearchResponse Find(AppServices services, string text, string? kind = null) =>
        services.Search.SearchAsync(new(services.CurrentUser!.Id, text, kind)).GetAwaiter().GetResult();

    private static GlobalSearchResult Open(MainForm main, AppServices services, string kind, string text)
    {
        var result = Assert.Single(Find(services, text, kind).Groups).Results[0];
        main.OpenSearchResultForTests(result);
        return result;
    }

    /// <summary>The window that opened over the main one; it is closed again before returning.</summary>
    private static Form OpenDialog(MainForm main, AppServices services, string kind, string text)
    {
        Form? dialog = null;
        using var closer = new System.Windows.Forms.Timer { Interval = 50 };
        closer.Tick += (_, _) =>
        {
            dialog ??= Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal);
            dialog?.Close();
        };
        closer.Start();
        Open(main, services, kind, text);
        Assert.True(dialog is not null, $"{kind}: لم تُفتح نافذة.");
        return dialog!;
    }

    private static Medicine Stock(AppServices services, string name)
    {
        var admin = services.CurrentUser!.Id;
        var medicine = services.Medicines.Save(new Medicine { ArabicName = name, SalePriceMinor = 1000, ReorderLevel = 1 }, admin);
        services.Medicines.AddOrAdjustBatch(medicine.Id, "LOTZ", Expiry, 20, 100, StockMovementTypes.Adjustment, null, admin);
        return medicine;
    }

    private static string Text(AppServices services, string sql)
    {
        using var conn = services.ConnectionFactory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        WaitFor(() => DateTime.UtcNow >= end);
    }

    private static void WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "انتهت مهلة الانتظار.");
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.OfType<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_search_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            // The answer of a search comes back to this thread, as in the program.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(90)), "الاختبار لم ينتهِ.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(dbPath + suffix); } catch (IOException) { }
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
        if (failure is not null)
            throw new InvalidOperationException(failure.ToString(), failure);
    }
}
