using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Reports;
using Pharmacy.Data.Accounting;

namespace Pharmacy.Data.Repositories;

/// <summary>Reads for the inventory reports. Nothing here changes stock.</summary>
public sealed partial class ReportRepository
{
    /// <summary>Units of a medicine that can still be sold: expired batches are on the shelf but do not count.</summary>
    private const string SellableQuantitySql =
        "COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0 AND b.ExpiryDate >= @Today), 0)";

    /// <summary>A purchase line still counts as a supply unless all of it went back.</summary>
    private const string SuppliedLinesSql = """
        FROM PurchaseItems pi
        INNER JOIN Purchases p ON p.Id = pi.PurchaseId
        INNER JOIN Suppliers s ON s.Id = p.SupplierId
        WHERE pi.Quantity > COALESCE((SELECT SUM(r.Quantity) FROM PurchaseReturnItems r WHERE r.PurchaseItemId = pi.Id), 0)
        """;

    /// <summary>Every medicine with its last supplier, and every batch that still holds units.</summary>
    public StockSnapshot GetStock()
    {
        using var conn = _factory.OpenConnection();
        // One view of the data for the four reads.
        using var tx = conn.BeginTransaction(deferred: true);
        var items = ReadItems(conn, tx);

        var suppliers = new Dictionary<string, (string Id, string Name)>(StringComparer.Ordinal);
        using (var cmd = Command(conn, tx, $"SELECT pi.BatchId, s.Id, s.Name, MAX(p.PurchaseDateUtc) {SuppliedLinesSql} GROUP BY pi.BatchId;"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                suppliers[r.GetString(0)] = (r.GetString(1), r.GetString(2));
        }

        var batches = new List<StockBatch>();
        using (var cmd = Command(conn, tx, """
            SELECT Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining, UnitCostMinor
            FROM MedicineBatches WHERE QuantityRemaining > 0
            ORDER BY ExpiryDate, BatchNumber;
            """))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var supplier = suppliers.GetValueOrDefault(r.GetString(0));
                batches.Add(new StockBatch
                {
                    BatchId = r.GetString(0),
                    Item = items[r.GetString(1)],
                    BatchNumber = r.GetString(2),
                    ExpiryDate = r.GetString(3),
                    Quantity = r.GetInt32(4),
                    UnitCostMinor = r.GetInt64(5),
                    IsExpired = StockWriteOffRules.IsExpired(r.GetString(3), DateTime.Today),
                    SupplierId = supplier.Id,
                    SupplierName = supplier.Name
                });
            }
        }
        return new StockSnapshot(items, batches);
    }

    /// <summary>The medicines alone, for names, codes and categories beside other records.</summary>
    public IReadOnlyDictionary<string, StockItem> GetStockItems()
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        return ReadItems(conn, tx);
    }

    private static Dictionary<string, StockItem> ReadItems(SqliteConnection conn, SqliteTransaction tx)
    {
        var items = new Dictionary<string, StockItem>(StringComparer.Ordinal);
        using (var cmd = Command(conn, tx, """
            SELECT Id, COALESCE(Code, ''), ArabicName, ScientificName, Barcode, Category, ReorderLevel, SalePriceMinor,
                   IsActive = 1 AND DeletedAtUtc IS NULL
            FROM Medicines;
            """))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                items[r.GetString(0)] = new StockItem
                {
                    MedicineId = r.GetString(0),
                    Code = r.GetString(1),
                    Name = r.GetString(2),
                    ScientificName = Text(r, 3),
                    Barcode = Text(r, 4),
                    Category = Text(r, 5),
                    MinimumLevel = r.GetInt32(6),
                    SalePriceMinor = r.GetInt64(7),
                    IsListed = r.GetInt64(8) != 0
                };
            }
        }
        using (var cmd = Command(conn, tx, $"SELECT pi.MedicineId, s.Id, s.Name, MAX(p.PurchaseDateUtc) {SuppliedLinesSql} GROUP BY pi.MedicineId;"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                (items[r.GetString(0)].SupplierId, items[r.GetString(0)].SupplierName) = (r.GetString(1), r.GetString(2));
        }
        return items;
    }

    /// <summary>Sales of every medicine over the last <paramref name="days"/> days, today included, beside its stock.</summary>
    public IReadOnlyList<MedicineDemand> GetDemand(int days)
    {
        days = Math.Max(1, days);
        var from = DateTime.Today.AddDays(1 - days);
        var (fromIso, toIso) = ToUtcRange(from, DateTime.Today);
        var sales = LoadMedicineSales(fromIso, toIso, LoadReturnAdjustments(fromIso, toIso));

        var first = new Dictionary<string, string>(StringComparer.Ordinal);
        var last = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var conn = _factory.OpenConnection())
        using (var tx = conn.BeginTransaction(deferred: true))
        {
            ReadPairs(conn, tx, "SELECT m.Id, (SELECT MIN(s.OccurredAtUtc) FROM StockMovements s WHERE s.MedicineId = m.Id) FROM Medicines m;", first);
            ReadPairs(conn, tx, """
                SELECT si.MedicineId, MAX(s.SaleDateUtc) FROM SaleItems si
                INNER JOIN Sales s ON s.Id = si.SaleId
                WHERE s.Status = 'Completed' GROUP BY si.MedicineId;
                """, last);
        }

        return GetStock().Medicines.Select(stock =>
        {
            var id = stock.Item.MedicineId;
            var sold = sales.GetValueOrDefault(id);
            // Stock without any history is older than the history itself.
            var known = first.TryGetValue(id, out var since)
                ? Math.Clamp((DateTime.Today - UtcClock.ParseUtc(since).ToLocalTime().Date).Days + 1, 0, days)
                : stock.Quantity > 0 ? days : 0;
            return new MedicineDemand
            {
                Stock = stock,
                SoldQuantity = sold?.Quantity ?? 0,
                RevenueMinor = sold?.Revenue ?? 0,
                LastSaleUtc = last.GetValueOrDefault(id),
                FirstMovementUtc = since,
                KnownDays = known,
                DailyUse = InventoryReportRules.DailyUse(sold?.Quantity ?? 0, known)
            };
        }).ToList();
    }

    /// <summary>
    /// Stock movements of the period. For one medicine the balance is that of the medicine and the oldest line comes first;
    /// otherwise it is that of the batch, newest first.
    /// </summary>
    public IReadOnlyList<StockMovementRow> GetStockMovements(DateTime localFrom, DateTime localTo, string? medicineId = null, bool adjustmentsOnly = false)
    {
        var (fromIso, toIso) = ToUtcRange(localFrom, localTo);
        var types = string.Join(", ", InventoryReportRules.AdjustmentTypes.Select(t => $"'{t}'"));
        string Wanted(string table) =>
            $"{table}.OccurredAtUtc >= @From AND {table}.OccurredAtUtc < @To" + (adjustmentsOnly ? $" AND {table}.MovementType IN ({types})" : "");
        // Only the history of what the report shows is added up, never the whole table.
        var (group, scope, onHand) = medicineId is null
            ? ("s.BatchId", $"s.BatchId IN (SELECT w.BatchId FROM StockMovements w WHERE {Wanted("w")}) OR (s.BatchId IS NULL AND {Wanted("s")})",
               "b.QuantityRemaining")
            : ("s.MedicineId", "s.MedicineId = @Medicine",
               "(SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches WHERE MedicineId = @Medicine)");

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        // The date can be earlier than the entry (an old invoice entered today), so balances follow the order of entry.
        cmd.CommandText = $"""
            WITH ledger AS (
                SELECT s.*, SUM(CASE WHEN s.BatchId IS NULL THEN 0 ELSE s.QuantityDelta END) OVER (
                    PARTITION BY {group} ORDER BY s.MovementSeq DESC ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS Later
                FROM StockMovements s
                WHERE {scope})
            SELECT l.Id, l.OccurredAtUtc, l.MedicineId, l.BatchId, COALESCE(b.BatchNumber, ''), COALESCE(b.ExpiryDate, ''),
                   l.MovementType, l.QuantityDelta, l.UnitCostMinor, l.ReferenceType, l.ReferenceId,
                   COALESCE(p.InvoiceNumber, pr.ReturnNumber, sa.InvoiceNumber, sr.ReturnNumber, qr.ReturnNumber, ic.SessionNumber, l.AdjustmentNumber, ''),
                   u.Id, COALESCE(u.FullName, ''), l.Notes,
                   CASE WHEN l.BatchId IS NULL THEN NULL ELSE {onHand} - COALESCE(l.Later, 0) END
            FROM ledger l
            LEFT JOIN MedicineBatches b ON b.Id = l.BatchId
            LEFT JOIN Purchases p ON l.ReferenceType = 'Purchase' AND p.Id = l.ReferenceId
            LEFT JOIN PurchaseReturns pr ON l.ReferenceType = 'PurchaseReturn' AND pr.Id = l.ReferenceId
            LEFT JOIN Sales sa ON l.ReferenceType IN ('Sale', 'SaleVoid', '{AccountingPoster.ShortageCorrectionReference}') AND sa.Id = l.ReferenceId
            LEFT JOIN SaleReturns sr ON l.ReferenceType = 'SaleReturn' AND sr.Id = l.ReferenceId
            LEFT JOIN QuickSaleReturns qr ON l.ReferenceType = 'QuickSaleReturn' AND qr.Id = l.ReferenceId
            LEFT JOIN InventoryCountSessions ic ON l.ReferenceType = 'InventoryCount' AND ic.Id = l.ReferenceId
            LEFT JOIN JournalEntries e
                ON e.SourceType = '{JournalSourceTypes.StockMovement}' AND e.SourceId = l.Id AND e.ReversesEntryId IS NULL
            LEFT JOIN Users u ON u.Id = COALESCE(e.ResponsibleUserId, p.RecordedByUserId, pr.RecordedByUserId,
                CASE WHEN l.ReferenceType = 'SaleVoid' THEN sa.VoidedByUserId ELSE sa.CashierUserId END,
                sr.RecordedByUserId, qr.RecordedByUserId, ic.CompletedByUserId)
            WHERE {Wanted("l")}
            ORDER BY {(medicineId is null ? "l.OccurredAtUtc DESC, l.MovementSeq DESC" : "l.MovementSeq")};
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        if (medicineId is not null)
            cmd.Parameters.AddWithValue("@Medicine", medicineId);

        var rows = new List<StockMovementRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new StockMovementRow
            {
                MovementId = r.GetString(0),
                OccurredAtUtc = r.GetString(1),
                MedicineId = r.GetString(2),
                BatchId = Text(r, 3),
                BatchNumber = r.GetString(4),
                ExpiryDate = r.GetString(5),
                MovementType = r.GetString(6),
                Quantity = r.GetInt32(7),
                UnitCostMinor = r.GetInt64(8),
                ReferenceType = r.GetString(9),
                ReferenceId = Text(r, 10),
                DocumentNumber = r.GetString(11),
                EmployeeId = Text(r, 12),
                EmployeeName = r.GetString(13),
                Notes = Text(r, 14),
                BalanceAfter = r.IsDBNull(15) ? null : r.GetInt32(15)
            });
        }
        return rows;
    }

    /// <summary>Lines counted in the period, from every count that was not cancelled.</summary>
    public IReadOnlyList<StockCountRow> GetStockCounts(DateTime localFrom, DateTime localTo)
    {
        var (fromIso, toIso) = ToUtcRange(localFrom, localTo);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT s.Id, COALESCE(s.SessionNumber, ''), s.Name, s.Status, COALESCE(l.CountedAtUtc, s.CompletedAtUtc, s.CountDateUtc) AS At,
                   l.MedicineId, l.BatchId, l.BatchNumber, l.ExpiryDate, COALESCE(l.ExpectedQtyAtObservation, l.BookQty), l.CountedQty,
                   l.UnitCostMinor, u.Id, COALESCE(u.FullName, ''), l.LineNotes
            FROM InventoryCountLines l
            INNER JOIN InventoryCountSessions s ON s.Id = l.SessionId
            LEFT JOIN Users u ON u.Id = s.CreatedByUserId
            WHERE l.CountedQty IS NOT NULL AND s.Status <> '{InventoryCountStatuses.Cancelled}'
              AND (l.ObservationAccepted = 1 OR s.Status = '{InventoryCountStatuses.Completed}')
              AND At >= @From AND At < @To
            ORDER BY At DESC, l.rowid;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        var rows = new List<StockCountRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new StockCountRow
            {
                SessionId = r.GetString(0),
                SessionNumber = r.GetString(1),
                SessionName = r.GetString(2),
                SessionStatus = r.GetString(3),
                CountedAtUtc = r.GetString(4),
                MedicineId = r.GetString(5),
                BatchId = Text(r, 6),
                BatchNumber = r.GetString(7),
                ExpiryDate = r.GetString(8),
                SystemQuantity = r.GetInt32(9),
                CountedQuantity = r.GetInt32(10),
                UnitCostMinor = r.GetInt64(11),
                EmployeeId = Text(r, 12),
                EmployeeName = r.GetString(13),
                Notes = Text(r, 14)
            });
        }
        return rows;
    }

    /// <summary>Every purchase line of the period, also those that went back whole.</summary>
    public IReadOnlyList<BonusLineRow> GetPurchaseLines(DateTime localFrom, DateTime localTo)
    {
        var (fromIso, toIso) = ToUtcRange(localFrom, localTo);
        return LoadBonusLines(fromIso, toIso, withReturned: true);
    }

    private static SqliteCommand Command(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static void ReadPairs(SqliteConnection conn, SqliteTransaction tx, string sql, Dictionary<string, string> into)
    {
        using var cmd = Command(conn, tx, sql);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!r.IsDBNull(1))
                into[r.GetString(0)] = r.GetString(1);
        }
    }

    private static string? Text(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);
}
