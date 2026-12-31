using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;

namespace Pharmacy.Core.Accounting;

/// <summary>
/// Display labels for the financial account used by a money document.
/// Historical rows with a null account id keep the payment-method fallback and never invent an account.
/// </summary>
public static class FinancialAccountDisplay
{
    public const string UnspecifiedAr = "حساب غير محدد";
    public const string InactiveSuffixAr = " (موقوف)";

    /// <summary>
    /// Arabic account name when a stored account is present; otherwise the existing payment method,
    /// or <see cref="UnspecifiedAr"/> when no method is available.
    /// </summary>
    public static string Describe(
        string? financialAccountId,
        string? nameAr,
        bool isActive,
        string? paymentMethod = null)
    {
        var stored = StoredName(financialAccountId, nameAr, isActive);
        if (stored is not null)
            return stored;
        if (!string.IsNullOrWhiteSpace(paymentMethod))
            return SalePaymentRules.DescribePaymentMethod(paymentMethod);
        return UnspecifiedAr;
    }

    /// <summary>Dedicated account column: stored Arabic name, or <see cref="UnspecifiedAr"/> for historical null ids.</summary>
    public static string AccountColumn(string? financialAccountId, string? nameAr, bool isActive) =>
        StoredName(financialAccountId, nameAr, isActive) ?? UnspecifiedAr;

    /// <summary>Receipt line value. Null when no account was stored, so historical receipts stay method-only.</summary>
    public static string? ReceiptAccountName(string? financialAccountId, string? nameAr, bool isActive) =>
        StoredName(financialAccountId, nameAr, isActive);

    public static string PaymentDetailsLine(
        string? paymentMethod,
        string? financialAccountId,
        string? nameAr,
        bool isActive,
        long paidMinor)
    {
        if (paidMinor <= 0)
            return "";
        var method = string.IsNullOrWhiteSpace(paymentMethod)
            ? UnspecifiedAr
            : SalePaymentRules.DescribePaymentMethod(paymentMethod);
        if (nameAr == SupplierCreditRules.AccountLabel)
            return "طريقة الدفع: " + nameAr;
        return $"طريقة الدفع: {method} · الحساب المالي: {AccountColumn(financialAccountId, nameAr, isActive)}";
    }

    private static string? StoredName(string? financialAccountId, string? nameAr, bool isActive)
    {
        // Supplier credit has no money account and carries its own label.
        if (nameAr == SupplierCreditRules.AccountLabel)
            return nameAr;
        if (string.IsNullOrWhiteSpace(financialAccountId) || string.IsNullOrWhiteSpace(nameAr))
            return null;
        var name = nameAr.Trim();
        return isActive ? name : name + InactiveSuffixAr;
    }
}
