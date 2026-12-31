using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Sales;

public static class SalePaymentStatuses
{
    public const string Unpaid = "Unpaid";
    public const string Partial = "Partial";
    public const string Paid = "Paid";
}

public readonly record struct SalePaymentTotals(
    long NetTotalMinor,
    long AppliedPaidMinor,
    long TenderedMinor,
    long ChangeMinor,
    long RemainingMinor,
    string PaymentStatus,
    bool RequiresCustomer);

/// <summary>
/// Pure AR / POS payment rules reusable by desktop and future Web API.
/// </summary>
public static class SalePaymentRules
{
    /// <summary>
    /// Computes how a tender/payment applies to a sale at checkout.
    /// A tender of zero is zero received. Any remaining balance requires a registered customer.
    /// A tender that covers the net may stay anonymous. Surplus is change, not advance credit.
    /// </summary>
    public const string NonCashOverTenderMessage =
        "الدفع بغير النقد لا يقبل مبلغاً أكبر من صافي الفاتورة. الباقي يُصرف نقداً فقط.";

    public const string BaseAccountMessage = "الحساب المختار بالعملة الأساسية، ولا يستقبل مبلغاً أجنبياً.";
    public const string ForeignAmountRequiredMessage = "أدخل المبلغ المستلم بعملة الحساب المختار.";
    public const string ForeignAmountShortMessage = "قيمة المبلغ المستلم أقل من مبلغ الدفعة.";

    public static SalePaymentTotals ComputeCheckoutPayment(
        long netTotalMinor,
        long paidOrTenderedMinor,
        bool hasCustomer,
        string? paymentMethod = null)
    {
        if (netTotalMinor < 0)
            throw new ArgumentException("صافي الفاتورة غير صالح.");
        if (paidOrTenderedMinor < 0)
            throw new ArgumentException("المبلغ المدفوع يجب ألا يكون سالباً.");

        var tendered = paidOrTenderedMinor;
        var method = string.IsNullOrWhiteSpace(paymentMethod) ? PaymentMethods.Cash : paymentMethod.Trim();
        if (tendered > netTotalMinor && !string.Equals(method, PaymentMethods.Cash, StringComparison.Ordinal))
            throw new ArgumentException(NonCashOverTenderMessage);

        if (tendered < netTotalMinor)
        {
            if (!hasCustomer)
                throw new ArgumentException("البيع الآجل أو الدفع الجزئي يتطلب اختيار عميل مسجّل.");

            var remaining = netTotalMinor - tendered;
            var status = tendered <= 0 ? SalePaymentStatuses.Unpaid : SalePaymentStatuses.Partial;
            return new SalePaymentTotals(netTotalMinor, tendered, tendered, 0, remaining, status, true);
        }

        // Fully covered (tendered >= net): apply net; surplus is change, not advance credit.
        var change = tendered - netTotalMinor;
        return new SalePaymentTotals(netTotalMinor, netTotalMinor, tendered, change, 0, SalePaymentStatuses.Paid, false);
    }

    public static void ValidateSubsequentPayment(long amountMinor, long remainingDueMinor)
    {
        if (amountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");
        if (remainingDueMinor <= 0)
            throw new ArgumentException("لا يوجد رصيد مستحق على هذه الفاتورة.");
        if (amountMinor > remainingDueMinor)
            throw new ArgumentException("مبلغ الدفعة أكبر من المتبقي على الفاتورة.");
    }

    public static void ValidateAllocations(long paymentAmountMinor, IReadOnlyList<(string SaleId, long AmountMinor)> allocations) =>
        ValidateAllocations(paymentAmountMinor, allocations.Select(a => ((string?)a.SaleId, (string?)null, a.AmountMinor)).ToList());

    public static void ValidateAllocations(
        long paymentAmountMinor,
        IReadOnlyList<(string? SaleId, string? OpeningDebtId, long AmountMinor)> allocations)
    {
        if (paymentAmountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");
        if (allocations.Count == 0)
            throw new ArgumentException("يجب تخصيص الدفعة لفاتورة واحدة على الأقل.");

        long sum = 0;
        foreach (var (saleId, openingDebtId, amount) in allocations)
        {
            var hasSale = !string.IsNullOrWhiteSpace(saleId);
            var hasOpening = !string.IsNullOrWhiteSpace(openingDebtId);
            if (hasSale == hasOpening)
                throw new ArgumentException("كل تخصيص يجب أن يخص فاتورة أو ديناً افتتاحياً.");
            if (amount <= 0)
                throw new ArgumentException("مبلغ التخصيص يجب أن يكون أكبر من صفر.");
            sum += amount;
        }

        if (sum != paymentAmountMinor)
            throw new ArgumentException("مجموع التخصيصات يجب أن يساوي مبلغ الدفعة بالكامل.");
    }

    public readonly record struct CollectibleObligation(
        string? SaleId,
        string? OpeningDebtId,
        string OccurredAtUtc,
        long Sequence,
        long RemainingMinor);

    /// <summary>
    /// Splits a lump-sum collection across the oldest collectible obligations.
    /// Opening debt and invoices share one date order. The caller must load remaining amounts inside the posting transaction.
    /// </summary>
    public static List<CustomerPaymentAllocationRequest> AllocateOldestFirst(
        long amountMinor,
        IReadOnlyList<CollectibleObligation> obligations)
    {
        if (amountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");

        var ordered = obligations
            .Where(item => item.RemainingMinor > 0
                && (!string.IsNullOrWhiteSpace(item.SaleId) ^ !string.IsNullOrWhiteSpace(item.OpeningDebtId)))
            .OrderBy(item => item.OccurredAtUtc, StringComparer.Ordinal)
            .ThenBy(item => item.Sequence)
            .ThenBy(item => item.SaleId ?? item.OpeningDebtId, StringComparer.Ordinal)
            .ToList();
        var outstanding = ordered.Sum(item => item.RemainingMinor);
        if (outstanding <= 0)
            throw new InvalidOperationException("لا يوجد دين مستحق على هذا العميل.");
        if (amountMinor > outstanding)
            throw new ArgumentException("مبلغ الدفعة أكبر من الدين المستحق.");

        var left = amountMinor;
        var allocations = new List<CustomerPaymentAllocationRequest>();
        foreach (var item in ordered)
        {
            if (left <= 0)
                break;
            var take = Math.Min(left, item.RemainingMinor);
            allocations.Add(new CustomerPaymentAllocationRequest
            {
                SaleId = string.IsNullOrWhiteSpace(item.OpeningDebtId) ? item.SaleId ?? "" : "",
                OpeningDebtId = string.IsNullOrWhiteSpace(item.OpeningDebtId) ? null : item.OpeningDebtId,
                AmountMinor = take
            });
            left -= take;
        }

        if (left != 0 || allocations.Sum(item => item.AmountMinor) != amountMinor)
            throw new InvalidOperationException("تعذر تخصيص الدفعة على الدين المستحق.");
        return allocations;
    }

    public static string StatusFromAmounts(long netTotalMinor, long paidMinor)
    {
        var remaining = Math.Max(0, netTotalMinor - paidMinor);
        if (remaining <= 0) return SalePaymentStatuses.Paid;
        if (paidMinor <= 0) return SalePaymentStatuses.Unpaid;
        return SalePaymentStatuses.Partial;
    }

    /// <summary>
    /// Status after payments and debt deductions: nothing left to collect is «مدفوعة بالكامل»,
    /// otherwise partial when any money was collected.
    /// </summary>
    public static string StatusFromSettlement(long netTotalMinor, long paidMinor, long debtCancelledMinor)
    {
        if (netTotalMinor - paidMinor - debtCancelledMinor <= 0) return SalePaymentStatuses.Paid;
        if (paidMinor <= 0) return SalePaymentStatuses.Unpaid;
        return SalePaymentStatuses.Partial;
    }

    public static string DescribePaymentStatus(string status) => status switch
    {
        SalePaymentStatuses.Paid => "مدفوعة بالكامل",
        SalePaymentStatuses.Partial => "مدفوعة جزئياً",
        SalePaymentStatuses.Unpaid => "غير مدفوعة",
        _ => status
    };

    public static string DescribePaymentMethod(string method) => method switch
    {
        "Cash" => "نقدي",
        "Card" => "بطاقة",
        "BankTransfer" => "تحويل بنكي",
        "Other" => "أخرى",
        PaymentMethods.SupplierCredit => "رصيدي عند المورد",
        _ => method
    };
}
