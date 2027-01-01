using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Accounting;

/// <summary>
/// Keeps cashier boxes and shifts consistent at the one place every movement passes: the journal. A cashier box moves
/// only inside its own open shift, a cashier on shifts never moves another drawer, and every linked entry belongs to
/// exactly one shift.
/// </summary>
public static class CashierCustody
{
    internal sealed record Decision(string? ShiftId, IReadOnlyList<Box> Touched);

    internal sealed record Box(string Id, string FinancialAccountId, string AccountCode, string NameAr, string CurrencyCode, string? UserId, string? ShiftId);

    private static readonly HashSet<string> ShiftSources = new(StringComparer.Ordinal)
    {
        JournalSourceTypes.Sale, JournalSourceTypes.SalePayment, JournalSourceTypes.SaleReturn,
        JournalSourceTypes.QuickSaleReturn, JournalSourceTypes.FinancialTransfer
    };

    // ── Checks used before a document is written ────────────────────────────

    public static bool IsOnShifts(SqliteConnection conn, SqliteTransaction? tx, string? userId) =>
        !string.IsNullOrWhiteSpace(userId)
        && Text(conn, tx, "SELECT 1 FROM CashierProfiles WHERE UserId = @Id AND IsActive = 1;", userId) is not null;

    public static string? OpenShiftId(SqliteConnection conn, SqliteTransaction? tx, string userId) =>
        Text(conn, tx, "SELECT Id FROM CashierShifts WHERE CashierUserId = @Id AND Status = 'Open';", userId);

    /// <summary>A cashier on shifts sells and collects, by any payment method, only inside an open shift.</summary>
    public static void RequireShift(SqliteConnection conn, SqliteTransaction tx, string? userId)
    {
        if (IsOnShifts(conn, tx, userId) && OpenShiftId(conn, tx, userId!) is null)
            throw new InvalidOperationException(CashierShiftRules.ShiftRequiredMessage);
    }

    /// <summary>
    /// Cash account of a cashier on shifts: the requested own box, or the riyal box when none was chosen.
    /// Null for everyone else, who keep the shared cashbox.
    /// </summary>
    public static string? OwnCashAccount(SqliteConnection conn, SqliteTransaction tx, string? userId, string? requestedAccountId)
    {
        if (!IsOnShifts(conn, tx, userId))
            return null;
        var shiftId = OpenShiftId(conn, tx, userId!) ?? throw new InvalidOperationException(CashierShiftRules.ShiftRequiredMessage);
        var own = LoadBoxes(conn, tx).Where(b => b.ShiftId == shiftId).ToList();
        var requested = requestedAccountId?.Trim();
        if (string.IsNullOrEmpty(requested))
            return own.FirstOrDefault(b => CashierShiftRules.IsBase(b.CurrencyCode))?.FinancialAccountId
                ?? throw new InvalidOperationException(CashierShiftRules.YerBoxRequiredMessage);
        return own.FirstOrDefault(b => b.FinancialAccountId == requested)?.FinancialAccountId
            ?? throw new InvalidOperationException(CashierShiftRules.OwnBoxOnlyMessage);
    }

    /// <summary>Other users reach a cashier box only for an authorised refund, while its shift is open.</summary>
    public static void RequireUsableBy(SqliteConnection conn, SqliteTransaction tx, string? financialAccountId, bool shiftRefund)
    {
        if (string.IsNullOrWhiteSpace(financialAccountId))
            return;
        var box = LoadBoxes(conn, tx).FirstOrDefault(b => b.FinancialAccountId == financialAccountId.Trim());
        if (box is null)
            return;
        if (!shiftRefund)
            throw new InvalidOperationException(CashierShiftRules.BoxProtectedMessage);
        if (box.ShiftId is null)
            throw new InvalidOperationException(CashierShiftRules.BoxClosedMessage);
    }

    public static bool IsBox(SqliteConnection conn, SqliteTransaction? tx, string financialAccountId) =>
        Text(conn, tx, "SELECT 1 FROM CashierBoxes WHERE FinancialAccountId = @Id;", financialAccountId) is not null;

    /// <summary>A box that is stopped is empty and belongs to no cashier.</summary>
    public static bool IsActiveBox(SqliteConnection conn, SqliteTransaction? tx, string financialAccountId) =>
        Text(conn, tx, "SELECT 1 FROM CashierBoxes WHERE FinancialAccountId = @Id AND IsActive = 1;", financialAccountId) is not null;

    /// <summary>The account of the box, or the one it hands over to, was stopped.</summary>
    public static bool HasStoppedAccount(SqliteConnection conn, SqliteTransaction? tx, string boxId) =>
        Text(conn, tx, """
            SELECT 1 FROM CashierBoxes b INNER JOIN FinancialAccounts f ON f.Id IN (b.FinancialAccountId, b.MainFinancialAccountId)
            WHERE b.Id = @Id AND f.IsActive = 0 LIMIT 1;
            """, boxId) is not null;

    public static bool ReceivesHandovers(SqliteConnection conn, SqliteTransaction? tx, string financialAccountId) =>
        Text(conn, tx, "SELECT 1 FROM CashierBoxes WHERE MainFinancialAccountId = @Id AND IsActive = 1 LIMIT 1;", financialAccountId) is not null;

    public static bool AnyBox(SqliteConnection conn, SqliteTransaction tx) =>
        Text(conn, tx, "SELECT 1 FROM CashierBoxes LIMIT 1;", "") is not null;

    // ── Journal hooks ───────────────────────────────────────────────────────

    internal static Decision? Authorize(SqliteConnection conn, SqliteTransaction tx, JournalEntryDraft draft)
    {
        // Migrations older than 41 also post entries.
        if (Text(conn, tx, "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'CashierBoxes';", "") is null)
            return null;
        var boxes = LoadBoxes(conn, tx);
        if (boxes.Count == 0)
            return null;

        var codes = draft.Lines.Select(l => l.AccountCode).ToHashSet(StringComparer.Ordinal);
        var touched = boxes.Where(b => codes.Contains(b.AccountCode)).ToList();
        if (draft.MovesCashierCustody)
        {
            // The approval belongs to the shift that is already closed, and an opening float to one that has not started.
            var shift = draft.SourceType == JournalSourceTypes.FinancialTransfer && !draft.ReservesCashierFloat ? touched.FirstOrDefault()?.ShiftId : null;
            return new Decision(shift, draft.SourceType == JournalSourceTypes.ShiftHandover ? [] : touched);
        }

        var onShifts = IsOnShifts(conn, tx, draft.ResponsibleUserId);
        if (touched.Count > 0)
        {
            if (touched.Any(b => b.ShiftId is null) || touched.Select(b => b.ShiftId).Distinct().Count() > 1)
                throw new InvalidOperationException(CashierShiftRules.BoxClosedMessage);
            var allowed = touched[0].UserId == draft.ResponsibleUserId
                ? draft.SourceType == JournalSourceTypes.SalePayment
                : !onShifts && draft.SourceType is JournalSourceTypes.SaleReturn or JournalSourceTypes.QuickSaleReturn;
            if (!allowed)
                throw new InvalidOperationException(CashierShiftRules.BoxProtectedMessage);
        }

        if (!onShifts)
            return touched.Count == 0 ? null : new Decision(touched[0].ShiftId, touched);

        // The other direction: nothing a cashier on shifts records may reach the shared or a foreign main drawer.
        var own = touched.Select(b => b.AccountCode).ToHashSet(StringComparer.Ordinal);
        if (codes.Any(code => !own.Contains(code) && IsCashAccount(conn, tx, code)))
            throw new InvalidOperationException(CashierShiftRules.OwnBoxOnlyMessage);
        if (!ShiftSources.Contains(draft.SourceType))
            return null;
        var openShift = OpenShiftId(conn, tx, draft.ResponsibleUserId)
            ?? throw new InvalidOperationException(CashierShiftRules.ShiftRequiredMessage);
        return new Decision(openShift, touched);
    }

    internal static void Record(SqliteConnection conn, SqliteTransaction tx, Decision? decision, string entryId)
    {
        if (decision is null)
            return;
        foreach (var box in decision.Touched)
        {
            var available = Available(conn, tx, box.Id);
            if (available < 0)
                throw new InvalidOperationException(
                    $"النقد في «{box.NameAr}» لا يكفي لهذه العملية. ينقصه {Money.FormatPlain(-available, box.CurrencyCode)}. "
                    + "اطلب من المدير عهدة للباقي أو استلم المبلغ بعملة أخرى.");
        }

        if (decision.ShiftId is null)
            return;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO CashierShiftEntries (JournalEntryId, ShiftId, LinkedAtUtc) VALUES (@Entry, @Shift, @Now);";
        cmd.Parameters.AddWithValue("@Entry", entryId);
        cmd.Parameters.AddWithValue("@Shift", decision.ShiftId);
        cmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        cmd.ExecuteNonQuery();
    }

    // ── Balances ────────────────────────────────────────────────────────────

    /// <summary>A journal line in the currency of its own box. Needs aliases <c>f</c> (financial account) and <c>l</c> (line).</summary>
    internal const string NativeLine = "CASE WHEN f.CurrencyCode IS NULL THEN l.DebitMinor - l.CreditMinor ELSE COALESCE(l.ForeignMinor, 0) END";

    internal const string LedgerSql = $"""
        COALESCE((SELECT SUM({NativeLine}) FROM FinancialAccounts f INNER JOIN JournalLines l ON l.AccountId = f.AccountId
                  WHERE f.Id = b.FinancialAccountId), 0)
        """;

    /// <summary>Money of closed shifts that is still in the cashier's hands: not approved yet, or sent back.</summary>
    internal const string AwaitingSql = """
        COALESCE((SELECT SUM(sb.BookMinor) FROM CashierShiftBoxes sb INNER JOIN CashierShifts s ON s.Id = sb.ShiftId
                  WHERE sb.BoxId = b.Id AND s.Status = 'Closed'
                    AND NOT EXISTS (SELECT 1 FROM ShiftHandovers h WHERE h.ShiftId = s.Id AND h.Status = 'Approved')), 0)
        """;

    /// <summary>Approved opening floats that no shift has used yet.</summary>
    internal const string ReservedSql = """
        COALESCE((SELECT SUM(c.AmountMinor) FROM CashierFloats c WHERE c.BoxId = b.Id AND c.ShiftId IS NULL AND c.CancelledAtUtc IS NULL), 0)
        """;

    internal const string AvailableSql = $"({LedgerSql} - {AwaitingSql} - {ReservedSql})";

    /// <summary>What the running shift may use.</summary>
    internal static long Available(SqliteConnection conn, SqliteTransaction? tx, string boxId) =>
        Convert.ToInt64(Text(conn, tx, $"SELECT {AvailableSql} FROM CashierBoxes b WHERE b.Id = @Id;", boxId) ?? "0");

    internal static List<Box> LoadBoxes(SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT b.Id, b.FinancialAccountId, a.Code, f.NameAr, b.CurrencyCode, g.UserId, s.Id
            FROM CashierBoxes b
            INNER JOIN FinancialAccounts f ON f.Id = b.FinancialAccountId
            INNER JOIN Accounts a ON a.Id = f.AccountId
            LEFT JOIN CashierBoxAssignments g ON g.BoxId = b.Id AND g.EndedAtUtc IS NULL
            LEFT JOIN CashierShifts s ON s.CashierUserId = g.UserId AND s.Status = 'Open';
            """;
        var list = new List<Box>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Box(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
        return list;
    }

    private static bool IsCashAccount(SqliteConnection conn, SqliteTransaction tx, string accountCode) =>
        accountCode == AccountCodes.Cash
        || Text(conn, tx, """
            SELECT 1 FROM FinancialAccounts f INNER JOIN Accounts a ON a.Id = f.AccountId
            WHERE a.Code = @Id AND f.Kind = 'Cash';
            """, accountCode) is not null;

    private static string? Text(SqliteConnection conn, SqliteTransaction? tx, string sql, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        return cmd.ExecuteScalar()?.ToString();
    }
}
