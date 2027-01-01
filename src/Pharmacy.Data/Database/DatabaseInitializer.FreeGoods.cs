using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int FreeGoodsMigrationVersion = 45;

    /// <summary>
    /// Free goods from the supplier: the part of a purchase or return line's quantity that carries no price.
    /// Columns only. Saved lines get 0, which is what they mean today: everything on them was purchased.
    /// </summary>
    private static void ApplyMigration45(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        foreach (var table in new[] { "PurchaseItems", "PurchaseReturnItems" })
        {
            if (TableExists(conn, tx, table) && !ColumnExists(conn, tx, table, "FreeQuantity"))
                Run(conn, tx, $"""
                    ALTER TABLE {table} ADD COLUMN FreeQuantity INTEGER NOT NULL DEFAULT 0
                        CHECK (FreeQuantity >= 0 AND FreeQuantity <= Quantity);
                    """);
        }
        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (45, 'SupplierFreeGoods', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }
}
