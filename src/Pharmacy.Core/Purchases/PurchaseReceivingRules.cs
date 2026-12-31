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

    public static long CostRounding(IEnumerable<PurchaseCreateItemRequest> items)
    {
        long rounding = 0;
        foreach (var item in items)
        {
            var stocked = checked(BaseCostOf(item) * BaseQuantityOf(item));
            rounding = checked(rounding + LineTotalOf(item) - stocked);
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

    /// <summary>Stock cost per base unit (rounded down; the remainder is <see cref="CostRounding(IEnumerable{PurchaseCreateItemRequest})"/>).</summary>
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

    public const string CancelledStatus = "ملغاة";

    /// <summary>Payment status of a saved invoice, or that it was cancelled.</summary>
    public static string DescribeStatus(Purchase purchase) =>
        purchase.IsCancelled ? CancelledStatus
        : purchase.IsFullyReturned ? "مرتجعة بالكامل"
        : DescribePaymentStatus(purchase.PaymentStatus);

    public static string DescribePaymentStatus(string status) => status switch
    {
        PurchasePaymentStatuses.Paid => "مدفوعة بالكامل",
        PurchasePaymentStatuses.Partial => "مدفوعة جزئياً",
        PurchasePaymentStatuses.Unpaid => "غير مدفوعة",
        _ => status
    };
}
