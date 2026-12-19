using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    /// <summary>
    /// Adds per-customer opening debt records and payment allocations.
    /// Does not create sales, change cash, or rewrite existing customer balances.
    /// </summary>
    private static void ApplyMigration23(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS CustomerOpeningDebts (
                        Id TEXT PRIMARY KEY,
                        CustomerId TEXT NOT NULL UNIQUE,
                        AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                        PaidAmountMinor INTEGER NOT NULL DEFAULT 0 CHECK (PaidAmountMinor >= 0),
                        ClientRequestId TEXT NULL,
                        RecordedByUserId TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        CHECK (PaidAmountMinor <= AmountMinor),
                        FOREIGN KEY (CustomerId) REFERENCES Customers(Id),
                        FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                    );

                    CREATE UNIQUE INDEX IF NOT EXISTS UX_CustomerOpeningDebts_ClientRequestId
                        ON CustomerOpeningDebts(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;

                    CREATE TABLE IF NOT EXISTS CustomerOpeningDebtPaymentAllocations (
                        Id TEXT PRIMARY KEY,
                        PaymentId TEXT NOT NULL,
                        OpeningDebtId TEXT NOT NULL,
                        AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                        FOREIGN KEY (PaymentId) REFERENCES SalePayments(Id),
                        FOREIGN KEY (OpeningDebtId) REFERENCES CustomerOpeningDebts(Id)
                    );

                    CREATE INDEX IF NOT EXISTS IX_CustomerOpeningDebtPaymentAllocations_Debt
                        ON CustomerOpeningDebtPaymentAllocations(OpeningDebtId);
                    """;
                cmd.ExecuteNonQuery();
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (23, 'CustomerOpeningDebts', @Now);";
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

    /// <summary>
    /// Stores a registration idempotency key on the customer so a zero opening-debt
    /// retry cannot create a second customer. Does not change balances or journals.
    /// </summary>
    private static void ApplyMigration24(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            if (TableExists(conn, tx, "Customers") && !ColumnExists(conn, tx, "Customers", "ClientRequestId"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Customers ADD COLUMN ClientRequestId TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "Customers"))
            {
                using var idx = conn.CreateCommand();
                idx.Transaction = tx;
                idx.CommandText = """
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_Customers_ClientRequestId
                        ON Customers(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    """;
                idx.ExecuteNonQuery();
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (24, 'CustomerRegistrationRequestId', @Now);";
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
