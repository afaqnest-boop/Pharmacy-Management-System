using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    /// <summary>
    /// Adds a descriptive table over the existing money accounts (1110/1120/1130/1140).
    /// Additive only: no account code, journal line, voucher, or balance is touched.
    /// </summary>
    private static void ApplyMigration27(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            var guarded = new[] { "Accounts", "JournalEntries", "JournalLines", "CashVouchers", "Cashboxes" };
            var before = guarded.Select(t => CountRows(conn, tx, t)).ToArray();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS FinancialAccounts (
                        Id TEXT PRIMARY KEY,
                        AccountId TEXT NOT NULL UNIQUE,
                        Kind TEXT NOT NULL CHECK (Kind IN ('Cash','Bank','Card','Wallet','Other')),
                        NameAr TEXT NOT NULL,
                        BankName TEXT NULL,
                        AccountNumber TEXT NULL,
                        DefaultPaymentMethod TEXT NULL,
                        AllowNegativeBalance INTEGER NOT NULL DEFAULT 0,
                        IsSystem INTEGER NOT NULL DEFAULT 0,
                        IsActive INTEGER NOT NULL DEFAULT 1,
                        SortOrder INTEGER NOT NULL DEFAULT 100,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        FOREIGN KEY (AccountId) REFERENCES Accounts(Id)
                    );

                    CREATE UNIQUE INDEX IF NOT EXISTS UX_FinancialAccounts_DefaultMethod
                        ON FinancialAccounts(DefaultPaymentMethod)
                        WHERE DefaultPaymentMethod IS NOT NULL;
                    """;
                cmd.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "Accounts"))
                SeedFinancialAccounts(conn, tx);

            var after = guarded.Select(t => CountRows(conn, tx, t)).ToArray();
            if (!before.SequenceEqual(after))
                throw new InvalidOperationException("ترحيل الحسابات المالية غيّر السجلات المحاسبية. تم التراجع عن الترحيل.");

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (27, 'FinancialAccounts', @Now);";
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
    /// Management columns for financial accounts. Additive and retry-safe: each column is added only
    /// when missing, and the four seeded system rows must come out byte-for-byte identical.
    /// </summary>
    private static void ApplyMigration28(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            var guarded = new[] { "Accounts", "JournalEntries", "JournalLines", "CashVouchers", "Cashboxes", "FinancialAccounts" };
            var before = guarded.Select(t => CountRows(conn, tx, t)).ToArray();
            var systemRowsBefore = SystemFinancialAccountsFingerprint(conn, tx);

            if (TableExists(conn, tx, "FinancialAccounts"))
            {
                (string Column, string Definition)[] columns =
                [
                    ("Notes", "TEXT NULL"),
                    ("OpeningJournalEntryId", "TEXT NULL REFERENCES JournalEntries(Id)"),
                    ("ClientRequestId", "TEXT NULL"),
                    ("RowVersion", "INTEGER NOT NULL DEFAULT 1"),
                    ("CreatedByUserId", "TEXT NULL REFERENCES Users(Id)"),
                    ("UpdatedByUserId", "TEXT NULL REFERENCES Users(Id)"),
                    ("DeactivatedAtUtc", "TEXT NULL"),
                    ("DeactivatedByUserId", "TEXT NULL REFERENCES Users(Id)")
                ];
                foreach (var (column, definition) in columns)
                {
                    if (ColumnExists(conn, tx, "FinancialAccounts", column))
                        continue;
                    using var alter = conn.CreateCommand();
                    alter.Transaction = tx;
                    alter.CommandText = $"ALTER TABLE FinancialAccounts ADD COLUMN {column} {definition};";
                    alter.ExecuteNonQuery();
                }

                using var idx = conn.CreateCommand();
                idx.Transaction = tx;
                idx.CommandText = """
                    DROP INDEX IF EXISTS UX_FinancialAccounts_DefaultMethod;
                    CREATE UNIQUE INDEX UX_FinancialAccounts_DefaultMethod
                        ON FinancialAccounts(DefaultPaymentMethod)
                        WHERE DefaultPaymentMethod IS NOT NULL AND IsActive = 1;
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_FinancialAccounts_ClientRequestId
                        ON FinancialAccounts(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    """;
                idx.ExecuteNonQuery();
            }

            var after = guarded.Select(t => CountRows(conn, tx, t)).ToArray();
            if (!before.SequenceEqual(after) || systemRowsBefore != SystemFinancialAccountsFingerprint(conn, tx))
                throw new InvalidOperationException("ترحيل إدارة الحسابات المالية غيّر بيانات قائمة. تم التراجع عن الترحيل.");

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (28, 'FinancialAccountsManagement', @Now);";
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

    private static string SystemFinancialAccountsFingerprint(SqliteConnection conn, SqliteTransaction tx)
    {
        if (!TableExists(conn, tx, "FinancialAccounts"))
            return string.Empty;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(group_concat(Row, '|'), '') FROM (
                SELECT Id || ':' || AccountId || ':' || Kind || ':' || NameAr || ':' ||
                       COALESCE(DefaultPaymentMethod, '') || ':' || AllowNegativeBalance || ':' ||
                       IsSystem || ':' || IsActive || ':' || SortOrder || ':' || UpdatedAtUtc AS Row
                FROM FinancialAccounts
                WHERE IsSystem = 1
                ORDER BY Id);
            """;
        return cmd.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private static void SeedFinancialAccounts(SqliteConnection conn, SqliteTransaction tx)
    {
        // Existing posting only blocks a negative balance on the shared cashbox (1110),
        // so the other seeded accounts keep allowing it to describe current behavior.
        (string Code, string Kind, string Method, bool AllowNegative, int Sort)[] seeds =
        [
            (AccountCodes.Cash, FinancialAccountKinds.Cash, PaymentMethods.Cash, false, 10),
            (AccountCodes.Bank, FinancialAccountKinds.Bank, PaymentMethods.BankTransfer, true, 20),
            (AccountCodes.CardClearing, FinancialAccountKinds.Card, PaymentMethods.Card, true, 30),
            (AccountCodes.OtherClearing, FinancialAccountKinds.Other, PaymentMethods.Other, true, 40)
        ];

        var now = UtcClock.NowIso();
        foreach (var seed in seeds)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO FinancialAccounts (
                    Id, AccountId, Kind, NameAr, DefaultPaymentMethod, AllowNegativeBalance,
                    IsSystem, IsActive, SortOrder, CreatedAtUtc, UpdatedAtUtc)
                SELECT 'fin-' || a.Code, a.Id, @Kind,
                       COALESCE((SELECT c.NameAr FROM Cashboxes c WHERE c.AccountId = a.Id LIMIT 1), a.NameAr),
                       @Method, @AllowNegative, 1, a.IsActive, @Sort, @Now, @Now
                FROM Accounts a
                WHERE a.Code = @Code;
                """;
            ins.Parameters.AddWithValue("@Code", seed.Code);
            ins.Parameters.AddWithValue("@Kind", seed.Kind);
            ins.Parameters.AddWithValue("@Method", seed.Method);
            ins.Parameters.AddWithValue("@AllowNegative", seed.AllowNegative ? 1 : 0);
            ins.Parameters.AddWithValue("@Sort", seed.Sort);
            ins.Parameters.AddWithValue("@Now", now);
            ins.ExecuteNonQuery();
        }
    }
}
