using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Search;
using Pharmacy.Core.Security;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Services;

/// <summary>
/// Read-only search over everything the user may open. Matching uses the full-text index only; the business tables
/// are read by key, for the few rows that are shown. Permissions come from the stored user on every call.
/// </summary>
public sealed partial class GlobalSearchService
{
    [GeneratedRegex(@"^([A-Za-z]{1,3})\s*(\d+)$")]
    private static partial Regex DashlessCode();

    /// <summary>Matched customers, suppliers and medicines whose invoices are listed too.</summary>
    private const int RelatedParents = 5;
    private const int RelatedTier = 4;
    private const int InterruptedErrorCode = 9;

    private readonly SqliteConnectionFactory _factory;
    private readonly (SearchDestination Destination, string Document)[] _destinations;
    /// <summary>One search at a time: a newer one first cancels the older. Also held while the database file is replaced.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <param name="destinations">Screens and reports that can be opened by name.</param>
    public GlobalSearchService(SqliteConnectionFactory factory, IEnumerable<SearchDestination>? destinations = null)
    {
        _factory = factory.WithPrivateCache();
        _destinations = (destinations ?? [])
            .Select(d => (d, SearchText.Document([d.Title, .. d.Keywords.Split('،', StringSplitOptions.RemoveEmptyEntries)])))
            .ToArray();
    }

    /// <summary>Runs on a worker thread. Cancelling also stops a query that is already running inside SQLite.</summary>
    public Task<GlobalSearchResponse> SearchAsync(GlobalSearchRequest request, CancellationToken cancellation = default) =>
        Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return Search(request, cancellation);
            }
            finally
            {
                _gate.Release();
            }
        }, cancellation);

    /// <summary>Waits for a running search and holds new ones until disposed.</summary>
    public IDisposable Pause()
    {
        _gate.Wait();
        return new Releaser(_gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _held = gate;
        public void Dispose() => Interlocked.Exchange(ref _held, null)?.Release();
    }

    private GlobalSearchResponse Search(GlobalSearchRequest request, CancellationToken cancellation)
    {
        var tiers = SearchText.MatchTiers(request.Text);
        if (tiers.Count == 0)
            return GlobalSearchResponse.Empty;
        // C1 or M-7 is a short way to write C-00001 or M-00007.
        var dashed = DashlessCode().Replace(HumanIdRules.NormalizeSearchQuery(request.Text), "$1-$2");
        var code = HumanIdRules.TryCanonicalize(dashed, out var canonical) ? $"\"| {SearchText.Normalize(canonical)} |\"" : null;

        return Read(request.UserId, cancellation, (conn, tx, user) =>
        {
            var run = new Run(conn, tx, user, request, tiers, code, cancellation);
            var groups = new List<GlobalSearchGroup>();
            foreach (var category in GlobalSearchRules.Categories)
            {
                cancellation.ThrowIfCancellationRequested();
                if (request.Kind is not null && request.Kind != category.Kind)
                    continue;
                var group = category.Kind is SearchKinds.Screen or SearchKinds.Report or SearchKinds.Action
                    ? FindDestinations(run, category)
                    : FindRecords(run, category);
                if (group is { Results.Count: > 0 })
                    groups.Add(group);
            }

            // Stable: groups that match equally well keep the category order.
            return new GlobalSearchResponse(request.Text, groups.OrderBy(g => g.Results.Min(r => r.Tier)).ToList());
        });
    }

    /// <summary>What one search needs; matched parents are looked up once and shared by the categories.</summary>
    private sealed class Run(
        SqliteConnection conn, SqliteTransaction tx, User user, GlobalSearchRequest request,
        IReadOnlyList<string> tiers, string? code, CancellationToken cancellation)
    {
        private readonly Dictionary<string, List<Hit>> _parents = [];
        private SqliteCommand? _match;

        public SqliteConnection Conn => conn;
        public SqliteTransaction Tx => tx;
        public User User => user;
        public string Currency => request.CurrencySymbol;
        public string Text => request.Text;
        public int Limit { get; } = request.Kind is null ? GlobalSearchRules.InitialPerCategory : GlobalSearchRules.FilteredPerCategory;
        public CancellationToken Cancellation => cancellation;

        /// <summary>Closest matches first, newest first among equals. Looser conditions run only while there is room.</summary>
        public List<Hit> Match(string kind, int limit, int maxTier = 3)
        {
            if (_match is null)
            {
                _match = conn.CreateCommand();
                _match.Transaction = tx;
                _match.CommandText = """
                    SELECT d.EntityId, d.Text FROM (
                        SELECT rowid AS DocId FROM SearchIndex WHERE SearchIndex MATCH @Match ORDER BY rowid DESC LIMIT @Limit
                    ) f INNER JOIN SearchDocuments d ON d.DocId = f.DocId ORDER BY f.DocId DESC;
                    """;
                _match.Parameters.Add("@Match", SqliteType.Text);
                _match.Parameters.Add("@Limit", SqliteType.Integer);
            }

            List<(string Id, string Text)> Rows(string match, int count)
            {
                cancellation.ThrowIfCancellationRequested();
                _match!.Parameters["@Match"].Value = $"Kind : \"{kind}\" AND Text : ({match})";
                _match.Parameters["@Limit"].Value = count;
                var rows = new List<(string, string)>();
                using var reader = _match.ExecuteReader();
                while (reader.Read())
                    rows.Add((reader.GetString(0), reader.GetString(1)));
                return rows;
            }

            var hits = new List<Hit>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Add(string id, int tier)
            {
                if (hits.Count < limit && seen.Add(id))
                    hits.Add(new Hit(id, tier));
            }

            if (code is not null)
                foreach (var (id, _) in Rows(code, limit))
                    Add(id, 0);

            // The loosest condition includes the others. When it has few matches they are ranked here, which saves a
            // whole pass over the index per condition for a complete invoice number.
            var all = Rows(tiers[^1], limit + 1);
            if (all.Count <= limit)
            {
                foreach (var row in all.Select(r => (r.Id, Tier: SearchText.MatchTier(request.Text, r.Text) ?? 3)).OrderBy(r => r.Tier))
                    if (row.Tier <= maxTier)
                        Add(row.Id, row.Tier);
                return hits;
            }

            for (var tier = 0; tier < tiers.Count && tier <= maxTier && hits.Count < limit; tier++)
            {
                // The looser condition returns the closer matches again.
                foreach (var (id, _) in tier == tiers.Count - 1 ? all : Rows(tiers[tier], limit + hits.Count))
                    Add(id, tier);
            }
            // The last list was read before the closer matches were known, so it can fall short by as many.
            if (hits.Count < limit && maxTier >= tiers.Count - 1)
                foreach (var (id, _) in Rows(tiers[^1], limit + hits.Count))
                    Add(id, tiers.Count - 1);
            return hits;
        }

        /// <summary>
        /// Records named by the query, for listing what belongs to them. A bare number must be a whole code, barcode or
        /// phone: "24" would otherwise bring in the invoices of every medicine that contains it.
        /// </summary>
        public List<Hit> Parents(string kind)
        {
            if (_parents.TryGetValue(kind, out var known))
                return known;
            var normalized = SearchText.Normalize(request.Text);
            var hits = normalized.Length < 3 ? [] : Match(kind, RelatedParents, normalized.Any(char.IsLetter) ? 2 : 0);
            return _parents[kind] = hits;
        }
    }

    private readonly record struct Hit(string Id, int Tier, string? Reason = null);

    private GlobalSearchGroup? FindDestinations(Run run, SearchCategory category)
    {
        var found = _destinations
            .Where(d => d.Destination.Kind == category.Kind && GlobalSearchRules.CanSee(run.User, d.Destination))
            .Select(d => (d.Destination, Tier: SearchText.MatchTier(run.Text, d.Document)))
            .Where(d => d.Tier is not null)
            .OrderBy(d => d.Tier)
            .Select(d => new GlobalSearchResult(
                category.Kind, d.Destination.Id, d.Destination.Title, d.Destination.Details, "", "", d.Destination.Screen, d.Tier!.Value))
            .ToList();
        return new GlobalSearchGroup(category, found.Take(run.Limit).ToList(), found.Count > run.Limit);
    }

    private static GlobalSearchGroup? FindRecords(Run run, SearchCategory category)
    {
        var notification = category.Kind == SearchKinds.Notification;
        var screen = notification ? "" : GlobalSearchRules.TargetScreen(run.User, category);
        if (screen is null)
            return null;

        // Which notifications are visible depends on their type, known only once they are read; few are active at a time.
        var wanted = notification ? 200 : run.Limit + 1;
        var hits = run.Match(category.Kind, wanted);
        if (hits.Count < wanted)
            AddRelated(run, category.Kind, hits, wanted);
        if (hits.Count == 0)
            return null;

        var rows = Load(run, category.Kind, hits.Select(h => h.Id));
        var results = hits
            .Where(h => rows.ContainsKey(h.Id))
            .Select(h => rows[h.Id] with { Tier = h.Tier, Screen = notification ? rows[h.Id].Screen : screen, Details = Join(rows[h.Id].Details, h.Reason) })
            .ToList();
        return new GlobalSearchGroup(category, results.Take(run.Limit).ToList(), results.Count > run.Limit);
    }

    // ── Related records ─────────────────────────────────────────────────────

    /// <param name="Sql">Ids that belong to @Parent, most useful first, at most @Limit.</param>
    private sealed record Relation(string Kind, string ParentKind, string Sql, string? ReasonSql = null);

    private const string MedicineReason = "SELECT 'يحتوي على ' || ArabicName FROM Medicines WHERE Id = @Parent;";

    private static readonly Relation[] Relations =
    [
        new(SearchKinds.Batch, SearchKinds.Medicine,
            "SELECT Id FROM MedicineBatches WHERE MedicineId = @Parent ORDER BY QuantityRemaining <= 0, ExpiryDate LIMIT @Limit;"),
        new(SearchKinds.Sale, SearchKinds.Customer,
            "SELECT Id FROM Sales WHERE CustomerId = @Parent ORDER BY SaleDateUtc DESC LIMIT @Limit;"),
        new(SearchKinds.Sale, SearchKinds.Medicine,
            "SELECT DISTINCT SaleId FROM SaleItems WHERE MedicineId = @Parent ORDER BY rowid DESC LIMIT @Limit;", MedicineReason),
        new(SearchKinds.Purchase, SearchKinds.Supplier,
            "SELECT Id FROM Purchases WHERE SupplierId = @Parent ORDER BY PurchaseDateUtc DESC LIMIT @Limit;"),
        new(SearchKinds.Purchase, SearchKinds.Medicine,
            "SELECT DISTINCT PurchaseId FROM PurchaseItems WHERE MedicineId = @Parent ORDER BY rowid DESC LIMIT @Limit;", MedicineReason),
        new(SearchKinds.Return, SearchKinds.Sale,
            "SELECT Id FROM SaleReturns WHERE SaleId = @Parent ORDER BY ReturnDateUtc DESC LIMIT @Limit;"),
        new(SearchKinds.Return, SearchKinds.Purchase,
            "SELECT Id FROM PurchaseReturns WHERE PurchaseId = @Parent ORDER BY ReturnDateUtc DESC LIMIT @Limit;"),
        new(SearchKinds.CustomerPayment, SearchKinds.Customer,
            "SELECT Id FROM SalePayments WHERE CustomerId = @Parent ORDER BY PaidAtUtc DESC LIMIT @Limit;"),
        new(SearchKinds.SupplierPayment, SearchKinds.Supplier,
            "SELECT Id FROM PurchasePayments WHERE SupplierId = @Parent ORDER BY PaidAtUtc DESC LIMIT @Limit;"),
        new(SearchKinds.Transfer, SearchKinds.FinancialAccount, """
            SELECT Id FROM FinancialTransfers WHERE FromFinancialAccountId = @Parent OR ToFinancialAccountId = @Parent
            ORDER BY BusinessDate DESC LIMIT @Limit;
            """)
    ];

    private static void AddRelated(Run run, string kind, List<Hit> hits, int wanted)
    {
        var seen = hits.Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var relation in Relations.Where(r => r.Kind == kind))
        {
            // The customer behind an invoice may be found only by those who may open customers; the other parents are
            // shown on the screen of the record itself.
            if (relation.ParentKind == SearchKinds.Customer
                && GlobalSearchRules.TargetScreen(run.User, GlobalSearchRules.Category(SearchKinds.Customer)) is null)
                continue;
            foreach (var parent in run.Parents(relation.ParentKind))
            {
                if (hits.Count >= wanted)
                    return;
                run.Cancellation.ThrowIfCancellationRequested();
                using var cmd = Command(run.Conn, run.Tx, relation.Sql, ("@Parent", parent.Id), ("@Limit", wanted));
                using var reader = cmd.ExecuteReader();
                string? reason = null;
                while (hits.Count < wanted && reader.Read())
                {
                    if (reader.IsDBNull(0) || !seen.Add(reader.GetString(0)))
                        continue;
                    if (reason is null && relation.ReasonSql is not null)
                    {
                        using var why = Command(run.Conn, run.Tx, relation.ReasonSql, ("@Parent", parent.Id));
                        reason = why.ExecuteScalar() as string;
                    }
                    hits.Add(new Hit(reader.GetString(0), RelatedTier, reason));
                }
            }
        }
    }

    // ── What is shown for each record ───────────────────────────────────────

    private const string Ids = "IN (SELECT value FROM json_each(@Ids))";

    private static Dictionary<string, GlobalSearchResult> Load(Run run, string kind, IEnumerable<string> ids)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        string Money(long minor, string? currency = null) => Core.Common.Money.Format(minor, currency ?? run.Currency);

        // The same rule as on the sales screen.
        var showsStock = AccessPolicy.SeesStock(run.User);

        var (sql, map) = kind switch
        {
            SearchKinds.Medicine => ($"""
                SELECT m.Id, m.ArabicName, m.ScientificName, m.Strength, m.Barcode, m.Code, m.SalePriceMinor, m.IsActive, m.ReorderLevel,
                       COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b
                                 WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0 AND b.ExpiryDate >= '{today}'), 0)
                FROM Medicines m WHERE m.DeletedAtUtc IS NULL AND m.Id {Ids};
                """, (Func<SqliteDataReader, GlobalSearchResult>)(r => Row(r, Text(r, 1),
                    Join(Text(r, 2), Text(r, 3), showsStock ? $"المتاح {r.GetInt64(9)}" : null, Money(r.GetInt64(6))),
                    Join(Text(r, 5), Text(r, 4)),
                    r.GetInt64(7) == 0 ? "موقوف" : !showsStock ? "" : r.GetInt64(9) <= 0 ? "نفد المخزون" : r.GetInt64(9) <= r.GetInt64(8) ? "نقص مخزون" : "متوفر"))),

            SearchKinds.Batch => ($"""
                SELECT b.Id, m.ArabicName, b.BatchNumber, b.ExpiryDate, b.QuantityRemaining
                FROM MedicineBatches b INNER JOIN Medicines m ON m.Id = b.MedicineId
                WHERE m.DeletedAtUtc IS NULL AND b.Id {Ids};
                """, r => Row(r, Text(r, 1), Join($"الكمية {r.GetInt64(4)}", "الصلاحية " + Text(r, 3)), Text(r, 2),
                    string.CompareOrdinal(Text(r, 3), today) < 0 ? "منتهية" : r.GetInt64(4) <= 0 ? "نفدت" : "سارية")),

            SearchKinds.Customer => ($"SELECT Id, Name, Phone, Code, BalanceMinor FROM Customers WHERE DeletedAtUtc IS NULL AND Id {Ids};",
                r => Row(r, Text(r, 1), Join(Text(r, 2), r.GetInt64(4) > 0 ? "الدين " + Money(r.GetInt64(4)) : ""), Text(r, 3),
                    r.GetInt64(4) > 0 ? "عليه مستحقات" : "مسدد")),

            SearchKinds.Supplier => ($"SELECT Id, Name, Phone, Code, BalanceMinor FROM Suppliers WHERE DeletedAtUtc IS NULL AND Id {Ids};",
                r => Row(r, Text(r, 1), Join(Text(r, 2), r.GetInt64(4) > 0 ? "المستحق " + Money(r.GetInt64(4)) : ""), Text(r, 3),
                    r.GetInt64(4) > 0 ? "عليه مستحقات" : "مسدد")),

            SearchKinds.Sale => ($"""
                SELECT s.Id, s.InvoiceNumber, COALESCE(NULLIF(TRIM(c.Name), ''), NULLIF(TRIM(s.CustomerName), ''), 'عميل نقدي'),
                       s.SaleDateUtc, s.NetTotalMinor, s.Status, s.PaymentStatus
                FROM Sales s LEFT JOIN Customers c ON c.Id = s.CustomerId WHERE s.Id {Ids};
                """, r => Row(r, Text(r, 2), Join(Money(r.GetInt64(4)), Date(r, 3)), Text(r, 1),
                    Text(r, 5) == SaleStatuses.Voided ? SaleStatuses.Describe(Text(r, 5)) : SalePaymentRules.DescribePaymentStatus(Text(r, 6)))),

            SearchKinds.Purchase => ($"""
                SELECT p.Id, p.InvoiceNumber, COALESCE(NULLIF(TRIM(s.Name), ''), 'بدون مورد'), p.SupplierInvoiceRef, p.PurchaseDateUtc,
                       CASE WHEN p.CurrencyCode IS NULL THEN p.TotalCostMinor ELSE COALESCE(p.ForeignTotalMinor, p.TotalCostMinor) END,
                       CASE WHEN p.ForeignTotalMinor IS NULL THEN NULL ELSE p.CurrencyCode END, p.PaymentStatus,
                       EXISTS (SELECT 1 FROM PurchaseReturns rc WHERE rc.ClientRequestId = 'purchase-cancel:' || p.Id)
                FROM Purchases p LEFT JOIN Suppliers s ON s.Id = p.SupplierId WHERE p.Id {Ids};
                """, r => Row(r, Text(r, 2),
                    Join(Money(r.GetInt64(5), r.IsDBNull(6) ? null : Text(r, 6)), Date(r, 4), Text(r, 3).Length > 0 ? "مرجع المورد " + Text(r, 3) : ""),
                    Text(r, 1), r.GetInt64(8) != 0 ? PurchaseReceivingRules.CancelledStatus : PurchaseReceivingRules.DescribePaymentStatus(Text(r, 7)))),

            SearchKinds.Return => ($"""
                SELECT r.Id, r.ReturnNumber, COALESCE(NULLIF(TRIM(c.Name), ''), NULLIF(TRIM(s.CustomerName), ''), 'عميل نقدي'),
                       s.InvoiceNumber, r.ReturnDateUtc, r.MerchandiseValueMinor, 'SaleReturn'
                FROM SaleReturns r INNER JOIN Sales s ON s.Id = r.SaleId LEFT JOIN Customers c ON c.Id = s.CustomerId WHERE r.Id {Ids}
                UNION ALL
                SELECT r.Id, r.ReturnNumber, COALESCE(NULLIF(TRIM(c.Name), ''), 'مرتجع سريع'), NULL, r.ReturnDateUtc, r.MerchandiseValueMinor, 'QuickSaleReturn'
                FROM QuickSaleReturns r LEFT JOIN Customers c ON c.Id = r.CustomerId WHERE r.Id {Ids}
                UNION ALL
                SELECT r.Id, r.ReturnNumber, COALESCE(NULLIF(TRIM(s.Name), ''), 'بدون مورد'), p.InvoiceNumber, r.ReturnDateUtc, r.MerchandiseValueMinor, 'PurchaseReturn'
                FROM PurchaseReturns r INNER JOIN Purchases p ON p.Id = r.PurchaseId LEFT JOIN Suppliers s ON s.Id = p.SupplierId WHERE r.Id {Ids};
                """, r => Row(r, Text(r, 2), Join(Money(r.GetInt64(5)), Date(r, 4), Text(r, 3).Length > 0 ? "فاتورة " + Text(r, 3) : ""),
                    Text(r, 1), ReturnsLogKinds.Label(Text(r, 6)))),

            // These open the account of the party, see FindPaymentParty.
            SearchKinds.CustomerPayment => ($"""
                SELECT p.Id, c.Name, p.AmountMinor, p.PaidAtUtc, p.PaymentNumber, p.PaymentMethod
                FROM SalePayments p INNER JOIN Customers c ON c.Id = p.CustomerId WHERE p.Id {Ids};
                """, r => Row(r, Text(r, 1), Join(Money(r.GetInt64(2)), Date(r, 3)), Text(r, 4), SalePaymentRules.DescribePaymentMethod(Text(r, 5)))),

            SearchKinds.SupplierPayment => ($"""
                SELECT p.Id, s.Name, p.AmountMinor, p.PaidAtUtc, p.PaymentNumber, p.PaymentMethod
                FROM PurchasePayments p INNER JOIN Suppliers s ON s.Id = p.SupplierId WHERE p.Id {Ids};
                """, r => Row(r, Text(r, 1), Join(Money(r.GetInt64(2)), Date(r, 3)), Text(r, 4), PurchasePaymentRules.DescribePaymentMethod(Text(r, 5)))),

            SearchKinds.Voucher => ($"""
                SELECT v.Id, COALESCE(NULLIF(TRIM(v.PartyName), ''), c.NameAr), v.Description, COALESCE(v.ForeignMinor, v.AmountMinor), v.VoucherDateUtc, v.VoucherNumber, v.VoucherType, v.CurrencyCode
                FROM CashVouchers v INNER JOIN VoucherCategories c ON c.Id = v.CategoryId WHERE v.Id {Ids};
                """, r => Row(r, Text(r, 1), Join(Money(r.GetInt64(3), r.IsDBNull(7) ? null : Text(r, 7)), Date(r, 4), Text(r, 2)), Text(r, 5), VoucherLabel(Text(r, 6)))),

            SearchKinds.FinancialAccount => ($"""
                SELECT f.Id, f.NameAr, f.Kind, f.BankName, f.AccountNumber, f.Code, f.IsActive, f.CurrencyCode, a.Code
                FROM FinancialAccounts f INNER JOIN Accounts a ON a.Id = f.AccountId WHERE f.Id {Ids};
                """, r => Row(r, Text(r, 1),
                    Join(FinancialAccountKinds.DisplayName(Text(r, 2)), Text(r, 3), Text(r, 4), Text(r, 7), "رمز الدفتر " + Text(r, 8)),
                    Text(r, 5), r.GetInt64(6) == 1 ? "نشط" : "موقوف")),

            SearchKinds.Transfer => ($"""
                SELECT t.Id, f.NameAr, d.NameAr, t.AmountMinor, t.TransferDateUtc, t.TransferNumber, t.Reference, t.ReversesTransferId, f.CurrencyCode
                FROM FinancialTransfers t INNER JOIN FinancialAccounts f ON f.Id = t.FromFinancialAccountId
                INNER JOIN FinancialAccounts d ON d.Id = t.ToFinancialAccountId WHERE t.Id {Ids};
                """, r => Row(r, $"من {Text(r, 1)} إلى {Text(r, 2)}",
                    Join(Money(r.GetInt64(3), r.IsDBNull(8) ? null : Text(r, 8)), Date(r, 4), Text(r, 6)), Text(r, 5), r.IsDBNull(7) ? "مرحّل" : "عكس تحويل")),

            SearchKinds.JournalEntry => ($"SELECT Id, Description, EntryDateUtc, SourceType, EntryNumber FROM JournalEntries WHERE Id {Ids};",
                r => Row(r, Text(r, 1).Length > 0 ? Text(r, 1) : "قيد محاسبي", Date(r, 2), Text(r, 4), JournalSourceLabels.DisplayName(Text(r, 3)))),

            SearchKinds.InventoryCount => ($"SELECT Id, Name, CountDateUtc, SessionNumber, Status FROM InventoryCountSessions WHERE Id {Ids};",
                r => Row(r, Text(r, 1), Date(r, 2), Text(r, 3), InventoryCountRules.DescribeStatus(Text(r, 4)))),

            SearchKinds.User => ($"SELECT Id, FullName, Username, Role, Code, IsActive FROM Users WHERE DeletedAtUtc IS NULL AND Id {Ids};",
                r => Row(r, Text(r, 1), Join(Text(r, 2), UserRoles.Title(Text(r, 3))), Text(r, 4),
                    r.GetInt64(5) == 1 ? "نشط" : "معطّل")),

            SearchKinds.Notification => ($"SELECT Id, Title, Message, Type, EntityId, Severity FROM Notifications WHERE State = 'Active' AND Id {Ids};",
                r => Row(r, Text(r, 1), Text(r, 2), "", Enum.TryParse<NotificationSeverity>(Text(r, 5), out var severity)
                    ? NotificationRules.SeverityLabel(severity) : "") with
                {
                    // A type the user may not see leads nowhere and is dropped.
                    Screen = NotificationRules.Find(Text(r, 3)) is { } definition && NotificationRules.CanSee(run.User, definition)
                        ? NotificationRules.TargetScreen(Text(r, 3), Text(r, 4)) ?? definition.Screen
                        : ""
                }),

            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        GlobalSearchResult Row(SqliteDataReader r, string title, string details, string identifier, string status) =>
            new(kind, r.GetString(0), title, details, identifier, status, "", 0);

        using var cmd = Command(run.Conn, run.Tx, sql, ("@Ids", JsonSerializer.Serialize(ids)));
        using var reader = cmd.ExecuteReader();
        var rows = new Dictionary<string, GlobalSearchResult>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var row = map(reader);
            if (kind != SearchKinds.Notification || row.Screen.Length > 0)
                rows[row.Id] = row;
        }
        return rows;
    }

    private static string VoucherLabel(string type) => type switch
    {
        CashVoucherTypes.Receipt => "سند قبض",
        CashVoucherTypes.Payment => "سند صرف",
        _ => "تحويل"
    };

    // ── Opening a result ────────────────────────────────────────────────────

    /// <summary>The customer or supplier a payment belongs to; its account screen lists the payment.</summary>
    public string? FindPaymentParty(string userId, string kind, string paymentId) =>
        ReadAllowed(userId, kind, (conn, tx) =>
        {
            var sql = kind == SearchKinds.CustomerPayment
                ? "SELECT CustomerId FROM SalePayments WHERE Id = @Id;"
                : "SELECT SupplierId FROM PurchasePayments WHERE Id = @Id;";
            using var cmd = Command(conn, tx, sql, ("@Id", paymentId));
            return cmd.ExecuteScalar() as string;
        });

    public string? FindBatchMedicine(string userId, string batchId) =>
        ReadAllowed(userId, SearchKinds.Batch, (conn, tx) =>
        {
            using var cmd = Command(conn, tx, "SELECT MedicineId FROM MedicineBatches WHERE Id = @Id;", ("@Id", batchId));
            return cmd.ExecuteScalar() as string;
        });

    /// <summary>Null when it is gone or the user may not see its type.</summary>
    public Notification? FindNotification(string userId, string notificationId) =>
        Read(userId, CancellationToken.None, (conn, tx, user) =>
        {
            using var cmd = Command(conn, tx, """
                SELECT n.Type, n.EntityId, n.Title, n.Message, n.RaisedAtUtc,
                       EXISTS (SELECT 1 FROM NotificationReads r WHERE r.NotificationId = n.Id AND r.UserId = @User)
                FROM Notifications n WHERE n.Id = @Id;
                """, ("@Id", notificationId), ("@User", userId));
            using var reader = cmd.ExecuteReader();
            if (!reader.Read() || NotificationRules.Find(reader.GetString(0)) is not { } definition || !NotificationRules.CanSee(user, definition))
                return null;
            return new Notification
            {
                Id = notificationId,
                Type = reader.GetString(0),
                EntityId = reader.GetString(1),
                Title = reader.GetString(2),
                Message = reader.GetString(3),
                RaisedAtUtc = reader.GetString(4),
                IsRead = reader.GetInt64(5) == 1
            };
        });

    /// <summary>
    /// Every field of a voucher, a transfer or a journal entry with its lines, for records whose screen lists one period
    /// only. Empty when the record is gone or the user may not see it.
    /// </summary>
    public IReadOnlyList<(string Header, string Value)> DescribeRecord(string userId, string kind, string id, string currencySymbol) =>
        ReadAllowed(userId, kind, (conn, tx) =>
        {
            string Money(long minor, string? currency = null) => Core.Common.Money.Format(minor, currency ?? currencySymbol);
            var fields = new List<(string, string)>();
            void Add(string header, string value)
            {
                if (value.Length > 0)
                    fields.Add((header, value));
            }

            using var cmd = Command(conn, tx, kind switch
            {
                SearchKinds.Voucher => """
                    SELECT v.VoucherNumber, v.VoucherType, v.VoucherDateUtc, COALESCE(v.ForeignMinor, v.AmountMinor), c.NameAr, v.PartyName, v.Description,
                           v.PaymentMethod, f.NameAr, u.FullName, r.VoucherNumber, v.ReversalReason, e.EntryNumber,
                           (SELECT x.VoucherNumber FROM CashVouchers x WHERE x.ReversesVoucherId = v.Id), v.CurrencyCode, v.ExchangeRate, v.AmountMinor
                    FROM CashVouchers v INNER JOIN VoucherCategories c ON c.Id = v.CategoryId
                    LEFT JOIN FinancialAccounts f ON f.Id = v.FinancialAccountId LEFT JOIN Users u ON u.Id = v.ResponsibleUserId
                    LEFT JOIN CashVouchers r ON r.Id = v.ReversesVoucherId LEFT JOIN JournalEntries e ON e.Id = v.JournalEntryId
                    WHERE v.Id = @Id;
                    """,
                SearchKinds.Transfer => """
                    SELECT t.TransferNumber, f.NameAr, d.NameAr, t.AmountMinor, t.TransferDateUtc, t.Reference, t.Notes, u.FullName,
                           r.TransferNumber, t.ReversalReason, e.EntryNumber, f.CurrencyCode, t.ReceivedMinor, d.CurrencyCode
                    FROM FinancialTransfers t INNER JOIN FinancialAccounts f ON f.Id = t.FromFinancialAccountId
                    INNER JOIN FinancialAccounts d ON d.Id = t.ToFinancialAccountId LEFT JOIN Users u ON u.Id = t.ResponsibleUserId
                    LEFT JOIN FinancialTransfers r ON r.Id = t.ReversesTransferId LEFT JOIN JournalEntries e ON e.Id = t.JournalEntryId
                    WHERE t.Id = @Id;
                    """,
                SearchKinds.JournalEntry => """
                    SELECT e.EntryNumber, e.EntryDateUtc, e.SourceType, e.Description, u.FullName, r.EntryNumber
                    FROM JournalEntries e LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
                    LEFT JOIN JournalEntries r ON r.Id = e.ReversesEntryId WHERE e.Id = @Id;
                    """,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            }, ("@Id", id));
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read())
                    return fields;
                switch (kind)
                {
                    case SearchKinds.Voucher:
                        Add("رقم السند", Text(r, 0));
                        Add("النوع", VoucherLabel(Text(r, 1)));
                        Add("التاريخ", Date(r, 2));
                        Add("المبلغ", Money(r.GetInt64(3), r.IsDBNull(14) ? null : Text(r, 14)));
                        if (!r.IsDBNull(14))
                        {
                            Add("سعر الصرف", Text(r, 15));
                            Add("القيمة بالعملة الأساسية", Money(r.GetInt64(16)));
                        }
                        Add("البند", Text(r, 4));
                        Add("الطرف", Text(r, 5));
                        Add("البيان", Text(r, 6));
                        Add("طريقة الدفع", SalePaymentRules.DescribePaymentMethod(Text(r, 7)));
                        Add("الحساب المالي", Text(r, 8));
                        Add("الموظف", Text(r, 9));
                        Add("عكس للسند", Text(r, 10));
                        Add("سبب العكس", Text(r, 11));
                        Add("تم عكسه بالسند", Text(r, 13));
                        Add("القيد المحاسبي", Text(r, 12));
                        break;
                    case SearchKinds.Transfer:
                        Add("رقم التحويل", Text(r, 0));
                        Add("من حساب", Text(r, 1));
                        Add("إلى حساب", Text(r, 2));
                        Add("المبلغ", Money(r.GetInt64(3), r.IsDBNull(11) ? null : Text(r, 11)));
                        if (!r.IsDBNull(12))
                            Add("المبلغ المستلم", Money(r.GetInt64(12), r.IsDBNull(13) ? null : Text(r, 13)));
                        Add("التاريخ", Date(r, 4));
                        Add("المرجع", Text(r, 5));
                        Add("ملاحظات", Text(r, 6));
                        Add("الموظف", Text(r, 7));
                        Add("عكس للتحويل", Text(r, 8));
                        Add("سبب العكس", Text(r, 9));
                        Add("القيد المحاسبي", Text(r, 10));
                        break;
                    default:
                        Add("رقم القيد", Text(r, 0));
                        Add("التاريخ", Date(r, 1));
                        Add("المصدر", JournalSourceLabels.DisplayName(Text(r, 2)));
                        Add("البيان", Text(r, 3));
                        Add("الموظف", Text(r, 4));
                        Add("عكس للقيد", Text(r, 5));
                        break;
                }
            }
            if (kind != SearchKinds.JournalEntry)
                return fields;

            using var lines = Command(conn, tx, """
                SELECT a.Code, a.NameAr, l.DebitMinor, l.CreditMinor FROM JournalLines l INNER JOIN Accounts a ON a.Id = l.AccountId
                WHERE l.JournalEntryId = @Id ORDER BY l.LineNo;
                """, ("@Id", id));
            using var line = lines.ExecuteReader();
            while (line.Read())
                Add(line.GetInt64(2) > 0 ? "مدين" : "دائن",
                    $"{Text(line, 0)} {Text(line, 1)} — {Money(line.GetInt64(2) > 0 ? line.GetInt64(2) : line.GetInt64(3))}");
            return fields;
        }) ?? [];

    private T? ReadAllowed<T>(string userId, string kind, Func<SqliteConnection, SqliteTransaction, T?> read) where T : class =>
        Read(userId, CancellationToken.None, (conn, tx, user) =>
            GlobalSearchRules.TargetScreen(user, GlobalSearchRules.Category(kind)) is null ? null : read(conn, tx));

    // ── Plumbing ────────────────────────────────────────────────────────────

    /// <summary>One read snapshot on a connection that is interrupted when the search is cancelled.</summary>
    private T Read<T>(string userId, CancellationToken cancellation, Func<SqliteConnection, SqliteTransaction, User, T> read)
    {
        cancellation.ThrowIfCancellationRequested();
        using var conn = _factory.OpenConnection();
        // Disposed before the connection, and waits for a callback in progress, so the handle is always open there.
        using var interrupt = cancellation.Register(() => SQLitePCL.raw.sqlite3_interrupt(conn.Handle));
        try
        {
            using var tx = conn.BeginTransaction(deferred: true);
            var user = UserAccess.Load(conn, tx, userId);
            if (!AccessPolicy.IsActive(user))
                throw new UnauthorizedAccessException(AccessPolicy.DeniedMessage);
            return read(conn, tx, user!);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == InterruptedErrorCode && cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
    }

    private static SqliteCommand Command(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private static string Text(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? "" : reader.GetString(column).Trim();
    private static string Date(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? "" : UtcClock.FormatLocalDateTime(reader.GetString(column));

    private static string Join(params string?[] parts) => string.Join("  ·  ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
