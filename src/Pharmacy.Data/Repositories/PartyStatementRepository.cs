using Pharmacy.Data.Accounting;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

/// <summary>
/// Time-based party statements, customer aging, and the debt-collection log.
/// Reads operational documents only; does not change balances or journals.
/// </summary>
public sealed class PartyStatementRepository
{
    private readonly SqliteConnectionFactory _factory;

    public PartyStatementRepository(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Foreign currencies this supplier was ever owed in.</summary>
    public IReadOnlyList<string> GetSupplierForeignCurrencies(string supplierId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT CurrencyCode FROM Purchases WHERE SupplierId = @Id AND CurrencyCode IS NOT NULL
            UNION SELECT CurrencyCode FROM SupplierOpeningBalances WHERE SupplierId = @Id AND CurrencyCode IS NOT NULL
            ORDER BY 1;
            """;
        cmd.Parameters.AddWithValue("@Id", supplierId);
        var list = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(reader.GetString(0));
        return list;
    }

    /// <summary>Statement of the debts in one currency. Null means the base currency; debts in other currencies are not mixed in.</summary>
    public PartyStatement GetSupplierStatement(string supplierId, DateTime localFrom, DateTime localTo, string? currency = null)
    {
        if (string.IsNullOrWhiteSpace(supplierId))
            throw new ArgumentException("المورد مطلوب لكشف الحساب.");

        var (fromIso, toIso) = ToUtcRange(localFrom, localTo);
        using var conn = _factory.OpenConnection();
        var party = LoadSupplier(conn, supplierId.Trim())
            ?? throw new InvalidOperationException("المورد غير موجود.");

        var movements = new List<RawMovement>();
        currency = ExchangeRules.ForeignOrNull(currency, LedgerWriter.CurrencySymbol(conn, null));
        LoadSupplierOpening(conn, party.Id, currency, movements);
        LoadPurchases(conn, party.Id, currency, movements);
        LoadPurchasePayments(conn, party.Id, currency, movements);
        LoadPurchaseReturns(conn, party.Id, currency, movements);
        LoadCreditReceipts(conn, party.Id, currency, movements);
        var statement = BuildStatement(party, movements, fromIso, toIso);
        statement.SupplierCreditMinor = SupplierCreditLedger.Load(conn, null, party.Id, toIso).GetValueOrDefault(party.Id)
            ?.FirstOrDefault(c => ExchangeRules.SameCurrency(c.CurrencyCode, currency))?.NativeMinor ?? 0;
        statement.CurrencyCode = currency;
        return statement;
    }

    public PartyStatement GetCustomerStatement(string customerId, DateTime localFrom, DateTime localTo)
    {
        if (string.IsNullOrWhiteSpace(customerId))
            throw new ArgumentException("العميل مطلوب لكشف الحساب.");

        var (fromIso, toIso) = ToUtcRange(localFrom, localTo);
        using var conn = _factory.OpenConnection();
        var party = LoadCustomer(conn, customerId.Trim())
            ?? throw new InvalidOperationException("العميل غير موجود.");

        var movements = new List<RawMovement>();
        LoadCustomerOpening(conn, party.Id, movements);
        LoadSales(conn, party.Id, movements);
        LoadSalePayments(conn, party.Id, movements);
        LoadSaleReturns(conn, party.Id, movements);
        LoadQuickSaleReturns(conn, party.Id, movements);
        return BuildStatement(party, movements, fromIso, toIso);
    }

    public CustomerAgingReport GetCustomerAging(DateTime localAsOf)
    {
        var asOf = localAsOf.Date;
        var asOfExclusive = ToUtcRange(asOf, asOf).ToUtcExclusiveIso;
        using var conn = _factory.OpenConnection();
        var rows = new Dictionary<string, CustomerAgingRow>(StringComparer.Ordinal);

        using (var customers = conn.CreateCommand())
        {
            customers.CommandText = """
                SELECT Id, Name, Phone, Code
                FROM Customers
                WHERE DeletedAtUtc IS NULL
                ORDER BY Name;
                """;
            using var reader = customers.ExecuteReader();
            while (reader.Read())
            {
                rows[reader.GetString(0)] = new CustomerAgingRow
                {
                    CustomerId = reader.GetString(0),
                    CustomerName = reader.GetString(1),
                    Phone = reader.IsDBNull(2) ? null : reader.GetString(2),
                    CustomerCode = reader.FieldCount > 3 && !reader.IsDBNull(3) ? reader.GetString(3) : null
                };
            }
        }

        using (var opening = conn.CreateCommand())
        {
            opening.CommandText = """
                SELECT d.CustomerId, d.CreatedAtUtc,
                       d.AmountMinor - COALESCE((
                           SELECT SUM(a.AmountMinor)
                           FROM CustomerOpeningDebtPaymentAllocations a
                           INNER JOIN SalePayments p ON p.Id = a.PaymentId
                           WHERE a.OpeningDebtId = d.Id AND p.PaidAtUtc < @AsOf
                       ), 0) AS RemainingMinor
                FROM CustomerOpeningDebts d
                INNER JOIN Customers c ON c.Id = d.CustomerId
                WHERE c.DeletedAtUtc IS NULL
                  AND d.CreatedAtUtc < @AsOf;
                """;
            opening.Parameters.AddWithValue("@AsOf", asOfExclusive);
            using var reader = opening.ExecuteReader();
            while (reader.Read())
                AddAging(rows, reader.GetString(0), reader.GetString(1), reader.GetInt64(2), asOf);
        }

        using (var sales = conn.CreateCommand())
        {
            sales.CommandText = $"""
                SELECT s.CustomerId, s.SaleDateUtc,
                       s.NetTotalMinor
                       - COALESCE((
                           SELECT SUM(a.AmountMinor)
                           FROM SalePaymentAllocations a
                           INNER JOIN SalePayments p ON p.Id = a.PaymentId
                           WHERE a.SaleId = s.Id AND p.PaidAtUtc < @AsOf
                       ), 0)
                       - COALESCE((
                           SELECT SUM(r.DebtCancelledMinor)
                           FROM SaleReturns r
                           WHERE r.SaleId = s.Id AND r.ReturnDateUtc < @AsOf
                       ), 0)
                       - COALESCE((
                           SELECT SUM(q.DebtCancelledMinor)
                           FROM QuickSaleReturnSales q
                           INNER JOIN QuickSaleReturns qr ON qr.Id = q.QuickSaleReturnId
                           WHERE q.SaleId = s.Id AND qr.ReturnDateUtc < @AsOf
                       ), 0) AS RemainingMinor
                FROM Sales s
                INNER JOIN Customers c ON c.Id = s.CustomerId
                WHERE c.DeletedAtUtc IS NULL
                  AND s.CustomerId IS NOT NULL
                  AND s.SaleDateUtc < @AsOf
                  AND (s.Status = 'Completed' OR (s.Status = 'Voided' AND IFNULL(s.VoidedAtUtc, '') >= @AsOf));
                """;
            sales.Parameters.AddWithValue("@AsOf", asOfExclusive);
            using var reader = sales.ExecuteReader();
            while (reader.Read())
                AddAging(rows, reader.GetString(0), reader.GetString(1), reader.GetInt64(2), asOf);
        }

        using (var last = conn.CreateCommand())
        {
            last.CommandText = """
                SELECT CustomerId, MAX(PaidAtUtc)
                FROM SalePayments
                WHERE CustomerId IS NOT NULL AND PaidAtUtc < @AsOf
                  AND IFNULL(ClientRequestId, '') NOT LIKE 'sale-init:%'
                  AND IFNULL(Notes, '') NOT LIKE 'دفعة عند البيع%'
                GROUP BY CustomerId;
                """;
            last.Parameters.AddWithValue("@AsOf", asOfExclusive);
            using var reader = last.ExecuteReader();
            while (reader.Read())
            {
                if (rows.TryGetValue(reader.GetString(0), out var row))
                    row.LastPaymentAtUtc = reader.GetString(1);
            }
        }

        var report = new CustomerAgingReport { AsOfLocalDate = asOf };
        foreach (var row in rows.Values.Where(r => r.TotalMinor > 0).OrderBy(r => r.CustomerName, StringComparer.OrdinalIgnoreCase))
        {
            report.Rows.Add(row);
            report.TotalCurrentMinor += row.CurrentMinor;
            report.TotalDays31To60Minor += row.Days31To60Minor;
            report.TotalDays61To90Minor += row.Days61To90Minor;
            report.TotalOver90Minor += row.Over90Minor;
        }

        return report;
    }

    public CustomerCollectionLog GetCustomerCollectionLog(DateTime localFrom, DateTime localTo, string? customerId = null)
    {
        var (fromIso, toIso) = ToUtcRange(localFrom, localTo);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, COALESCE(p.PaymentNumber, ''), p.PaidAtUtc, p.CustomerId, c.Code, c.Name,
                   p.FinancialAccountId, fa.NameAr, fa.IsActive, COALESCE(u.FullName, ''), u.Code,
                   p.AmountMinor, p.PaymentMethod, p.Notes
            FROM SalePayments p
            INNER JOIN Customers c ON c.Id = p.CustomerId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE p.CustomerId IS NOT NULL
              AND p.PaidAtUtc >= @From AND p.PaidAtUtc < @To
              AND IFNULL(p.ClientRequestId, '') NOT LIKE 'sale-init:%'
              AND IFNULL(p.Notes, '') NOT LIKE 'دفعة عند البيع%'
              AND (@CustomerId IS NULL OR p.CustomerId = @CustomerId)
            ORDER BY p.PaidAtUtc, p.Id;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        cmd.Parameters.AddWithValue("@CustomerId", string.IsNullOrWhiteSpace(customerId) ? DBNull.Value : customerId.Trim());

        var log = new CustomerCollectionLog();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            log.Rows.Add(new CustomerCollectionLogRow
            {
                PaymentId = reader.GetString(0),
                PaymentNumber = reader.GetString(1),
                PaidAtUtc = reader.GetString(2),
                CustomerId = reader.GetString(3),
                CustomerCode = reader.IsDBNull(4) ? null : reader.GetString(4),
                CustomerName = reader.GetString(5),
                FinancialAccountId = reader.IsDBNull(6) ? null : reader.GetString(6),
                FinancialAccountNameAr = reader.IsDBNull(7) ? null : reader.GetString(7),
                FinancialAccountIsActive = reader.IsDBNull(8) || reader.GetInt64(8) != 0,
                EmployeeName = reader.GetString(9),
                EmployeeCode = reader.IsDBNull(10) ? null : reader.GetString(10),
                AmountMinor = reader.GetInt64(11),
                PaymentMethod = reader.GetString(12),
                Notes = reader.IsDBNull(13) ? null : reader.GetString(13)
            });
        }

        reader.Close();
        foreach (var row in log.Rows)
            row.AllocationText = LoadCollectionAllocations(conn, row.PaymentId);

        log.PaymentCount = log.Rows.Count;
        log.TotalMinor = log.Rows.Sum(r => r.AmountMinor);
        return log;
    }

    private static PartyStatement BuildStatement(
        PartyRef party,
        List<RawMovement> movements,
        string fromIso,
        string toIso)
    {
        long opening = 0;
        foreach (var movement in movements)
        {
            if (string.CompareOrdinal(movement.OccurredAtUtc, fromIso) < 0)
                opening += movement.DebitMinor - movement.CreditMinor;
        }

        var period = movements
            .Where(m => string.CompareOrdinal(m.OccurredAtUtc, fromIso) >= 0
                        && string.CompareOrdinal(m.OccurredAtUtc, toIso) < 0)
            .OrderBy(m => m.OccurredAtUtc, StringComparer.Ordinal)
            .ThenBy(m => m.SortOrder)
            .ThenBy(m => m.Reference, StringComparer.Ordinal)
            .ToList();

        var statement = new PartyStatement
        {
            PartyId = party.Id,
            PartyName = party.Name,
            PartyCode = party.Code,
            OpeningBalanceMinor = opening
        };

        var running = opening;
        statement.Lines.Add(new PartyStatementLine
        {
            OccurredAtUtc = fromIso,
            Kind = PartyStatementKinds.Opening,
            KindLabel = "رصيد افتتاحي للفترة",
            Reference = "—",
            Description = "الرصيد قبل بداية الفترة",
            RunningBalanceMinor = running,
            SortOrder = 0
        });

        foreach (var movement in period)
        {
            running += movement.DebitMinor - movement.CreditMinor;
            statement.PeriodDebitMinor += movement.DebitMinor;
            statement.PeriodCreditMinor += movement.CreditMinor;
            statement.PeriodRefundMinor += movement.RefundMinor;
            statement.Lines.Add(new PartyStatementLine
            {
                OccurredAtUtc = movement.OccurredAtUtc,
                Kind = movement.Kind,
                KindLabel = movement.KindLabel,
                Reference = movement.Reference,
                Description = movement.Description,
                DebitMinor = movement.DebitMinor,
                CreditMinor = movement.CreditMinor,
                RefundMinor = movement.RefundMinor,
                RunningBalanceMinor = running,
                SortOrder = movement.SortOrder
            });
        }

        statement.ClosingBalanceMinor = running;
        return statement;
    }

    private static void LoadSupplierOpening(SqliteConnection conn, string supplierId, string? currency, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT CreatedAtUtc, IFNULL(ForeignAmountMinor, AmountMinor)
            FROM SupplierOpeningBalances
            WHERE SupplierId = @Id AND IFNULL(CurrencyCode, '') = @Currency;
            """;
        cmd.Parameters.AddWithValue("@Currency", currency ?? "");
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            movements.Add(new RawMovement(
                reader.GetString(0), PartyStatementKinds.Opening, "رصيد افتتاحي",
                SupplierOpeningBalance.DisplayName, "رصيد افتتاحي للمورد",
                reader.GetInt64(1), 0, 0, 1));
        }
    }

    private static void LoadPurchases(SqliteConnection conn, string supplierId, string? currency, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT PurchaseDateUtc, InvoiceNumber, IFNULL(ForeignTotalMinor, TotalCostMinor)
            FROM Purchases
            WHERE SupplierId = @Id AND IFNULL(CurrencyCode, '') = @Currency;
            """;
        cmd.Parameters.AddWithValue("@Currency", currency ?? "");
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            movements.Add(new RawMovement(
                reader.GetString(0), PartyStatementKinds.Invoice, "مشتريات",
                reader.GetString(1), "فاتورة مشتريات",
                reader.GetInt64(2), 0, 0, 2));
        }
    }

    private static void LoadPurchasePayments(SqliteConnection conn, string supplierId, string? currency, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, p.PaidAtUtc, COALESCE(p.PaymentNumber, p.Id), IFNULL(p.DebtForeignMinor, p.AmountMinor), IFNULL(p.Notes, ''),
                   CASE WHEN IFNULL(p.PaidCurrencyCode, '') <> IFNULL(p.DebtCurrencyCode, '') THEN p.PaidMinor END, p.PaidCurrencyCode
            FROM PurchasePayments p
            WHERE p.SupplierId = @Id AND IFNULL(p.DebtCurrencyCode, '') = @Currency;
            """;
        cmd.Parameters.AddWithValue("@Currency", currency ?? "");
        var baseSymbol = LedgerWriter.CurrencySymbol(conn, null);
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var reader = cmd.ExecuteReader();
        var rows = new List<(string Id, string At, string Ref, long Amount, string Notes)>();
        while (reader.Read())
        {
            var notes = reader.GetString(4);
            if (!reader.IsDBNull(5))
            {
                var paid = "دُفع " + Money.FormatPlain(reader.GetInt64(5), reader.IsDBNull(6) ? baseSymbol : reader.GetString(6));
                notes = string.IsNullOrWhiteSpace(notes) ? paid : notes + " · " + paid;
            }
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), notes));
        }
        reader.Close();

        foreach (var row in rows)
        {
            var alloc = LoadPurchasePaymentAllocations(conn, row.Id, currency ?? baseSymbol);
            var description = string.IsNullOrWhiteSpace(row.Notes) ? alloc : row.Notes + (string.IsNullOrWhiteSpace(alloc) ? "" : " · " + alloc);
            movements.Add(new RawMovement(
                row.At, PartyStatementKinds.Payment, "دفعة",
                row.Ref, string.IsNullOrWhiteSpace(description) ? "سداد مورد" : description,
                0, row.Amount, 0, 3));
        }
    }

    private static void LoadPurchaseReturns(SqliteConnection conn, string supplierId, string? currency, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.ReturnDateUtc, r.ReturnNumber,
                   CASE WHEN p.CurrencyCode IS NULL THEN r.DebtCancelledMinor ELSE r.ForeignDebtCancelledMinor END,
                   r.RefundMinor, p.InvoiceNumber, p.ExchangeRate,
                   CASE WHEN r.RefundCurrencyCode = p.CurrencyCode THEN r.RefundForeignMinor END, r.SupplierCreditMinor
            FROM PurchaseReturns r
            INNER JOIN Purchases p ON p.Id = r.PurchaseId
            WHERE p.SupplierId = @Id AND IFNULL(p.CurrencyCode, '') = @Currency;
            """;
        cmd.Parameters.AddWithValue("@Currency", currency ?? "");
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var at = reader.GetString(0);
            var number = reader.GetString(1);
            var debt = reader.GetInt64(2);
            var refund = reader.GetInt64(3);
            if (refund > 0 && ExchangeRules.ParseRate(reader.IsDBNull(5) ? null : reader.GetString(5)) is { } rate)
                refund = reader.IsDBNull(6) ? ExchangeRules.FromBase(refund, rate) : reader.GetInt64(6);
            var invoice = reader.GetString(4);
            if (debt > 0)
            {
                movements.Add(new RawMovement(
                    at, PartyStatementKinds.DebtCancel, "إلغاء دين",
                    number, "مرتجع مشتريات للفاتورة " + invoice,
                    0, debt, 0, 4));
            }

            if (refund > 0 && reader.GetInt64(7) > 0)
            {
                // Nothing was handed over yet, so no amount goes into the refund column.
                movements.Add(new RawMovement(
                    at, PartyStatementKinds.CreditKept, "رصيد لي",
                    number, $"بقي لي عند المورد {Money.FormatPlain(refund, currency ?? LedgerWriter.CurrencySymbol(conn, null))} عن الفاتورة {invoice}",
                    0, 0, 0, 5));
            }
            else if (refund > 0)
            {
                movements.Add(new RawMovement(
                    at, PartyStatementKinds.Refund, "رد مبلغ",
                    number, "رد من المورد عن الفاتورة " + invoice,
                    0, 0, refund, 5));
            }
        }
    }

    /// <summary>Money received from the credit, in the currency of the credit.</summary>
    private static void LoadCreditReceipts(SqliteConnection conn, string supplierId, string? currency, List<RawMovement> movements)
    {
        foreach (var receipt in SupplierCreditLedger.Movements(conn, null, supplierId))
        {
            if (receipt.Kind != SupplierCreditKinds.Receipt || !ExchangeRules.SameCurrency(receipt.CurrencyCode, currency))
                continue;
            movements.Add(new RawMovement(
                receipt.OccurredAtUtc, PartyStatementKinds.CreditReceipt, "استلام رصيد",
                receipt.ReceiptNumber ?? "—", receipt.Notes ?? "استلام من رصيدي عند المورد",
                0, 0, -receipt.NativeMinor, 6));
        }
    }

    private static void LoadCustomerOpening(SqliteConnection conn, string customerId, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT CreatedAtUtc, AmountMinor
            FROM CustomerOpeningDebts
            WHERE CustomerId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            movements.Add(new RawMovement(
                reader.GetString(0), PartyStatementKinds.Opening, "دين افتتاحي",
                "دين افتتاحي", "دين افتتاحي للعميل",
                reader.GetInt64(1), 0, 0, 1));
        }
    }

    private static void LoadSales(SqliteConnection conn, string customerId, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT SaleDateUtc, InvoiceNumber, NetTotalMinor, Status, VoidedAtUtc
            FROM Sales
            WHERE CustomerId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var invoice = reader.GetString(1);
            var net = reader.GetInt64(2);
            movements.Add(new RawMovement(
                reader.GetString(0), PartyStatementKinds.Invoice, "مبيعات",
                invoice, "فاتورة بيع",
                net, 0, 0, 2));

            if (reader.GetString(3) == SaleStatuses.Voided && !reader.IsDBNull(4))
            {
                movements.Add(new RawMovement(
                    reader.GetString(4), PartyStatementKinds.Void, "إلغاء فاتورة",
                    invoice, "إلغاء فاتورة بيع",
                    0, net, 0, 6));
            }
        }
    }

    private static void LoadSalePayments(SqliteConnection conn, string customerId, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, PaidAtUtc, COALESCE(PaymentNumber, Id), AmountMinor, IFNULL(Notes, '')
            FROM SalePayments
            WHERE CustomerId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var reader = cmd.ExecuteReader();
        var rows = new List<(string Id, string At, string Ref, long Amount, string Notes)>();
        while (reader.Read())
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4)));
        reader.Close();

        foreach (var row in rows)
        {
            var alloc = LoadCollectionAllocations(conn, row.Id);
            var description = string.IsNullOrWhiteSpace(row.Notes) ? alloc : row.Notes + (string.IsNullOrWhiteSpace(alloc) ? "" : " · " + alloc);
            movements.Add(new RawMovement(
                row.At, PartyStatementKinds.Payment, "تحصيل",
                row.Ref, string.IsNullOrWhiteSpace(description) ? "تحصيل من العميل" : description,
                0, row.Amount, 0, 3));
        }
    }

    private static void LoadSaleReturns(SqliteConnection conn, string customerId, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.ReturnDateUtc, r.ReturnNumber, r.DebtCancelledMinor, r.RefundMinor, s.InvoiceNumber
            FROM SaleReturns r
            INNER JOIN Sales s ON s.Id = r.SaleId
            WHERE s.CustomerId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            AddReturnMovements(movements, reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), "مرتجع للفاتورة " + reader.GetString(4));
    }

    private static void LoadQuickSaleReturns(SqliteConnection conn, string customerId, List<RawMovement> movements)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ReturnDateUtc, ReturnNumber, DebtCancelledMinor, RefundMinor
            FROM QuickSaleReturns
            WHERE CustomerId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            AddReturnMovements(movements, reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), "مرتجع سريع");
    }

    private static void AddReturnMovements(
        List<RawMovement> movements,
        string at,
        string number,
        long debt,
        long refund,
        string description)
    {
        if (debt > 0)
        {
            movements.Add(new RawMovement(
                at, PartyStatementKinds.DebtCancel, "إلغاء دين",
                number, description, 0, debt, 0, 4));
        }

        if (refund > 0)
        {
            movements.Add(new RawMovement(
                at, PartyStatementKinds.Refund, "رد مبلغ",
                number, description, 0, 0, refund, 5));
        }
    }

    private static string LoadPurchasePaymentAllocations(SqliteConnection conn, string paymentId, string symbol)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(p.InvoiceNumber, ''), IFNULL(a.ForeignMinor, a.AmountMinor), NULL
            FROM PurchasePaymentAllocations a
            LEFT JOIN Purchases p ON p.Id = a.PurchaseId
            WHERE a.PaymentId = @Id
            UNION ALL
            SELECT @OpeningName, IFNULL(o.ForeignMinor, o.AmountMinor), o.OpeningBalanceId
            FROM SupplierOpeningBalancePaymentAllocations o
            WHERE o.PaymentId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", paymentId);
        cmd.Parameters.AddWithValue("@OpeningName", SupplierOpeningBalance.DisplayName);
        return JoinAllocations(cmd, symbol);
    }

    private static string LoadCollectionAllocations(SqliteConnection conn, string paymentId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(s.InvoiceNumber, ''), a.AmountMinor, NULL
            FROM SalePaymentAllocations a
            LEFT JOIN Sales s ON s.Id = a.SaleId
            WHERE a.PaymentId = @Id
            UNION ALL
            SELECT 'دين افتتاحي', o.AmountMinor, o.OpeningDebtId
            FROM CustomerOpeningDebtPaymentAllocations o
            WHERE o.PaymentId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", paymentId);
        return JoinAllocations(cmd, LedgerWriter.CurrencySymbol(conn, null));
    }

    private static string JoinAllocations(SqliteCommand cmd, string currency)
    {
        var parts = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var label = reader.IsDBNull(0) || string.IsNullOrWhiteSpace(reader.GetString(0)) ? "تخصيص" : reader.GetString(0);
            parts.Add(label + ": " + Money.Format(reader.GetInt64(1), currency));
        }

        return string.Join("، ", parts);
    }

    private static void AddAging(
        Dictionary<string, CustomerAgingRow> rows,
        string customerId,
        string occurredAtUtc,
        long remainingMinor,
        DateTime asOfLocal)
    {
        if (remainingMinor <= 0 || !rows.TryGetValue(customerId, out var row))
            return;

        var days = (asOfLocal - UtcClock.ParseUtc(occurredAtUtc).ToLocalTime().Date).Days;
        if (days < 0)
            days = 0;
        if (days <= 30)
            row.CurrentMinor += remainingMinor;
        else if (days <= 60)
            row.Days31To60Minor += remainingMinor;
        else if (days <= 90)
            row.Days61To90Minor += remainingMinor;
        else
            row.Over90Minor += remainingMinor;
    }

    private static PartyRef? LoadSupplier(SqliteConnection conn, string supplierId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Code FROM Suppliers WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new PartyRef(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    private static PartyRef? LoadCustomer(SqliteConnection conn, string customerId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Code FROM Customers WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new PartyRef(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    internal static (string FromUtcIso, string ToUtcExclusiveIso) ToUtcRange(DateTime localFrom, DateTime localTo)
    {
        var startLocal = DateTime.SpecifyKind(
            new DateTime(localFrom.Year, localFrom.Month, localFrom.Day, localFrom.Hour, localFrom.Minute, localFrom.Second),
            DateTimeKind.Local);
        var endLocal = DateTime.SpecifyKind(
            new DateTime(localTo.Year, localTo.Month, localTo.Day, localTo.Hour, localTo.Minute, localTo.Second),
            DateTimeKind.Local);

        if (endLocal < startLocal)
            (startLocal, endLocal) = (endLocal, startLocal);

        var endExclusiveLocal = localTo.TimeOfDay == TimeSpan.Zero
            ? endLocal.Date.AddDays(1)
            : localTo.Second == 0 && localTo.Millisecond == 0
                ? endLocal.AddMinutes(1)
                : endLocal.AddSeconds(1);

        return (UtcClock.ToIso(startLocal.ToUniversalTime()), UtcClock.ToIso(endExclusiveLocal.ToUniversalTime()));
    }

    private readonly record struct PartyRef(string Id, string Name, string? Code);

    private readonly record struct RawMovement(
        string OccurredAtUtc,
        string Kind,
        string KindLabel,
        string Reference,
        string Description,
        long DebitMinor,
        long CreditMinor,
        long RefundMinor,
        int SortOrder);
}
