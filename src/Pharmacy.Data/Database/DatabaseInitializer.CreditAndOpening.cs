using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    /// <summary>
    /// Optional customer credit limit (default 0 = no limit) and per-supplier opening balances with
    /// payment allocations. Additive and retry-safe: existing rows, balances and journals are untouched.
    /// </summary>
    private static void ApplyMigration30(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            if (TableExists(conn, tx, "Customers") && !ColumnExists(conn, tx, "Customers", "CreditLimitMinor"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Customers ADD COLUMN CreditLimitMinor INTEGER NOT NULL DEFAULT 0;";
                alter.ExecuteNonQuery();
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS SupplierOpeningBalances (
                        Id TEXT PRIMARY KEY,
                        SupplierId TEXT NOT NULL UNIQUE,
                        AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                        PaidAmountMinor INTEGER NOT NULL DEFAULT 0 CHECK (PaidAmountMinor >= 0),
                        RecordedByUserId TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        CHECK (PaidAmountMinor <= AmountMinor),
                        FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
                        FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                    );

                    CREATE TABLE IF NOT EXISTS SupplierOpeningBalancePaymentAllocations (
                        Id TEXT PRIMARY KEY,
                        PaymentId TEXT NOT NULL,
                        OpeningBalanceId TEXT NOT NULL,
                        AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                        FOREIGN KEY (PaymentId) REFERENCES PurchasePayments(Id),
                        FOREIGN KEY (OpeningBalanceId) REFERENCES SupplierOpeningBalances(Id)
                    );

                    CREATE INDEX IF NOT EXISTS IX_SupplierOpeningBalancePaymentAllocations_Balance
                        ON SupplierOpeningBalancePaymentAllocations(OpeningBalanceId);
                    CREATE INDEX IF NOT EXISTS IX_SupplierOpeningBalancePaymentAllocations_Payment
                        ON SupplierOpeningBalancePaymentAllocations(PaymentId);
                    """;
                cmd.ExecuteNonQuery();
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (30, 'CreditLimitAndSupplierOpening', @Now);";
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
