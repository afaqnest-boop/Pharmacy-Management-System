using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

/// <summary>Sales beyond the book stock: recorded without telling the cashier, settled later by whoever holds the permission.</summary>
public sealed partial class SalesRepository
{
    /// <summary>Same decision as the checkout, for the point of sale to ask before the invoice is saved. Null means the sale may go on.</summary>
    public string? ShortageRejection(string medicineId, string medicineName, int requestedBase, int sellableBase)
    {
        if (requestedBase <= sellableBase)
            return null;
        using var conn = _factory.OpenConnection();
        return SaleShortageRules.Rejection(medicineName, requestedBase, requestedBase - sellableBase,
            ExpiredQuantity(conn, null, medicineId), MaxShortageQuantity(conn, null));
    }

    public List<SaleShortage> GetOpenShortages(string actingUserId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SaleShortageSettle);
        return LoadOpenShortages(conn, tx, null);
    }

    /// <summary>Batches the sold units can have come from: any balance, but not already expired on the day of the sale.</summary>
    public List<SaleShortageBatch> GetShortageBatches(string shortageId, string actingUserId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SaleShortageSettle);
        var shortage = LoadOpenShortages(conn, tx, shortageId).SingleOrDefault()
            ?? throw new InvalidOperationException(SaleShortageRules.NotFoundMessage);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, BatchNumber, ExpiryDate, QuantityRemaining
            FROM MedicineBatches
            WHERE MedicineId = @MedicineId AND ExpiryDate >= @SaleDay
            ORDER BY QuantityRemaining > 0 DESC, ExpiryDate, CreatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("@MedicineId", shortage.MedicineId);
        cmd.Parameters.AddWithValue("@SaleDay", LocalDay(shortage.SaleDateUtc));
        var list = new List<SaleShortageBatch>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SaleShortageBatch
            {
                Id = r.GetString(0),
                BatchNumber = r.GetString(1),
                ExpiryDate = r.GetString(2),
                QuantityRemaining = r.GetInt32(3)
            });
        return list;
    }

    /// <summary>
    /// Takes the missing units from a batch and replaces the estimated cost of the sale with the real one.
    /// When the batch balance is too low, the agreed correction is added to it first, so the balance never goes negative.
    /// </summary>
    public void SettleShortage(SaleShortageSettleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.SaleShortageSettle);
            var shortage = LoadOpenShortages(conn, tx, request.ShortageId).SingleOrDefault()
                ?? throw new InvalidOperationException(SaleShortageRules.NotFoundMessage);
            if (!AccessPolicy.IsAdmin(actor) && shortage.CashierUserId == actor.Id)
                throw new InvalidOperationException(SaleShortageRules.OwnSaleMessage);
            var quantity = request.Quantity;
            if (quantity < 1 || quantity > shortage.OpenQuantity)
                throw new ArgumentException(SaleShortageRules.QuantityMessage);
            var hasReturn = SaleHasReturn(conn, tx, shortage.SaleId);
            if (quantity < shortage.OpenQuantity && hasReturn)
                throw new InvalidOperationException(SaleShortageRules.PartialAfterReturnMessage);

            var batch = LoadShortageBatch(conn, tx, request.BatchId, shortage);
            var correction = SaleShortageRules.CorrectionNeeded(quantity, batch.Remaining);
            if (correction != request.CorrectionQuantity)
                throw new InvalidOperationException(SaleShortageRules.StockChangedMessage);
            var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
            if (correction > 0 && reason is null)
                throw new ArgumentException(SaleShortageRules.ReasonRequiredMessage);

            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var movements = new List<StockMovement>();
            StockMovement Move(string type, int delta, string referenceType, string notes)
            {
                var movement = new StockMovement
                {
                    PharmacyId = pharmacyId,
                    DeviceId = deviceId,
                    MedicineId = shortage.MedicineId,
                    BatchId = request.BatchId,
                    MovementType = type,
                    QuantityDelta = delta,
                    UnitCostMinor = batch.UnitCostMinor,
                    ReferenceType = referenceType,
                    ReferenceId = shortage.SaleId,
                    Notes = notes,
                    OccurredAtUtc = now
                };
                StockLedger.Insert(conn, tx, movement);
                movements.Add(movement);
                return movement;
            }

            if (correction > 0)
            {
                AddBatchQuantity(conn, tx, request.BatchId, correction, now);
                AccountingPoster.PostStockMovement(conn, tx,
                    Move(StockMovementTypes.Adjustment, correction, AccountingPoster.ShortageCorrectionReference,
                        $"تصحيح رصيد لتسوية نقص الفاتورة {shortage.InvoiceNumber}: {reason}"), actor.Id);
            }
            RemoveBatchQuantity(conn, tx, request.BatchId, quantity, now);
            Move(StockMovementTypes.SaleOut, -quantity, "Sale", $"تسوية نقص الفاتورة {shortage.InvoiceNumber}");

            AttachBatchToSaleItem(conn, tx, request.ShortageId, request.BatchId, batch.UnitCostMinor, quantity,
                quantity == shortage.OpenQuantity);
            if (hasReturn)
                CorrectReturnedCost(conn, tx, request.ShortageId, batch.UnitCostMinor);

            ExecuteShortage(conn, tx, "UPDATE SaleShortages SET OpenQuantity = OpenQuantity - @Qty WHERE Id = @Id;",
                ("@Qty", quantity), ("@Id", request.ShortageId));
            var settlementId = Guid.NewGuid().ToString("D");
            ExecuteShortage(conn, tx, """
                INSERT INTO SaleShortageSettlements (
                    Id, ShortageId, BatchId, Quantity, CorrectionQuantity, UnitCostMinor, Reason, SettledByUserId, SettledAtUtc)
                VALUES (@Id, @ShortageId, @BatchId, @Qty, @Correction, @Cost, @Reason, @UserId, @Now);
                """,
                ("@Id", settlementId), ("@ShortageId", request.ShortageId), ("@BatchId", request.BatchId), ("@Qty", quantity),
                ("@Correction", correction), ("@Cost", batch.UnitCostMinor), ("@Reason", (object?)reason ?? DBNull.Value),
                ("@UserId", actor.Id), ("@Now", now));

            AccountingPoster.PostShortageSettlement(conn, tx, settlementId, shortage.InvoiceNumber,
                checked((batch.UnitCostMinor - shortage.EstimatedUnitCostMinor) * quantity), actor.Id, now);
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.SaleShortageSettled,
                $"فاتورة {shortage.InvoiceNumber} — {HumanIdRules.FormatNameWithCode(shortage.MedicineArabicName, shortage.MedicineCode)}: {quantity} حبة من التشغيلة {batch.BatchNumber}"
                + (correction > 0 ? $"، تصحيح الرصيد +{correction}، السبب: {reason}" : ""));
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Sale, shortage.SaleId, SyncOperations.Upsert, new
            {
                shortage.SaleId,
                ShortageSettlement = new
                {
                    Id = settlementId, request.ShortageId, request.BatchId, Quantity = quantity, CorrectionQuantity = correction,
                    batch.UnitCostMinor, Reason = reason, SettledByUserId = actor.Id, SettledAtUtc = now
                },
                StockMovements = movements
            });
        });
    }

    private static int MaxShortageQuantity(SqliteConnection conn, SqliteTransaction? tx) =>
        SaleShortageRules.ParseMaxQuantity(LedgerWriter.ReadSetting(conn, tx, SaleShortageRules.MaxQuantitySettingKey));

    private static int ExpiredQuantity(SqliteConnection conn, SqliteTransaction? tx, string medicineId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches WHERE MedicineId = @Id AND ExpiryDate < @Today;";
        cmd.Parameters.AddWithValue("@Id", medicineId);
        cmd.Parameters.AddWithValue("@Today", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Cost of the newest batch; a medicine never stocked uses the purchase price on its card.</summary>
    private static long EstimatedUnitCost(SqliteConnection conn, SqliteTransaction tx, string medicineId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(
                (SELECT UnitCostMinor FROM MedicineBatches WHERE MedicineId = @Id ORDER BY CreatedAtUtc DESC, rowid DESC LIMIT 1),
                (SELECT DefaultPurchasePriceMinor FROM Medicines WHERE Id = @Id), 0);
            """;
        cmd.Parameters.AddWithValue("@Id", medicineId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void InsertShortage(SqliteConnection conn, SqliteTransaction tx, SaleItem item, string now) =>
        ExecuteShortage(conn, tx, """
            INSERT INTO SaleShortages (Id, SaleId, SaleItemId, MedicineId, Quantity, OpenQuantity, EstimatedUnitCostMinor, CreatedAtUtc)
            VALUES (@Id, @SaleId, @ItemId, @MedicineId, @Qty, @Qty, @Cost, @Now);
            """,
            ("@Id", Guid.NewGuid().ToString("D")), ("@SaleId", item.SaleId), ("@ItemId", item.Id), ("@MedicineId", item.MedicineId),
            ("@Qty", item.Quantity), ("@Cost", item.UnitCostMinor), ("@Now", now));

    /// <summary>The sale line has no batch because its quantity was never deducted, not because the link was lost.</summary>
    private static string OpenShortageSql(string saleItemId) =>
        $"EXISTS (SELECT 1 FROM SaleShortages sh WHERE sh.SaleItemId = {saleItemId})";

    /// <summary>Units that came back on the shelf no longer need a batch. Written-off units still do.</summary>
    private static void ReturnToShortage(SqliteConnection conn, SqliteTransaction tx, string saleItemId, int quantity, string failure)
    {
        if (ExecuteShortage(conn, tx,
                "UPDATE SaleShortages SET OpenQuantity = OpenQuantity - @Qty WHERE SaleItemId = @Id AND OpenQuantity >= @Qty;",
                ("@Qty", quantity), ("@Id", saleItemId)) != 1)
            throw new InvalidOperationException(failure);
    }

    /// <summary>A voided sale needs no batch, and the cost differences its settlements posted go with it.</summary>
    private static void CloseShortagesOfVoidedSale(
        SqliteConnection conn, SqliteTransaction tx, string saleId, string invoiceNumber, string userId, string now)
    {
        ExecuteShortage(conn, tx, "UPDATE SaleShortages SET OpenQuantity = 0 WHERE SaleId = @Id;", ("@Id", saleId));
        var settlements = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT t.Id FROM SaleShortageSettlements t
                INNER JOIN SaleShortages s ON s.Id = t.ShortageId
                WHERE s.SaleId = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", saleId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                settlements.Add(r.GetString(0));
        }
        foreach (var id in settlements)
            AccountingPoster.ReverseShortageSettlement(conn, tx, id, invoiceNumber, userId, now);
    }

    private static List<SaleShortage> LoadOpenShortages(SqliteConnection conn, SqliteTransaction tx, string? id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT sh.Id, sh.SaleId, s.InvoiceNumber, s.SaleDateUtc, sh.MedicineId, COALESCE(m.Code, ''), m.ArabicName,
                   sh.OpenQuantity, sh.EstimatedUnitCostMinor, s.CashierUserId, COALESCE(u.FullName, '')
            FROM SaleShortages sh
            INNER JOIN Sales s ON s.Id = sh.SaleId
            INNER JOIN Medicines m ON m.Id = sh.MedicineId
            LEFT JOIN Users u ON u.Id = s.CashierUserId
            WHERE sh.OpenQuantity > 0 AND (@Id IS NULL OR sh.Id = @Id)
            ORDER BY sh.CreatedAtUtc, sh.rowid;
            """;
        cmd.Parameters.AddWithValue("@Id", (object?)id ?? DBNull.Value);
        var list = new List<SaleShortage>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SaleShortage
            {
                Id = r.GetString(0),
                SaleId = r.GetString(1),
                InvoiceNumber = r.GetString(2),
                SaleDateUtc = r.GetString(3),
                MedicineId = r.GetString(4),
                MedicineCode = r.GetString(5),
                MedicineArabicName = r.GetString(6),
                OpenQuantity = r.GetInt32(7),
                EstimatedUnitCostMinor = r.GetInt64(8),
                CashierUserId = r.GetString(9),
                CashierFullName = r.GetString(10)
            });
        return list;
    }

    private static (string BatchNumber, int Remaining, long UnitCostMinor) LoadShortageBatch(
        SqliteConnection conn, SqliteTransaction tx, string batchId, SaleShortage shortage)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT BatchNumber, QuantityRemaining, UnitCostMinor FROM MedicineBatches
            WHERE Id = @Id AND MedicineId = @MedicineId AND ExpiryDate >= @SaleDay;
            """;
        cmd.Parameters.AddWithValue("@Id", batchId ?? "");
        cmd.Parameters.AddWithValue("@MedicineId", shortage.MedicineId);
        cmd.Parameters.AddWithValue("@SaleDay", LocalDay(shortage.SaleDateUtc));
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            throw new ArgumentException(SaleShortageRules.BatchMessage);
        return (r.GetString(0), r.GetInt32(1), r.GetInt64(2));
    }

    /// <summary>
    /// The line takes the batch and its cost. A part of the quantity becomes a line of its own, as when a sale
    /// takes from two batches, and the rest keeps waiting on the original line.
    /// </summary>
    private static void AttachBatchToSaleItem(
        SqliteConnection conn, SqliteTransaction tx, string shortageId, string batchId, long unitCostMinor, int quantity, bool whole)
    {
        if (whole)
        {
            ExecuteShortage(conn, tx, """
                UPDATE SaleItems SET BatchId = @BatchId, UnitCostMinor = @Cost
                WHERE Id = (SELECT SaleItemId FROM SaleShortages WHERE Id = @Id);
                """,
                ("@BatchId", batchId), ("@Cost", unitCostMinor), ("@Id", shortageId));
            return;
        }

        // Integer division floors the new line's share, and the original line keeps the remainder: the total never changes.
        ExecuteShortage(conn, tx, """
            INSERT INTO SaleItems (
                Id, SaleId, MedicineId, BatchId, Quantity, UnitPriceMinor, UnitCostMinor, LineTotalMinor,
                PackagingUnitNameAr, PackagingQty, PackagingFactor)
            SELECT @NewId, SaleId, MedicineId, @BatchId, @Qty, UnitPriceMinor, @Cost, LineTotalMinor * @Qty / Quantity,
                   PackagingUnitNameAr, NULL, PackagingFactor
            FROM SaleItems WHERE Id = (SELECT SaleItemId FROM SaleShortages WHERE Id = @Id);
            UPDATE SaleItems
            SET LineTotalMinor = LineTotalMinor - LineTotalMinor * @Qty / Quantity, Quantity = Quantity - @Qty
            WHERE Id = (SELECT SaleItemId FROM SaleShortages WHERE Id = @Id);
            """,
            ("@NewId", Guid.NewGuid().ToString("D")), ("@BatchId", batchId), ("@Qty", quantity), ("@Cost", unitCostMinor), ("@Id", shortageId));
    }

    /// <summary>Units returned before the settlement were put back at the estimated cost; reports subtract them from the line's real cost.</summary>
    private static void CorrectReturnedCost(SqliteConnection conn, SqliteTransaction tx, string shortageId, long unitCostMinor) =>
        ExecuteShortage(conn, tx, """
            UPDATE SaleReturnItems SET UnitCostMinor = @Cost
            WHERE SaleItemId = (SELECT SaleItemId FROM SaleShortages WHERE Id = @Id);
            UPDATE QuickSaleReturnItems SET UnitCostMinor = @Cost
            WHERE Id IN (SELECT QuickSaleReturnItemId FROM QuickSaleReturnAllocations
                         WHERE SaleItemId = (SELECT SaleItemId FROM SaleShortages WHERE Id = @Id));
            UPDATE QuickSaleReturnAllocations SET UnitCostMinor = @Cost
            WHERE SaleItemId = (SELECT SaleItemId FROM SaleShortages WHERE Id = @Id);
            """,
            ("@Cost", unitCostMinor), ("@Id", shortageId));

    private static string LocalDay(string utcIso) =>
        UtcClock.ParseUtc(utcIso).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int ExecuteShortage(
        SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteNonQuery();
    }
}
