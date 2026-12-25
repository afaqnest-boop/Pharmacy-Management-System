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
