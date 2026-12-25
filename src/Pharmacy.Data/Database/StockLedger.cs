using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

/// <summary>
/// Allocates MovementSeq and inserts the stock row in the caller's transaction,
/// so the quantity change and the ledger row commit or roll back together.
/// </summary>
public static class StockLedger
{
    public const string SequenceName = "StockMovement";

    public static void Insert(SqliteConnection conn, SqliteTransaction tx, StockMovement movement)
    {
        if (movement.QuantityDelta == 0)
            return;

        movement.MovementSeq = SqliteUnitOfWork.NextSequence(conn, tx, SequenceName);
        if (string.Equals(movement.ReferenceType, "Manual", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(movement.AdjustmentNumber))
                movement.AdjustmentNumber = EntityCodeAllocator.NextManualStockAdjustment(conn, tx);
        }
        else
        {
            movement.AdjustmentNumber = null;
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO StockMovements (
                Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, Notes, OccurredAtUtc, MovementSeq, AdjustmentNumber
            ) VALUES (
                @Id, @PharmacyId, @DeviceId, @MedicineId, @BatchId, @MovementType,
                @Delta, @Cost, @RefType, @RefId, @Notes, @OccurredAtUtc, @Seq, @AdjNumber
            );
            """;
        cmd.Parameters.AddWithValue("@Id", movement.Id);
        cmd.Parameters.AddWithValue("@PharmacyId", movement.PharmacyId);
        cmd.Parameters.AddWithValue("@DeviceId", movement.DeviceId);
        cmd.Parameters.AddWithValue("@MedicineId", movement.MedicineId);
        cmd.Parameters.AddWithValue("@BatchId", (object?)movement.BatchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@MovementType", movement.MovementType);
        cmd.Parameters.AddWithValue("@Delta", movement.QuantityDelta);
        cmd.Parameters.AddWithValue("@Cost", movement.UnitCostMinor);
        cmd.Parameters.AddWithValue("@RefType", movement.ReferenceType);
        cmd.Parameters.AddWithValue("@RefId", (object?)movement.ReferenceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Notes", (object?)movement.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@OccurredAtUtc", movement.OccurredAtUtc);
        cmd.Parameters.AddWithValue("@Seq", movement.MovementSeq);
        cmd.Parameters.AddWithValue("@AdjNumber", (object?)movement.AdjustmentNumber ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public static long MaxSeqForBatch(SqliteConnection conn, SqliteTransaction tx, string batchId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COALESCE(MAX(MovementSeq), 0) FROM StockMovements WHERE BatchId = @BatchId;";
        cmd.Parameters.AddWithValue("@BatchId", batchId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public static int SumDeltaAfter(SqliteConnection conn, SqliteTransaction tx, string batchId, long afterSeq)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(SUM(QuantityDelta), 0)
            FROM StockMovements
            WHERE BatchId = @BatchId AND MovementSeq > @Seq;
            """;
        cmd.Parameters.AddWithValue("@BatchId", batchId);
        cmd.Parameters.AddWithValue("@Seq", afterSeq);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public static int ReadQuantity(SqliteConnection conn, SqliteTransaction tx, string batchId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT QuantityRemaining FROM MedicineBatches WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", batchId);
        var value = cmd.ExecuteScalar();
        if (value is null)
            throw new InvalidOperationException("التشغيلة غير موجودة.");
        return Convert.ToInt32(value);
    }
}
