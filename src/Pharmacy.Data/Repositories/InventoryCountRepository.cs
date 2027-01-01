using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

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
                      AND l.ObservationAccepted = 1
                      AND IFNULL(l.CountedQty, l.ExpectedQtyAtObservation) <> IFNULL(l.ExpectedQtyAtObservation, l.BookQty)) AS VarianceCount,
                   s.SessionNumber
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
                      AND l.ObservationAccepted = 1
                      AND IFNULL(l.CountedQty, l.ExpectedQtyAtObservation) <> IFNULL(l.ExpectedQtyAtObservation, l.BookQty)),
                   s.SessionNumber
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

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, request.CreatedByUserId, PharmacyOperation.InventoryCountManage);
            var now = UtcClock.NowIso();
            var countDate = request.CountDateUtc.HasValue
                ? UtcClock.ToIso(request.CountDateUtc.Value)
                : now;
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            var sessionNumber = EntityCodeAllocator.NextInventoryCount(conn, tx);

            var session = new InventoryCountSession
            {
                Id = Guid.NewGuid().ToString("D"),
                SessionNumber = sessionNumber,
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
                        Id, SessionNumber, Name, Notes, Status, CountDateUtc, CreatedByUserId,
                        CompletedAtUtc, CompletedByUserId, CancelledAtUtc, CreatedAtUtc, UpdatedAtUtc
                    ) VALUES (
                        @Id, @SessionNumber, @Name, @Notes, @Status, @CountDate, @UserId,
                        NULL, NULL, NULL, @Now, @Now
                    );
                    """;
                ins.Parameters.AddWithValue("@Id", session.Id);
                ins.Parameters.AddWithValue("@SessionNumber", session.SessionNumber);
                ins.Parameters.AddWithValue("@Name", session.Name);
                ins.Parameters.AddWithValue("@Notes", (object?)session.Notes ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Status", session.Status);
                ins.Parameters.AddWithValue("@CountDate", session.CountDateUtc);
                ins.Parameters.AddWithValue("@UserId", session.CreatedByUserId);
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();
            }

            // Book qty = batch on-hand (including expired physical stock). One line per batch with qty > 0, and the newest
            // batch of a medicine that has none left: units on its shelf would otherwise never be found.
            using var batches = conn.CreateCommand();
            batches.Transaction = tx;
            batches.CommandText = """
                SELECT b.Id, b.MedicineId, m.ArabicName, m.Barcode, b.BatchNumber, b.ExpiryDate,
                       b.QuantityRemaining, b.UnitCostMinor, m.Code
                FROM MedicineBatches b
                INNER JOIN Medicines m ON m.Id = b.MedicineId AND m.DeletedAtUtc IS NULL AND m.IsActive = 1
                WHERE b.QuantityRemaining > 0
                   OR (NOT EXISTS (SELECT 1 FROM MedicineBatches x WHERE x.MedicineId = b.MedicineId AND x.QuantityRemaining > 0)
                       AND b.rowid = (SELECT x.rowid FROM MedicineBatches x WHERE x.MedicineId = b.MedicineId
                                      ORDER BY x.CreatedAtUtc DESC, x.rowid DESC LIMIT 1))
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
                    CountedQty = null,
                    UnitCostMinor = br.GetInt64(7),
                    MedicineCode = br.FieldCount > 8 && !br.IsDBNull(8) ? br.GetString(8) : null
                });
            }

            br.Close();
            foreach (var line in lines)
                InsertLine(conn, tx, line);

            session.Lines = lines;
            session.LineCount = lines.Count;
            _ = today;
            UserActivityRepository.Insert(conn, tx, request.CreatedByUserId, UserActivityActions.CountStarted,
                $"{session.SessionNumber} · {session.Name} — {lines.Count} سطر");
            return session;
        });
    }

    public void SaveLines(string sessionId, IReadOnlyList<InventoryCountLine> lines, string? actingUserId = null)
    {
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryCountDraft);
            EnsureOpen(conn, tx, sessionId);
            var now = UtcClock.NowIso();
            foreach (var line in lines)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE InventoryCountLines
                    SET LineNotes = @Notes,
                        PackagingBreakdown = CASE WHEN ObservationAccepted = 1 AND CountedQty IS NOT @Counted THEN NULL ELSE PackagingBreakdown END,
                        CountedQty = CASE WHEN ObservationAccepted = 1 THEN @Counted ELSE CountedQty END
                    WHERE Id = @Id AND SessionId = @SessionId;
                    """;
                upd.Parameters.AddWithValue("@Counted", line.CountedQty.HasValue ? line.CountedQty.Value : DBNull.Value);
                upd.Parameters.AddWithValue("@Notes", (object?)line.LineNotes?.Trim() ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Id", line.Id);
                upd.Parameters.AddWithValue("@SessionId", sessionId);
                upd.ExecuteNonQuery();
            }

            TouchSession(conn, tx, sessionId, now);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CountAccepted, "حفظ مسودة");
        });
    }

    public InventoryCountEditResult ArmLine(string sessionId, string lineId, string actingUserId)
    {
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryCountDraft);
            EnsureOpen(conn, tx, sessionId);
            var line = LoadLine(conn, tx, sessionId, lineId);
            if (line.ObservedThroughMovementSeq.HasValue)
            {
                return new InventoryCountEditResult
                {
                    Accepted = line.ObservationAccepted,
                    AlreadyAccepted = line.ObservationAccepted,
                    ExpectedQty = line.ExpectedQtyAtObservation ?? line.BookQty,
                    ObservedThroughMovementSeq = line.ObservedThroughMovementSeq.Value,
                    CountedQty = line.CountedQty
                };
            }

            if (string.IsNullOrWhiteSpace(line.BatchId))
                throw new InvalidOperationException("سطر الجرد بدون تشغيلة.");

            var seq = StockLedger.MaxSeqForBatch(conn, tx, line.BatchId);
            var qty = StockLedger.ReadQuantity(conn, tx, line.BatchId);
            WriteArm(conn, tx, line.Id, sessionId, seq, qty, accepted: false, counted: null);
            return new InventoryCountEditResult
            {
                Accepted = false,
                ExpectedQty = qty,
                ObservedThroughMovementSeq = seq
            };
        });
    }

    /// <param name="packagingBreakdown">Optional mixed-count note (<see cref="PackagingUnitRules.BreakdownToJson"/>); it must add up to
    /// <paramref name="countedQty"/> and is kept for display and audit only. A plain count clears an earlier note.</param>
    public InventoryCountEditResult AcceptLineEdit(string sessionId, string lineId, int countedQty, string? notes, string actingUserId,
        string? packagingBreakdown = null)
    {
        if (countedQty < 0)
            throw new ArgumentException("الكمية الفعلية لا يمكن أن تكون سالبة.");
        var breakdown = string.IsNullOrWhiteSpace(packagingBreakdown)
            ? null
            : PackagingUnitRules.BreakdownToJson(PackagingUnitRules.ValidateBreakdown(packagingBreakdown, countedQty,
                "تفصيل الكمية المركّبة لا يطابق الكمية المعدودة."));

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryCountDraft);
            EnsureOpen(conn, tx, sessionId);
            var line = LoadLine(conn, tx, sessionId, lineId);
            if (string.IsNullOrWhiteSpace(line.BatchId))
                throw new InvalidOperationException("سطر الجرد بدون تشغيلة.");

            if (line.ObservationAccepted && line.ObservedThroughMovementSeq.HasValue)
            {
                WriteAcceptedCount(conn, tx, line.Id, sessionId, countedQty, notes, breakdown);
                UserActivityRepository.Insert(conn, tx, actingUserId, UserActivityActions.CountAccepted, line.BatchNumber);
                return new InventoryCountEditResult
                {
                    Accepted = true,
                    AlreadyAccepted = true,
                    ExpectedQty = line.ExpectedQtyAtObservation ?? line.BookQty,
                    ObservedThroughMovementSeq = line.ObservedThroughMovementSeq.Value,
                    CountedQty = countedQty
                };
            }

            if (!line.ObservedThroughMovementSeq.HasValue)
                throw new InvalidOperationException("ابدأ عد التشغيلة قبل حفظ الكمية.");

            var latest = StockLedger.MaxSeqForBatch(conn, tx, line.BatchId);
            if (latest > line.ObservedThroughMovementSeq.Value)
            {
                var qty = StockLedger.ReadQuantity(conn, tx, line.BatchId);
                WriteArm(conn, tx, line.Id, sessionId, latest, qty, accepted: false, counted: null);
                return new InventoryCountEditResult
                {
                    Accepted = false,
                    ExpectedQty = qty,
                    ObservedThroughMovementSeq = latest
                };
            }

            WriteArm(conn, tx, line.Id, sessionId, line.ObservedThroughMovementSeq.Value,
                line.ExpectedQtyAtObservation ?? line.BookQty, accepted: true, counted: countedQty);
            using (var notesCmd = conn.CreateCommand())
            {
                notesCmd.Transaction = tx;
                notesCmd.CommandText = """
                    UPDATE InventoryCountLines
                    SET LineNotes = @Notes, CountedAtUtc = @Now, PackagingBreakdown = @Breakdown
                    WHERE Id = @Id AND SessionId = @SessionId;
                    """;
                notesCmd.Parameters.AddWithValue("@Notes", (object?)notes?.Trim() ?? DBNull.Value);
                notesCmd.Parameters.AddWithValue("@Breakdown", (object?)breakdown ?? DBNull.Value);
                notesCmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
                notesCmd.Parameters.AddWithValue("@Id", lineId);
                notesCmd.Parameters.AddWithValue("@SessionId", sessionId);
                notesCmd.ExecuteNonQuery();
            }

            UserActivityRepository.Insert(conn, tx, actingUserId, UserActivityActions.CountAccepted, line.BatchNumber);
            return new InventoryCountEditResult
            {
                Accepted = true,
                ExpectedQty = line.ExpectedQtyAtObservation ?? line.BookQty,
                ObservedThroughMovementSeq = line.ObservedThroughMovementSeq.Value,
                CountedQty = countedQty
            };
        });
    }

    public void ClearArm(string sessionId, string lineId, string actingUserId)
    {
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryCountDraft);
            EnsureOpen(conn, tx, sessionId);
            var line = LoadLines(conn, sessionId, tx).FirstOrDefault(l => l.Id == lineId);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE InventoryCountLines
                SET ObservedThroughMovementSeq = NULL,
                    ExpectedQtyAtObservation = NULL,
                    ObservationAccepted = 0,
                    CountedQty = NULL,
                    CountedAtUtc = NULL,
                    PackagingBreakdown = NULL
                WHERE Id = @Id AND SessionId = @SessionId;
                """;
            cmd.Parameters.AddWithValue("@Id", lineId);
            cmd.Parameters.AddWithValue("@SessionId", sessionId);
            cmd.ExecuteNonQuery();
            TouchSession(conn, tx, sessionId, UtcClock.NowIso());
            // Clearing an arm that never got a count discards nothing.
            if (line?.CountedQty is { } counted)
                UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CountLineCleared,
                    $"{HumanIdRules.FormatNameWithCode(line.MedicineArabicName, line.MedicineCode)} — تشغيلة {line.BatchNumber}، الكمية المعدودة الممسوحة: {counted}");
        });
    }

    public InventoryCountSession Complete(string sessionId, string completedByUserId)
    {
        if (string.IsNullOrWhiteSpace(completedByUserId))
            throw new ArgumentException("معرف المستخدم مطلوب.");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, completedByUserId, PharmacyOperation.InventoryCountManage);
            var now = UtcClock.NowIso();
            if (!TryClaim(conn, tx, sessionId, InventoryCountStatuses.Completed, now, completedByUserId, cancel: false))
                throw new InvalidOperationException("لا يمكن تعديل جلسة جرد غير مفتوحة.");

            var lines = LoadLines(conn, sessionId, tx);
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            foreach (var line in lines)
            {
                if (!line.ObservationAccepted || !line.CountedQty.HasValue || !line.ObservedThroughMovementSeq.HasValue)
                    continue;
                if (string.IsNullOrWhiteSpace(line.BatchId))
                    throw new InvalidOperationException("سطر الجرد بدون تشغيلة.");

                var after = StockLedger.SumDeltaAfter(conn, tx, line.BatchId, line.ObservedThroughMovementSeq.Value);
                var finalQty = InventoryCountRules.ProjectFinalQuantity(line.CountedQty.Value, after);
                if (finalQty < 0)
                    throw new InvalidOperationException($"الجرد سيجعل كمية {line.MedicineArabicName} / {line.BatchNumber} سالبة. أعد العد.");

                var current = StockLedger.ReadQuantity(conn, tx, line.BatchId);
                var delta = finalQty - current;
                if (delta == 0)
                    continue;

                ApplyBatchDelta(conn, tx, pharmacyId, deviceId, line, delta, finalQty, sessionId, now, completedByUserId);
            }

            var completed = GetByIdInTx(conn, tx, sessionId)!;
            UserActivityRepository.Insert(conn, tx, completedByUserId, UserActivityActions.CountCompleted,
                HumanIdRules.FormatNameWithCode(completed.Name, completed.SessionNumber, completed.SessionNumber));
            return completed;
        });
    }

    public InventoryCountSession Cancel(string sessionId, string? actingUserId = null)
    {
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryCountManage);
            var now = UtcClock.NowIso();
            if (!TryClaim(conn, tx, sessionId, InventoryCountStatuses.Cancelled, now, actor.Id, cancel: true))
                throw new InvalidOperationException("لا يمكن تعديل جلسة جرد غير مفتوحة.");
            var cancelled = GetByIdInTx(conn, tx, sessionId)!;
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CountCancelled,
                HumanIdRules.FormatNameWithCode(cancelled.Name, cancelled.SessionNumber, cancelled.SessionNumber));
            return cancelled;
        });
    }

    private static void ApplyBatchDelta(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        InventoryCountLine line,
        int delta,
        int finalQty,
        string sessionId,
        string now,
        string userId)
    {
        if (delta == 0 || string.IsNullOrWhiteSpace(line.BatchId))
            return;

        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE MedicineBatches
                SET QuantityRemaining = @Qty, RowVersion = RowVersion + 1, UpdatedAtUtc = @Now
                WHERE Id = @Id
                RETURNING UnitCostMinor;
                """;
            upd.Parameters.AddWithValue("@Qty", finalQty);
            upd.Parameters.AddWithValue("@Now", now);
            upd.Parameters.AddWithValue("@Id", line.BatchId);
            // A purchase received during the count may have changed the cost the line was opened with.
            line.UnitCostMinor = upd.ExecuteScalar() is long cost
                ? cost
                : throw new InvalidOperationException($"التشغيلة غير موجودة: {line.BatchNumber}");
        }

        var movement = new StockMovement
        {
            Id = Guid.NewGuid().ToString("D"),
            PharmacyId = pharmacyId,
            DeviceId = deviceId,
            MedicineId = line.MedicineId,
            BatchId = line.BatchId,
            MovementType = StockMovementTypes.Adjustment,
            QuantityDelta = delta,
            UnitCostMinor = line.UnitCostMinor,
            ReferenceType = "InventoryCount",
            ReferenceId = sessionId,
            Notes = $"جرد: {line.BatchNumber} متوقع {line.ExpectedQtyAtObservation} → فعلي {line.CountedQty}",
            OccurredAtUtc = now
        };
        StockLedger.Insert(conn, tx, movement);
        AccountingPoster.PostStockMovement(conn, tx, movement, userId);
        if (movement.QuantityDelta == 0)
            return;

        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.StockMovement, movement.Id, SyncOperations.Append, new
        {
            Batch = new
            {
                line.BatchId,
                line.MedicineId,
                line.BatchNumber,
                line.ExpiryDate,
                QuantityRemaining = finalQty,
                line.UnitCostMinor
            },
            Movement = movement
        });
    }

    private static bool TryClaim(SqliteConnection conn, SqliteTransaction tx, string sessionId, string status, string now, string userId, bool cancel)
    {
        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = cancel
            ? """
                UPDATE InventoryCountSessions
                SET Status = @Status, CancelledAtUtc = @Now, UpdatedAtUtc = @Now
                WHERE Id = @Id AND Status = 'Open';
                """
            : """
                UPDATE InventoryCountSessions
                SET Status = @Status, CompletedAtUtc = @Now, CompletedByUserId = @UserId, UpdatedAtUtc = @Now
                WHERE Id = @Id AND Status = 'Open';
                """;
        upd.Parameters.AddWithValue("@Status", status);
        upd.Parameters.AddWithValue("@Now", now);
        upd.Parameters.AddWithValue("@UserId", userId);
        upd.Parameters.AddWithValue("@Id", sessionId);
        return upd.ExecuteNonQuery() == 1;
    }

    private static void WriteArm(SqliteConnection conn, SqliteTransaction tx, string lineId, string sessionId, long seq, int expected, bool accepted, int? counted)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE InventoryCountLines
            SET ObservedThroughMovementSeq = @Seq,
                ExpectedQtyAtObservation = @Expected,
                ObservationAccepted = @Accepted,
                CountedQty = @Counted,
                PackagingBreakdown = NULL
            WHERE Id = @Id AND SessionId = @SessionId;
            """;
        cmd.Parameters.AddWithValue("@Seq", seq);
        cmd.Parameters.AddWithValue("@Expected", expected);
        cmd.Parameters.AddWithValue("@Accepted", accepted ? 1 : 0);
        cmd.Parameters.AddWithValue("@Counted", counted.HasValue ? counted.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@Id", lineId);
        cmd.Parameters.AddWithValue("@SessionId", sessionId);
        cmd.ExecuteNonQuery();
        TouchSession(conn, tx, sessionId, UtcClock.NowIso());
    }

    private static void WriteAcceptedCount(SqliteConnection conn, SqliteTransaction tx, string lineId, string sessionId, int counted, string? notes,
        string? breakdown)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE InventoryCountLines
            SET CountedQty = @Counted, LineNotes = @Notes, PackagingBreakdown = @Breakdown
            WHERE Id = @Id AND SessionId = @SessionId AND ObservationAccepted = 1;
            """;
        cmd.Parameters.AddWithValue("@Counted", counted);
        cmd.Parameters.AddWithValue("@Notes", (object?)notes?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Breakdown", (object?)breakdown ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Id", lineId);
        cmd.Parameters.AddWithValue("@SessionId", sessionId);
        cmd.ExecuteNonQuery();
    }

    private static InventoryCountLine LoadLine(SqliteConnection conn, SqliteTransaction tx, string sessionId, string lineId)
    {
        var line = LoadLines(conn, sessionId, tx).FirstOrDefault(l => l.Id == lineId);
        return line ?? throw new InvalidOperationException("سطر الجرد غير موجود.");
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
            SELECT l.Id, l.SessionId, l.MedicineId, l.BatchId, l.BatchNumber, l.ExpiryDate,
                   l.BookQty, l.CountedQty, l.LineNotes, l.UnitCostMinor, l.MedicineArabicName, l.MedicineBarcode,
                   l.ObservedThroughMovementSeq, l.ExpectedQtyAtObservation, l.ObservationAccepted, l.CountedAtUtc, l.PackagingBreakdown,
                   m.Code
            FROM InventoryCountLines l
            LEFT JOIN Medicines m ON m.Id = l.MedicineId
            WHERE l.SessionId = @SessionId
            ORDER BY l.MedicineArabicName ASC, l.ExpiryDate ASC, l.BatchNumber ASC;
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
                MedicineBarcode = r.IsDBNull(11) ? null : r.GetString(11),
                ObservedThroughMovementSeq = r.IsDBNull(12) ? null : r.GetInt64(12),
                ExpectedQtyAtObservation = r.IsDBNull(13) ? null : r.GetInt32(13),
                ObservationAccepted = !r.IsDBNull(14) && r.GetInt32(14) == 1,
                CountedAtUtc = r.IsDBNull(15) ? null : r.GetString(15),
                PackagingBreakdown = r.IsDBNull(16) ? null : r.GetString(16),
                MedicineCode = r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null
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
                      AND l.ObservationAccepted = 1
                      AND IFNULL(l.CountedQty, l.ExpectedQtyAtObservation) <> IFNULL(l.ExpectedQtyAtObservation, l.BookQty)),
                   s.SessionNumber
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
        VarianceLineCount = r.GetInt32(13),
        SessionNumber = r.FieldCount > 14 && !r.IsDBNull(14) ? r.GetString(14) : string.Empty
    };
}
