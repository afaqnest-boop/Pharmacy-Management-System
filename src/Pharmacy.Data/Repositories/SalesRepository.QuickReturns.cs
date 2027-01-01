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

public sealed partial class SalesRepository
{
    public const string QuickReturnClientRequestRequiredMessage = "أدخل معرف طلب المرتجع.";
    public const string QuickReturnReasonRequiredMessage = "أدخل سبب المرتجع.";

    public static string? QuickReturnPostingFaultForTests
    {
        get => QuickReturnFault.Value;
        set => QuickReturnFault.Value = value;
    }

    private static readonly AsyncLocal<string?> QuickReturnFault = new();

    public List<QuickSaleReturnMedicineOption> SearchQuickReturnMedicines(string? query)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var lines = LoadAllocatableLines(conn, tx, medicineId: null, query);
        tx.Commit();

        var norm = HumanIdRules.NormalizeSearchQuery(query);
        return lines
            .GroupBy(line => line.Line.MedicineId, StringComparer.Ordinal)
            .Select(group => new QuickSaleReturnMedicineOption
            {
                MedicineId = group.Key,
                Code = group.First().MedicineCode ?? string.Empty,
                ArabicName = group.First().Line.MedicineArabicName,
                Barcode = group.First().Barcode,
                RemainingQuantity = group.Where(line => line.Line.SaleFullyPaid).Sum(line => line.Line.RemainingQuantity)
            })
            .Where(option => string.IsNullOrWhiteSpace(query)
                || option.ArabicName.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(option.Barcode) && (
                    option.Barcode.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                    || option.Barcode.Contains(norm, StringComparison.OrdinalIgnoreCase)))
                || HumanIdRules.MatchesCode(option.Code, query, HumanIdRules.MedicinePrefix))
            .OrderBy(option => option.ArabicName, StringComparer.CurrentCulture)
            .ToList();
    }

    public QuickSaleReturnMedicineOption? FindQuickReturnMedicineByBarcode(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return null;
        var raw = barcode.Trim();
        var norm = HumanIdRules.NormalizeSearchQuery(raw);
        var options = SearchQuickReturnMedicines(raw);
        var byBarcode = options.FirstOrDefault(option =>
            string.Equals(option.Barcode, raw, StringComparison.OrdinalIgnoreCase)
            || string.Equals(option.Barcode, norm, StringComparison.OrdinalIgnoreCase));
        if (byBarcode is not null)
            return byBarcode;

        if (HumanIdRules.TryCanonicalize(raw, out var canonical, HumanIdRules.MedicinePrefix))
        {
            return options.FirstOrDefault(option =>
                string.Equals(option.Code, canonical, StringComparison.OrdinalIgnoreCase));
        }

        return options.FirstOrDefault(option =>
            string.Equals(option.Code, norm, StringComparison.OrdinalIgnoreCase));
    }

    public QuickSaleReturnCalculation PreviewQuickSaleReturn(QuickSaleReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var calculation = CalculateQuickReturn(conn, tx, request);
        tx.Commit();
        return calculation;
    }

    public QuickSaleReturnRecord PostQuickSaleReturn(QuickSaleReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(QuickReturnClientRequestRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException(QuickReturnReasonRequiredMessage);
        if (request.Lines.Count == 0)
            throw new ArgumentException(SaleReturnRules.QuantityRequiredMessage);

        var clientRequestId = request.ClientRequestId.Trim();
        var reason = request.Reason.Trim();

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.QuickSaleReturn);
            var existingId = FindQuickReturnIdByClientRequest(conn, tx, clientRequestId);
            if (existingId is not null)
                return LoadQuickReturnInTx(conn, tx, existingId)!;

            var calculation = CalculateQuickReturn(conn, tx, request);
            if (calculation.MerchandiseValueMinor != calculation.DebtReliefMinor + calculation.RefundMinor)
                throw new InvalidOperationException("قيمة المرتجع يجب أن تساوي المخصوم من الدين والمبلغ المسترد.");
            if (!calculation.ApplyDebtCancellation
                && (calculation.DebtReliefMinor != 0
                    || calculation.RefundMinor != calculation.MerchandiseValueMinor
                    || calculation.DebtAllocations.Count > 0
                    || calculation.Sales.Any(sale => sale.DebtCancelledMinor != 0 || sale.RefundMinor != sale.MerchandiseValueMinor)))
            {
                throw new InvalidOperationException("المرتجع السريع يرد المبلغ فقط ولا يعدّل دين العميل.");
            }

            if (calculation.ApplyDebtCancellation)
            {
                if (string.IsNullOrWhiteSpace(calculation.CustomerId))
                    throw new ArgumentException(QuickSaleReturnRules.CustomerRequiredMessage);
                if (calculation.DebtAllocations.Any(item =>
                        !string.Equals(item.CustomerId, calculation.CustomerId, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException(QuickSaleReturnRules.UnrelatedDebtMessage);
                }
            }

            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(now).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"QuickSaleReturn_{year}");
            var returnId = Guid.NewGuid().ToString("D");
            var itemIds = calculation.Items.ToDictionary(item => item.Key, _ => Guid.NewGuid().ToString("D"), StringComparer.Ordinal);

            var resolved = FinancialAccountPaymentResolver.ResolveRefund(
                conn, tx, calculation.RefundMethod, request.FinancialAccountId, calculation.RefundMinor, outgoing: true, request.RefundForeignMinor,
                actor.Id, shiftRefund: true);
            SaleRateStore.RequireRefund(conn, tx, resolved?.CurrencyCode, calculation.RefundMinor, request.RefundForeignMinor);
            var record = new QuickSaleReturnRecord
            {
                Id = returnId,
                ReturnNumber = $"QRET-{deviceCode}-{year}-{seq:D6}",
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
                ApplyDebtCancellation = calculation.ApplyDebtCancellation,
                CustomerId = calculation.CustomerId,
                Sales = MergeQuickReturnSales(calculation),
                Items = calculation.Items.Select(item => new QuickSaleReturnRecordItem
                {
                    Id = itemIds[item.Key],
                    QuickSaleReturnId = returnId,
                    Quantity = item.Quantity,
                    ValueMinor = item.ValueMinor,
                    Disposition = item.Disposition,
                    WriteOffReason = item.WriteOffReason,
                    MedicineId = item.MedicineId,
                    MedicineArabicName = item.MedicineArabicName,
                    BatchId = item.BatchId,
                    BatchNumber = item.BatchNumber,
                    ExpiryDate = item.ExpiryDate,
                    UnitCostMinor = item.UnitCostMinor
                }).ToList(),
                Allocations = calculation.Allocations.Select(allocation => new QuickSaleReturnAllocation
                {
                    Id = Guid.NewGuid().ToString("D"),
                    QuickSaleReturnId = returnId,
                    QuickSaleReturnItemId = itemIds[allocation.ItemKey],
                    SaleId = allocation.SaleId,
                    SaleItemId = allocation.SaleItemId,
                    Quantity = allocation.Quantity,
                    ValueMinor = allocation.ValueMinor,
                    UnitCostMinor = allocation.UnitCostMinor
                }).ToList()
            };

            InsertQuickReturn(conn, tx, record);
            ThrowIfQuickReturnFault("stock");

            var movements = new List<StockMovement>();
            long costRounding = 0;
            foreach (var item in record.Items)
                costRounding += ApplyQuickReturnStock(conn, tx, pharmacyId, deviceId, record, item, now, movements);

            if (record.DebtCancelledMinor > 0)
            {
                if (string.IsNullOrWhiteSpace(record.CustomerId))
                    throw new ArgumentException(QuickSaleReturnRules.CustomerRequiredMessage);
                AdjustCustomerBalance(conn, tx, record.CustomerId, -record.DebtCancelledMinor, now);
                foreach (var sale in record.Sales.Where(sale => sale.DebtCancelledMinor > 0))
                    RefreshSalePaymentStatus(conn, tx, sale.SaleId);
            }

            ThrowIfQuickReturnFault("activity");
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.QuickSaleReturnRecorded,
                $"مرتجع سريع {record.ReturnNumber}: {reason}");

            ThrowIfQuickReturnFault("outbox");
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.QuickSaleReturn, record.Id, SyncOperations.Append, new
            {
                Return = record,
                StockMovements = movements
            });

            AccountingPoster.PostQuickSaleReturn(conn, tx, record, costRounding);
            ThrowIfQuickReturnFault("journal");
            FinancialAccountLabelLookup.Apply(conn, tx, record);
            if (!string.IsNullOrWhiteSpace(record.CustomerId))
            {
                using var custCmd = conn.CreateCommand();
                custCmd.Transaction = tx;
                custCmd.CommandText = "SELECT Code FROM Customers WHERE Id = @Id LIMIT 1;";
                custCmd.Parameters.AddWithValue("@Id", record.CustomerId);
                record.CustomerCode = custCmd.ExecuteScalar()?.ToString();
            }
            return record;
        });
    }

    public QuickSaleReturnRecord? GetQuickSaleReturn(string returnId)
    {
        if (string.IsNullOrWhiteSpace(returnId))
            return null;
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var record = LoadQuickReturnInTx(conn, tx, returnId.Trim());
        tx.Commit();
        return record;
    }

    private static QuickSaleReturnCalculation CalculateQuickReturn(
        SqliteConnection conn,
        SqliteTransaction tx,
        QuickSaleReturnRequest request)
    {
        var medicineIds = request.Lines
            .Select(line => line.MedicineId?.Trim())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Cast<string>()
            .ToList();
        var lines = new List<QuickSaleReturnAllocatableLine>();
        foreach (var medicineId in medicineIds)
            lines.AddRange(LoadAllocatableLines(conn, tx, medicineId, query: null).Select(row => row.Line));
        var merchandise = QuickSaleReturnRules.Calculate(
            lines,
            request.Lines,
            request.RefundMethod,
            requireRefundMethod: !request.ApplyDebtCancellation);
        if (!request.ApplyDebtCancellation)
            return merchandise;

        if (string.IsNullOrWhiteSpace(request.CustomerId))
            throw new ArgumentException(QuickSaleReturnRules.CustomerRequiredMessage);

        var customerId = request.CustomerId.Trim();
        EnsureQuickReturnCustomer(conn, tx, customerId);
        var outstanding = LoadCustomerOutstandingSales(conn, tx, customerId);
        return QuickSaleReturnRules.ApplyDebtCancellation(merchandise, customerId, outstanding, request.RefundMethod);
    }

    private static void EnsureQuickReturnCustomer(SqliteConnection conn, SqliteTransaction tx, string customerId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM Customers WHERE Id = @Id AND DeletedAtUtc IS NULL LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", customerId);
        if (cmd.ExecuteScalar() is null)
            throw new ArgumentException(QuickSaleReturnRules.CustomerNotFoundMessage);
    }

    private static List<QuickSaleReturnDebtSale> LoadCustomerOutstandingSales(
        SqliteConnection conn,
        SqliteTransaction tx,
        string customerId)
    {
        var sales = new List<QuickSaleReturnDebtSale>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT Id, CustomerId, NetTotalMinor, PaidAmountMinor, {SaleDebtCancelledSql("Sales.Id")}
            FROM Sales
            WHERE CustomerId = @CustomerId
              AND Status = 'Completed'
            ORDER BY SaleDateUtc, rowid;
            """;
        cmd.Parameters.AddWithValue("@CustomerId", customerId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var collectible = reader.GetInt64(2) - reader.GetInt64(3) - reader.GetInt64(4);
            if (collectible <= 0)
                continue;
            sales.Add(new QuickSaleReturnDebtSale
            {
                SaleId = reader.GetString(0),
                CustomerId = reader.IsDBNull(1) ? customerId : reader.GetString(1),
                CollectibleRemainingMinor = collectible
            });
        }

        return sales;
    }

    private static List<QuickSaleReturnSaleMoney> MergeQuickReturnSales(QuickSaleReturnCalculation calculation)
    {
        var sales = calculation.Sales.Select(sale => new QuickSaleReturnSaleMoney
        {
            SaleId = sale.SaleId,
            CustomerId = sale.CustomerId,
            MerchandiseValueMinor = sale.MerchandiseValueMinor,
            DebtCancelledMinor = 0,
            RefundMinor = sale.RefundMinor
        }).ToList();

        foreach (var debt in calculation.DebtAllocations)
        {
            var existing = sales.FirstOrDefault(sale => sale.SaleId == debt.SaleId);
            if (existing is null)
            {
                sales.Add(new QuickSaleReturnSaleMoney
                {
                    SaleId = debt.SaleId,
                    CustomerId = debt.CustomerId,
                    MerchandiseValueMinor = 0,
                    DebtCancelledMinor = debt.DebtCancelledMinor,
                    RefundMinor = 0
                });
                continue;
            }

            existing.DebtCancelledMinor = debt.DebtCancelledMinor;
            existing.CustomerId = debt.CustomerId;
        }

        return sales;
    }

    private static List<AllocatableRow> LoadAllocatableLines(
        SqliteConnection conn,
        SqliteTransaction tx,
        string? medicineId,
        string? query)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var saleIds = new List<string>();
        using (var sales = conn.CreateCommand())
        {
            sales.Transaction = tx;
            var trimmed = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
            var norm = trimmed is null ? null : HumanIdRules.NormalizeSearchQuery(trimmed);
            string? canonicalMed = null;
            var hasCanonical = trimmed is not null && HumanIdRules.TryCanonicalize(trimmed, out canonicalMed, HumanIdRules.MedicinePrefix);
            sales.CommandText = """
                SELECT DISTINCT s.Id
                FROM Sales s
                INNER JOIN SaleItems si ON si.SaleId = s.Id
                INNER JOIN Medicines m ON m.Id = si.MedicineId
                WHERE s.Status = 'Completed'
                  AND (@MedicineId IS NULL OR si.MedicineId = @MedicineId)
                  AND (
                    @Query IS NULL
                    OR m.ArabicName LIKE @Like
                    OR IFNULL(m.Barcode, '') LIKE @Like
                    OR IFNULL(m.Barcode, '') LIKE @NormLike
                    OR m.Code LIKE @NormLike
                    OR (@ExactCode IS NOT NULL AND m.Code = @ExactCode)
                  )
                ORDER BY s.SaleDateUtc, s.rowid;
                """;
            sales.Parameters.AddWithValue("@MedicineId", (object?)medicineId ?? DBNull.Value);
            sales.Parameters.AddWithValue("@Query", (object?)trimmed ?? DBNull.Value);
            sales.Parameters.AddWithValue("@Like", trimmed is null ? DBNull.Value : "%" + trimmed + "%");
            sales.Parameters.AddWithValue("@NormLike", norm is null ? DBNull.Value : "%" + norm + "%");
            sales.Parameters.AddWithValue("@ExactCode", hasCanonical ? canonicalMed : DBNull.Value);
            using var reader = sales.ExecuteReader();
            while (reader.Read())
                saleIds.Add(reader.GetString(0));
        }

        var rows = new List<AllocatableRow>();
        foreach (var saleId in saleIds)
        {
            var header = LoadQuickReturnSale(conn, tx, saleId);
            var saleLines = LoadSaleItemStates(conn, tx, saleId, today);
            var nets = SaleReturnRules.AllocateInvoiceLineNets(
                header.NetTotalMinor,
                saleLines.Select(line => new SaleReturnLineState
                {
                    SaleItemId = line.SaleItemId,
                    SoldQuantity = line.SoldQuantity,
                    LineTotalMinor = line.LineTotalMinor,
                    UnitCostMinor = line.UnitCostMinor,
                    PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
                    PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor
                }).ToList());

            foreach (var line in saleLines)
            {
                if (medicineId is not null && line.MedicineId != medicineId)
                    continue;
                rows.Add(new AllocatableRow
                {
                    MedicineCode = line.MedicineCode,
                    Barcode = line.Barcode,
                    Line = new QuickSaleReturnAllocatableLine
                    {
                        SaleItemId = line.SaleItemId,
                        SaleId = saleId,
                        CustomerId = header.CustomerId,
                        MedicineId = line.MedicineId,
                        MedicineArabicName = line.MedicineArabicName,
                        BatchId = line.BatchId,
                        BatchNumber = line.BatchNumber,
                        ExpiryDate = line.ExpiryDate,
                        BatchMissing = line.BatchMissing,
                        BatchExpired = line.BatchExpired,
                        SoldQuantity = line.SoldQuantity,
                        LineNetMinor = nets[line.SaleItemId],
                        UnitCostMinor = line.UnitCostMinor,
                        PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
                        PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor,
                        SaleNetTotalMinor = header.NetTotalMinor,
                        SalePaidAmountMinor = header.PaidAmountMinor,
                        PreviouslyRefundedMinor = header.RefundedMinor
                    }
                });
            }
        }

        return rows;
    }

    private static QuickReturnSaleHeader LoadQuickReturnSale(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT CustomerId, NetTotalMinor, PaidAmountMinor,
                   {SaleRefundedSql("Sales.Id")}
            FROM Sales WHERE Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException(SaleVoidRules.NotFoundMessage);
        return new QuickReturnSaleHeader
        {
            CustomerId = reader.IsDBNull(0) ? null : reader.GetString(0),
            NetTotalMinor = reader.GetInt64(1),
            PaidAmountMinor = reader.GetInt64(2),
            RefundedMinor = reader.GetInt64(3)
        };
    }

    private static List<SaleItemState> LoadSaleItemStates(SqliteConnection conn, SqliteTransaction tx, string saleId, string today)
    {
        var lines = new List<SaleItemState>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                SELECT si.Id, si.MedicineId, m.ArabicName, m.Barcode, si.BatchId, b.BatchNumber, b.ExpiryDate,
                       si.Quantity, si.LineTotalMinor, si.UnitCostMinor, b.Id, m.Code, {OpenShortageSql("si.Id")}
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
                var batchId = reader.IsDBNull(4) ? null : reader.GetString(4);
                var batchFound = !reader.IsDBNull(10);
                var expiry = reader.IsDBNull(6) ? null : reader.GetString(6);
                lines.Add(new SaleItemState
                {
                    SaleItemId = reader.GetString(0),
                    MedicineId = reader.GetString(1),
                    MedicineArabicName = reader.GetString(2),
                    Barcode = reader.IsDBNull(3) ? null : reader.GetString(3),
                    BatchId = batchId,
                    BatchNumber = reader.IsDBNull(5) ? null : reader.GetString(5),
                    ExpiryDate = expiry,
                    SoldQuantity = reader.GetInt32(7),
                    LineTotalMinor = reader.GetInt64(8),
                    UnitCostMinor = reader.GetInt64(9),
                    BatchMissing = !batchFound && (batchId is not null || reader.GetInt32(12) == 0),
                    BatchExpired = batchFound && expiry is not null && string.CompareOrdinal(expiry, today) < 0,
                    MedicineCode = reader.FieldCount > 11 && !reader.IsDBNull(11) ? reader.GetString(11) : null
                });
            }
        }

        ApplyPriorReturns(conn, tx, saleId, lines);
        return lines;
    }

    private static void ApplyPriorReturns(SqliteConnection conn, SqliteTransaction tx, string saleId, List<SaleItemState> lines)
    {
        var byId = lines.ToDictionary(line => line.SaleItemId, StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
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
        cmd.Parameters.AddWithValue("@SaleId", saleId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!byId.TryGetValue(reader.GetString(0), out var line))
                continue;
            line.PreviouslyReturnedQuantity = reader.GetInt32(1);
            line.PreviouslyReturnedValueMinor = reader.GetInt64(2);
        }
    }

    private static void InsertQuickReturn(SqliteConnection conn, SqliteTransaction tx, QuickSaleReturnRecord record)
    {
        using (var header = conn.CreateCommand())
        {
            header.Transaction = tx;
            header.CommandText = """
                INSERT INTO QuickSaleReturns (
                    Id, ReturnNumber, ClientRequestId, ReturnDateUtc, CreatedAtUtc,
                    RecordedByUserId, ReturnReason, MerchandiseValueMinor, DebtCancelledMinor,
                    RefundMinor, RefundMethod, ApplyDebtCancellation, CustomerId, FinancialAccountId, RefundCurrencyCode, RefundForeignMinor)
                VALUES (
                    @Id, @ReturnNumber, @ClientRequestId, @ReturnDateUtc, @CreatedAtUtc,
                    @UserId, @Reason, @Merchandise, @Debt, @Refund, @Method, @ApplyDebt, @CustomerId, @FinancialAccountId, @RefundCurrency, @RefundForeign);
                """;
            header.Parameters.AddWithValue("@RefundCurrency", (object?)record.RefundCurrencyCode ?? DBNull.Value);
            header.Parameters.AddWithValue("@RefundForeign", (object?)record.RefundForeignMinor ?? DBNull.Value);
            header.Parameters.AddWithValue("@Id", record.Id);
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
            header.Parameters.AddWithValue("@ApplyDebt", record.ApplyDebtCancellation ? 1 : 0);
            header.Parameters.AddWithValue("@CustomerId", (object?)record.CustomerId ?? DBNull.Value);
            header.Parameters.AddWithValue("@FinancialAccountId", (object?)record.FinancialAccountId ?? DBNull.Value);
            header.ExecuteNonQuery();
        }

        foreach (var item in record.Items)
        {
            using var line = conn.CreateCommand();
            line.Transaction = tx;
            line.CommandText = """
                INSERT INTO QuickSaleReturnItems (
                    Id, QuickSaleReturnId, Quantity, ValueMinor, Disposition, WriteOffReason,
                    MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor)
                VALUES (
                    @Id, @ReturnId, @Quantity, @Value, @Disposition, @Reason,
                    @MedicineId, @MedicineName, @BatchId, @BatchNumber, @Expiry, @Cost);
                """;
            line.Parameters.AddWithValue("@Id", item.Id);
            line.Parameters.AddWithValue("@ReturnId", item.QuickSaleReturnId);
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

        foreach (var allocation in record.Allocations)
        {
            using var line = conn.CreateCommand();
            line.Transaction = tx;
            line.CommandText = """
                INSERT INTO QuickSaleReturnAllocations (
                    Id, QuickSaleReturnId, QuickSaleReturnItemId, SaleId, SaleItemId, Quantity, ValueMinor, UnitCostMinor)
                VALUES (
                    @Id, @ReturnId, @ItemId, @SaleId, @SaleItemId, @Quantity, @Value, @Cost);
                """;
            line.Parameters.AddWithValue("@Id", allocation.Id);
            line.Parameters.AddWithValue("@ReturnId", allocation.QuickSaleReturnId);
            line.Parameters.AddWithValue("@ItemId", allocation.QuickSaleReturnItemId);
            line.Parameters.AddWithValue("@SaleId", allocation.SaleId);
            line.Parameters.AddWithValue("@SaleItemId", allocation.SaleItemId);
            line.Parameters.AddWithValue("@Quantity", allocation.Quantity);
            line.Parameters.AddWithValue("@Value", allocation.ValueMinor);
            line.Parameters.AddWithValue("@Cost", allocation.UnitCostMinor);
            line.ExecuteNonQuery();
        }

        foreach (var sale in record.Sales)
        {
            using var line = conn.CreateCommand();
            line.Transaction = tx;
            line.CommandText = """
                INSERT INTO QuickSaleReturnSales (
                    QuickSaleReturnId, SaleId, CustomerId, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor)
                VALUES (@ReturnId, @SaleId, @CustomerId, @Merchandise, @Debt, @Refund);
                """;
            line.Parameters.AddWithValue("@ReturnId", record.Id);
            line.Parameters.AddWithValue("@SaleId", sale.SaleId);
            line.Parameters.AddWithValue("@CustomerId", (object?)sale.CustomerId ?? DBNull.Value);
            line.Parameters.AddWithValue("@Merchandise", sale.MerchandiseValueMinor);
            line.Parameters.AddWithValue("@Debt", sale.DebtCancelledMinor);
            line.Parameters.AddWithValue("@Refund", sale.RefundMinor);
            line.ExecuteNonQuery();
        }
    }

    /// <returns>What the batch cost rounds away (see <see cref="AddBatchQuantity"/>).</returns>
    private static long ApplyQuickReturnStock(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        QuickSaleReturnRecord record,
        QuickSaleReturnRecordItem item,
        string now,
        List<StockMovement> movements)
    {
        if (item.BatchId is not { } batchId)
        {
            if (item.Disposition == SaleReturnDispositions.Resellable)
                ReturnToShortage(conn, tx, record.Allocations.Single(a => a.QuickSaleReturnItemId == item.Id).SaleItemId,
                    item.Quantity, QuickSaleReturnRules.MissingBatchMessage);
            return 0;
        }

        var rounding = AddBatchQuantity(conn, tx, batchId, item.Quantity, now,
            item.Disposition == SaleReturnDispositions.Resellable ? item.UnitCostMinor : null);
        movements.Add(WriteQuickReturnMovement(conn, tx, pharmacyId, deviceId, record, item, batchId, item.Quantity, StockMovementTypes.SaleReturnIn, now));
        if (item.Disposition == SaleReturnDispositions.Resellable)
            return rounding;

        RemoveBatchQuantity(conn, tx, batchId, item.Quantity, now);
        movements.Add(WriteQuickReturnMovement(conn, tx, pharmacyId, deviceId, record, item, batchId, -item.Quantity, StockMovementTypes.SaleReturnWriteOff, now));
        return 0;
    }

    private static StockMovement WriteQuickReturnMovement(
        SqliteConnection conn,
        SqliteTransaction tx,
        string pharmacyId,
        string deviceId,
        QuickSaleReturnRecord record,
        QuickSaleReturnRecordItem item,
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
            ReferenceType = "QuickSaleReturn",
            ReferenceId = record.Id,
            Notes = item.WriteOffReason,
            OccurredAtUtc = now
        };
        StockLedger.Insert(conn, tx, movement);
        return movement;
    }

    private static string? FindQuickReturnIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM QuickSaleReturns WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static QuickSaleReturnRecord? LoadQuickReturnInTx(SqliteConnection conn, SqliteTransaction tx, string returnId)
    {
        QuickSaleReturnRecord? record = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT r.Id, r.ReturnNumber, r.ClientRequestId, r.ReturnDateUtc, r.CreatedAtUtc,
                       r.RecordedByUserId, r.ReturnReason, r.MerchandiseValueMinor, r.DebtCancelledMinor,
                       r.RefundMinor, r.RefundMethod, r.ApplyDebtCancellation, r.CustomerId, r.FinancialAccountId,
                       fa.NameAr, fa.IsActive, fa.Code, c.Code,
                       r.RefundCurrencyCode, r.RefundForeignMinor
                FROM QuickSaleReturns r
                LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
                LEFT JOIN Customers c ON c.Id = r.CustomerId
                WHERE r.Id = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", returnId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;
            record = new QuickSaleReturnRecord
            {
                Id = reader.GetString(0),
                ReturnNumber = reader.GetString(1),
                ClientRequestId = reader.IsDBNull(2) ? null : reader.GetString(2),
                ReturnDateUtc = reader.GetString(3),
                CreatedAtUtc = reader.GetString(4),
                RecordedByUserId = reader.GetString(5),
                ReturnReason = reader.GetString(6),
                MerchandiseValueMinor = reader.GetInt64(7),
                DebtCancelledMinor = reader.GetInt64(8),
                RefundMinor = reader.GetInt64(9),
                RefundMethod = reader.IsDBNull(10) ? null : reader.GetString(10),
                ApplyDebtCancellation = reader.GetInt64(11) != 0,
                CustomerId = reader.IsDBNull(12) ? null : reader.GetString(12),
                FinancialAccountId = reader.IsDBNull(13) ? null : reader.GetString(13),
                FinancialAccountNameAr = FinancialAccountLabelLookup.ReadName(reader, 14),
                FinancialAccountIsActive = FinancialAccountLabelLookup.ReadIsActive(reader, 15),
                FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(reader, 16),
                CustomerCode = reader.FieldCount > 17 && !reader.IsDBNull(17) ? reader.GetString(17) : null,
                RefundCurrencyCode = reader.IsDBNull(18) ? null : reader.GetString(18),
                RefundForeignMinor = reader.IsDBNull(19) ? null : reader.GetInt64(19)
            };
        }

        using (var items = conn.CreateCommand())
        {
            items.Transaction = tx;
            items.CommandText = """
                SELECT Id, QuickSaleReturnId, Quantity, ValueMinor, Disposition, WriteOffReason,
                       MedicineId, MedicineArabicName, BatchId, BatchNumber, ExpiryDate, UnitCostMinor
                FROM QuickSaleReturnItems WHERE QuickSaleReturnId = @Id ORDER BY rowid;
                """;
            items.Parameters.AddWithValue("@Id", returnId);
            using var reader = items.ExecuteReader();
            while (reader.Read())
            {
                record.Items.Add(new QuickSaleReturnRecordItem
                {
                    Id = reader.GetString(0),
                    QuickSaleReturnId = reader.GetString(1),
                    Quantity = reader.GetInt32(2),
                    ValueMinor = reader.GetInt64(3),
                    Disposition = reader.GetString(4),
                    WriteOffReason = reader.IsDBNull(5) ? null : reader.GetString(5),
                    MedicineId = reader.GetString(6),
                    MedicineArabicName = reader.GetString(7),
                    BatchId = reader.IsDBNull(8) ? null : reader.GetString(8),
                    BatchNumber = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ExpiryDate = reader.IsDBNull(10) ? null : reader.GetString(10),
                    UnitCostMinor = reader.GetInt64(11)
                });
            }
        }

        using (var allocations = conn.CreateCommand())
        {
            allocations.Transaction = tx;
            allocations.CommandText = """
                SELECT Id, QuickSaleReturnId, QuickSaleReturnItemId, SaleId, SaleItemId, Quantity, ValueMinor, UnitCostMinor
                FROM QuickSaleReturnAllocations WHERE QuickSaleReturnId = @Id ORDER BY rowid;
                """;
            allocations.Parameters.AddWithValue("@Id", returnId);
            using var reader = allocations.ExecuteReader();
            while (reader.Read())
            {
                record.Allocations.Add(new QuickSaleReturnAllocation
                {
                    Id = reader.GetString(0),
                    QuickSaleReturnId = reader.GetString(1),
                    QuickSaleReturnItemId = reader.GetString(2),
                    SaleId = reader.GetString(3),
                    SaleItemId = reader.GetString(4),
                    Quantity = reader.GetInt32(5),
                    ValueMinor = reader.GetInt64(6),
                    UnitCostMinor = reader.GetInt64(7)
                });
            }
        }

        using var sales = conn.CreateCommand();
        sales.Transaction = tx;
        sales.CommandText = """
            SELECT SaleId, CustomerId, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor
            FROM QuickSaleReturnSales WHERE QuickSaleReturnId = @Id;
            """;
        sales.Parameters.AddWithValue("@Id", returnId);
        using var saleReader = sales.ExecuteReader();
        while (saleReader.Read())
        {
            record.Sales.Add(new QuickSaleReturnSaleMoney
            {
                SaleId = saleReader.GetString(0),
                CustomerId = saleReader.IsDBNull(1) ? null : saleReader.GetString(1),
                MerchandiseValueMinor = saleReader.GetInt64(2),
                DebtCancelledMinor = saleReader.GetInt64(3),
                RefundMinor = saleReader.GetInt64(4)
            });
        }

        return record;
    }

    private static void ThrowIfQuickReturnFault(string point)
    {
        if (string.Equals(QuickReturnPostingFaultForTests, point, StringComparison.Ordinal))
            throw new InvalidOperationException("تعذر إكمال المرتجع السريع. تم التراجع عن العملية.");
    }

    internal static string SaleDebtCancelledSql(string saleIdExpr) => $"""
        (COALESCE((SELECT SUM(r.DebtCancelledMinor) FROM SaleReturns r WHERE r.SaleId = {saleIdExpr}), 0)
         + COALESCE((SELECT SUM(q.DebtCancelledMinor) FROM QuickSaleReturnSales q WHERE q.SaleId = {saleIdExpr}), 0))
        """;

    internal static string SaleRefundedSql(string saleIdExpr) => $"""
        (COALESCE((SELECT SUM(r.RefundMinor) FROM SaleReturns r WHERE r.SaleId = {saleIdExpr}), 0)
         + COALESCE((SELECT SUM(q.RefundMinor) FROM QuickSaleReturnSales q WHERE q.SaleId = {saleIdExpr}), 0))
        """;

    private sealed class AllocatableRow
    {
        public string? MedicineCode { get; init; }
        public string? Barcode { get; init; }
        public QuickSaleReturnAllocatableLine Line { get; init; } = new();
    }

    private sealed class QuickReturnSaleHeader
    {
        public string? CustomerId { get; init; }
        public long NetTotalMinor { get; init; }
        public long PaidAmountMinor { get; init; }
        public long RefundedMinor { get; init; }
    }

    private sealed class SaleItemState
    {
        public string SaleItemId { get; init; } = string.Empty;
        public string MedicineId { get; init; } = string.Empty;
        public string? MedicineCode { get; init; }
        public string MedicineArabicName { get; init; } = string.Empty;
        public string? Barcode { get; init; }
        public string? BatchId { get; init; }
        public string? BatchNumber { get; init; }
        public string? ExpiryDate { get; init; }
        public int SoldQuantity { get; init; }
        public long LineTotalMinor { get; init; }
        public long UnitCostMinor { get; init; }
        public int PreviouslyReturnedQuantity { get; set; }
        public long PreviouslyReturnedValueMinor { get; set; }
        public bool BatchMissing { get; init; }
        public bool BatchExpired { get; init; }
    }
}
