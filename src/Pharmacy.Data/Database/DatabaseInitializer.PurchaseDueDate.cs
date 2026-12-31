using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int PurchaseDueDateMigrationVersion = 43;

    /// <summary>Optional day (yyyy-MM-dd) the rest of a credit purchase should be paid. Column only; saved invoices stay NULL.</summary>
    private static void ApplyMigration43(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "Purchases") && !ColumnExists(conn, tx, "Purchases", "DueDate"))
            Run(conn, tx, "ALTER TABLE Purchases ADD COLUMN DueDate TEXT NULL;");
        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (43, 'PurchaseDueDate', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }
}
