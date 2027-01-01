using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class PurchaseRepository
{
    public const string ReturnClientRequestRequiredMessage = "أدخل معرف طلب المرتجع.";
    public const string ReturnReasonRequiredMessage = "أدخل سبب المرتجع.";
    public const string ReturnPurchaseNotFoundMessage = "فاتورة المشتريات غير موجودة.";
    public const string ReturnNoSupplierMessage = "لا يمكن إرجاع مشتريات غير مرتبطة بمورد.";
    public const string ReturnBatchMissingMessage = "لا يمكن إرجاع هذا الصنف لأن التشغيلة لم تعد موجودة.";
    public const string ReturnFaultMessage = "تعذر إكمال مرتجع المشتريات. تم التراجع عن العملية.";

    /// <summary>Test-only fault before commit. Production leaves this null. Values: stock, activity, outbox.</summary>
    public static string? ReturnPostingFaultForTests { get; set; }

    public PurchaseReturnRecord PostPurchaseReturn(PurchaseReturnRequest request) => _uow.ExecuteImmediate(PrepareReturn(request));

    /// <summary>Validates the request; the result posts it inside the caller's transaction.</summary>
    private static Func<SqliteConnection, SqliteTransaction, PurchaseReturnRecord> PrepareReturn(PurchaseReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.PurchaseId))
            throw new InvalidOperationException(ReturnPurchaseNotFoundMessage);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(ReturnClientRequestRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException(ReturnReasonRequiredMessage);
        if (request.Lines.Count == 0)
            throw new ArgumentException(PurchaseReturnRules.QuantityRequiredMessage);

        var clientRequestId = request.ClientRequestId.Trim();
        var reason = request.Reason.Trim();

        return (conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.PurchaseReturn);
            var existingId = FindPurchaseReturnId(conn, tx, clientRequestId);
            if (existingId is not null)
                return LoadPurchaseReturn(conn, tx, existingId)!;

            var purchase = TryLoadPurchaseHeader(conn, tx, request.PurchaseId.Trim())
                ?? throw new InvalidOperationException(ReturnPurchaseNotFoundMessage);
            if (string.IsNullOrWhiteSpace(purchase.SupplierId))
                throw new InvalidOperationException(ReturnNoSupplierMessage);

            var lines = LoadReturnLines(conn, tx, purchase.Id);
            var prior = LoadPriorReturnMoney(conn, tx, purchase.Id);
            var calculation = PurchaseReturnRules.Calculate(
                new PurchaseReturnInvoiceState
                {
                    NetTotalMinor = purchase.TotalCostMinor,
                    PaidAmountMinor = purchase.PaidAmountMinor,
                    PreviouslyCancelledDebtMinor = prior.Debt,
                    PreviouslyRefundedMinor = prior.Refund,
                    Lines = lines.Select(line => line.State).ToList()
                },
                request.Lines,
                request.RefundMethod);

            var returnId = Guid.NewGuid().ToString("D");
            var now = UtcClock.NowIso();
            var year = UtcClock.ParseUtc(now).Year;
            var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"PurchaseReturn_{year}");
            var items = new List<PurchaseReturnRecordItem>();
            foreach (var portion in calculation.Portions)
            {
                var line = lines.Single(item => item.State.PurchaseItemId == portion.PurchaseItemId);
                items.Add(new PurchaseReturnRecordItem
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PurchaseReturnId = returnId,
                    PurchaseItemId = portion.PurchaseItemId,
                    Quantity = portion.Quantity + portion.FreeQuantity,
                    FreeQuantity = portion.FreeQuantity,
                    ValueMinor = portion.ValueMinor,
                    MedicineId = line.MedicineId,
                    MedicineArabicName = line.MedicineArabicName,
                    BatchId = line.BatchId,
                    BatchNumber = line.BatchNumber,
                    ExpiryDate = line.ExpiryDate,
                    UnitCostMinor = portion.UnitCostMinor
                });
            }

            // Kept by the supplier: no account moves, and the credit stays in the currency of the invoice.
            var kept = calculation.RefundMethod == PaymentMethods.SupplierCredit;
            var keptForeign = kept && purchase.IsForeign ? PurchaseCorrectionRules.NativeRefund(purchase, calculation.RefundMinor) : (long?)null;
            if (keptForeign <= 0)
                throw new ArgumentException(ExchangeRules.TooSmallMessage);
            var resolved = kept ? null : FinancialAccountPaymentResolver.ResolveRefund(
                conn, tx, calculation.RefundMethod, request.FinancialAccountId, calculation.RefundMinor, outgoing: false, request.RefundForeignMinor);
            var record = new PurchaseReturnRecord
            {
                Id = returnId,
                PurchaseId = purchase.Id,
                ReturnNumber = $"PRT-{deviceCode}-{year}-{seq:D6}",
                ClientRequestId = clientRequestId,
                ReturnDateUtc = now,
                CreatedAtUtc = now,
                RecordedByUserId = actor.Id,
                ReturnReason = reason,
                MerchandiseValueMinor = calculation.MerchandiseValueMinor,
                DebtCancelledMinor = calculation.DebtReliefMinor,
                ForeignDebtCancelledMinor = purchase.IsForeign
                    ? ExchangeRules.ForeignShare(
                        purchase.TotalCostMinor - purchase.PaidAmountMinor - prior.Debt, purchase.NativeRemainingMinor, calculation.DebtReliefMinor)
                    : 0,
                RefundMinor = calculation.RefundMinor,
                RefundCurrencyCode = kept ? purchase.CurrencyCode : resolved?.CurrencyCode,
                RefundForeignMinor = kept ? keptForeign : resolved?.CurrencyCode is null ? null : request.RefundForeignMinor,
                RefundMethod = calculation.RefundMethod,
                FinancialAccountId = resolved?.FinancialAccountId,
                LedgerAccountCode = resolved?.AccountCode,
                RecordedByCode = actor.Code,
                RecordedByFullName = actor.FullName,
                Items = items
            };

            InsertPurchaseReturn(conn, tx, record);
            ThrowIfPurchaseReturnFault("stock");
            foreach (var item in items)
                ApplyPurchaseReturnStock(conn, tx, purchase.PharmacyId, purchase.DeviceId, record, item, now);
            if (record.DebtCancelledMinor > 0)
                AdjustSupplierBalance(conn, tx, purchase.SupplierId, -record.DebtCancelledMinor, now);

            ThrowIfPurchaseReturnFault("activity");
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.PurchaseReturnRecorded,
                $"مرتجع مشتريات {record.ReturnNumber} للفاتورة {purchase.InvoiceNumber}: {reason}");

            ThrowIfPurchaseReturnFault("outbox");
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.PurchaseReturn, record.Id, SyncOperations.Append, record);
            AccountingPoster.PostPurchaseReturn(conn, tx, record, purchase.SupplierId);
            if (kept)
            {
                AddReturnCredit(conn, tx, record, purchase);
                if (request.ReceivedNow is { } receivedNow)
                {
                    receivedNow.SupplierId = purchase.SupplierId;
                    receivedNow.CurrencyCode = purchase.CurrencyCode;
                    receivedNow.RecordedByUserId = actor.Id;
                    receivedNow.ClientRequestId = SupplierCreditRules.ReceiptRequestId(clientRequestId);
                    receivedNow.Notes ??= $"مستلم عند المرتجع {record.ReturnNumber}";
                    if (receivedNow.AmountMinor > (keptForeign ?? record.RefundMinor))
                        throw new ArgumentException(PurchaseReturnRules.RefundExceedsPaidMessage);
                    record.ReceivedNowMinor = -PostCreditReceipt(conn, tx, receivedNow).NativeMinor;
                }
            }
            FinancialAccountLabelLookup.Apply(conn, tx, record);
            return record;
        };
    }

    public PurchaseReturnRecord? GetPurchaseReturn(string returnId)
    {
        if (string.IsNullOrWhiteSpace(returnId))
            return null;
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var record = LoadPurchaseReturn(conn, tx, returnId.Trim());
        tx.Commit();
        return record;
    }

    public PurchaseReturnWorkspace? GetPurchaseReturnWorkspace(string purchaseId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var workspace = LoadReturnWorkspace(conn, tx, purchaseId);
        tx.Commit();
        return workspace;
    }

    private static PurchaseReturnWorkspace? LoadReturnWorkspace(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        var purchase = TryLoadPurchaseHeader(conn, tx, purchaseId);
        if (purchase is null) return null;
        purchase.Items = LoadItems(conn, tx, purchase.Id);
        var prior = LoadPriorReturnMoney(conn, tx, purchase.Id);
        purchase.ReturnDebtCancelledMinor = prior.Debt;
        var lines = LoadReturnLines(conn, tx, purchase.Id);
        var returns = ListPurchaseReturns(conn, tx, purchase.Id);
        return new PurchaseReturnWorkspace
        {
            Purchase = purchase,
            Lines = lines.Select(line => new PurchaseReturnLineOption
            {
                PurchaseItemId = line.State.PurchaseItemId,
                MedicineArabicName = line.MedicineArabicName,
                BatchId = line.BatchId,
                BatchNumber = line.BatchNumber,
                ExpiryDate = line.ExpiryDate,
                PurchasedQuantity = line.State.PurchasedQuantity,
                FreeQuantity = line.State.FreeQuantity,
                PreviouslyReturnedQuantity = line.State.PreviouslyReturnedQuantity,
                PreviouslyReturnedFreeQuantity = line.State.PreviouslyReturnedFreeQuantity,
                PreviouslyReturnedValueMinor = line.State.PreviouslyReturnedValueMinor,
                ReturnableQuantity = line.State.ProvenanceEstablished
                    ? Math.Min(
                        line.State.PurchasedQuantity - line.State.PreviouslyReturnedQuantity
                            + line.State.FreeQuantity - line.State.PreviouslyReturnedFreeQuantity,
                        line.State.BatchQuantityRemaining)
                    : 0,
                ProvenanceEstablished = line.State.ProvenanceEstablished,
                UnitCostMinor = line.State.UnitCostMinor,
                LineTotalMinor = line.State.LineTotalMinor
            }).ToList(),
            Returns = returns,
            CreditPaidMinor = LoadCreditPaid(conn, tx, purchase.Id)
        };
    }

    private static void ThrowIfPurchaseReturnFault(string point)
    {
        if (string.Equals(ReturnPostingFaultForTests, point, StringComparison.Ordinal))
            throw new InvalidOperationException(ReturnFaultMessage);
    }

    private static void ApplyPurchaseReturnStock(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        PurchaseReturnRecord record,
        PurchaseReturnRecordItem item,
        string now)
    {
        if (string.IsNullOrWhiteSpace(item.BatchId))
            throw new InvalidOperationException(ReturnBatchMissingMessage);

        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = """
            UPDATE MedicineBatches
            SET QuantityRemaining = QuantityRemaining - @Qty,
                RowVersion = RowVersion + 1,
                UpdatedAtUtc = @Now
            WHERE Id = @Id AND QuantityRemaining >= @Qty;
            """;
        upd.Parameters.AddWithValue("@Qty", item.Quantity);
        upd.Parameters.AddWithValue("@Now", now);
        upd.Parameters.AddWithValue("@Id", item.BatchId);
        if (upd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException(PurchaseReturnRules.ExceedsReturnableMessage);

        foreach (var (type, quantity, note) in new[]
                 {
                     (StockMovementTypes.PurchaseReturnOut, item.PurchasedQuantity, $"مرتجع مشتريات {record.ReturnNumber}"),
                     (StockMovementTypes.PurchaseBonusReturnOut, item.FreeQuantity, $"بضاعة مجانية - مرتجع مشتريات {record.ReturnNumber}")
                 })
        {
            // A zero quantity writes no row.
            StockLedger.Insert(conn, tx, new StockMovement
            {
                Id = Guid.NewGuid().ToString("D"),
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                MedicineId = item.MedicineId,
                BatchId = item.BatchId,
                MovementType = type,
                QuantityDelta = -quantity,
                UnitCostMinor = item.UnitCostMinor,
                ReferenceType = "PurchaseReturn",
                ReferenceId = record.Id,
                Notes = note,
                OccurredAtUtc = now
            });
        }
    }

    private sealed class ReturnLineRow
    {
        public PurchaseReturnLineState State { get; init; } = new();
        public string MedicineId { get; init; } = string.Empty;
        public string MedicineArabicName { get; init; } = string.Empty;
        public string? BatchId { get; init; }
        public string? BatchNumber { get; init; }
        public string? ExpiryDate { get; init; }
    }

    private static List<ReturnLineRow> LoadReturnLines(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        var prior = new Dictionary<string, (int Qty, int Free, long Value)>(StringComparer.Ordinal);
        using (var priorCmd = conn.CreateCommand())
        {
            priorCmd.Transaction = tx;
            priorCmd.CommandText = """
                SELECT i.PurchaseItemId, COALESCE(SUM(i.Quantity - i.FreeQuantity), 0), COALESCE(SUM(i.ValueMinor), 0),
                       COALESCE(SUM(i.FreeQuantity), 0)
                FROM PurchaseReturnItems i
                INNER JOIN PurchaseReturns r ON r.Id = i.PurchaseReturnId
                WHERE r.PurchaseId = @PurchaseId
                GROUP BY i.PurchaseItemId;
                """;
            priorCmd.Parameters.AddWithValue("@PurchaseId", purchaseId);
            using var reader = priorCmd.ExecuteReader();
            while (reader.Read())
                prior[reader.GetString(0)] = (reader.GetInt32(1), reader.GetInt32(3), reader.GetInt64(2));
        }

        var pending = new List<(string Id, string MedicineId, string Name, string? BatchId, string? BatchNumber, string? Expiry, int Qty, long Cost, long LineTotal, int BatchQty, int ReturnedQty, long ReturnedValue, int Free, int ReturnedFree)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT pi.Id, pi.MedicineId, m.ArabicName, pi.BatchId, pi.BatchNumber, pi.ExpiryDate,
                       pi.Quantity - pi.FreeQuantity, pi.UnitCostMinor, pi.LineTotalMinor,
                       b.QuantityRemaining, pi.FreeQuantity
                FROM PurchaseItems pi
                INNER JOIN Medicines m ON m.Id = pi.MedicineId
                LEFT JOIN MedicineBatches b ON b.Id = pi.BatchId
                WHERE pi.PurchaseId = @PurchaseId
                ORDER BY pi.rowid ASC;
                """;
            cmd.Parameters.AddWithValue("@PurchaseId", purchaseId);
            using var lineReader = cmd.ExecuteReader();
            while (lineReader.Read())
            {
                var id = lineReader.GetString(0);
                prior.TryGetValue(id, out var returned);
                pending.Add((
                    id,
                    lineReader.GetString(1),
                    lineReader.GetString(2),
                    lineReader.IsDBNull(3) ? null : lineReader.GetString(3),
                    lineReader.IsDBNull(4) ? null : lineReader.GetString(4),
                    lineReader.IsDBNull(5) ? null : lineReader.GetString(5),
                    lineReader.GetInt32(6),
                    lineReader.GetInt64(7),
                    lineReader.GetInt64(8),
                    lineReader.IsDBNull(9) ? 0 : lineReader.GetInt32(9),
                    returned.Qty,
                    returned.Value,
                    lineReader.GetInt32(10),
                    returned.Free));
            }
        }

        var rows = new List<ReturnLineRow>();
        foreach (var line in pending)
        {
            var provenance = !string.IsNullOrWhiteSpace(line.BatchId) && BatchProvenanceIsSolePurchase(conn, tx, line.BatchId);
            rows.Add(new ReturnLineRow
            {
                MedicineId = line.MedicineId,
                MedicineArabicName = line.Name,
                BatchId = line.BatchId,
                BatchNumber = line.BatchNumber,
                ExpiryDate = line.Expiry,
                State = new PurchaseReturnLineState
                {
                    PurchaseItemId = line.Id,
                    PurchasedQuantity = line.Qty,
                    UnitCostMinor = line.Cost,
                    LineTotalMinor = line.LineTotal,
                    FreeQuantity = line.Free,
                    PreviouslyReturnedFreeQuantity = line.ReturnedFree,
                    PreviouslyReturnedQuantity = line.ReturnedQty,
                    PreviouslyReturnedValueMinor = line.ReturnedValue,
                    ProvenanceEstablished = provenance,
                    BatchQuantityRemaining = provenance ? line.BatchQty : 0
                }
            });
        }

        return rows;
    }

    /// <summary>
    /// A batch is returnable only when every purchase line on it is this one line's batch
    /// and no later positive movement added units that did not come from that purchase
    /// or from goods sold out of it that came back by a customer return or a voided sale.
    /// </summary>
    private static bool BatchProvenanceIsSolePurchase(SqliteConnection conn, SqliteTransaction tx, string batchId)
    {
        using (var countCmd = conn.CreateCommand())
        {
            countCmd.Transaction = tx;
            // A line returned in full left nothing on the batch, so it does not blur where the rest came from.
            countCmd.CommandText = """
                SELECT COUNT(*) FROM PurchaseItems pi
                WHERE pi.BatchId = @BatchId
                  AND pi.Quantity > (SELECT COALESCE(SUM(ri.Quantity), 0) FROM PurchaseReturnItems ri WHERE ri.PurchaseItemId = pi.Id);
                """;
            countCmd.Parameters.AddWithValue("@BatchId", batchId);
            if (Convert.ToInt32(countCmd.ExecuteScalar()) > 1)
                return false;
        }

        using var inflow = conn.CreateCommand();
        inflow.Transaction = tx;
        inflow.CommandText = """
            SELECT COALESCE(SUM(QuantityDelta), 0)
            FROM StockMovements
            WHERE BatchId = @BatchId
              AND QuantityDelta > 0
              AND MovementType NOT IN (@PurchaseIn, @PurchaseBonusIn, @SaleReturnIn, @SaleVoidIn);
            """;
        inflow.Parameters.AddWithValue("@PurchaseBonusIn", StockMovementTypes.PurchaseBonusIn);
        inflow.Parameters.AddWithValue("@BatchId", batchId);
        inflow.Parameters.AddWithValue("@PurchaseIn", StockMovementTypes.PurchaseIn);
        inflow.Parameters.AddWithValue("@SaleReturnIn", StockMovementTypes.SaleReturnIn);
        inflow.Parameters.AddWithValue("@SaleVoidIn", StockMovementTypes.SaleVoidIn);
        return Convert.ToInt64(inflow.ExecuteScalar()) == 0;
    }

    private static (long Debt, long Refund) LoadPriorReturnMoney(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE(SUM(DebtCancelledMinor), 0), COALESCE(SUM(RefundMinor), 0)
            FROM PurchaseReturns
            WHERE PurchaseId = @PurchaseId;
            """;
        cmd.Parameters.AddWithValue("@PurchaseId", purchaseId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
    }

    private static string? FindPurchaseReturnId(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM PurchaseReturns WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static void InsertPurchaseReturn(SqliteConnection conn, SqliteTransaction tx, PurchaseReturnRecord record)
    {
        using (var header = conn.CreateCommand())
        {
            header.Transaction = tx;
            header.CommandText = """
                INSERT INTO PurchaseReturns (
                    Id, PurchaseId, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc,
                    RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor,
                    RefundMinor, RefundMethod, FinancialAccountId,
                    ForeignDebtCancelledMinor, RefundCurrencyCode, RefundForeignMinor, SupplierCreditMinor
                ) VALUES (
                    @Id, @PurchaseId, @ReturnNumber, @ClientRequestId, @ReturnDateUtc, @CreatedAtUtc,
                    @RecordedByUserId, @ReturnReason, @MerchandiseValueMinor, @DebtCancelledMinor,
                    @RefundMinor, @RefundMethod, @FinancialAccountId,
                    @ForeignDebt, @RefundCurrency, @RefundForeign, @SupplierCredit
                );
                """;
            var kept = record.RefundMethod == PaymentMethods.SupplierCredit;
            header.Parameters.AddWithValue("@SupplierCredit", kept ? record.RefundMinor : 0);
            header.Parameters.AddWithValue("@ForeignDebt", record.ForeignDebtCancelledMinor);
            header.Parameters.AddWithValue("@RefundCurrency", (object?)record.RefundCurrencyCode ?? DBNull.Value);
            header.Parameters.AddWithValue("@RefundForeign", (object?)record.RefundForeignMinor ?? DBNull.Value);
            header.Parameters.AddWithValue("@Id", record.Id);
            header.Parameters.AddWithValue("@PurchaseId", record.PurchaseId);
            header.Parameters.AddWithValue("@ReturnNumber", record.ReturnNumber);
            header.Parameters.AddWithValue("@ClientRequestId", (object?)record.ClientRequestId ?? DBNull.Value);
            header.Parameters.AddWithValue("@ReturnDateUtc", record.ReturnDateUtc);
            header.Parameters.AddWithValue("@CreatedAtUtc", record.CreatedAtUtc);
            header.Parameters.AddWithValue("@RecordedByUserId", record.RecordedByUserId);
            header.Parameters.AddWithValue("@ReturnReason", record.ReturnReason);
            header.Parameters.AddWithValue("@MerchandiseValueMinor", record.MerchandiseValueMinor);
            header.Parameters.AddWithValue("@DebtCancelledMinor", record.DebtCancelledMinor);
            header.Parameters.AddWithValue("@RefundMinor", record.RefundMinor);
            header.Parameters.AddWithValue("@RefundMethod", kept ? PaymentMethods.Other : (object?)record.RefundMethod ?? DBNull.Value);
            header.Parameters.AddWithValue("@FinancialAccountId", (object?)record.FinancialAccountId ?? DBNull.Value);
            header.ExecuteNonQuery();
        }

        foreach (var item in record.Items)
        {
            using var row = conn.CreateCommand();
            row.Transaction = tx;
            row.CommandText = """
                INSERT INTO PurchaseReturnItems (
                    Id, PurchaseReturnId, PurchaseItemId, Quantity, ValueMinor,
                    MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor, FreeQuantity
                ) VALUES (
                    @Id, @PurchaseReturnId, @PurchaseItemId, @Quantity, @ValueMinor,
                    @MedicineId, @MedicineArabicName, @BatchId, @BatchNumber, @ExpiryDate, @UnitCostMinor, @FreeQuantity
                );
                """;
            row.Parameters.AddWithValue("@FreeQuantity", item.FreeQuantity);
            row.Parameters.AddWithValue("@Id", item.Id);
            row.Parameters.AddWithValue("@PurchaseReturnId", record.Id);
            row.Parameters.AddWithValue("@PurchaseItemId", item.PurchaseItemId);
            row.Parameters.AddWithValue("@Quantity", item.Quantity);
            row.Parameters.AddWithValue("@ValueMinor", item.ValueMinor);
            row.Parameters.AddWithValue("@MedicineId", item.MedicineId);
            row.Parameters.AddWithValue("@MedicineArabicName", item.MedicineArabicName);
            row.Parameters.AddWithValue("@BatchId", (object?)item.BatchId ?? DBNull.Value);
            row.Parameters.AddWithValue("@BatchNumber", (object?)item.BatchNumber ?? DBNull.Value);
            row.Parameters.AddWithValue("@ExpiryDate", (object?)item.ExpiryDate ?? DBNull.Value);
            row.Parameters.AddWithValue("@UnitCostMinor", item.UnitCostMinor);
            row.ExecuteNonQuery();
        }
    }

    private static PurchaseReturnRecord? LoadPurchaseReturn(SqliteConnection conn, SqliteTransaction tx, string returnId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT r.Id, r.PurchaseId, r.ReturnNumber, r.ClientRequestId, r.ReturnDateUtc, r.CreatedAtUtc,
                   r.RecordedByUserId, r.ReturnReason, r.MerchandiseValueMinor, r.DebtCancelledMinor,
                   r.RefundMinor, r.RefundMethod, COALESCE(u.FullName, ''), r.FinancialAccountId,
                   fa.NameAr, fa.IsActive, u.Code, fa.Code,
                   r.ForeignDebtCancelledMinor, r.RefundCurrencyCode, r.RefundForeignMinor, r.SupplierCreditMinor
            FROM PurchaseReturns r
            LEFT JOIN Users u ON u.Id = r.RecordedByUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
            WHERE r.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", returnId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var record = new PurchaseReturnRecord
        {
            Id = reader.GetString(0),
            PurchaseId = reader.GetString(1),
            ReturnNumber = reader.GetString(2),
            ClientRequestId = reader.IsDBNull(3) ? null : reader.GetString(3),
            ReturnDateUtc = reader.GetString(4),
            CreatedAtUtc = reader.GetString(5),
            RecordedByUserId = reader.GetString(6),
            ReturnReason = reader.GetString(7),
            MerchandiseValueMinor = reader.GetInt64(8),
            DebtCancelledMinor = reader.GetInt64(9),
            RefundMinor = reader.GetInt64(10),
            RefundMethod = reader.GetInt64(21) > 0 ? PaymentMethods.SupplierCredit : reader.IsDBNull(11) ? null : reader.GetString(11),
            RecordedByFullName = reader.GetString(12),
            FinancialAccountId = reader.IsDBNull(13) ? null : reader.GetString(13),
            FinancialAccountNameAr = FinancialAccountLabelLookup.ReadName(reader, 14),
            FinancialAccountIsActive = FinancialAccountLabelLookup.ReadIsActive(reader, 15),
            RecordedByCode = reader.FieldCount > 16 && !reader.IsDBNull(16) ? reader.GetString(16) : null,
            FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(reader, 17),
            ForeignDebtCancelledMinor = reader.GetInt64(18),
            RefundCurrencyCode = reader.IsDBNull(19) ? null : reader.GetString(19),
            RefundForeignMinor = reader.IsDBNull(20) ? null : reader.GetInt64(20)
        };
        reader.Close();
        record.Items = LoadPurchaseReturnItems(conn, tx, record.Id);
        if (record.RefundMethod == PaymentMethods.SupplierCredit && record.ClientRequestId is { } request
            && SupplierCreditLedger.FindByRequest(conn, tx, SupplierCreditRules.ReceiptRequestId(request)) is { } receipt)
            record.ReceivedNowMinor = -SupplierCreditLedger.Movements(conn, tx, id: receipt).Single().NativeMinor;
        return record;
    }

    private static List<PurchaseReturnRecordItem> LoadPurchaseReturnItems(SqliteConnection conn, SqliteTransaction tx, string returnId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, PurchaseReturnId, PurchaseItemId, Quantity, ValueMinor,
                   MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor, FreeQuantity
            FROM PurchaseReturnItems
            WHERE PurchaseReturnId = @Id
            ORDER BY rowid ASC;
            """;
        cmd.Parameters.AddWithValue("@Id", returnId);
        var items = new List<PurchaseReturnRecordItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new PurchaseReturnRecordItem
            {
                Id = reader.GetString(0),
                PurchaseReturnId = reader.GetString(1),
                PurchaseItemId = reader.GetString(2),
                Quantity = reader.GetInt32(3),
                ValueMinor = reader.GetInt64(4),
                MedicineId = reader.GetString(5),
                MedicineArabicName = reader.GetString(6),
                BatchId = reader.IsDBNull(7) ? null : reader.GetString(7),
                BatchNumber = reader.IsDBNull(8) ? null : reader.GetString(8),
                ExpiryDate = reader.IsDBNull(9) ? null : reader.GetString(9),
                UnitCostMinor = reader.GetInt64(10),
                FreeQuantity = reader.GetInt32(11)
            });
        }

        return items;
    }

    private static List<PurchaseReturnRecord> ListPurchaseReturns(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        var ids = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT Id FROM PurchaseReturns
                WHERE PurchaseId = @PurchaseId
                ORDER BY ReturnDateUtc, rowid;
                """;
            cmd.Parameters.AddWithValue("@PurchaseId", purchaseId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ids.Add(reader.GetString(0));
        }

        return ids.Select(id => LoadPurchaseReturn(conn, tx, id)!).ToList();
    }

    private static void AttachCancelledDebt(SqliteConnection conn, IReadOnlyList<Purchase> purchases)
    {
        if (purchases.Count == 0) return;
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT PurchaseId, COALESCE(SUM(DebtCancelledMinor), 0)
            FROM PurchaseReturns
            GROUP BY PurchaseId;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            map[reader.GetString(0)] = reader.GetInt64(1);
        foreach (var purchase in purchases)
        {
            if (map.TryGetValue(purchase.Id, out var debt))
                purchase.ReturnDebtCancelledMinor = debt;
        }
    }
}
