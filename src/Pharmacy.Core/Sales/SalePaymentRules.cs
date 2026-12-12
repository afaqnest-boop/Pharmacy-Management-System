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
    /// Walk-in underpayment is rejected (RequiresCustomer=true with Remaining&gt;0 when CustomerId missing).
    /// Over-tender on a fully paid sale produces change (existing POS behaviour).
    /// </summary>
    public static SalePaymentTotals ComputeCheckoutPayment(long netTotalMinor, long paidOrTenderedMinor, bool hasCustomer)
    {
        if (netTotalMinor < 0)
            throw new ArgumentException("صافي الفاتورة غير صالح.");
        if (paidOrTenderedMinor < 0)
            throw new ArgumentException("المبلغ المدفوع يجب ألا يكون سالباً.");

        // Walk-in / no amount entered → treat as full cash settlement (legacy POS behaviour).
        var tendered = !hasCustomer && paidOrTenderedMinor <= 0
            ? netTotalMinor
            : paidOrTenderedMinor;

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

    public static void ValidateAllocations(long paymentAmountMinor, IReadOnlyList<(string SaleId, long AmountMinor)> allocations)
    {
        if (paymentAmountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");
        if (allocations.Count == 0)
            throw new ArgumentException("يجب تخصيص الدفعة لفاتورة واحدة على الأقل.");

        long sum = 0;
        foreach (var (saleId, amount) in allocations)
        {
            if (string.IsNullOrWhiteSpace(saleId))
                throw new ArgumentException("معرف الفاتورة مطلوب لكل تخصيص.");
            if (amount <= 0)
                throw new ArgumentException("مبلغ التخصيص يجب أن يكون أكبر من صفر.");
            sum += amount;
        }

        if (sum != paymentAmountMinor)
            throw new ArgumentException("مجموع التخصيصات يجب أن يساوي مبلغ الدفعة بالكامل.");
    }

    public static string StatusFromAmounts(long netTotalMinor, long paidMinor)
    {
        var remaining = Math.Max(0, netTotalMinor - paidMinor);
        if (remaining <= 0) return SalePaymentStatuses.Paid;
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
        _ => method
    };
}
