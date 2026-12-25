using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int FinancialAccountPaymentsMigrationVersion = 33;

    public static readonly string[] FinancialAccountPaymentTables =
    [
        "SalePayments",
        "PurchasePayments",
        "SaleReturns",
        "QuickSaleReturns",
        "PurchaseReturns",
        "CashVouchers"
    ];

    /// <summary>
    /// If a local dev/demo DB recorded FinancialAccountPayments as version 32 before upstream claimed 32 for
    /// MedicineUnitPrices, step the marker back so version 32 (unit prices) and version 33 both run cleanly.
    /// </summary>
    private static void RepairPrePullMigration32IfNeeded(SqliteConnection conn)
    {
        using var check = conn.CreateCommand();
        check.CommandText = """
            SELECT COUNT(*)
            FROM SchemaMigrations
            WHERE Version = 32 AND Name = 'FinancialAccountPayments';
            """;
        if (Convert.ToInt64(check.ExecuteScalar()) == 0)
            return;

        using var del = conn.CreateCommand();
        del.CommandText = "DELETE FROM SchemaMigrations WHERE Version = 32 AND Name = 'FinancialAccountPayments';";
        del.ExecuteNonQuery();
    }

    /// <summary>
    /// Adds a nullable FinancialAccountId to operational money documents.
    /// Existing rows stay NULL; journals are not rewritten.
    /// </summary>
    private static void ApplyMigration33(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            var guarded = FinancialAccountPaymentTables
                .Concat(["JournalEntries", "JournalLines", "FinancialAccounts", "FinancialTransfers"])
                .ToArray();
            var before = guarded.Where(table => TableExists(conn, tx, table))
                .ToDictionary(table => table, table => CountRows(conn, tx, table), StringComparer.Ordinal);

            var added = new List<string>();
            foreach (var table in FinancialAccountPaymentTables)
            {
                if (!TableExists(conn, tx, table) || ColumnExists(conn, tx, table, "FinancialAccountId"))
                    continue;
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = $"""
                    ALTER TABLE {table}
                    ADD COLUMN FinancialAccountId TEXT NULL
                    REFERENCES FinancialAccounts(Id);
                    """;
                alter.ExecuteNonQuery();
                added.Add(table);
            }

            foreach (var (table, count) in before)
            {
                if (CountRows(conn, tx, table) != count)
                    throw new InvalidOperationException("ترحيل حسابات الدفع غيّر عدد السجلات. تم التراجع عن الترحيل.");
            }

            foreach (var table in added)
            {
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = $"SELECT COUNT(*) FROM {table} WHERE FinancialAccountId IS NOT NULL;";
                if (Convert.ToInt64(check.ExecuteScalar()) != 0)
                    throw new InvalidOperationException("ترحيل حسابات الدفع عبّأ سجلات تاريخية. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (33, 'FinancialAccountPayments', @Now);";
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
