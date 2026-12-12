using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed class UserRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public UserRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public User? Authenticate(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return null;

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc, DeletedAtUtc
            FROM Users
            WHERE LOWER(Username) = LOWER(@Username) AND IsActive = 1 AND DeletedAtUtc IS NULL
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Username", username.Trim());
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        var user = Map(reader);
        return PasswordHasher.VerifyPassword(password, user.PasswordHash) ? user : null;
    }

    public List<User> GetAll(bool includeInactive = true)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc, DeletedAtUtc
            FROM Users
            WHERE DeletedAtUtc IS NULL {(includeInactive ? "" : "AND IsActive = 1")}
            ORDER BY Role ASC, FullName ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<User>();
        while (reader.Read()) list.Add(Map(reader));
        return list;
    }

    public User Create(string username, string password, string fullName, string role)
    {
        if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("اسم المستخدم مطلوب.");
        if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("كلمة المرور مطلوبة.");
        if (string.IsNullOrWhiteSpace(fullName)) throw new ArgumentException("الاسم الكامل مطلوب.");

        return _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            var user = new User
            {
                Id = Guid.NewGuid().ToString("D"),
                Username = username.Trim(),
                PasswordHash = PasswordHasher.HashPassword(password),
                FullName = fullName.Trim(),
                Role = role == UserRoles.Admin ? UserRoles.Admin : UserRoles.Cashier,
                IsActive = true,
                RowVersion = 1,
                UpdatedAtUtc = now
            };

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Users (Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc)
                VALUES (@Id, @Username, @Hash, @FullName, @Role, 1, 1, @Now);
                """;
            cmd.Parameters.AddWithValue("@Id", user.Id);
            cmd.Parameters.AddWithValue("@Username", user.Username);
            cmd.Parameters.AddWithValue("@Hash", user.PasswordHash);
            cmd.Parameters.AddWithValue("@FullName", user.FullName);
            cmd.Parameters.AddWithValue("@Role", user.Role);
            cmd.Parameters.AddWithValue("@Now", now);
            cmd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.User, user.Id, SyncOperations.Upsert, new
            {
                user.Id,
                user.Username,
                user.FullName,
                user.Role,
                user.IsActive,
                user.RowVersion,
                user.UpdatedAtUtc
            });

            return user;
        });
    }

    public void Update(string id, string fullName, string role, bool isActive, string? newPassword = null)
    {
        _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            if (!string.IsNullOrWhiteSpace(newPassword))
            {
                cmd.CommandText = """
                    UPDATE Users
                    SET FullName = @FullName, Role = @Role, IsActive = @IsActive,
                        PasswordHash = @Hash, RowVersion = RowVersion + 1, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
                cmd.Parameters.AddWithValue("@Hash", PasswordHasher.HashPassword(newPassword));
            }
            else
            {
                cmd.CommandText = """
                    UPDATE Users
                    SET FullName = @FullName, Role = @Role, IsActive = @IsActive,
                        RowVersion = RowVersion + 1, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
            }

            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@FullName", fullName.Trim());
            cmd.Parameters.AddWithValue("@Role", role == UserRoles.Admin ? UserRoles.Admin : UserRoles.Cashier);
            cmd.Parameters.AddWithValue("@IsActive", isActive ? 1 : 0);
            cmd.Parameters.AddWithValue("@Now", now);
            cmd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.User, id, SyncOperations.Upsert, new
            {
                Id = id,
                FullName = fullName.Trim(),
                Role = role,
                IsActive = isActive,
                UpdatedAtUtc = now
            });
        });
    }

    private static User Map(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Username = r.GetString(1),
        PasswordHash = r.GetString(2),
        FullName = r.GetString(3),
        Role = r.GetString(4),
        IsActive = r.GetInt32(5) == 1,
        RowVersion = r.GetInt64(6),
        UpdatedAtUtc = r.GetString(7),
        DeletedAtUtc = r.IsDBNull(8) ? null : r.GetString(8)
    };
}
