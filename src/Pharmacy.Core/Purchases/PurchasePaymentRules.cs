namespace Pharmacy.Core.Purchases;

/// <summary>
/// Subsequent supplier-payment and allocation rules reusable by desktop and future Web API.
/// Receive-time totals remain in <see cref="PurchaseReceivingRules"/>.
/// </summary>
public static class PurchasePaymentRules
{
    public const string HistoricalUnknownMethod = "Other";

    public const string OneCurrencyMessage = "الدفعة الواحدة تسدد ديوناً بعملة واحدة. سجّل دفعة لكل عملة.";
    public const string PaidAmountRequiredMessage = "أدخل المبلغ المدفوع بعملة حساب الدفع.";
    public const string SameCurrencyAmountMessage = "حساب الدفع بعملة الدين نفسها، فالمبلغ المدفوع يساوي المبلغ المسدد.";

    public static string InitialPaymentClientRequestId(string purchaseId) =>
        $"purchase-init:{purchaseId}";

    public static void ValidateSubsequentPayment(long amountMinor, long remainingDueMinor)
    {
        if (amountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");
        if (remainingDueMinor <= 0)
            throw new ArgumentException("لا يوجد رصيد مستحق على هذه الفاتورة.");
        if (amountMinor > remainingDueMinor)
            throw new ArgumentException("مبلغ الدفعة أكبر من المتبقي على فاتورة المشتريات.");
    }

    public static void ValidateAllocations(long paymentAmountMinor, IReadOnlyList<(string PurchaseId, long AmountMinor)> allocations)
    {
        if (paymentAmountMinor <= 0)
            throw new ArgumentException("مبلغ الدفعة يجب أن يكون أكبر من صفر.");
        if (allocations.Count == 0)
            throw new ArgumentException("يجب تخصيص الدفعة لفاتورة واحدة على الأقل.");

        long sum = 0;
        foreach (var (purchaseId, amount) in allocations)
        {
            if (string.IsNullOrWhiteSpace(purchaseId))
                throw new ArgumentException("معرف فاتورة المشتريات مطلوب لكل تخصيص.");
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
        if (remaining <= 0) return PurchasePaymentStatuses.Paid;
        if (paidMinor <= 0) return PurchasePaymentStatuses.Unpaid;
        return PurchasePaymentStatuses.Partial;
    }

    public static string DescribePaymentMethod(string method) => method switch
    {
        "Cash" => "نقدي",
        "Card" => "بطاقة",
        "BankTransfer" => "تحويل بنكي",
        "Other" => "أخرى / غير محدد",
        "SupplierCredit" => "رصيدي عند المورد",
        _ => method
    };
}
