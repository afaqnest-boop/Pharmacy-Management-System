using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class SalesRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    // Invoices settled by debt deductions before the status was refreshed on write still read as «مدفوعة بالكامل».
    /// <summary>The payment status that the log shows: a debt cancelled by a return counts as settled.</summary>
    private static readonly string ShownPaymentStatus = $"""
        CASE WHEN s.Status = 'Completed' AND s.NetTotalMinor - s.PaidAmountMinor - {SaleDebtCancelledSql("s.Id")} <= 0
             THEN 'Paid' ELSE s.PaymentStatus END
        """;

    private static readonly string SaleHeaderColumns = $"""
        s.Id, s.PharmacyId, s.DeviceId, s.InvoiceNumber, s.SaleDateUtc, s.CustomerId, s.CustomerName,
        s.SubtotalMinor, s.DiscountMinor, s.DiscountReason, s.NetTotalMinor, s.PaidAmountMinor, s.ChangeAmountMinor,
        {ShownPaymentStatus}, s.PaymentMethod, s.ClientRequestId, s.Status, s.CashierUserId, u.FullName, s.CreatedAtUtc,
        s.VoidedAtUtc, s.VoidedByUserId, vu.FullName, s.VoidReason, cust.Code, u.Code, s.DueDate
        """;

    private const string SaleHeaderFrom = """
        FROM Sales s
        INNER JOIN Users u ON u.Id = s.CashierUserId
        LEFT JOIN Users vu ON vu.Id = s.VoidedByUserId
        LEFT JOIN Customers cust ON cust.Id = s.CustomerId
        """;

    public SalesRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    /// <summary>
    /// Completes a POS sale atomically: deducts batches using FEFO (First-Expired-First-Out),
    /// records what the book stock does not cover as a <see cref="SaleShortage"/>,
    /// snapshots UnitCostMinor per dispensed batch, writes immutable StockMovements, and enqueues
    /// a single self-contained Sale aggregate event into SyncOutbox.
    /// </summary>
    public Sale CompleteSale(SaleCheckoutRequest request)
    {
        if (request.Items.Count == 0)
            throw new ArgumentException("السلة فارغة. يرجى إضافة دواء واحد على الأقل.");
        if (string.IsNullOrWhiteSpace(request.CashierUserId))
            throw new ArgumentException("المستخدم غير محدد.");
        if (request.DiscountMinor < 0)
            throw new ArgumentException("الخصم لا يمكن أن يكون سالباً.");
        var discountReason = string.IsNullOrWhiteSpace(request.DiscountReason)
            ? null
            : request.DiscountReason.Trim();
        if (request.DiscountMinor > 0 && string.IsNullOrWhiteSpace(discountReason))
            throw new ArgumentException("أدخل سبب الخصم");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var cashier = UserAccess.Require(conn, tx, request.CashierUserId, PharmacyOperation.SaleCheckout);
            var clientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId)
                ? null
                : request.ClientRequestId.Trim();
            if (clientRequestId is not null)
            {
                var existing = FindSaleIdByClientRequest(conn, tx, clientRequestId);
                if (existing is not null)
                    return LoadSaleInTx(conn, tx, existing)!;
            }
            CashierCustody.RequireShift(conn, tx, request.CashierUserId);

            var now = UtcClock.NowIso();
            var saleDateUtc = request.SaleDateUtcOverride.HasValue
                ? UtcClock.ToIso(request.SaleDateUtcOverride.Value)
                : now;

            var (pharmacyId, deviceId, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(saleDateUtc).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"SaleInvoice_{year}");
            var invoiceNumber = $"INV-{deviceCode}-{year}-{seq:D6}";

            var saleId = Guid.NewGuid().ToString("D");
            var saleItems = new List<SaleItem>();
            var movements = new List<StockMovement>();
            var shortItems = new List<SaleItem>();
            long subtotalMinor = 0;

            string? customerId = string.IsNullOrWhiteSpace(request.CustomerId) ? null : request.CustomerId.Trim();
            string? customerName = string.IsNullOrWhiteSpace(request.CustomerName) ? null : request.CustomerName.Trim();
            string? customerCode = null;
            long customerBalance = 0;
            long customerCreditLimit = 0;
            if (customerId is not null)
            {
                using var custCmd = conn.CreateCommand();
                custCmd.Transaction = tx;
                custCmd.CommandText = "SELECT Name, BalanceMinor, CreditLimitMinor, Code FROM Customers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
                custCmd.Parameters.AddWithValue("@Id", customerId);
                using var cr = custCmd.ExecuteReader();
                if (!cr.Read())
                    throw new InvalidOperationException("العميل المحدد غير موجود.");
                customerName = cr.GetString(0);
                customerBalance = cr.GetInt64(1);
                customerCreditLimit = cr.GetInt64(2);
                customerCode = cr.IsDBNull(3) ? null : cr.GetString(3);
            }

            foreach (var reqItem in request.Items)
            {
                if (reqItem.Quantity <= 0)
                    throw new ArgumentException("الكمية يجب أن تكون أكبر من صفر.");
                if (reqItem.UnitPriceMinor < 0)
                    throw new ArgumentException("سعر البيع يجب أن يكون موجباً.");

                var packFactor = reqItem.PackagingFactor < 1 ? 1 : reqItem.PackagingFactor;
                var packName = string.IsNullOrWhiteSpace(reqItem.PackagingUnitNameAr)
                    ? PackagingUnitNames.Base
                    : reqItem.PackagingUnitNameAr.Trim();
                var packagingQty = reqItem.Quantity;
                var baseQty = PackagingUnitRules.ToBaseQuantity(reqItem.Quantity, packFactor);
                var baseUnitPrice = PackagingUnitRules.ToBaseUnitPrice(reqItem.UnitPriceMinor, packFactor);
                // The customer pays price × entered quantity; batch slices share it without losing the rounding remainder.
                var requestLineTotal = PackagingUnitRules.LineTotal(reqItem.UnitPriceMinor, packagingQty);

                // Lookup medicine name & short code
                string medicineName;
                string? medicineCode = null;
                using (var medCmd = conn.CreateCommand())
                {
                    medCmd.Transaction = tx;
                    medCmd.CommandText = "SELECT ArabicName, Code FROM Medicines WHERE Id = @Id AND DeletedAtUtc IS NULL;";
                    medCmd.Parameters.AddWithValue("@Id", reqItem.MedicineId);
                    using var mr = medCmd.ExecuteReader();
                    if (!mr.Read())
                        throw new InvalidOperationException("الدواء غير موجود في قاعدة البيانات.");
                    medicineName = mr.GetString(0);
                    medicineCode = mr.IsDBNull(1) ? null : mr.GetString(1);
                }

                // FEFO among sellable batches only. ExpiryDate is inclusive of today.
                var batches = new List<(string BatchId, int QtyRemaining, long UnitCostMinor)>();
                using (var batchCmd = conn.CreateCommand())
                {
                    batchCmd.Transaction = tx;
                    batchCmd.CommandText = """
                        SELECT Id, QuantityRemaining, UnitCostMinor
                        FROM MedicineBatches
                        WHERE MedicineId = @MedicineId
                          AND QuantityRemaining > 0
                          AND ExpiryDate >= @Today
                        ORDER BY ExpiryDate ASC, CreatedAtUtc ASC;
                        """;
                    batchCmd.Parameters.AddWithValue("@MedicineId", reqItem.MedicineId);
                    batchCmd.Parameters.AddWithValue("@Today", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    using var r = batchCmd.ExecuteReader();
                    while (r.Read())
                        batches.Add((r.GetString(0), r.GetInt32(1), r.GetInt64(2)));
                }

                var totalAvailable = batches.Sum(b => b.QtyRemaining);
                if (totalAvailable < baseQty)
                {
                    // The same medicine can be on several lines, in different units.
                    var alreadyShort = shortItems.Where(i => i.MedicineId == reqItem.MedicineId).Sum(i => i.Quantity);
                    var rejection = SaleShortageRules.Rejection(medicineName, baseQty, alreadyShort + baseQty - totalAvailable,
                        ExpiredQuantity(conn, tx, reqItem.MedicineId), MaxShortageQuantity(conn, tx));
                    if (rejection is not null)
                        throw new InvalidOperationException(rejection);
                }

                var remainingToDispense = baseQty;
                var firstSlice = true;
                foreach (var (batchId, qtyRemaining, unitCostMinor) in batches)
                {
                    if (remainingToDispense <= 0) break;
                    var take = Math.Min(remainingToDispense, qtyRemaining);
                    var takenBefore = baseQty - remainingToDispense;
                    remainingToDispense -= take;

                    using (var updBatch = conn.CreateCommand())
                    {
                        updBatch.Transaction = tx;
                        updBatch.CommandText = """
                            UPDATE MedicineBatches
                            SET QuantityRemaining = QuantityRemaining - @Take,
                                RowVersion = RowVersion + 1,
                                UpdatedAtUtc = @Now
                            WHERE Id = @BatchId
                              AND QuantityRemaining >= @Take;
                            """;
                        updBatch.Parameters.AddWithValue("@Take", take);
                        updBatch.Parameters.AddWithValue("@Now", now);
                        updBatch.Parameters.AddWithValue("@BatchId", batchId);
                        if (updBatch.ExecuteNonQuery() != 1)
                        {
                            throw new InvalidOperationException(
                                $"تعذر خصم الكمية من '{medicineName}' لأن رصيد التشغيلة لم يعد كافياً. لم يتم حفظ الفاتورة.");
                        }
                    }

                    var lineTotal = PackagingUnitRules.LineTotalShare(requestLineTotal, takenBefore, take, baseQty);
                    subtotalMinor += lineTotal;

                    saleItems.Add(new SaleItem
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        SaleId = saleId,
                        MedicineId = reqItem.MedicineId,
                        MedicineCode = medicineCode,
                        MedicineArabicName = medicineName,
                        BatchId = batchId,
                        Quantity = take,
                        UnitPriceMinor = baseUnitPrice,
                        UnitCostMinor = unitCostMinor,
                        LineTotalMinor = lineTotal,
                        PackagingUnitNameAr = packName,
                        PackagingQty = firstSlice ? packagingQty : null,
                        PackagingFactor = packFactor
                    });
                    firstSlice = false;

                    movements.Add(new StockMovement
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        PharmacyId = pharmacyId,
                        DeviceId = deviceId,
                        MedicineId = reqItem.MedicineId,
                        BatchId = batchId,
                        MovementType = StockMovementTypes.SaleOut,
                        QuantityDelta = -take,
                        UnitCostMinor = unitCostMinor,
                        ReferenceType = "Sale",
                        ReferenceId = saleId,
                        Notes = $"فاتورة بيع {invoiceNumber}",
                        OccurredAtUtc = saleDateUtc
                    });
                }

                if (remainingToDispense > 0)
                {
                    // Sold beyond the book stock: no batch and an estimated cost until the shortage is settled.
                    var lineTotal = PackagingUnitRules.LineTotalShare(
                        requestLineTotal, baseQty - remainingToDispense, remainingToDispense, baseQty);
                    subtotalMinor += lineTotal;
                    var shortItem = new SaleItem
                    {
                        SaleId = saleId,
                        MedicineId = reqItem.MedicineId,
                        MedicineCode = medicineCode,
                        MedicineArabicName = medicineName,
                        Quantity = remainingToDispense,
                        UnitPriceMinor = baseUnitPrice,
                        UnitCostMinor = EstimatedUnitCost(conn, tx, reqItem.MedicineId),
                        LineTotalMinor = lineTotal,
                        PackagingUnitNameAr = packName,
                        PackagingQty = firstSlice ? packagingQty : null,
                        PackagingFactor = packFactor
                    };
                    saleItems.Add(shortItem);
                    shortItems.Add(shortItem);
                }
            }

            if (request.DiscountMinor > subtotalMinor)
                throw new ArgumentException("قيمة الخصم أكبر من إجمالي الفاتورة.");
            var discountApprover = RequireDiscountApproval(conn, tx, cashier, request, subtotalMinor);

            var netTotalMinor = subtotalMinor - request.DiscountMinor;
            var paymentMethod = string.IsNullOrWhiteSpace(request.PaymentMethod) ? PaymentMethods.Cash : request.PaymentMethod;
            var tendered = request.ForeignTenderedMinor is { } foreignTender
                ? ExchangeRules.TenderValue(foreignTender, request.ExchangeRate, netTotalMinor)
                : request.PaidAmountMinor;
            var payment = SalePaymentRules.ComputeCheckoutPayment(netTotalMinor, tendered, customerId is not null, paymentMethod);
            if (customerId is not null && payment.RemainingMinor > 0)
            {
                var credit = CustomerCreditRules.Evaluate(customerCreditLimit, customerBalance, payment.RemainingMinor);
                if (credit.Exceeds
                    && CustomerCreditRules.NormalizeMode(ReadAppSetting(conn, tx, "CreditLimitMode")) == CustomerCreditRules.ModeBlock)
                {
                    throw new InvalidOperationException(CustomerCreditRules.BlockedMessage(
                        credit, LedgerWriter.CurrencySymbol(conn, tx)));
                }
            }

            string? cashierName = null;
            string? cashierCode = null;
            using (var uCmd = conn.CreateCommand())
            {
                uCmd.Transaction = tx;
                uCmd.CommandText = "SELECT FullName, Code FROM Users WHERE Id = @Id;";
                uCmd.Parameters.AddWithValue("@Id", request.CashierUserId);
                using var ur = uCmd.ExecuteReader();
                if (ur.Read())
                {
                    cashierName = ur.IsDBNull(0) ? null : ur.GetString(0);
                    cashierCode = ur.IsDBNull(1) ? null : ur.GetString(1);
                }
            }

            var sale = new Sale
            {
                Id = saleId,
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                InvoiceNumber = invoiceNumber,
                SaleDateUtc = saleDateUtc,
                CustomerId = customerId,
                CustomerCode = customerCode,
                CustomerName = customerName,
                SubtotalMinor = subtotalMinor,
                DiscountMinor = request.DiscountMinor,
                DiscountReason = discountReason,
                NetTotalMinor = netTotalMinor,
                PaidAmountMinor = payment.AppliedPaidMinor,
                ChangeAmountMinor = payment.ChangeMinor,
                PaymentStatus = payment.PaymentStatus,
                PaymentMethod = paymentMethod,
                ClientRequestId = clientRequestId,
                DueDate = customerId is not null && payment.RemainingMinor > 0
                    ? request.DueDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                    : null,
                Status = SaleStatuses.Completed,
                CashierUserId = request.CashierUserId,
                CashierCode = cashierCode,
                CashierFullName = cashierName,
                CreatedAtUtc = now,
                Items = saleItems
            };

            using (var insSale = conn.CreateCommand())
            {
                insSale.Transaction = tx;
                insSale.CommandText = """
                    INSERT INTO Sales (
                        Id, PharmacyId, DeviceId, InvoiceNumber, SaleDateUtc, CustomerId, CustomerName,
                        SubtotalMinor, DiscountMinor, DiscountReason, NetTotalMinor, PaidAmountMinor, ChangeAmountMinor,
                        PaymentStatus, PaymentMethod, ClientRequestId, Status, CashierUserId, CreatedAtUtc, DueDate
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @InvoiceNumber, @SaleDateUtc, @CustomerId, @CustomerName,
                        @SubtotalMinor, @DiscountMinor, @DiscountReason, @NetTotalMinor, @PaidAmountMinor, @ChangeAmountMinor,
                        @PaymentStatus, @PaymentMethod, @ClientRequestId, @Status, @CashierUserId, @Now, @DueDate
                    );
                    """;
                insSale.Parameters.AddWithValue("@Id", sale.Id);
                insSale.Parameters.AddWithValue("@PharmacyId", sale.PharmacyId);
                insSale.Parameters.AddWithValue("@DeviceId", sale.DeviceId);
                insSale.Parameters.AddWithValue("@InvoiceNumber", sale.InvoiceNumber);
                insSale.Parameters.AddWithValue("@SaleDateUtc", sale.SaleDateUtc);
                insSale.Parameters.AddWithValue("@CustomerId", (object?)sale.CustomerId ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@CustomerName", (object?)sale.CustomerName ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@SubtotalMinor", sale.SubtotalMinor);
                insSale.Parameters.AddWithValue("@DiscountMinor", sale.DiscountMinor);
                insSale.Parameters.AddWithValue("@DiscountReason", (object?)sale.DiscountReason ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@NetTotalMinor", sale.NetTotalMinor);
                insSale.Parameters.AddWithValue("@PaidAmountMinor", sale.PaidAmountMinor);
                insSale.Parameters.AddWithValue("@ChangeAmountMinor", sale.ChangeAmountMinor);
                insSale.Parameters.AddWithValue("@PaymentStatus", sale.PaymentStatus);
                insSale.Parameters.AddWithValue("@PaymentMethod", sale.PaymentMethod);
                insSale.Parameters.AddWithValue("@ClientRequestId", (object?)sale.ClientRequestId ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@Status", sale.Status);
                insSale.Parameters.AddWithValue("@CashierUserId", sale.CashierUserId);
                insSale.Parameters.AddWithValue("@Now", now);
                insSale.Parameters.AddWithValue("@DueDate", (object?)sale.DueDate ?? DBNull.Value);
                insSale.ExecuteNonQuery();
            }

            SalePayment? checkoutPayment = null;
            if (payment.AppliedPaidMinor > 0)
            {
                checkoutPayment = InsertPaymentWithAllocation(
                    conn, tx,
                    customerId,
                    payment.AppliedPaidMinor,
                    paymentMethod,
                    saleDateUtc,
                    request.CashierUserId,
                    notes: $"دفعة عند البيع {invoiceNumber}",
                    clientRequestId: clientRequestId is null ? null : $"sale-init:{clientRequestId}",
                    saleId,
                    now,
                    request.FinancialAccountId,
                    request.ForeignTenderedMinor,
                    request.ExchangeRate);
            }

            if (customerId is not null && payment.RemainingMinor > 0)
            {
                AdjustCustomerBalance(conn, tx, customerId, payment.RemainingMinor, now);
            }

            foreach (var item in saleItems)
            {
                using var insItem = conn.CreateCommand();
                insItem.Transaction = tx;
                insItem.CommandText = """
                    INSERT INTO SaleItems (
                        Id, SaleId, MedicineId, BatchId, Quantity,
                        UnitPriceMinor, UnitCostMinor, LineTotalMinor,
                        PackagingUnitNameAr, PackagingQty, PackagingFactor
                    ) VALUES (
                        @Id, @SaleId, @MedicineId, @BatchId, @Quantity,
                        @UnitPriceMinor, @UnitCostMinor, @LineTotalMinor,
                        @PackagingUnitNameAr, @PackagingQty, @PackagingFactor
                    );
                    """;
                insItem.Parameters.AddWithValue("@Id", item.Id);
                insItem.Parameters.AddWithValue("@SaleId", item.SaleId);
                insItem.Parameters.AddWithValue("@MedicineId", item.MedicineId);
                insItem.Parameters.AddWithValue("@BatchId", (object?)item.BatchId ?? DBNull.Value);
                insItem.Parameters.AddWithValue("@Quantity", item.Quantity);
                insItem.Parameters.AddWithValue("@UnitPriceMinor", item.UnitPriceMinor);
                insItem.Parameters.AddWithValue("@UnitCostMinor", item.UnitCostMinor);
                insItem.Parameters.AddWithValue("@LineTotalMinor", item.LineTotalMinor);
                insItem.Parameters.AddWithValue("@PackagingUnitNameAr", (object?)item.PackagingUnitNameAr ?? DBNull.Value);
                insItem.Parameters.AddWithValue("@PackagingQty", (object?)item.PackagingQty ?? DBNull.Value);
                insItem.Parameters.AddWithValue("@PackagingFactor", item.PackagingFactor < 1 ? 1 : item.PackagingFactor);
                insItem.ExecuteNonQuery();
            }

            foreach (var item in shortItems)
                InsertShortage(conn, tx, item, now);

            foreach (var movement in movements)
                StockLedger.Insert(conn, tx, movement);

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Sale, sale.Id, SyncOperations.Append, new
            {
                Sale = sale,
                StockMovements = movements
            });

            UserActivityRepository.Insert(conn, tx, request.CashierUserId, UserActivityActions.SaleCompleted,
                sale.DiscountMinor > 0
                    ? $"فاتورة {sale.InvoiceNumber} — خصم: {ActivityChanges.Amount(sale.DiscountMinor, LedgerWriter.CurrencySymbol(conn, tx))}، السبب: {sale.DiscountReason}"
                        + (discountApprover is null ? "" : $"، وافق عليه: {discountApprover.FullName}")
                    : $"فاتورة {sale.InvoiceNumber}");

            AccountingPoster.PostSale(conn, tx, sale);
            if (checkoutPayment is not null)
                AccountingPoster.PostSalePayment(conn, tx, checkoutPayment);

            FinancialAccountLabelLookup.AttachToSale(conn, tx, sale);
            return sale;
        });
    }

    public void VoidSale(string saleId, string reason, string? actingUserId = null)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            throw new InvalidOperationException(SaleVoidRules.NotFoundMessage);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException(SaleVoidRules.ReasonRequiredMessage);
        var trimmedReason = reason.Trim();

        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SaleVoid);
            if (SaleHasReturn(conn, tx, saleId))
                throw new InvalidOperationException(SaleVoidRules.HasReturnMessage);
            if (SaleHasQuickDebtDeduction(conn, tx, saleId))
                throw new InvalidOperationException(SaleVoidRules.HasDebtDeductionMessage);
            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);

            using (var claim = conn.CreateCommand())
            {
                claim.Transaction = tx;
                claim.CommandText = """
                    UPDATE Sales
                    SET Status = @Voided,
                        VoidedAtUtc = @Now,
                        VoidedByUserId = @UserId,
                        VoidReason = @Reason
                    WHERE Id = @Id
                      AND Status = @Completed
                      AND PaidAmountMinor = 0;
                    """;
                claim.Parameters.AddWithValue("@Voided", SaleStatuses.Voided);
                claim.Parameters.AddWithValue("@Now", now);
                claim.Parameters.AddWithValue("@UserId", actor.Id);
                claim.Parameters.AddWithValue("@Reason", trimmedReason);
                claim.Parameters.AddWithValue("@Id", saleId);
                claim.Parameters.AddWithValue("@Completed", SaleStatuses.Completed);
                if (claim.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(ExplainVoidRejection(conn, tx, saleId));
            }

            string invoiceNumber;
            string? customerId;
            long remainingMinor;
            using (var header = conn.CreateCommand())
            {
                header.Transaction = tx;
                header.CommandText = $"""
                    SELECT InvoiceNumber, CustomerId, NetTotalMinor, PaidAmountMinor, {SaleDebtCancelledSql("Sales.Id")}
                    FROM Sales WHERE Id = @Id;
                    """;
                header.Parameters.AddWithValue("@Id", saleId);
                using var r = header.ExecuteReader();
                if (!r.Read())
                    throw new InvalidOperationException(SaleVoidRules.NotFoundMessage);
                invoiceNumber = r.GetString(0);
                customerId = r.IsDBNull(1) ? null : r.GetString(1);
                var net = r.GetInt64(2);
                var paid = r.GetInt64(3);
                var debtCancelled = r.GetInt64(4);
                if (paid != 0)
                    throw new InvalidOperationException(SaleVoidRules.CollectedRejectionMessage(net, paid));
                if (debtCancelled != 0)
                    throw new InvalidOperationException(SaleVoidRules.HasDebtDeductionMessage);
                // Only what the customer still owes on this invoice leaves their balance.
                remainingMinor = net - paid - debtCancelled;
            }

            var items = new List<(string MedicineId, string? BatchId, int Qty, long Cost)>();
            using (var getItems = conn.CreateCommand())
            {
                getItems.Transaction = tx;
                getItems.CommandText = $"SELECT MedicineId, BatchId, Quantity, UnitCostMinor, {OpenShortageSql("SaleItems.Id")} FROM SaleItems WHERE SaleId = @SaleId;";
                getItems.Parameters.AddWithValue("@SaleId", saleId);
                using var r = getItems.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(1) && r.GetInt32(4) == 0)
                        throw new InvalidOperationException(SaleVoidRules.MissingBatchLinkMessage);
                    items.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2), r.GetInt64(3)));
                }
            }

            var movements = new List<StockMovement>();
            long costRounding = 0;
            foreach (var (medicineId, batchId, qty, cost) in items)
            {
                // Never deducted, so there is nothing to put back.
                if (batchId is null)
                    continue;
                costRounding += AddBatchQuantity(conn, tx, batchId, qty, now, cost, SaleVoidRules.MissingBatchMessage);

                var mov = new StockMovement
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PharmacyId = pharmacyId,
                    DeviceId = deviceId,
                    MedicineId = medicineId,
                    BatchId = batchId,
                    MovementType = StockMovementTypes.SaleVoidIn,
                    QuantityDelta = qty,
                    UnitCostMinor = cost,
                    ReferenceType = "SaleVoid",
                    ReferenceId = saleId,
                    Notes = trimmedReason,
                    OccurredAtUtc = now
                };
                movements.Add(mov);
                StockLedger.Insert(conn, tx, mov);
            }

            if (customerId is not null && remainingMinor > 0)
                AdjustCustomerBalance(conn, tx, customerId, -remainingMinor, now);

            long voidCogs = 0;
            foreach (var item in items)
                voidCogs += item.Cost * item.Qty;
            AccountingPoster.PostSaleVoid(conn, tx, saleId, invoiceNumber, customerId, remainingMinor, voidCogs, actor.Id, now, costRounding);
            CloseShortagesOfVoidedSale(conn, tx, saleId, invoiceNumber, actor.Id, now);

            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.SaleVoided,
                $"فاتورة {invoiceNumber}: {trimmedReason}");

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Sale, saleId, SyncOperations.Upsert, new
            {
                SaleId = saleId,
                Status = SaleStatuses.Voided,
                VoidedAtUtc = now,
                VoidedByUserId = actor.Id,
                Reason = trimmedReason,
                StockMovements = movements
            });
        });
    }

    /// <summary>Above the limit in the settings, a discount is given by a manager or approved by one.</summary>
    /// <returns>The approver, or null when no approval was needed.</returns>
    private static User? RequireDiscountApproval(
        SqliteConnection conn, SqliteTransaction tx, User cashier, SaleCheckoutRequest request, long subtotalMinor)
    {
        var limit = SaleAlertRules.ParseDiscountAlertPercent(LedgerWriter.ReadSetting(conn, tx, "DiscountAlertPercent"));
        if (!SaleAlertRules.ExceedsDiscountThreshold(request.DiscountMinor, subtotalMinor, limit)
            || OperationAuthorization.IsAllowed(cashier, PharmacyOperation.SaleDiscountApprove))
            return null;
        if (string.IsNullOrWhiteSpace(request.DiscountApprovedByUserId))
            throw new InvalidOperationException(SaleAlertRules.DiscountApprovalRequiredMessage(
                SaleAlertRules.DiscountPercent(request.DiscountMinor, subtotalMinor), limit));
        var approver = UserAccess.Load(conn, tx, request.DiscountApprovedByUserId.Trim());
        return OperationAuthorization.IsAllowed(approver, PharmacyOperation.SaleDiscountApprove)
            ? approver
            : throw new InvalidOperationException(SaleAlertRules.DiscountApproverInvalidMessage);
    }

    public List<Sale> Search(SaleHistoryQuery query)
    {
        var limit = query.Limit <= 0
            ? SaleVoidRules.MaxHistoryResults
            : Math.Min(query.Limit, SaleVoidRules.MaxHistoryResults);

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var where = BuildHistoryFilter(cmd, query);
        cmd.CommandText = $"""
            SELECT {SaleHeaderColumns}
            {SaleHeaderFrom}
            {where}
            ORDER BY {HistoryOrder(query.Sort)}s.SaleDateUtc DESC, s.InvoiceNumber DESC
            LIMIT @Limit OFFSET @Offset;
            """;
        // Names in alphabetical order: SQLite itself compares character codes, which puts أ and إ before ا.
        conn.CreateCollation("NAMES", (a, b) => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase));
        cmd.Parameters.AddWithValue("@Limit", limit);
        cmd.Parameters.AddWithValue("@Offset", Math.Max(0, query.Offset));

        var list = new List<Sale>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(MapSaleHeader(r));
        return list;
    }

    private static string HistoryOrder(SaleHistorySort sort) => sort switch
    {
        SaleHistorySort.Newest => "",
        SaleHistorySort.Oldest => "s.SaleDateUtc, s.InvoiceNumber, ",
        // Cash customers have no name: they come after the named ones in both directions.
        SaleHistorySort.CustomerAscending => "TRIM(IFNULL(s.CustomerName, '')) = '', s.CustomerName COLLATE NAMES, ",
        SaleHistorySort.CustomerDescending => "TRIM(IFNULL(s.CustomerName, '')) = '', s.CustomerName COLLATE NAMES DESC, ",
        SaleHistorySort.NetHighest => "s.NetTotalMinor DESC, ",
        SaleHistorySort.NetLowest => "s.NetTotalMinor, ",
        SaleHistorySort.CashierAscending => "u.FullName COLLATE NAMES, ",
        SaleHistorySort.UnpaidFirst => $"CASE {ShownPaymentStatus} WHEN 'Unpaid' THEN 0 WHEN 'Partial' THEN 1 ELSE 2 END, ",
        SaleHistorySort.PaidFirst => $"CASE {ShownPaymentStatus} WHEN 'Paid' THEN 0 WHEN 'Partial' THEN 1 ELSE 2 END, ",
        SaleHistorySort.InvoiceNumber => "s.InvoiceNumber, ",
        SaleHistorySort.VoidedFirst => "s.Status <> 'Voided', ",
        _ => throw new ArgumentOutOfRangeException(nameof(sort))
    };

    /// <summary>Total rows matching the history filters (ignores Limit/Offset).</summary>
    public int CountSearch(SaleHistoryQuery query)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var where = BuildHistoryFilter(cmd, query);
        cmd.CommandText = $"SELECT COUNT(*) {SaleHeaderFrom} {where};";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Local calendar dates of the oldest and newest invoice, or nulls when there are none.</summary>
    public (DateTime? OldestLocal, DateTime? NewestLocal) GetSaleDateBounds()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MIN(SaleDateUtc), MAX(SaleDateUtc) FROM Sales;";
        using var r = cmd.ExecuteReader();
        if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
            return (null, null);
        return (ToLocalDate(r.GetString(0)), ToLocalDate(r.GetString(1)));

        static DateTime ToLocalDate(string iso) =>
            DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)
                .ToLocalTime().Date;
    }

    private static string BuildHistoryFilter(SqliteCommand cmd, SaleHistoryQuery query)
    {
        if (query.Status is { Length: > 0 } status
            && status != SaleStatuses.Completed
            && status != SaleStatuses.Voided)
            throw new ArgumentException("حالة الفاتورة غير معروفة.");

        var (fromIso, toIso) = ToLocalDateRange(query.LocalFrom, query.LocalTo);
        var text = string.IsNullOrWhiteSpace(query.Text) ? null : query.Text.Trim();
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        var statusFilter = "";
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            statusFilter = "AND s.Status = @Status";
            cmd.Parameters.AddWithValue("@Status", query.Status);
        }
        var textFilter = "";
        if (text is not null)
        {
            var norm = HumanIdRules.NormalizeSearchQuery(text);
            var hasCustCanonical = HumanIdRules.TryCanonicalize(text, out var custCanonical, HumanIdRules.CustomerPrefix);
            var hasEmpCanonical = HumanIdRules.TryCanonicalize(text, out var empCanonical, HumanIdRules.EmployeePrefix);
            textFilter = """
                AND (
                    s.InvoiceNumber LIKE @Text ESCAPE '\'
                    OR s.InvoiceNumber LIKE @NormText ESCAPE '\'
                    OR IFNULL(s.CustomerName, '') LIKE @Text ESCAPE '\'
                    OR IFNULL(cust.Code, '') LIKE @NormText ESCAPE '\'
                    OR (@ExactCustCode IS NOT NULL AND cust.Code = @ExactCustCode)
                    OR u.Code LIKE @NormText ESCAPE '\'
                    OR (@ExactEmpCode IS NOT NULL AND u.Code = @ExactEmpCode)
                    OR EXISTS (
                        SELECT 1 FROM SaleReturns sr
                        WHERE sr.SaleId = s.Id AND sr.ReturnNumber LIKE @NormText ESCAPE '\'
                    )
                    OR EXISTS (
                        SELECT 1 FROM QuickSaleReturnSales qs
                        INNER JOIN QuickSaleReturns qr ON qr.Id = qs.QuickSaleReturnId
                        WHERE qs.SaleId = s.Id AND qr.ReturnNumber LIKE @NormText ESCAPE '\'
                    )
                )
                """;
            cmd.Parameters.AddWithValue("@Text", "%" + EscapeLike(text) + "%");
            cmd.Parameters.AddWithValue("@NormText", "%" + EscapeLike(norm) + "%");
            cmd.Parameters.AddWithValue("@ExactCustCode", hasCustCanonical ? custCanonical : DBNull.Value);
            cmd.Parameters.AddWithValue("@ExactEmpCode", hasEmpCanonical ? empCanonical : DBNull.Value);
        }
        return $"""
            WHERE s.SaleDateUtc >= @From AND s.SaleDateUtc < @To
              {statusFilter}
              {textFilter}
            """;
    }

    private static string ExplainVoidRejection(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Status, PaidAmountMinor, NetTotalMinor FROM Sales WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return SaleVoidRules.NotFoundMessage;
        if (r.GetString(0) == SaleStatuses.Voided)
            return SaleVoidRules.AlreadyVoidedMessage;
        if (r.GetInt64(1) > 0)
            return SaleVoidRules.CollectedRejectionMessage(r.GetInt64(2), r.GetInt64(1));
        return SaleVoidRules.NotVoidableMessage;
    }

    private static bool SaleHasReturn(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT 1 FROM SaleReturns WHERE SaleId = @Id
            UNION ALL
            SELECT 1 FROM QuickSaleReturnAllocations WHERE SaleId = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool SaleHasQuickDebtDeduction(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM QuickSaleReturnSales WHERE SaleId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Re-derives the cached payment status from net, collected money and debt deductions.</summary>
    internal static void RefreshSalePaymentStatus(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        long net, paid, debt;
        using (var read = conn.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = $"""
                SELECT NetTotalMinor, PaidAmountMinor, {SaleDebtCancelledSql("Sales.Id")}
                FROM Sales WHERE Id = @Id AND Status = 'Completed';
                """;
            read.Parameters.AddWithValue("@Id", saleId);
            using var r = read.ExecuteReader();
            if (!r.Read())
                return;
            net = r.GetInt64(0);
            paid = r.GetInt64(1);
            debt = r.GetInt64(2);
        }

        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = "UPDATE Sales SET PaymentStatus = @Status WHERE Id = @Id AND PaymentStatus <> @Status;";
        upd.Parameters.AddWithValue("@Status", SalePaymentRules.StatusFromSettlement(net, paid, debt));
        upd.Parameters.AddWithValue("@Id", saleId);
        upd.ExecuteNonQuery();
    }

    private static (string FromIso, string ToExclusiveIso) ToLocalDateRange(DateTime localFrom, DateTime localTo)
    {
        var start = localFrom.Date;
        var end = localTo.Date;
        if (end < start)
            (start, end) = (end, start);

        var startUtc = DateTime.SpecifyKind(start, DateTimeKind.Local).ToUniversalTime();
        var endUtc = DateTime.SpecifyKind(end.AddDays(1), DateTimeKind.Local).ToUniversalTime();
        return (UtcClock.ToIso(startUtc), UtcClock.ToIso(endUtc));
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public Sale? GetById(string saleId)
    {
        using var conn = _factory.OpenConnection();
        return LoadSaleInTx(conn, null, saleId);
    }

    public List<Sale> GetRecent(int limit = 25)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SaleHeaderColumns}
            {SaleHeaderFrom}
            ORDER BY s.SaleDateUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);

        var list = new List<Sale>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(MapSaleHeader(r));
        return list;
    }

    public List<Sale> GetSalesForCustomer(string customerId, bool outstandingOnly = false)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SaleHeaderColumns}
            {SaleHeaderFrom}
            WHERE s.CustomerId = @CustomerId
              AND s.Status = 'Completed'
              {(outstandingOnly ? $"AND s.NetTotalMinor - s.PaidAmountMinor - {SaleDebtCancelledSql("s.Id")} > 0" : "")}
            ORDER BY s.SaleDateUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@CustomerId", customerId);
        var list = new List<Sale>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(MapSaleHeader(r));
        return list;
    }

    public List<SalePayment> GetPaymentsForCustomer(string customerId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, p.CustomerId, c.Name, p.AmountMinor, p.PaymentMethod, p.PaidAtUtc,
                   p.RecordedByUserId, u.FullName, p.Notes, p.ClientRequestId, p.CreatedAtUtc, p.FinancialAccountId,
                   fa.NameAr, fa.IsActive, p.PaymentNumber, c.Code, fa.Code,
                   p.CurrencyCode, p.ForeignMinor, p.ExchangeRate, p.ChangeMinor
            FROM SalePayments p
            LEFT JOIN Customers c ON c.Id = p.CustomerId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE p.CustomerId = @CustomerId
            ORDER BY p.PaidAtUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@CustomerId", customerId);
        var list = new List<SalePayment>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SalePayment
            {
                Id = r.GetString(0),
                CustomerId = r.IsDBNull(1) ? null : r.GetString(1),
                CustomerName = r.IsDBNull(2) ? null : r.GetString(2),
                AmountMinor = r.GetInt64(3),
                PaymentMethod = r.GetString(4),
                PaidAtUtc = r.GetString(5),
                RecordedByUserId = r.GetString(6),
                RecordedByFullName = r.GetString(7),
                Notes = r.IsDBNull(8) ? null : r.GetString(8),
                ClientRequestId = r.IsDBNull(9) ? null : r.GetString(9),
                CreatedAtUtc = r.GetString(10),
                FinancialAccountId = r.IsDBNull(11) ? null : r.GetString(11),
                FinancialAccountNameAr = FinancialAccountLabelLookup.ReadName(r, 12),
                FinancialAccountIsActive = FinancialAccountLabelLookup.ReadIsActive(r, 13),
                PaymentNumber = r.FieldCount > 14 && !r.IsDBNull(14) ? r.GetString(14) : string.Empty,
                CustomerCode = r.FieldCount > 15 && !r.IsDBNull(15) ? r.GetString(15) : null,
                FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(r, 16),
                CurrencyCode = r.IsDBNull(17) ? null : r.GetString(17),
                ForeignMinor = r.IsDBNull(18) ? null : r.GetInt64(18),
                ExchangeRate = r.IsDBNull(19) ? null : ExchangeRules.ParseRate(r.GetString(19)),
                ChangeMinor = r.GetInt64(20)
            });
        }

        foreach (var payment in list)
            payment.Allocations = LoadAllocations(conn, payment.Id);

        return list;
    }

    public CustomerAccount GetCustomerAccount(string customerId)
    {
        using var conn = _factory.OpenConnection();
        using var custCmd = conn.CreateCommand();
        custCmd.CommandText = """
            SELECT Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc, CreditLimitMinor, Code
            FROM Customers WHERE Id = @Id LIMIT 1;
            """;
        custCmd.Parameters.AddWithValue("@Id", customerId);
        using var cr = custCmd.ExecuteReader();
        if (!cr.Read())
            throw new InvalidOperationException("العميل غير موجود.");

        var customer = new Customer
        {
            Id = cr.GetString(0),
            Name = cr.GetString(1),
            Phone = cr.IsDBNull(2) ? null : cr.GetString(2),
            Address = cr.IsDBNull(3) ? null : cr.GetString(3),
            Notes = cr.IsDBNull(4) ? null : cr.GetString(4),
            BalanceMinor = cr.GetInt64(5),
            RowVersion = cr.GetInt64(6),
            CreatedAtUtc = cr.GetString(7),
            UpdatedAtUtc = cr.GetString(8),
            DeletedAtUtc = cr.IsDBNull(9) ? null : cr.GetString(9),
            CreditLimitMinor = cr.GetInt64(10),
            Code = cr.FieldCount > 11 && !cr.IsDBNull(11) ? cr.GetString(11) : string.Empty
        };
        cr.Close();

        var sales = GetSalesForCustomer(customerId);
        ApplyReturnDebt(conn, customerId, sales);
        customer.TotalSalesMinor = sales.Sum(s => s.NetTotalMinor);
        customer.TotalPaidMinor = sales.Sum(s => s.PaidAmountMinor);
        customer.SalesCount = sales.Count;
        var openingDebt = LoadOpeningDebt(conn, customerId);

        return new CustomerAccount
        {
            Customer = customer,
            Sales = sales,
            OutstandingSales = sales.Where(s => s.CollectibleRemainingMinor > 0).ToList(),
            Payments = GetPaymentsForCustomer(customerId),
            OpeningDebt = openingDebt
        };
    }

    private static CustomerOpeningDebt? LoadOpeningDebt(SqliteConnection conn, string customerId, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, CustomerId, AmountMinor, PaidAmountMinor, ClientRequestId,
                   RecordedByUserId, CreatedAtUtc, UpdatedAtUtc
            FROM CustomerOpeningDebts
            WHERE CustomerId = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;
        return new CustomerOpeningDebt
        {
            Id = r.GetString(0),
            CustomerId = r.GetString(1),
            AmountMinor = r.GetInt64(2),
            PaidAmountMinor = r.GetInt64(3),
            ClientRequestId = r.IsDBNull(4) ? null : r.GetString(4),
            RecordedByUserId = r.GetString(5),
            CreatedAtUtc = r.GetString(6),
            UpdatedAtUtc = r.GetString(7)
        };
    }

    /// <summary>
    /// Records a subsequent customer payment with explicit per-invoice allocations.
    /// Updates sale paid amounts/status and customer cached balance atomically.
    /// </summary>
    public SalePayment RecordCustomerPayment(CustomerPaymentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerId))
            throw new ArgumentException("العميل مطلوب لتسجيل الدفعة.");
        if (string.IsNullOrWhiteSpace(request.RecordedByUserId))
            throw new ArgumentException("المستخدم غير محدد.");

        SalePaymentRules.ValidateAllocations(
            request.AmountMinor,
            request.Allocations.Select(a => ((string?)a.SaleId, a.OpeningDebtId, a.AmountMinor)).ToList());

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, request.RecordedByUserId, PharmacyOperation.CustomerWrite);
            return PostPreparedCustomerPayment(conn, tx, request);
        });
    }

    /// <summary>
    /// Collects a lump sum against the customer's oldest collectible debt.
    /// Allocations are calculated after the write lock is taken.
    /// </summary>
    public SalePayment CollectOutstandingDebt(
        string customerId,
        long amountMinor,
        string paymentMethod,
        string recordedByUserId,
        string? notes = null,
        string? clientRequestId = null,
        string? financialAccountId = null,
        long? foreignMinor = null,
        decimal exchangeRate = 0)
    {
        if (string.IsNullOrWhiteSpace(customerId))
            throw new ArgumentException("العميل مطلوب لتسجيل الدفعة.");
        if (string.IsNullOrWhiteSpace(recordedByUserId))
            throw new ArgumentException("المستخدم غير محدد.");
        if (amountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, recordedByUserId, PharmacyOperation.CustomerDebtCollect);
            var requestId = string.IsNullOrWhiteSpace(clientRequestId) ? null : clientRequestId.Trim();
            if (requestId is not null)
            {
                var existingId = FindPaymentIdByClientRequest(conn, tx, requestId);
                if (existingId is not null)
                    return LoadPaymentInTx(conn, tx, existingId)!;
            }

            var allocations = SalePaymentRules.AllocateOldestFirst(amountMinor, LoadCollectibleObligations(conn, tx, customerId));
            return PostPreparedCustomerPayment(conn, tx, new CustomerPaymentRequest
            {
                CustomerId = customerId,
                AmountMinor = amountMinor,
                PaymentMethod = string.IsNullOrWhiteSpace(paymentMethod) ? PaymentMethods.Cash : paymentMethod,
                FinancialAccountId = financialAccountId,
                ForeignMinor = foreignMinor,
                ExchangeRate = exchangeRate,
                RecordedByUserId = recordedByUserId,
                Notes = notes,
                ClientRequestId = requestId,
                Allocations = allocations
            });
        });
    }

    private static List<SalePaymentRules.CollectibleObligation> LoadCollectibleObligations(
        SqliteConnection conn,
        SqliteTransaction tx,
        string customerId)
    {
        var list = new List<SalePaymentRules.CollectibleObligation>();
        using (var debt = conn.CreateCommand())
        {
            debt.Transaction = tx;
            debt.CommandText = """
                SELECT Id, CreatedAtUtc, AmountMinor - PaidAmountMinor
                FROM CustomerOpeningDebts
                WHERE CustomerId = @CustomerId
                  AND AmountMinor - PaidAmountMinor > 0;
                """;
            debt.Parameters.AddWithValue("@CustomerId", customerId);
            using var reader = debt.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SalePaymentRules.CollectibleObligation(
                    null,
                    reader.GetString(0),
                    reader.GetString(1),
                    0,
                    reader.GetInt64(2)));
            }
        }

        using var sales = conn.CreateCommand();
        sales.Transaction = tx;
        sales.CommandText = $"""
            SELECT Id, SaleDateUtc, rowid,
                   NetTotalMinor - PaidAmountMinor - {SaleDebtCancelledSql("Sales.Id")}
            FROM Sales
            WHERE CustomerId = @CustomerId
              AND Status = 'Completed'
              AND NetTotalMinor - PaidAmountMinor - {SaleDebtCancelledSql("Sales.Id")} > 0
            ORDER BY SaleDateUtc, rowid;
            """;
        sales.Parameters.AddWithValue("@CustomerId", customerId);
        using var saleReader = sales.ExecuteReader();
        while (saleReader.Read())
        {
            list.Add(new SalePaymentRules.CollectibleObligation(
                saleReader.GetString(0),
                null,
                saleReader.GetString(1),
                saleReader.GetInt64(2),
                saleReader.GetInt64(3)));
        }

        return list;
    }

    private static SalePayment PostPreparedCustomerPayment(
        SqliteConnection conn,
        SqliteTransaction tx,
        CustomerPaymentRequest request)
    {
        SalePaymentRules.ValidateAllocations(
            request.AmountMinor,
            request.Allocations.Select(a => ((string?)a.SaleId, a.OpeningDebtId, a.AmountMinor)).ToList());
            var clientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId)
                ? null
                : request.ClientRequestId.Trim();
            if (clientRequestId is not null)
            {
                var existingId = FindPaymentIdByClientRequest(conn, tx, clientRequestId);
                if (existingId is not null)
                    return LoadPaymentInTx(conn, tx, existingId)!;
            }
            CashierCustody.RequireShift(conn, tx, request.RecordedByUserId);

            using (var cust = conn.CreateCommand())
            {
                cust.Transaction = tx;
                cust.CommandText = "SELECT 1 FROM Customers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
                cust.Parameters.AddWithValue("@Id", request.CustomerId);
                if (cust.ExecuteScalar() is null)
                    throw new InvalidOperationException("العميل غير موجود.");
            }

            var now = UtcClock.NowIso();
            foreach (var alloc in request.Allocations)
            {
                if (!string.IsNullOrWhiteSpace(alloc.OpeningDebtId))
                {
                    using var debtCmd = conn.CreateCommand();
                    debtCmd.Transaction = tx;
                    debtCmd.CommandText = """
                        SELECT CustomerId, AmountMinor, PaidAmountMinor
                        FROM CustomerOpeningDebts WHERE Id = @Id;
                        """;
                    debtCmd.Parameters.AddWithValue("@Id", alloc.OpeningDebtId);
                    using var debtReader = debtCmd.ExecuteReader();
                    if (!debtReader.Read())
                        throw new InvalidOperationException("الدين الافتتاحي غير موجود.");
                    if (!string.Equals(debtReader.GetString(0), request.CustomerId, StringComparison.Ordinal))
                        throw new InvalidOperationException("الدين الافتتاحي لا يخص هذا العميل.");
                    var remaining = debtReader.GetInt64(1) - debtReader.GetInt64(2);
                    SalePaymentRules.ValidateSubsequentPayment(alloc.AmountMinor, remaining);
                    continue;
                }

                using var saleCmd = conn.CreateCommand();
                saleCmd.Transaction = tx;
                saleCmd.CommandText = $"""
                    SELECT NetTotalMinor, PaidAmountMinor, CustomerId, Status,
                           {SaleDebtCancelledSql("Sales.Id")}
                    FROM Sales WHERE Id = @Id;
                    """;
                saleCmd.Parameters.AddWithValue("@Id", alloc.SaleId);
                using var r = saleCmd.ExecuteReader();
                if (!r.Read())
                    throw new InvalidOperationException("فاتورة البيع غير موجودة.");
                if (r.GetString(3) == SaleStatuses.Voided)
                    throw new InvalidOperationException("لا يمكن الدفع على فاتورة ملغاة.");
                var saleCustomerId = r.IsDBNull(2) ? null : r.GetString(2);
                if (!string.Equals(saleCustomerId, request.CustomerId, StringComparison.Ordinal))
                    throw new InvalidOperationException("الفاتورة لا تخص هذا العميل.");
                var collectible = r.GetInt64(0) - r.GetInt64(1) - r.GetInt64(4);
                if (collectible < 0)
                    collectible = 0;
                SalePaymentRules.ValidateSubsequentPayment(alloc.AmountMinor, collectible);
            }

            var payment = InsertPaymentWithAllocations(
                conn, tx,
                request.CustomerId,
                request.AmountMinor,
                string.IsNullOrWhiteSpace(request.PaymentMethod) ? PaymentMethods.Cash : request.PaymentMethod,
                now,
                request.RecordedByUserId,
                request.Notes,
                clientRequestId,
                request.Allocations
                    .Where(a => string.IsNullOrWhiteSpace(a.OpeningDebtId))
                    .Select(a => (a.SaleId, a.AmountMinor))
                    .ToList(),
                now,
                request.FinancialAccountId,
                request.ForeignMinor,
                request.ExchangeRate);

            foreach (var alloc in request.Allocations.Where(a => string.IsNullOrWhiteSpace(a.OpeningDebtId)))
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE Sales
                    SET PaidAmountMinor = PaidAmountMinor + @Amount
                    WHERE Id = @SaleId;
                    """;
                upd.Parameters.AddWithValue("@Amount", alloc.AmountMinor);
                upd.Parameters.AddWithValue("@SaleId", alloc.SaleId);
                upd.ExecuteNonQuery();
                RefreshSalePaymentStatus(conn, tx, alloc.SaleId);
            }

            foreach (var alloc in request.Allocations.Where(a => !string.IsNullOrWhiteSpace(a.OpeningDebtId)))
            {
                var allocId = Guid.NewGuid().ToString("D");
                using var insA = conn.CreateCommand();
                insA.Transaction = tx;
                insA.CommandText = """
                    INSERT INTO CustomerOpeningDebtPaymentAllocations (Id, PaymentId, OpeningDebtId, AmountMinor)
                    VALUES (@Id, @PaymentId, @DebtId, @Amount);
                    """;
                insA.Parameters.AddWithValue("@Id", allocId);
                insA.Parameters.AddWithValue("@PaymentId", payment.Id);
                insA.Parameters.AddWithValue("@DebtId", alloc.OpeningDebtId);
                insA.Parameters.AddWithValue("@Amount", alloc.AmountMinor);
                insA.ExecuteNonQuery();

                using var updDebt = conn.CreateCommand();
                updDebt.Transaction = tx;
                updDebt.CommandText = """
                    UPDATE CustomerOpeningDebts
                    SET PaidAmountMinor = PaidAmountMinor + @Amount,
                        UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
                updDebt.Parameters.AddWithValue("@Amount", alloc.AmountMinor);
                updDebt.Parameters.AddWithValue("@Now", now);
                updDebt.Parameters.AddWithValue("@Id", alloc.OpeningDebtId);
                if (updDebt.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("تعذر تحديث الدين الافتتاحي.");

                payment.Allocations.Add(new SalePaymentAllocation
                {
                    Id = allocId,
                    PaymentId = payment.Id,
                    OpeningDebtId = alloc.OpeningDebtId,
                    SaleInvoiceNumber = "دين افتتاحي",
                    AmountMinor = alloc.AmountMinor
                });
            }

            AdjustCustomerBalance(conn, tx, request.CustomerId, -request.AmountMinor, now);

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.SalePayment, payment.Id, SyncOperations.Append, payment);
            UserActivityRepository.Insert(conn, tx, request.RecordedByUserId, UserActivityActions.CustomerPaymentRecorded,
                (string.IsNullOrWhiteSpace(payment.PaymentNumber) ? payment.Id : payment.PaymentNumber)
                + (payment.ForeignMinor is { } received ? $": استلام {Money.FormatPlain(received, payment.CurrencyCode)}" : ""));
            AccountingPoster.PostSalePayment(conn, tx, payment);
            return payment;
    }

    private static string? ReadAppSetting(SqliteConnection conn, SqliteTransaction tx, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Value FROM AppSettings WHERE Key = @Key AND IsEncrypted = 0 LIMIT 1;";
        cmd.Parameters.AddWithValue("@Key", key);
        return cmd.ExecuteScalar() as string;
    }

    private static string? FindSaleIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM Sales WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static string? FindPaymentIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM SalePayments WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static Sale? LoadSaleInTx(SqliteConnection conn, SqliteTransaction? tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT {SaleHeaderColumns}
            {SaleHeaderFrom}
            WHERE s.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);

        Sale? sale = null;
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
                sale = MapSaleHeader(r);
        }

        if (sale is null) return null;

        using var itemCmd = conn.CreateCommand();
        itemCmd.Transaction = tx;
        itemCmd.CommandText = """
            SELECT si.Id, si.SaleId, si.MedicineId, m.ArabicName, si.BatchId,
                   si.Quantity, si.UnitPriceMinor, si.UnitCostMinor, si.LineTotalMinor,
                   si.PackagingUnitNameAr, si.PackagingQty, si.PackagingFactor, m.Code
            FROM SaleItems si
            INNER JOIN Medicines m ON m.Id = si.MedicineId
            WHERE si.SaleId = @SaleId;
            """;
        itemCmd.Parameters.AddWithValue("@SaleId", saleId);
        using var ir = itemCmd.ExecuteReader();
        while (ir.Read())
        {
            sale.Items.Add(new SaleItem
            {
                Id = ir.GetString(0),
                SaleId = ir.GetString(1),
                MedicineId = ir.GetString(2),
                MedicineArabicName = ir.GetString(3),
                BatchId = ir.IsDBNull(4) ? null : ir.GetString(4),
                Quantity = ir.GetInt32(5),
                UnitPriceMinor = ir.GetInt64(6),
                UnitCostMinor = ir.GetInt64(7),
                LineTotalMinor = ir.GetInt64(8),
                PackagingUnitNameAr = ir.IsDBNull(9) ? null : ir.GetString(9),
                PackagingQty = ir.IsDBNull(10) ? null : ir.GetInt32(10),
                PackagingFactor = ir.IsDBNull(11) ? 1 : Math.Max(1, ir.GetInt32(11)),
                MedicineCode = ir.FieldCount > 12 && !ir.IsDBNull(12) ? ir.GetString(12) : null
            });
        }
        ir.Close();

        using var debtCmd = conn.CreateCommand();
        debtCmd.Transaction = tx;
        debtCmd.CommandText = $"SELECT {SaleDebtCancelledSql("@SaleId")};";
        debtCmd.Parameters.AddWithValue("@SaleId", saleId);
        sale.ReturnDebtCancelledMinor = Convert.ToInt64(debtCmd.ExecuteScalar());
        FinancialAccountLabelLookup.AttachToSale(conn, tx, sale);

        return sale;
    }

    private static SalePayment? LoadPaymentInTx(SqliteConnection conn, SqliteTransaction tx, string paymentId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT p.Id, p.CustomerId, c.Name, p.AmountMinor, p.PaymentMethod, p.PaidAtUtc,
                   p.RecordedByUserId, u.FullName, p.Notes, p.ClientRequestId, p.CreatedAtUtc, p.FinancialAccountId,
                   fa.NameAr, fa.IsActive, p.PaymentNumber, c.Code, fa.Code,
                   p.CurrencyCode, p.ForeignMinor, p.ExchangeRate, p.ChangeMinor
            FROM SalePayments p
            LEFT JOIN Customers c ON c.Id = p.CustomerId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE p.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", paymentId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var payment = new SalePayment
        {
            Id = r.GetString(0),
            CustomerId = r.IsDBNull(1) ? null : r.GetString(1),
            CustomerName = r.IsDBNull(2) ? null : r.GetString(2),
            AmountMinor = r.GetInt64(3),
            PaymentMethod = r.GetString(4),
            PaidAtUtc = r.GetString(5),
            RecordedByUserId = r.GetString(6),
            RecordedByFullName = r.GetString(7),
            Notes = r.IsDBNull(8) ? null : r.GetString(8),
            ClientRequestId = r.IsDBNull(9) ? null : r.GetString(9),
            CreatedAtUtc = r.GetString(10),
            FinancialAccountId = r.IsDBNull(11) ? null : r.GetString(11),
            FinancialAccountNameAr = FinancialAccountLabelLookup.ReadName(r, 12),
            FinancialAccountIsActive = FinancialAccountLabelLookup.ReadIsActive(r, 13),
            PaymentNumber = r.FieldCount > 14 && !r.IsDBNull(14) ? r.GetString(14) : string.Empty,
            CustomerCode = r.FieldCount > 15 && !r.IsDBNull(15) ? r.GetString(15) : null,
            FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(r, 16),
            CurrencyCode = r.IsDBNull(17) ? null : r.GetString(17),
            ForeignMinor = r.IsDBNull(18) ? null : r.GetInt64(18),
            ExchangeRate = r.IsDBNull(19) ? null : ExchangeRules.ParseRate(r.GetString(19)),
            ChangeMinor = r.GetInt64(20)
        };
        r.Close();
        payment.Allocations = LoadAllocations(conn, payment.Id, tx);
        return payment;
    }

    private static List<SalePaymentAllocation> LoadAllocations(SqliteConnection conn, string paymentId, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT a.Id, a.PaymentId, a.SaleId, NULL, s.InvoiceNumber, a.AmountMinor
            FROM SalePaymentAllocations a
            INNER JOIN Sales s ON s.Id = a.SaleId
            WHERE a.PaymentId = @PaymentId
            UNION ALL
            SELECT a.Id, a.PaymentId, '', a.OpeningDebtId, 'دين افتتاحي', a.AmountMinor
            FROM CustomerOpeningDebtPaymentAllocations a
            WHERE a.PaymentId = @PaymentId;
            """;
        cmd.Parameters.AddWithValue("@PaymentId", paymentId);
        var list = new List<SalePaymentAllocation>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SalePaymentAllocation
            {
                Id = r.GetString(0),
                PaymentId = r.GetString(1),
                SaleId = r.IsDBNull(2) ? "" : r.GetString(2),
                OpeningDebtId = r.IsDBNull(3) ? null : r.GetString(3),
                SaleInvoiceNumber = r.IsDBNull(4) ? null : r.GetString(4),
                AmountMinor = r.GetInt64(5)
            });
        }
        return list;
    }

    private static SalePayment InsertPaymentWithAllocation(
        SqliteConnection conn,
        SqliteTransaction tx,
        string? customerId,
        long amountMinor,
        string paymentMethod,
        string paidAtUtc,
        string recordedByUserId,
        string? notes,
        string? clientRequestId,
        string saleId,
        string now,
        string? financialAccountId = null,
        long? foreignMinor = null,
        decimal exchangeRate = 0)
    {
        return InsertPaymentWithAllocations(
            conn, tx, customerId, amountMinor, paymentMethod, paidAtUtc, recordedByUserId, notes, clientRequestId,
            [(saleId, amountMinor)], now, financialAccountId, foreignMinor, exchangeRate);
    }

    private static SalePayment InsertPaymentWithAllocations(
        SqliteConnection conn,
        SqliteTransaction tx,
        string? customerId,
        long amountMinor,
        string paymentMethod,
        string paidAtUtc,
        string recordedByUserId,
        string? notes,
        string? clientRequestId,
        IReadOnlyList<(string SaleId, long AmountMinor)> allocations,
        string now,
        string? financialAccountId = null,
        long? foreignMinor = null,
        decimal exchangeRate = 0)
    {
        var resolved = FinancialAccountPaymentResolver.Resolve(
            conn, tx, paymentMethod, financialAccountId, amountMinor, outgoing: false, allowForeign: true, actingUserId: recordedByUserId);
        var changeMinor = 0L;
        string? changeAccount = null;
        if (resolved.CurrencyCode is null)
        {
            if (foreignMinor is not null)
                throw new ArgumentException(SalePaymentRules.BaseAccountMessage);
        }
        else
        {
            if (foreignMinor is not > 0)
                throw new ArgumentException(SalePaymentRules.ForeignAmountRequiredMessage);
            exchangeRate = ExchangeRules.ValidateRate(exchangeRate);
            SaleRateStore.RequireMatch(conn, tx, resolved.CurrencyCode, exchangeRate);
            changeMinor = ExchangeRules.TenderValue(foreignMinor.Value, exchangeRate, amountMinor) - amountMinor;
            if (changeMinor < 0)
                throw new ArgumentException(SalePaymentRules.ForeignAmountShortMessage);
            if (changeMinor > 0)
            {
                if (paymentMethod != PaymentMethods.Cash)
                    throw new ArgumentException(SalePaymentRules.NonCashOverTenderMessage);
                changeAccount = FinancialAccountPaymentResolver.Resolve(conn, tx, PaymentMethods.Cash, null, changeMinor, outgoing: true, actingUserId: recordedByUserId).AccountCode;
            }
            ForeignLedger.RememberRate(conn, tx, resolved.CurrencyCode, exchangeRate);
        }
        var paymentId = Guid.NewGuid().ToString("D");
        var paymentNumber = EntityCodeAllocator.NextCustomerPayment(conn, tx);
        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO SalePayments (
                    Id, PaymentNumber, CustomerId, AmountMinor, PaymentMethod, PaidAtUtc,
                    RecordedByUserId, Notes, ClientRequestId, CreatedAtUtc, FinancialAccountId,
                    CurrencyCode, ForeignMinor, ExchangeRate, ChangeMinor
                ) VALUES (
                    @Id, @PaymentNumber, @CustomerId, @Amount, @Method, @PaidAt,
                    @UserId, @Notes, @ClientRequestId, @Now, @FinancialAccountId,
                    @Currency, @Foreign, @Rate, @Change
                );
                """;
            ins.Parameters.AddWithValue("@Currency", (object?)resolved.CurrencyCode ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Foreign", (object?)foreignMinor ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Rate", resolved.CurrencyCode is null ? DBNull.Value : ExchangeRules.RateText(exchangeRate));
            ins.Parameters.AddWithValue("@Change", changeMinor);
            ins.Parameters.AddWithValue("@Id", paymentId);
            ins.Parameters.AddWithValue("@PaymentNumber", paymentNumber);
            ins.Parameters.AddWithValue("@CustomerId", (object?)customerId ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Amount", amountMinor);
            ins.Parameters.AddWithValue("@Method", paymentMethod);
            ins.Parameters.AddWithValue("@PaidAt", paidAtUtc);
            ins.Parameters.AddWithValue("@UserId", recordedByUserId);
            ins.Parameters.AddWithValue("@Notes", (object?)notes?.Trim() ?? DBNull.Value);
            ins.Parameters.AddWithValue("@ClientRequestId", (object?)clientRequestId ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Now", now);
            ins.Parameters.AddWithValue("@FinancialAccountId", (object?)resolved.FinancialAccountId ?? DBNull.Value);
            ins.ExecuteNonQuery();
        }

        var allocEntities = new List<SalePaymentAllocation>();
        foreach (var (saleId, amount) in allocations)
        {
            var allocId = Guid.NewGuid().ToString("D");
            using var insA = conn.CreateCommand();
            insA.Transaction = tx;
            insA.CommandText = """
                INSERT INTO SalePaymentAllocations (Id, PaymentId, SaleId, AmountMinor)
                VALUES (@Id, @PaymentId, @SaleId, @Amount);
                """;
            insA.Parameters.AddWithValue("@Id", allocId);
            insA.Parameters.AddWithValue("@PaymentId", paymentId);
            insA.Parameters.AddWithValue("@SaleId", saleId);
            insA.Parameters.AddWithValue("@Amount", amount);
            insA.ExecuteNonQuery();
            allocEntities.Add(new SalePaymentAllocation
            {
                Id = allocId,
                PaymentId = paymentId,
                SaleId = saleId,
                AmountMinor = amount
            });
        }

        string? cashierName = null;
        using (var uCmd = conn.CreateCommand())
        {
            uCmd.Transaction = tx;
            uCmd.CommandText = "SELECT FullName FROM Users WHERE Id = @Id;";
            uCmd.Parameters.AddWithValue("@Id", recordedByUserId);
            cashierName = uCmd.ExecuteScalar()?.ToString();
        }

        string? customerCode = null;
        string? customerName = null;
        if (!string.IsNullOrWhiteSpace(customerId))
        {
            using var cCmd = conn.CreateCommand();
            cCmd.Transaction = tx;
            cCmd.CommandText = "SELECT Code, Name FROM Customers WHERE Id = @Id LIMIT 1;";
            cCmd.Parameters.AddWithValue("@Id", customerId);
            using var cr = cCmd.ExecuteReader();
            if (cr.Read())
            {
                customerCode = cr.IsDBNull(0) ? null : cr.GetString(0);
                customerName = cr.IsDBNull(1) ? null : cr.GetString(1);
            }
        }

        var payment = new SalePayment
        {
            Id = paymentId,
            PaymentNumber = paymentNumber,
            CustomerId = customerId,
            CustomerCode = customerCode,
            CustomerName = customerName,
            AmountMinor = amountMinor,
            CurrencyCode = resolved.CurrencyCode,
            ForeignMinor = foreignMinor,
            ExchangeRate = resolved.CurrencyCode is null ? null : exchangeRate,
            ChangeMinor = changeMinor,
            ChangeAccountCode = changeAccount,
            PaymentMethod = paymentMethod,
            FinancialAccountId = resolved.FinancialAccountId,
            LedgerAccountCode = resolved.AccountCode,
            PaidAtUtc = paidAtUtc,
            RecordedByUserId = recordedByUserId,
            RecordedByFullName = cashierName,
            Notes = notes,
            ClientRequestId = clientRequestId,
            CreatedAtUtc = now,
            Allocations = allocEntities
        };
        FinancialAccountLabelLookup.Apply(conn, tx, payment);
        return payment;
    }

    private static void AdjustCustomerBalance(SqliteConnection conn, SqliteTransaction tx, string customerId, long deltaMinor, string now)
    {
        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = """
            UPDATE Customers
            SET BalanceMinor = BalanceMinor + @Delta,
                RowVersion = RowVersion + 1,
                UpdatedAtUtc = @Now
            WHERE Id = @Id;
            """;
        upd.Parameters.AddWithValue("@Delta", deltaMinor);
        upd.Parameters.AddWithValue("@Now", now);
        upd.Parameters.AddWithValue("@Id", customerId);
        if (upd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("تعذر تحديث رصيد العميل.");

        // Guard against negative cached balance from racing updates
        using var clamp = conn.CreateCommand();
        clamp.Transaction = tx;
        clamp.CommandText = "UPDATE Customers SET BalanceMinor = 0 WHERE Id = @Id AND BalanceMinor < 0;";
        clamp.Parameters.AddWithValue("@Id", customerId);
        clamp.ExecuteNonQuery();
    }

    private static Sale MapSaleHeader(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        PharmacyId = r.GetString(1),
        DeviceId = r.GetString(2),
        InvoiceNumber = r.GetString(3),
        SaleDateUtc = r.GetString(4),
        CustomerId = r.IsDBNull(5) ? null : r.GetString(5),
        CustomerName = r.IsDBNull(6) ? null : r.GetString(6),
        SubtotalMinor = r.GetInt64(7),
        DiscountMinor = r.GetInt64(8),
        DiscountReason = r.IsDBNull(9) ? null : r.GetString(9),
        NetTotalMinor = r.GetInt64(10),
        PaidAmountMinor = r.GetInt64(11),
        ChangeAmountMinor = r.GetInt64(12),
        PaymentStatus = r.IsDBNull(13) ? SalePaymentStatuses.Paid : r.GetString(13),
        PaymentMethod = r.GetString(14),
        ClientRequestId = r.IsDBNull(15) ? null : r.GetString(15),
        Status = r.GetString(16),
        CashierUserId = r.GetString(17),
        CashierFullName = r.GetString(18),
        CreatedAtUtc = r.GetString(19),
        VoidedAtUtc = r.IsDBNull(20) ? null : r.GetString(20),
        VoidedByUserId = r.IsDBNull(21) ? null : r.GetString(21),
        VoidedByFullName = r.IsDBNull(22) ? null : r.GetString(22),
        VoidReason = r.IsDBNull(23) ? null : r.GetString(23),
        CustomerCode = r.FieldCount > 24 && !r.IsDBNull(24) ? r.GetString(24) : null,
        CashierCode = r.FieldCount > 25 && !r.IsDBNull(25) ? r.GetString(25) : null,
        DueDate = r.IsDBNull(26) ? null : r.GetString(26)
    };
}

