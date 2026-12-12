using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Database;

public sealed class DatabaseInitializer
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
                using var ins = conn.CreateCommand();
                ins.CommandText = """
                    INSERT INTO Users (Id, Username, PasswordHash, FullName, Role, IsActive, RowVersion, UpdatedAtUtc)
                    VALUES (@Id, 'admin', @Hash, @FullName, @Role, 1, 1, @Now);
                    """;
                ins.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("@Hash", PasswordHasher.HashPassword("1234"));
                ins.Parameters.AddWithValue("@FullName", "مدير الصيدلية");
                ins.Parameters.AddWithValue("@Role", UserRoles.Admin);
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();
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

        using var currency = conn.CreateCommand();
        currency.CommandText = """
            UPDATE AppSettings
            SET Value = @Value, UpdatedAtUtc = @Now
            WHERE Key = 'CurrencySymbol' AND Value IN ('ج.م', '');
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
