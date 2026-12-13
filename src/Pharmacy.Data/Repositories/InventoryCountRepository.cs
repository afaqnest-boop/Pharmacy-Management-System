using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class InventoryCountRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public InventoryCountRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public List<InventoryCountSession> ListSessions(int limit = 80)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.Name, s.Notes, s.Status, s.CountDateUtc, s.CreatedByUserId, u.FullName,
                   s.CompletedAtUtc, s.CompletedByUserId, s.CancelledAtUtc, s.CreatedAtUtc, s.UpdatedAtUtc,
                   (SELECT COUNT(*) FROM InventoryCountLines l WHERE l.SessionId = s.Id) AS LineCount,
                   (SELECT COUNT(*) FROM InventoryCountLines l
                    WHERE l.SessionId = s.Id
                      AND IFNULL(l.CountedQty, l.BookQty) <> l.BookQty) AS VarianceCount
            FROM InventoryCountSessions s
            LEFT JOIN Users u ON u.Id = s.CreatedByUserId
            ORDER BY s.CountDateUtc DESC, s.CreatedAtUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", Math.Max(1, limit));
        var list = new List<InventoryCountSession>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(MapSessionHeader(r));
        return list;
    }

    public InventoryCountSession? GetById(string sessionId, bool includeLines = true)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.Name, s.Notes, s.Status, s.CountDateUtc, s.CreatedByUserId, u.FullName,
                   s.CompletedAtUtc, s.CompletedByUserId, s.CancelledAtUtc, s.CreatedAtUtc, s.UpdatedAtUtc,
                   (SELECT COUNT(*) FROM InventoryCountLines l WHERE l.SessionId = s.Id),
                   (SELECT COUNT(*) FROM InventoryCountLines l
                    WHERE l.SessionId = s.Id
                      AND IFNULL(l.CountedQty, l.BookQty) <> l.BookQty)
            FROM InventoryCountSessions s
            LEFT JOIN Users u ON u.Id = s.CreatedByUserId
            WHERE s.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", sessionId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;
        var session = MapSessionHeader(r);
        r.Close();
        if (includeLines)
            session.Lines = LoadLines(conn, sessionId);
        return session;
    }

    public InventoryCountSession Start(InventoryCountStartRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new ArgumentException("اسم جلسة الجرد مطلوب.");
        if (string.IsNullOrWhiteSpace(request.CreatedByUserId))
            throw new ArgumentException("معرف المستخدم مطلوب.");

        return _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            var countDate = request.CountDateUtc.HasValue
                ? UtcClock.ToIso(request.CountDateUtc.Value)
                : now;
            var today = DateTime.Today.ToString("yyyy-MM-dd");

            var session = new InventoryCountSession
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = request.Name.Trim(),
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                Status = InventoryCountStatuses.Open,
                CountDateUtc = countDate,
                CreatedByUserId = request.CreatedByUserId,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO InventoryCountSessions (
                        Id, Name, Notes, Status, CountDateUtc, CreatedByUserId,
                        CompletedAtUtc, CompletedByUserId, CancelledAtUtc, CreatedAtUtc, UpdatedAtUtc
                    ) VALUES (
                        @Id, @Name, @Notes, @Status, @CountDate, @UserId,
                        NULL, NULL, NULL, @Now, @Now
                    );
                    """;
                ins.Parameters.AddWithValue("@Id", session.Id);
                ins.Parameters.AddWithValue("@Name", session.Name);
                ins.Parameters.AddWithValue("@Notes", (object?)session.Notes ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Status", session.Status);
                ins.Parameters.AddWithValue("@CountDate", session.CountDateUtc);
                ins.Parameters.AddWithValue("@UserId", session.CreatedByUserId);
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();
            }

            // Book qty = batch on-hand (including expired physical stock). One line per batch with qty > 0.
            using var batches = conn.CreateCommand();
            batches.Transaction = tx;
            batches.CommandText = """
                SELECT b.Id, b.MedicineId, m.ArabicName, m.Barcode, b.BatchNumber, b.ExpiryDate,
                       b.QuantityRemaining, b.UnitCostMinor
                FROM MedicineBatches b
                INNER JOIN Medicines m ON m.Id = b.MedicineId AND m.DeletedAtUtc IS NULL AND m.IsActive = 1
                WHERE b.QuantityRemaining > 0
                ORDER BY m.ArabicName ASC, b.ExpiryDate ASC, b.BatchNumber ASC;
                """;
            using var br = batches.ExecuteReader();
            var lines = new List<InventoryCountLine>();
            while (br.Read())
            {
                lines.Add(new InventoryCountLine
                {
                    Id = Guid.NewGuid().ToString("D"),
                    SessionId = session.Id,
                    BatchId = br.GetString(0),
                    MedicineId = br.GetString(1),
                    MedicineArabicName = br.GetString(2),
                    MedicineBarcode = br.IsDBNull(3) ? null : br.GetString(3),
                    BatchNumber = br.GetString(4),
                    ExpiryDate = br.GetString(5),
                    BookQty = br.GetInt32(6),
                    CountedQty = br.GetInt32(6),
                    UnitCostMinor = br.GetInt64(7)
                });
            }

            br.Close();
            foreach (var line in lines)
                InsertLine(conn, tx, line);

            session.Lines = lines;
            session.LineCount = lines.Count;
            _ = today;
            return session;
        });
    }

    public void SaveLines(string sessionId, IReadOnlyList<InventoryCountLine> lines)
    {
        _uow.Execute((conn, tx) =>
        {
            EnsureOpen(conn, tx, sessionId);
            var now = UtcClock.NowIso();
            foreach (var line in lines)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE InventoryCountLines
                    SET CountedQty = @Counted, LineNotes = @Notes
                    WHERE Id = @Id AND SessionId = @SessionId;
                    """;
                upd.Parameters.AddWithValue("@Counted", line.CountedQty.HasValue ? line.CountedQty.Value : DBNull.Value);
                upd.Parameters.AddWithValue("@Notes", (object?)line.LineNotes?.Trim() ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Id", line.Id);
                upd.Parameters.AddWithValue("@SessionId", sessionId);
                upd.ExecuteNonQuery();
            }

            TouchSession(conn, tx, sessionId, now);
        });
    }

    public InventoryCountSession Complete(string sessionId, string completedByUserId)
    {
        if (string.IsNullOrWhiteSpace(completedByUserId))
            throw new ArgumentException("معرف المستخدم مطلوب.");

        return _uow.Execute((conn, tx) =>
        {
            EnsureOpen(conn, tx, sessionId);
            var now = UtcClock.NowIso();
            var lines = LoadLines(conn, sessionId, tx);
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);

            foreach (var line in lines)
            {
                var counted = line.EffectiveCountedQty;
                if (counted < 0)
                    throw new InvalidOperationException($"الكمية الفعلية لا يمكن أن تكون سالبة ({line.MedicineArabicName}).");

                var delta = InventoryCountRules.ComputeAppliedDelta(line.BookQty, counted);
                if (delta == 0)
                    continue;

                ApplyBatchDelta(
                    conn, tx,
                    pharmacyId, deviceId,
                    line,
                    delta,
                    sessionId,
                    now);
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE InventoryCountSessions
                    SET Status = @Status, CompletedAtUtc = @Now, CompletedByUserId = @UserId, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
                upd.Parameters.AddWithValue("@Status", InventoryCountStatuses.Completed);
                upd.Parameters.AddWithValue("@Now", now);
                upd.Parameters.AddWithValue("@UserId", completedByUserId);
                upd.Parameters.AddWithValue("@Id", sessionId);
                upd.ExecuteNonQuery();
            }

            return GetByIdInTx(conn, tx, sessionId)!;
        });
    }

    public InventoryCountSession Cancel(string sessionId)
    {
        return _uow.Execute((conn, tx) =>
        {
            EnsureOpen(conn, tx, sessionId);
            var now = UtcClock.NowIso();
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE InventoryCountSessions
                SET Status = @Status, CancelledAtUtc = @Now, UpdatedAtUtc = @Now
                WHERE Id = @Id;
                """;
            upd.Parameters.AddWithValue("@Status", InventoryCountStatuses.Cancelled);
            upd.Parameters.AddWithValue("@Now", now);
            upd.Parameters.AddWithValue("@Id", sessionId);
            upd.ExecuteNonQuery();
            return GetByIdInTx(conn, tx, sessionId)!;
        });
    }

    private static void ApplyBatchDelta(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        InventoryCountLine line,
        int delta,
        string sessionId,
        string now)
    {
        if (string.IsNullOrWhiteSpace(line.BatchId))
            throw new InvalidOperationException("سطر الجرد بدون تشغيلة.");

        int currentQty;
        long rowVer;
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT QuantityRemaining, RowVersion FROM MedicineBatches WHERE Id = @Id LIMIT 1;";
            find.Parameters.AddWithValue("@Id", line.BatchId);
            using var r = find.ExecuteReader();
            if (!r.Read())
                throw new InvalidOperationException($"التشغيلة غير موجودة: {line.BatchNumber}");
            currentQty = r.GetInt32(0);
            rowVer = r.GetInt64(1);
        }

        var newQty = currentQty + delta;
        if (newQty < 0)
            throw new InvalidOperationException("لا يمكن أن تصبح كمية التشغيلة سالبة بعد الجرد.");

        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE MedicineBatches
                SET QuantityRemaining = @Qty, RowVersion = @Ver, UpdatedAtUtc = @Now
                WHERE Id = @Id;
                """;
            upd.Parameters.AddWithValue("@Qty", newQty);
            upd.Parameters.AddWithValue("@Ver", rowVer + 1);
            upd.Parameters.AddWithValue("@Now", now);
            upd.Parameters.AddWithValue("@Id", line.BatchId);
            upd.ExecuteNonQuery();
        }

        using var mov = conn.CreateCommand();
        mov.Transaction = tx;
        mov.CommandText = """
            INSERT INTO StockMovements (
                Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType, QuantityDelta,
                UnitCostMinor, ReferenceType, ReferenceId, Notes, OccurredAtUtc
            ) VALUES (
                @Id, @PharmacyId, @DeviceId, @MedicineId, @BatchId, @Type, @Delta,
                @Cost, @RefType, @RefId, @Notes, @Now
            );
            """;
        mov.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
        mov.Parameters.AddWithValue("@PharmacyId", pharmacyId);
        mov.Parameters.AddWithValue("@DeviceId", deviceId);
        mov.Parameters.AddWithValue("@MedicineId", line.MedicineId);
        mov.Parameters.AddWithValue("@BatchId", line.BatchId);
        mov.Parameters.AddWithValue("@Type", StockMovementTypes.Adjustment);
        mov.Parameters.AddWithValue("@Delta", delta);
        mov.Parameters.AddWithValue("@Cost", line.UnitCostMinor);
        mov.Parameters.AddWithValue("@RefType", "InventoryCount");
        mov.Parameters.AddWithValue("@RefId", sessionId);
        mov.Parameters.AddWithValue("@Notes", $"جرد: {line.BatchNumber} دفتري {line.BookQty} → فعلي {line.EffectiveCountedQty}");
        mov.Parameters.AddWithValue("@Now", now);
        mov.ExecuteNonQuery();
    }

    private static void EnsureOpen(SqliteConnection conn, SqliteTransaction tx, string sessionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Status FROM InventoryCountSessions WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", sessionId);
        var status = cmd.ExecuteScalar()?.ToString();
        if (status is null)
            throw new InvalidOperationException("جلسة الجرد غير موجودة.");
        if (!string.Equals(status, InventoryCountStatuses.Open, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("لا يمكن تعديل جلسة جرد غير مفتوحة.");
    }

    private static void TouchSession(SqliteConnection conn, SqliteTransaction tx, string sessionId, string now)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE InventoryCountSessions SET UpdatedAtUtc = @Now WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.Parameters.AddWithValue("@Id", sessionId);
        cmd.ExecuteNonQuery();
    }

    private static void InsertLine(SqliteConnection conn, SqliteTransaction tx, InventoryCountLine line)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO InventoryCountLines (
                Id, SessionId, MedicineId, BatchId, BatchNumber, ExpiryDate,
                BookQty, CountedQty, LineNotes, UnitCostMinor, MedicineArabicName, MedicineBarcode
            ) VALUES (
                @Id, @SessionId, @MedicineId, @BatchId, @BatchNumber, @Expiry,
                @Book, @Counted, @Notes, @Cost, @Name, @Barcode
            );
            """;
        cmd.Parameters.AddWithValue("@Id", line.Id);
        cmd.Parameters.AddWithValue("@SessionId", line.SessionId);
        cmd.Parameters.AddWithValue("@MedicineId", line.MedicineId);
        cmd.Parameters.AddWithValue("@BatchId", (object?)line.BatchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@BatchNumber", line.BatchNumber);
        cmd.Parameters.AddWithValue("@Expiry", line.ExpiryDate);
        cmd.Parameters.AddWithValue("@Book", line.BookQty);
        cmd.Parameters.AddWithValue("@Counted", line.CountedQty.HasValue ? line.CountedQty.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@Notes", (object?)line.LineNotes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Cost", line.UnitCostMinor);
        cmd.Parameters.AddWithValue("@Name", line.MedicineArabicName);
        cmd.Parameters.AddWithValue("@Barcode", (object?)line.MedicineBarcode ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static List<InventoryCountLine> LoadLines(SqliteConnection conn, string sessionId, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, SessionId, MedicineId, BatchId, BatchNumber, ExpiryDate,
                   BookQty, CountedQty, LineNotes, UnitCostMinor, MedicineArabicName, MedicineBarcode
            FROM InventoryCountLines
            WHERE SessionId = @SessionId
            ORDER BY MedicineArabicName ASC, ExpiryDate ASC, BatchNumber ASC;
            """;
        cmd.Parameters.AddWithValue("@SessionId", sessionId);
        var list = new List<InventoryCountLine>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new InventoryCountLine
            {
                Id = r.GetString(0),
                SessionId = r.GetString(1),
                MedicineId = r.GetString(2),
                BatchId = r.IsDBNull(3) ? null : r.GetString(3),
                BatchNumber = r.GetString(4),
                ExpiryDate = r.GetString(5),
                BookQty = r.GetInt32(6),
                CountedQty = r.IsDBNull(7) ? null : r.GetInt32(7),
                LineNotes = r.IsDBNull(8) ? null : r.GetString(8),
                UnitCostMinor = r.GetInt64(9),
                MedicineArabicName = r.GetString(10),
                MedicineBarcode = r.IsDBNull(11) ? null : r.GetString(11)
            });
        }

        return list;
    }

    private static InventoryCountSession? GetByIdInTx(SqliteConnection conn, SqliteTransaction tx, string sessionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT s.Id, s.Name, s.Notes, s.Status, s.CountDateUtc, s.CreatedByUserId, u.FullName,
                   s.CompletedAtUtc, s.CompletedByUserId, s.CancelledAtUtc, s.CreatedAtUtc, s.UpdatedAtUtc,
                   (SELECT COUNT(*) FROM InventoryCountLines l WHERE l.SessionId = s.Id),
                   (SELECT COUNT(*) FROM InventoryCountLines l
                    WHERE l.SessionId = s.Id
                      AND IFNULL(l.CountedQty, l.BookQty) <> l.BookQty)
            FROM InventoryCountSessions s
            LEFT JOIN Users u ON u.Id = s.CreatedByUserId
            WHERE s.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", sessionId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;
        var session = MapSessionHeader(r);
        r.Close();
        session.Lines = LoadLines(conn, sessionId, tx);
        return session;
    }

    private static InventoryCountSession MapSessionHeader(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Notes = r.IsDBNull(2) ? null : r.GetString(2),
        Status = r.GetString(3),
        CountDateUtc = r.GetString(4),
        CreatedByUserId = r.GetString(5),
        CreatedByFullName = r.IsDBNull(6) ? null : r.GetString(6),
        CompletedAtUtc = r.IsDBNull(7) ? null : r.GetString(7),
        CompletedByUserId = r.IsDBNull(8) ? null : r.GetString(8),
        CancelledAtUtc = r.IsDBNull(9) ? null : r.GetString(9),
        CreatedAtUtc = r.GetString(10),
        UpdatedAtUtc = r.GetString(11),
        LineCount = r.GetInt32(12),
        VarianceLineCount = r.GetInt32(13)
    };
}
