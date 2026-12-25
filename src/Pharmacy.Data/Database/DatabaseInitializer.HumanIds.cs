using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int HumanIdsMigrationVersion = 34;

    public static readonly (string Table, string Column, string Prefix, string SequenceName)[] HumanIdTargets =
    [
        ("Medicines", "Code", HumanIdRules.MedicinePrefix, HumanIdRules.MedicineSequence),
        ("Customers", "Code", HumanIdRules.CustomerPrefix, HumanIdRules.CustomerSequence),
        ("Suppliers", "Code", HumanIdRules.SupplierPrefix, HumanIdRules.SupplierSequence),
        ("Users", "Code", HumanIdRules.EmployeePrefix, HumanIdRules.EmployeeSequence),
        ("FinancialAccounts", "Code", HumanIdRules.FinancialAccountPrefix, HumanIdRules.FinancialAccountSequence),
        ("SalePayments", "PaymentNumber", HumanIdRules.CustomerPaymentPrefix, HumanIdRules.CustomerPaymentSequence),
        ("PurchasePayments", "PaymentNumber", HumanIdRules.SupplierPaymentPrefix, HumanIdRules.SupplierPaymentSequence),
        ("InventoryCountSessions", "SessionNumber", HumanIdRules.InventoryCountPrefix, HumanIdRules.InventoryCountSequence),
        ("CashReconciliations", "ReconciliationNumber", HumanIdRules.CashReconciliationPrefix, HumanIdRules.CashReconciliationSequence)
    ];

    /// <summary>
    /// Adds permanent human-readable IDs (M-00001, C-00001, S-00001, E-00001, A-00001, CP-00001,
    /// SP-00001, IC-00001, RC-00001, and ADJ-00001 for manual stock adjustments), backfills all
    /// historical rows (including soft-deleted records and approved reconciliations), initializes
    /// LocalSequences, and installs uniqueness + non-empty + immutability triggers.
    /// Does not modify UUID keys, existing document numbers, journal entries, balances, or stock quantities.
    /// </summary>
    private static void ApplyMigration34(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            string[] guardedTables =
            [
                "Medicines", "MedicineBatches", "Customers", "Suppliers", "Users",
                "FinancialAccounts", "Accounts", "Sales", "SalePayments", "Purchases",
                "PurchasePayments", "SaleReturns", "QuickSaleReturns", "PurchaseReturns",
                "FinancialTransfers", "CashVouchers", "CashReconciliations",
                "InventoryCountSessions", "StockMovements", "JournalEntries", "JournalLines"
            ];

            var countsBefore = guardedTables
                .Where(t => TableExists(conn, tx, t))
                .ToDictionary(t => t, t => CountRows(conn, tx, t), StringComparer.Ordinal);
            var financialChecksumBefore = SnapshotFinancialAndStockChecksum(conn, tx);
            var systemAccountsBefore = SystemFinancialAccountsFingerprint(conn, tx);

            // 1. Add nullable columns first (enforced via unique indexes + non-empty/immutable triggers after backfill).
            foreach (var (table, column, _, _) in HumanIdTargets)
            {
                if (!TableExists(conn, tx, table) || ColumnExists(conn, tx, table, column))
                    continue;
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "StockMovements") && !ColumnExists(conn, tx, "StockMovements", "AdjustmentNumber"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE StockMovements ADD COLUMN AdjustmentNumber TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            // Drop any prior HumanId triggers before backfill in case of re-entrant repair.
            DropHumanIdTriggers(conn, tx);

            var deviceCode = TableExists(conn, tx, "SyncState")
                ? EntityCodeAllocator.ReadDeviceCode(conn, tx)
                : HumanIdRules.PrimaryDeviceCode;

            // 2. Deterministic backfill of historical records (including soft-deleted rows so codes are never reused).
            BackfillStandardTable(
                conn, tx, "Medicines", "Code", HumanIdRules.MedicinePrefix, HumanIdRules.MedicineSequence,
                "CreatedAtUtc ASC, Id ASC", deviceCode);

            BackfillStandardTable(
                conn, tx, "Customers", "Code", HumanIdRules.CustomerPrefix, HumanIdRules.CustomerSequence,
                "CreatedAtUtc ASC, Id ASC", deviceCode);

            BackfillStandardTable(
                conn, tx, "Suppliers", "Code", HumanIdRules.SupplierPrefix, HumanIdRules.SupplierSequence,
                "CreatedAtUtc ASC, Id ASC", deviceCode);

            BackfillStandardTable(
                conn, tx, "Users", "Code", HumanIdRules.EmployeePrefix, HumanIdRules.EmployeeSequence,
                "CASE WHEN LOWER(Username) = 'admin' THEN 0 ELSE 1 END ASC, UpdatedAtUtc ASC, Id ASC", deviceCode);

            BackfillFinancialAccounts(conn, tx, deviceCode);

            BackfillStandardTable(
                conn, tx, "SalePayments", "PaymentNumber", HumanIdRules.CustomerPaymentPrefix, HumanIdRules.CustomerPaymentSequence,
                "PaidAtUtc ASC, CreatedAtUtc ASC, Id ASC", deviceCode);

            BackfillStandardTable(
                conn, tx, "PurchasePayments", "PaymentNumber", HumanIdRules.SupplierPaymentPrefix, HumanIdRules.SupplierPaymentSequence,
                "PaidAtUtc ASC, CreatedAtUtc ASC, Id ASC", deviceCode);

            BackfillStandardTable(
                conn, tx, "InventoryCountSessions", "SessionNumber", HumanIdRules.InventoryCountPrefix, HumanIdRules.InventoryCountSequence,
                "CountDateUtc ASC, CreatedAtUtc ASC, Id ASC", deviceCode);

            BackfillCashReconciliations(conn, tx, deviceCode);

            BackfillManualStockAdjustments(conn, tx, deviceCode);

            // 3. Create unconditional unique indexes (covering soft-deleted rows too) + partial unique index on manual adjustments.
            CreateHumanIdIndexesAndTriggers(conn, tx);

            // 4. Verify zero data loss, zero balance/stock/journal changes, and zero missing codes.
            foreach (var (table, beforeCount) in countsBefore)
            {
                if (CountRows(conn, tx, table) != beforeCount)
                    throw new InvalidOperationException($"ترحيل المعرفات البشرية غيّر عدد السجلات في الجدول {table}. تم التراجع عن الترحيل.");
            }

            if (SnapshotFinancialAndStockChecksum(conn, tx) != financialChecksumBefore
                || SystemFinancialAccountsFingerprint(conn, tx) != systemAccountsBefore)
            {
                throw new InvalidOperationException("ترحيل المعرفات البشرية غيّر أرصدة مالية أو مخزنية. تم التراجع عن الترحيل.");
            }

            foreach (var (table, column, _, _) in HumanIdTargets)
            {
                if (!TableExists(conn, tx, table))
                    continue;
                using var verify = conn.CreateCommand();
                verify.Transaction = tx;
                verify.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {column} IS NULL OR TRIM({column}) = '';";
                if (Convert.ToInt64(verify.ExecuteScalar()) != 0)
                    throw new InvalidOperationException($"بقي سجل بدون رمز تعريفي في {table}.{column}. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (34, 'HumanReadableEntityCodes', @Now);";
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

    private static void BackfillStandardTable(
        SqliteConnection conn,
        SqliteTransaction tx,
        string table,
        string column,
        string prefix,
        string sequenceName,
        string orderByClause,
        string deviceCode,
        string? extraWhere = null)
    {
        if (!TableExists(conn, tx, table))
            return;

        var existingCodes = LoadExistingCodes(conn, tx, table, column, out var maxParsedSeq);
        long seq = Math.Max(ReadSequenceValue(conn, tx, sequenceName), maxParsedSeq);

        var idsToAssign = new List<string>();
        using (var select = conn.CreateCommand())
        {
            select.Transaction = tx;
            var filter = $"({column} IS NULL OR TRIM({column}) = '')";
            if (!string.IsNullOrWhiteSpace(extraWhere))
                filter = $"{extraWhere} AND {filter}";
            select.CommandText = $"SELECT Id FROM {table} WHERE {filter} ORDER BY {orderByClause};";
            using var reader = select.ExecuteReader();
            while (reader.Read())
                idsToAssign.Add(reader.GetString(0));
        }

        foreach (var id in idsToAssign)
        {
            string code;
            do
            {
                seq++;
                code = HumanIdRules.Format(prefix, seq, deviceCode);
            } while (!existingCodes.Add(code));

            using var update = conn.CreateCommand();
            update.Transaction = tx;
            update.CommandText = $"UPDATE {table} SET {column} = @Code WHERE Id = @Id;";
            update.Parameters.AddWithValue("@Code", code);
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }

        AdvanceSequenceToAtLeast(conn, tx, sequenceName, seq);
    }

    private static void BackfillFinancialAccounts(SqliteConnection conn, SqliteTransaction tx, string deviceCode)
    {
        if (!TableExists(conn, tx, "FinancialAccounts"))
            return;

        var existingCodes = LoadExistingCodes(conn, tx, "FinancialAccounts", "Code", out var maxParsedSeq);
        long seq = Math.Max(ReadSequenceValue(conn, tx, HumanIdRules.FinancialAccountSequence), maxParsedSeq);

        var rows = new List<(string Id, bool IsSystem)>();
        using (var select = conn.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = """
                SELECT Id, IsSystem
                FROM FinancialAccounts
                WHERE Code IS NULL OR TRIM(Code) = ''
                ORDER BY IsSystem DESC, SortOrder ASC, CreatedAtUtc ASC, Id ASC;
                """;
            using var reader = select.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetString(0), reader.GetInt32(1) == 1));
        }

        long sysSeq = 0;
        foreach (var (id, isSystem) in rows)
        {
            var effectiveDevice = isSystem ? HumanIdRules.PrimaryDeviceCode : deviceCode;
            string code;
            if (isSystem)
            {
                do
                {
                    sysSeq++;
                    code = HumanIdRules.Format(HumanIdRules.FinancialAccountPrefix, sysSeq, HumanIdRules.PrimaryDeviceCode);
                } while (!existingCodes.Add(code));
                if (sysSeq > seq)
                    seq = sysSeq;
            }
            else
            {
                do
                {
                    seq++;
                    code = HumanIdRules.Format(HumanIdRules.FinancialAccountPrefix, seq, effectiveDevice);
                } while (!existingCodes.Add(code));
            }

            using var update = conn.CreateCommand();
            update.Transaction = tx;
            update.CommandText = "UPDATE FinancialAccounts SET Code = @Code WHERE Id = @Id;";
            update.Parameters.AddWithValue("@Code", code);
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }

        AdvanceSequenceToAtLeast(conn, tx, HumanIdRules.FinancialAccountSequence, seq);
    }

    private static void BackfillCashReconciliations(SqliteConnection conn, SqliteTransaction tx, string deviceCode)
    {
        if (!TableExists(conn, tx, "CashReconciliations"))
            return;

        // Approved reconciliations are protected by TR_CashReconciliations_ApprovedLock; temporarily
        // suspend it within this atomic migration transaction to assign permanent ReconciliationNumber,
        // then immediately restore the exact trigger before committing.
        using (var dropLock = conn.CreateCommand())
        {
            dropLock.Transaction = tx;
            dropLock.CommandText = "DROP TRIGGER IF EXISTS TR_CashReconciliations_ApprovedLock;";
            dropLock.ExecuteNonQuery();
        }

        BackfillStandardTable(
            conn,
            tx,
            "CashReconciliations",
            "ReconciliationNumber",
            HumanIdRules.CashReconciliationPrefix,
            HumanIdRules.CashReconciliationSequence,
            "CountedAtUtc ASC, CreatedAtUtc ASC, Id ASC",
            deviceCode);

        using (var restoreLock = conn.CreateCommand())
        {
            restoreLock.Transaction = tx;
            restoreLock.CommandText = """
                CREATE TRIGGER IF NOT EXISTS TR_CashReconciliations_ApprovedLock
                BEFORE UPDATE ON CashReconciliations
                WHEN OLD.ApprovedAtUtc IS NOT NULL
                BEGIN
                    SELECT RAISE(ABORT, 'التسوية المعتمدة غير قابلة للتعديل.');
                END;
                """;
            restoreLock.ExecuteNonQuery();
        }
    }

    private static void BackfillManualStockAdjustments(SqliteConnection conn, SqliteTransaction tx, string deviceCode)
    {
        if (!TableExists(conn, tx, "StockMovements"))
            return;

        var orderBy = ColumnExists(conn, tx, "StockMovements", "MovementSeq")
            ? "MovementSeq ASC, OccurredAtUtc ASC, Id ASC"
            : "OccurredAtUtc ASC, Id ASC";

        BackfillStandardTable(
            conn,
            tx,
            "StockMovements",
            "AdjustmentNumber",
            HumanIdRules.ManualStockAdjustmentPrefix,
            HumanIdRules.ManualStockAdjustmentSequence,
            orderBy,
            deviceCode,
            extraWhere: "ReferenceType = 'Manual'");
    }

    private static HashSet<string> LoadExistingCodes(
        SqliteConnection conn,
        SqliteTransaction tx,
        string table,
        string column,
        out long maxParsedSeq)
    {
        maxParsedSeq = 0;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {column} FROM {table} WHERE {column} IS NOT NULL AND TRIM({column}) <> '';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var code = reader.GetString(0).Trim();
            set.Add(code);
            var dashIdx = code.LastIndexOf('-');
            if (dashIdx >= 0 && dashIdx + 1 < code.Length
                && long.TryParse(code[(dashIdx + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                && parsed > maxParsedSeq)
            {
                maxParsedSeq = parsed;
            }
        }

        return set;
    }

    private static long ReadSequenceValue(SqliteConnection conn, SqliteTransaction tx, string sequenceName)
    {
        if (!TableExists(conn, tx, "LocalSequences"))
            return 0;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COALESCE(CurrentValue, 0) FROM LocalSequences WHERE Name = @Name LIMIT 1;";
        cmd.Parameters.AddWithValue("@Name", sequenceName);
        var val = cmd.ExecuteScalar();
        return val is null or DBNull ? 0 : Convert.ToInt64(val);
    }

    private static void AdvanceSequenceToAtLeast(SqliteConnection conn, SqliteTransaction tx, string sequenceName, long value)
    {
        if (value <= 0 || !TableExists(conn, tx, "LocalSequences"))
            return;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO LocalSequences (Name, CurrentValue)
            VALUES (@Name, @Val)
            ON CONFLICT(Name) DO UPDATE SET CurrentValue = CASE WHEN CurrentValue < @Val THEN @Val ELSE CurrentValue END;
            """;
        cmd.Parameters.AddWithValue("@Name", sequenceName);
        cmd.Parameters.AddWithValue("@Val", value);
        cmd.ExecuteNonQuery();
    }

    private static void DropHumanIdTriggers(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        var sql = new System.Text.StringBuilder();
        foreach (var (table, column, _, _) in HumanIdTargets)
        {
            sql.AppendLine($"DROP TRIGGER IF EXISTS TR_{table}_{column}_NonEmpty;");
            sql.AppendLine($"DROP TRIGGER IF EXISTS TR_{table}_{column}_AutoAssign;");
            sql.AppendLine($"DROP TRIGGER IF EXISTS TR_{table}_{column}_Immutable;");
        }
        sql.AppendLine("DROP TRIGGER IF EXISTS TR_StockMovements_AdjustmentNumber_NonEmpty;");
        sql.AppendLine("DROP TRIGGER IF EXISTS TR_StockMovements_AdjustmentNumber_AutoAssign;");
        sql.AppendLine("DROP TRIGGER IF EXISTS TR_StockMovements_AdjustmentNumber_Immutable;");
        cmd.CommandText = sql.ToString();
        cmd.ExecuteNonQuery();
    }

    private static void CreateHumanIdIndexesAndTriggers(SqliteConnection conn, SqliteTransaction tx)
    {
        var sql = new System.Text.StringBuilder();

        foreach (var (table, column, prefix, sequenceName) in HumanIdTargets)
        {
            if (!TableExists(conn, tx, table))
                continue;

            // Unconditional unique index: soft-deleted rows remain indexed so IDs are never reused.
            sql.AppendLine($"CREATE UNIQUE INDEX IF NOT EXISTS UX_{table}_{column} ON {table}({column});");

            // Reject whitespace/empty string inserts explicitly.
            sql.AppendLine($"""
                CREATE TRIGGER IF NOT EXISTS TR_{table}_{column}_NonEmpty
                BEFORE INSERT ON {table}
                WHEN NEW.{column} IS NOT NULL AND TRIM(NEW.{column}) = ''
                BEGIN
                    SELECT RAISE(ABORT, 'الرمز التعريفي لا يمكن أن يكون فارغاً.');
                END;
                """);

            // Safety net for any raw SQL insert omitting the column: atomically assign from LocalSequences.
            var deviceExpr = table == "FinancialAccounts"
                ? """
                  CASE
                      WHEN NEW.IsSystem = 1 THEN ''
                      WHEN COALESCE((SELECT UPPER(TRIM(DeviceCode)) FROM SyncState WHERE Id = 1), 'D01') IN ('', 'D01') THEN ''
                      ELSE (SELECT UPPER(TRIM(DeviceCode)) FROM SyncState WHERE Id = 1) || '-'
                  END
                  """
                : """
                  CASE
                      WHEN COALESCE((SELECT UPPER(TRIM(DeviceCode)) FROM SyncState WHERE Id = 1), 'D01') IN ('', 'D01') THEN ''
                      ELSE (SELECT UPPER(TRIM(DeviceCode)) FROM SyncState WHERE Id = 1) || '-'
                  END
                  """;

            var autoUpdateFilter = table == "CashReconciliations"
                ? $"WHERE Id = NEW.Id AND {column} IS NULL AND ApprovedAtUtc IS NULL"
                : $"WHERE Id = NEW.Id AND {column} IS NULL";

            sql.AppendLine($"""
                CREATE TRIGGER IF NOT EXISTS TR_{table}_{column}_AutoAssign
                AFTER INSERT ON {table}
                WHEN NEW.{column} IS NULL
                BEGIN
                    INSERT INTO LocalSequences (Name, CurrentValue)
                    VALUES ('{sequenceName}', 1)
                    ON CONFLICT(Name) DO UPDATE SET CurrentValue = CurrentValue + 1;

                    UPDATE {table}
                    SET {column} = '{prefix}-' || ({deviceExpr}) || printf('%05d', (SELECT CurrentValue FROM LocalSequences WHERE Name = '{sequenceName}'))
                    {autoUpdateFilter};
                END;
                """);

            // Once assigned, the short ID is permanent and can never be modified or cleared.
            sql.AppendLine($"""
                CREATE TRIGGER IF NOT EXISTS TR_{table}_{column}_Immutable
                BEFORE UPDATE OF {column} ON {table}
                WHEN OLD.{column} IS NOT NULL AND TRIM(OLD.{column}) <> '' AND (NEW.{column} IS NULL OR NEW.{column} <> OLD.{column})
                BEGIN
                    SELECT RAISE(ABORT, 'الرمز التعريفي دائم ولا يمكن تعديله بعد التعيين.');
                END;
                """);
        }

        if (TableExists(conn, tx, "StockMovements"))
        {
            sql.AppendLine("""
                CREATE UNIQUE INDEX IF NOT EXISTS UX_StockMovements_AdjustmentNumber
                    ON StockMovements(AdjustmentNumber)
                    WHERE AdjustmentNumber IS NOT NULL;

                CREATE TRIGGER IF NOT EXISTS TR_StockMovements_AdjustmentNumber_NonEmpty
                BEFORE INSERT ON StockMovements
                WHEN NEW.AdjustmentNumber IS NOT NULL AND TRIM(NEW.AdjustmentNumber) = ''
                BEGIN
                    SELECT RAISE(ABORT, 'رقم تسوية المخزون لا يمكن أن يكون فارغاً.');
                END;

                CREATE TRIGGER IF NOT EXISTS TR_StockMovements_AdjustmentNumber_AutoAssign
                AFTER INSERT ON StockMovements
                WHEN NEW.ReferenceType = 'Manual' AND NEW.AdjustmentNumber IS NULL
                BEGIN
                    INSERT INTO LocalSequences (Name, CurrentValue)
                    VALUES ('EntityCode_ADJ', 1)
                    ON CONFLICT(Name) DO UPDATE SET CurrentValue = CurrentValue + 1;

                    UPDATE StockMovements
                    SET AdjustmentNumber = 'ADJ-' || (
                        CASE
                            WHEN COALESCE((SELECT UPPER(TRIM(DeviceCode)) FROM SyncState WHERE Id = 1), 'D01') IN ('', 'D01') THEN ''
                            ELSE (SELECT UPPER(TRIM(DeviceCode)) FROM SyncState WHERE Id = 1) || '-'
                        END
                    ) || printf('%05d', (SELECT CurrentValue FROM LocalSequences WHERE Name = 'EntityCode_ADJ'))
                    WHERE Id = NEW.Id AND AdjustmentNumber IS NULL;
                END;

                CREATE TRIGGER IF NOT EXISTS TR_StockMovements_AdjustmentNumber_Immutable
                BEFORE UPDATE OF AdjustmentNumber ON StockMovements
                WHEN OLD.AdjustmentNumber IS NOT NULL AND TRIM(OLD.AdjustmentNumber) <> '' AND (NEW.AdjustmentNumber IS NULL OR NEW.AdjustmentNumber <> OLD.AdjustmentNumber)
                BEGIN
                    SELECT RAISE(ABORT, 'رقم تسوية المخزون دائم ولا يمكن تعديله بعد التعيين.');
                END;
                """);
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql.ToString();
        cmd.ExecuteNonQuery();
    }

    private static string SnapshotFinancialAndStockChecksum(SqliteConnection conn, SqliteTransaction tx)
    {
        long ScalarOrZero(string table, string expr)
        {
            if (!TableExists(conn, tx, table))
                return 0;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT COALESCE({expr}, 0) FROM {table};";
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        return string.Join("|",
            ScalarOrZero("JournalLines", "SUM(DebitMinor)"),
            ScalarOrZero("JournalLines", "SUM(CreditMinor)"),
            ScalarOrZero("Customers", "SUM(BalanceMinor)"),
            ScalarOrZero("Suppliers", "SUM(BalanceMinor)"),
            ScalarOrZero("MedicineBatches", "SUM(QuantityRemaining)"),
            ScalarOrZero("Sales", "SUM(NetTotalMinor)"),
            ScalarOrZero("Sales", "SUM(PaidAmountMinor)"),
            ScalarOrZero("Purchases", "SUM(TotalCostMinor)"),
            ScalarOrZero("Purchases", "SUM(PaidAmountMinor)"));
    }
}
