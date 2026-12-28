using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int SaleShortagesMigrationVersion = 40;

    /// <summary>
    /// Sales beyond the book stock, and who settled them. The new permission goes to the manager only;
    /// the manager grants it to anyone else.
    /// </summary>
    private static void ApplyMigration40(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        Run(conn, tx, """
            CREATE TABLE IF NOT EXISTS SaleShortages (
                Id TEXT PRIMARY KEY,
                SaleId TEXT NOT NULL REFERENCES Sales(Id),
                SaleItemId TEXT NOT NULL UNIQUE REFERENCES SaleItems(Id),
                MedicineId TEXT NOT NULL REFERENCES Medicines(Id),
                Quantity INTEGER NOT NULL CHECK (Quantity > 0),
                OpenQuantity INTEGER NOT NULL CHECK (OpenQuantity >= 0 AND OpenQuantity <= Quantity),
                EstimatedUnitCostMinor INTEGER NOT NULL,
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_SaleShortages_Open ON SaleShortages(CreatedAtUtc) WHERE OpenQuantity > 0;
            CREATE INDEX IF NOT EXISTS IX_SaleShortages_Sale ON SaleShortages(SaleId);

            CREATE TABLE IF NOT EXISTS SaleShortageSettlements (
                Id TEXT PRIMARY KEY,
                ShortageId TEXT NOT NULL REFERENCES SaleShortages(Id),
                BatchId TEXT NOT NULL REFERENCES MedicineBatches(Id),
                Quantity INTEGER NOT NULL CHECK (Quantity > 0),
                CorrectionQuantity INTEGER NOT NULL DEFAULT 0,
                UnitCostMinor INTEGER NOT NULL,
                Reason TEXT NULL,
                SettledByUserId TEXT NOT NULL REFERENCES Users(Id),
                SettledAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_SaleShortageSettlements_Shortage ON SaleShortageSettlements(ShortageId);
            """);

        if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            Run(conn, tx, $"""
                UPDATE Users SET AllowedTabs = AllowedTabs || ',{AppNavKeys.SaleShortages}'
                WHERE Role = '{UserRoles.Admin}' COLLATE NOCASE
                  AND TRIM(COALESCE(AllowedTabs, '')) <> ''
                  AND ',' || REPLACE(AllowedTabs, ' ', '') || ',' NOT LIKE '%,{AppNavKeys.SaleShortages},%';
                """);

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (40, 'SaleShortages', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
