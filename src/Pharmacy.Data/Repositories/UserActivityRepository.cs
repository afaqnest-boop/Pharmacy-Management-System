using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class UserActivityRepository
{
    private readonly SqliteConnectionFactory _factory;

    public UserActivityRepository(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    public static void Insert(SqliteConnection conn, SqliteTransaction tx, string userId, string action, string? details = null, string result = "نجاح")
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(action))
            throw new InvalidOperationException("سجل النشاط يتطلب مستخدماً وإجراءً.");

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO UserActivityLogs (UserId, Action, Details, Result, OccurredAtUtc)
            VALUES (@UserId, @Action, @Details, @Result, @Now);
            """;
        cmd.Parameters.AddWithValue("@UserId", userId);
        cmd.Parameters.AddWithValue("@Action", action);
        cmd.Parameters.AddWithValue("@Details", (object?)details ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Result", string.IsNullOrWhiteSpace(result) ? "نجاح" : result);
        cmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        cmd.ExecuteNonQuery();
    }

    public void Log(string userId, string action, string? details = null, string result = "نجاح")
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(action))
            return;

        try
        {
            using var conn = _factory.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO UserActivityLogs (UserId, Action, Details, Result, OccurredAtUtc)
                VALUES (@UserId, @Action, @Details, @Result, @Now);
                """;
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.Parameters.AddWithValue("@Action", action);
            cmd.Parameters.AddWithValue("@Details", (object?)details ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Result", string.IsNullOrWhiteSpace(result) ? "نجاح" : result);
            cmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Activity logging must never break the primary business flow.
        }
    }

    /// <summary>
    /// Records a rejected sign-in under the account it targeted. An unknown username belongs to no user
    /// (UserId is required by the table) and may even be a mistyped password, so nothing is stored for it.
    /// Case is ignored only to find that account; sign-in itself needs the exact username.
    /// </summary>
    public bool LogFailedLogin(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return false;

        try
        {
            string? userId;
            string storedName;
            bool active;
            using (var conn = _factory.OpenConnection())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT Id, Username, IsActive FROM Users
                    WHERE LOWER(Username) = LOWER(@Username) AND DeletedAtUtc IS NULL
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("@Username", username.Trim());
                using var r = cmd.ExecuteReader();
                if (!r.Read())
                    return false;
                userId = r.GetString(0);
                storedName = r.GetString(1);
                active = r.GetInt32(2) == 1;
            }

            var reason = !active ? "الحساب معطّل"
                : storedName != username ? "اسم المستخدم غير مطابق تمامًا (حالة الأحرف أو المسافات)"
                : "كلمة المرور غير صحيحة";
            Log(userId, UserActivityActions.LoginFailed, $"محاولة دخول باسم «{storedName}» — {reason}", "فشل");
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Entries of one user or all users, newest first. A null <paramref name="limit"/> returns every match.</summary>
    public List<UserActivityLog> Search(UserActivityQuery query, int? limit = null, int offset = 0)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT a.Id, a.UserId, a.Action, a.Details, a.Result, a.OccurredAtUtc, u.FullName, u.Code
            FROM UserActivityLogs a
            INNER JOIN Users u ON u.Id = a.UserId
            {BuildWhere(cmd, query)}
            ORDER BY a.OccurredAtUtc DESC, a.Id DESC
            LIMIT @Limit OFFSET @Offset;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit is null ? -1 : Math.Max(1, limit.Value));
        cmd.Parameters.AddWithValue("@Offset", Math.Max(0, offset));

        var list = new List<UserActivityLog>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new UserActivityLog
            {
                Id = r.GetInt64(0),
                UserId = r.GetString(1),
                Action = r.GetString(2),
                Details = r.IsDBNull(3) ? null : r.GetString(3),
                Result = r.GetString(4),
                OccurredAtUtc = r.GetString(5),
                UserFullName = r.GetString(6),
                UserCode = r.IsDBNull(7) ? string.Empty : r.GetString(7)
            });
        }

        return list;
    }

    public int Count(UserActivityQuery query)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(*)
            FROM UserActivityLogs a
            INNER JOIN Users u ON u.Id = a.UserId
            {BuildWhere(cmd, query)};
            """;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static string BuildWhere(SqliteCommand cmd, UserActivityQuery query)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.UserId))
        {
            parts.Add("a.UserId = @UserId");
            cmd.Parameters.AddWithValue("@UserId", query.UserId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            parts.Add("a.Action = @Action");
            cmd.Parameters.AddWithValue("@Action", query.Action.Trim());
        }

        // Local calendar days; reversed dates are read as the same period.
        var (from, to) = (query.LocalFrom?.Date, query.LocalTo?.Date);
        if (from > to)
            (from, to) = (to, from);
        if (from is { } first)
        {
            parts.Add("a.OccurredAtUtc >= @From");
            cmd.Parameters.AddWithValue("@From", UtcClock.ToIso(DateTime.SpecifyKind(first, DateTimeKind.Local)));
        }

        if (to is { } last)
        {
            parts.Add("a.OccurredAtUtc < @To");
            cmd.Parameters.AddWithValue("@To", UtcClock.ToIso(DateTime.SpecifyKind(last.AddDays(1), DateTimeKind.Local)));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var raw = query.Search.Trim();
            var match = new List<string>();
            var terms = new[] { raw, HumanIdRules.NormalizeSearchQuery(raw) }
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < terms.Count; i++)
            {
                foreach (var column in new[] { "a.Details", "a.Result", "u.Username", "u.FullName", "u.Code" })
                    match.Add($"{column} LIKE @Term{i} ESCAPE '\\'");
                cmd.Parameters.AddWithValue($"@Term{i}", "%" + EscapeLike(terms[i]) + "%");
            }

            var actions = UserActivityLabels.ActionsMatching(raw);
            for (var i = 0; i < actions.Count; i++)
            {
                match.Add($"a.Action = @Match{i}");
                cmd.Parameters.AddWithValue($"@Match{i}", actions[i]);
            }

            parts.Add("(" + string.Join(" OR ", match) + ")");
        }

        return parts.Count == 0 ? "" : "WHERE " + string.Join(" AND ", parts);
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public List<UserActivityLog> GetRecentForUser(string userId, int limit, int offset = 0)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, UserId, Action, Details, Result, OccurredAtUtc
            FROM UserActivityLogs
            WHERE UserId = @UserId
            ORDER BY OccurredAtUtc DESC, Id DESC
            LIMIT @Limit OFFSET @Offset;
            """;
        cmd.Parameters.AddWithValue("@UserId", userId);
        cmd.Parameters.AddWithValue("@Limit", Math.Max(1, limit));
        cmd.Parameters.AddWithValue("@Offset", Math.Max(0, offset));

        var list = new List<UserActivityLog>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new UserActivityLog
            {
                Id = r.GetInt64(0),
                UserId = r.GetString(1),
                Action = r.GetString(2),
                Details = r.IsDBNull(3) ? null : r.GetString(3),
                Result = r.GetString(4),
                OccurredAtUtc = r.GetString(5)
            });
        }

        return list;
    }

    public int CountForUser(string userId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM UserActivityLogs WHERE UserId = @UserId;";
        cmd.Parameters.AddWithValue("@UserId", userId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
