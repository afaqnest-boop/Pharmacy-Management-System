using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Accounting;

/// <summary>
/// Compatibility and balance rules for posting an operational payment or refund
/// against a specific financial account. Does not choose the account; callers resolve first.
/// </summary>
public static class FinancialAccountPaymentRules
{
    public const string SharedCashboxAccountId = "fin-1110";

    public const string InactiveMessage = "الحساب المالي موقوف ولا يمكن استخدامه في عملية جديدة.";
    public const string KindMismatchMessage = "نوع الحساب المالي لا يطابق طريقة الدفع.";
    public const string CashboxOnlyMessage = "الدفع النقدي يتم عبر الصندوق المشترك فقط.";
    public const string LedgerInvalidMessage = "حساب دفتر اليومية المرتبط غير صالح للترحيل.";
    public const string DefaultMissingMessage = "لا يوجد حساب مالي افتراضي نشط لطريقة الدفع.";
    public const string NoEligibleAccountMessage = "لا يوجد حساب مالي نشط لطريقة الدفع";
    public const string ForeignNotSupportedMessage = "هذه العملية تُسجَّل بالعملة الأساسية فقط. اختر حساباً بالعملة الأساسية.";
    public const string NotFoundMessage = FinancialAccountRules.NotFoundMessage;

    /// <summary>Same mapping used by financial transfers, so reports keep their method column.</summary>
    public static string MethodForKind(string kind) => FinancialTransferRules.MethodForKind(kind);

    public static bool IsCompatible(string kind, string paymentMethod) =>
        string.Equals(MethodForKind(kind), paymentMethod, StringComparison.Ordinal);

    /// <summary>Active accounts a payment screen may offer for <paramref name="paymentMethod"/>.</summary>
    /// <param name="allowForeign">True only for operations that record a rate and a foreign amount.</param>
    public static bool EligibleForMethod(FinancialAccount account, string paymentMethod, bool allowForeign = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.IsForeign)
            return allowForeign && account.IsActive && IsCompatible(account.Kind, paymentMethod);
        if (!account.IsActive || !IsCompatible(account.Kind, paymentMethod))
            return false;
        if (string.Equals(paymentMethod, PaymentMethods.Cash, StringComparison.Ordinal) && !IsSharedCashbox(account))
            return false;
        if (string.Equals(account.Kind, FinancialAccountKinds.Cash, StringComparison.Ordinal) && !IsSharedCashbox(account))
            return false;
        return true;
    }

    /// <summary>Default account, or the only eligible account. Otherwise the cashier must choose.</summary>
    public static int PreferredIndex(IReadOnlyList<PaymentAccountOption> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        for (var i = 0; i < accounts.Count; i++)
        {
            if (accounts[i].IsDefault)
                return i;
        }

        return accounts.Count == 1 ? 0 : -1;
    }

    public static bool IsSharedCashbox(FinancialAccount account) =>
        account.IsLinkedToCashbox
        || string.Equals(account.Id, SharedCashboxAccountId, StringComparison.Ordinal)
        || string.Equals(account.AccountCode, AccountCodes.Cash, StringComparison.Ordinal);

    public static void Validate(
        FinancialAccount account,
        bool ledgerIsActive,
        bool ledgerIsPostable,
        string ledgerType,
        string paymentMethod,
        long amountMinor,
        bool outgoing,
        string? currencySymbol = null,
        bool allowForeign = false,
        bool cashierBox = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!account.IsActive)
            throw new InvalidOperationException(InactiveMessage);
        if (!ledgerIsActive || !ledgerIsPostable || !string.Equals(ledgerType, AccountTypes.Asset, StringComparison.Ordinal))
            throw new InvalidOperationException(LedgerInvalidMessage);
        if (!IsCompatible(account.Kind, paymentMethod))
            throw new InvalidOperationException(KindMismatchMessage);
        if (account.IsForeign)
        {
            // Its balance is checked in its own currency when the entry is posted.
            if (!allowForeign)
                throw new InvalidOperationException(ForeignNotSupportedMessage);
            return;
        }
        if (string.Equals(paymentMethod, PaymentMethods.Cash, StringComparison.Ordinal) && !cashierBox && !IsSharedCashbox(account))
            throw new InvalidOperationException(CashboxOnlyMessage);
        if (string.Equals(account.Kind, FinancialAccountKinds.Cash, StringComparison.Ordinal) && !cashierBox && !IsSharedCashbox(account))
            throw new InvalidOperationException(CashboxOnlyMessage);

        if (!outgoing || amountMinor <= 0)
            return;

        // The shared cashbox keeps LedgerWriter.AssertCashNonNegative, which applies only after opening.
        if (IsSharedCashbox(account))
            return;

        var negative = NegativeBalanceError(account, amountMinor, currencySymbol);
        if (negative is not null)
            throw new InvalidOperationException(negative);
    }

    public static string? NegativeBalanceError(FinancialAccount account, long amountMinor, string? currencySymbol = null) =>
        FinancialTransferRules.NegativeBalanceError(account, amountMinor, currencySymbol);
}
