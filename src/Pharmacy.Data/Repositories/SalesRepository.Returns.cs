using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class SalesRepository
{
    public const string ReturnClientRequestRequiredMessage = "أدخل معرف طلب المرتجع.";
    public const string ReturnReasonRequiredMessage = "أدخل سبب المرتجع.";
    public const string ReturnVoidedInvoiceMessage = "لا يمكن إرجاع أصناف من فاتورة ملغاة.";
    public const string ReturnNotCompletedMessage = "لا يمكن إرجاع أصناف إلا من فاتورة مكتملة.";
    public const string ReturnMissingBatchMessage = "لا يمكن إرجاع هذا الصنف لأن التشغيلية الأصلية لم تعد موجودة.";
    public const string ReturnDebtWithoutCustomerMessage = "لا يمكن إلغاء دين فاتورة بلا عميل.";

    /// <summary>
    /// Test-only fault injected after the return document is staged and before commit.
    /// Production leaves this null. Values: stock, activity, outbox, journal.
    /// </summary>
    public static string? ReturnPostingFaultForTests
    {
        get => ReturnFault.Value;
        set => ReturnFault.Value = value;
    }

    // Scoped to the calling flow so a fault injected by one test cannot break returns posted by tests running in parallel.
    private static readonly AsyncLocal<string?> ReturnFault = new();

    public SaleReturnRecord PostSaleReturn(SaleReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SaleId))
            throw new InvalidOperationException(SaleVoidRules.NotFoundMessage);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(ReturnClientRequestRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException(ReturnReasonRequiredMessage);
        if (request.Lines.Count == 0)
            throw new ArgumentException(SaleReturnRules.QuantityRequiredMessage);

        var clientRequestId = request.ClientRequestId.Trim();
        var reason = request.Reason.Trim();

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.SaleReturn);
            var existingId = FindReturnIdByClientRequest(conn, tx, clientRequestId);
            if (existingId is not null)
                return LoadReturnInTx(conn, tx, existingId)!;

            var header = LoadReturnableSale(conn, tx, request.SaleId.Trim());
            var lines = LoadReturnLines(conn, tx, header.SaleId);
            var (priorDebt, priorRefund) = LoadPriorReturnMoney(conn, tx, header.SaleId);

            var calculation = SaleReturnRules.Calculate(
                new SaleReturnInvoiceState
                {
                    NetTotalMinor = header.NetTotalMinor,
                    PaidAmountMinor = header.PaidAmountMinor,
                    PreviouslyCancelledDebtMinor = priorDebt,
                    PreviouslyRefundedMinor = priorRefund,
                    Lines = lines.Select(line => new SaleReturnLineState
                    {
                        SaleItemId = line.SaleItemId,
                        SoldQuantity = line.SoldQuantity,
                        LineTotalMinor = line.LineTotalMinor,
                        UnitCostMinor = line.UnitCostMinor,
                        PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
                        PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor,
                        BatchExpired = line.BatchExpired
                    }).ToList()
                },
                request.Lines,
                request.RefundMethod);

            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(now).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"SaleReturn_{year}");
            var returnId = Guid.NewGuid().ToString("D");
            var returnNumber = $"RET-{deviceCode}-{year}-{seq:D6}";
            var linesById = lines.ToDictionary(line => line.SaleItemId, StringComparer.Ordinal);
            var items = new List<SaleReturnRecordItem>();

            foreach (var portion in calculation.Portions)
            {
                var line = linesById[portion.SaleItemId];
                if (line.BatchMissing)
                    throw new InvalidOperationException(ReturnMissingBatchMessage);
                items.Add(new SaleReturnRecordItem
                {
                    Id = Guid.NewGuid().ToString("D"),
                    SaleReturnId = returnId,
                    SaleItemId = portion.SaleItemId,
                    Quantity = portion.Quantity,
                    ValueMinor = portion.ValueMinor,
                    Disposition = portion.Disposition,
                    WriteOffReason = portion.WriteOffReason,
                    MedicineId = line.MedicineId,
                    MedicineArabicName = line.MedicineArabicName,
                    BatchId = line.BatchId,
                    BatchNumber = line.BatchNumber,
                    ExpiryDate = line.ExpiryDate,
                    UnitCostMinor = portion.UnitCostMinor
                });
            }

            var resolved = FinancialAccountPaymentResolver.ResolveRefund(
                conn, tx, calculation.RefundMethod, request.FinancialAccountId, calculation.RefundMinor, outgoing: true, request.RefundForeignMinor,
                actor.Id, shiftRefund: true);
            SaleRateStore.RequireRefund(conn, tx, resolved?.CurrencyCode, calculation.RefundMinor, request.RefundForeignMinor);
            var record = new SaleReturnRecord
            {
                Id = returnId,
                SaleId = header.SaleId,
                ReturnNumber = returnNumber,
                ClientRequestId = clientRequestId,
                ReturnDateUtc = now,
                CreatedAtUtc = now,
                RecordedByUserId = actor.Id,
                ReturnReason = reason,
                MerchandiseValueMinor = calculation.MerchandiseValueMinor,
                DebtCancelledMinor = calculation.DebtReliefMinor,
                RefundMinor = calculation.RefundMinor,
                RefundCurrencyCode = resolved?.CurrencyCode,
                RefundForeignMinor = resolved?.CurrencyCode is null ? null : request.RefundForeignMinor,
                RefundMethod = calculation.RefundMethod,
                FinancialAccountId = resolved?.FinancialAccountId,
                LedgerAccountCode = resolved?.AccountCode,
                Items = items
            };

            InsertReturn(conn, tx, record);
            ThrowIfReturnFault("stock");

            var movements = new List<StockMovement>();
            long costRounding = 0;
            foreach (var item in items)
                costRounding += ApplyReturnStock(conn, tx, pharmacyId, deviceId, record, item, now, movements);

            if (record.DebtCancelledMinor > 0)
            {
                if (header.CustomerId is null)
                    throw new InvalidOperationException(ReturnDebtWithoutCustomerMessage);
                AdjustCustomerBalance(conn, tx, header.CustomerId, -record.DebtCancelledMinor, now);
                RefreshSalePaymentStatus(conn, tx, header.SaleId);
            }

            ThrowIfReturnFault("activity");
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.SaleReturnRecorded,
                $"مرتجع {record.ReturnNumber} للفاتورة {header.InvoiceNumber}: {reason}");

            ThrowIfReturnFault("outbox");
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.SaleReturn, record.Id, SyncOperations.Append, new
            {
                Return = record,
                StockMovements = movements
            });

            AccountingPoster.PostSaleReturn(conn, tx, record, header.CustomerId, costRounding);
            ThrowIfReturnFault("journal");
            FinancialAccountLabelLookup.Apply(conn, tx, record);
            return record;
        });
    }

    private static void ThrowIfReturnFault(string point)
    {
        if (string.Equals(ReturnPostingFaultForTests, point, StringComparison.Ordinal))
            throw new InvalidOperationException("تعذر إكمال المرتجع. تم التراجع عن العملية.");
    }

    private sealed class ReturnableSale
    {
        public string SaleId { get; init; } = string.Empty;
        public string InvoiceNumber { get; init; } = string.Empty;
        public string? CustomerId { get; init; }
        public long NetTotalMinor { get; init; }
        public long PaidAmountMinor { get; init; }
    }

    private sealed class ReturnLineRow
    {
        public string SaleItemId { get; init; } = string.Empty;
        public string MedicineId { get; init; } = string.Empty;
        public string MedicineArabicName { get; init; } = string.Empty;
        public string? BatchId { get; init; }
        public string? BatchNumber { get; init; }
        public string? ExpiryDate { get; init; }
        public int SoldQuantity { get; init; }
        public long LineTotalMinor { get; init; }
        public long UnitCostMinor { get; init; }
        public int PreviouslyReturnedQuantity { get; set; }
        public long PreviouslyReturnedValueMinor { get; set; }
        public bool BatchExpired { get; init; }
        public bool BatchMissing { get; init; }
    }

    private static ReturnableSale LoadReturnableSale(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, InvoiceNumber, CustomerId, NetTotalMinor, PaidAmountMinor, Status
            FROM Sales WHERE Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException(SaleVoidRules.NotFoundMessage);
        var status = reader.GetString(5);
        if (status == SaleStatuses.Voided)
            throw new InvalidOperationException(ReturnVoidedInvoiceMessage);
        if (status != SaleStatuses.Completed)
            throw new InvalidOperationException(ReturnNotCompletedMessage);
        return new ReturnableSale
        {
            SaleId = reader.GetString(0),
            InvoiceNumber = reader.GetString(1),
            CustomerId = reader.IsDBNull(2) ? null : reader.GetString(2),
            NetTotalMinor = reader.GetInt64(3),
            PaidAmountMinor = reader.GetInt64(4)
        };
    }

    private static List<ReturnLineRow> LoadReturnLines(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var lines = new List<ReturnLineRow>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                SELECT si.Id, si.MedicineId, m.ArabicName, si.BatchId, b.BatchNumber, b.ExpiryDate,
                       si.Quantity, si.LineTotalMinor, si.UnitCostMinor, b.Id, {OpenShortageSql("si.Id")}
                FROM SaleItems si
                INNER JOIN Medicines m ON m.Id = si.MedicineId
                LEFT JOIN MedicineBatches b ON b.Id = si.BatchId
                WHERE si.SaleId = @SaleId
                ORDER BY si.rowid;
                """;
            cmd.Parameters.AddWithValue("@SaleId", saleId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var batchId = reader.IsDBNull(3) ? null : reader.GetString(3);
                var batchFound = !reader.IsDBNull(9);
                var expiry = reader.IsDBNull(5) ? null : reader.GetString(5);
                lines.Add(new ReturnLineRow
                {
                    SaleItemId = reader.GetString(0),
                    MedicineId = reader.GetString(1),
                    MedicineArabicName = reader.GetString(2),
                    BatchId = batchId,
                    BatchNumber = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ExpiryDate = expiry,
                    SoldQuantity = reader.GetInt32(6),
                    LineTotalMinor = reader.GetInt64(7),
                    UnitCostMinor = reader.GetInt64(8),
                    BatchMissing = !batchFound && (batchId is not null || reader.GetInt32(10) == 0),
                    BatchExpired = batchFound && expiry is not null
                        && string.CompareOrdinal(expiry, today) < 0
                });
            }
        }

        using var prior = conn.CreateCommand();
        prior.Transaction = tx;
        prior.CommandText = """
            SELECT SaleItemId, COALESCE(SUM(Quantity), 0), COALESCE(SUM(ValueMinor), 0)
            FROM (
                SELECT i.SaleItemId, i.Quantity, i.ValueMinor
                FROM SaleReturnItems i
                INNER JOIN SaleReturns r ON r.Id = i.SaleReturnId
                WHERE r.SaleId = @SaleId
                UNION ALL
                SELECT a.SaleItemId, a.Quantity, a.ValueMinor
                FROM QuickSaleReturnAllocations a
                WHERE a.SaleId = @SaleId
            )
            GROUP BY SaleItemId;
            """;
        prior.Parameters.AddWithValue("@SaleId", saleId);
        using var priorReader = prior.ExecuteReader();
        var byId = lines.ToDictionary(line => line.SaleItemId, StringComparer.Ordinal);
        while (priorReader.Read())
        {
            if (!byId.TryGetValue(priorReader.GetString(0), out var line))
                continue;
            line.PreviouslyReturnedQuantity = priorReader.GetInt32(1);
            line.PreviouslyReturnedValueMinor = priorReader.GetInt64(2);
        }

        return lines;
    }

    private static (long Debt, long Refund) LoadPriorReturnMoney(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT {SaleDebtCancelledSql("@SaleId")}, {SaleRefundedSql("@SaleId")};
            """;
        cmd.Parameters.AddWithValue("@SaleId", saleId);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static void InsertReturn(SqliteConnection conn, SqliteTransaction tx, SaleReturnRecord record)
    {
        using (var header = conn.CreateCommand())
        {
            header.Transaction = tx;
            header.CommandText = """
                INSERT INTO SaleReturns (
                    Id, SaleId, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc,
                    RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor,
                    RefundMinor, RefundMethod, FinancialAccountId, RefundCurrencyCode, RefundForeignMinor)
                VALUES (
                    @Id, @SaleId, @ReturnNumber, @ClientRequestId, @ReturnDateUtc, @CreatedAtUtc,
                    @UserId, @Reason, @Merchandise, @Debt, @Refund, @Method, @FinancialAccountId, @RefundCurrency, @RefundForeign);
                """;
            header.Parameters.AddWithValue("@RefundCurrency", (object?)record.RefundCurrencyCode ?? DBNull.Value);
            header.Parameters.AddWithValue("@RefundForeign", (object?)record.RefundForeignMinor ?? DBNull.Value);
            header.Parameters.AddWithValue("@Id", record.Id);
            header.Parameters.AddWithValue("@SaleId", record.SaleId);
            header.Parameters.AddWithValue("@ReturnNumber", record.ReturnNumber);
            header.Parameters.AddWithValue("@ClientRequestId", (object?)record.ClientRequestId ?? DBNull.Value);
            header.Parameters.AddWithValue("@ReturnDateUtc", record.ReturnDateUtc);
            header.Parameters.AddWithValue("@CreatedAtUtc", record.CreatedAtUtc);
            header.Parameters.AddWithValue("@UserId", record.RecordedByUserId);
            header.Parameters.AddWithValue("@Reason", record.ReturnReason);
            header.Parameters.AddWithValue("@Merchandise", record.MerchandiseValueMinor);
            header.Parameters.AddWithValue("@Debt", record.DebtCancelledMinor);
            header.Parameters.AddWithValue("@Refund", record.RefundMinor);
            header.Parameters.AddWithValue("@Method", (object?)record.RefundMethod ?? DBNull.Value);
            header.Parameters.AddWithValue("@FinancialAccountId", (object?)record.FinancialAccountId ?? DBNull.Value);
            header.ExecuteNonQuery();
        }

        foreach (var item in record.Items)
        {
            using var line = conn.CreateCommand();
            line.Transaction = tx;
            line.CommandText = """
                INSERT INTO SaleReturnItems (
                    Id, SaleReturnId, SaleItemId, Quantity, ValueMinor, Disposition, WriteOffReason,
                    MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor)
                VALUES (
                    @Id, @ReturnId, @SaleItemId, @Quantity, @Value, @Disposition, @Reason,
                    @MedicineId, @MedicineName, @BatchId, @BatchNumber, @Expiry, @Cost);
                """;
            line.Parameters.AddWithValue("@Id", item.Id);
            line.Parameters.AddWithValue("@ReturnId", item.SaleReturnId);
            line.Parameters.AddWithValue("@SaleItemId", item.SaleItemId);
            line.Parameters.AddWithValue("@Quantity", item.Quantity);
            line.Parameters.AddWithValue("@Value", item.ValueMinor);
            line.Parameters.AddWithValue("@Disposition", item.Disposition);
            line.Parameters.AddWithValue("@Reason", (object?)item.WriteOffReason ?? DBNull.Value);
            line.Parameters.AddWithValue("@MedicineId", item.MedicineId);
            line.Parameters.AddWithValue("@MedicineName", item.MedicineArabicName);
            line.Parameters.AddWithValue("@BatchId", (object?)item.BatchId ?? DBNull.Value);
            line.Parameters.AddWithValue("@BatchNumber", (object?)item.BatchNumber ?? DBNull.Value);
            line.Parameters.AddWithValue("@Expiry", (object?)item.ExpiryDate ?? DBNull.Value);
            line.Parameters.AddWithValue("@Cost", item.UnitCostMinor);
            line.ExecuteNonQuery();
        }
    }

    /// <returns>What the batch cost rounds away (see <see cref="AddBatchQuantity"/>).</returns>
    private static long ApplyReturnStock(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        SaleReturnRecord record,
        SaleReturnRecordItem item,
        string now,
        List<StockMovement> movements)
    {
        if (item.BatchId is not { } batchId)
        {
            // Never deducted: units put back on the shelf shrink the shortage, damaged ones leave it as it is.
            if (item.Disposition == SaleReturnDispositions.Resellable)
                ReturnToShortage(conn, tx, item.SaleItemId, item.Quantity, ReturnMissingBatchMessage);
            return 0;
        }

        if (item.Disposition == SaleReturnDispositions.Resellable)
        {
            var rounding = AddBatchQuantity(conn, tx, batchId, item.Quantity, now, item.UnitCostMinor);
            movements.Add(WriteReturnMovement(conn, tx, pharmacyId, deviceId, record, item, batchId, item.Quantity, StockMovementTypes.SaleReturnIn, now));
            return rounding;
        }

        AddBatchQuantity(conn, tx, batchId, item.Quantity, now);
        movements.Add(WriteReturnMovement(conn, tx, pharmacyId, deviceId, record, item, batchId, item.Quantity, StockMovementTypes.SaleReturnIn, now));
        RemoveBatchQuantity(conn, tx, batchId, item.Quantity, now);
        movements.Add(WriteReturnMovement(conn, tx, pharmacyId, deviceId, record, item, batchId, -item.Quantity, StockMovementTypes.SaleReturnWriteOff, now));
        return 0;
    }

    /// <param name="unitCostMinor">
    /// Cost the units were sold at, when they stay in stock: the batch may have been averaged with a later purchase since.
    /// Null keeps the batch cost.
    /// </param>
    /// <returns>Value the averaged batch cost cannot carry; the caller posts it with the document.</returns>
    private static long AddBatchQuantity(
        SqliteConnection conn, SqliteTransaction tx, string batchId, int quantity, string now, long? unitCostMinor = null,
        string missingMessage = ReturnMissingBatchMessage)
    {
        long cost, rounding = 0;
        using (var current = conn.CreateCommand())
        {
            current.Transaction = tx;
            current.CommandText = "SELECT QuantityRemaining, UnitCostMinor FROM MedicineBatches WHERE Id = @Id;";
            current.Parameters.AddWithValue("@Id", batchId);
            using var r = current.ExecuteReader();
            if (!r.Read())
                throw new InvalidOperationException(missingMessage);
            cost = r.GetInt64(1);
            if (unitCostMinor is { } added)
                (cost, rounding) = PurchaseReceivingRules.MergedCost(r.GetInt32(0), cost, quantity, added);
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE MedicineBatches
            SET QuantityRemaining = QuantityRemaining + @Qty,
                UnitCostMinor = @Cost,
                RowVersion = RowVersion + 1,
                UpdatedAtUtc = @Now
            WHERE Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Qty", quantity);
        cmd.Parameters.AddWithValue("@Cost", cost);
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.Parameters.AddWithValue("@Id", batchId);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException(missingMessage);
        return rounding;
    }

    private static void RemoveBatchQuantity(SqliteConnection conn, SqliteTransaction tx, string batchId, int quantity, string now)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE MedicineBatches
            SET QuantityRemaining = QuantityRemaining - @Qty,
                RowVersion = RowVersion + 1,
                UpdatedAtUtc = @Now
            WHERE Id = @Id
              AND QuantityRemaining >= @Qty;
            """;
        cmd.Parameters.AddWithValue("@Qty", quantity);
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.Parameters.AddWithValue("@Id", batchId);
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException(ReturnMissingBatchMessage);
    }

    private static StockMovement WriteReturnMovement(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        SaleReturnRecord record,
        SaleReturnRecordItem item,
        string batchId,
        int delta,
        string movementType,
        string now)
    {
        var movement = new StockMovement
        {
            Id = Guid.NewGuid().ToString("D"),
            PharmacyId = pharmacyId,
            DeviceId = deviceId,
            MedicineId = item.MedicineId,
            BatchId = batchId,
            MovementType = movementType,
            QuantityDelta = delta,
            UnitCostMinor = item.UnitCostMinor,
            ReferenceType = "SaleReturn",
            ReferenceId = record.Id,
            Notes = item.WriteOffReason,
            OccurredAtUtc = now
        };
        StockLedger.Insert(conn, tx, movement);
        return movement;
    }

    private static void ApplyReturnDebt(SqliteConnection conn, string customerId, List<Sale> sales)
    {
        if (sales.Count == 0)
            return;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT SaleId, COALESCE(SUM(Debt), 0)
            FROM (
                SELECT r.SaleId, r.DebtCancelledMinor AS Debt
                FROM SaleReturns r
                INNER JOIN Sales s ON s.Id = r.SaleId
                WHERE s.CustomerId = @CustomerId
                UNION ALL
                SELECT q.SaleId, q.DebtCancelledMinor AS Debt
                FROM QuickSaleReturnSales q
                INNER JOIN Sales s ON s.Id = q.SaleId
                WHERE s.CustomerId = @CustomerId
            )
            GROUP BY SaleId;
            """;
        cmd.Parameters.AddWithValue("@CustomerId", customerId);
        var cancelled = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                cancelled[reader.GetString(0)] = reader.GetInt64(1);
        }

        foreach (var sale in sales)
        {
            if (cancelled.TryGetValue(sale.Id, out var amount))
                sale.ReturnDebtCancelledMinor = amount;
        }
    }

    private static string? FindReturnIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM SaleReturns WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static SaleReturnRecord? LoadReturnInTx(SqliteConnection conn, SqliteTransaction tx, string returnId)
    {
        SaleReturnRecord? record = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT r.Id, r.SaleId, r.ReturnNumber, r.ClientRequestId, r.ReturnDateUtc, r.CreatedAtUtc,
                       r.RecordedByUserId, r.ReturnReason, r.MerchandiseValueMinor, r.DebtCancelledMinor,
                       r.RefundMinor, r.RefundMethod, r.FinancialAccountId, fa.NameAr, fa.IsActive, fa.Code,
                       r.RefundCurrencyCode, r.RefundForeignMinor
                FROM SaleReturns r
                LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
                WHERE r.Id = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", returnId);
            using var headerReader = cmd.ExecuteReader();
            if (!headerReader.Read())
                return null;
            record = new SaleReturnRecord
            {
                Id = headerReader.GetString(0),
                SaleId = headerReader.GetString(1),
                ReturnNumber = headerReader.GetString(2),
                ClientRequestId = headerReader.IsDBNull(3) ? null : headerReader.GetString(3),
                ReturnDateUtc = headerReader.GetString(4),
                CreatedAtUtc = headerReader.GetString(5),
                RecordedByUserId = headerReader.GetString(6),
                ReturnReason = headerReader.GetString(7),
                MerchandiseValueMinor = headerReader.GetInt64(8),
                DebtCancelledMinor = headerReader.GetInt64(9),
                RefundMinor = headerReader.GetInt64(10),
                RefundMethod = headerReader.IsDBNull(11) ? null : headerReader.GetString(11),
                FinancialAccountId = headerReader.IsDBNull(12) ? null : headerReader.GetString(12),
                FinancialAccountNameAr = FinancialAccountLabelLookup.ReadName(headerReader, 13),
                FinancialAccountIsActive = FinancialAccountLabelLookup.ReadIsActive(headerReader, 14),
                FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(headerReader, 15),
                RefundCurrencyCode = headerReader.IsDBNull(16) ? null : headerReader.GetString(16),
                RefundForeignMinor = headerReader.IsDBNull(17) ? null : headerReader.GetInt64(17)
            };
        }

        using var items = conn.CreateCommand();
        items.Transaction = tx;
        items.CommandText = """
            SELECT Id, SaleReturnId, SaleItemId, Quantity, ValueMinor, Disposition, WriteOffReason,
                   MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor
            FROM SaleReturnItems
            WHERE SaleReturnId = @Id
            ORDER BY rowid;
            """;
        items.Parameters.AddWithValue("@Id", returnId);
        using var reader = items.ExecuteReader();
        while (reader.Read())
        {
            record.Items.Add(new SaleReturnRecordItem
            {
                Id = reader.GetString(0),
                SaleReturnId = reader.GetString(1),
                SaleItemId = reader.GetString(2),
                Quantity = reader.GetInt32(3),
                ValueMinor = reader.GetInt64(4),
                Disposition = reader.GetString(5),
                WriteOffReason = reader.IsDBNull(6) ? null : reader.GetString(6),
                MedicineId = reader.GetString(7),
                MedicineArabicName = reader.GetString(8),
                BatchId = reader.IsDBNull(9) ? null : reader.GetString(9),
                BatchNumber = reader.IsDBNull(10) ? null : reader.GetString(10),
                ExpiryDate = reader.IsDBNull(11) ? null : reader.GetString(11),
                UnitCostMinor = reader.GetInt64(12)
            });
        }

        return record;
    }

    public SaleReturnRecord? GetSaleReturn(string returnId)
    {
        if (string.IsNullOrWhiteSpace(returnId))
            return null;
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var record = LoadReturnInTx(conn, tx, returnId.Trim());
        tx.Commit();
        return record;
    }

    /// <summary>
    /// Read model for the return screen. Line order and expiry match <see cref="PostSaleReturn"/>.
    /// </summary>
    public SaleReturnWorkspace? GetSaleReturnWorkspace(string saleId)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            return null;

        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var sale = LoadSaleInTx(conn, tx, saleId.Trim());
        if (sale is null)
        {
            tx.Commit();
            return null;
        }

        var rows = LoadReturnLines(conn, tx, sale.Id);
        var display = LoadLineDisplay(conn, tx, sale.Id);
        var (debt, refund) = LoadPriorReturnMoney(conn, tx, sale.Id);
        var returns = new List<SaleReturnRecord>();
        foreach (var id in ListReturnIds(conn, tx, sale.Id))
        {
            var record = LoadReturnInTx(conn, tx, id);
            if (record is not null)
                returns.Add(record);
        }

        tx.Commit();
        sale.ReturnDebtCancelledMinor = debt;
        return new SaleReturnWorkspace
        {
            Sale = sale,
            PreviouslyCancelledDebtMinor = debt,
            PreviouslyRefundedMinor = refund,
            Returns = returns,
            Lines = rows.Select(row =>
            {
                display.TryGetValue(row.SaleItemId, out var extra);
                return new SaleReturnLineOption
                {
                    SaleItemId = row.SaleItemId,
                    MedicineArabicName = row.MedicineArabicName,
                    BatchNumber = row.BatchNumber,
                    ExpiryDate = row.ExpiryDate,
                    BatchExpired = row.BatchExpired,
                    SoldQuantity = row.SoldQuantity,
                    PreviouslyReturnedQuantity = row.PreviouslyReturnedQuantity,
                    PreviouslyReturnedValueMinor = row.PreviouslyReturnedValueMinor,
                    UnitPriceMinor = extra.UnitPriceMinor,
                    LineTotalMinor = row.LineTotalMinor,
                    UnitCostMinor = row.UnitCostMinor,
                    PackagingUnitNameAr = extra.PackagingUnitNameAr,
                    PackagingQty = extra.PackagingQty,
                    PackagingFactor = extra.PackagingFactor < 1 ? 1 : extra.PackagingFactor
                };
            }).ToList()
        };
    }

    public bool HasPostedReturn(string saleId)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            return false;

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1 FROM SaleReturns WHERE SaleId = @Id
            UNION ALL
            SELECT 1 FROM QuickSaleReturnAllocations WHERE SaleId = @Id
            UNION ALL
            SELECT 1 FROM QuickSaleReturnSales WHERE SaleId = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId.Trim());
        return cmd.ExecuteScalar() is not null;
    }

    private static Dictionary<string, LineDisplay> LoadLineDisplay(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        var map = new Dictionary<string, LineDisplay>(StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, UnitPriceMinor, PackagingUnitNameAr, PackagingQty, PackagingFactor
            FROM SaleItems
            WHERE SaleId = @SaleId;
            """;
        cmd.Parameters.AddWithValue("@SaleId", saleId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = new LineDisplay(
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? 1 : reader.GetInt32(4));
        }

        return map;
    }

    private static List<string> ListReturnIds(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        var ids = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id FROM SaleReturns
            WHERE SaleId = @SaleId
            ORDER BY ReturnDateUtc, rowid;
            """;
        cmd.Parameters.AddWithValue("@SaleId", saleId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetString(0));
        return ids;
    }

    private readonly record struct LineDisplay(
        long UnitPriceMinor,
        string? PackagingUnitNameAr,
        int? PackagingQty,
        int PackagingFactor);
}
