using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;

namespace Pharmacy.Data.Security;

public static class UserAccess
{
    public static User Require(SqliteConnection conn, SqliteTransaction tx, string? userId, PharmacyOperation operation)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("المستخدم غير محدد.");

        var user = Load(conn, tx, userId.Trim()) ?? throw new InvalidOperationException("المستخدم غير موجود.");
        if (!user.IsActive || user.DeletedAtUtc is not null)
            throw new InvalidOperationException("المستخدم غير نشط.");

        OperationAuthorization.Require(user, operation);
        return user;
    }

    /// <summary>Screen check against the stored user (role, active flag and tabs as saved), not the signed-in copy.</summary>
    public static bool CanOpenScreen(SqliteConnection conn, SqliteTransaction tx, string? userId, string navKey)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return false;
        return AccessPolicy.CanOpen(Load(conn, tx, userId.Trim()), navKey);
    }

    internal static User? Load(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc, DeletedAtUtc,
                   JobDescription, AllowedTabs, Code,
                   EXISTS (SELECT 1 FROM CashierProfiles p WHERE p.UserId = Users.Id AND p.IsActive = 1)
            FROM Users
            WHERE Id = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new User
        {
            Id = reader.GetString(0),
            Username = reader.GetString(1),
            PasswordHash = reader.GetString(2),
            FullName = reader.GetString(3),
            Role = reader.GetString(4),
            IsActive = reader.GetInt32(5) == 1,
            RowVersion = reader.GetInt64(6),
            UpdatedAtUtc = reader.GetString(7),
            DeletedAtUtc = reader.IsDBNull(8) ? null : reader.GetString(8),
            JobDescription = reader.IsDBNull(9) ? null : reader.GetString(9),
            AllowedTabs = reader.IsDBNull(10) ? null : reader.GetString(10),
            Code = reader.IsDBNull(11) ? string.Empty : reader.GetString(11),
            UsesCashierBoxes = reader.GetInt32(12) == 1
        };
    }
}
