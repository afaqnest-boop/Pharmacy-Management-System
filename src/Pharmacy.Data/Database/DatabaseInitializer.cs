using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    private readonly SqliteConnectionFactory _factory;

    public DatabaseInitializer(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    public void Initialize(string? bundledCloudConfigPath = null)
    {
        using var conn = _factory.OpenConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS SchemaMigrations (
                    Version INTEGER PRIMARY KEY,
                    Name TEXT NOT NULL,
                    AppliedAtUtc TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        var currentVersion = GetCurrentVersion(conn);
        if (currentVersion < 1)
        {
            ApplyMigration1(conn);
        }

        if (GetCurrentVersion(conn) < 2)
        {
            ApplyMigration2(conn);
        }

        if (GetCurrentVersion(conn) < 3)
        {
            ApplyMigration3(conn);
        }

        if (GetCurrentVersion(conn) < 4)
        {
            ApplyMigration4(conn);
        }

        if (GetCurrentVersion(conn) < 5)
        {
            ApplyMigration5(conn);
        }

        if (GetCurrentVersion(conn) < 6)
        {
            ApplyMigration6(conn);
        }

        if (GetCurrentVersion(conn) < 7)
        {
            ApplyMigration7(conn);
        }

        if (GetCurrentVersion(conn) < 8)
        {
            ApplyMigration8(conn);
        }

        if (GetCurrentVersion(conn) < 9)
        {
            ApplyMigration9(conn);
        }

        if (GetCurrentVersion(conn) < 10)
        {
            ApplyMigration10(conn);
        }

        if (GetCurrentVersion(conn) < 11)
        {
            ApplyMigration11(conn);
        }

        if (GetCurrentVersion(conn) < 12)
        {
            ApplyMigration12(conn);
        }

        if (GetCurrentVersion(conn) < 13)
        {
            ApplyMigration13(conn);
        }

        if (GetCurrentVersion(conn) < 14)
        {
            ApplyMigration14(conn);
        }

        if (GetCurrentVersion(conn) < 15)
        {
            ApplyMigration15(conn);
        }

        if (GetCurrentVersion(conn) < 16)
        {
            ApplyMigration16(conn);
        }

        if (GetCurrentVersion(conn) < 17)
        {
            ApplyMigration17(conn);
        }

        if (GetCurrentVersion(conn) < 18)
        {
            ApplyMigration18(conn);
        }

        if (GetCurrentVersion(conn) < 19)
        {
            ApplyMigration19(conn);
        }

        if (GetCurrentVersion(conn) < 20)
        {
            ApplyMigration20(conn);
        }

        if (GetCurrentVersion(conn) < 21)
        {
            ApplyMigration21(conn);
        }

        if (GetCurrentVersion(conn) < 22)
        {
            ApplyMigration22(conn);
        }

        if (GetCurrentVersion(conn) < 23)
        {
            ApplyMigration23(conn);
        }

        if (GetCurrentVersion(conn) < 24)
        {
            ApplyMigration24(conn);
        }

        if (GetCurrentVersion(conn) < 25)
        {
            ApplyMigration25(conn);
        }

        if (GetCurrentVersion(conn) < 26)
        {
            ApplyMigration26(conn);
        }

        if (GetCurrentVersion(conn) < 27)
        {
            ApplyMigration27(conn);
        }

        if (GetCurrentVersion(conn) < 28)
        {
            ApplyMigration28(conn);
        }

        if (GetCurrentVersion(conn) < 29)
        {
            ApplyMigration29(conn);
        }

        if (GetCurrentVersion(conn) < 30)
        {
            ApplyMigration30(conn);
        }

        if (GetCurrentVersion(conn) < 31)
        {
            ApplyMigration31(conn);
        }

        if (GetCurrentVersion(conn) >= 32)
        {
            RepairPrePullMigration32IfNeeded(conn);
        }

        if (GetCurrentVersion(conn) < 32)
        {
            ApplyMigration32(conn);
        }

        if (GetCurrentVersion(conn) < 33)
        {
            ApplyMigration33(conn);
        }

        if (GetCurrentVersion(conn) < 34)
        {
            ApplyMigration34(conn);
        }

        if (GetCurrentVersion(conn) < ForeignCurrencyMigrationVersion)
        {
            if (currentVersion > 0)
                BackupBefore(ForeignCurrencyMigrationVersion);
            ApplyMigration35(conn);
        }

        if (GetCurrentVersion(conn) < NotificationsMigrationVersion)
        {
            ApplyMigration36(conn);
        }

        if (GetCurrentVersion(conn) < SearchMigrationVersion)
        {
            ApplyMigration37(conn);
        }

        if (GetCurrentVersion(conn) < VoucherCurrencyMigrationVersion)
        {
            ApplyMigration38(conn);
        }

        if (GetCurrentVersion(conn) < NotificationsPermissionMigrationVersion)
        {
            ApplyMigration39(conn);
        }

        if (GetCurrentVersion(conn) < SaleShortagesMigrationVersion)
        {
            ApplyMigration40(conn);
        }

        if (GetCurrentVersion(conn) < CashierShiftsMigrationVersion)
        {
            // An older database was already copied before migration 35 of this same run.
            if (currentVersion >= ForeignCurrencyMigrationVersion)
                BackupBefore(CashierShiftsMigrationVersion);
            ApplyMigration41(conn);
        }

        if (GetCurrentVersion(conn) < CashierFloatsMigrationVersion)
        {
            // A database that already has shifts gets its own copy first; older ones were copied above.
            if (currentVersion >= CashierShiftsMigrationVersion)
                BackupBefore(CashierFloatsMigrationVersion);
            ApplyMigration42(conn);
        }

        if (GetCurrentVersion(conn) < PurchaseDueDateMigrationVersion)
        {
            ApplyMigration43(conn);
        }

        if (GetCurrentVersion(conn) < SupplierCreditMigrationVersion)
        {
            ApplyMigration44(conn);
        }

        if (GetCurrentVersion(conn) < FreeGoodsMigrationVersion)
        {
            ApplyMigration45(conn);
        }

        if (GetCurrentVersion(conn) < InventoryReportsMigrationVersion)
        {
            ApplyMigration46(conn);
        }

        if (GetCurrentVersion(conn) < SaleDueDateMigrationVersion)
        {
            ApplyMigration47(conn);
        }

        if (GetCurrentVersion(conn) < GrantableScreensMigrationVersion)
        {
            ApplyMigration48(conn);
        }

        SeedDefaultsIfNeeded(conn);

        if (!string.IsNullOrWhiteSpace(bundledCloudConfigPath) && File.Exists(bundledCloudConfigPath))
        {
            TryApplyBundledCloudConfig(conn, bundledCloudConfigPath);
        }
    }

    private static int GetCurrentVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM SchemaMigrations;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static void ApplyMigration1(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Medicines (
                Id TEXT PRIMARY KEY,
                Barcode TEXT NULL,
                ArabicName TEXT NOT NULL,
                ScientificName TEXT NULL,
                Category TEXT NULL,
                Unit TEXT NOT NULL DEFAULT 'علبة',
                DefaultPurchasePriceMinor INTEGER NOT NULL DEFAULT 0,
                SalePriceMinor INTEGER NOT NULL DEFAULT 0,
                ReorderLevel INTEGER NOT NULL DEFAULT 10,
                IsActive INTEGER NOT NULL DEFAULT 1,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                DeletedAtUtc TEXT NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS IX_Medicines_Barcode_Active
                ON Medicines(Barcode)
                WHERE Barcode IS NOT NULL AND Barcode <> '' AND DeletedAtUtc IS NULL;
            CREATE INDEX IF NOT EXISTS IX_Medicines_ArabicName ON Medicines(ArabicName);
            CREATE INDEX IF NOT EXISTS IX_Medicines_ScientificName ON Medicines(ScientificName);
            CREATE INDEX IF NOT EXISTS IX_Medicines_UpdatedAtUtc ON Medicines(UpdatedAtUtc);

            CREATE TABLE IF NOT EXISTS MedicineBatches (
                Id TEXT PRIMARY KEY,
                MedicineId TEXT NOT NULL,
                BatchNumber TEXT NOT NULL,
                ExpiryDate TEXT NOT NULL,
                QuantityRemaining INTEGER NOT NULL DEFAULT 0,
                UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_MedicineBatches_FEFO
                ON MedicineBatches(MedicineId, ExpiryDate, QuantityRemaining);
            CREATE INDEX IF NOT EXISTS IX_MedicineBatches_Expiry
                ON MedicineBatches(ExpiryDate, QuantityRemaining);

            CREATE TABLE IF NOT EXISTS Suppliers (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Phone TEXT NULL,
                Address TEXT NULL,
                Notes TEXT NULL,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                DeletedAtUtc TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_Suppliers_Name ON Suppliers(Name);

            CREATE TABLE IF NOT EXISTS Users (
                Id TEXT PRIMARY KEY,
                Username TEXT NOT NULL UNIQUE,
                PasswordHash TEXT NOT NULL,
                FullName TEXT NOT NULL,
                Role TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                UpdatedAtUtc TEXT NOT NULL,
                DeletedAtUtc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS Purchases (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                InvoiceNumber TEXT NOT NULL UNIQUE,
                SupplierId TEXT NULL,
                SupplierInvoiceRef TEXT NULL,
                PurchaseDateUtc TEXT NOT NULL,
                TotalCostMinor INTEGER NOT NULL,
                Notes TEXT NULL,
                RecordedByUserId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
                FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_Purchases_DateUtc ON Purchases(PurchaseDateUtc);

            CREATE TABLE IF NOT EXISTS PurchaseItems (
                Id TEXT PRIMARY KEY,
                PurchaseId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NOT NULL,
                BatchNumber TEXT NOT NULL,
                ExpiryDate TEXT NOT NULL,
                Quantity INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL,
                LineTotalMinor INTEGER NOT NULL,
                FOREIGN KEY (PurchaseId) REFERENCES Purchases(Id),
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_PurchaseItems_PurchaseId ON PurchaseItems(PurchaseId);

            CREATE TABLE IF NOT EXISTS Sales (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                InvoiceNumber TEXT NOT NULL UNIQUE,
                SaleDateUtc TEXT NOT NULL,
                CustomerName TEXT NULL,
                SubtotalMinor INTEGER NOT NULL,
                DiscountMinor INTEGER NOT NULL DEFAULT 0,
                NetTotalMinor INTEGER NOT NULL,
                PaidAmountMinor INTEGER NOT NULL,
                ChangeAmountMinor INTEGER NOT NULL DEFAULT 0,
                PaymentMethod TEXT NOT NULL DEFAULT 'Cash',
                Status TEXT NOT NULL DEFAULT 'Completed',
                CashierUserId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (CashierUserId) REFERENCES Users(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_Sales_DateUtc ON Sales(SaleDateUtc);
            CREATE INDEX IF NOT EXISTS IX_Sales_Status_DateUtc ON Sales(Status, SaleDateUtc);

            CREATE TABLE IF NOT EXISTS SaleItems (
                Id TEXT PRIMARY KEY,
                SaleId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NULL,
                Quantity INTEGER NOT NULL,
                UnitPriceMinor INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL,
                LineTotalMinor INTEGER NOT NULL,
                FOREIGN KEY (SaleId) REFERENCES Sales(Id),
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_SaleItems_SaleId ON SaleItems(SaleId);
            CREATE INDEX IF NOT EXISTS IX_SaleItems_MedicineId ON SaleItems(MedicineId);

            CREATE TABLE IF NOT EXISTS StockMovements (
                Id TEXT PRIMARY KEY,
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                MedicineId TEXT NOT NULL,
                BatchId TEXT NULL,
                MovementType TEXT NOT NULL,
                QuantityDelta INTEGER NOT NULL,
                UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                ReferenceType TEXT NOT NULL,
                ReferenceId TEXT NULL,
                Notes TEXT NULL,
                OccurredAtUtc TEXT NOT NULL,
                FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
            );

            CREATE INDEX IF NOT EXISTS IX_StockMovements_Medicine ON StockMovements(MedicineId, OccurredAtUtc);

            CREATE TABLE IF NOT EXISTS AppSettings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL,
                IsEncrypted INTEGER NOT NULL DEFAULT 0,
                UpdatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS LocalSequences (
                Name TEXT PRIMARY KEY,
                CurrentValue INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS SyncOutbox (
                SeqNo INTEGER PRIMARY KEY AUTOINCREMENT,
                EventId TEXT NOT NULL UNIQUE,
                AggregateType TEXT NOT NULL,
                AggregateId TEXT NOT NULL,
                Operation TEXT NOT NULL,
                SchemaVersion INTEGER NOT NULL DEFAULT 1,
                PayloadJson TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                Status TEXT NOT NULL DEFAULT 'Pending',
                RetryCount INTEGER NOT NULL DEFAULT 0,
                NextAttemptAtUtc TEXT NULL,
                LastError TEXT NULL,
                SyncedAtUtc TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_SyncOutbox_Pending
                ON SyncOutbox(Status, NextAttemptAtUtc, SeqNo);

            CREATE TABLE IF NOT EXISTS SyncState (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                PharmacyId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                DeviceCode TEXT NOT NULL DEFAULT 'D01',
                CloudBaseUrl TEXT NOT NULL DEFAULT '',
                LastPushedSeqNo INTEGER NOT NULL DEFAULT 0,
                LastPulledCursor TEXT NULL,
                LastSuccessfulSyncAtUtc TEXT NULL,
                LastSyncError TEXT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (1, 'InitialCloudReadySchema', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();

        tx.Commit();
    }

    /// <summary>
    /// Rebuilds MedicineBatches so QuantityRemaining cannot be negative.
    /// SQLite cannot add a CHECK constraint with ALTER TABLE, so the table is copied,
    /// replaced, and its indexes are recreated inside one transaction.
    /// </summary>
    private static void ApplyMigration2(SqliteConnection conn)
    {
        using (var inspect = conn.CreateCommand())
        {
            inspect.CommandText = "SELECT COUNT(*) FROM MedicineBatches WHERE QuantityRemaining < 0;";
            var negatives = Convert.ToInt32(inspect.ExecuteScalar());
            if (negatives > 0)
            {
                throw new InvalidOperationException(
                    $"تعذر تفعيل حماية الكمية غير السالبة: توجد {negatives} تشغيلة بكمية سالبة. لم يتم تعديل قاعدة البيانات.");
            }
        }

        using (var fkOff = conn.CreateCommand())
        {
            fkOff.CommandText = "PRAGMA foreign_keys = OFF;";
            fkOff.ExecuteNonQuery();
        }

        using (var fkState = conn.CreateCommand())
        {
            fkState.CommandText = "PRAGMA foreign_keys;";
            var enabled = Convert.ToInt32(fkState.ExecuteScalar());
            if (enabled != 0)
            {
                throw new InvalidOperationException("تعذر إيقاف فحص العلاقات مؤقتاً قبل ترحيل جدول التشغيلات. لم يتم تعديل قاعدة البيانات.");
            }
        }

        using var tx = conn.BeginTransaction();
        try
        {
            using (var countCmd = conn.CreateCommand())
            {
                countCmd.Transaction = tx;
                countCmd.CommandText = "SELECT COUNT(*) FROM MedicineBatches;";
                var before = Convert.ToInt32(countCmd.ExecuteScalar());

                using var rebuild = conn.CreateCommand();
                rebuild.Transaction = tx;
                rebuild.CommandText = """
                    CREATE TABLE MedicineBatches_v2 (
                        Id TEXT PRIMARY KEY,
                        MedicineId TEXT NOT NULL,
                        BatchNumber TEXT NOT NULL,
                        ExpiryDate TEXT NOT NULL,
                        QuantityRemaining INTEGER NOT NULL DEFAULT 0 CHECK (QuantityRemaining >= 0),
                        UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                        RowVersion INTEGER NOT NULL DEFAULT 1,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        FOREIGN KEY (MedicineId) REFERENCES Medicines(Id)
                    );

                    INSERT INTO MedicineBatches_v2 (
                        Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                        UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc
                    )
                    SELECT
                        Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                        UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc
                    FROM MedicineBatches;

                    DROP TABLE MedicineBatches;
                    ALTER TABLE MedicineBatches_v2 RENAME TO MedicineBatches;

                    CREATE INDEX IF NOT EXISTS IX_MedicineBatches_FEFO
                        ON MedicineBatches(MedicineId, ExpiryDate, QuantityRemaining);
                    CREATE INDEX IF NOT EXISTS IX_MedicineBatches_Expiry
                        ON MedicineBatches(ExpiryDate, QuantityRemaining);
                    """;
                rebuild.ExecuteNonQuery();

                countCmd.CommandText = "SELECT COUNT(*) FROM MedicineBatches;";
                var after = Convert.ToInt32(countCmd.ExecuteScalar());
                if (after != before)
                {
                    throw new InvalidOperationException("عدد تشغيلات الدواء بعد الترحيل لا يطابق العدد السابق. تم التراجع عن الترحيل.");
                }
            }

            using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "PRAGMA foreign_key_check;";
                using var problems = check.ExecuteReader();
                if (problems.Read())
                {
                    throw new InvalidOperationException("فشل التحقق من العلاقات بعد ترحيل جدول التشغيلات. تم التراجع عن الترحيل.");
                }
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (2, 'MedicineBatchNonNegativeQuantity', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        finally
        {
            using var fkOn = conn.CreateCommand();
            fkOn.CommandText = "PRAGMA foreign_keys = ON;";
            fkOn.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Prevents two batch rows for the same medicine, batch number, and expiry.
    /// Existing duplicate rows are left untouched and block the index until they are resolved.
    /// </summary>
    private static void ApplyMigration3(SqliteConnection conn)
    {
        using (var duplicates = conn.CreateCommand())
        {
            duplicates.CommandText = """
                SELECT COUNT(*) FROM (
                    SELECT 1
                    FROM MedicineBatches
                    GROUP BY MedicineId, BatchNumber, ExpiryDate
                    HAVING COUNT(*) > 1
                );
                """;
            var duplicateGroups = Convert.ToInt32(duplicates.ExecuteScalar());
            if (duplicateGroups > 0)
            {
                throw new InvalidOperationException(
                    $"تعذر منع تكرار التشغيلات: توجد {duplicateGroups} مجموعة مكررة بنفس الدواء ورقم التشغيلة وتاريخ الصلاحية. لم يتم حذف أو دمج أي مخزون أو حركات.");
            }
        }

        using var tx = conn.BeginTransaction();
        try
        {
            using (var index = conn.CreateCommand())
            {
                index.Transaction = tx;
                index.CommandText = """
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_MedicineBatches_Identity
                        ON MedicineBatches(MedicineId, BatchNumber, ExpiryDate);
                    """;
                index.ExecuteNonQuery();
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (3, 'UniqueMedicineBatchIdentity', @Now);";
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
    /// Adds an optional discount-reason column for internal sale review (not printed on receipts).
    /// Existing rows keep NULL; no data is wiped.
    /// </summary>
    private static void ApplyMigration4(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "Sales") && !ColumnExists(conn, tx, "Sales", "DiscountReason"))
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE Sales ADD COLUMN DiscountReason TEXT NULL;";
            alter.ExecuteNonQuery();
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (4, 'SaleDiscountReason', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Adds purchase payment/discount fields, optional sale price on purchase lines,
    /// supplier AP balance, and idempotency key for receiving. Existing purchases are
    /// marked fully paid so historical invoices do not create phantom supplier debt.
    /// </summary>
    private static void ApplyMigration5(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        if (TableExists(conn, tx, "Purchases"))
        {
            if (!ColumnExists(conn, tx, "Purchases", "DiscountMinor"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Purchases ADD COLUMN DiscountMinor INTEGER NOT NULL DEFAULT 0;";
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(conn, tx, "Purchases", "PaidAmountMinor"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Purchases ADD COLUMN PaidAmountMinor INTEGER NOT NULL DEFAULT 0;";
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(conn, tx, "Purchases", "PaymentStatus"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Purchases ADD COLUMN PaymentStatus TEXT NOT NULL DEFAULT 'Unpaid';";
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(conn, tx, "Purchases", "ClientRequestId"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Purchases ADD COLUMN ClientRequestId TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            // Historical rows predate AP tracking — treat them as already settled.
            using (var settle = conn.CreateCommand())
            {
                settle.Transaction = tx;
                settle.CommandText = """
                    UPDATE Purchases
                    SET PaidAmountMinor = TotalCostMinor,
                        PaymentStatus = 'Paid'
                    WHERE PaidAmountMinor = 0
                      AND DiscountMinor = 0
                      AND PaymentStatus = 'Unpaid'
                      AND ClientRequestId IS NULL;
                    """;
                settle.ExecuteNonQuery();
            }

            using (var idx = conn.CreateCommand())
            {
                idx.Transaction = tx;
                idx.CommandText = """
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_Purchases_ClientRequestId
                    ON Purchases(ClientRequestId)
                    WHERE ClientRequestId IS NOT NULL;
                    """;
                idx.ExecuteNonQuery();
            }
        }

        if (TableExists(conn, tx, "PurchaseItems") && !ColumnExists(conn, tx, "PurchaseItems", "UnitSalePriceMinor"))
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE PurchaseItems ADD COLUMN UnitSalePriceMinor INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }

        if (TableExists(conn, tx, "Suppliers") && !ColumnExists(conn, tx, "Suppliers", "BalanceMinor"))
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE Suppliers ADD COLUMN BalanceMinor INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (5, 'PurchaseReceivingPayments', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Adds optional Strength (e.g. 500mg) to the medicine catalog. Existing rows keep NULL.
    /// </summary>
    private static void ApplyMigration6(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "Medicines") && !ColumnExists(conn, tx, "Medicines", "Strength"))
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE Medicines ADD COLUMN Strength TEXT NULL;";
            alter.ExecuteNonQuery();
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (6, 'MedicineStrength', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Customers, sale AR fields, payment ledger with explicit allocations.
    /// Historical completed sales are marked Paid; PaidAmountMinor normalized to never exceed NetTotal.
    /// </summary>
    private static void ApplyMigration7(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        if (!TableExists(conn, tx, "Customers"))
        {
            using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                CREATE TABLE Customers (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL,
                    Phone TEXT NULL,
                    Address TEXT NULL,
                    Notes TEXT NULL,
                    BalanceMinor INTEGER NOT NULL DEFAULT 0,
                    RowVersion INTEGER NOT NULL DEFAULT 1,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    DeletedAtUtc TEXT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_Customers_Name_Active
                ON Customers(Name)
                WHERE DeletedAtUtc IS NULL;
                """;
            idx.ExecuteNonQuery();
        }

        if (TableExists(conn, tx, "Sales"))
        {
            if (!ColumnExists(conn, tx, "Sales", "CustomerId"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Sales ADD COLUMN CustomerId TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(conn, tx, "Sales", "PaymentStatus"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Sales ADD COLUMN PaymentStatus TEXT NOT NULL DEFAULT 'Paid';";
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(conn, tx, "Sales", "ClientRequestId"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Sales ADD COLUMN ClientRequestId TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            // Normalize historical cash tenders: PaidAmountMinor = applied amount (<= NetTotal).
            using (var normalize = conn.CreateCommand())
            {
                normalize.Transaction = tx;
                normalize.CommandText = """
                    UPDATE Sales
                    SET ChangeAmountMinor = CASE
                            WHEN PaidAmountMinor > NetTotalMinor THEN PaidAmountMinor - NetTotalMinor
                            ELSE ChangeAmountMinor
                        END,
                        PaidAmountMinor = CASE
                            WHEN PaidAmountMinor > NetTotalMinor THEN NetTotalMinor
                            ELSE PaidAmountMinor
                        END,
                        PaymentStatus = 'Paid'
                    WHERE Status = 'Completed'
                      AND ClientRequestId IS NULL
                      AND PaymentStatus = 'Paid';
                    """;
                normalize.ExecuteNonQuery();
            }

            using (var idx = conn.CreateCommand())
            {
                idx.Transaction = tx;
                idx.CommandText = """
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_Sales_ClientRequestId
                    ON Sales(ClientRequestId)
                    WHERE ClientRequestId IS NOT NULL;
                    """;
                idx.ExecuteNonQuery();
            }

            using (var idx = conn.CreateCommand())
            {
                idx.Transaction = tx;
                idx.CommandText = """
                    CREATE INDEX IF NOT EXISTS IX_Sales_CustomerId
                    ON Sales(CustomerId)
                    WHERE CustomerId IS NOT NULL;
                    """;
                idx.ExecuteNonQuery();
            }
        }

        if (!TableExists(conn, tx, "SalePayments"))
        {
            using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                CREATE TABLE SalePayments (
                    Id TEXT PRIMARY KEY,
                    CustomerId TEXT NULL,
                    AmountMinor INTEGER NOT NULL,
                    PaymentMethod TEXT NOT NULL DEFAULT 'Cash',
                    PaidAtUtc TEXT NOT NULL,
                    RecordedByUserId TEXT NOT NULL,
                    Notes TEXT NULL,
                    ClientRequestId TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    FOREIGN KEY (CustomerId) REFERENCES Customers(Id),
                    FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                );
                """;
            create.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE UNIQUE INDEX IF NOT EXISTS UX_SalePayments_ClientRequestId
                ON SalePayments(ClientRequestId)
                WHERE ClientRequestId IS NOT NULL;
                """;
            idx.ExecuteNonQuery();
        }

        if (!TableExists(conn, tx, "SalePaymentAllocations"))
        {
            using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                CREATE TABLE SalePaymentAllocations (
                    Id TEXT PRIMARY KEY,
                    PaymentId TEXT NOT NULL,
                    SaleId TEXT NOT NULL,
                    AmountMinor INTEGER NOT NULL,
                    FOREIGN KEY (PaymentId) REFERENCES SalePayments(Id),
                    FOREIGN KEY (SaleId) REFERENCES Sales(Id)
                );
                """;
            create.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_SalePaymentAllocations_SaleId
                ON SalePaymentAllocations(SaleId);
                """;
            idx.ExecuteNonQuery();
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (7, 'SalesCustomersAndPayments', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Supplier AP ledger: PurchasePayments + allocations.
    /// Backfills one payment per historical purchase with PaidAmountMinor &gt; 0 and a SupplierId.
    /// Does not modify Suppliers.BalanceMinor or purchase totals/statuses.
    /// Historical payment method is Other (unknown). RecordedByUserId comes from the purchase.
    /// </summary>
    private static void ApplyMigration8(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        if (!TableExists(conn, tx, "PurchasePayments"))
        {
            using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                CREATE TABLE PurchasePayments (
                    Id TEXT PRIMARY KEY,
                    SupplierId TEXT NULL,
                    AmountMinor INTEGER NOT NULL,
                    PaymentMethod TEXT NOT NULL DEFAULT 'Other',
                    PaidAtUtc TEXT NOT NULL,
                    RecordedByUserId TEXT NOT NULL,
                    Notes TEXT NULL,
                    ClientRequestId TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    FOREIGN KEY (SupplierId) REFERENCES Suppliers(Id),
                    FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                );
                """;
            create.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE UNIQUE INDEX IF NOT EXISTS UX_PurchasePayments_ClientRequestId
                ON PurchasePayments(ClientRequestId)
                WHERE ClientRequestId IS NOT NULL;
                """;
            idx.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_PurchasePayments_SupplierId
                ON PurchasePayments(SupplierId)
                WHERE SupplierId IS NOT NULL;
                """;
            idx.ExecuteNonQuery();
        }

        if (!TableExists(conn, tx, "PurchasePaymentAllocations"))
        {
            using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                CREATE TABLE PurchasePaymentAllocations (
                    Id TEXT PRIMARY KEY,
                    PaymentId TEXT NOT NULL,
                    PurchaseId TEXT NOT NULL,
                    AmountMinor INTEGER NOT NULL,
                    FOREIGN KEY (PaymentId) REFERENCES PurchasePayments(Id),
                    FOREIGN KEY (PurchaseId) REFERENCES Purchases(Id)
                );
                """;
            create.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_PurchasePaymentAllocations_PurchaseId
                ON PurchasePaymentAllocations(PurchaseId);
                """;
            idx.ExecuteNonQuery();
        }

        // Idempotent backfill: one ledger row per paid purchase with a supplier.
        if (TableExists(conn, tx, "Purchases") && ColumnExists(conn, tx, "Purchases", "PaidAmountMinor"))
        {
            using var select = conn.CreateCommand();
            select.Transaction = tx;
            select.CommandText = """
                SELECT p.Id, p.SupplierId, p.PaidAmountMinor, p.PurchaseDateUtc, p.CreatedAtUtc, p.RecordedByUserId, p.InvoiceNumber
                FROM Purchases p
                WHERE p.PaidAmountMinor > 0
                  AND p.SupplierId IS NOT NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM PurchasePayments pp
                      WHERE pp.ClientRequestId = 'purchase-init:' || p.Id
                  );
                """;
            using var r = select.ExecuteReader();
            var rows = new List<(string Id, string SupplierId, long Paid, string PaidAt, string Created, string UserId, string Inv)>();
            while (r.Read())
            {
                rows.Add((
                    r.GetString(0),
                    r.GetString(1),
                    r.GetInt64(2),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetString(6)));
            }
            r.Close();

            foreach (var row in rows)
            {
                var paymentId = Guid.NewGuid().ToString("D");
                var clientRequestId = "purchase-init:" + row.Id;

                using (var insPay = conn.CreateCommand())
                {
                    insPay.Transaction = tx;
                    insPay.CommandText = """
                        INSERT INTO PurchasePayments (
                            Id, SupplierId, AmountMinor, PaymentMethod, PaidAtUtc,
                            RecordedByUserId, Notes, ClientRequestId, CreatedAtUtc
                        ) VALUES (
                            @Id, @SupplierId, @Amount, 'Other', @PaidAt,
                            @UserId, @Notes, @ClientRequestId, @Created
                        );
                        """;
                    insPay.Parameters.AddWithValue("@Id", paymentId);
                    insPay.Parameters.AddWithValue("@SupplierId", row.SupplierId);
                    insPay.Parameters.AddWithValue("@Amount", row.Paid);
                    insPay.Parameters.AddWithValue("@PaidAt", row.PaidAt);
                    insPay.Parameters.AddWithValue("@UserId", row.UserId);
                    insPay.Parameters.AddWithValue("@Notes",
                        $"دفعة أولية عند الاستلام (ترحيل تاريخي) — فاتورة {row.Inv}");
                    insPay.Parameters.AddWithValue("@ClientRequestId", clientRequestId);
                    insPay.Parameters.AddWithValue("@Created", row.Created);
                    insPay.ExecuteNonQuery();
                }

                using var insAlloc = conn.CreateCommand();
                insAlloc.Transaction = tx;
                insAlloc.CommandText = """
                    INSERT INTO PurchasePaymentAllocations (Id, PaymentId, PurchaseId, AmountMinor)
                    VALUES (@Id, @PaymentId, @PurchaseId, @Amount);
                    """;
                insAlloc.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
                insAlloc.Parameters.AddWithValue("@PaymentId", paymentId);
                insAlloc.Parameters.AddWithValue("@PurchaseId", row.Id);
                insAlloc.Parameters.AddWithValue("@Amount", row.Paid);
                insAlloc.ExecuteNonQuery();
            }
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (8, 'SupplierAccountsAndPayments', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    private static void ApplyMigration9(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        if (!TableExists(conn, tx, "UserActivityLogs"))
        {
            using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                CREATE TABLE UserActivityLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserId TEXT NOT NULL,
                    Action TEXT NOT NULL,
                    Details TEXT NULL,
                    Result TEXT NOT NULL DEFAULT 'نجاح',
                    OccurredAtUtc TEXT NOT NULL,
                    FOREIGN KEY (UserId) REFERENCES Users(Id)
                );
                """;
            create.ExecuteNonQuery();
        }

        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            idx.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_UserActivityLogs_UserId_Occurred
                ON UserActivityLogs(UserId, OccurredAtUtc DESC);
                """;
            idx.ExecuteNonQuery();
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (9, 'UserActivityLogs', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    private static void ApplyMigration10(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        if (TableExists(conn, tx, "Users"))
        {
            if (!ColumnExists(conn, tx, "Users", "JobDescription"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Users ADD COLUMN JobDescription TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(conn, tx, "Users", "AllowedTabs"))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText = "ALTER TABLE Users ADD COLUMN AllowedTabs TEXT NULL;";
                alter.ExecuteNonQuery();
            }

            // Preserve existing role visibility: admin → all tabs, cashier → previous cashier set.
            using (var backfill = conn.CreateCommand())
            {
                backfill.Transaction = tx;
                backfill.CommandText = """
                    UPDATE Users
                    SET AllowedTabs = @AdminTabs
                    WHERE Role = @Admin AND (AllowedTabs IS NULL OR TRIM(AllowedTabs) = '');
                    """;
                backfill.Parameters.AddWithValue("@AdminTabs", AppNavKeys.DefaultsCsvForRole(UserRoles.Admin));
                backfill.Parameters.AddWithValue("@Admin", UserRoles.Admin);
                backfill.ExecuteNonQuery();
            }

            using (var backfill = conn.CreateCommand())
            {
                backfill.Transaction = tx;
                backfill.CommandText = """
                    UPDATE Users
                    SET AllowedTabs = @CashierTabs
                    WHERE Role <> @Admin AND (AllowedTabs IS NULL OR TRIM(AllowedTabs) = '');
                    """;
                backfill.Parameters.AddWithValue("@CashierTabs", AppNavKeys.DefaultsCsvForRole(UserRoles.Cashier));
                backfill.Parameters.AddWithValue("@Admin", UserRoles.Admin);
                backfill.ExecuteNonQuery();
            }
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (10, 'UserJobAndTabPermissions', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>Grants مرتجع سريع to accounts that already had نقطة البيع. Does not change posting rights.</summary>
    private static void ApplyMigration22(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT Id, AllowedTabs, Role FROM Users
                    WHERE AllowedTabs IS NOT NULL AND TRIM(AllowedTabs) <> '';
                    """;
                using var reader = cmd.ExecuteReader();
                var updates = new List<(string Id, string Tabs)>();
                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var tabs = reader.IsDBNull(1) ? null : reader.GetString(1);
                    var role = reader.IsDBNull(2) ? UserRoles.Cashier : reader.GetString(2);
                    var set = AppNavKeys.Parse(tabs);
                    if (set.Count == 0)
                        continue;
                    if ((role == UserRoles.Admin || set.Contains(AppNavKeys.Pos)) && set.Add(AppNavKeys.QuickReturn))
                        updates.Add((id, AppNavKeys.Serialize(AppNavKeys.All.Select(x => x.Key).Where(set.Contains))));
                }

                reader.Close();
                foreach (var (id, tabs) in updates)
                {
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                    upd.Parameters.AddWithValue("@Tabs", tabs);
                    upd.Parameters.AddWithValue("@Id", id);
                    upd.ExecuteNonQuery();
                }
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (22, 'QuickReturnNavKey', @Now);";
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

    /// <summary>Grants مرتجع للموردين to admins and accounts that already had المشتريات. Does not change posting rights.</summary>
    private static void ApplyMigration26(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT Id, AllowedTabs, Role FROM Users
                    WHERE AllowedTabs IS NOT NULL AND TRIM(AllowedTabs) <> '';
                    """;
                using var reader = cmd.ExecuteReader();
                var updates = new List<(string Id, string Tabs)>();
                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var tabs = reader.IsDBNull(1) ? null : reader.GetString(1);
                    var role = reader.IsDBNull(2) ? UserRoles.Cashier : reader.GetString(2);
                    var set = AppNavKeys.Parse(tabs);
                    if (set.Count == 0)
                        continue;
                    if ((role == UserRoles.Admin || set.Contains(AppNavKeys.Purchases)) && set.Add(AppNavKeys.PurchaseReturn))
                        updates.Add((id, AppNavKeys.Serialize(AppNavKeys.All.Select(x => x.Key).Where(set.Contains))));
                }

                reader.Close();
                foreach (var (id, tabs) in updates)
                {
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                    upd.Parameters.AddWithValue("@Tabs", tabs);
                    upd.Parameters.AddWithValue("@Id", id);
                    upd.ExecuteNonQuery();
                }
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (26, 'PurchaseReturnNavKey', @Now);";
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

    /// <summary>Grants تحصيل ديون العملاء to accounts that already had العملاء. Does not change invoice posting rights.</summary>
    private static void ApplyMigration25(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT Id, AllowedTabs, Role FROM Users
                    WHERE AllowedTabs IS NOT NULL AND TRIM(AllowedTabs) <> '';
                    """;
                using var reader = cmd.ExecuteReader();
                var updates = new List<(string Id, string Tabs)>();
                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var tabs = reader.IsDBNull(1) ? null : reader.GetString(1);
                    var role = reader.IsDBNull(2) ? UserRoles.Cashier : reader.GetString(2);
                    var set = AppNavKeys.Parse(tabs);
                    if (set.Count == 0)
                        continue;
                    if ((role == UserRoles.Admin || set.Contains(AppNavKeys.Customers)) && set.Add(AppNavKeys.DebtCollection))
                        updates.Add((id, AppNavKeys.Serialize(AppNavKeys.All.Select(x => x.Key).Where(set.Contains))));
                }

                reader.Close();
                foreach (var (id, tabs) in updates)
                {
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                    upd.Parameters.AddWithValue("@Tabs", tabs);
                    upd.Parameters.AddWithValue("@Id", id);
                    upd.ExecuteNonQuery();
                }
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (25, 'CustomerDebtCollectionNavKey', @Now);";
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
    /// Persist the standalone Users nav key for accounts that already had Settings access.
    /// </summary>
    private static void ApplyMigration11(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT Id, AllowedTabs, Role FROM Users
                WHERE AllowedTabs IS NOT NULL AND TRIM(AllowedTabs) <> '';
                """;
            using var reader = cmd.ExecuteReader();
            var updates = new List<(string Id, string Tabs)>();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                var tabs = reader.IsDBNull(1) ? null : reader.GetString(1);
                var role = reader.IsDBNull(2) ? UserRoles.Cashier : reader.GetString(2);
                var set = AppNavKeys.Parse(tabs);
                if (set.Count == 0)
                    continue;
                var changed = false;
                if (set.Contains(AppNavKeys.Settings) && !set.Contains(AppNavKeys.Users))
                {
                    set.Add(AppNavKeys.Users);
                    changed = true;
                }

                if (role == UserRoles.Admin && !set.Contains(AppNavKeys.Users))
                {
                    set.Add(AppNavKeys.Users);
                    changed = true;
                }

                if (changed)
                    updates.Add((id, AppNavKeys.Serialize(AppNavKeys.All.Select(x => x.Key).Where(set.Contains))));
            }

            reader.Close();
            foreach (var (id, tabs) in updates)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                upd.Parameters.AddWithValue("@Tabs", tabs);
                upd.Parameters.AddWithValue("@Id", id);
                upd.ExecuteNonQuery();
            }
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (11, 'StandaloneUsersNavKey', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Inventory count (جرد) sessions + lines; grant inventory-count tab to admins and
    /// users who already have inventory access.
    /// </summary>
    private static void ApplyMigration12(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS InventoryCountSessions (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL,
                    Notes TEXT NULL,
                    Status TEXT NOT NULL,
                    CountDateUtc TEXT NOT NULL,
                    CreatedByUserId TEXT NOT NULL,
                    CompletedAtUtc TEXT NULL,
                    CompletedByUserId TEXT NULL,
                    CancelledAtUtc TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    FOREIGN KEY (CreatedByUserId) REFERENCES Users(Id)
                );

                CREATE TABLE IF NOT EXISTS InventoryCountLines (
                    Id TEXT PRIMARY KEY,
                    SessionId TEXT NOT NULL,
                    MedicineId TEXT NOT NULL,
                    BatchId TEXT NULL,
                    BatchNumber TEXT NOT NULL,
                    ExpiryDate TEXT NOT NULL,
                    BookQty INTEGER NOT NULL,
                    CountedQty INTEGER NULL,
                    LineNotes TEXT NULL,
                    UnitCostMinor INTEGER NOT NULL DEFAULT 0,
                    MedicineArabicName TEXT NOT NULL DEFAULT '',
                    MedicineBarcode TEXT NULL,
                    FOREIGN KEY (SessionId) REFERENCES InventoryCountSessions(Id),
                    FOREIGN KEY (MedicineId) REFERENCES Medicines(Id)
                );

                CREATE INDEX IF NOT EXISTS IX_InventoryCountSessions_Status
                    ON InventoryCountSessions(Status, CountDateUtc DESC);
                CREATE INDEX IF NOT EXISTS IX_InventoryCountLines_Session
                    ON InventoryCountLines(SessionId);
                """;
            cmd.ExecuteNonQuery();
        }

        if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT Id, AllowedTabs, Role FROM Users
                WHERE AllowedTabs IS NOT NULL AND TRIM(AllowedTabs) <> '';
                """;
            using var reader = cmd.ExecuteReader();
            var updates = new List<(string Id, string Tabs)>();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                var tabs = reader.IsDBNull(1) ? null : reader.GetString(1);
                var role = reader.IsDBNull(2) ? UserRoles.Cashier : reader.GetString(2);
                var set = AppNavKeys.Parse(tabs);
                if (set.Count == 0)
                    continue;
                if (set.Contains(AppNavKeys.InventoryCount))
                    continue;
                if (role == UserRoles.Admin || set.Contains(AppNavKeys.Inventory))
                {
                    set.Add(AppNavKeys.InventoryCount);
                    updates.Add((id, AppNavKeys.Serialize(AppNavKeys.All.Select(x => x.Key).Where(set.Contains))));
                }
            }

            reader.Close();
            foreach (var (id, tabs) in updates)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                upd.Parameters.AddWithValue("@Tabs", tabs);
                upd.Parameters.AddWithValue("@Id", id);
                upd.ExecuteNonQuery();
            }
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (12, 'InventoryCountSessions', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Packaging units (العبوة): MedicineUnits table; optional packaging labels on sale/purchase lines.
    /// Stock quantities remain base units (حبة). FactorToBase always converts directly to حبة (no nested packs).
    /// </summary>
    private static void ApplyMigration13(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS MedicineUnits (
                    Id TEXT PRIMARY KEY,
                    MedicineId TEXT NOT NULL,
                    UnitNameAr TEXT NOT NULL,
                    FactorToBase INTEGER NOT NULL CHECK (FactorToBase >= 1),
                    SortOrder INTEGER NOT NULL DEFAULT 0,
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                    UNIQUE (MedicineId, UnitNameAr)
                );

                CREATE INDEX IF NOT EXISTS IX_MedicineUnits_Medicine
                    ON MedicineUnits(MedicineId, IsActive, SortOrder);
                """;
            cmd.ExecuteNonQuery();
        }

        // Seed base unit حبة=1 for every existing medicine (idempotent via UNIQUE).
        var medicineIds = new List<string>();
        using (var list = conn.CreateCommand())
        {
            list.Transaction = tx;
            list.CommandText = "SELECT Id FROM Medicines WHERE DeletedAtUtc IS NULL;";
            using var reader = list.ExecuteReader();
            while (reader.Read())
                medicineIds.Add(reader.GetString(0));
        }

        foreach (var medicineId in medicineIds)
        {
            using var seed = conn.CreateCommand();
            seed.Transaction = tx;
            seed.CommandText = """
                INSERT OR IGNORE INTO MedicineUnits (Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive)
                VALUES (@Id, @MedicineId, 'حبة', 1, 0, 1);
                """;
            seed.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("@MedicineId", medicineId);
            seed.ExecuteNonQuery();
        }

        void AddCol(string table, string column, string ddl)
        {
            if (!TableExists(conn, tx, table) || ColumnExists(conn, tx, table, column))
                return;
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {ddl};";
            alter.ExecuteNonQuery();
        }

        AddCol("SaleItems", "PackagingUnitNameAr", "PackagingUnitNameAr TEXT NULL");
        AddCol("SaleItems", "PackagingQty", "PackagingQty INTEGER NULL");
        AddCol("SaleItems", "PackagingFactor", "PackagingFactor INTEGER NOT NULL DEFAULT 1");
        AddCol("PurchaseItems", "PackagingUnitNameAr", "PackagingUnitNameAr TEXT NULL");
        AddCol("PurchaseItems", "PackagingQty", "PackagingQty INTEGER NULL");
        AddCol("PurchaseItems", "PackagingFactor", "PackagingFactor INTEGER NOT NULL DEFAULT 1");

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (13, 'PackagingUnits', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Movement sequence shared by every stock change, plus inventory-count observation columns
    /// and packaging updated timestamps. Does not rewrite historical quantities or completed counts.
    /// </summary>
    private static void ApplyMigration14(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        if (TableExists(conn, tx, "StockMovements") && !ColumnExists(conn, tx, "StockMovements", "MovementSeq"))
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE StockMovements ADD COLUMN MovementSeq INTEGER NULL;";
            alter.ExecuteNonQuery();
        }

        using (var seqTable = conn.CreateCommand())
        {
            seqTable.Transaction = tx;
            seqTable.CommandText = """
                CREATE TABLE IF NOT EXISTS LocalSequences (
                    Name TEXT PRIMARY KEY,
                    CurrentValue INTEGER NOT NULL DEFAULT 0
                );
                """;
            seqTable.ExecuteNonQuery();
        }

        if (TableExists(conn, tx, "StockMovements"))
        {
            var ids = new List<string>();
            using (var list = conn.CreateCommand())
            {
                list.Transaction = tx;
                list.CommandText = "SELECT Id FROM StockMovements WHERE MovementSeq IS NULL ORDER BY rowid ASC;";
                using var reader = list.ExecuteReader();
                while (reader.Read())
                    ids.Add(reader.GetString(0));
            }

            long next = 0;
            using (var max = conn.CreateCommand())
            {
                max.Transaction = tx;
                max.CommandText = "SELECT COALESCE(MAX(MovementSeq), 0) FROM StockMovements;";
                next = Convert.ToInt64(max.ExecuteScalar());
            }

            foreach (var id in ids)
            {
                next++;
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE StockMovements SET MovementSeq = @Seq WHERE Id = @Id;";
                upd.Parameters.AddWithValue("@Seq", next);
                upd.Parameters.AddWithValue("@Id", id);
                upd.ExecuteNonQuery();
            }

            using var seq = conn.CreateCommand();
            seq.Transaction = tx;
            seq.CommandText = """
                INSERT INTO LocalSequences (Name, CurrentValue)
                VALUES ('StockMovement', @Value)
                ON CONFLICT(Name) DO UPDATE SET CurrentValue = MAX(CurrentValue, excluded.CurrentValue);
                """;
            seq.Parameters.AddWithValue("@Value", next);
            seq.ExecuteNonQuery();

            using var index = conn.CreateCommand();
            index.Transaction = tx;
            index.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_StockMovements_BatchSeq
                ON StockMovements(BatchId, MovementSeq);
                """;
            index.ExecuteNonQuery();
        }

        void AddCol(string table, string column, string ddl)
        {
            if (!TableExists(conn, tx, table) || ColumnExists(conn, tx, table, column))
                return;
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {ddl};";
            alter.ExecuteNonQuery();
        }

        AddCol("InventoryCountLines", "ObservedThroughMovementSeq", "ObservedThroughMovementSeq INTEGER NULL");
        AddCol("InventoryCountLines", "ExpectedQtyAtObservation", "ExpectedQtyAtObservation INTEGER NULL");
        AddCol("InventoryCountLines", "ObservationAccepted", "ObservationAccepted INTEGER NOT NULL DEFAULT 0");
        AddCol("InventoryCountLines", "CountedAtUtc", "CountedAtUtc TEXT NULL");
        AddCol("MedicineUnits", "UpdatedAtUtc", "UpdatedAtUtc TEXT NULL");

        if (TableExists(conn, tx, "MedicineUnits") && ColumnExists(conn, tx, "MedicineUnits", "UpdatedAtUtc"))
        {
            using var stamp = conn.CreateCommand();
            stamp.Transaction = tx;
            stamp.CommandText = """
                UPDATE MedicineUnits
                SET UpdatedAtUtc = COALESCE(
                    (SELECT m.UpdatedAtUtc FROM Medicines m WHERE m.Id = MedicineUnits.MedicineId),
                    @Now)
                WHERE UpdatedAtUtc IS NULL OR TRIM(UpdatedAtUtc) = '';
                """;
            stamp.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            stamp.ExecuteNonQuery();
        }

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (14, 'StockMovementSequenceAndCountObservation', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Stores who voided an invoice, when, and why. Does not rewrite existing sales.
    /// </summary>
    private static void ApplyMigration15(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();

        void AddCol(string column, string ddl)
        {
            if (!TableExists(conn, tx, "Sales") || ColumnExists(conn, tx, "Sales", column))
                return;
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = $"ALTER TABLE Sales ADD COLUMN {ddl};";
            alter.ExecuteNonQuery();
        }

        AddCol("VoidedAtUtc", "VoidedAtUtc TEXT NULL");
        AddCol("VoidedByUserId", "VoidedByUserId TEXT NULL");
        AddCol("VoidReason", "VoidReason TEXT NULL");

        using var mig = conn.CreateCommand();
        mig.Transaction = tx;
        mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (15, 'SaleVoidDetails', @Now);";
        mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        mig.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Adds return documents and their line portions. Does not change invoices,
    /// sale lines, payments, stock, or any existing row.
    /// </summary>
    private static void ApplyMigration16(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    CREATE TABLE SaleReturns (
                        Id TEXT PRIMARY KEY,
                        SaleId TEXT NOT NULL,
                        ReturnNumber TEXT NOT NULL,
                        ClientRequestId TEXT NULL,
                        ReturnDateUtc TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        RecordedByUserId TEXT NOT NULL,
                        ReturnReason TEXT NOT NULL,
                        MerchandiseValueMinor INTEGER NOT NULL CHECK (MerchandiseValueMinor >= 0),
                        DebtCancelledMinor INTEGER NOT NULL CHECK (DebtCancelledMinor >= 0),
                        RefundMinor INTEGER NOT NULL CHECK (RefundMinor >= 0),
                        RefundMethod TEXT NULL,
                        CHECK (MerchandiseValueMinor = DebtCancelledMinor + RefundMinor),
                        CHECK (RefundMethod IS NULL OR RefundMethod IN (
                            '{PaymentMethods.Cash}', '{PaymentMethods.Card}',
                            '{PaymentMethods.BankTransfer}', '{PaymentMethods.Other}')),
                        CHECK (RefundMinor = 0 OR RefundMethod IS NOT NULL),
                        FOREIGN KEY (SaleId) REFERENCES Sales(Id),
                        FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                    );

                    CREATE UNIQUE INDEX UX_SaleReturns_ReturnNumber
                        ON SaleReturns(ReturnNumber);
                    CREATE UNIQUE INDEX UX_SaleReturns_ClientRequestId
                        ON SaleReturns(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    CREATE INDEX IX_SaleReturns_SaleId_ReturnDateUtc
                        ON SaleReturns(SaleId, ReturnDateUtc);

                    CREATE TABLE SaleReturnItems (
                        Id TEXT PRIMARY KEY,
                        SaleReturnId TEXT NOT NULL,
                        SaleItemId TEXT NOT NULL,
                        Quantity INTEGER NOT NULL CHECK (Quantity >= 0),
                        ValueMinor INTEGER NOT NULL CHECK (ValueMinor >= 0),
                        Disposition TEXT NOT NULL,
                        WriteOffReason TEXT NULL,
                        MedicineId TEXT NOT NULL,
                        MedicineArabicName TEXT NOT NULL,
                        BatchId TEXT NULL,
                        BatchNumber TEXT NULL,
                        ExpiryDate TEXT NULL,
                        UnitCostMinor INTEGER NOT NULL CHECK (UnitCostMinor >= 0),
                        CHECK (
                            (Disposition = '{SaleReturnDispositions.Resellable}' AND WriteOffReason IS NULL)
                            OR (Disposition = '{SaleReturnDispositions.WriteOff}' AND WriteOffReason IN (
                                '{SaleReturnWriteOffReasons.Expired}',
                                '{SaleReturnWriteOffReasons.Damaged}',
                                '{SaleReturnWriteOffReasons.Unfit}'))
                        ),
                        FOREIGN KEY (SaleReturnId) REFERENCES SaleReturns(Id),
                        FOREIGN KEY (SaleItemId) REFERENCES SaleItems(Id),
                        FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                        FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
                    );

                    CREATE INDEX IX_SaleReturnItems_SaleReturnId
                        ON SaleReturnItems(SaleReturnId);
                    CREATE INDEX IX_SaleReturnItems_SaleItemId
                        ON SaleReturnItems(SaleItemId);
                    """;
                cmd.ExecuteNonQuery();
            }

            foreach (var table in new[] { "SaleReturns", "SaleReturnItems" })
            {
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = $"PRAGMA foreign_key_check({table});";
                using var problems = check.ExecuteReader();
                if (problems.Read())
                    throw new InvalidOperationException("فشل التحقق من علاقات المرتجعات. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (16, 'SaleReturns', @Now);";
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

    private static void ApplyMigration17(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    CREATE TABLE PurchaseReturns (
                        Id TEXT PRIMARY KEY,
                        PurchaseId TEXT NOT NULL,
                        ReturnNumber TEXT NOT NULL,
                        ClientRequestId TEXT NULL,
                        ReturnDateUtc TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        RecordedByUserId TEXT NOT NULL,
                        ReturnReason TEXT NOT NULL,
                        MerchandiseValueMinor INTEGER NOT NULL CHECK (MerchandiseValueMinor >= 0),
                        DebtCancelledMinor INTEGER NOT NULL CHECK (DebtCancelledMinor >= 0),
                        RefundMinor INTEGER NOT NULL CHECK (RefundMinor >= 0),
                        RefundMethod TEXT NULL,
                        CHECK (MerchandiseValueMinor = DebtCancelledMinor + RefundMinor),
                        CHECK (RefundMethod IS NULL OR RefundMethod IN (
                            '{PaymentMethods.Cash}', '{PaymentMethods.Card}',
                            '{PaymentMethods.BankTransfer}', '{PaymentMethods.Other}')),
                        CHECK (RefundMinor = 0 OR RefundMethod IS NOT NULL),
                        FOREIGN KEY (PurchaseId) REFERENCES Purchases(Id),
                        FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                    );

                    CREATE UNIQUE INDEX UX_PurchaseReturns_ReturnNumber
                        ON PurchaseReturns(ReturnNumber);
                    CREATE UNIQUE INDEX UX_PurchaseReturns_ClientRequestId
                        ON PurchaseReturns(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    CREATE INDEX IX_PurchaseReturns_PurchaseId_ReturnDateUtc
                        ON PurchaseReturns(PurchaseId, ReturnDateUtc);

                    CREATE TABLE PurchaseReturnItems (
                        Id TEXT PRIMARY KEY,
                        PurchaseReturnId TEXT NOT NULL,
                        PurchaseItemId TEXT NOT NULL,
                        Quantity INTEGER NOT NULL CHECK (Quantity > 0),
                        ValueMinor INTEGER NOT NULL CHECK (ValueMinor >= 0),
                        MedicineId TEXT NOT NULL,
                        MedicineArabicName TEXT NOT NULL,
                        BatchId TEXT NULL,
                        BatchNumber TEXT NULL,
                        ExpiryDate TEXT NULL,
                        UnitCostMinor INTEGER NOT NULL CHECK (UnitCostMinor >= 0),
                        FOREIGN KEY (PurchaseReturnId) REFERENCES PurchaseReturns(Id),
                        FOREIGN KEY (PurchaseItemId) REFERENCES PurchaseItems(Id),
                        FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                        FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
                    );

                    CREATE INDEX IX_PurchaseReturnItems_PurchaseReturnId
                        ON PurchaseReturnItems(PurchaseReturnId);
                    CREATE INDEX IX_PurchaseReturnItems_PurchaseItemId
                        ON PurchaseReturnItems(PurchaseItemId);
                    """;
                cmd.ExecuteNonQuery();
            }

            foreach (var table in new[] { "PurchaseReturns", "PurchaseReturnItems" })
            {
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = $"PRAGMA foreign_key_check({table});";
                using var problems = check.ExecuteReader();
                if (problems.Read())
                    throw new InvalidOperationException("فشل التحقق من علاقات مرتجعات المشتريات. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (17, 'PurchaseReturns', @Now);";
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

    private static bool TableExists(SqliteConnection conn, SqliteTransaction tx, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @Name LIMIT 1;";
        cmd.Parameters.AddWithValue("@Name", table);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool ColumnExists(SqliteConnection conn, SqliteTransaction tx, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void SeedDefaultsIfNeeded(SqliteConnection conn)
    {
        var now = UtcClock.NowIso();

        // 1. Ensure singleton SyncState exists
        using (var checkSync = conn.CreateCommand())
        {
            checkSync.CommandText = "SELECT COUNT(*) FROM SyncState WHERE Id = 1;";
            var exists = Convert.ToInt32(checkSync.ExecuteScalar()) > 0;
            if (!exists)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = """
                    INSERT INTO SyncState (Id, PharmacyId, DeviceId, DeviceCode, CloudBaseUrl, LastPushedSeqNo)
                    VALUES (1, @PharmacyId, @DeviceId, 'D01', '', 0);
                    """;
                ins.Parameters.AddWithValue("@PharmacyId", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@DeviceId", Guid.NewGuid().ToString("D"));
                ins.ExecuteNonQuery();
            }
        }

        // 2. Ensure default Admin user exists
        using (var checkUser = conn.CreateCommand())
        {
            checkUser.CommandText = "SELECT COUNT(*) FROM Users;";
            var userCount = Convert.ToInt32(checkUser.ExecuteScalar());
            if (userCount == 0)
            {
                using var tx = conn.BeginTransaction();
                var adminCode = EntityCodeAllocator.NextEmployee(conn, tx);
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Users (Id, Code, Username, PasswordHash, FullName, Role, JobDescription, AllowedTabs, IsActive, RowVersion, UpdatedAtUtc)
                    VALUES (@Id, @Code, 'admin', @Hash, @FullName, @Role, @Job, @Tabs, 1, 1, @Now);
                    """;
                ins.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@Code", adminCode);
                ins.Parameters.AddWithValue("@Hash", PasswordHasher.HashPassword("1234"));
                ins.Parameters.AddWithValue("@FullName", "مدير الصيدلية");
                ins.Parameters.AddWithValue("@Role", UserRoles.Admin);
                ins.Parameters.AddWithValue("@Job", "مدير النظام");
                ins.Parameters.AddWithValue("@Tabs", AppNavKeys.DefaultsCsvForRole(UserRoles.Admin));
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();
                tx.Commit();
            }
        }

        // 3. Seed default AppSettings if missing
        var defaults = new Dictionary<string, string>
        {
            ["PharmacyName"] = "صيدلية الشفاء",
            ["Phone"] = "",
            ["Address"] = "",
            ["CurrencySymbol"] = Money.DefaultSymbol,
            ["ReceiptFooter"] = "نتمنى لكم دوام الصحة والعافية",
            ["PrinterFormat"] = PrinterFormats.Thermal80mm,
            ["PrinterName"] = "",
            ["FirstRunCompleted"] = "false",
            ["CloudBaseUrl"] = "",
            ["CloudApiToken"] = "",
            ["SyncEnabled"] = "true",
            ["LastAutoBackupDate"] = ""
        };

        foreach (var (key, value) in defaults)
        {
            using var ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT OR IGNORE INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
                VALUES (@Key, @Value, 0, @Now);
                """;
            ins.Parameters.AddWithValue("@Key", key);
            ins.Parameters.AddWithValue("@Value", value);
            ins.Parameters.AddWithValue("@Now", now);
            ins.ExecuteNonQuery();
        }

        // Only a blank symbol is repaired; any currency the user chose stays.
        using var currency = conn.CreateCommand();
        currency.CommandText = """
            UPDATE AppSettings
            SET Value = @Value, UpdatedAtUtc = @Now
            WHERE Key = 'CurrencySymbol' AND TRIM(Value) = '';
            """;
        currency.Parameters.AddWithValue("@Value", Money.DefaultSymbol);
        currency.Parameters.AddWithValue("@Now", now);
        currency.ExecuteNonQuery();
    }

    private static void TryApplyBundledCloudConfig(SqliteConnection conn, string configPath)
    {
        try
        {
            var json = File.ReadAllText(configPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var cloudUrl = root.TryGetProperty("cloudBaseUrl", out var urlProp) ? urlProp.GetString() : null;
            var apiToken = root.TryGetProperty("cloudApiToken", out var tokProp) ? tokProp.GetString() : null;
            var pharmacyId = root.TryGetProperty("pharmacyId", out var pharmProp) ? pharmProp.GetString() : null;
            var deviceCode = root.TryGetProperty("deviceCode", out var devProp) ? devProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(cloudUrl))
                return;

            var now = UtcClock.NowIso();

            // Only apply if CloudBaseUrl isn't already configured by user
            using var check = conn.CreateCommand();
            check.CommandText = "SELECT Value FROM AppSettings WHERE Key = 'CloudBaseUrl';";
            var existingUrl = check.ExecuteScalar()?.ToString();
            if (!string.IsNullOrWhiteSpace(existingUrl))
                return;

            UpsertSetting(conn, "CloudBaseUrl", cloudUrl.Trim(), false, now);
            if (!string.IsNullOrWhiteSpace(apiToken))
            {
                UpsertSetting(conn, "CloudApiToken", SecretProtector.Protect(apiToken.Trim()), true, now);
            }

            using var updateSync = conn.CreateCommand();
            updateSync.CommandText = """
                UPDATE SyncState
                SET CloudBaseUrl = @Url,
                    PharmacyId = COALESCE(NULLIF(@PharmacyId, ''), PharmacyId),
                    DeviceCode = COALESCE(NULLIF(@DeviceCode, ''), DeviceCode)
                WHERE Id = 1;
                """;
            updateSync.Parameters.AddWithValue("@Url", cloudUrl.Trim());
            updateSync.Parameters.AddWithValue("@PharmacyId", pharmacyId ?? string.Empty);
            updateSync.Parameters.AddWithValue("@DeviceCode", deviceCode ?? string.Empty);
            updateSync.ExecuteNonQuery();
        }
        catch
        {
            // Never block startup on malformed optional cloud.config.json
        }
    }

    private static void UpsertSetting(SqliteConnection conn, string key, string value, bool isEncrypted, string now)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES (@Key, @Value, @Enc, @Now)
            ON CONFLICT(Key) DO UPDATE SET Value = @Value, IsEncrypted = @Enc, UpdatedAtUtc = @Now;
            """;
        cmd.Parameters.AddWithValue("@Key", key);
        cmd.Parameters.AddWithValue("@Value", value);
        cmd.Parameters.AddWithValue("@Enc", isEncrypted ? 1 : 0);
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.ExecuteNonQuery();
    }
}
