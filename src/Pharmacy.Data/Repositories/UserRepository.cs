using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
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

    private const string UserSelect = """
        SELECT Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc, DeletedAtUtc,
               JobDescription, AllowedTabs, Code,
               EXISTS (SELECT 1 FROM CashierProfiles p WHERE p.UserId = Users.Id AND p.IsActive = 1)
        FROM Users
        """;

    public User? GetById(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            {UserSelect}
            WHERE Id = @Id AND DeletedAtUtc IS NULL
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", userId.Trim());
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    /// <summary>Username and password must match character for character: "Admin" is not "admin", and nothing is trimmed.</summary>
    public User? Authenticate(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return null;

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            {UserSelect}
            WHERE Username = @Username COLLATE BINARY AND IsActive = 1 AND DeletedAtUtc IS NULL
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Username", username);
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
            {UserSelect}
            WHERE DeletedAtUtc IS NULL {(includeInactive ? "" : "AND IsActive = 1")}
            ORDER BY Role ASC, FullName ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<User>();
        while (reader.Read()) list.Add(Map(reader));
        return list;
    }

    public const int MinPasswordLength = 4;

    public User Create(
        string username,
        string password,
        string fullName,
        string role,
        string? jobDescription = null,
        string? allowedTabs = null,
        string? actingUserId = null)
    {
        ValidateUserFields(username, fullName, password, requirePassword: true);
        var normalizedRole = UserRoles.Normalize(role);
        var tabs = NormalizeAllowedTabs(normalizedRole, allowedTabs);

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.UserAdmin);
            EnsureUsernameAvailable(conn, tx, username.Trim());

            var now = UtcClock.NowIso();
            var employeeCode = EntityCodeAllocator.NextEmployee(conn, tx);
            var user = new User
            {
                Id = Guid.NewGuid().ToString("D"),
                Code = employeeCode,
                Username = username.Trim(),
                PasswordHash = PasswordHasher.HashPassword(password),
                FullName = fullName.Trim(),
                Role = normalizedRole,
                JobDescription = NormalizeJob(jobDescription),
                AllowedTabs = tabs,
                IsActive = true,
                RowVersion = 1,
                UpdatedAtUtc = now
            };

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Users (Id, Code, Username, PasswordHash, FullName, Role, JobDescription, AllowedTabs, IsActive, RowVersion, UpdatedAtUtc)
                VALUES (@Id, @Code, @Username, @Hash, @FullName, @Role, @Job, @Tabs, 1, 1, @Now);
                """;
            cmd.Parameters.AddWithValue("@Id", user.Id);
            cmd.Parameters.AddWithValue("@Code", user.Code);
            cmd.Parameters.AddWithValue("@Username", user.Username);
            cmd.Parameters.AddWithValue("@Hash", user.PasswordHash);
            cmd.Parameters.AddWithValue("@FullName", user.FullName);
            cmd.Parameters.AddWithValue("@Role", user.Role);
            cmd.Parameters.AddWithValue("@Job", (object?)user.JobDescription ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Tabs", user.AllowedTabs ?? AppNavKeys.DefaultsCsvForRole(normalizedRole));
            cmd.Parameters.AddWithValue("@Now", now);
            cmd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.User, user.Id, SyncOperations.Upsert, new
            {
                user.Id,
                user.Code,
                user.Username,
                user.FullName,
                user.Role,
                user.JobDescription,
                user.AllowedTabs,
                user.IsActive,
                user.RowVersion,
                user.UpdatedAtUtc
            });

            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.UserCreated,
                $"المستخدم {HumanIdRules.FormatNameWithCode(user.Username, user.Code)}");
            return user;
        });
    }

    public void Update(
        string id,
        string fullName,
        string role,
        bool isActive,
        string? newPassword = null,
        string? jobDescription = null,
        string? allowedTabs = null,
        string? actingUserId = null,
        string? activityAction = null)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("الاسم الكامل مطلوب.");
        if (!string.IsNullOrWhiteSpace(newPassword) && newPassword.Length < MinPasswordLength)
            throw new ArgumentException($"كلمة المرور يجب أن تكون {MinPasswordLength} أحرف على الأقل.");

        var normalizedRole = UserRoles.Normalize(role);
        var tabs = NormalizeAllowedTabs(normalizedRole, allowedTabs);

        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.UserAdmin);
            if (normalizedRole != UserRoles.Cashier && UserAccess.Load(conn, tx, id) is { UsesCashierBoxes: true })
                throw new InvalidOperationException("هذا المستخدم يعمل بنظام الورديات. أوقف النظام له من «صناديق الكاشير» قبل تغيير دوره.");
            if (!isActive)
                EnsureNotLastActiveAdmin(conn, tx, id);

            string? existingCode = null;
            string? existingUsername = null;
            var changes = new ActivityChanges();
            using (var info = conn.CreateCommand())
            {
                info.Transaction = tx;
                info.CommandText = "SELECT Code, Username, FullName, Role, IsActive, JobDescription, AllowedTabs FROM Users WHERE Id = @Id LIMIT 1;";
                info.Parameters.AddWithValue("@Id", id);
                using var ir = info.ExecuteReader();
                if (ir.Read())
                {
                    existingCode = ir.IsDBNull(0) ? null : ir.GetString(0);
                    existingUsername = ir.IsDBNull(1) ? null : ir.GetString(1);
                    changes.Text("الاسم الكامل", ir.GetString(2), fullName)
                        .Text("الدور", RoleLabel(ir.GetString(3)), RoleLabel(normalizedRole))
                        .Text("الحالة", ir.GetInt32(4) == 1 ? "نشط" : "معطّل", isActive ? "نشط" : "معطّل")
                        .Text("الوصف الوظيفي", ir.IsDBNull(5) ? null : ir.GetString(5), NormalizeJob(jobDescription));
                    AddTabChanges(changes, ir.IsDBNull(6) ? null : ir.GetString(6), tabs);
                }
            }

            var now = UtcClock.NowIso();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            if (!string.IsNullOrWhiteSpace(newPassword))
            {
                cmd.CommandText = """
                    UPDATE Users
                    SET FullName = @FullName, Role = @Role, IsActive = @IsActive,
                        JobDescription = @Job, AllowedTabs = @Tabs,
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
                        JobDescription = @Job, AllowedTabs = @Tabs,
                        RowVersion = RowVersion + 1, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
            }

            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@FullName", fullName.Trim());
            cmd.Parameters.AddWithValue("@Role", normalizedRole);
            cmd.Parameters.AddWithValue("@IsActive", isActive ? 1 : 0);
            cmd.Parameters.AddWithValue("@Job", (object?)NormalizeJob(jobDescription) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Tabs", tabs);
            cmd.Parameters.AddWithValue("@Now", now);
            cmd.ExecuteNonQuery();
            EnsureUserAdministratorRemains(conn, tx);

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.User, id, SyncOperations.Upsert, new
            {
                Id = id,
                Code = existingCode,
                FullName = fullName.Trim(),
                Role = normalizedRole,
                JobDescription = NormalizeJob(jobDescription),
                AllowedTabs = tabs,
                IsActive = isActive,
                UpdatedAtUtc = now
            });
            var action = string.IsNullOrWhiteSpace(activityAction)
                ? (!string.IsNullOrWhiteSpace(newPassword) ? UserActivityActions.PasswordChanged : UserActivityActions.UserUpdated)
                : activityAction;
            if (!string.IsNullOrWhiteSpace(newPassword))
                changes.Add("تغيير كلمة المرور");
            UserActivityRepository.Insert(conn, tx, actor.Id, action,
                changes.Describe($"المستخدم {HumanIdRules.FormatNameWithCode(existingUsername ?? fullName.Trim(), existingCode, existingCode ?? fullName.Trim())}"));
        });
    }

    private static string RoleLabel(string role) => UserRoles.Title(role);

    private static void AddTabChanges(ActivityChanges changes, string? before, string? after)
    {
        var (old, now) = (AppNavKeys.Parse(before), AppNavKeys.Parse(after));
        var granted = AppNavKeys.Permissions.Where(x => now.Contains(x.Key) && !old.Contains(x.Key)).Select(x => x.Title).ToList();
        var revoked = AppNavKeys.Permissions.Where(x => old.Contains(x.Key) && !now.Contains(x.Key)).Select(x => x.Title).ToList();
        if (granted.Count > 0)
            changes.Add($"صلاحيات مضافة: {string.Join(" + ", granted)}");
        if (revoked.Count > 0)
            changes.Add($"صلاحيات محذوفة: {string.Join(" + ", revoked)}");
    }

    public bool CanOpenScreen(string? userId, string navKey)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var ok = UserAccess.CanOpenScreen(conn, tx, userId, navKey);
        tx.Commit();
        return ok;
    }

    public int CountActiveAdmins()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM Users
            WHERE Role = @Role AND IsActive = 1 AND DeletedAtUtc IS NULL;
            """;
        cmd.Parameters.AddWithValue("@Role", UserRoles.Admin);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public static void ValidateUserFields(string username, string fullName, string? password, bool requirePassword)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("اسم المستخدم مطلوب.");
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("الاسم الكامل مطلوب.");
        if (requirePassword)
        {
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("كلمة المرور مطلوبة.");
            if (password.Length < MinPasswordLength)
                throw new ArgumentException($"كلمة المرور يجب أن تكون {MinPasswordLength} أحرف على الأقل.");
        }
    }

    public static string NormalizeAllowedTabs(string role, string? allowedTabs)
    {
        var parsed = AppNavKeys.Parse(allowedTabs);
        if (parsed.Count == 0)
            return AppNavKeys.DefaultsCsvForRole(role);

        // Keep only known keys the role may hold (admin-only tabs are dropped for other roles).
        var known = AppNavKeys.Permissions.Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        parsed.RemoveWhere(k => !known.Contains(k) || !AccessPolicy.IsTabAssignableTo(role, k));
        if (!AppNavKeys.HasScreen(parsed))
            return AppNavKeys.DefaultsCsvForRole(role);
        return AppNavKeys.Serialize(AppNavKeys.Permissions.Select(x => x.Key).Where(parsed.Contains));
    }

    private static string? NormalizeJob(string? jobDescription)
    {
        if (string.IsNullOrWhiteSpace(jobDescription))
            return null;
        return jobDescription.Trim();
    }

    /// <summary>Ignores case on purpose: sign-in is exact, but two accounts that differ only in case would be easy to confuse.</summary>
    private static void EnsureUsernameAvailable(SqliteConnection conn, SqliteTransaction tx, string username)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COUNT(*) FROM Users
            WHERE LOWER(Username) = LOWER(@Username) AND DeletedAtUtc IS NULL;
            """;
        cmd.Parameters.AddWithValue("@Username", username);
        if (Convert.ToInt32(cmd.ExecuteScalar()) > 0)
            throw new ArgumentException("اسم المستخدم مسجّل مسبقاً. اختر اسماً آخر.");
    }

    public const string LastUserAdministratorMessage =
        "يجب أن يبقى مدير نشط واحد على الأقل يملك صلاحية «المستخدمون».";

    private static void EnsureUserAdministratorRemains(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id FROM Users
            WHERE Role = @Role AND IsActive = 1 AND DeletedAtUtc IS NULL;
            """;
        cmd.Parameters.AddWithValue("@Role", UserRoles.Admin);
        var ids = new List<string>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                ids.Add(reader.GetString(0));
        }
        if (!ids.Any(id => UserAccess.CanOpenScreen(conn, tx, id, AppNavKeys.Users)))
            throw new InvalidOperationException(LastUserAdministratorMessage);
    }

    private static void EnsureNotLastActiveAdmin(SqliteConnection conn, SqliteTransaction tx, string userId)
    {
        using var roleCmd = conn.CreateCommand();
        roleCmd.Transaction = tx;
        roleCmd.CommandText = """
            SELECT Role, IsActive FROM Users
            WHERE Id = @Id AND DeletedAtUtc IS NULL
            LIMIT 1;
            """;
        roleCmd.Parameters.AddWithValue("@Id", userId);
        using var r = roleCmd.ExecuteReader();
        if (!r.Read())
            return;
        var role = r.GetString(0);
        var currentlyActive = r.GetInt32(1) == 1;
        r.Close();

        if (role != UserRoles.Admin || !currentlyActive)
            return;

        using var countCmd = conn.CreateCommand();
        countCmd.Transaction = tx;
        countCmd.CommandText = """
            SELECT COUNT(*) FROM Users
            WHERE Role = @Role AND IsActive = 1 AND DeletedAtUtc IS NULL AND Id <> @Id;
            """;
        countCmd.Parameters.AddWithValue("@Role", UserRoles.Admin);
        countCmd.Parameters.AddWithValue("@Id", userId);
        if (Convert.ToInt32(countCmd.ExecuteScalar()) <= 0)
            throw new InvalidOperationException("لا يمكن تعطيل آخر مدير نشط في النظام.");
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
        DeletedAtUtc = r.IsDBNull(8) ? null : r.GetString(8),
        JobDescription = r.FieldCount > 9 && !r.IsDBNull(9) ? r.GetString(9) : null,
        AllowedTabs = r.FieldCount > 10 && !r.IsDBNull(10) ? r.GetString(10) : null,
        Code = r.FieldCount > 11 && !r.IsDBNull(11) ? r.GetString(11) : string.Empty,
        UsesCashierBoxes = r.GetInt32(12) == 1
    };
}
