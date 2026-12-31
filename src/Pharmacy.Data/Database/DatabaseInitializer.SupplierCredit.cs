using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int SupplierCreditMigrationVersion = 44;

    /// <summary>
    /// What suppliers hold for the pharmacy after a return. Saved returns are untouched: they keep a zero credit and the
    /// method they were recorded with. The method column of PurchaseReturns accepts only money methods, so a return kept as
    /// credit is stored as 'Other' and recognised by its credit amount.
    /// </summary>
    private static void ApplyMigration44(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "PurchaseReturns") && !ColumnExists(conn, tx, "PurchaseReturns", "SupplierCreditMinor"))
            Run(conn, tx, "ALTER TABLE PurchaseReturns ADD COLUMN SupplierCreditMinor INTEGER NOT NULL DEFAULT 0;");
        Run(conn, tx, """
            CREATE TABLE IF NOT EXISTS SupplierCreditMovements (
                Id TEXT PRIMARY KEY,
                SupplierId TEXT NOT NULL REFERENCES Suppliers(Id),
                Kind TEXT NOT NULL CHECK (Kind IN ('Return', 'Payment', 'Receipt')),
                ReferenceId TEXT NULL,
                ReceiptNumber TEXT NULL,
                CurrencyCode TEXT NULL COLLATE NOCASE,
                AmountMinor INTEGER NOT NULL,
                ForeignMinor INTEGER NULL,
                PaymentMethod TEXT NULL,
                FinancialAccountId TEXT NULL,
                ReceivedCurrencyCode TEXT NULL,
                ReceivedMinor INTEGER NULL,
                Notes TEXT NULL,
                ClientRequestId TEXT NULL,
                RecordedByUserId TEXT NOT NULL REFERENCES Users(Id),
                OccurredAtUtc TEXT NOT NULL,
                CHECK ((Kind = 'Return') = (AmountMinor > 0)),
                CHECK ((CurrencyCode IS NULL) = (ForeignMinor IS NULL))
            );
            CREATE INDEX IF NOT EXISTS IX_SupplierCreditMovements_Supplier ON SupplierCreditMovements(SupplierId);
            CREATE UNIQUE INDEX IF NOT EXISTS UX_SupplierCreditMovements_ClientRequestId
                ON SupplierCreditMovements(ClientRequestId) WHERE ClientRequestId IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS UX_SupplierCreditMovements_ReceiptNumber
                ON SupplierCreditMovements(ReceiptNumber) WHERE ReceiptNumber IS NOT NULL;
            """);
        if (TableExists(conn, tx, "Accounts"))
            SeedChartOfAccounts(conn, tx);
        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (44, 'SupplierCredit', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }
}
