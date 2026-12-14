using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Medicines;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class MedicineRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public MedicineRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public List<Medicine> Search(string? query = null, bool activeOnly = true)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var activeFilter = activeOnly ? "AND m.IsActive = 1" : "";
        var searchFilter = string.IsNullOrWhiteSpace(query)
            ? ""
            : "AND (m.ArabicName LIKE @Q OR m.ScientificName LIKE @Q OR m.Barcode LIKE @Q OR m.Category LIKE @Q OR m.Strength LIKE @Q)";

        cmd.CommandText = $"""
            SELECT
                m.Id, m.Barcode, m.ArabicName, m.ScientificName, m.Category, m.Strength, m.Unit,
                m.DefaultPurchasePriceMinor, m.SalePriceMinor, m.ReorderLevel,
                m.IsActive, m.RowVersion, m.CreatedAtUtc, m.UpdatedAtUtc, m.DeletedAtUtc,
                COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0 AND b.ExpiryDate >= @Today), 0) AS TotalQty,
                (SELECT MIN(b.ExpiryDate) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0) AS NearestExpiry
            FROM Medicines m
            WHERE m.DeletedAtUtc IS NULL {activeFilter} {searchFilter}
            ORDER BY m.ArabicName ASC;
            """;

        cmd.Parameters.AddWithValue("@Today", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(query))
            cmd.Parameters.AddWithValue("@Q", $"%{query.Trim()}%");

        var list = new List<Medicine>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(MapMedicine(r));
        return list;
    }

    public Medicine? FindByBarcode(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return null;

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                m.Id, m.Barcode, m.ArabicName, m.ScientificName, m.Category, m.Strength, m.Unit,
                m.DefaultPurchasePriceMinor, m.SalePriceMinor, m.ReorderLevel,
                m.IsActive, m.RowVersion, m.CreatedAtUtc, m.UpdatedAtUtc, m.DeletedAtUtc,
                COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0 AND b.ExpiryDate >= @Today), 0) AS TotalQty,
                (SELECT MIN(b.ExpiryDate) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0) AS NearestExpiry
            FROM Medicines m
            WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1 AND m.Barcode = @Barcode
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Today", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@Barcode", barcode.Trim());
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapMedicine(r) : null;
    }

    public Medicine? GetById(string id)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                m.Id, m.Barcode, m.ArabicName, m.ScientificName, m.Category, m.Strength, m.Unit,
                m.DefaultPurchasePriceMinor, m.SalePriceMinor, m.ReorderLevel,
                m.IsActive, m.RowVersion, m.CreatedAtUtc, m.UpdatedAtUtc, m.DeletedAtUtc,
                COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0), 0) AS TotalQty,
                (SELECT MIN(b.ExpiryDate) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0) AS NearestExpiry
            FROM Medicines m
            WHERE m.Id = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapMedicine(r) : null;
    }

    public List<MedicineBatch> GetBatchesForMedicine(string medicineId, bool includeEmpty = false)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT b.Id, b.MedicineId, b.BatchNumber, b.ExpiryDate, b.QuantityRemaining,
                   b.UnitCostMinor, b.RowVersion, b.CreatedAtUtc, b.UpdatedAtUtc,
                   m.ArabicName, m.Barcode
            FROM MedicineBatches b
            INNER JOIN Medicines m ON m.Id = b.MedicineId
            WHERE b.MedicineId = @MedicineId {(includeEmpty ? "" : "AND b.QuantityRemaining > 0")}
            ORDER BY b.ExpiryDate ASC, b.CreatedAtUtc ASC;
            """;
        cmd.Parameters.AddWithValue("@MedicineId", medicineId);
        var list = new List<MedicineBatch>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(MapBatch(r));
        return list;
    }

    public Medicine Save(Medicine medicine)
    {
        MedicineRegistrationRules.ValidateForRegistration(
            medicine.ArabicName,
            medicine.SalePriceMinor,
            medicine.DefaultPurchasePriceMinor,
            medicine.ReorderLevel,
            medicine.Barcode);

        try
        {
            return _uow.Execute((conn, tx) =>
            {
                var now = UtcClock.NowIso();
                if (string.IsNullOrWhiteSpace(medicine.Id))
                    medicine.Id = Guid.NewGuid().ToString("D");

                var barcode = string.IsNullOrWhiteSpace(medicine.Barcode) ? null : medicine.Barcode.Trim();
                medicine.Barcode = barcode;

                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = "SELECT RowVersion FROM Medicines WHERE Id = @Id;";
                check.Parameters.AddWithValue("@Id", medicine.Id);
                var existingVer = check.ExecuteScalar();

                if (existingVer is null)
                {
                    medicine.RowVersion = 1;
                    medicine.CreatedAtUtc = now;
                    medicine.UpdatedAtUtc = now;

                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = """
                        INSERT INTO Medicines (
                            Id, Barcode, ArabicName, ScientificName, Category, Strength, Unit,
                            DefaultPurchasePriceMinor, SalePriceMinor, ReorderLevel,
                            IsActive, RowVersion, CreatedAtUtc, UpdatedAtUtc
                        ) VALUES (
                            @Id, @Barcode, @ArabicName, @ScientificName, @Category, @Strength, @Unit,
                            @PurchasePrice, @SalePrice, @ReorderLevel,
                            @IsActive, 1, @Now, @Now
                        );
                        """;
                    BindMedicineParams(ins, medicine, barcode, now);
                    ins.ExecuteNonQuery();
                }
                else
                {
                    medicine.RowVersion = Convert.ToInt64(existingVer) + 1;
                    medicine.UpdatedAtUtc = now;

                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE Medicines
                        SET Barcode = @Barcode,
                            ArabicName = @ArabicName,
                            ScientificName = @ScientificName,
                            Category = @Category,
                            Strength = @Strength,
                            Unit = @Unit,
                            DefaultPurchasePriceMinor = @PurchasePrice,
                            SalePriceMinor = @SalePrice,
                            ReorderLevel = @ReorderLevel,
                            IsActive = @IsActive,
                            RowVersion = @RowVersion,
                            UpdatedAtUtc = @Now
                        WHERE Id = @Id;
                        """;
                    BindMedicineParams(upd, medicine, barcode, now);
                    upd.Parameters.AddWithValue("@RowVersion", medicine.RowVersion);
                    upd.ExecuteNonQuery();
                }

                MedicineUnitRepository.EnsureBaseUnitInTx(conn, tx, medicine.Id);
                medicine.PackagingUnits = LoadPackagingUnitsInTx(conn, tx, medicine.Id);
                // schemaVersion 2: payload may include PackagingUnits; base qty remains source of truth elsewhere.
                SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Medicine, medicine.Id, SyncOperations.Upsert, medicine, schemaVersion: 2);
                return medicine;
            });
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 || ex.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
        {
            var code = MedicineRegistrationRules.NormalizeBarcode(medicine.Barcode);
            throw new ArgumentException(
                string.IsNullOrEmpty(code)
                    ? "تعذر حفظ الدواء بسبب تعارض في البيانات."
                    : MedicineRegistrationRules.DuplicateBarcodeMessage(code),
                ex);
        }
    }

    private static List<MedicineUnit> LoadPackagingUnitsInTx(SqliteConnection conn, SqliteTransaction tx, string medicineId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive
            FROM MedicineUnits
            WHERE MedicineId = @MedicineId AND IsActive = 1
            ORDER BY SortOrder ASC, FactorToBase ASC;
            """;
        cmd.Parameters.AddWithValue("@MedicineId", medicineId);
        var list = new List<MedicineUnit>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new MedicineUnit
            {
                Id = r.GetString(0),
                MedicineId = r.GetString(1),
                UnitNameAr = r.GetString(2),
                FactorToBase = r.GetInt32(3),
                SortOrder = r.GetInt32(4),
                IsActive = r.GetInt32(5) != 0
            });
        }

        return list;
    }

    public void SoftDelete(string medicineId)
    {
        _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE Medicines
                SET DeletedAtUtc = @Now, IsActive = 0, UpdatedAtUtc = @Now, RowVersion = RowVersion + 1
                WHERE Id = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", medicineId);
            cmd.Parameters.AddWithValue("@Now", now);
            cmd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Medicine, medicineId, SyncOperations.Delete, new
            {
                Id = medicineId,
                DeletedAtUtc = now,
                UpdatedAtUtc = now
            });
        });
    }

    /// <summary>
    /// Adds opening stock or manually adjusts a batch with an immutable StockMovement entry.
    /// </summary>
    public MedicineBatch AddOrAdjustBatch(
        string medicineId,
        string batchNumber,
        string expiryDateYyyyMmDd,
        int quantityDelta,
        long unitCostMinor,
        string movementType,
        string? notes = null)
    {
        if (quantityDelta == 0)
            throw new ArgumentException("كمية التعديل يجب ألا تساوي صفراً.");

        return _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var cleanBatch = string.IsNullOrWhiteSpace(batchNumber) ? $"B-{DateTime.UtcNow:yyyyMMdd}" : batchNumber.Trim();

            using var findCmd = conn.CreateCommand();
            findCmd.Transaction = tx;
            findCmd.CommandText = """
                SELECT Id, QuantityRemaining, RowVersion, CreatedAtUtc
                FROM MedicineBatches
                WHERE MedicineId = @MedicineId AND BatchNumber = @BatchNumber AND ExpiryDate = @ExpiryDate
                LIMIT 1;
                """;
            findCmd.Parameters.AddWithValue("@MedicineId", medicineId);
            findCmd.Parameters.AddWithValue("@BatchNumber", cleanBatch);
            findCmd.Parameters.AddWithValue("@ExpiryDate", expiryDateYyyyMmDd);

            MedicineBatch batch;
            using (var r = findCmd.ExecuteReader())
            {
                if (r.Read())
                {
                    var existingId = r.GetString(0);
                    var existingQty = r.GetInt32(1);
                    var newQty = existingQty + quantityDelta;
                    if (newQty < 0)
                        throw new InvalidOperationException("الكمية الناتجة في التشغيلة لا يمكن أن تكون سالبة.");

                    batch = new MedicineBatch
                    {
                        Id = existingId,
                        MedicineId = medicineId,
                        BatchNumber = cleanBatch,
                        ExpiryDate = expiryDateYyyyMmDd,
                        QuantityRemaining = newQty,
                        UnitCostMinor = unitCostMinor,
                        RowVersion = r.GetInt64(2) + 1,
                        CreatedAtUtc = r.GetString(3),
                        UpdatedAtUtc = now
                    };
                }
                else
                {
                    if (quantityDelta < 0)
                        throw new InvalidOperationException("لا توجد تشغيلة مطابقة لخصم الكمية منها.");

                    batch = new MedicineBatch
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        MedicineId = medicineId,
                        BatchNumber = cleanBatch,
                        ExpiryDate = expiryDateYyyyMmDd,
                        QuantityRemaining = quantityDelta,
                        UnitCostMinor = unitCostMinor,
                        RowVersion = 1,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now
                    };
                }
            }

            if (batch.RowVersion == 1)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO MedicineBatches (Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining, UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @MedicineId, @BatchNumber, @ExpiryDate, @Qty, @Cost, 1, @Now, @Now);
                    """;
                ins.Parameters.AddWithValue("@Id", batch.Id);
                ins.Parameters.AddWithValue("@MedicineId", batch.MedicineId);
                ins.Parameters.AddWithValue("@BatchNumber", batch.BatchNumber);
                ins.Parameters.AddWithValue("@ExpiryDate", batch.ExpiryDate);
                ins.Parameters.AddWithValue("@Qty", batch.QuantityRemaining);
                ins.Parameters.AddWithValue("@Cost", batch.UnitCostMinor);
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();
            }
            else
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE MedicineBatches
                    SET QuantityRemaining = @Qty, UnitCostMinor = @Cost, RowVersion = @Ver, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
                upd.Parameters.AddWithValue("@Id", batch.Id);
                upd.Parameters.AddWithValue("@Qty", batch.QuantityRemaining);
                upd.Parameters.AddWithValue("@Cost", batch.UnitCostMinor);
                upd.Parameters.AddWithValue("@Ver", batch.RowVersion);
                upd.Parameters.AddWithValue("@Now", now);
                upd.ExecuteNonQuery();
            }

            var movement = new StockMovement
            {
                Id = Guid.NewGuid().ToString("D"),
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                MedicineId = medicineId,
                BatchId = batch.Id,
                MovementType = movementType,
                QuantityDelta = quantityDelta,
                UnitCostMinor = unitCostMinor,
                ReferenceType = "Manual",
                ReferenceId = batch.Id,
                Notes = notes,
                OccurredAtUtc = now
            };

            using var movCmd = conn.CreateCommand();
            movCmd.Transaction = tx;
            movCmd.CommandText = """
                INSERT INTO StockMovements (
                    Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                    QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, Notes, OccurredAtUtc
                ) VALUES (
                    @Id, @PharmacyId, @DeviceId, @MedicineId, @BatchId, @MovementType,
                    @Delta, @Cost, @RefType, @RefId, @Notes, @Now
                );
                """;
            movCmd.Parameters.AddWithValue("@Id", movement.Id);
            movCmd.Parameters.AddWithValue("@PharmacyId", movement.PharmacyId);
            movCmd.Parameters.AddWithValue("@DeviceId", movement.DeviceId);
            movCmd.Parameters.AddWithValue("@MedicineId", movement.MedicineId);
            movCmd.Parameters.AddWithValue("@BatchId", movement.BatchId);
            movCmd.Parameters.AddWithValue("@MovementType", movement.MovementType);
            movCmd.Parameters.AddWithValue("@Delta", movement.QuantityDelta);
            movCmd.Parameters.AddWithValue("@Cost", movement.UnitCostMinor);
            movCmd.Parameters.AddWithValue("@RefType", movement.ReferenceType);
            movCmd.Parameters.AddWithValue("@RefId", movement.ReferenceId);
            movCmd.Parameters.AddWithValue("@Notes", (object?)movement.Notes ?? DBNull.Value);
            movCmd.Parameters.AddWithValue("@Now", movement.OccurredAtUtc);
            movCmd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.StockMovement, movement.Id, SyncOperations.Append, new
            {
                Batch = batch,
                Movement = movement
            });

            return batch;
        });
    }

    private static void BindMedicineParams(SqliteCommand cmd, Medicine m, string? barcode, string now)
    {
        cmd.Parameters.AddWithValue("@Id", m.Id);
        cmd.Parameters.AddWithValue("@Barcode", (object?)barcode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ArabicName", m.ArabicName.Trim());
        cmd.Parameters.AddWithValue("@ScientificName", (object?)m.ScientificName?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Category", (object?)m.Category?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Strength", (object?)m.Strength?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Unit", string.IsNullOrWhiteSpace(m.Unit) ? "أقراص" : m.Unit.Trim());
        cmd.Parameters.AddWithValue("@PurchasePrice", m.DefaultPurchasePriceMinor);
        cmd.Parameters.AddWithValue("@SalePrice", m.SalePriceMinor);
        cmd.Parameters.AddWithValue("@ReorderLevel", m.ReorderLevel);
        cmd.Parameters.AddWithValue("@IsActive", m.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("@Now", now);
    }

    private static Medicine MapMedicine(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Barcode = r.IsDBNull(1) ? null : r.GetString(1),
        ArabicName = r.GetString(2),
        ScientificName = r.IsDBNull(3) ? null : r.GetString(3),
        Category = r.IsDBNull(4) ? null : r.GetString(4),
        Strength = r.IsDBNull(5) ? null : r.GetString(5),
        Unit = r.GetString(6),
        DefaultPurchasePriceMinor = r.GetInt64(7),
        SalePriceMinor = r.GetInt64(8),
        ReorderLevel = r.GetInt32(9),
        IsActive = r.GetInt32(10) == 1,
        RowVersion = r.GetInt64(11),
        CreatedAtUtc = r.GetString(12),
        UpdatedAtUtc = r.GetString(13),
        DeletedAtUtc = r.IsDBNull(14) ? null : r.GetString(14),
        TotalQuantity = r.GetInt32(15),
        NearestExpiryDate = r.IsDBNull(16) ? null : r.GetString(16)
    };

    private static MedicineBatch MapBatch(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        MedicineId = r.GetString(1),
        BatchNumber = r.GetString(2),
        ExpiryDate = r.GetString(3),
        QuantityRemaining = r.GetInt32(4),
        UnitCostMinor = r.GetInt64(5),
        RowVersion = r.GetInt64(6),
        CreatedAtUtc = r.GetString(7),
        UpdatedAtUtc = r.GetString(8),
        MedicineArabicName = r.IsDBNull(9) ? null : r.GetString(9),
        MedicineBarcode = r.IsDBNull(10) ? null : r.GetString(10)
    };
}
