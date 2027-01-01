using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int InventoryReportsMigrationVersion = 46;

    /// <summary>
    /// Two indexes for the inventory reports: movements of a period, and the purchase a batch came from.
    /// No table, column or stored row changes.
    /// </summary>
    private static void ApplyMigration46(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "StockMovements"))
            Run(conn, tx, "CREATE INDEX IF NOT EXISTS IX_StockMovements_OccurredAt ON StockMovements(OccurredAtUtc, BatchId);");
        if (TableExists(conn, tx, "PurchaseItems"))
            Run(conn, tx, "CREATE INDEX IF NOT EXISTS IX_PurchaseItems_Batch ON PurchaseItems(BatchId, PurchaseId);");
        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (46, 'InventoryReportIndexes', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }
}
