using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int PackagingBreakdownMigrationVersion = 31;

    /// <summary>Tables that carry the optional composite-entry note (e.g. «2 كرتون + 3 باكت»).</summary>
    public static readonly string[] PackagingBreakdownTables = ["PurchaseItems", "SaleItems", "InventoryCountLines"];

    /// <summary>
    /// Adds a nullable PackagingBreakdown note to item rows. Columns only: no table is rebuilt, existing rows stay NULL,
    /// and quantities stay in the base unit.
    /// </summary>
    private static void ApplyMigration31(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            void AddCol(string table, string column, string ddl)
            {
                if (!TableExists(conn, tx, table) || ColumnExists(conn, tx, table, column))
                    return;
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {ddl};";
                alter.ExecuteNonQuery();
            }

            foreach (var table in PackagingBreakdownTables)
                AddCol(table, "PackagingBreakdown", "PackagingBreakdown TEXT NULL");

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (31, 'PackagingBreakdown', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }
}
