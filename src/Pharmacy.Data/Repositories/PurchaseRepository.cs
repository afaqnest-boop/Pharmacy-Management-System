using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class PurchaseRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public PurchaseRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public Purchase CreatePurchase(PurchaseCreateRequest request) => _uow.ExecuteImmediate(PrepareReceive(request));

    /// <summary>Validates the request; the result posts it inside the caller's transaction.</summary>
    private Func<SqliteConnection, SqliteTransaction, Purchase> PrepareReceive(PurchaseCreateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RecordedByUserId))
            throw new ArgumentException("المستخدم المسجل للفاتورة غير محدد.");

        // A foreign invoice is received at its rate: stock and journal use base costs, the debt keeps the invoice currency.
        var invoiceCurrency = CurrencyCatalog.Clean(request.CurrencyCode) is { Length: > 0 } entered ? entered : null;
        if (invoiceCurrency is not null && ReadBaseSymbol() is var baseSymbol && CurrencyCatalog.Same(invoiceCurrency, baseSymbol))
            invoiceCurrency = null;
        var rate = invoiceCurrency is null ? 1m : ExchangeRules.ValidateRate(request.ExchangeRate);
        var baseItems = invoiceCurrency is null ? request.Items : PurchaseReceivingRules.ToBaseCurrency(request.Items, rate);

        // Normalize packaging → base before validation / stock math.
        // The invoice as the supplier wrote it.
        var invoiceSubtotal = PurchaseReceivingRules.ComputeSubtotal(request.Items);
        // Also refuses a negative discount or one above the subtotal, before any cost is derived from it.
        PurchaseReceivingRules.ComputeTotals(invoiceSubtotal, request.DiscountMinor, 0);
        var subtotal = PurchaseReceivingRules.ComputeSubtotal(baseItems);
        var discount = invoiceCurrency is null ? request.DiscountMinor : BaseDiscount(invoiceSubtotal, request.DiscountMinor, subtotal, rate);
        var stockCosts = PurchaseReceivingRules.StockCostsOf(baseItems, discount);
        var normalized = baseItems.Select((i, index) =>
        {
            var factor = i.PackagingFactor < 1 ? 1 : i.PackagingFactor;
            var packName = string.IsNullOrWhiteSpace(i.PackagingUnitNameAr)
                ? PackagingUnitNames.Base
                : i.PackagingUnitNameAr.Trim();
            var packQty = i.Quantity;
            var baseQty = PurchaseReceivingRules.BaseQuantityOf(i);
            var freeQty = PurchaseReceivingRules.FreeQuantityOf(i);
            var received = PurchaseReceivingRules.ReceivedQuantityOf(i);
            var basePrice = PurchaseReceivingRules.BaseCostOf(i);
            var baseSale = PurchaseReceivingRules.BaseSalePriceOf(i);
            // Audit note only: it must describe exactly the quantity received, which stays the single source of truth.
            string? breakdown = null;
            if (!string.IsNullOrWhiteSpace(i.PackagingBreakdown))
                breakdown = PackagingUnitRules.BreakdownToJson(PackagingUnitRules.ValidateBreakdown(i.PackagingBreakdown, baseQty));
            return (Item: i, Factor: factor, PackName: packName, PackQty: packQty,
                BaseQty: baseQty, FreeQty: freeQty, Received: received, BasePrice: basePrice, StockCost: stockCosts[index],
                BaseSale: baseSale, Breakdown: breakdown);
        }).ToList();

        PurchaseReceivingRules.ValidateItems(normalized.Select(n =>
            (n.Item.MedicineId, n.Received, n.StockCost, n.BaseSale, n.Item.ExpiryDate)).ToList());

        var costRounding = PurchaseReceivingRules.CostRounding(baseItems, discount);
        var paidMinor = PurchaseReceivingRules.ResolvePaidAmount(
            request.PaymentMode, invoiceSubtotal, request.DiscountMinor, request.PaidAmountMinor, request.SupplierCreditMinor);
        if (request.SupplierCreditMinor > 0 && string.IsNullOrWhiteSpace(request.SupplierId))
            throw new ArgumentException(SupplierCreditRules.SupplierRequiredMessage);
        var invoiceTotals = PurchaseReceivingRules.ComputeTotals(invoiceSubtotal, request.DiscountMinor, paidMinor);
        PurchaseReceivingRules.ValidateSupplierForBalance(request.SupplierId, invoiceTotals.RemainingMinor);
        var totals = invoiceCurrency is null ? invoiceTotals : BaseTotals(invoiceTotals, subtotal, rate);

        return (conn, tx) =>
        {
            UserAccess.Require(conn, tx, request.RecordedByUserId, PharmacyOperation.PurchaseReceive);
            // Idempotent replay: same ClientRequestId returns the original purchase without restocking.
            if (!string.IsNullOrWhiteSpace(request.ClientRequestId))
            {
                var existing = TryGetByClientRequestId(conn, tx, request.ClientRequestId.Trim());
                if (existing is not null)
                    return existing;
            }

            var now = UtcClock.NowIso();
            var purchaseDateUtc = request.PurchaseDateUtcOverride.HasValue
                ? UtcClock.ToIso(request.PurchaseDateUtcOverride.Value)
                : now;

            var (pharmacyId, deviceId, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(purchaseDateUtc).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"PurchaseInvoice_{year}");
            var invoiceNumber = $"PUR-{deviceCode}-{year}-{seq:D6}";

            var purchase = new Purchase
            {
                Id = Guid.NewGuid().ToString("D"),
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                InvoiceNumber = invoiceNumber,
                SupplierId = string.IsNullOrWhiteSpace(request.SupplierId) ? null : request.SupplierId,
                SupplierInvoiceRef = string.IsNullOrWhiteSpace(request.SupplierInvoiceRef) ? null : request.SupplierInvoiceRef.Trim(),
                PurchaseDateUtc = purchaseDateUtc,
                TotalCostMinor = totals.NetTotalMinor,
                DiscountMinor = totals.DiscountMinor,
                PaidAmountMinor = totals.PaidAmountMinor,
                PaymentStatus = totals.PaymentStatus,
                CurrencyCode = invoiceCurrency,
                ExchangeRate = invoiceCurrency is null ? null : rate,
                ForeignTotalMinor = invoiceCurrency is null ? 0 : invoiceTotals.NetTotalMinor,
                ForeignPaidMinor = invoiceCurrency is null ? 0 : invoiceTotals.PaidAmountMinor,
                ClientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId) ? null : request.ClientRequestId.Trim(),
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                DueDate = invoiceTotals.RemainingMinor > request.SupplierCreditMinor ? request.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
                RecordedByUserId = request.RecordedByUserId,
                CreatedAtUtc = now,
                Items = []
            };

            using (var insPurchase = conn.CreateCommand())
            {
                insPurchase.Transaction = tx;
                insPurchase.CommandText = """
                    INSERT INTO Purchases (
                        Id, PharmacyId, DeviceId, InvoiceNumber, SupplierId, SupplierInvoiceRef,
                        PurchaseDateUtc, TotalCostMinor, DiscountMinor, PaidAmountMinor, PaymentStatus,
                        ClientRequestId, Notes, RecordedByUserId, CreatedAtUtc,
                        CurrencyCode, ExchangeRate, ForeignTotalMinor, ForeignPaidMinor, DueDate
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @InvoiceNumber, @SupplierId, @SupplierInvoiceRef,
                        @PurchaseDateUtc, @TotalCostMinor, @DiscountMinor, @PaidAmountMinor, @PaymentStatus,
                        @ClientRequestId, @Notes, @RecordedByUserId, @Now,
                        @Currency, @Rate, @ForeignTotal, @ForeignPaid, @DueDate
                    );
                    """;
                insPurchase.Parameters.AddWithValue("@DueDate", (object?)purchase.DueDate ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@Currency", (object?)purchase.CurrencyCode ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@Rate", purchase.ExchangeRate is { } used ? ExchangeRules.RateText(used) : DBNull.Value);
                insPurchase.Parameters.AddWithValue("@ForeignTotal", purchase.IsForeign ? purchase.ForeignTotalMinor : DBNull.Value);
                insPurchase.Parameters.AddWithValue("@ForeignPaid", purchase.ForeignPaidMinor);
                insPurchase.Parameters.AddWithValue("@Id", purchase.Id);
                insPurchase.Parameters.AddWithValue("@PharmacyId", purchase.PharmacyId);
                insPurchase.Parameters.AddWithValue("@DeviceId", purchase.DeviceId);
                insPurchase.Parameters.AddWithValue("@InvoiceNumber", purchase.InvoiceNumber);
                insPurchase.Parameters.AddWithValue("@SupplierId", (object?)purchase.SupplierId ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@SupplierInvoiceRef", (object?)purchase.SupplierInvoiceRef ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@PurchaseDateUtc", purchase.PurchaseDateUtc);
                insPurchase.Parameters.AddWithValue("@TotalCostMinor", purchase.TotalCostMinor);
                insPurchase.Parameters.AddWithValue("@DiscountMinor", purchase.DiscountMinor);
                insPurchase.Parameters.AddWithValue("@PaidAmountMinor", purchase.PaidAmountMinor);
                insPurchase.Parameters.AddWithValue("@PaymentStatus", purchase.PaymentStatus);
                insPurchase.Parameters.AddWithValue("@ClientRequestId", (object?)purchase.ClientRequestId ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@Notes", (object?)purchase.Notes ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@RecordedByUserId", purchase.RecordedByUserId);
                insPurchase.Parameters.AddWithValue("@Now", now);
                insPurchase.ExecuteNonQuery();
            }

            if (invoiceCurrency is not null)
                ForeignLedger.RememberRate(conn, tx, invoiceCurrency, rate);

            var movements = new List<StockMovement>();
            var touchedBatches = new List<MedicineBatch>();
            long mergedRounding = 0;
            var pricesBefore = new Dictionary<string, MedicinePrices>(StringComparer.Ordinal);

            for (var index = 0; index < normalized.Count; index++)
            {
                var norm = normalized[index];
                var reqItem = norm.Item;
                if (!pricesBefore.ContainsKey(reqItem.MedicineId) && LoadPrices(conn, tx, reqItem.MedicineId) is { } before)
                    pricesBefore.Add(reqItem.MedicineId, before);
                var batchNumber = string.IsNullOrWhiteSpace(reqItem.BatchNumber)
                    ? $"B-{DateTime.UtcNow:yyyyMMdd}"
                    : reqItem.BatchNumber.Trim();

                var batch = UpsertBatch(conn, tx, reqItem.MedicineId, batchNumber, reqItem.ExpiryDate.Trim(), norm.Received, norm.StockCost, now,
                    out var mergeRounding);
                mergedRounding = checked(mergedRounding + mergeRounding);
                touchedBatches.Add(batch);

                // Entered unit cost × entered quantity: the invoice keeps its full value even when the cost per حبة rounds down.
                var lineTotal = PurchaseReceivingRules.LineTotalOf(reqItem);
                var purchaseItem = new PurchaseItem
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PurchaseId = purchase.Id,
                    MedicineId = reqItem.MedicineId,
                    BatchId = batch.Id,
                    BatchNumber = batch.BatchNumber,
                    ExpiryDate = batch.ExpiryDate,
                    Quantity = norm.Received,
                    FreeQuantity = norm.FreeQty,
                    UnitCostMinor = norm.StockCost,
                    UnitSalePriceMinor = norm.BaseSale,
                    LineTotalMinor = lineTotal,
                    ForeignLineTotalMinor = invoiceCurrency is null ? null : PurchaseReceivingRules.LineTotalOf(request.Items[index]),
                    PackagingUnitNameAr = norm.PackName,
                    PackagingQty = norm.PackQty,
                    PackagingFactor = norm.Factor,
                    PackagingBreakdown = norm.Breakdown
                };
                purchase.Items.Add(purchaseItem);

                using (var insItem = conn.CreateCommand())
                {
                    insItem.Transaction = tx;
                    insItem.CommandText = """
                        INSERT INTO PurchaseItems (
                            Id, PurchaseId, MedicineId, BatchId, BatchNumber,
                            ExpiryDate, Quantity, UnitCostMinor, UnitSalePriceMinor, LineTotalMinor,
                            PackagingUnitNameAr, PackagingQty, PackagingFactor, PackagingBreakdown, ForeignLineTotalMinor, FreeQuantity
                        ) VALUES (
                            @Id, @PurchaseId, @MedicineId, @BatchId, @BatchNumber,
                            @ExpiryDate, @Quantity, @UnitCostMinor, @UnitSalePriceMinor, @LineTotalMinor,
                            @PackagingUnitNameAr, @PackagingQty, @PackagingFactor, @PackagingBreakdown, @ForeignLineTotal, @FreeQuantity
                        );
                        """;
                    insItem.Parameters.AddWithValue("@FreeQuantity", purchaseItem.FreeQuantity);
                    insItem.Parameters.AddWithValue("@ForeignLineTotal", (object?)purchaseItem.ForeignLineTotalMinor ?? DBNull.Value);
                    insItem.Parameters.AddWithValue("@PackagingBreakdown", (object?)purchaseItem.PackagingBreakdown ?? DBNull.Value);
                    insItem.Parameters.AddWithValue("@Id", purchaseItem.Id);
                    insItem.Parameters.AddWithValue("@PurchaseId", purchaseItem.PurchaseId);
                    insItem.Parameters.AddWithValue("@MedicineId", purchaseItem.MedicineId);
                    insItem.Parameters.AddWithValue("@BatchId", purchaseItem.BatchId);
                    insItem.Parameters.AddWithValue("@BatchNumber", purchaseItem.BatchNumber);
                    insItem.Parameters.AddWithValue("@ExpiryDate", purchaseItem.ExpiryDate);
                    insItem.Parameters.AddWithValue("@Quantity", purchaseItem.Quantity);
                    insItem.Parameters.AddWithValue("@UnitCostMinor", purchaseItem.UnitCostMinor);
                    insItem.Parameters.AddWithValue("@UnitSalePriceMinor", purchaseItem.UnitSalePriceMinor);
                    insItem.Parameters.AddWithValue("@LineTotalMinor", purchaseItem.LineTotalMinor);
                    insItem.Parameters.AddWithValue("@PackagingUnitNameAr", (object?)purchaseItem.PackagingUnitNameAr ?? DBNull.Value);
                    insItem.Parameters.AddWithValue("@PackagingQty", (object?)purchaseItem.PackagingQty ?? DBNull.Value);
                    insItem.Parameters.AddWithValue("@PackagingFactor", purchaseItem.PackagingFactor);
                    insItem.ExecuteNonQuery();
                }

                using (var updMed = conn.CreateCommand())
                {
                    updMed.Transaction = tx;
                    // The catalog keeps the price paid per purchased unit, which seeds the next invoice. Free goods alone have none.
                    if (norm.BaseSale > 0)
                    {
                        updMed.CommandText = """
                            UPDATE Medicines
                            SET DefaultPurchasePriceMinor = COALESCE(@Cost, DefaultPurchasePriceMinor),
                                SalePriceMinor = @SalePrice,
                                UpdatedAtUtc = @Now,
                                RowVersion = RowVersion + 1
                            WHERE Id = @MedicineId;
                            """;
                        updMed.Parameters.AddWithValue("@SalePrice", norm.BaseSale);
                    }
                    else
                    {
                        updMed.CommandText = """
                            UPDATE Medicines
                            SET DefaultPurchasePriceMinor = COALESCE(@Cost, DefaultPurchasePriceMinor), UpdatedAtUtc = @Now, RowVersion = RowVersion + 1
                            WHERE Id = @MedicineId;
                            """;
                    }
                    updMed.Parameters.AddWithValue("@Cost", norm.BaseQty > 0 ? norm.BasePrice : DBNull.Value);
                    updMed.Parameters.AddWithValue("@Now", now);
                    updMed.Parameters.AddWithValue("@MedicineId", reqItem.MedicineId);
                    var updated = updMed.ExecuteNonQuery();
                    if (updated != 1)
                        throw new ArgumentException("أحد الأدوية المحددة غير موجود في المخزون.");
                }

                // Purchased and free units enter as separate movements, so the history shows which is which.
                foreach (var (type, quantity, note) in new[]
                         {
                             (StockMovementTypes.PurchaseIn, norm.BaseQty, $"فاتورة مشتريات {invoiceNumber}"),
                             (StockMovementTypes.PurchaseBonusIn, norm.FreeQty, $"بضاعة مجانية من المورد - فاتورة مشتريات {invoiceNumber}")
                         })
                {
                    if (quantity == 0)
                        continue;
                    var movement = new StockMovement
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        PharmacyId = pharmacyId,
                        DeviceId = deviceId,
                        MedicineId = reqItem.MedicineId,
                        BatchId = batch.Id,
                        MovementType = type,
                        QuantityDelta = quantity,
                        UnitCostMinor = norm.StockCost,
                        ReferenceType = "Purchase",
                        ReferenceId = purchase.Id,
                        Notes = note,
                        OccurredAtUtc = purchaseDateUtc
                    };
                    movements.Add(movement);
                    StockLedger.Insert(conn, tx, movement);
                }
            }

            if (purchase.SupplierId is not null && totals.RemainingMinor > 0)
            {
                AdjustSupplierBalance(conn, tx, purchase.SupplierId, totals.RemainingMinor, now);
            }

            PurchasePayment? initialPayment = null;
            if (totals.PaidAmountMinor > 0)
            {
                var method = string.IsNullOrWhiteSpace(request.PaymentMethod)
                    ? PaymentMethods.Cash
                    : request.PaymentMethod.Trim();
                initialPayment = InsertPaymentWithAllocations(
                    conn, tx,
                    purchase.SupplierId,
                    totals.PaidAmountMinor,
                    method,
                    purchaseDateUtc,
                    request.RecordedByUserId,
                    notes: $"دفعة أولية عند الاستلام — فاتورة {invoiceNumber}",
                    clientRequestId: PurchasePaymentRules.InitialPaymentClientRequestId(purchase.Id),
                    allocations: [(purchase.Id, totals.PaidAmountMinor, invoiceCurrency is null ? null : invoiceTotals.PaidAmountMinor)],
                    now,
                    request.FinancialAccountId,
                    invoiceCurrency,
                    invoiceCurrency is null ? null : invoiceTotals.PaidAmountMinor,
                    request.PaidFromAccountMinor);
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Purchase, purchase.Id, SyncOperations.Append, new
            {
                Purchase = purchase,
                Batches = touchedBatches,
                StockMovements = movements,
                InitialPayment = initialPayment
            });

            if (initialPayment is not null)
            {
                SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.PurchasePayment, initialPayment.Id,
                    SyncOperations.Append, initialPayment);
            }

            UserActivityRepository.Insert(conn, tx, request.RecordedByUserId, UserActivityActions.PurchaseReceived,
                purchase.InvoiceNumber);
            LogPriceChanges(conn, tx, request.RecordedByUserId, purchase.InvoiceNumber, pricesBefore);
            AccountingPoster.PostPurchase(conn, tx, purchase, checked(costRounding + mergedRounding));
            if (initialPayment is not null)
                AccountingPoster.PostPurchasePayment(conn, tx, initialPayment);
            if (request.SupplierCreditMinor > 0)
                PayFromCredit(conn, tx, purchase, request.SupplierCreditMinor);
            if (purchase.SupplierId is not null)
            {
                using var supCmd = conn.CreateCommand();
                supCmd.Transaction = tx;
                supCmd.CommandText = "SELECT Name, Code FROM Suppliers WHERE Id = @Id LIMIT 1;";
                supCmd.Parameters.AddWithValue("@Id", purchase.SupplierId);
                using var sr = supCmd.ExecuteReader();
                if (sr.Read())
                {
                    purchase.SupplierName = sr.IsDBNull(0) ? null : sr.GetString(0);
                    purchase.SupplierCode = sr.IsDBNull(1) ? null : sr.GetString(1);
                }
            }
            using (var usrCmd = conn.CreateCommand())
            {
                usrCmd.Transaction = tx;
                usrCmd.CommandText = "SELECT FullName, Code FROM Users WHERE Id = @Id LIMIT 1;";
                usrCmd.Parameters.AddWithValue("@Id", purchase.RecordedByUserId);
                using var ur = usrCmd.ExecuteReader();
                if (ur.Read())
                {
                    purchase.RecordedByFullName = ur.IsDBNull(0) ? null : ur.GetString(0);
                    purchase.RecordedByCode = ur.IsDBNull(1) ? null : ur.GetString(1);
                }
            }
            FinancialAccountLabelLookup.AttachToPurchase(conn, tx, purchase);
            return purchase;
        };
    }

    private string ReadBaseSymbol()
    {
        using var conn = _factory.OpenConnection();
        return LedgerWriter.CurrencySymbol(conn, null);
    }

    /// <summary>Base value of foreign invoice totals. The lines are already converted; the discount and paid part follow them.</summary>
    private static long BaseDiscount(long invoiceSubtotal, long invoiceDiscount, long baseSubtotal, decimal rate) =>
        invoiceDiscount == invoiceSubtotal ? baseSubtotal : Math.Min(ExchangeRules.ToBase(invoiceDiscount, rate), baseSubtotal);

    private static PurchaseTotals BaseTotals(PurchaseTotals invoice, long baseSubtotal, decimal rate)
    {
        var discount = BaseDiscount(invoice.SubtotalMinor, invoice.DiscountMinor, baseSubtotal, rate);
        var net = baseSubtotal - discount;
        if (net <= 0 && invoice.NetTotalMinor > 0)
            throw new ArgumentException(ExchangeRules.TooSmallMessage);
        var paid = invoice.PaidAmountMinor == 0 ? 0 : ExchangeRules.CarryingValue(net, invoice.NetTotalMinor, invoice.PaidAmountMinor);
        return new PurchaseTotals(baseSubtotal, discount, net, paid, net - paid, invoice.PaymentStatus);
    }

    private const string ForeignColumns = """
        p.CurrencyCode, p.ExchangeRate, COALESCE(p.ForeignTotalMinor, 0), p.ForeignPaidMinor,
        (SELECT COALESCE(SUM(fr.ForeignDebtCancelledMinor), 0) FROM PurchaseReturns fr WHERE fr.PurchaseId = p.Id),
        (SELECT COALESCE(SUM(rv.MerchandiseValueMinor), 0) FROM PurchaseReturns rv WHERE rv.PurchaseId = p.Id),
        EXISTS (SELECT 1 FROM PurchaseReturns rc WHERE rc.ClientRequestId = 'purchase-cancel:' || p.Id),
        p.DueDate,
        EXISTS (SELECT 1 FROM PurchaseItems fi WHERE fi.PurchaseId = p.Id AND fi.FreeQuantity >
            (SELECT COALESCE(SUM(fri.FreeQuantity), 0) FROM PurchaseReturnItems fri WHERE fri.PurchaseItemId = fi.Id))
        """;

    private static Purchase WithForeign(Purchase purchase, SqliteDataReader r, int at)
    {
        purchase.CurrencyCode = r.IsDBNull(at) ? null : r.GetString(at);
        purchase.ExchangeRate = r.IsDBNull(at + 1) ? null : ExchangeRules.ParseRate(r.GetString(at + 1));
        purchase.ForeignTotalMinor = r.GetInt64(at + 2);
        purchase.ForeignPaidMinor = r.GetInt64(at + 3);
        purchase.ForeignDebtCancelledMinor = r.GetInt64(at + 4);
        purchase.ReturnedValueMinor = r.GetInt64(at + 5);
        purchase.IsCancelled = r.GetInt64(at + 6) != 0;
        purchase.DueDate = r.IsDBNull(at + 7) ? null : r.GetString(at + 7);
        purchase.KeepsFreeGoods = r.GetInt64(at + 8) != 0;
        return purchase;
    }

    private sealed record MedicinePrices(string Name, string? Code, long PurchaseMinor, long SaleMinor);

    private static MedicinePrices? LoadPrices(SqliteConnection conn, SqliteTransaction tx, string medicineId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT ArabicName, Code, DefaultPurchasePriceMinor, SalePriceMinor FROM Medicines WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", medicineId);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new MedicinePrices(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt64(2), r.GetInt64(3))
            : null;
    }

    /// <summary>One entry per medicine whose catalog price differs after the whole invoice was received.</summary>
    private static void LogPriceChanges(
        SqliteConnection conn, SqliteTransaction tx, string userId, string invoiceNumber, Dictionary<string, MedicinePrices> pricesBefore)
    {
        var currency = LedgerWriter.CurrencySymbol(conn, tx);
        foreach (var (medicineId, before) in pricesBefore)
        {
            if (LoadPrices(conn, tx, medicineId) is not { } after)
                continue;
            var changes = new ActivityChanges()
                .Price("سعر الشراء", before.PurchaseMinor, after.PurchaseMinor, currency)
                .Price("سعر البيع", before.SaleMinor, after.SaleMinor, currency);
            if (changes.Any)
                UserActivityRepository.Insert(conn, tx, userId, UserActivityActions.MedicinePriceChangedByPurchase,
                    changes.Add($"فاتورة {invoiceNumber}").Describe(HumanIdRules.FormatNameWithCode(after.Name, after.Code)));
        }
    }

    public List<Purchase> GetRecent(int limit = 50, string? search = null) => List(limit, search, null);

    private List<Purchase> List(int limit, string? search, (string From, string To)? period)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var filter = period is null ? "" : "WHERE p.PurchaseDateUtc >= @From AND p.PurchaseDateUtc < @To";
        if (!string.IsNullOrWhiteSpace(search))
        {
            var raw = search.Trim();
            var norm = HumanIdRules.NormalizeSearchQuery(raw);
            var hasSupCanonical = HumanIdRules.TryCanonicalize(raw, out var supCanonical, HumanIdRules.SupplierPrefix);
            var hasEmpCanonical = HumanIdRules.TryCanonicalize(raw, out var empCanonical, HumanIdRules.EmployeePrefix);
            filter += (period is null ? "WHERE " : " AND ") + """
                (
                    p.InvoiceNumber LIKE @RawQ
                    OR p.InvoiceNumber LIKE @NormQ
                    OR COALESCE(s.Name, '') LIKE @RawQ
                    OR IFNULL(p.SupplierInvoiceRef, '') LIKE @RawQ
                    OR IFNULL(s.Code, '') LIKE @NormQ
                    OR (@ExactSupCode IS NOT NULL AND s.Code = @ExactSupCode)
                    OR u.Code LIKE @NormQ
                    OR (@ExactEmpCode IS NOT NULL AND u.Code = @ExactEmpCode)
                    OR EXISTS (
                        SELECT 1 FROM PurchaseReturns pr
                        WHERE pr.PurchaseId = p.Id AND pr.ReturnNumber LIKE @NormQ
                    )
                )
                """;
            cmd.Parameters.AddWithValue("@RawQ", $"%{raw}%");
            cmd.Parameters.AddWithValue("@NormQ", $"%{norm}%");
            cmd.Parameters.AddWithValue("@ExactSupCode", hasSupCanonical ? supCanonical : DBNull.Value);
            cmd.Parameters.AddWithValue("@ExactEmpCode", hasEmpCanonical ? empCanonical : DBNull.Value);
        }

        cmd.CommandText = $"""
            SELECT p.Id, p.PharmacyId, p.DeviceId, p.InvoiceNumber, p.SupplierId,
                   COALESCE(s.Name, 'مورد غير محدد'), p.SupplierInvoiceRef,
                   p.PurchaseDateUtc, p.TotalCostMinor, p.DiscountMinor, p.PaidAmountMinor,
                   p.PaymentStatus, p.Notes, p.RecordedByUserId, u.FullName, p.CreatedAtUtc,
                   s.Code, u.Code, {ForeignColumns}
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            {filter}
            ORDER BY p.PurchaseDateUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);
        if (period is { } range)
        {
            cmd.Parameters.AddWithValue("@From", range.From);
            cmd.Parameters.AddWithValue("@To", range.To);
        }

        var list = new List<Purchase>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(WithForeign(new Purchase
            {
                Id = r.GetString(0),
                PharmacyId = r.GetString(1),
                DeviceId = r.GetString(2),
                InvoiceNumber = r.GetString(3),
                SupplierId = r.IsDBNull(4) ? null : r.GetString(4),
                SupplierName = r.GetString(5),
                SupplierInvoiceRef = r.IsDBNull(6) ? null : r.GetString(6),
                PurchaseDateUtc = r.GetString(7),
                TotalCostMinor = r.GetInt64(8),
                DiscountMinor = r.GetInt64(9),
                PaidAmountMinor = r.GetInt64(10),
                PaymentStatus = r.GetString(11),
                Notes = r.IsDBNull(12) ? null : r.GetString(12),
                RecordedByUserId = r.GetString(13),
                RecordedByFullName = r.GetString(14),
                CreatedAtUtc = r.GetString(15),
                SupplierCode = r.FieldCount > 16 && !r.IsDBNull(16) ? r.GetString(16) : null,
                RecordedByCode = r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null
            }, r, 18));
        }

        r.Close();
        AttachCancelledDebt(conn, list);
        return list;
    }

    public Purchase? GetById(string purchaseId)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        var purchase = TryLoadPurchaseHeader(conn, tx, purchaseId);
        if (purchase is null) return null;
        purchase.Items = LoadItems(conn, tx, purchase.Id);
        purchase.ReturnDebtCancelledMinor = LoadPriorReturnMoney(conn, tx, purchase.Id).Debt;
        tx.Commit();
        return purchase;
    }

    public List<Purchase> GetPurchasesForSupplier(string supplierId, bool outstandingOnly = false)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT p.Id, p.PharmacyId, p.DeviceId, p.InvoiceNumber, p.SupplierId,
                   COALESCE(s.Name, 'مورد غير محدد'), p.SupplierInvoiceRef,
                   p.PurchaseDateUtc, p.TotalCostMinor, p.DiscountMinor, p.PaidAmountMinor,
                   p.PaymentStatus, p.Notes, p.RecordedByUserId, u.FullName, p.CreatedAtUtc,
                   s.Code, u.Code, {ForeignColumns}
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            WHERE p.SupplierId = @SupplierId
              {(outstandingOnly ? "AND p.PaymentStatus IN ('Unpaid', 'Partial')" : "")}
            ORDER BY p.PurchaseDateUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@SupplierId", supplierId);
        var list = new List<Purchase>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(WithForeign(new Purchase
            {
                Id = r.GetString(0),
                PharmacyId = r.GetString(1),
                DeviceId = r.GetString(2),
                InvoiceNumber = r.GetString(3),
                SupplierId = r.IsDBNull(4) ? null : r.GetString(4),
                SupplierName = r.GetString(5),
                SupplierInvoiceRef = r.IsDBNull(6) ? null : r.GetString(6),
                PurchaseDateUtc = r.GetString(7),
                TotalCostMinor = r.GetInt64(8),
                DiscountMinor = r.GetInt64(9),
                PaidAmountMinor = r.GetInt64(10),
                PaymentStatus = r.GetString(11),
                Notes = r.IsDBNull(12) ? null : r.GetString(12),
                RecordedByUserId = r.GetString(13),
                RecordedByFullName = r.GetString(14),
                CreatedAtUtc = r.GetString(15),
                SupplierCode = r.FieldCount > 16 && !r.IsDBNull(16) ? r.GetString(16) : null,
                RecordedByCode = r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null
            }, r, 18));
        }

        r.Close();
        AttachCancelledDebt(conn, list);
        return list;
    }

    public List<PurchasePayment> GetPaymentsForSupplier(string supplierId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, p.SupplierId, s.Name, p.AmountMinor, p.PaymentMethod, p.PaidAtUtc,
                   p.RecordedByUserId, u.FullName, p.Notes, p.ClientRequestId, p.CreatedAtUtc, p.FinancialAccountId,
                   fa.NameAr, fa.IsActive, p.PaymentNumber, s.Code, fa.Code,
                   p.DebtCurrencyCode, p.DebtForeignMinor, p.PaidCurrencyCode, p.PaidMinor, p.PaidBaseMinor, p.ExchangeRate
            FROM PurchasePayments p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE p.SupplierId = @SupplierId
            ORDER BY p.PaidAtUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@SupplierId", supplierId);
        var list = new List<PurchasePayment>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PurchasePayment
            {
                Id = r.GetString(0),
                SupplierId = r.IsDBNull(1) ? null : r.GetString(1),
                SupplierName = r.IsDBNull(2) ? null : r.GetString(2),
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
                SupplierCode = r.FieldCount > 15 && !r.IsDBNull(15) ? r.GetString(15) : null,
                FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(r, 16),
                DebtCurrencyCode = r.IsDBNull(17) ? null : r.GetString(17),
                DebtForeignMinor = r.IsDBNull(18) ? null : r.GetInt64(18),
                PaidCurrencyCode = r.IsDBNull(19) ? null : r.GetString(19),
                PaidMinor = r.IsDBNull(20) ? null : r.GetInt64(20),
                PaidBaseMinor = r.IsDBNull(21) ? null : r.GetInt64(21),
                ExchangeRate = r.IsDBNull(22) ? null : ExchangeRules.ParseRate(r.GetString(22))
            });
        }

        foreach (var payment in list)
            payment.Allocations = LoadPaymentAllocations(conn, payment.Id);

        return list;
    }

    public SupplierAccount GetSupplierAccount(string supplierId)
    {
        using var conn = _factory.OpenConnection();
        using var custCmd = conn.CreateCommand();
        custCmd.CommandText = """
            SELECT Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc, Code
            FROM Suppliers WHERE Id = @Id LIMIT 1;
            """;
        custCmd.Parameters.AddWithValue("@Id", supplierId);
        using var cr = custCmd.ExecuteReader();
        if (!cr.Read())
            throw new InvalidOperationException("المورد غير موجود.");

        var supplier = new Supplier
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
            Code = cr.FieldCount > 10 && !cr.IsDBNull(10) ? cr.GetString(10) : string.Empty
        };
        cr.Close();

        var purchases = GetPurchasesForSupplier(supplierId);
        supplier.TotalPurchasesMinor = purchases.Sum(p => p.TotalCostMinor);
        supplier.TotalPaidMinor = purchases.Sum(p => p.PaidAmountMinor);
        supplier.PurchasesCount = purchases.Count;

        var openings = SupplierRepository.LoadOpeningBalances(conn, null, supplierId);
        supplier.ForeignDebts = SupplierRepository.LoadForeignDebts(conn, supplierId).GetValueOrDefault(supplierId) ?? [];
        supplier.Credits = SupplierCreditLedger.Load(conn, null, supplierId).GetValueOrDefault(supplierId) ?? [];

        return new SupplierAccount
        {
            Credits = supplier.Credits,
            Supplier = supplier,
            Purchases = purchases,
            OutstandingPurchases = purchases.Where(p => p.NativeRemainingMinor > 0).ToList(),
            Payments = GetPaymentsForSupplier(supplierId),
            OpeningBalances = openings,
            OpeningBalance = openings.FirstOrDefault(o => o.CurrencyCode is null)
        };
    }

    public PurchasePayment RecordSupplierPayment(SupplierPaymentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.SupplierId))
            throw new ArgumentException("المورد مطلوب لتسجيل الدفعة.");
        if (string.IsNullOrWhiteSpace(request.RecordedByUserId))
            throw new ArgumentException("المستخدم غير محدد.");

        PurchasePaymentRules.ValidateAllocations(
            request.AmountMinor,
            request.Allocations.Select(a => (a.TargetKey, a.AmountMinor)).ToList());
        if (request.Allocations.Any(a => a.IsOpeningBalance && !string.IsNullOrWhiteSpace(a.PurchaseId)))
            throw new ArgumentException("التخصيص يكون إما لفاتورة مشتريات أو للرصيد الافتتاحي، لا لكليهما.");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, request.RecordedByUserId, PharmacyOperation.SupplierWrite);
            return PostSupplierPayment(conn, tx, request);
        });
    }

    /// <summary>Posts a validated payment in the caller's transaction. The time paid defaults to now.</summary>
    private static PurchasePayment PostSupplierPayment(
        SqliteConnection conn, SqliteTransaction tx, SupplierPaymentRequest request, string? paidAtUtc = null)
    {
        var clientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId)
            ? null
            : request.ClientRequestId.Trim();
        if (clientRequestId is not null)
        {
            var existingId = FindPaymentIdByClientRequest(conn, tx, clientRequestId);
            if (existingId is not null)
                return LoadPaymentInTx(conn, tx, existingId)!;
        }

        using (var check = conn.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = "SELECT 1 FROM Suppliers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
            check.Parameters.AddWithValue("@Id", request.SupplierId);
            if (check.ExecuteScalar() is null)
                throw new InvalidOperationException("المورد غير موجود.");
        }

        var now = UtcClock.NowIso();
        var debtCurrency = ExchangeRules.ForeignOrNull(request.DebtCurrencyCode, LedgerWriter.CurrencySymbol(conn, tx));
        // Base value released per target, at the rate each debt was recorded with.
        var released = new Dictionary<string, long>(StringComparer.Ordinal);
        long? ForeignOf(SupplierPaymentAllocationRequest alloc) => debtCurrency is null ? null : alloc.AmountMinor;
        foreach (var alloc in request.Allocations.Where(a => a.IsOpeningBalance))
        {
            var opening = SupplierRepository.LoadOpeningBalances(conn, tx, request.SupplierId)
                .FirstOrDefault(o => string.Equals(o.Id, alloc.OpeningBalanceId!.Trim(), StringComparison.Ordinal))
                ?? throw new InvalidOperationException("الرصيد الافتتاحي لا يخص هذا المورد.");
            if (!ExchangeRules.SameCurrency(opening.CurrencyCode, debtCurrency))
                throw new ArgumentException(PurchasePaymentRules.OneCurrencyMessage);
            if (opening.NativeRemainingMinor <= 0)
                throw new ArgumentException("لا يوجد متبقٍ على الرصيد الافتتاحي لهذا المورد.");
            if (alloc.AmountMinor > opening.NativeRemainingMinor)
                throw new ArgumentException("مبلغ الدفعة أكبر من المتبقي على الرصيد الافتتاحي.");
            released.Add(alloc.TargetKey, debtCurrency is null
                ? alloc.AmountMinor
                : ExchangeRules.CarryingValue(opening.RemainingMinor, opening.NativeRemainingMinor, alloc.AmountMinor));
        }

        foreach (var alloc in request.Allocations.Where(a => !a.IsOpeningBalance))
        {
            var invoice = TryLoadPurchaseHeader(conn, tx, alloc.PurchaseId)
                ?? throw new InvalidOperationException("فاتورة المشتريات غير موجودة.");
            if (!string.Equals(invoice.SupplierId, request.SupplierId, StringComparison.Ordinal))
                throw new InvalidOperationException("الفاتورة لا تخص هذا المورد.");
            if (!ExchangeRules.SameCurrency(invoice.CurrencyCode, debtCurrency))
                throw new ArgumentException(PurchasePaymentRules.OneCurrencyMessage);
            invoice.ReturnDebtCancelledMinor = LoadPriorReturnMoney(conn, tx, alloc.PurchaseId).Debt;
            PurchasePaymentRules.ValidateSubsequentPayment(alloc.AmountMinor, invoice.NativeRemainingMinor);
            released.Add(alloc.TargetKey, debtCurrency is null
                ? alloc.AmountMinor
                : ExchangeRules.CarryingValue(invoice.CollectibleRemainingMinor, invoice.NativeRemainingMinor, alloc.AmountMinor));
        }

        var releasedTotal = released.Values.Sum();

        var payment = InsertPaymentWithAllocations(
            conn, tx,
            request.SupplierId,
            releasedTotal,
            string.IsNullOrWhiteSpace(request.PaymentMethod) ? PaymentMethods.Cash : request.PaymentMethod,
            paidAtUtc ?? now,
            request.RecordedByUserId,
            request.Notes,
            clientRequestId,
            request.Allocations.Where(a => !a.IsOpeningBalance)
                .Select(a => (a.PurchaseId, released[a.TargetKey], ForeignOf(a))).ToList(),
            now,
            request.FinancialAccountId,
            debtCurrency,
            debtCurrency is null ? null : request.AmountMinor,
            request.PaidMinor);

        foreach (var alloc in request.Allocations.Where(a => a.IsOpeningBalance))
        {
            var allocId = Guid.NewGuid().ToString("D");
            var openingId = alloc.OpeningBalanceId!.Trim();
            using (var insA = conn.CreateCommand())
            {
                insA.Transaction = tx;
                insA.CommandText = """
                    INSERT INTO SupplierOpeningBalancePaymentAllocations (Id, PaymentId, OpeningBalanceId, AmountMinor, ForeignMinor)
                    VALUES (@Id, @PaymentId, @OpeningId, @Amount, @Foreign);
                    """;
                insA.Parameters.AddWithValue("@Foreign", (object?)ForeignOf(alloc) ?? DBNull.Value);
                insA.Parameters.AddWithValue("@Id", allocId);
                insA.Parameters.AddWithValue("@PaymentId", payment.Id);
                insA.Parameters.AddWithValue("@OpeningId", openingId);
                insA.Parameters.AddWithValue("@Amount", released[alloc.TargetKey]);
                insA.ExecuteNonQuery();
            }

            using (var updOpening = conn.CreateCommand())
            {
                updOpening.Transaction = tx;
                updOpening.CommandText = """
                    UPDATE SupplierOpeningBalances
                    SET PaidAmountMinor = PaidAmountMinor + @Amount, ForeignPaidMinor = ForeignPaidMinor + @Foreign, UpdatedAtUtc = @Now
                    WHERE Id = @Id AND PaidAmountMinor + @Amount <= AmountMinor;
                    """;
                updOpening.Parameters.AddWithValue("@Foreign", ForeignOf(alloc) ?? 0);
                updOpening.Parameters.AddWithValue("@Amount", released[alloc.TargetKey]);
                updOpening.Parameters.AddWithValue("@Now", now);
                updOpening.Parameters.AddWithValue("@Id", openingId);
                if (updOpening.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("تعذر تحديث الرصيد الافتتاحي للمورد.");
            }

            payment.Allocations.Add(new PurchasePaymentAllocation
            {
                Id = allocId,
                PaymentId = payment.Id,
                PurchaseId = "",
                PurchaseInvoiceNumber = SupplierOpeningBalance.DisplayName,
                OpeningBalanceId = openingId,
                AmountMinor = released[alloc.TargetKey],
                ForeignMinor = ForeignOf(alloc)
            });
        }

        foreach (var alloc in request.Allocations.Where(a => !a.IsOpeningBalance))
        {
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE Purchases
                SET PaidAmountMinor = PaidAmountMinor + @Amount,
                    ForeignPaidMinor = ForeignPaidMinor + @Foreign,
                    PaymentStatus = CASE
                        WHEN CurrencyCode IS NOT NULL THEN
                            CASE WHEN ForeignPaidMinor + @Foreign >= ForeignTotalMinor THEN 'Paid' ELSE 'Partial' END
                        WHEN PaidAmountMinor + @Amount >= TotalCostMinor THEN 'Paid'
                        WHEN PaidAmountMinor + @Amount <= 0 THEN 'Unpaid'
                        ELSE 'Partial'
                    END
                WHERE Id = @PurchaseId;
                """;
            upd.Parameters.AddWithValue("@Foreign", ForeignOf(alloc) ?? 0);
            upd.Parameters.AddWithValue("@Amount", released[alloc.TargetKey]);
            upd.Parameters.AddWithValue("@PurchaseId", alloc.PurchaseId);
            upd.ExecuteNonQuery();
        }

        AdjustSupplierBalance(conn, tx, request.SupplierId, -releasedTotal, now);

        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.PurchasePayment, payment.Id,
            SyncOperations.Append, payment);
        UserActivityRepository.Insert(conn, tx, request.RecordedByUserId, UserActivityActions.SupplierPaymentRecorded,
            (string.IsNullOrWhiteSpace(payment.PaymentNumber) ? payment.Id : payment.PaymentNumber) + PaymentAmountText(payment, LedgerWriter.CurrencySymbol(conn, tx)));
        AccountingPoster.PostPurchasePayment(conn, tx, payment);
        return payment;
    }

    /// <summary>Both amounts of a payment that involves a foreign currency; nothing for an ordinary one.</summary>
    private static string PaymentAmountText(PurchasePayment p, string baseSymbol)
    {
        if (p.DebtCurrencyCode is null && p.PaidCurrencyCode is null)
            return "";
        var debt = Money.FormatPlain(p.NativeDebtMinor, p.DebtCurrencyCode ?? baseSymbol);
        return p.IsCrossCurrency
            ? $": سداد {debt} بمبلغ {Money.FormatPlain(p.NativePaidMinor, p.PaidCurrencyCode ?? baseSymbol)}"
            : $": سداد {debt}";
    }

    private static string? FindPaymentIdByClientRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM PurchasePayments WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static PurchasePayment? LoadPaymentInTx(SqliteConnection conn, SqliteTransaction tx, string paymentId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT p.Id, p.SupplierId, s.Name, p.AmountMinor, p.PaymentMethod, p.PaidAtUtc,
                   p.RecordedByUserId, u.FullName, p.Notes, p.ClientRequestId, p.CreatedAtUtc, p.FinancialAccountId,
                   fa.NameAr, fa.IsActive, p.PaymentNumber, s.Code, fa.Code,
                   p.DebtCurrencyCode, p.DebtForeignMinor, p.PaidCurrencyCode, p.PaidMinor, p.PaidBaseMinor, p.ExchangeRate
            FROM PurchasePayments p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE p.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", paymentId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var payment = new PurchasePayment
        {
            Id = r.GetString(0),
            SupplierId = r.IsDBNull(1) ? null : r.GetString(1),
            SupplierName = r.IsDBNull(2) ? null : r.GetString(2),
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
            SupplierCode = r.FieldCount > 15 && !r.IsDBNull(15) ? r.GetString(15) : null,
            FinancialAccountCode = FinancialAccountLabelLookup.ReadCode(r, 16),
            DebtCurrencyCode = r.IsDBNull(17) ? null : r.GetString(17),
            DebtForeignMinor = r.IsDBNull(18) ? null : r.GetInt64(18),
            PaidCurrencyCode = r.IsDBNull(19) ? null : r.GetString(19),
            PaidMinor = r.IsDBNull(20) ? null : r.GetInt64(20),
            PaidBaseMinor = r.IsDBNull(21) ? null : r.GetInt64(21),
            ExchangeRate = r.IsDBNull(22) ? null : ExchangeRules.ParseRate(r.GetString(22))
        };
        r.Close();
        payment.Allocations = LoadPaymentAllocations(conn, payment.Id, tx);
        return payment;
    }

    private static List<PurchasePaymentAllocation> LoadPaymentAllocations(
        SqliteConnection conn, string paymentId, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT a.Id, a.PaymentId, a.PurchaseId, p.InvoiceNumber, a.AmountMinor, NULL, a.ForeignMinor
            FROM PurchasePaymentAllocations a
            INNER JOIN Purchases p ON p.Id = a.PurchaseId
            WHERE a.PaymentId = @PaymentId
            UNION ALL
            SELECT o.Id, o.PaymentId, '', @OpeningName, o.AmountMinor, o.OpeningBalanceId, o.ForeignMinor
            FROM SupplierOpeningBalancePaymentAllocations o
            WHERE o.PaymentId = @PaymentId;
            """;
        cmd.Parameters.AddWithValue("@PaymentId", paymentId);
        cmd.Parameters.AddWithValue("@OpeningName", SupplierOpeningBalance.DisplayName);
        var list = new List<PurchasePaymentAllocation>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PurchasePaymentAllocation
            {
                Id = r.GetString(0),
                PaymentId = r.GetString(1),
                PurchaseId = r.GetString(2),
                PurchaseInvoiceNumber = r.GetString(3),
                AmountMinor = r.GetInt64(4),
                OpeningBalanceId = r.IsDBNull(5) ? null : r.GetString(5),
                ForeignMinor = r.IsDBNull(6) ? null : r.GetInt64(6)
            });
        }
        return list;
    }

    private static PurchasePayment InsertPaymentWithAllocations(
        SqliteConnection conn,
        SqliteTransaction tx,
        string? supplierId,
        long amountMinor,
        string paymentMethod,
        string paidAtUtc,
        string recordedByUserId,
        string? notes,
        string? clientRequestId,
        IReadOnlyList<(string PurchaseId, long AmountMinor, long? ForeignMinor)> allocations,
        string now,
        string? financialAccountId = null,
        string? debtCurrency = null,
        long? debtForeignMinor = null,
        long? accountMinor = null)
    {
        // A base account pays what the user entered for it, which differs from the book value of a foreign debt.
        var leavingBase = debtCurrency is null ? amountMinor : Math.Max(1, accountMinor ?? 0);
        // Supplier credit is no money account: it is used in the currency of the debt and leaves at its own book value.
        var fromCredit = paymentMethod == PaymentMethods.SupplierCredit;
        var creditReleased = fromCredit
            ? SupplierCreditLedger.Release(conn, tx, supplierId, debtCurrency, debtForeignMinor ?? amountMinor)
            : 0;
        var resolved = fromCredit
            ? new ResolvedPaymentAccount { AccountCode = AccountCodes.SupplierCredits, PaymentMethod = paymentMethod, CurrencyCode = debtCurrency }
            : FinancialAccountPaymentResolver.Resolve(
                conn, tx, paymentMethod, financialAccountId, leavingBase, outgoing: true, allowForeign: true);
        var money = !fromCredit
            ? ResolveMoney(amountMinor, debtCurrency, debtForeignMinor, resolved.CurrencyCode, accountMinor)
            : debtCurrency is null ? (null, null, null) : (debtForeignMinor, creditReleased, null);
        if (money.Rate is { } usedRate)
            ForeignLedger.RememberRate(conn, tx, debtCurrency ?? resolved.CurrencyCode!, usedRate);
        var paymentId = Guid.NewGuid().ToString("D");
        var paymentNumber = EntityCodeAllocator.NextSupplierPayment(conn, tx);
        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO PurchasePayments (
                    Id, PaymentNumber, SupplierId, AmountMinor, PaymentMethod, PaidAtUtc,
                    RecordedByUserId, Notes, ClientRequestId, CreatedAtUtc, FinancialAccountId,
                    DebtCurrencyCode, DebtForeignMinor, PaidCurrencyCode, PaidMinor, PaidBaseMinor, ExchangeRate
                ) VALUES (
                    @Id, @PaymentNumber, @SupplierId, @Amount, @Method, @PaidAt,
                    @UserId, @Notes, @ClientRequestId, @Now, @FinancialAccountId,
                    @DebtCurrency, @DebtForeign, @PaidCurrency, @PaidMinor, @PaidBase, @Rate
                );
                """;
            ins.Parameters.AddWithValue("@DebtCurrency", (object?)debtCurrency ?? DBNull.Value);
            ins.Parameters.AddWithValue("@DebtForeign", (object?)debtForeignMinor ?? DBNull.Value);
            ins.Parameters.AddWithValue("@PaidCurrency", (object?)resolved.CurrencyCode ?? DBNull.Value);
            ins.Parameters.AddWithValue("@PaidMinor", (object?)money.PaidMinor ?? DBNull.Value);
            ins.Parameters.AddWithValue("@PaidBase", (object?)money.PaidBaseMinor ?? DBNull.Value);
            ins.Parameters.AddWithValue("@Rate", money.Rate is { } r ? ExchangeRules.RateText(r) : DBNull.Value);
            ins.Parameters.AddWithValue("@Id", paymentId);
            ins.Parameters.AddWithValue("@PaymentNumber", paymentNumber);
            ins.Parameters.AddWithValue("@SupplierId", (object?)supplierId ?? DBNull.Value);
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
        if (fromCredit)
        {
            SupplierCreditLedger.Insert(conn, tx, new SupplierCreditMovement
            {
                SupplierId = supplierId!,
                Kind = SupplierCreditKinds.Payment,
                ReferenceId = paymentId,
                CurrencyCode = debtCurrency,
                AmountMinor = -creditReleased,
                ForeignMinor = debtCurrency is null ? null : -debtForeignMinor,
                Notes = paymentNumber,
                RecordedByUserId = recordedByUserId,
                OccurredAtUtc = now
            });
        }

        var allocEntities = new List<PurchasePaymentAllocation>();
        foreach (var (purchaseId, amount, foreign) in allocations)
        {
            var allocId = Guid.NewGuid().ToString("D");
            using var insA = conn.CreateCommand();
            insA.Transaction = tx;
            insA.CommandText = """
                INSERT INTO PurchasePaymentAllocations (Id, PaymentId, PurchaseId, AmountMinor, ForeignMinor)
                VALUES (@Id, @PaymentId, @PurchaseId, @Amount, @Foreign);
                """;
            insA.Parameters.AddWithValue("@Foreign", (object?)foreign ?? DBNull.Value);
            insA.Parameters.AddWithValue("@Id", allocId);
            insA.Parameters.AddWithValue("@PaymentId", paymentId);
            insA.Parameters.AddWithValue("@PurchaseId", purchaseId);
            insA.Parameters.AddWithValue("@Amount", amount);
            insA.ExecuteNonQuery();
            allocEntities.Add(new PurchasePaymentAllocation
            {
                Id = allocId,
                PaymentId = paymentId,
                PurchaseId = purchaseId,
                AmountMinor = amount,
                ForeignMinor = foreign
            });
        }

        string? userName = null;
        using (var uCmd = conn.CreateCommand())
        {
            uCmd.Transaction = tx;
            uCmd.CommandText = "SELECT FullName FROM Users WHERE Id = @Id;";
            uCmd.Parameters.AddWithValue("@Id", recordedByUserId);
            userName = uCmd.ExecuteScalar()?.ToString();
        }

        string? supplierCode = null;
        string? supplierName = null;
        if (!string.IsNullOrWhiteSpace(supplierId))
        {
            using var sCmd = conn.CreateCommand();
            sCmd.Transaction = tx;
            sCmd.CommandText = "SELECT Code, Name FROM Suppliers WHERE Id = @Id LIMIT 1;";
            sCmd.Parameters.AddWithValue("@Id", supplierId);
            using var sr = sCmd.ExecuteReader();
            if (sr.Read())
            {
                supplierCode = sr.IsDBNull(0) ? null : sr.GetString(0);
                supplierName = sr.IsDBNull(1) ? null : sr.GetString(1);
            }
        }

        var payment = new PurchasePayment
        {
            Id = paymentId,
            PaymentNumber = paymentNumber,
            SupplierId = supplierId,
            SupplierCode = supplierCode,
            SupplierName = supplierName,
            AmountMinor = amountMinor,
            DebtCurrencyCode = debtCurrency,
            DebtForeignMinor = debtForeignMinor,
            PaidCurrencyCode = resolved.CurrencyCode,
            PaidMinor = money.PaidMinor,
            PaidBaseMinor = money.PaidBaseMinor,
            ExchangeRate = money.Rate,
            PaymentMethod = paymentMethod,
            FinancialAccountId = resolved.FinancialAccountId,
            LedgerAccountCode = resolved.AccountCode,
            PaidAtUtc = paidAtUtc,
            RecordedByUserId = recordedByUserId,
            RecordedByFullName = userName,
            Notes = notes,
            ClientRequestId = clientRequestId,
            CreatedAtUtc = now,
            Allocations = allocEntities
        };
        FinancialAccountLabelLookup.Apply(conn, tx, payment);
        return payment;
    }

    /// <summary>What leaves the account, in its own currency and in the base one. All null for an ordinary payment.</summary>
    private static (long? PaidMinor, long? PaidBaseMinor, decimal? Rate) ResolveMoney(
        long releasedMinor, string? debtCurrency, long? debtForeignMinor, string? accountCurrency, long? accountMinor)
    {
        if (ExchangeRules.SameCurrency(debtCurrency, accountCurrency))
        {
            var same = debtForeignMinor ?? releasedMinor;
            if (accountMinor is { } entered && entered != same)
                throw new ArgumentException(PurchasePaymentRules.SameCurrencyAmountMessage);
            return debtCurrency is null ? (null, null, null) : (same, releasedMinor, null);
        }

        if (accountMinor is not > 0)
            throw new ArgumentException(PurchasePaymentRules.PaidAmountRequiredMessage);
        var paid = accountMinor.Value;
        return accountCurrency is null
            ? (paid, paid, ExchangeRules.ValidateRate((decimal)paid / debtForeignMinor!.Value))
            : (paid, releasedMinor, debtCurrency is null ? ExchangeRules.ValidateRate((decimal)releasedMinor / paid) : null);
    }

    private static void AdjustSupplierBalance(
        SqliteConnection conn, SqliteTransaction tx, string supplierId, long deltaMinor, string now)
    {
        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = """
            UPDATE Suppliers
            SET BalanceMinor = BalanceMinor + @Delta,
                UpdatedAtUtc = @Now,
                RowVersion = RowVersion + 1
            WHERE Id = @SupplierId AND DeletedAtUtc IS NULL;
            """;
        upd.Parameters.AddWithValue("@Delta", deltaMinor);
        upd.Parameters.AddWithValue("@Now", now);
        upd.Parameters.AddWithValue("@SupplierId", supplierId);
        if (upd.ExecuteNonQuery() != 1)
            throw new ArgumentException("المورد المحدد غير موجود أو محذوف.");

        using var clamp = conn.CreateCommand();
        clamp.Transaction = tx;
        clamp.CommandText = "UPDATE Suppliers SET BalanceMinor = 0 WHERE Id = @Id AND BalanceMinor < 0;";
        clamp.Parameters.AddWithValue("@Id", supplierId);
        clamp.ExecuteNonQuery();
    }

    private static Purchase? TryGetByClientRequestId(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM Purchases WHERE ClientRequestId = @ClientRequestId LIMIT 1;";
        cmd.Parameters.AddWithValue("@ClientRequestId", clientRequestId);
        var idObj = cmd.ExecuteScalar();
        if (idObj is null or DBNull) return null;
        var purchase = TryLoadPurchaseHeader(conn, tx, Convert.ToString(idObj)!);
        if (purchase is null) return null;
        purchase.Items = LoadItems(conn, tx, purchase.Id);
        return purchase;
    }

    private static Purchase? TryLoadPurchaseHeader(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT p.Id, p.PharmacyId, p.DeviceId, p.InvoiceNumber, p.SupplierId,
                   COALESCE(s.Name, 'مورد غير محدد'), p.SupplierInvoiceRef,
                   p.PurchaseDateUtc, p.TotalCostMinor, p.DiscountMinor, p.PaidAmountMinor,
                   p.PaymentStatus, p.ClientRequestId, p.Notes, p.RecordedByUserId, p.CreatedAtUtc,
                   s.Code, u.FullName, u.Code, {ForeignColumns}
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            LEFT JOIN Users u ON u.Id = p.RecordedByUserId
            WHERE p.Id = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", purchaseId);
        Purchase purchase;
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return null;
            purchase = WithForeign(new Purchase
            {
                Id = r.GetString(0),
                PharmacyId = r.GetString(1),
                DeviceId = r.GetString(2),
                InvoiceNumber = r.GetString(3),
                SupplierId = r.IsDBNull(4) ? null : r.GetString(4),
                SupplierName = r.GetString(5),
                SupplierInvoiceRef = r.IsDBNull(6) ? null : r.GetString(6),
                PurchaseDateUtc = r.GetString(7),
                TotalCostMinor = r.GetInt64(8),
                DiscountMinor = r.GetInt64(9),
                PaidAmountMinor = r.GetInt64(10),
                PaymentStatus = r.GetString(11),
                ClientRequestId = r.IsDBNull(12) ? null : r.GetString(12),
                Notes = r.IsDBNull(13) ? null : r.GetString(13),
                RecordedByUserId = r.GetString(14),
                CreatedAtUtc = r.GetString(15),
                SupplierCode = r.FieldCount > 16 && !r.IsDBNull(16) ? r.GetString(16) : null,
                RecordedByFullName = r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null,
                RecordedByCode = r.FieldCount > 18 && !r.IsDBNull(18) ? r.GetString(18) : null
            }, r, 19);
        }

        FinancialAccountLabelLookup.AttachToPurchase(conn, tx, purchase);
        return purchase;
    }

    private static List<PurchaseItem> LoadItems(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, PurchaseId, MedicineId, BatchId, BatchNumber, ExpiryDate,
                   Quantity, UnitCostMinor, UnitSalePriceMinor, LineTotalMinor,
                   PackagingUnitNameAr, PackagingQty, PackagingFactor, PackagingBreakdown, ForeignLineTotalMinor, FreeQuantity
            FROM PurchaseItems
            WHERE PurchaseId = @PurchaseId
            ORDER BY rowid ASC;
            """;
        cmd.Parameters.AddWithValue("@PurchaseId", purchaseId);
        var items = new List<PurchaseItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            items.Add(new PurchaseItem
            {
                Id = r.GetString(0),
                PurchaseId = r.GetString(1),
                MedicineId = r.GetString(2),
                BatchId = r.GetString(3),
                BatchNumber = r.GetString(4),
                ExpiryDate = r.GetString(5),
                Quantity = r.GetInt32(6),
                UnitCostMinor = r.GetInt64(7),
                UnitSalePriceMinor = r.GetInt64(8),
                LineTotalMinor = r.GetInt64(9),
                PackagingUnitNameAr = r.IsDBNull(10) ? null : r.GetString(10),
                PackagingQty = r.IsDBNull(11) ? null : r.GetInt32(11),
                PackagingFactor = r.IsDBNull(12) ? 1 : r.GetInt32(12),
                PackagingBreakdown = r.IsDBNull(13) ? null : r.GetString(13),
                ForeignLineTotalMinor = r.IsDBNull(14) ? null : r.GetInt64(14),
                FreeQuantity = r.GetInt32(15)
            });
        }
        return items;
    }

    /// <summary>
    /// Adds to a batch. One that still has stock then carries the weighted average of what is left and what came in, so its
    /// value stays equal to what was paid. <paramref name="roundingMinor"/> is what the average cannot carry.
    /// </summary>
    private static MedicineBatch UpsertBatch(
        SqliteConnection conn,
        SqliteTransaction tx,
        string medicineId,
        string batchNumber,
        string expiryDate,
        int quantityToAdd,
        long unitCostMinor,
        string now,
        out long roundingMinor)
    {
        var (unitCost, rounding) = (unitCostMinor, 0L);
        using (var existing = conn.CreateCommand())
        {
            existing.Transaction = tx;
            existing.CommandText = """
                SELECT QuantityRemaining, UnitCostMinor FROM MedicineBatches
                WHERE MedicineId = @MedicineId AND BatchNumber = @BatchNumber AND ExpiryDate = @ExpiryDate;
                """;
            existing.Parameters.AddWithValue("@MedicineId", medicineId);
            existing.Parameters.AddWithValue("@BatchNumber", batchNumber);
            existing.Parameters.AddWithValue("@ExpiryDate", expiryDate);
            using var current = existing.ExecuteReader();
            if (current.Read())
                (unitCost, rounding) = PurchaseReceivingRules.MergedCost(current.GetInt32(0), current.GetInt64(1), quantityToAdd, unitCostMinor);
        }
        roundingMinor = rounding;

        using var upsert = conn.CreateCommand();
        upsert.Transaction = tx;
        upsert.CommandText = """
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc
            ) VALUES (
                @Id, @MedicineId, @BatchNumber, @ExpiryDate, @Qty,
                @Cost, 1, @Now, @Now
            )
            ON CONFLICT(MedicineId, BatchNumber, ExpiryDate) DO UPDATE SET
                QuantityRemaining = MedicineBatches.QuantityRemaining + excluded.QuantityRemaining,
                UnitCostMinor = excluded.UnitCostMinor,
                RowVersion = MedicineBatches.RowVersion + 1,
                UpdatedAtUtc = excluded.UpdatedAtUtc
            RETURNING
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc;
            """;
        upsert.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
        upsert.Parameters.AddWithValue("@MedicineId", medicineId);
        upsert.Parameters.AddWithValue("@BatchNumber", batchNumber);
        upsert.Parameters.AddWithValue("@ExpiryDate", expiryDate);
        upsert.Parameters.AddWithValue("@Qty", quantityToAdd);
        upsert.Parameters.AddWithValue("@Cost", unitCost);
        upsert.Parameters.AddWithValue("@Now", now);

        using var r = upsert.ExecuteReader();
        if (!r.Read())
            throw new InvalidOperationException("تعذر حفظ تشغيلة المشتريات.");

        return new MedicineBatch
        {
            Id = r.GetString(0),
            MedicineId = r.GetString(1),
            BatchNumber = r.GetString(2),
            ExpiryDate = r.GetString(3),
            QuantityRemaining = r.GetInt32(4),
            UnitCostMinor = r.GetInt64(5),
            RowVersion = r.GetInt64(6),
            CreatedAtUtc = r.GetString(7),
            UpdatedAtUtc = r.GetString(8)
        };
    }
}
