using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int VoucherCurrencyMigrationVersion = 38;

    /// <summary>Receipt and payment vouchers on foreign accounts. Nullable columns only: null means the base currency.</summary>
    private static void ApplyMigration38(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        foreach (var (column, type) in new[] { ("CurrencyCode", "TEXT"), ("ForeignMinor", "INTEGER"), ("ExchangeRate", "TEXT") })
        {
            if (!ColumnExists(conn, tx, "CashVouchers", column))
                Run(conn, tx, $"ALTER TABLE CashVouchers ADD COLUMN {column} {type} NULL;");
        }

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (38, 'VoucherCurrency', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
