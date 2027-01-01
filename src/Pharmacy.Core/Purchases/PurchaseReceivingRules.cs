using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;

namespace Pharmacy.Core.Purchases;

/// <summary>
/// Pure purchase-receiving business rules reusable by desktop and future Web API.
/// No UI or database dependencies.
/// </summary>
public static class PurchasePaymentStatuses
{
    public const string Unpaid = "Unpaid";
    public const string Partial = "Partial";
    public const string Paid = "Paid";
}

public readonly record struct PurchaseTotals(
    long SubtotalMinor,
    long DiscountMinor,
    long NetTotalMinor,
    long PaidAmountMinor,
    long RemainingMinor,
    string PaymentStatus);

public static class PurchaseReceivingRules
{
    public const string NegativeFreeQuantityMessage = "الكمية المجانية لا يمكن أن تكون سالبة.";

    public const string SupplierRequiredForBalanceMessage =
        "اختر مورداً عندما يتبقى مبلغ على فاتورة المشتريات. الدين لا يُسجَّل بدون مورد.";

    public static void ValidateSupplierForBalance(string? supplierId, long remainingMinor)
    {
        if (remainingMinor > 0 && string.IsNullOrWhiteSpace(supplierId))
            throw new ArgumentException(SupplierRequiredForBalanceMessage);
    }

    public static void ValidateItems(IReadOnlyList<(string MedicineId, int Quantity, long UnitCostMinor, long UnitSalePriceMinor, string ExpiryDate)> items)
    {
        if (items.Count == 0)
            throw new ArgumentException("يجب إضافة صنف واحد على الأقل لفاتورة المشتريات.");

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.MedicineId))
                throw new ArgumentException("معرف الدواء مطلوب لكل صنف.");
            if (item.Quantity <= 0)
                throw new ArgumentException("كمية الشراء يجب أن تكون أكبر من صفر.");
            if (item.UnitCostMinor < 0)
                throw new ArgumentException("تكلفة الوحدة يجب ألا تكون سالبة.");
            if (item.UnitSalePriceMinor < 0)
                throw new ArgumentException("سعر البيع يجب ألا يكون سالباً.");
            if (string.IsNullOrWhiteSpace(item.ExpiryDate))
                throw new ArgumentException("تاريخ الصلاحية مطلوب لكل صنف.");
        }
    }

    public static PurchaseTotals ComputeTotals(long subtotalMinor, long discountMinor, long paidAmountMinor)
    {
        if (subtotalMinor < 0)
            throw new ArgumentException("إجمالي المشتريات غير صالح.");
        if (discountMinor < 0)
            throw new ArgumentException("الخصم يجب ألا يكون سالباً.");
        if (discountMinor > subtotalMinor)
            throw new ArgumentException("الخصم لا يمكن أن يتجاوز إجمالي فاتورة المشتريات.");
        if (paidAmountMinor < 0)
            throw new ArgumentException("المبلغ المدفوع يجب ألا يكون سالباً.");

        var net = subtotalMinor - discountMinor;
        if (paidAmountMinor > net)
            throw new ArgumentException("المبلغ المدفوع لا يمكن أن يتجاوز صافي فاتورة المشتريات.");

        var remaining = net - paidAmountMinor;
        var status = remaining <= 0
            ? PurchasePaymentStatuses.Paid
            : paidAmountMinor <= 0
                ? PurchasePaymentStatuses.Unpaid
                : PurchasePaymentStatuses.Partial;

        return new PurchaseTotals(subtotalMinor, discountMinor, net, paidAmountMinor, remaining, status);
    }

    /// <summary>
    /// Invoice subtotal exactly as stored on receive: each line is the entered unit cost × entered quantity, so a pack
    /// price that does not divide by its factor keeps its full value (see <see cref="CostRounding"/> for the stock side).
    /// </summary>
    public static long ComputeSubtotal(IEnumerable<(int Quantity, long UnitCostMinor, int PackagingFactor)> lines)
    {
        long subtotal = 0;
        foreach (var (quantity, unitCostMinor, packagingFactor) in lines)
        {
            var factor = packagingFactor < 1 ? 1 : packagingFactor;
            PackagingUnitRules.ToBaseQuantity(quantity, factor);
            subtotal = checked(subtotal + PackagingUnitRules.LineTotal(unitCostMinor, quantity));
        }
        return subtotal;
    }

    /// <summary>
    /// Stock is valued per حبة in whole minor units, so a line whose cost does not divide by its factor stocks slightly
    /// less than it costs. This is that difference over all lines (always ≥ 0, below one minor unit per حبة); the
    /// receive journal books it to cost of goods so inventory matches the batches and payables match the invoice.
    /// </summary>
    public static long CostRounding(IEnumerable<(int Quantity, long UnitCostMinor, int PackagingFactor)> lines)
    {
        long rounding = 0;
        foreach (var (quantity, unitCostMinor, packagingFactor) in lines)
        {
            var factor = packagingFactor < 1 ? 1 : packagingFactor;
            var baseQty = PackagingUnitRules.ToBaseQuantity(quantity, factor);
            var stocked = checked(PackagingUnitRules.ToBaseUnitPrice(unitCostMinor, factor) * baseQty);
            rounding = checked(rounding + PackagingUnitRules.LineTotal(unitCostMinor, quantity) - stocked);
        }
        return rounding;
    }

    /// <param name="discountMinor">Invoice discount, which the stock costs already leave out (see <see cref="StockCostsOf"/>).</param>
    public static long CostRounding(IEnumerable<PurchaseCreateItemRequest> items, long discountMinor = 0)
    {
        var lines = items as IReadOnlyList<PurchaseCreateItemRequest> ?? items.ToList();
        var costs = StockCostsOf(lines, discountMinor);
        var rounding = -discountMinor;
        for (var i = 0; i < lines.Count; i++)
        {
            var stocked = checked(costs[i] * ReceivedQuantityOf(lines[i]));
            rounding = checked(rounding + LineTotalOf(lines[i]) - stocked);
        }
        return rounding;
    }

    public static long ComputeSubtotal(IEnumerable<PurchaseCreateItemRequest> items)
    {
        long subtotal = 0;
        foreach (var item in items)
            subtotal = checked(subtotal + LineTotalOf(item));
        return subtotal;
    }

    /// <summary>The same lines with their cost in the base currency. Quantities and sale prices stay as entered.</summary>
    public static List<PurchaseCreateItemRequest> ToBaseCurrency(IEnumerable<PurchaseCreateItemRequest> items, decimal rate) =>
        items.Select(i => new PurchaseCreateItemRequest
        {
            MedicineId = i.MedicineId,
            BatchNumber = i.BatchNumber,
            ExpiryDate = i.ExpiryDate,
            Quantity = i.Quantity,
            FreeQuantity = i.FreeQuantity,
            FreeUnitFactor = i.FreeUnitFactor,
            UnitCostMinor = i.UnitCostMinor < 0 ? i.UnitCostMinor : ExchangeRules.ToBase(i.UnitCostMinor, rate),
            UnitSalePriceMinor = i.UnitSalePriceMinor,
            PackagingUnitNameAr = i.PackagingUnitNameAr,
            PackagingFactor = i.PackagingFactor,
            PriceUnitFactor = i.PriceUnitFactor,
            PackagingBreakdown = i.PackagingBreakdown
        }).ToList();

    private static int QuantityFactor(PurchaseCreateItemRequest item) => item.PackagingFactor < 1 ? 1 : item.PackagingFactor;

    /// <summary>Factor of the unit the line's cost and sale price are quoted in.</summary>
    public static int PriceFactorOf(PurchaseCreateItemRequest item) =>
        item.PriceUnitFactor >= 1 ? item.PriceUnitFactor : QuantityFactor(item);

    public static int BaseQuantityOf(PurchaseCreateItemRequest item) =>
        PackagingUnitRules.ToBaseQuantity(item.Quantity, QuantityFactor(item));

    /// <summary>Free units of the line in base units.</summary>
    public static int FreeQuantityOf(PurchaseCreateItemRequest item)
    {
        if (item.FreeQuantity < 0)
            throw new ArgumentException(NegativeFreeQuantityMessage);
        return PackagingUnitRules.ToBaseQuantity(item.FreeQuantity, item.FreeUnitFactor >= 1 ? item.FreeUnitFactor : PriceFactorOf(item));
    }

    /// <summary>All units entering the stock, in base units: purchased and free.</summary>
    public static int ReceivedQuantityOf(PurchaseCreateItemRequest item) =>
        PackagingUnitRules.CompositeToBase([(BaseQuantityOf(item), 1), (FreeQuantityOf(item), 1)]);

    /// <summary>
    /// Stock cost per base unit of every line, rounded down. Batches carry their real acquisition cost, so what a line costs
    /// is spread over all the units it brought in, free ones included: 100 paid + 50 free for 100,000 cost 666.67 each.
    /// Free goods entered on a line of their own (another batch or expiry) share the cost of the same medicine's purchased
    /// lines on the invoice. A line without free goods keeps the price it was bought at.
    /// An invoice discount lowers every line in proportion to its value, so it becomes profit only when the goods are sold.
    /// </summary>
    public static IReadOnlyList<long> StockCostsOf(IReadOnlyList<PurchaseCreateItemRequest> items, long discountMinor = 0)
    {
        var subtotal = discountMinor > 0 ? ComputeSubtotal(items) : 0;
        long PerUnit(long valueMinor, long quantity) => subtotal == 0
            ? valueMinor / quantity
            : (long)((Int128)valueMinor * (subtotal - discountMinor) / ((Int128)subtotal * quantity));

        var shared = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var medicine in items.GroupBy(i => i.MedicineId, StringComparer.Ordinal))
        {
            if (medicine.Any(i => BaseQuantityOf(i) == 0 && FreeQuantityOf(i) > 0))
                shared[medicine.Key] = PerUnit(ComputeSubtotal(medicine), medicine.Sum(i => (long)ReceivedQuantityOf(i)));
        }
        return items.Select(i => shared.TryGetValue(i.MedicineId, out var cost) ? cost
            : (FreeQuantityOf(i) > 0 || subtotal > 0) && ReceivedQuantityOf(i) > 0 ? PerUnit(LineTotalOf(i), ReceivedQuantityOf(i))
            : BaseCostOf(i)).ToList();
    }

    /// <summary>Purchase price per base unit (rounded down; the remainder is <see cref="CostRounding(IEnumerable{PurchaseCreateItemRequest})"/>).</summary>
    public static long BaseCostOf(PurchaseCreateItemRequest item) =>
        PackagingUnitRules.ToBaseUnitPrice(item.UnitCostMinor, PriceFactorOf(item));

    public static long BaseSalePriceOf(PurchaseCreateItemRequest item) =>
        item.UnitSalePriceMinor <= 0 ? 0 : PackagingUnitRules.ToBaseUnitPrice(item.UnitSalePriceMinor, PriceFactorOf(item));

    /// <summary>
    /// Stored line total: entered cost × entered quantity when both use the same unit (unchanged behaviour); for a mixed
    /// quantity priced per a larger unit, cost × base quantity ÷ that unit's factor, rounded half up.
    /// </summary>
    public static long LineTotalOf(PurchaseCreateItemRequest item)
    {
        var baseQty = BaseQuantityOf(item);
        var priceFactor = PriceFactorOf(item);
        return priceFactor == QuantityFactor(item)
            ? PackagingUnitRules.LineTotal(item.UnitCostMinor, item.Quantity)
            : PackagingUnitRules.ProratedLineTotal(item.UnitCostMinor, priceFactor, baseQty);
    }

    /// <summary>
    /// Paid amount for a receive, decided against the net total the caller just calculated
    /// (never a UI-side estimate). Manual amounts keep their existing validation in <see cref="ComputeTotals"/>.
    /// </summary>
    public static long ResolvePaidAmount(
        PurchasePaymentMode mode,
        long subtotalMinor,
        long discountMinor,
        long manualPaidMinor)
    {
        switch (mode)
        {
            case PurchasePaymentMode.ManualAmount:
                return manualPaidMinor;
            case PurchasePaymentMode.SupplierDebt:
                return 0;
            case PurchasePaymentMode.PayFullAmount:
                return ComputeTotals(subtotalMinor, discountMinor, 0).NetTotalMinor;
            default:
                throw new ArgumentException("طريقة سداد فاتورة المشتريات غير معروفة.");
        }
    }

    /// <summary>Money leaving an account when part of the invoice is taken from supplier credit.</summary>
    public static long ResolvePaidAmount(
        PurchasePaymentMode mode, long subtotalMinor, long discountMinor, long manualPaidMinor, long supplierCreditMinor) =>
        supplierCreditMinor == 0
            ? ResolvePaidAmount(mode, subtotalMinor, discountMinor, manualPaidMinor)
            : SupplierCreditRules.CashPart(
                mode, ComputeTotals(subtotalMinor, discountMinor, 0).NetTotalMinor, manualPaidMinor, supplierCreditMinor);

    /// <summary>
    /// Cost per base unit of a batch after units came in at another cost: the weighted average, rounded down. The second
    /// value is what the rounding leaves out of the stock value; it is never negative.
    /// </summary>
    public static (long UnitCostMinor, long RoundingMinor) MergedCost(
        int remainingQuantity, long remainingCostMinor, int addedQuantity, long addedCostMinor)
    {
        if (remainingQuantity <= 0 || remainingCostMinor == addedCostMinor)
            return (addedCostMinor, 0);
        var value = checked(remainingQuantity * remainingCostMinor + addedQuantity * addedCostMinor);
        var quantity = (long)remainingQuantity + addedQuantity;
        return (value / quantity, value % quantity);
    }

    public const string CancelledStatus = "ملغاة";

    /// <summary>Payment status of a saved invoice, or that it was cancelled.</summary>
    public static string DescribeStatus(Purchase purchase) =>
        purchase.IsCancelled ? CancelledStatus
        : purchase.IsFullyReturned ? purchase.KeepsFreeGoods ? "أُرجع المشترى وبقي المجاني" : "مرتجعة بالكامل"
        : DescribePaymentStatus(purchase.PaymentStatus);

    public static string DescribePaymentStatus(string status) => status switch
    {
        PurchasePaymentStatuses.Paid => "مدفوعة بالكامل",
        PurchasePaymentStatuses.Partial => "مدفوعة جزئياً",
        PurchasePaymentStatuses.Unpaid => "غير مدفوعة",
        _ => status
    };
}
