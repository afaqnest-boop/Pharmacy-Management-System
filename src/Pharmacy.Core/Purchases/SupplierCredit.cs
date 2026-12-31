using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Purchases;

public static class SupplierCreditKinds
{
    /// <summary>The supplier kept the value of returned goods instead of handing the money back.</summary>
    public const string Return = "Return";
    /// <summary>Part of the credit paid an invoice or an opening balance.</summary>
    public const string Payment = "Payment";
    /// <summary>The supplier handed part of the credit over.</summary>
    public const string Receipt = "Receipt";
}

/// <summary>One change of what a supplier holds for the pharmacy. Amounts are signed: a use of the credit is negative.</summary>
public sealed class SupplierCreditMovement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string SupplierId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    /// <summary>Purchase return or purchase payment behind the movement; null for a receipt.</summary>
    public string? ReferenceId { get; set; }
    public string? ReceiptNumber { get; set; }
    /// <summary>Currency of the credit, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
    /// <summary>Book value in the base currency.</summary>
    public long AmountMinor { get; set; }
    public long? ForeignMinor { get; set; }
    public string? PaymentMethod { get; set; }
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    /// <summary>What entered the account in its own currency, for a receipt.</summary>
    public string? ReceivedCurrencyCode { get; set; }
    public long? ReceivedMinor { get; set; }
    public string? Notes { get; set; }
    public string? ClientRequestId { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string OccurredAtUtc { get; set; } = string.Empty;

    public long NativeMinor => ForeignMinor ?? AmountMinor;
}

/// <summary>Credit held by a supplier in one currency; a null currency is the base one.</summary>
public sealed record SupplierCreditBalance(string? CurrencyCode, long AmountMinor, long? ForeignMinor)
{
    public long NativeMinor => ForeignMinor ?? AmountMinor;
}

/// <summary>Money a supplier hands over from the credit.</summary>
public sealed class SupplierCreditReceiptRequest
{
    public string SupplierId { get; set; } = string.Empty;
    /// <summary>Currency of the credit, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
    /// <summary>Taken from the credit, in its currency.</summary>
    public long AmountMinor { get; set; }
    /// <summary>What enters the account in its own currency; needed only when that differs from the credit currency.</summary>
    public long? ReceivedMinor { get; set; }
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    public string? FinancialAccountId { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? ClientRequestId { get; set; }
}

/// <summary>What cancelling an invoice would do to the money.</summary>
/// <param name="AccountName">Account the paid part would go back to.</param>
/// <param name="AccountProblem">Why it cannot go back to an account; it can still stay as credit.</param>
public sealed record PurchaseCancellationPreview(
    PurchaseReturnCalculation Calculation, long NativeRefundMinor, long NativeCreditMinor, string? AccountName, string? AccountProblem);

/// <summary>Rules for what a supplier owes the pharmacy after goods already paid for were returned.</summary>
public static class SupplierCreditRules
{
    /// <summary>Shown where a money account would be.</summary>
    public const string AccountLabel = "رصيدي عند المورد";
    public const string AmountRequiredMessage = "المبلغ يجب أن يكون أكبر من صفر.";
    public const string NoCreditMessage = "لا يوجد لك رصيد عند هذا المورد بهذه العملة.";
    public const string SupplierRequiredMessage = "اختر المورد أولاً لاستخدام رصيدك عنده.";
    public const string ExceedsInvoiceMessage = "المبلغ المخصوم من رصيدك أكبر من صافي الفاتورة.";
    public const string PaidPlusCreditMessage = "المدفوع مع المخصوم من رصيدك أكبر من صافي الفاتورة.";
    public const string ReceivedAmountMessage = "أدخل المبلغ المستلم بعملة الحساب المختار.";
    public const string DeleteBlockedMessage = "لا يمكن حذف مورد لك عنده رصيد. استلم الرصيد أو استخدمه أولاً.";

    public static string PaymentRequestId(string purchaseId) => "purchase-credit:" + purchaseId;

    public static string ReceiptRequestId(string returnRequestId) => returnRequestId + ":received";

    /// <summary>Base value that leaves with <paramref name="partMinor"/> (in the credit currency), after checking it is available.</summary>
    public static long Release(SupplierCreditBalance? balance, long partMinor, string baseSymbol)
    {
        if (partMinor <= 0)
            throw new ArgumentException(AmountRequiredMessage);
        if (balance is null || balance.NativeMinor <= 0)
            throw new ArgumentException(NoCreditMessage);
        if (partMinor > balance.NativeMinor)
            throw new ArgumentException(
                $"المبلغ أكبر من رصيدك عند المورد. المتاح: {Money.FormatPlain(balance.NativeMinor, balance.CurrencyCode ?? baseSymbol)}.");
        return balance.ForeignMinor is { } foreign
            ? ExchangeRules.CarryingValue(balance.AmountMinor, foreign, partMinor)
            : partMinor;
    }

    /// <summary>Cash part of a new invoice when some of it is paid from the credit. Amounts are in the invoice currency.</summary>
    public static long CashPart(PurchasePaymentMode mode, long netMinor, long manualPaidMinor, long creditMinor)
    {
        if (creditMinor < 0)
            throw new ArgumentException(AmountRequiredMessage);
        if (creditMinor > netMinor)
            throw new ArgumentException(ExceedsInvoiceMessage);
        var cash = mode switch
        {
            PurchasePaymentMode.PayFullAmount => netMinor - creditMinor,
            PurchasePaymentMode.SupplierDebt => 0,
            _ => manualPaidMinor
        };
        if (creditMinor > 0 && cash > netMinor - creditMinor)
            throw new ArgumentException(PaidPlusCreditMessage);
        return cash;
    }

    /// <summary>
    /// Day the oldest credit still held dates from; uses consume the oldest credit first. Null when nothing is left.
    /// Movements are of one supplier and one currency, oldest first.
    /// </summary>
    public static string? OpenSince(IEnumerable<SupplierCreditMovement> movements)
    {
        var added = new List<(string At, long Amount)>();
        long used = 0;
        foreach (var movement in movements)
        {
            if (movement.NativeMinor > 0)
                added.Add((movement.OccurredAtUtc, movement.NativeMinor));
            else
                used -= movement.NativeMinor;
        }
        foreach (var (at, amount) in added)
        {
            if (used < amount)
                return at;
            used -= amount;
        }
        return null;
    }

    public static string Describe(IEnumerable<SupplierCreditBalance> balances, string baseSymbol) =>
        string.Join(" + ", balances.Where(b => b.NativeMinor > 0).Select(b => Money.Format(b.NativeMinor, b.CurrencyCode ?? baseSymbol)));
}
