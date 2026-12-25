using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class SyncRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public SyncRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public List<SyncOutboxItem> GetPendingBatch(int maxCount, string nowUtcIso)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT SeqNo, EventId, AggregateType, AggregateId, Operation, SchemaVersion,
                   PayloadJson, CreatedAtUtc, Status, RetryCount, NextAttemptAtUtc, LastError, SyncedAtUtc
            FROM SyncOutbox
            WHERE Status = @Pending
              AND (NextAttemptAtUtc IS NULL OR NextAttemptAtUtc <= @Now)
            ORDER BY SeqNo ASC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Pending", SyncOutboxStatus.Pending);
        cmd.Parameters.AddWithValue("@Now", nowUtcIso);
        cmd.Parameters.AddWithValue("@Limit", maxCount);

        var list = new List<SyncOutboxItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public (int PendingCount, int DeadLetterCount, int SyncedCount) GetOutboxCounts()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COALESCE(SUM(CASE WHEN Status IN ('Pending', 'InFlight') THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN Status = 'DeadLetter' THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN Status = 'Synced' THEN 1 ELSE 0 END), 0)
            FROM SyncOutbox;
            """;
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)) : (0, 0, 0);
    }

    public List<SyncOutboxItem> GetRecentOutboxItems(int limit = 100, int offset = 0)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT SeqNo, EventId, AggregateType, AggregateId, Operation, SchemaVersion,
                   PayloadJson, CreatedAtUtc, Status, RetryCount, NextAttemptAtUtc, LastError, SyncedAtUtc
            FROM SyncOutbox
            ORDER BY CreatedAtUtc DESC, SeqNo DESC
            LIMIT @Limit OFFSET @Offset;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);
        cmd.Parameters.AddWithValue("@Offset", Math.Max(0, offset));

        var list = new List<SyncOutboxItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public void MarkEventsApplied(IReadOnlyCollection<string> eventIds, long maxSeqNo, string syncedAtUtc)
    {
        if (eventIds.Count == 0) return;

        _uow.Execute((conn, tx) =>
        {
            foreach (var eventId in eventIds)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE SyncOutbox
                    SET Status = @Synced, SyncedAtUtc = @Now, LastError = NULL, NextAttemptAtUtc = NULL
                    WHERE EventId = @EventId;
                    """;
                cmd.Parameters.AddWithValue("@Synced", SyncOutboxStatus.Synced);
                cmd.Parameters.AddWithValue("@Now", syncedAtUtc);
                cmd.Parameters.AddWithValue("@EventId", eventId);
                cmd.ExecuteNonQuery();
            }

            using var stateCmd = conn.CreateCommand();
            stateCmd.Transaction = tx;
            stateCmd.CommandText = """
                UPDATE SyncState
                SET LastPushedSeqNo = MAX(LastPushedSeqNo, @MaxSeqNo),
                    LastSuccessfulSyncAtUtc = @Now,
                    LastSyncError = NULL
                WHERE Id = 1;
                """;
            stateCmd.Parameters.AddWithValue("@MaxSeqNo", maxSeqNo);
            stateCmd.Parameters.AddWithValue("@Now", syncedAtUtc);
            stateCmd.ExecuteNonQuery();
        });
    }

    public void MarkEventRetry(string eventId, string errorMessage, string nextAttemptAtUtc)
    {
        _uow.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE SyncOutbox
                SET Status = @Pending,
                    RetryCount = RetryCount + 1,
                    LastError = @Err,
                    NextAttemptAtUtc = @Next
                WHERE EventId = @EventId;
                """;
            cmd.Parameters.AddWithValue("@Pending", SyncOutboxStatus.Pending);
            cmd.Parameters.AddWithValue("@Err", errorMessage);
            cmd.Parameters.AddWithValue("@Next", nextAttemptAtUtc);
            cmd.Parameters.AddWithValue("@EventId", eventId);
            cmd.ExecuteNonQuery();

            UpdateLastSyncError(conn, tx, errorMessage);
        });
    }

    public void MarkEventDeadLetter(string eventId, string errorMessage)
    {
        _uow.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE SyncOutbox
                SET Status = @Dead,
                    RetryCount = RetryCount + 1,
                    LastError = @Err,
                    NextAttemptAtUtc = NULL
                WHERE EventId = @EventId;
                """;
            cmd.Parameters.AddWithValue("@Dead", SyncOutboxStatus.DeadLetter);
            cmd.Parameters.AddWithValue("@Err", errorMessage);
            cmd.Parameters.AddWithValue("@EventId", eventId);
            cmd.ExecuteNonQuery();

            UpdateLastSyncError(conn, tx, errorMessage);
        });
    }

    public void RetryDeadLetterEvent(string eventId)
    {
        _uow.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE SyncOutbox
                SET Status = @Pending, NextAttemptAtUtc = NULL, LastError = NULL
                WHERE EventId = @EventId AND Status = @Dead;
                """;
            cmd.Parameters.AddWithValue("@Pending", SyncOutboxStatus.Pending);
            cmd.Parameters.AddWithValue("@Dead", SyncOutboxStatus.DeadLetter);
            cmd.Parameters.AddWithValue("@EventId", eventId);
            cmd.ExecuteNonQuery();
        });
    }

    public void RetryAllDeadLetters()
    {
        _uow.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE SyncOutbox
                SET Status = @Pending, NextAttemptAtUtc = NULL, LastError = NULL
                WHERE Status = @Dead;
                """;
            cmd.Parameters.AddWithValue("@Pending", SyncOutboxStatus.Pending);
            cmd.Parameters.AddWithValue("@Dead", SyncOutboxStatus.DeadLetter);
            cmd.ExecuteNonQuery();
        });
    }

    public int PruneOldSyncedEvents(int keepDays = 30)
    {
        var cutoff = UtcClock.ToIso(DateTime.UtcNow.AddDays(-keepDays));
        return _uow.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM SyncOutbox WHERE Status = @Synced AND SyncedAtUtc < @Cutoff;";
            cmd.Parameters.AddWithValue("@Synced", SyncOutboxStatus.Synced);
            cmd.Parameters.AddWithValue("@Cutoff", cutoff);
            return cmd.ExecuteNonQuery();
        });
    }

    public void RecordSyncError(string errorMessage)
    {
        _uow.Execute((conn, tx) => UpdateLastSyncError(conn, tx, errorMessage));
    }

    /// <summary>
    /// Applies pulled catalog deltas from Phase 2 cloud without re-enqueuing outbox events,
    /// using Last-Write-Wins (UpdatedAtUtc) conflict resolution.
    /// Only Medicine, Supplier, and MedicinePackaging are applied.
    /// Purchase returns, sale returns, stock, and payments are stored in the outbox but are not applied on pull.
    /// </summary>
    public void ApplyPulledEvents(IReadOnlyCollection<SyncPullEvent> events, string? nextCursor)
    {
        _uow.ExecuteImmediate((conn, tx) =>
        {
            foreach (var ev in events)
            {
                if (ev.AggregateType == SyncAggregateTypes.Medicine)
                {
                    var med = JsonSerializer.Deserialize<Medicine>(ev.PayloadJson, JsonOptions);
                    if (med is null || string.IsNullOrWhiteSpace(med.Id)) continue;

                    string? localUpdated = null;
                    string? localCode = null;
                    using (var check = conn.CreateCommand())
                    {
                        check.Transaction = tx;
                        check.CommandText = "SELECT UpdatedAtUtc, Code FROM Medicines WHERE Id = @Id;";
                        check.Parameters.AddWithValue("@Id", med.Id);
                        using var cr = check.ExecuteReader();
                        if (cr.Read())
                        {
                            localUpdated = cr.IsDBNull(0) ? null : cr.GetString(0);
                            localCode = cr.IsDBNull(1) ? null : cr.GetString(1);
                        }
                    }

                    if (localUpdated is not null && string.CompareOrdinal(localUpdated, ev.UpdatedAtUtc) >= 0)
                        continue; // Local version is newer or equal

                    var assignedCode = ResolvePulledCode(
                        conn, tx,
                        table: "Medicines",
                        entityId: med.Id,
                        existingLocalCode: localCode,
                        incomingCode: med.Code,
                        expectedPrefix: HumanIdRules.MedicinePrefix,
                        sequenceName: HumanIdRules.MedicineSequence,
                        allocateFallback: () => EntityCodeAllocator.NextMedicine(conn, tx));

                    using var upsert = conn.CreateCommand();
                    upsert.Transaction = tx;
                    upsert.CommandText = """
                        INSERT INTO Medicines (
                            Id, Code, Barcode, ArabicName, ScientificName, Category, Strength, Unit,
                            DefaultPurchasePriceMinor, SalePriceMinor, ReorderLevel,
                            IsActive, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc
                        ) VALUES (
                            @Id, @Code, @Barcode, @ArabicName, @ScientificName, @Category, @Strength, @Unit,
                            @PurchasePrice, @SalePrice, @ReorderLevel,
                            @IsActive, @RowVersion, @CreatedAt, @UpdatedAt, @DeletedAt
                        )
                        ON CONFLICT(Id) DO UPDATE SET
                            Barcode = @Barcode,
                            ArabicName = @ArabicName,
                            ScientificName = @ScientificName,
                            Category = @Category,
                            Strength = COALESCE(@Strength, Medicines.Strength),
                            Unit = @Unit,
                            DefaultPurchasePriceMinor = @PurchasePrice,
                            SalePriceMinor = @SalePrice,
                            ReorderLevel = @ReorderLevel,
                            IsActive = @IsActive,
                            RowVersion = @RowVersion,
                            UpdatedAtUtc = @UpdatedAt,
                            DeletedAtUtc = @DeletedAt;
                        """;
                    upsert.Parameters.AddWithValue("@Id", med.Id);
                    upsert.Parameters.AddWithValue("@Code", assignedCode);
                    upsert.Parameters.AddWithValue("@Barcode", (object?)med.Barcode ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@ArabicName", med.ArabicName);
                    upsert.Parameters.AddWithValue("@ScientificName", (object?)med.ScientificName ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@Category", (object?)med.Category ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@Strength", (object?)med.Strength ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@Unit", med.Unit);
                    upsert.Parameters.AddWithValue("@PurchasePrice", med.DefaultPurchasePriceMinor);
                    upsert.Parameters.AddWithValue("@SalePrice", med.SalePriceMinor);
                    upsert.Parameters.AddWithValue("@ReorderLevel", med.ReorderLevel);
                    upsert.Parameters.AddWithValue("@IsActive", med.IsActive ? 1 : 0);
                    upsert.Parameters.AddWithValue("@RowVersion", med.RowVersion);
                    upsert.Parameters.AddWithValue("@CreatedAt", string.IsNullOrEmpty(med.CreatedAtUtc) ? ev.UpdatedAtUtc : med.CreatedAtUtc);
                    upsert.Parameters.AddWithValue("@UpdatedAt", ev.UpdatedAtUtc);
                    upsert.Parameters.AddWithValue("@DeletedAt", (object?)med.DeletedAtUtc ?? DBNull.Value);
                    upsert.ExecuteNonQuery();
                }
                else if (ev.AggregateType == SyncAggregateTypes.Supplier)
                {
                    var sup = JsonSerializer.Deserialize<Supplier>(ev.PayloadJson, JsonOptions);
                    if (sup is null || string.IsNullOrWhiteSpace(sup.Id)) continue;

                    string? localUpdated = null;
                    string? localCode = null;
                    using (var check = conn.CreateCommand())
                    {
                        check.Transaction = tx;
                        check.CommandText = "SELECT UpdatedAtUtc, Code FROM Suppliers WHERE Id = @Id;";
                        check.Parameters.AddWithValue("@Id", sup.Id);
                        using var cr = check.ExecuteReader();
                        if (cr.Read())
                        {
                            localUpdated = cr.IsDBNull(0) ? null : cr.GetString(0);
                            localCode = cr.IsDBNull(1) ? null : cr.GetString(1);
                        }
                    }

                    if (localUpdated is not null && string.CompareOrdinal(localUpdated, ev.UpdatedAtUtc) >= 0)
                        continue;

                    var assignedCode = ResolvePulledCode(
                        conn, tx,
                        table: "Suppliers",
                        entityId: sup.Id,
                        existingLocalCode: localCode,
                        incomingCode: sup.Code,
                        expectedPrefix: HumanIdRules.SupplierPrefix,
                        sequenceName: HumanIdRules.SupplierSequence,
                        allocateFallback: () => EntityCodeAllocator.NextSupplier(conn, tx));

                    using var upsert = conn.CreateCommand();
                    upsert.Transaction = tx;
                    upsert.CommandText = """
                        INSERT INTO Suppliers (Id, Code, Name, Phone, Address, Notes, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc)
                        VALUES (@Id, @Code, @Name, @Phone, @Address, @Notes, @RowVersion, @CreatedAt, @UpdatedAt, @DeletedAt)
                        ON CONFLICT(Id) DO UPDATE SET
                            Name = @Name, Phone = @Phone, Address = @Address, Notes = @Notes,
                            RowVersion = @RowVersion, UpdatedAtUtc = @UpdatedAt, DeletedAtUtc = @DeletedAt;
                        """;
                    upsert.Parameters.AddWithValue("@Id", sup.Id);
                    upsert.Parameters.AddWithValue("@Code", assignedCode);
                    upsert.Parameters.AddWithValue("@Name", sup.Name);
                    upsert.Parameters.AddWithValue("@Phone", (object?)sup.Phone ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@Address", (object?)sup.Address ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@Notes", (object?)sup.Notes ?? DBNull.Value);
                    upsert.Parameters.AddWithValue("@RowVersion", sup.RowVersion);
                    upsert.Parameters.AddWithValue("@CreatedAt", string.IsNullOrEmpty(sup.CreatedAtUtc) ? ev.UpdatedAtUtc : sup.CreatedAtUtc);
                    upsert.Parameters.AddWithValue("@UpdatedAt", ev.UpdatedAtUtc);
                    upsert.Parameters.AddWithValue("@DeletedAt", (object?)sup.DeletedAtUtc ?? DBNull.Value);
                    upsert.ExecuteNonQuery();
                }
                else if (ev.AggregateType == SyncAggregateTypes.MedicinePackaging)
                {
                    ApplyPackaging(conn, tx, ev);
                }
            }

            if (!string.IsNullOrWhiteSpace(nextCursor))
            {
                using var curCmd = conn.CreateCommand();
                curCmd.Transaction = tx;
                curCmd.CommandText = """
                    UPDATE SyncState
                    SET LastPulledCursor = @Cursor, LastSuccessfulSyncAtUtc = @Now, LastSyncError = NULL
                    WHERE Id = 1;
                    """;
                curCmd.Parameters.AddWithValue("@Cursor", nextCursor);
                curCmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
                curCmd.ExecuteNonQuery();
            }
        });
    }

    private static string ResolvePulledCode(
        SqliteConnection conn,
        SqliteTransaction tx,
        string table,
        string entityId,
        string? existingLocalCode,
        string? incomingCode,
        string expectedPrefix,
        string sequenceName,
        Func<string> allocateFallback)
    {
        if (!string.IsNullOrWhiteSpace(existingLocalCode))
            return existingLocalCode;

        if (!string.IsNullOrWhiteSpace(incomingCode)
            && HumanIdRules.TryCanonicalize(incomingCode, out var canonical, expectedPrefix))
        {
            using var clash = conn.CreateCommand();
            clash.Transaction = tx;
            clash.CommandText = $"SELECT 1 FROM {table} WHERE Code = @Code AND Id <> @Id LIMIT 1;";
            clash.Parameters.AddWithValue("@Code", canonical);
            clash.Parameters.AddWithValue("@Id", entityId);
            if (clash.ExecuteScalar() is null)
            {
                AdvanceLocalSequenceIfSameDevice(conn, tx, canonical, expectedPrefix, sequenceName);
                return canonical;
            }
        }

        return allocateFallback();
    }

    private static void AdvanceLocalSequenceIfSameDevice(
        SqliteConnection conn,
        SqliteTransaction tx,
        string canonicalCode,
        string expectedPrefix,
        string sequenceName)
    {
        var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
        var secondary = HumanIdRules.NormalizeSecondaryDevice(deviceCode);
        var expectedHead = secondary is null
            ? expectedPrefix + "-"
            : $"{expectedPrefix}-{secondary}-";
        if (!canonicalCode.StartsWith(expectedHead, StringComparison.Ordinal))
            return;

        var tail = canonicalCode[expectedHead.Length..];
        if (!long.TryParse(tail, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seq)
            || seq <= 0)
            return;

        using var bump = conn.CreateCommand();
        bump.Transaction = tx;
        bump.CommandText = """
            INSERT INTO LocalSequences (Name, LastValue) VALUES (@Name, @Val)
            ON CONFLICT(Name) DO UPDATE SET LastValue = MAX(LocalSequences.LastValue, @Val);
            """;
        bump.Parameters.AddWithValue("@Name", sequenceName);
        bump.Parameters.AddWithValue("@Val", seq);
        bump.ExecuteNonQuery();
    }

    private static void ApplyPackaging(SqliteConnection conn, SqliteTransaction tx, SyncPullEvent ev)
    {
        var payload = JsonSerializer.Deserialize<MedicinePackagingPayload>(ev.PayloadJson, JsonOptions);
        if (payload is null || string.IsNullOrWhiteSpace(payload.MedicineId))
            return;

        var incoming = string.IsNullOrWhiteSpace(payload.UpdatedAtUtc) ? ev.UpdatedAtUtc : payload.UpdatedAtUtc;
        using (var check = conn.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = "SELECT MAX(UpdatedAtUtc) FROM MedicineUnits WHERE MedicineId = @Id;";
            check.Parameters.AddWithValue("@Id", payload.MedicineId);
            var local = check.ExecuteScalar()?.ToString();
            if (!string.IsNullOrWhiteSpace(local) && string.CompareOrdinal(local, incoming) > 0)
                return;
        }

        using (var soft = conn.CreateCommand())
        {
            soft.Transaction = tx;
            soft.CommandText = """
                UPDATE MedicineUnits
                SET IsActive = 0, UpdatedAtUtc = @Now
                WHERE MedicineId = @Id AND UnitNameAr <> @Base;
                """;
            soft.Parameters.AddWithValue("@Now", incoming);
            soft.Parameters.AddWithValue("@Id", payload.MedicineId);
            soft.Parameters.AddWithValue("@Base", PackagingUnitNames.Base);
            soft.ExecuteNonQuery();
        }

        foreach (var unit in payload.Units)
        {
            if (string.IsNullOrWhiteSpace(unit.UnitNameAr))
                continue;
            var name = unit.UnitNameAr.Trim();
            var factor = string.Equals(name, PackagingUnitNames.Base, StringComparison.Ordinal) ? 1 : Math.Max(1, unit.FactorToBase);
            using var upsert = conn.CreateCommand();
            upsert.Transaction = tx;
            upsert.CommandText = """
                INSERT INTO MedicineUnits (Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, UpdatedAtUtc,
                                           PurchasePriceMinor, SalePriceMinor)
                VALUES (@Id, @MedicineId, @Name, @Factor, @Sort, 1, @Now, @Purchase, @Sale)
                ON CONFLICT(MedicineId, UnitNameAr) DO UPDATE SET
                    FactorToBase = excluded.FactorToBase,
                    SortOrder = excluded.SortOrder,
                    IsActive = 1,
                    UpdatedAtUtc = excluded.UpdatedAtUtc,
                    PurchasePriceMinor = excluded.PurchasePriceMinor,
                    SalePriceMinor = excluded.SalePriceMinor;
                """;
            upsert.Parameters.AddWithValue("@Purchase", unit.PurchasePriceMinor is > 0 ? unit.PurchasePriceMinor.Value : DBNull.Value);
            upsert.Parameters.AddWithValue("@Sale", unit.SalePriceMinor is > 0 ? unit.SalePriceMinor.Value : DBNull.Value);
            upsert.Parameters.AddWithValue("@Id", string.IsNullOrWhiteSpace(unit.Id) ? Guid.NewGuid().ToString("D") : unit.Id);
            upsert.Parameters.AddWithValue("@MedicineId", payload.MedicineId);
            upsert.Parameters.AddWithValue("@Name", name);
            upsert.Parameters.AddWithValue("@Factor", factor);
            upsert.Parameters.AddWithValue("@Sort", unit.SortOrder);
            upsert.Parameters.AddWithValue("@Now", incoming);
            upsert.ExecuteNonQuery();
        }
    }

    private static void UpdateLastSyncError(SqliteConnection conn, SqliteTransaction tx, string errorMessage)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE SyncState SET LastSyncError = @Err WHERE Id = 1;";
        cmd.Parameters.AddWithValue("@Err", errorMessage);
        cmd.ExecuteNonQuery();
    }

    private static SyncOutboxItem Map(SqliteDataReader r) => new()
    {
        SeqNo = r.GetInt64(0),
        EventId = r.GetString(1),
        AggregateType = r.GetString(2),
        AggregateId = r.GetString(3),
        Operation = r.GetString(4),
        SchemaVersion = r.GetInt32(5),
        PayloadJson = r.GetString(6),
        CreatedAtUtc = r.GetString(7),
        Status = r.GetString(8),
        RetryCount = r.GetInt32(9),
        NextAttemptAtUtc = r.IsDBNull(10) ? null : r.GetString(10),
        LastError = r.IsDBNull(11) ? null : r.GetString(11),
        SyncedAtUtc = r.IsDBNull(12) ? null : r.GetString(12)
    };
}
