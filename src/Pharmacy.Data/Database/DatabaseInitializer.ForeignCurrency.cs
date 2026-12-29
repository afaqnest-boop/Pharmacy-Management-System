using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int ForeignCurrencyMigrationVersion = 35;

    /// <summary>Nullable columns: null means "in the base currency", which is what every existing row is.</summary>
    private static readonly (string Table, string Column, string Type)[] ForeignCurrencyColumns =
    [
        ("FinancialAccounts", "CurrencyCode", "TEXT NULL"),
        ("JournalLines", "CurrencyCode", "TEXT NULL"),
        ("JournalLines", "ForeignMinor", "INTEGER NULL"),
        ("FinancialTransfers", "ReceivedMinor", "INTEGER NULL"),
        ("FinancialTransfers", "BaseMinor", "INTEGER NULL"),
        ("FinancialTransfers", "ExchangeRate", "TEXT NULL"),
        ("CashReconciliations", "FinancialAccountId", "TEXT NULL"),
        ("SalePayments", "CurrencyCode", "TEXT NULL"),
        ("SalePayments", "ForeignMinor", "INTEGER NULL"),
        ("SalePayments", "ExchangeRate", "TEXT NULL"),
        ("SalePayments", "ChangeMinor", "INTEGER NOT NULL DEFAULT 0"),
        ("Purchases", "CurrencyCode", "TEXT NULL"),
        ("Purchases", "ExchangeRate", "TEXT NULL"),
        ("Purchases", "ForeignTotalMinor", "INTEGER NULL"),
        ("Purchases", "ForeignPaidMinor", "INTEGER NOT NULL DEFAULT 0"),
        ("PurchaseReturns", "ForeignDebtCancelledMinor", "INTEGER NOT NULL DEFAULT 0"),
        ("PurchasePayments", "DebtCurrencyCode", "TEXT NULL"),
        ("PurchasePayments", "DebtForeignMinor", "INTEGER NULL"),
        ("PurchasePayments", "PaidCurrencyCode", "TEXT NULL"),
        ("PurchasePayments", "PaidMinor", "INTEGER NULL"),
        ("PurchasePayments", "PaidBaseMinor", "INTEGER NULL"),
        ("PurchasePayments", "ExchangeRate", "TEXT NULL"),
        ("PurchasePaymentAllocations", "ForeignMinor", "INTEGER NULL"),
        ("SupplierOpeningBalancePaymentAllocations", "ForeignMinor", "INTEGER NULL"),
        ("PurchaseItems", "ForeignLineTotalMinor", "INTEGER NULL"),
        ("PurchaseReturns", "RefundCurrencyCode", "TEXT NULL"),
        ("PurchaseReturns", "RefundForeignMinor", "INTEGER NULL"),
        ("SaleReturns", "RefundCurrencyCode", "TEXT NULL"),
        ("SaleReturns", "RefundForeignMinor", "INTEGER NULL"),
        ("QuickSaleReturns", "RefundCurrencyCode", "TEXT NULL"),
        ("QuickSaleReturns", "RefundForeignMinor", "INTEGER NULL")
    ];

    /// <summary>
    /// Foreign currency accounts, collections and supplier debts. Existing amounts are not touched: only new
    /// nullable columns, two exchange difference accounts, and one supplier opening balance per currency.
    /// </summary>
    private static void ApplyMigration35(SqliteConnection conn)
    {
        // SupplierOpeningBalances is rebuilt to widen its UNIQUE rule while its allocations still point at it.
        SetForeignKeys(conn, on: false);
        try
        {
            using var tx = conn.BeginTransaction();
            string[] guarded =
            [
                "Suppliers", "FinancialAccounts", "FinancialTransfers", "JournalEntries", "JournalLines", "CashReconciliations",
                "Sales", "SalePayments", "Purchases", "PurchasePayments", "PurchaseReturns",
                "SupplierOpeningBalances", "SupplierOpeningBalancePaymentAllocations"
            ];
            guarded = guarded.Where(t => TableExists(conn, tx, t)).ToArray();
            var countsBefore = guarded.Select(t => CountRows(conn, tx, t)).ToArray();
            var checksumBefore = SnapshotFinancialAndStockChecksum(conn, tx) + OpeningChecksum(conn, tx);
            var systemBefore = SystemFinancialAccountsFingerprint(conn, tx);

            foreach (var (table, column, type) in ForeignCurrencyColumns)
            {
                if (TableExists(conn, tx, table) && !ColumnExists(conn, tx, table, column))
                    Run(conn, tx, $"ALTER TABLE {table} ADD COLUMN {column} {type};");
            }

            Run(conn, tx, """
                CREATE TEMP TABLE OpeningBeforeV35 AS
                    SELECT Id, SupplierId, AmountMinor, PaidAmountMinor, RecordedByUserId, CreatedAtUtc, UpdatedAtUtc FROM SupplierOpeningBalances;
                DROP TABLE SupplierOpeningBalances;
                CREATE TABLE SupplierOpeningBalances (
                    Id TEXT PRIMARY KEY,
                    SupplierId TEXT NOT NULL,
                    AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                    PaidAmountMinor INTEGER NOT NULL DEFAULT 0 CHECK (PaidAmountMinor >= 0),
                    CurrencyCode TEXT NULL,
                    ExchangeRate TEXT NULL,
                    ForeignAmountMinor INTEGER NULL,
                    ForeignPaidMinor INTEGER NOT NULL DEFAULT 0,
                    RecordedByUserId TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    CHECK (PaidAmountMinor <= AmountMinor),
                    CHECK ((CurrencyCode IS NULL) = (ForeignAmountMinor IS NULL)),
                    CHECK (ForeignPaidMinor >= 0 AND ForeignPaidMinor <= IFNULL(ForeignAmountMinor, 0)),
                    FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
                    FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                );
                INSERT INTO SupplierOpeningBalances (Id, SupplierId, AmountMinor, PaidAmountMinor, RecordedByUserId, CreatedAtUtc, UpdatedAtUtc)
                SELECT Id, SupplierId, AmountMinor, PaidAmountMinor, RecordedByUserId, CreatedAtUtc, UpdatedAtUtc FROM OpeningBeforeV35;
                DROP TABLE OpeningBeforeV35;
                CREATE UNIQUE INDEX UX_SupplierOpeningBalances_Currency
                    ON SupplierOpeningBalances(SupplierId, IFNULL(CurrencyCode, ''));
                """);
            SeedChartOfAccounts(conn, tx);

            if (!countsBefore.SequenceEqual(guarded.Select(t => CountRows(conn, tx, t)))
                || checksumBefore != SnapshotFinancialAndStockChecksum(conn, tx) + OpeningChecksum(conn, tx)
                || systemBefore != SystemFinancialAccountsFingerprint(conn, tx))
                throw new InvalidOperationException("ترحيل العملات الأجنبية غيّر بيانات قائمة. تم التراجع عن الترحيل.");
            using (var broken = conn.CreateCommand())
            {
                broken.Transaction = tx;
                broken.CommandText = "SELECT COUNT(*) FROM pragma_foreign_key_check('SupplierOpeningBalancePaymentAllocations');";
                if (Convert.ToInt64(broken.ExecuteScalar()) > 0)
                    throw new InvalidOperationException("ترحيل العملات الأجنبية قطع ربط دفعات الموردين. تم التراجع عن الترحيل.");
            }

            using (var mig = conn.CreateCommand())
            {
                mig.Transaction = tx;
                mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (35, 'ForeignCurrencies', @Now);";
                mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
                mig.ExecuteNonQuery();
            }
            tx.Commit();
        }
        finally
        {
            SetForeignKeys(conn, on: true);
        }
    }

    /// <summary>A copy of an existing database before migration 35 changes it. Without the copy the upgrade does not start.</summary>
    private void BackupBefore(int version)
    {
        var folder = _factory.AutoBackupDirectory;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"pharmacy_before_v{version}_{DateTime.Now:yyyyMMdd_HHmmss}.db");
        new DatabaseBackupService(_factory).CreateBackup(path);
    }

    private static string OpeningChecksum(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT '|' || COALESCE(SUM(AmountMinor), 0) || '|' || COALESCE(SUM(PaidAmountMinor), 0) FROM SupplierOpeningBalances;";
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static void SetForeignKeys(SqliteConnection conn, bool on)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA foreign_keys = {(on ? "ON" : "OFF")};";
        cmd.ExecuteNonQuery();
    }

    private static void Run(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
