using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int UnitPricesMigrationVersion = 32;

    /// <summary>
    /// Optional per-unit prices on MedicineUnits (minor units, like every other price). Columns only: existing rows stay
    /// NULL and keep the base price × factor; stock stays in the base unit.
    /// </summary>
    private static void ApplyMigration32(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            void AddCol(string column)
            {
                if (!TableExists(conn, tx, "MedicineUnits") || ColumnExists(conn, tx, "MedicineUnits", column))
                    return;
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = $"ALTER TABLE MedicineUnits ADD COLUMN {column} INTEGER NULL;";
                alter.ExecuteNonQuery();
            }

            AddCol("PurchasePriceMinor");
            AddCol("SalePriceMinor");

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (32, 'MedicineUnitPrices', @Now);";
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
