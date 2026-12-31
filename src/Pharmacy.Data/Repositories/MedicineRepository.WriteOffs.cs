using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Security;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class MedicineRepository
{
    /// <summary>
    /// Takes expired or damaged units off one batch. The loss is posted at the batch's own cost, which stays unchanged.
    /// </summary>
    /// <param name="movementType">The reason, one of <see cref="StockWriteOffRules.MovementTypes"/>.</param>
    public StockMovement WriteOffBatch(string batchId, int quantity, string movementType, string? notes = null, string? actingUserId = null)
    {
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.StockAdjust);
            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);

            MedicineBatch batch;
            using (var find = conn.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = """
                    SELECT MedicineId, BatchNumber, ExpiryDate, QuantityRemaining, UnitCostMinor, RowVersion, CreatedAtUtc
                    FROM MedicineBatches
                    WHERE Id = @Id;
                    """;
                find.Parameters.AddWithValue("@Id", batchId);
                using var r = find.ExecuteReader();
                if (!r.Read())
                    throw new InvalidOperationException("التشغيلة غير موجودة.");
                StockWriteOffRules.Validate(movementType, quantity, r.GetInt32(3), r.GetString(2), DateTime.Today);
                batch = new MedicineBatch
                {
                    Id = batchId,
                    MedicineId = r.GetString(0),
                    BatchNumber = r.GetString(1),
                    ExpiryDate = r.GetString(2),
                    QuantityRemaining = r.GetInt32(3) - quantity,
                    UnitCostMinor = r.GetInt64(4),
                    RowVersion = r.GetInt64(5) + 1,
                    CreatedAtUtc = r.GetString(6),
                    UpdatedAtUtc = now
                };
            }

            using (var update = conn.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = """
                    UPDATE MedicineBatches
                    SET QuantityRemaining = @Qty, RowVersion = @Ver, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
                update.Parameters.AddWithValue("@Id", batch.Id);
                update.Parameters.AddWithValue("@Qty", batch.QuantityRemaining);
                update.Parameters.AddWithValue("@Ver", batch.RowVersion);
                update.Parameters.AddWithValue("@Now", now);
                update.ExecuteNonQuery();
            }

            var movement = new StockMovement
            {
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                MedicineId = batch.MedicineId,
                BatchId = batch.Id,
                MovementType = movementType,
                QuantityDelta = -quantity,
                UnitCostMinor = batch.UnitCostMinor,
                ReferenceType = "Manual",
                ReferenceId = batch.Id,
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                OccurredAtUtc = now
            };
            RecordManualMovement(conn, tx, batch, movement, actor.Id);
            return movement;
        });
    }

    /// <summary>Every stock write-off, newest first. Units written off in a customer return are in the returns log instead.</summary>
    public List<StockWriteOffRow> ListWriteOffs()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT s.Id, s.AdjustmentNumber, s.OccurredAtUtc, s.MovementType, COALESCE(m.Code, ''), m.ArabicName,
                   COALESCE(b.BatchNumber, ''), COALESCE(b.ExpiryDate, ''), -s.QuantityDelta, s.UnitCostMinor,
                   COALESCE(u.FullName, ''), s.Notes
            FROM StockMovements s
            INNER JOIN Medicines m ON m.Id = s.MedicineId
            LEFT JOIN MedicineBatches b ON b.Id = s.BatchId
            LEFT JOIN JournalEntries e
                ON e.SourceType = '{JournalSourceTypes.StockMovement}' AND e.SourceId = s.Id AND e.ReversesEntryId IS NULL
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE s.MovementType IN ({string.Join(", ", StockWriteOffRules.MovementTypes.Select(t => $"'{t}'"))})
              AND s.QuantityDelta < 0
            ORDER BY s.OccurredAtUtc DESC, s.MovementSeq DESC;
            """;
        var rows = new List<StockWriteOffRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new StockWriteOffRow
            {
                MovementId = r.GetString(0),
                Number = r.IsDBNull(1) ? null : r.GetString(1),
                OccurredAtUtc = r.GetString(2),
                MovementType = r.GetString(3),
                MedicineCode = r.GetString(4),
                MedicineArabicName = r.GetString(5),
                BatchNumber = r.GetString(6),
                ExpiryDate = r.GetString(7),
                Quantity = r.GetInt32(8),
                UnitCostMinor = r.GetInt64(9),
                RecordedByFullName = r.GetString(10),
                Notes = r.IsDBNull(11) ? null : r.GetString(11)
            });
        }
        return rows;
    }
}
