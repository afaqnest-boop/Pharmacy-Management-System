using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Accounting;

/// <summary>
/// Posts one balanced journal entry in the caller's transaction.
/// A repeated source is ignored so a document cannot be recorded twice.
/// </summary>
public static class LedgerWriter
{
    public const string NegativeCashMessage = "لا يمكن أن يصبح رصيد الصندوق سالباً. أعد العد أو سجّل المقبوضات الناقصة أولاً.";
    public const string ClosedPeriodMessage = "الفترة المحاسبية مغلقة. التصحيح يتم بقيد عكسي بتاريخ اليوم.";
    public const string MissingAccountMessage = "الحساب المحاسبي غير موجود.";

    public static string? Post(SqliteConnection conn, SqliteTransaction tx, JournalEntryDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!IsEnabled(conn, tx))
            return null;
        if (string.IsNullOrWhiteSpace(draft.ResponsibleUserId))
            throw new InvalidOperationException("المستخدم المسؤول عن القيد غير محدد.");

        var existing = FindEntryId(conn, tx, draft.SourceType, draft.SourceId, draft.SourcePurpose);
        if (existing is not null)
            return existing;

        if (draft.Lines.Count == 0)
            return null;

        draft.Lines = ForeignLedger.Prepare(conn, tx, draft.Lines);
        JournalValidator.Validate(draft.Lines);
        var custody = CashierCustody.Authorize(conn, tx, draft);

        var now = string.IsNullOrWhiteSpace(draft.EntryDateUtc) ? UtcClock.NowIso() : draft.EntryDateUtc;
        var businessDate = BusinessDate(now);
        EnsurePeriodOpen(conn, tx, businessDate, draft.IsOpeningBalance);

        var entryId = Guid.NewGuid().ToString("D");
        var seq = SqliteUnitOfWork.NextSequence(conn, tx, "JournalEntry");
        var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
        var year = UtcClock.ParseUtc(now).Year;
        var entrySeq = SqliteUnitOfWork.NextSequence(conn, tx, $"JournalNumber_{year}");
        var entryNumber = $"JE-{deviceCode}-{year}-{entrySeq:D6}";

        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO JournalEntries (
                    Id, EntryNumber, JournalSeq, EntryDateUtc, BusinessDate,
                    SourceType, SourceId, SourcePurpose, Description, ResponsibleUserId,
                    ReversesEntryId, ClientRequestId, IsOpeningBalance, CreatedAtUtc)
                VALUES (
                    @Id, @Number, @Seq, @Date, @Business,
                    @SourceType, @SourceId, @Purpose, @Description, @UserId,
                    @Reverses, @ClientRequestId, @Opening, @Now);
                """;
            ins.Parameters.AddWithValue("@Id", entryId);
            ins.Parameters.AddWithValue("@Number", entryNumber);
            ins.Parameters.AddWithValue("@Seq", seq);
            ins.Parameters.AddWithValue("@Date", now);
            ins.Parameters.AddWithValue("@Business", businessDate);
            ins.Parameters.AddWithValue("@SourceType", draft.SourceType);
            ins.Parameters.AddWithValue("@SourceId", draft.SourceId);
            ins.Parameters.AddWithValue("@Purpose", draft.SourcePurpose);
            ins.Parameters.AddWithValue("@Description", draft.Description);
            ins.Parameters.AddWithValue("@UserId", draft.ResponsibleUserId);
            ins.Parameters.AddWithValue("@Reverses", (object?)draft.ReversesEntryId ?? DBNull.Value);
            ins.Parameters.AddWithValue("@ClientRequestId", (object?)draft.ClientRequestId ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Opening", draft.IsOpeningBalance ? 1 : 0);
            ins.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            ins.ExecuteNonQuery();
        }

        var lineNo = 0;
        foreach (var line in draft.Lines)
        {
            lineNo++;
            using var insLine = conn.CreateCommand();
            insLine.Transaction = tx;
            insLine.CommandText = """
                INSERT INTO JournalLines (
                    Id, JournalEntryId, LineNo, AccountId, DebitMinor, CreditMinor,
                    PaymentMethod, PartyType, PartyId, Memo, CurrencyCode, ForeignMinor)
                VALUES (
                    @Id, @EntryId, @LineNo, @AccountId, @Debit, @Credit,
                    @Method, @PartyType, @PartyId, @Memo, @Currency, @Foreign);
                """;
            insLine.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
            insLine.Parameters.AddWithValue("@EntryId", entryId);
            insLine.Parameters.AddWithValue("@LineNo", lineNo);
            insLine.Parameters.AddWithValue("@AccountId", ResolveAccountId(conn, tx, line.AccountCode));
            insLine.Parameters.AddWithValue("@Debit", line.DebitMinor);
            insLine.Parameters.AddWithValue("@Credit", line.CreditMinor);
            insLine.Parameters.AddWithValue("@Method", (object?)line.PaymentMethod ?? DBNull.Value);
            insLine.Parameters.AddWithValue("@PartyType", (object?)line.PartyType ?? DBNull.Value);
            insLine.Parameters.AddWithValue("@PartyId", (object?)line.PartyId ?? DBNull.Value);
            insLine.Parameters.AddWithValue("@Memo", (object?)line.Memo ?? DBNull.Value);
            insLine.Parameters.AddWithValue("@Currency", (object?)line.CurrencyCode ?? DBNull.Value);
            insLine.Parameters.AddWithValue("@Foreign", (object?)line.ForeignMinor ?? DBNull.Value);
            insLine.ExecuteNonQuery();
        }

        AssertBalanced(conn, tx, entryId);
        AssertCashNonNegative(conn, tx);
        CashierCustody.Record(conn, tx, custody, entryId);

        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.JournalEntry, entryId, SyncOperations.Append, new
        {
            EntryId = entryId,
            draft.SourceType,
            draft.SourceId,
            draft.SourcePurpose,
            draft.Description,
            Lines = draft.Lines
        });

        return entryId;
    }

    public static string? FindEntryId(SqliteConnection conn, SqliteTransaction tx, string sourceType, string sourceId, string purpose)
    {
        if (!TableReady(conn, tx))
            return null;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id FROM JournalEntries
            WHERE SourceType = @Type AND SourceId = @Id AND SourcePurpose = @Purpose
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Type", sourceType);
        cmd.Parameters.AddWithValue("@Id", sourceId);
        cmd.Parameters.AddWithValue("@Purpose", purpose);
        return cmd.ExecuteScalar()?.ToString();
    }

    public static List<JournalLineDraft> LoadLines(SqliteConnection conn, SqliteTransaction tx, string entryId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT a.Code, l.DebitMinor, l.CreditMinor, l.PaymentMethod, l.PartyType, l.PartyId, l.Memo, l.CurrencyCode, l.ForeignMinor
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            WHERE l.JournalEntryId = @Id
            ORDER BY l.LineNo;
            """;
        cmd.Parameters.AddWithValue("@Id", entryId);
        var lines = new List<JournalLineDraft>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(new JournalLineDraft
            {
                AccountCode = reader.GetString(0),
                DebitMinor = reader.GetInt64(1),
                CreditMinor = reader.GetInt64(2),
                PaymentMethod = reader.IsDBNull(3) ? null : reader.GetString(3),
                PartyType = reader.IsDBNull(4) ? null : reader.GetString(4),
                PartyId = reader.IsDBNull(5) ? null : reader.GetString(5),
                Memo = reader.IsDBNull(6) ? null : reader.GetString(6),
                CurrencyCode = reader.IsDBNull(7) ? null : reader.GetString(7),
                ForeignMinor = reader.IsDBNull(8) ? null : reader.GetInt64(8)
            });
        }

        return lines;
    }

    public static long AccountBalance(SqliteConnection conn, SqliteTransaction? tx, string accountCode)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0)
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            WHERE a.Code = @Code;
            """;
        cmd.Parameters.AddWithValue("@Code", accountCode);
        var debitNormal = Convert.ToInt64(cmd.ExecuteScalar());
        return debitNormal;
    }

    public static long CashBalanceThrough(SqliteConnection conn, SqliteTransaction tx, long throughSeq)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0)
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE a.Code = @Code AND e.JournalSeq <= @Seq;
            """;
        cmd.Parameters.AddWithValue("@Code", AccountCodes.Cash);
        cmd.Parameters.AddWithValue("@Seq", throughSeq);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public static long MaxJournalSeq(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COALESCE(MAX(JournalSeq), 0) FROM JournalEntries;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public static string? ReadSetting(SqliteConnection conn, SqliteTransaction? tx, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Value FROM AppSettings WHERE Key = @Key LIMIT 1;";
        cmd.Parameters.AddWithValue("@Key", key);
        return cmd.ExecuteScalar()?.ToString();
    }

    /// <summary>Symbol of the active currency, for messages and activity entries written in this transaction.</summary>
    public static string CurrencySymbol(SqliteConnection conn, SqliteTransaction? tx) =>
        ReadSetting(conn, tx, "CurrencySymbol") is { } symbol && !string.IsNullOrWhiteSpace(symbol) ? symbol : Money.DefaultSymbol;

    public static void WriteSetting(SqliteConnection conn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES (@Key, @Value, 0, @Now)
            ON CONFLICT(Key) DO UPDATE SET Value = @Value, UpdatedAtUtc = @Now;
            """;
        cmd.Parameters.AddWithValue("@Key", key);
        cmd.Parameters.AddWithValue("@Value", value);
        cmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        cmd.ExecuteNonQuery();
    }

    public static bool CashboxOpened(SqliteConnection conn, SqliteTransaction? tx) =>
        string.Equals(ReadSetting(conn, tx, AccountingSettingKeys.CashboxOpened), "true", StringComparison.OrdinalIgnoreCase);

    public static string BusinessDate(string utcIso) =>
        UtcClock.ParseUtc(utcIso).ToLocalTime().ToString("yyyy-MM-dd");

    internal static bool IsEnabled(SqliteConnection conn, SqliteTransaction tx) =>
        TableReady(conn, tx) && !string.IsNullOrWhiteSpace(ReadSetting(conn, tx, AccountingSettingKeys.CutoverUtc));

    private static bool TableReady(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'JournalEntries' LIMIT 1;";
        return cmd.ExecuteScalar() is not null;
    }

    private static void EnsurePeriodOpen(SqliteConnection conn, SqliteTransaction tx, string businessDate, bool opening)
    {
        if (opening)
            return;
        var closed = ReadSetting(conn, tx, AccountingSettingKeys.ClosedThroughBusinessDate);
        if (!string.IsNullOrWhiteSpace(closed) && string.CompareOrdinal(businessDate, closed) <= 0)
            throw new InvalidOperationException(ClosedPeriodMessage);
    }

    private static string ResolveAccountId(SqliteConnection conn, SqliteTransaction tx, string code)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM Accounts WHERE Code = @Code AND IsActive = 1 LIMIT 1;";
        cmd.Parameters.AddWithValue("@Code", code);
        var id = cmd.ExecuteScalar()?.ToString();
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException(MissingAccountMessage + " " + code);
        return id;
    }

    private static void AssertBalanced(SqliteConnection conn, SqliteTransaction tx, string entryId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(SUM(DebitMinor), 0), COALESCE(SUM(CreditMinor), 0), COUNT(*)
            FROM JournalLines WHERE JournalEntryId = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", entryId);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        if (reader.GetInt64(0) != reader.GetInt64(1) || reader.GetInt64(2) < 2)
            throw new InvalidOperationException(JournalValidator.UnbalancedMessage);
    }

    private static void AssertCashNonNegative(SqliteConnection conn, SqliteTransaction tx)
    {
        if (!CashboxOpened(conn, tx))
            return;
        if (AccountBalance(conn, tx, AccountCodes.Cash) < 0)
            throw new InvalidOperationException(NegativeCashMessage);
    }
}
