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
    /// Invoice subtotal exactly as stored on receive: each line is normalized to per-base (حبة)
    /// cost × base quantity, so a pack price not divisible by its factor drops the remainder.
    /// </summary>
    public static long ComputeSubtotal(IEnumerable<(int Quantity, long UnitCostMinor, int PackagingFactor)> lines)
    {
        long subtotal = 0;
        foreach (var (quantity, unitCostMinor, packagingFactor) in lines)
        {
            var factor = packagingFactor < 1 ? 1 : packagingFactor;
            var baseQty = PackagingUnitRules.ToBaseQuantity(quantity, factor);
            var baseCost = PackagingUnitRules.ToBaseUnitPrice(unitCostMinor, factor);
            subtotal = checked(subtotal + baseCost * baseQty);
        }
        return subtotal;
    }

    public static long ComputeSubtotal(IEnumerable<PurchaseCreateItemRequest> items) =>
        ComputeSubtotal(items.Select(i => (i.Quantity, i.UnitCostMinor, i.PackagingFactor)));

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

    public static string DescribePaymentStatus(string status) => status switch
    {
        PurchasePaymentStatuses.Paid => "مدفوعة بالكامل",
        PurchasePaymentStatuses.Partial => "مدفوعة جزئياً",
        PurchasePaymentStatuses.Unpaid => "غير مدفوعة",
        _ => status
    };
}
