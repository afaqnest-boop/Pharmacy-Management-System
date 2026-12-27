using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Accounting;

/// <summary>Exchange rates the manager sets for money that customers hand over or get back. Cashiers cannot change them.</summary>
public static class SaleRateStore
{
    private const string Key = "SaleExchangeRates";

    public const string ChangedMessage = "سعر الصرف المستخدم لا يطابق السعر الذي حدده المدير. أغلق النافذة وافتحها من جديد.";

    public static string MissingMessage(string currency) =>
        $"لم يحدد المدير سعر صرف {currency}. يحدده من المحاسبة، ثم الحسابات المالية، ثم أسعار الصرف.";

    public static Dictionary<string, decimal> Load(SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Value FROM AppSettings WHERE Key = @Key;";
        cmd.Parameters.AddWithValue("@Key", Key);
        var rates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (cmd.ExecuteScalar() is not string { Length: > 0 } json)
            return rates;
        foreach (var (currency, text) in JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [])
        {
            if (ExchangeRules.ParseRate(text) is { } rate)
                rates[CurrencyCatalog.Clean(currency)] = rate;
        }
        return rates;
    }

    public static void Save(SqliteConnection conn, SqliteTransaction tx, IReadOnlyDictionary<string, decimal> rates, string now)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES (@Key, @Value, 0, @Now)
            ON CONFLICT(Key) DO UPDATE SET Value = @Value, UpdatedAtUtc = @Now;
            """;
        cmd.Parameters.AddWithValue("@Key", Key);
        cmd.Parameters.AddWithValue("@Value", JsonSerializer.Serialize(
            rates.ToDictionary(r => r.Key, r => r.Value.ToString(CultureInfo.InvariantCulture))));
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The manager's rate, or an error the cashier can act on.</summary>
    public static decimal Require(SqliteConnection conn, SqliteTransaction tx, string currency) =>
        Load(conn, tx).TryGetValue(CurrencyCatalog.Clean(currency), out var rate)
            ? rate
            : throw new InvalidOperationException(MissingMessage(currency));

    /// <summary>Refuses a tender that was valued at any other rate.</summary>
    public static void RequireMatch(SqliteConnection conn, SqliteTransaction tx, string currency, decimal used)
    {
        if (Require(conn, tx, currency) != used)
            throw new InvalidOperationException(ChangedMessage);
    }

    /// <summary>Refuses a refund that hands over anything but the manager's rate.</summary>
    public static void RequireRefund(SqliteConnection conn, SqliteTransaction tx, string? currency, long refundMinor, long? foreignMinor)
    {
        if (currency is not null && ExchangeRules.FromBase(refundMinor, Require(conn, tx, currency)) != foreignMinor)
            throw new InvalidOperationException(ChangedMessage);
    }
}
