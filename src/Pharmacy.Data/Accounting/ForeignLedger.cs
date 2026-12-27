using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Accounting;

/// <summary>
/// Foreign amounts on journal lines. Money leaves a foreign account at its average cost, and the difference from
/// the value it settled goes to the exchange gain or loss account inside the same entry.
/// </summary>
public static class ForeignLedger
{
    private const string RatesKey = "ExchangeRates";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Currency of the financial account on this ledger code, or null for the base currency.</summary>
    public static string? CurrencyOf(SqliteConnection conn, SqliteTransaction? tx, string accountCode)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT f.CurrencyCode FROM FinancialAccounts f
            INNER JOIN Accounts a ON a.Id = f.AccountId
            WHERE a.Code = @Code LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Code", accountCode);
        return cmd.ExecuteScalar() as string;
    }

    public static (long Base, long Foreign) Balance(
        SqliteConnection conn, SqliteTransaction? tx, string accountCode, long throughSeq = long.MaxValue)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.DebitMinor - l.CreditMinor), 0), COALESCE(SUM(l.ForeignMinor), 0)
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE a.Code = @Code AND e.JournalSeq <= @Seq;
            """;
        cmd.Parameters.AddWithValue("@Code", accountCode);
        cmd.Parameters.AddWithValue("@Seq", throughSeq);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    /// <summary>Base value carried by the amount about to leave a foreign account.</summary>
    public static long CarryingValue(SqliteConnection conn, SqliteTransaction? tx, string accountCode, long foreignMinor)
    {
        var (value, foreign) = Balance(conn, tx, accountCode);
        if (foreignMinor > foreign)
            throw new InvalidOperationException(ShortageMessage(conn, tx, accountCode, foreign));
        return ExchangeRules.CarryingValue(value, foreign, foreignMinor);
    }

    /// <summary>Checks foreign lines before posting and moves outgoing ones to average cost.</summary>
    internal static List<JournalLineDraft> Prepare(SqliteConnection conn, SqliteTransaction tx, List<JournalLineDraft> lines)
    {
        var prepared = new List<JournalLineDraft>(lines.Count + 1);
        long difference = 0;
        foreach (var line in lines)
        {
            var currency = CurrencyOf(conn, tx, line.AccountCode);
            if (currency is null)
            {
                if (line.ForeignMinor is not null)
                    throw new InvalidOperationException("لا يُسجَّل مبلغ أجنبي على حساب بالعملة الأساسية.");
                prepared.Add(line);
                continue;
            }

            var foreign = line.ForeignMinor ?? 0;
            if (foreign == 0 || foreign > 0 != line.DebitMinor > 0)
                throw new InvalidOperationException(ExchangeRules.ForeignLedgerMessage);
            var credit = foreign < 0 ? CarryingValue(conn, tx, line.AccountCode, -foreign) : 0;
            difference += line.CreditMinor - credit;
            prepared.Add(new JournalLineDraft
            {
                AccountCode = line.AccountCode,
                DebitMinor = line.DebitMinor,
                CreditMinor = credit,
                PaymentMethod = line.PaymentMethod,
                PartyType = line.PartyType,
                PartyId = line.PartyId,
                Memo = line.Memo,
                CurrencyCode = currency,
                ForeignMinor = foreign
            });
        }

        // Settled more than the money cost: a gain. Settled less: a loss.
        if (difference != 0)
            prepared.Add(PostingRules.ExchangeDifference(difference));
        return MergeExchangeLines(prepared);
    }

    /// <summary>Several differences in one entry become one line, and a gain that cancels a loss disappears.</summary>
    private static List<JournalLineDraft> MergeExchangeLines(List<JournalLineDraft> lines)
    {
        static bool IsExchange(JournalLineDraft l) => l.AccountCode is AccountCodes.ExchangeGain or AccountCodes.ExchangeLoss;
        if (lines.Count(IsExchange) < 2)
            return lines;
        var net = lines.Where(IsExchange).Sum(l => l.CreditMinor - l.DebitMinor);
        var merged = lines.Where(l => !IsExchange(l)).ToList();
        if (net != 0)
            merged.Add(PostingRules.ExchangeDifference(net));
        return merged;
    }

    public static IReadOnlyDictionary<string, decimal> LoadRates(SqliteConnection conn, SqliteTransaction? tx) =>
        ParseRates(LedgerWriter.ReadSetting(conn, tx, RatesKey));

    /// <summary>Remembers the last rate per currency, offered as the default next time.</summary>
    public static void RememberRate(SqliteConnection conn, SqliteTransaction tx, string currency, decimal rate)
    {
        var rates = new Dictionary<string, decimal>(LoadRates(conn, tx), StringComparer.OrdinalIgnoreCase)
        {
            [CurrencyCatalog.Clean(currency)] = ExchangeRules.ValidateRate(rate)
        };
        LedgerWriter.WriteSetting(conn, tx, RatesKey, JsonSerializer.Serialize(rates, Json));
    }

    /// <summary>True when an account, debt or payment was ever recorded in <paramref name="currency"/> (any foreign one when null).</summary>
    public static bool IsUsed(SqliteConnection conn, SqliteTransaction tx, string? currency)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT CurrencyCode FROM FinancialAccounts WHERE CurrencyCode IS NOT NULL
            UNION SELECT CurrencyCode FROM Purchases WHERE CurrencyCode IS NOT NULL
            UNION SELECT CurrencyCode FROM SupplierOpeningBalances WHERE CurrencyCode IS NOT NULL;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (currency is null || CurrencyCatalog.Same(reader.GetString(0), currency))
                return true;
        }
        return false;
    }

    private static Dictionary<string, decimal> ParseRates(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            return new(JsonSerializer.Deserialize<Dictionary<string, decimal>>(json, Json) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string ShortageMessage(SqliteConnection conn, SqliteTransaction? tx, string accountCode, long foreign) =>
        $"الرصيد المتاح في الحساب {Money.FormatPlain(Math.Max(0, foreign), CurrencyOf(conn, tx, accountCode))} فقط. "
        + "لا يُسمح برصيد سالب في حساب بعملة أجنبية.";
}
