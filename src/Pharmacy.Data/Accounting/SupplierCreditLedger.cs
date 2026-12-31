using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Purchases;

namespace Pharmacy.Data.Accounting;

/// <summary>Reads and writes what suppliers hold for the pharmacy. The balance is always the sum of the movements.</summary>
internal static class SupplierCreditLedger
{
    /// <summary>Open balances per supplier, base currency first.</summary>
    public static Dictionary<string, List<SupplierCreditBalance>> Load(
        SqliteConnection conn, SqliteTransaction? tx = null, string? supplierId = null, string? beforeUtc = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT SupplierId, CurrencyCode, SUM(AmountMinor), SUM(ForeignMinor)
            FROM SupplierCreditMovements
            WHERE (@Id IS NULL OR SupplierId = @Id) AND (@Before IS NULL OR OccurredAtUtc < @Before)
            GROUP BY SupplierId, CurrencyCode
            HAVING COALESCE(SUM(ForeignMinor), SUM(AmountMinor)) > 0
            ORDER BY CurrencyCode;
            """;
        cmd.Parameters.AddWithValue("@Id", (object?)supplierId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Before", (object?)beforeUtc ?? DBNull.Value);
        var map = new Dictionary<string, List<SupplierCreditBalance>>(StringComparer.Ordinal);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!map.TryGetValue(r.GetString(0), out var list))
                map[r.GetString(0)] = list = [];
            list.Add(new SupplierCreditBalance(
                r.IsDBNull(1) ? null : r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetInt64(3)));
        }
        return map;
    }

    /// <summary>Checks that the part is available and returns the base value that leaves with it.</summary>
    public static long Release(SqliteConnection conn, SqliteTransaction tx, string? supplierId, string? currency, long partMinor)
    {
        if (string.IsNullOrWhiteSpace(supplierId))
            throw new ArgumentException(SupplierCreditRules.SupplierRequiredMessage);
        var balance = Load(conn, tx, supplierId).GetValueOrDefault(supplierId)
            ?.FirstOrDefault(b => ExchangeRules.SameCurrency(b.CurrencyCode, currency));
        return SupplierCreditRules.Release(balance, partMinor, LedgerWriter.CurrencySymbol(conn, tx));
    }

    /// <summary>Movements of one supplier or of all, oldest first.</summary>
    public static List<SupplierCreditMovement> Movements(SqliteConnection conn, SqliteTransaction? tx, string? supplierId = null, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT m.Id, m.SupplierId, m.Kind, m.ReferenceId, m.ReceiptNumber, m.CurrencyCode, m.AmountMinor, m.ForeignMinor,
                   m.PaymentMethod, m.FinancialAccountId, fa.NameAr, m.ReceivedCurrencyCode, m.ReceivedMinor, m.Notes,
                   m.ClientRequestId, m.RecordedByUserId, m.OccurredAtUtc
            FROM SupplierCreditMovements m
            LEFT JOIN FinancialAccounts fa ON fa.Id = m.FinancialAccountId
            WHERE (@Supplier IS NULL OR m.SupplierId = @Supplier) AND (@Id IS NULL OR m.Id = @Id)
            ORDER BY m.rowid;
            """;
        cmd.Parameters.AddWithValue("@Supplier", (object?)supplierId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Id", (object?)id ?? DBNull.Value);
        var list = new List<SupplierCreditMovement>();
        using var r = cmd.ExecuteReader();
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        long? Number(int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
        while (r.Read())
        {
            list.Add(new SupplierCreditMovement
            {
                Id = r.GetString(0),
                SupplierId = r.GetString(1),
                Kind = r.GetString(2),
                ReferenceId = Text(3),
                ReceiptNumber = Text(4),
                CurrencyCode = Text(5),
                AmountMinor = r.GetInt64(6),
                ForeignMinor = Number(7),
                PaymentMethod = Text(8),
                FinancialAccountId = Text(9),
                FinancialAccountNameAr = Text(10),
                ReceivedCurrencyCode = Text(11),
                ReceivedMinor = Number(12),
                Notes = Text(13),
                ClientRequestId = Text(14),
                RecordedByUserId = r.GetString(15),
                OccurredAtUtc = r.GetString(16)
            });
        }
        return list;
    }

    public static string? FindByRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM SupplierCreditMovements WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    public static void Insert(SqliteConnection conn, SqliteTransaction tx, SupplierCreditMovement movement)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO SupplierCreditMovements (
                Id, SupplierId, Kind, ReferenceId, ReceiptNumber, CurrencyCode, AmountMinor, ForeignMinor, PaymentMethod,
                FinancialAccountId, ReceivedCurrencyCode, ReceivedMinor, Notes, ClientRequestId, RecordedByUserId, OccurredAtUtc)
            VALUES (
                @Id, @Supplier, @Kind, @Reference, @Number, @Currency, @Amount, @Foreign, @Method,
                @Account, @ReceivedCurrency, @Received, @Notes, @Request, @User, @At);
            """;
        void Add(string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        Add("@Id", movement.Id);
        Add("@Supplier", movement.SupplierId);
        Add("@Kind", movement.Kind);
        Add("@Reference", movement.ReferenceId);
        Add("@Number", movement.ReceiptNumber);
        Add("@Currency", movement.CurrencyCode);
        Add("@Amount", movement.AmountMinor);
        Add("@Foreign", movement.ForeignMinor);
        Add("@Method", movement.PaymentMethod);
        Add("@Account", movement.FinancialAccountId);
        Add("@ReceivedCurrency", movement.ReceivedCurrencyCode);
        Add("@Received", movement.ReceivedMinor);
        Add("@Notes", movement.Notes);
        Add("@Request", movement.ClientRequestId);
        Add("@User", movement.RecordedByUserId);
        Add("@At", movement.OccurredAtUtc);
        cmd.ExecuteNonQuery();
    }
}
