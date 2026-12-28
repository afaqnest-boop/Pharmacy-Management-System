using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int NotificationsPermissionMigrationVersion = 39;

    /// <summary>
    /// Notifications became a permission. Existing accounts keep what they had; the manager can take it away.
    /// Accounts without stored tabs get it from the defaults of their role.
    /// </summary>
    private static void ApplyMigration39(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            Run(conn, tx, $"""
                UPDATE Users SET AllowedTabs = AllowedTabs || ',{AppNavKeys.Notifications}'
                WHERE TRIM(COALESCE(AllowedTabs, '')) <> ''
                  AND ',' || REPLACE(AllowedTabs, ' ', '') || ',' NOT LIKE '%,{AppNavKeys.Notifications},%';
                """);

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (39, 'NotificationsPermission', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
