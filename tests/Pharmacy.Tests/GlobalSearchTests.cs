using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Search;
using Pharmacy.Core.Security;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class GlobalSearchTests
{
    // ── Text matching ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("أحمد", "احمد")]
    [InlineData("إبراهيم آدم ٱلله", "ابراهيم ادم الله")]
    [InlineData("فاطمة", "فاطمه")]
    [InlineData("مصطفى", "مصطفي")]
    [InlineData("مُحَمَّد", "محمد")]
    [InlineData("بنــــادول", "بنادول")]
    [InlineData("عبد الله", "عبدالله")]
    [InlineData("٠١٢٣ ۴۵۶", "0123 456")]
    [InlineData("PANADOL Extra", "panadol extra")]
    [InlineData("INV-D01-2026-000024", "inv d01 2026 000024")]
    [InlineData("+967 777-123", "967 777 123")]
    public void Normalize_GivesOneSpelling_AndSqlAgrees(string text, string expected)
    {
        Assert.Equal(expected, SearchText.Normalize(text));
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT " + SearchText.SqlDocument(["@A", "@B"]);
        cmd.Parameters.AddWithValue("@A", text);
        cmd.Parameters.AddWithValue("@B", "ثانٍ");
        Assert.Equal(SearchText.Document(text, "ثانٍ").Trim(), cmd.ExecuteScalar()!.ToString()!.Trim());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("ا")]
    [InlineData("\"'*()-")]
    [InlineData("\0")]
    public async Task TooLittleText_FindsNothing(string? text)
    {
        using var fx = new TestDatabaseFixture();
        Assert.Empty((await Search(fx, text ?? "")).Groups);
    }

    [Theory]
    [InlineData("\" OR Kind : \"usr")]
    [InlineData("a* NEAR(b)")]
    [InlineData("'; DROP TABLE Sales; --")]
    [InlineData("AND OR NOT")]
    public async Task SpecialCharacters_AreText_NotQuerySyntax(string text)
    {
        using var fx = new TestDatabaseFixture();
        Assert.Empty((await Search(fx, text)).Groups);
        Assert.Equal(0L, Scalar(fx, "SELECT COUNT(*) FROM Sales;"));
    }

    // ── Finding ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("بنادول")]
    [InlineData("نادو")]
    [InlineData("البنادول")]
    [InlineData("بنادول اكسترا")]
    [InlineData("اكسترا بنادول")]
    [InlineData("panadol")]
    [InlineData("PARACET")]
    [InlineData("6281234567890")]
    [InlineData("34567")]
    [InlineData("٦٢٨١٢٣٤")]
    [InlineData("M-00001")]
    [InlineData("m1")]
    [InlineData("500mg")]
    public async Task Medicine_IsFoundByAnyPartOfItsNamesOrCodes(string text)
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Panadol(fx);
        fx.SaveMedicine(new Medicine { ArabicName = "أموكسيسيلين", ScientificName = "Amoxicillin", Barcode = "999", SalePriceMinor = 100 });
        var found = Assert.Single(Group(await Search(fx, text), SearchKinds.Medicine).Results);
        Assert.Equal(medicine.Id, found.Id);
        Assert.Equal(AppNavKeys.Inventory, found.Screen);
    }

    [Theory]
    [InlineData("احمد")]
    [InlineData("أحمد صالح")]
    [InlineData("صالح احمد")]
    [InlineData("777123456")]
    [InlineData("777-123")]
    [InlineData("3456")]
    [InlineData("C1")]
    public async Task Customer_IsFoundByNamePhoneOrCode_WithDebt(string text)
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "أحمد صالح", Phone = "777-123-456", OpeningDebtMinor = 5000 });
        fx.SaveCustomer(new Customer { Name = "خالد", Phone = "711000999" });
        Assert.Equal("C-00001", customer.Code);
        var found = Assert.Single(Group(await Search(fx, text), SearchKinds.Customer).Results);
        Assert.Equal(customer.Id, found.Id);
        Assert.Equal("عليه مستحقات", found.Status);
        Assert.Contains("50.00", found.Details);
        Assert.Equal(customer.Code, found.Identifier);
    }

    [Fact]
    public async Task EveryCategory_IsFoundByItsNumberOrName()
    {
        using var fx = new TestDatabaseFixture();
        var world = new World(fx);
        foreach (var (kind, text, id) in world.Samples)
        {
            var found = Group(await Search(fx, text), kind).Results;
            Assert.True(found[0].Id == id, $"{kind}: {text}");
            Assert.NotEqual("", found[0].Title);
            Assert.NotEqual("", found[0].Screen);
        }
        Assert.Equal(
            GlobalSearchRules.Categories.Select(c => c.Kind).Where(k => k is not (SearchKinds.Screen or SearchKinds.Report or SearchKinds.Action)).Order(),
            world.Samples.Select(s => s.Kind).Distinct().Order());
    }

    [Fact]
    public async Task RelatedRecords_FollowTheirParty_AndMedicine()
    {
        using var fx = new TestDatabaseFixture();
        var world = new World(fx);
        var bySupplier = await Search(fx, "شركة النور");
        Assert.Equal(world.PurchaseId, Assert.Single(Group(bySupplier, SearchKinds.Purchase).Results).Id);
        var byMedicine = await Search(fx, "بنادول");
        var purchase = Assert.Single(Group(byMedicine, SearchKinds.Purchase).Results);
        Assert.Equal(world.PurchaseId, purchase.Id);
        Assert.Contains("بنادول", purchase.Details);
        Assert.Equal(world.SaleId, Assert.Single(Group(byMedicine, SearchKinds.Sale).Results).Id);
        Assert.NotEmpty(Group(byMedicine, SearchKinds.Batch).Results);
        // Renamed since: the invoice still belongs to the customer.
        Exec(fx, $"UPDATE Customers SET Name = 'اسم جديد' WHERE Id = '{world.CustomerId}';");
        Assert.Equal(world.SaleId, Assert.Single(Group(await Search(fx, "اسم جديد"), SearchKinds.Sale).Results).Id);
    }

    [Fact]
    public async Task Unrelated_IsNotReturned()
    {
        using var fx = new TestDatabaseFixture();
        _ = new World(fx);
        Assert.Empty((await Search(fx, "قرطاسية")).Groups);
        Assert.Empty((await Search(fx, "بنادول قرطاسية")).Groups);
    }

    // ── Ranking and limits ──────────────────────────────────────────────────

    [Fact]
    public async Task Ranking_ExactThenStartThenWordThenInside()
    {
        using var fx = new TestDatabaseFixture();
        // Saved from the loosest to the closest and back, so neither age nor order of saving explains the result.
        var inside = fx.SaveCustomer(new Customer { Name = "ابوعمر" });
        var exact = fx.SaveCustomer(new Customer { Name = "عمر" });
        var start = fx.SaveCustomer(new Customer { Name = "عمر سعيد" });
        var word = fx.SaveCustomer(new Customer { Name = "سالم عمر" });
        var found = Group(await Search(fx, "عُمَر"), SearchKinds.Customer).Results;
        Assert.Equal([exact.Id, start.Id, word.Id, inside.Id], found.Select(r => r.Id));
        Assert.Equal([0, 1, 2, 3], found.Select(r => r.Tier));
    }

    [Fact]
    public async Task Ranking_IsTheSameWhenThereAreMoreMatchesThanFit()
    {
        using var fx = new TestDatabaseFixture();
        var exact = fx.SaveCustomer(new Customer { Name = "عمر" });
        var start = fx.SaveCustomer(new Customer { Name = "عمر سعيد" });
        for (var i = 0; i < 12; i++)
            fx.SaveCustomer(new Customer { Name = "ابوعمر " + (char)('ا' + i) + "س" });
        var group = Group(await Search(fx, "عمر"), SearchKinds.Customer);
        Assert.Equal(GlobalSearchRules.InitialPerCategory, group.Results.Count);
        Assert.True(group.HasMore);
        Assert.Equal([exact.Id, start.Id], group.Results.Take(2).Select(r => r.Id));
        Assert.All(group.Results.Skip(2), r => Assert.Equal(3, r.Tier));

        var filtered = await Search(fx, "عمر", kind: SearchKinds.Customer);
        Assert.Equal(14, Assert.Single(filtered.Groups).Results.Count);
        Assert.False(filtered.Groups[0].HasMore);
        Assert.Equal(14, filtered.Groups[0].Results.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public async Task Groups_PutTheClosestCategoryFirst_AndFilterReturnsOnlyOne()
    {
        using var fx = new TestDatabaseFixture();
        fx.SaveMedicine(new Medicine { ArabicName = "شراب النور للأطفال", SalePriceMinor = 100 });
        fx.SaveSupplier(new Supplier { Name = "النور" });
        var all = await Search(fx, "النور");
        Assert.Equal([SearchKinds.Supplier, SearchKinds.Medicine], all.Groups.Select(g => g.Category.Kind));
        Assert.Equal(SearchKinds.Medicine, Assert.Single((await Search(fx, "النور", kind: SearchKinds.Medicine)).Groups).Category.Kind);
    }

    [Fact]
    public async Task Destinations_AreFoundByTitleOrKeyword_ForThoseWhoMayOpenThem()
    {
        using var fx = new TestDatabaseFixture();
        SearchDestination[] destinations =
        [
            new(SearchKinds.Report, "r1", "أعمار ديون العملاء", "تقرير", AppNavKeys.Reports, 7, AdminOnly: true),
            new(SearchKinds.Screen, "s1", "الصندوق", "شاشة", AppNavKeys.Cashbox, Keywords: "الخزينة،cashbox")
        ];
        var service = new GlobalSearchService(fx.Factory, destinations);
        async Task<string[]> Ids(User user, string text) =>
            (await service.SearchAsync(new(user.Id, text))).Groups.SelectMany(g => g.Results).Select(r => r.Id).ToArray();
        Assert.Equal(["r1"], await Ids(fx.Admin, "اعمار ديون"));
        Assert.Equal(["s1"], await Ids(fx.Admin, "خزين"));
        Assert.Equal(["s1"], await Ids(fx.Admin, "CASHBOX"));
        Assert.Empty(await Ids(Cashier(fx, AppNavKeys.Cashbox), "اعمار ديون"));
        Assert.Equal(["s1"], await Ids(Cashier(fx, AppNavKeys.Cashbox), "الصندوق"));
        Assert.Empty(await Ids(Cashier(fx, AppNavKeys.Pos), "الصندوق"));
    }

    [Fact]
    public void Operations_AreListedOnlyForThoseWhoMayCarryThemOut()
    {
        using var fx = new TestDatabaseFixture();
        var payment = new SearchDestination(SearchKinds.Action, "a", "سند صرف", "", AppNavKeys.Cashbox, Operation: Pharmacy.Core.Security.PharmacyOperation.CashPaymentWrite);
        var receipt = payment with { Operation = Pharmacy.Core.Security.PharmacyOperation.CashReceiptWrite };
        var cashier = Cashier(fx, AppNavKeys.Cashbox);
        Assert.True(GlobalSearchRules.CanSee(fx.Admin, payment));
        Assert.False(GlobalSearchRules.CanSee(cashier, payment));
        Assert.True(GlobalSearchRules.CanSee(cashier, receipt));
        Assert.False(GlobalSearchRules.CanSee(Cashier(fx, AppNavKeys.Pos), receipt));
    }

    // ── Index upkeep ────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_FollowsChangesAndDeletions()
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "قديم الاسم" });
        customer = fx.Customers.GetById(customer.Id)!;
        customer.Name = "حديث الاسم";
        fx.SaveCustomer(customer);
        Assert.Empty((await Search(fx, "قديم")).Groups);
        Assert.Single((await Search(fx, "حديث")).Groups);
        Exec(fx, $"UPDATE Customers SET DeletedAtUtc = '2026-01-01T00:00:00.000Z' WHERE Id = '{customer.Id}';");
        Assert.Empty((await Search(fx, "حديث")).Groups);
        Exec(fx, "INSERT INTO SearchIndex (SearchIndex) VALUES ('integrity-check');");
    }

    [Fact]
    public async Task Migration37_IndexesExistingData_AndChangesNothingElse()
    {
        using var fx = new TestDatabaseFixture();
        var world = new World(fx);
        const string data = """
            SELECT (SELECT COUNT(*) || ':' || SUM(NetTotalMinor) FROM Sales) || '|' || (SELECT COUNT(*) || ':' || SUM(BalanceMinor) FROM Customers)
                || '|' || (SELECT SUM(QuantityRemaining) FROM MedicineBatches) || '|' || (SELECT COUNT(*) || ':' || SUM(DebitMinor) FROM JournalLines);
            """;
        const string documents = "SELECT group_concat(Kind || EntityId || Text, '#') FROM (SELECT * FROM SearchDocuments ORDER BY Kind, EntityId);";
        const string columns = """
            SELECT group_concat(m.name || '.' || c.name || c.type, ',') FROM (SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'Search%' ORDER BY name) m
            JOIN pragma_table_info(m.name) c;
            """;
        var before = (Text(fx, data), Text(fx, documents), Text(fx, columns));

        var triggers = Text(fx, "SELECT group_concat('DROP TRIGGER ' || name, ';') FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'TR_Search%';");
        Exec(fx, triggers + "; DROP TABLE SearchIndex; DROP TABLE SearchDocuments; DELETE FROM SchemaMigrations WHERE Version >= 37;");
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        Assert.Equal(before, (Text(fx, data), Text(fx, documents), Text(fx, columns)));
        Assert.Equal(1L, Scalar(fx, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 37;"));
        Assert.Equal(world.SaleId, Group(await Search(fx, world.InvoiceNumber), SearchKinds.Sale).Results[0].Id);
    }

    // ── Permissions ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Medicine_StockLevel_IsShownToTheAdminOnly()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء الرصيد", SalePriceMinor = 800, IsActive = true });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 7, 400, StockMovementTypes.Adjustment);
        var admin = fx.Users.Authenticate("admin", "1234")!;

        async Task<GlobalSearchResult> Find(User user) =>
            Assert.Single(Assert.Single((await Search(fx, "دواء الرصيد", user, SearchKinds.Medicine)).Groups).Results);

        Assert.Contains("المتاح 7", (await Find(admin)).Details);
        var seen = await Find(Cashier(fx, AppNavKeys.CashierDefaults));
        Assert.DoesNotContain("المتاح", seen.Details);
        Assert.Equal("", seen.Status);
    }

    [Fact]
    public async Task Cashier_FindsOnlyWhatTheScreensAllow()
    {
        using var fx = new TestDatabaseFixture();
        var world = new World(fx);
        string[][] tabSets =
        [
            [AppNavKeys.Pos], [AppNavKeys.Inventory], [AppNavKeys.Customers], [AppNavKeys.DebtCollection], [AppNavKeys.Cashbox],
            [AppNavKeys.Purchases], [AppNavKeys.Accounting, AppNavKeys.Users, AppNavKeys.Reports, AppNavKeys.Settings], AppNavKeys.CashierDefaults
        ];
        foreach (var tabs in tabSets)
        {
            var cashier = Cashier(fx, tabs);
            foreach (var (kind, text, _) in world.Samples)
            {
                var response = await Search(fx, text, cashier);
                Assert.All(response.Groups.SelectMany(g => g.Results), r => Assert.True(AccessPolicy.CanOpen(cashier, r.Screen), $"{r.Kind} → {r.Screen}"));
                Assert.DoesNotContain(response.Groups, g => g.Category.AdminOnly);
                // The same rule whether everything or one category is searched.
                var one = await Search(fx, text, cashier, kind);
                Assert.Equal(response.Groups.Any(g => g.Category.Kind == kind), one.Groups.Count > 0);
            }
        }
    }

    [Fact]
    public async Task FinancialRecords_FollowTheAccountingTab_AndUsersStayWithTheManager()
    {
        using var fx = new TestDatabaseFixture();
        var world = new World(fx);
        var cashier = Cashier(fx, AppNavKeys.Suppliers);
        var granted = Cashier(fx, AppNavKeys.Accounting, AppNavKeys.Suppliers);
        var service = new GlobalSearchService(fx.Factory);
        foreach (var kind in new[] { SearchKinds.JournalEntry, SearchKinds.Transfer, SearchKinds.FinancialAccount, SearchKinds.User })
        {
            var sample = world.Samples.First(s => s.Kind == kind);
            Assert.Empty((await Search(fx, sample.Text, cashier, kind)).Groups);
            Assert.NotEmpty((await Search(fx, sample.Text, kind: kind)).Groups);
            Assert.Equal(kind != SearchKinds.User, (await Search(fx, sample.Text, granted, kind)).Groups.Count > 0);
        }
        var entry = world.Samples.First(s => s.Kind == SearchKinds.JournalEntry).Id;
        Assert.Empty(service.DescribeRecord(cashier.Id, SearchKinds.JournalEntry, entry, ""));
        var fields = service.DescribeRecord(fx.Admin.Id, SearchKinds.JournalEntry, entry, "");
        Assert.Contains(fields, f => f.Header == "مدين");
        Assert.Contains(fields, f => f.Header == "دائن");
    }

    [Fact]
    public async Task CustomerDetails_DoNotLeakThroughInvoices()
    {
        using var fx = new TestDatabaseFixture();
        _ = new World(fx);
        // The sales log shows the customer's name, but a phone number is on the customer screens only.
        var cashier = Cashier(fx, AppNavKeys.SalesLog);
        Assert.Empty((await Search(fx, "777123456", cashier)).Groups);
        Assert.NotEmpty((await Search(fx, "أحمد صالح", cashier)).Groups);
    }

    [Fact]
    public async Task Notifications_FollowTheirOwnRule()
    {
        using var fx = new TestDatabaseFixture();
        var world = new World(fx);
        var sample = world.Samples.First(s => s.Kind == SearchKinds.Notification);
        Assert.Empty((await Search(fx, sample.Text, Cashier(fx, AppNavKeys.Pos), SearchKinds.Notification)).Groups);
        var allowed = Cashier(fx, AppNavKeys.Inventory);
        Assert.Equal(AppNavKeys.Inventory, Assert.Single((await Search(fx, sample.Text, allowed, SearchKinds.Notification)).Groups).Results[0].Screen);
        var service = new GlobalSearchService(fx.Factory);
        Assert.NotNull(service.FindNotification(allowed.Id, sample.Id));
        Assert.Null(service.FindNotification(Cashier(fx, AppNavKeys.Pos).Id, sample.Id));
        var ungranted = Cashier(fx, AppNavKeys.Inventory);
        Exec(fx, $"UPDATE Users SET AllowedTabs = 'inventory' WHERE Id = '{ungranted.Id}';");
        Assert.Empty((await Search(fx, sample.Text, ungranted, SearchKinds.Notification)).Groups);
        Assert.Null(service.FindNotification(ungranted.Id, sample.Id));
        Exec(fx, "UPDATE Notifications SET State = 'Resolved', ResolvedAtUtc = UpdatedAtUtc;");
        Assert.Empty((await Search(fx, sample.Text, kind: SearchKinds.Notification)).Groups);
    }

    [Fact]
    public async Task StoredUserDecides_NotTheSignedInCopy()
    {
        using var fx = new TestDatabaseFixture();
        Panadol(fx);
        var cashier = Cashier(fx, AppNavKeys.Inventory);
        Assert.NotEmpty((await Search(fx, "بنادول", cashier)).Groups);
        Exec(fx, $"UPDATE Users SET AllowedTabs = 'cashbox' WHERE Id = '{cashier.Id}';");
        Assert.Empty((await Search(fx, "بنادول", cashier)).Groups);
        Exec(fx, $"UPDATE Users SET IsActive = 0 WHERE Id = '{cashier.Id}';");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Search(fx, "بنادول", cashier));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new GlobalSearchService(fx.Factory).SearchAsync(new("missing", "بنادول")));
    }

    // ── Cancellation and speed ──────────────────────────────────────────────

    [Fact]
    public async Task Cancelled_BeforeOrWhileWaiting_NeverAnswers()
    {
        using var fx = new TestDatabaseFixture();
        Panadol(fx);
        var service = new GlobalSearchService(fx.Factory);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SearchAsync(new(fx.Admin.Id, "بنادول"), new CancellationToken(true)));

        using var cts = new CancellationTokenSource();
        Task<GlobalSearchResponse> waiting;
        using (service.Pause())
        {
            waiting = service.SearchAsync(new(fx.Admin.Id, "بنادول"), cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        Assert.Single((await service.SearchAsync(new(fx.Admin.Id, "بنادول"))).Groups);
    }

    [Fact]
    public async Task LargeDatabase_AnswersFromIndexes_AndStopsWhenCancelled()
    {
        using var fx = new TestDatabaseFixture();
        const int rows = 40_000;
        Exec(fx, $"""
            PRAGMA foreign_keys = OFF; BEGIN;
            INSERT INTO Customers (Id, Name, Phone, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc, Code)
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {rows})
            SELECT 'c' || i, 'أحمد صالح ' || i, '77' || printf('%07d', i), 0, 1, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z', 'C-' || printf('%05d', i) FROM n;
            COMMIT;
            """);
        var service = new GlobalSearchService(fx.Factory);
        await service.SearchAsync(new(fx.Admin.Id, "تسخين"));

        foreach (var (text, expected) in new[] { ("احمد", 5), ("صالح 39999", 1), ("770012345", 1), ("لا يوجد", 0) })
        {
            var best = TimeSpan.MaxValue;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var clock = Stopwatch.StartNew();
                var response = await service.SearchAsync(new(fx.Admin.Id, text));
                best = clock.Elapsed < best ? clock.Elapsed : best;
                Assert.Equal(expected, response.Groups.SelectMany(g => g.Results).Count());
            }
            // About 10 ms alone; the margin is for a machine that runs every other test at the same time.
            Assert.True(best < TimeSpan.FromSeconds(1), $"{text}: {best.TotalMilliseconds:0} ms");
        }

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var cts = new CancellationTokenSource();
            var search = service.SearchAsync(new(fx.Admin.Id, "احمد صالح 7"), cts.Token);
            await Task.Delay(attempt % 5);
            cts.Cancel();
            // Either it was already finished or it reports the cancellation; nothing else may come out.
            try { await search; }
            catch (OperationCanceledException) { }
        }
        Assert.NotEmpty((await service.SearchAsync(new(fx.Admin.Id, "احمد"))).Groups);
    }

    [Fact]
    public void RelatedAndDetailQueries_NeverScanTheBigTables()
    {
        using var fx = new TestDatabaseFixture();
        foreach (var (sql, index) in new[]
        {
            ("SELECT Id FROM Sales WHERE CustomerId = 'x'", "IX_Sales_CustomerId"),
            ("SELECT DISTINCT SaleId FROM SaleItems WHERE MedicineId = 'x' ORDER BY rowid DESC LIMIT 6", "IX_SaleItems_MedicineId"),
            ("SELECT Id FROM Purchases WHERE SupplierId = 'x' ORDER BY PurchaseDateUtc DESC LIMIT 6", "IX_Purchases_SupplierId"),
            ("SELECT DISTINCT PurchaseId FROM PurchaseItems WHERE MedicineId = 'x' ORDER BY rowid DESC LIMIT 6", "IX_PurchaseItems_MedicineId"),
            ("SELECT Id FROM SalePayments WHERE CustomerId = 'x'", "IX_SalePayments_CustomerId"),
            ("SELECT Id FROM Sales WHERE Id IN (SELECT value FROM json_each('[]'))", "sqlite_autoindex_Sales_1")
        })
        {
            using var conn = fx.Factory.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
            using var reader = cmd.ExecuteReader();
            var plan = "";
            while (reader.Read())
                plan += reader.GetString(3) + "\n";
            Assert.Contains(index, plan);
        }
    }

    // ── Data ────────────────────────────────────────────────────────────────

    /// <summary>One record of every kind, with a text that finds it.</summary>
    private sealed class World
    {
        public string SaleId { get; }
        public string InvoiceNumber { get; }
        public string PurchaseId { get; }
        public string CustomerId { get; }
        public List<(string Kind, string Text, string Id)> Samples { get; } = [];

        public World(TestDatabaseFixture fx)
        {
            const string now = "2026-05-01T10:00:00.000Z";
            var admin = fx.Admin.Id;
            var medicine = Panadol(fx);
            var customer = fx.SaveCustomer(new Customer { Name = "أحمد صالح", Phone = "777-123-456" });
            CustomerId = customer.Id;
            var supplier = fx.SaveSupplier(new Supplier { Name = "شركة النور", Phone = "01-445566" });
            var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id, RecordedByUserId = admin, SupplierInvoiceRef = "REF-8841",
                Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = "LOTX77", ExpiryDate = DateTime.Today.AddYears(2).ToString("yyyy-MM-dd"), Quantity = 50, UnitCostMinor = 200 }]
            });
            PurchaseId = purchase.Id;
            var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin, CustomerId = customer.Id, CustomerName = customer.Name, PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });
            (SaleId, InvoiceNumber) = (sale.Id, sale.InvoiceNumber);
            var category = Text(fx, "SELECT Id FROM VoucherCategories WHERE Kind = 'Receipt' LIMIT 1;");
            var accounts = Text(fx, "SELECT group_concat(Id || ',' || AccountId, ',') FROM (SELECT * FROM FinancialAccounts ORDER BY SortOrder LIMIT 2);").Split(',');
            var journal = Text(fx, "SELECT Id FROM JournalEntries WHERE SourceType = 'Sale' LIMIT 1;");
            Exec(fx, $"""
                PRAGMA foreign_keys = OFF;
                INSERT INTO SaleReturns (Id, SaleId, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc, RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor, RefundMethod)
                VALUES ('ret1', '{sale.Id}', 'RET-D01-2026-000901', 'q1', '{now}', '{now}', '{admin}', 'سبب', 100, 0, 100, 'Cash');
                INSERT INTO SalePayments (Id, CustomerId, AmountMinor, PaymentMethod, PaidAtUtc, RecordedByUserId, ClientRequestId, CreatedAtUtc, PaymentNumber)
                VALUES ('cp1', '{customer.Id}', 500, 'Cash', '{now}', '{admin}', 'q2', '{now}', 'CP-00902');
                INSERT INTO PurchasePayments (Id, SupplierId, AmountMinor, PaymentMethod, PaidAtUtc, RecordedByUserId, ClientRequestId, CreatedAtUtc, PaymentNumber)
                VALUES ('sp1', '{supplier.Id}', 500, 'Cash', '{now}', '{admin}', 'q3', '{now}', 'SP-00903');
                INSERT INTO CashVouchers (Id, VoucherNumber, VoucherType, VoucherDateUtc, BusinessDate, AmountMinor, PaymentMethod, CategoryId, PartyName, Description, ResponsibleUserId, ClientRequestId, JournalEntryId, CreatedAtUtc)
                VALUES ('vou1', 'RCV-D01-2026-000904', 'Receipt', '{now}', '2026-05-01', 700, 'Cash', '{category}', 'مؤسسة الوفاء', 'قبض إيجار', '{admin}', 'q4', '{journal}', '{now}');
                INSERT INTO FinancialTransfers (Id, TransferNumber, FromFinancialAccountId, ToFinancialAccountId, FromAccountId, ToAccountId, AmountMinor, TransferDateUtc, BusinessDate, Reference, ResponsibleUserId, ClientRequestId, JournalEntryId, CreatedAtUtc)
                VALUES ('trf1', 'TRF-D01-2026-000905', '{accounts[0]}', '{accounts[2]}', '{accounts[1]}', '{accounts[3]}', 800, '{now}', '2026-05-01', 'حوالة بنكية', '{admin}', 'q5', '{journal}', '{now}');
                INSERT INTO InventoryCountSessions (Id, Name, Status, CountDateUtc, CreatedByUserId, CreatedAtUtc, UpdatedAtUtc, SessionNumber)
                VALUES ('cnt1', 'جرد الربع الثاني', 'Open', '{now}', '{admin}', '{now}', '{now}', 'IC-00906');
                INSERT INTO Notifications (Id, NotificationKey, Type, EntityId, Severity, Title, Message, State, RaisedAtUtc, UpdatedAtUtc)
                VALUES ('ntf1', 'LowStock:x', 'LowStock', '{medicine.Id}', 1, 'مخزون منخفض: فيتامين', 'بقي القليل', 'Active', '{now}', '{now}');
                """);
            Samples.AddRange([
                (SearchKinds.Medicine, "بنادول", medicine.Id),
                (SearchKinds.Batch, "LOTX77", Text(fx, "SELECT Id FROM MedicineBatches WHERE BatchNumber = 'LOTX77';")),
                (SearchKinds.Customer, "777123456", customer.Id),
                (SearchKinds.Sale, sale.InvoiceNumber, sale.Id),
                (SearchKinds.Return, "RET-D01-2026-000901", "ret1"),
                (SearchKinds.CustomerPayment, "CP-00902", "cp1"),
                (SearchKinds.Supplier, "النور", supplier.Id),
                (SearchKinds.Purchase, "ref-8841", purchase.Id),
                (SearchKinds.SupplierPayment, "sp 00903", "sp1"),
                (SearchKinds.Voucher, "الوفاء", "vou1"),
                (SearchKinds.Voucher, "000904", "vou1"),
                (SearchKinds.Transfer, "TRF-D01-2026-000905", "trf1"),
                (SearchKinds.FinancialAccount, Text(fx, $"SELECT NameAr FROM FinancialAccounts WHERE Id = '{accounts[0]}';"), accounts[0]),
                (SearchKinds.JournalEntry, Text(fx, $"SELECT EntryNumber FROM JournalEntries WHERE Id = '{journal}';"), journal),
                (SearchKinds.InventoryCount, "الربع الثاني", "cnt1"),
                (SearchKinds.User, "admin", admin),
                (SearchKinds.Notification, "مخزون منخفض", "ntf1")
            ]);
        }
    }

    private static Medicine Panadol(TestDatabaseFixture fx) => fx.SaveMedicine(new Medicine
    {
        ArabicName = "بنادول إكسترا", ScientificName = "Panadol Paracetamol", Barcode = "6281234567890", Strength = "500mg", SalePriceMinor = 1000, ReorderLevel = 1
    });

    private static Task<GlobalSearchResponse> Search(TestDatabaseFixture fx, string text, User? user = null, string? kind = null) =>
        new GlobalSearchService(fx.Factory).SearchAsync(new((user ?? fx.Admin).Id, text, kind));

    private static GlobalSearchGroup Group(GlobalSearchResponse response, string kind) =>
        Assert.Single(response.Groups, g => g.Category.Kind == kind);

    private static User Cashier(TestDatabaseFixture fx, params string[] tabs) =>
        fx.Users.Create("c" + Guid.NewGuid().ToString("N")[..8], "1234", "كاشير", UserRoles.Cashier,
            allowedTabs: AppNavKeys.Serialize([.. tabs, AppNavKeys.Notifications]), actingUserId: fx.Admin.Id);

    private static void Exec(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Text(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static long Scalar(TestDatabaseFixture fx, string sql) => long.Parse(Text(fx, sql));
}
