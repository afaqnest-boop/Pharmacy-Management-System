using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int SaleDueDateMigrationVersion = 47;

    /// <summary>Optional day (yyyy-MM-dd) the customer agreed to pay the rest of a credit sale. Column only; saved invoices stay NULL.</summary>
    private static void ApplyMigration47(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "Sales") && !ColumnExists(conn, tx, "Sales", "DueDate"))
            Run(conn, tx, "ALTER TABLE Sales ADD COLUMN DueDate TEXT NULL;");
        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (47, 'SaleDueDate', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }
}
