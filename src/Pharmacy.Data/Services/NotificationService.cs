using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Services;

/// <summary>
/// The only place that creates, resolves, reads and lists notifications. Calls are synchronous; the desktop runs
/// them off the UI thread through <see cref="NotificationMonitor"/>.
/// </summary>
public sealed class NotificationService
{
    /// <summary>Even without saved changes, time alone ends purchase events and ages debts.</summary>
    private static readonly TimeSpan FullScanInterval = TimeSpan.FromMinutes(30);

    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;
    private readonly Lock _scanLock = new();
    private string? _lastFingerprint;
    private DateTime _lastScan;

    public NotificationService(SqliteConnectionFactory factory)
    {
        _factory = factory.WithPrivateCache();
        _uow = new SqliteUnitOfWork(_factory);
    }

    /// <summary>
    /// Matches the stored notifications with the current state of the pharmacy. Returns false when nothing was saved
    /// since the last call and the scan was skipped.
    /// </summary>
    public bool Refresh(DateTime? now = null, bool force = false)
    {
        lock (_scanLock)
        {
            var clock = now ?? DateTime.Now;
            string fingerprint;
            List<NotificationCandidate> candidates;
            List<Stored> active;
            using (var conn = _factory.OpenConnection())
            {
                // Taken before the scan: a change saved during it is picked up by the next call.
                fingerprint = NotificationScanner.Fingerprint(conn, clock.Date);
                if (!force && fingerprint == _lastFingerprint && (clock - _lastScan).Duration() < FullScanInterval)
                    return false;

                using var tx = conn.BeginTransaction(deferred: true);
                candidates = NotificationScanner.Scan(conn, tx, clock);
                active = LoadActive(conn, tx);
                candidates.AddRange(OpenFailures(conn, tx, active, clock));
            }

            Apply(candidates, active);
            _lastFingerprint = fingerprint;
            _lastScan = clock;
            return true;
        }
    }

    /// <summary>
    /// Records a business operation that failed unexpectedly. Never throws: the operation's own error is what matters.
    /// </summary>
    /// <param name="operation">One of <see cref="NotificationOperations"/>.</param>
    public void ReportFailure(string operation, string message)
    {
        try
        {
            var key = NotificationRules.Key(NotificationTypes.OperationFailed, operation);
            var title = operation switch
            {
                NotificationOperations.Sale => "فشل حفظ عملية بيع",
                NotificationOperations.Purchase => "فشل حفظ فاتورة مشتريات",
                _ => "خطأ غير متوقع في البرنامج"
            };
            var text = message.ReplaceLineEndings(" ").Trim();
            if (text.Length > 200)
                text = text[..200] + "…";

            lock (_scanLock)
            {
                _uow.ExecuteImmediate((conn, tx) =>
                {
                    // Failing again is news even for someone who read the first failure.
                    Run(conn, tx, """
                        DELETE FROM NotificationReads WHERE NotificationId IN (
                            SELECT Id FROM Notifications WHERE NotificationKey = @Key AND State = 'Active');
                        DELETE FROM NotificationToasts WHERE NotificationId IN (
                            SELECT Id FROM Notifications WHERE NotificationKey = @Key AND State = 'Active');
                        """, ("@Key", key));
                    var nowIso = UtcClock.NowIso();
                    var changed = Run(conn, tx, """
                        UPDATE Notifications SET Message = @Message, UpdatedAtUtc = @Now
                        WHERE NotificationKey = @Key AND State = 'Active';
                        """, ("@Key", key), ("@Message", text), ("@Now", nowIso));
                    if (changed == 0)
                        Insert(conn, tx, new NotificationCandidate(
                            NotificationTypes.OperationFailed, operation, NotificationSeverity.Critical, title, text), nowIso);
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Notification not recorded: " + ex.Message);
        }
    }

    public NotificationSnapshot GetSnapshot(string userId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        var query = new NotificationQuery(NotificationStates.Active);
        var user = UserAccess.Load(conn, tx, userId);
        return new NotificationSnapshot(
            userId,
            CountRows(conn, tx, user, query with { UnreadOnly = true }),
            ListRows(conn, tx, user, query, NotificationRules.RecentCount, 0, unreadFirst: true));
    }

    public int Count(string userId, NotificationQuery query)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        return CountRows(conn, tx, UserAccess.Load(conn, tx, userId), query);
    }

    /// <summary>When the oldest notification that matches was raised; null when none does.</summary>
    public string? OldestRaisedAt(string userId, NotificationQuery query)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT MIN(n.RaisedAtUtc) " + BindFilter(cmd, UserAccess.Load(conn, tx, userId), query);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Newest first; the more severe first among those raised together.</summary>
    public IReadOnlyList<Notification> List(string userId, NotificationQuery query, int limit, int offset = 0)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        return ListRows(conn, tx, UserAccess.Load(conn, tx, userId), query, limit, offset, unreadFirst: false);
    }

    /// <summary>Null when it does not exist or the user may not see it.</summary>
    public Notification? Find(string userId, string notificationId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        return ListRows(conn, tx, UserAccess.Load(conn, tx, userId), new NotificationQuery(), 1, 0, unreadFirst: false,
            "AND n.Id = @Id", ("@Id", notificationId)).FirstOrDefault();
    }

    /// <summary>
    /// Active, unread notifications at least this severe that were never shown to the user on the Windows desktop,
    /// most severe first. Each is returned once ever, even with two copies of the program open.
    /// </summary>
    public IReadOnlyList<Notification> ClaimForDesktop(string userId, NotificationSeverity leastSevere)
    {
        List<Notification> waiting;
        using (var conn = _factory.OpenConnection())
        using (var tx = conn.BeginTransaction(deferred: true))
            waiting = ListRows(conn, tx, UserAccess.Load(conn, tx, userId),
                new NotificationQuery(NotificationStates.Active, UnreadOnly: true), -1, 0, unreadFirst: true,
                "AND n.Severity <= @Least AND NOT EXISTS (SELECT 1 FROM NotificationToasts t WHERE t.NotificationId = n.Id AND t.UserId = @UserId)",
                ("@Least", (int)leastSevere));
        // The usual case: no write lock is taken.
        if (waiting.Count == 0)
            return waiting;

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            return waiting.Where(n => Run(conn, tx, """
                INSERT OR IGNORE INTO NotificationToasts (NotificationId, UserId, ShownAtUtc)
                SELECT Id, @UserId, @Now FROM Notifications WHERE Id = @Id;
                """, ("@Id", n.Id), ("@UserId", userId), ("@Now", now)) == 1).ToList();
        });
    }

    /// <summary>Notifications the user is not allowed to see are left as they are.</summary>
    public void MarkRead(string userId, string notificationId) =>
        MarkReadWhere(userId, "n.Id = @Id", ("@Id", notificationId));

    public void MarkAllRead(string userId) => MarkReadWhere(userId, "1 = 1");

    private void MarkReadWhere(string userId, string condition, params (string Name, object Value)[] parameters) =>
        _uow.ExecuteImmediate((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            var types = BindTypes(cmd, NotificationRules.VisibleTypes(UserAccess.Load(conn, tx, userId)));
            cmd.CommandText = $"""
                INSERT OR IGNORE INTO NotificationReads (NotificationId, UserId, ReadAtUtc)
                SELECT n.Id, @UserId, @Now FROM Notifications n WHERE {condition} AND n.Type IN ({types});
                """;
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            foreach (var (name, value) in parameters)
                cmd.Parameters.AddWithValue(name, value);
            cmd.ExecuteNonQuery();
        });

    private sealed record Stored(string Id, string Key, NotificationCandidate Content, string UpdatedAtUtc);

    private static List<Stored> LoadActive(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, NotificationKey, Type, EntityId, Severity, Title, Message, UpdatedAtUtc
            FROM Notifications WHERE State = 'Active';
            """;
        using var r = cmd.ExecuteReader();
        var list = new List<Stored>();
        while (r.Read())
            list.Add(new Stored(r.GetString(0), r.GetString(1),
                new NotificationCandidate(r.GetString(2), r.GetString(3), (NotificationSeverity)r.GetInt32(4), r.GetString(5), r.GetString(6)),
                r.GetString(7)));
        return list;
    }

    /// <summary>A recorded failure stays open until the same operation succeeds later, or until it is old news.</summary>
    private static IEnumerable<NotificationCandidate> OpenFailures(
        SqliteConnection conn, SqliteTransaction tx, List<Stored> active, DateTime now)
    {
        var oldest = UtcClock.ToIso(now.AddDays(-NotificationRules.FailureDays));
        foreach (var failure in active.Where(a => a.Content.Type == NotificationTypes.OperationFailed))
        {
            var table = failure.Content.EntityId switch
            {
                NotificationOperations.Sale => "Sales",
                NotificationOperations.Purchase => "Purchases",
                _ => null
            };
            if (string.CompareOrdinal(failure.UpdatedAtUtc, oldest) < 0)
                continue;
            if (table is not null)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"SELECT EXISTS (SELECT 1 FROM {table} WHERE CreatedAtUtc > @Since);";
                cmd.Parameters.AddWithValue("@Since", failure.UpdatedAtUtc);
                if (Convert.ToInt64(cmd.ExecuteScalar()) == 1)
                    continue;
            }
            yield return failure.Content;
        }
    }

    /// <summary>
    /// One short write, and only when something differs. The partial unique index, not this comparison, is what
    /// rules out duplicates if another copy of the program refreshes at the same moment.
    /// </summary>
    private void Apply(List<NotificationCandidate> candidates, List<Stored> active)
    {
        var stored = active.ToDictionary(a => a.Key, StringComparer.Ordinal);
        var current = new Dictionary<string, NotificationCandidate>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
            current[NotificationRules.Key(candidate.Type, candidate.EntityId)] = candidate;

        var added = current.Where(c => !stored.ContainsKey(c.Key)).Select(c => c.Value).ToList();
        var changed = active.Where(a => current.TryGetValue(a.Key, out var c) && c with { ActorUserId = null } != a.Content).ToList();
        var resolved = active.Where(a => !current.ContainsKey(a.Key)).ToList();
        if (added.Count + changed.Count + resolved.Count == 0)
            return;

        _uow.ExecuteImmediate((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            foreach (var item in resolved)
                Run(conn, tx, "UPDATE Notifications SET State = 'Resolved', ResolvedAtUtc = @Now, UpdatedAtUtc = @Now WHERE Id = @Id AND State = 'Active';",
                    ("@Now", now), ("@Id", item.Id));
            foreach (var item in changed)
            {
                var c = current[item.Key];
                Run(conn, tx, "UPDATE Notifications SET Severity = @Severity, Title = @Title, Message = @Message, UpdatedAtUtc = @Now WHERE Id = @Id AND State = 'Active';",
                    ("@Severity", (int)c.Severity), ("@Title", c.Title), ("@Message", c.Message), ("@Now", now), ("@Id", item.Id));
            }
            foreach (var candidate in added)
                Insert(conn, tx, candidate, now);
            Run(conn, tx, "DELETE FROM Notifications WHERE State = 'Resolved' AND RaisedAtUtc < @Old AND ResolvedAtUtc < @Old;",
                ("@Old", UtcClock.ToIso(DateTime.UtcNow.AddDays(-NotificationRules.HistoryDays))));
        });
    }

    private static void Insert(SqliteConnection conn, SqliteTransaction tx, NotificationCandidate c, string now)
    {
        var id = Guid.NewGuid().ToString("D");
        Run(conn, tx, """
            INSERT INTO Notifications (Id, NotificationKey, Type, EntityId, Severity, Title, Message, State, RaisedAtUtc, UpdatedAtUtc)
            VALUES (@Id, @Key, @Type, @EntityId, @Severity, @Title, @Message, 'Active', @Now, @Now)
            ON CONFLICT(NotificationKey) WHERE State = 'Active' DO NOTHING;
            """,
            ("@Id", id), ("@Key", NotificationRules.Key(c.Type, c.EntityId)), ("@Type", c.Type),
            ("@EntityId", c.EntityId), ("@Severity", (int)c.Severity), ("@Title", c.Title), ("@Message", c.Message), ("@Now", now));
        // Selecting from the table inserts nothing when the row above already existed.
        if (c.ActorUserId is not null)
            Run(conn, tx, """
                INSERT OR IGNORE INTO NotificationReads (NotificationId, UserId, ReadAtUtc)
                SELECT Id, @UserId, @Now FROM Notifications WHERE Id = @Id;
                """, ("@Id", id), ("@UserId", c.ActorUserId), ("@Now", now));
    }

    private static int CountRows(SqliteConnection conn, SqliteTransaction tx, User? user, NotificationQuery query)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) " + BindFilter(cmd, user, query);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static List<Notification> ListRows(
        SqliteConnection conn, SqliteTransaction tx, User? user, NotificationQuery query, int limit, int offset, bool unreadFirst,
        string extraFilter = "", params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT n.Id, n.Type, n.EntityId, n.Severity, n.Title, n.Message, n.State, n.RaisedAtUtc, n.ResolvedAtUtc,
                   r.UserId IS NOT NULL AS IsRead
            {BindFilter(cmd, user, query)} {extraFilter}
            ORDER BY {(unreadFirst ? "IsRead, n.Severity, n.RaisedAtUtc DESC" : "n.RaisedAtUtc DESC, n.Severity")}, n.Id
            LIMIT @Limit OFFSET @Offset;
            """;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        cmd.Parameters.AddWithValue("@Limit", limit);
        cmd.Parameters.AddWithValue("@Offset", offset);
        using var reader = cmd.ExecuteReader();
        var list = new List<Notification>();
        while (reader.Read())
            list.Add(new Notification
            {
                Id = reader.GetString(0),
                Type = reader.GetString(1),
                EntityId = reader.GetString(2),
                Severity = (NotificationSeverity)reader.GetInt32(3),
                Title = reader.GetString(4),
                Message = reader.GetString(5),
                State = reader.GetString(6),
                RaisedAtUtc = reader.GetString(7),
                ResolvedAtUtc = reader.IsDBNull(8) ? null : reader.GetString(8),
                IsRead = reader.GetInt32(9) == 1
            });
        return list;
    }

    /// <summary>Permission is part of every query, taken from the stored user, so no caller can forget it.</summary>
    private static string BindFilter(SqliteCommand cmd, User? user, NotificationQuery query)
    {
        var types = BindTypes(cmd, NotificationRules.VisibleTypes(user, query.Category));
        cmd.Parameters.AddWithValue("@UserId", user?.Id ?? "");
        var sql = $"""
            FROM Notifications n
            LEFT JOIN NotificationReads r ON r.NotificationId = n.Id AND r.UserId = @UserId
            WHERE n.Type IN ({types})
            """;
        if (query.State is not null)
        {
            sql += " AND n.State = @State";
            cmd.Parameters.AddWithValue("@State", query.State);
        }
        if (query.Severity is { } severity)
        {
            sql += " AND n.Severity = @Severity";
            cmd.Parameters.AddWithValue("@Severity", (int)severity);
        }
        if (query.UnreadOnly)
            sql += " AND r.UserId IS NULL";
        // Whole local days, by when the notification was raised.
        if (query.LocalFrom is { } from)
        {
            sql += " AND n.RaisedAtUtc >= @RaisedFrom";
            cmd.Parameters.AddWithValue("@RaisedFrom", LocalDayIso(from));
        }
        if (query.LocalTo is { } to)
        {
            sql += " AND n.RaisedAtUtc < @RaisedBefore";
            cmd.Parameters.AddWithValue("@RaisedBefore", LocalDayIso(to.AddDays(1)));
        }
        return sql;
    }

    private static string LocalDayIso(DateTime day) => UtcClock.ToIso(DateTime.SpecifyKind(day.Date, DateTimeKind.Local));

    /// <summary>An empty list is valid in SQLite and matches nothing.</summary>
    private static string BindTypes(SqliteCommand cmd, IReadOnlyList<string> types)
    {
        for (var i = 0; i < types.Count; i++)
            cmd.Parameters.AddWithValue("@Type" + i, types[i]);
        return string.Join(", ", types.Select((_, i) => "@Type" + i));
    }

    private static int Run(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteNonQuery();
    }
}
