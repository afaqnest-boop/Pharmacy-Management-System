using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int GrantableScreensMigrationVersion = 48;

    /// <summary>
    /// Accounting, reports, inventory reports and cashier boxes can now be granted to any role. Until now the role blocked
    /// them even when an old account had the key stored, so such keys are removed: nobody gains a screen by updating.
    /// Inventory reports no longer come with the reports, so the managers who read them that way get their own key.
    /// </summary>
    private static void ApplyMigration48(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
        {
            var updates = new List<(string Id, string Tabs)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT Id, Role, AllowedTabs FROM Users WHERE TRIM(COALESCE(AllowedTabs, '')) <> '';";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var role = UserRoles.Normalize(reader.GetString(1));
                    var tabs = AppNavKeys.Parse(reader.GetString(2));
                    var before = tabs.Count;
                    if (role != UserRoles.Admin)
                        tabs.ExceptWith([AppNavKeys.Accounting, AppNavKeys.CashierBoxes]);
                    if (role is not (UserRoles.Admin or UserRoles.AssistantManager))
                        tabs.ExceptWith([AppNavKeys.Reports, AppNavKeys.InventoryReports]);
                    var removed = tabs.Count != before;
                    var added = tabs.Contains(AppNavKeys.Reports) && tabs.Add(AppNavKeys.InventoryReports);
                    // An empty list would mean the defaults of the role, which is more than this account had.
                    if (tabs.Count == 0)
                        tabs.Add(AppNavKeys.Dashboard);
                    if (removed || added)
                        updates.Add((reader.GetString(0), AppNavKeys.Serialize(tabs)));
                }
            }
            foreach (var (id, tabs) in updates)
            {
                using var update = conn.CreateCommand();
                update.Transaction = tx;
                update.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                update.Parameters.AddWithValue("@Tabs", tabs);
                update.Parameters.AddWithValue("@Id", id);
                update.ExecuteNonQuery();
            }
        }

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (48, 'GrantableScreens', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
