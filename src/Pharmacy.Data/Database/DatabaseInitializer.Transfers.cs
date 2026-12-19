using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    /// <summary>
    /// General transfers between financial accounts. Additive and retry-safe: CashVouchers and
    /// historical cashbox transfers are left untouched, and every existing row count must match.
    /// </summary>
    private static void ApplyMigration29(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            var guarded = new[] { "Accounts", "JournalEntries", "JournalLines", "CashVouchers", "Cashboxes", "FinancialAccounts" };
            var before = guarded.Select(t => CountRows(conn, tx, t)).ToArray();
            var systemRowsBefore = SystemFinancialAccountsFingerprint(conn, tx);

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS FinancialTransfers (
                        Id TEXT PRIMARY KEY,
                        TransferNumber TEXT NOT NULL UNIQUE,
                        FromFinancialAccountId TEXT NOT NULL REFERENCES FinancialAccounts(Id),
                        ToFinancialAccountId TEXT NOT NULL REFERENCES FinancialAccounts(Id),
                        FromAccountId TEXT NOT NULL REFERENCES Accounts(Id),
                        ToAccountId TEXT NOT NULL REFERENCES Accounts(Id),
                        AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                        TransferDateUtc TEXT NOT NULL,
                        BusinessDate TEXT NOT NULL,
                        Reference TEXT NULL,
                        Notes TEXT NULL,
                        ResponsibleUserId TEXT NOT NULL REFERENCES Users(Id),
                        ClientRequestId TEXT NOT NULL UNIQUE,
                        JournalEntryId TEXT NOT NULL REFERENCES JournalEntries(Id),
                        ReversesTransferId TEXT NULL REFERENCES FinancialTransfers(Id),
                        ReversalReason TEXT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        CHECK (FromFinancialAccountId <> ToFinancialAccountId),
                        CHECK (FromAccountId <> ToAccountId),
                        CHECK ((ReversesTransferId IS NULL AND ReversalReason IS NULL)
                            OR (ReversesTransferId IS NOT NULL AND COALESCE(length(trim(ReversalReason)), 0) > 0))
                    );

                    CREATE INDEX IF NOT EXISTS IX_FinancialTransfers_From
                        ON FinancialTransfers(FromFinancialAccountId, BusinessDate);
                    CREATE INDEX IF NOT EXISTS IX_FinancialTransfers_To
                        ON FinancialTransfers(ToFinancialAccountId, BusinessDate);
                    CREATE INDEX IF NOT EXISTS IX_FinancialTransfers_BusinessDate
                        ON FinancialTransfers(BusinessDate);
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_FinancialTransfers_JournalEntry
                        ON FinancialTransfers(JournalEntryId);
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_FinancialTransfers_Reverses
                        ON FinancialTransfers(ReversesTransferId)
                        WHERE ReversesTransferId IS NOT NULL;

                    CREATE TRIGGER IF NOT EXISTS TR_FinancialTransfers_NoUpdate
                    BEFORE UPDATE ON FinancialTransfers
                    BEGIN
                        SELECT RAISE(ABORT, 'التحويلات المالية غير قابلة للتعديل.');
                    END;
                    CREATE TRIGGER IF NOT EXISTS TR_FinancialTransfers_NoDelete
                    BEFORE DELETE ON FinancialTransfers
                    BEGIN
                        SELECT RAISE(ABORT, 'التحويلات المالية غير قابلة للحذف.');
                    END;
                    """;
                cmd.ExecuteNonQuery();
            }

            var after = guarded.Select(t => CountRows(conn, tx, t)).ToArray();
            if (!before.SequenceEqual(after) || systemRowsBefore != SystemFinancialAccountsFingerprint(conn, tx))
                throw new InvalidOperationException("ترحيل التحويلات المالية غيّر بيانات قائمة. تم التراجع عن الترحيل.");

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (29, 'FinancialTransfers', @Now);";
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
