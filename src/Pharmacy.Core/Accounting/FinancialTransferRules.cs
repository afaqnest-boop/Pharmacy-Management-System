using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Accounting;

/// <summary>Validation and wording for transfers between financial accounts.</summary>
public static class FinancialTransferRules
{
    public const int MaxReferenceLength = 100;
    public const int MaxNotesLength = 500;
    public const int MaxReasonLength = 300;

    public const string SameAccountMessage = "اختر حسابين مختلفين للتحويل.";
    public const string AmountRequiredMessage = "مبلغ التحويل يجب أن يكون أكبر من صفر.";
    public const string ReceivedRequiredMessage = "أدخل المبلغ المستلم بعملة حساب الوجهة.";
    public const string SameCurrencyAmountMessage = "الحسابان بعملة واحدة، فالمبلغ المستلم يساوي المبلغ المحوّل.";
    public const string AccountRequiredMessage = "اختر حساب المصدر وحساب الوجهة.";
    public const string RequestIdRequiredMessage = "معرف طلب التحويل مفقود.";
    public const string FutureDateMessage = "لا يمكن تسجيل تحويل بتاريخ مستقبلي.";
    public const string ClosedDateMessage = "تاريخ التحويل يقع في فترة مغلقة. اختر تاريخاً بعد آخر يوم مقفل.";
    public const string BeforeCutoverMessage = "تاريخ التحويل يسبق بداية الدفتر المحاسبي.";
    public const string AccountingDisabledMessage = "المحاسبة غير مفعّلة، لا يمكن ترحيل التحويل.";
    public const string CashboxNotOpenedMessage = "لا يمكن التحويل من الصندوق الرئيسي أو إليه قبل اعتماد افتتاح الصندوق.";
    public const string ReasonRequiredMessage = "أدخل سبب عكس التحويل.";
    public const string NotFoundMessage = "التحويل غير موجود.";
    public const string AlreadyReversedMessage = "تم عكس هذا التحويل مسبقاً.";
    public const string ReverseOfReverseMessage = "لا يمكن عكس قيد عكسي.";
    public const string InactiveAccountForReversalMessage = "لا يمكن عكس تحويل يخص حساباً موقوفاً.";

    public static void Validate(FinancialTransferRequest request, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.FromFinancialAccountId) || string.IsNullOrWhiteSpace(request.ToFinancialAccountId))
            throw new ArgumentException(AccountRequiredMessage);
        if (string.Equals(request.FromFinancialAccountId.Trim(), request.ToFinancialAccountId.Trim(), StringComparison.Ordinal))
            throw new ArgumentException(SameAccountMessage);
        if (request.AmountMinor <= 0 || request.ReceivedMinor <= 0)
            throw new ArgumentException(AmountRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(RequestIdRequiredMessage);
        if (request.TransferDate is { } date && date.Date > today.Date)
            throw new ArgumentException(FutureDateMessage);

        request.FromFinancialAccountId = request.FromFinancialAccountId.Trim();
        request.ToFinancialAccountId = request.ToFinancialAccountId.Trim();
        request.ClientRequestId = request.ClientRequestId.Trim();
        request.Reference = Optional(request.Reference, MaxReferenceLength, "المرجع");
        request.Notes = Optional(request.Notes, MaxNotesLength, "الملاحظات");
    }

    public static void Validate(FinancialTransferReverseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.TransferId))
            throw new ArgumentException(NotFoundMessage);
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
            throw new ArgumentException(ReasonRequiredMessage);
        if (reason.Length > MaxReasonLength)
            throw new ArgumentException($"سبب العكس أطول من {MaxReasonLength} حرفاً.");
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(RequestIdRequiredMessage);
        request.Reason = reason;
        request.ClientRequestId = request.ClientRequestId.Trim();
    }

    /// <summary>Returns the Arabic reason when the business date is not allowed, otherwise null.</summary>
    public static string? DateError(DateTime localDate, DateTime today, string? closedThroughBusinessDate, string? cutoverBusinessDate)
    {
        var day = localDate.Date.ToString("yyyy-MM-dd");
        if (localDate.Date > today.Date)
            return FutureDateMessage;
        if (!string.IsNullOrWhiteSpace(closedThroughBusinessDate) && string.CompareOrdinal(day, closedThroughBusinessDate) <= 0)
            return ClosedDateMessage;
        if (!string.IsNullOrWhiteSpace(cutoverBusinessDate) && string.CompareOrdinal(day, cutoverBusinessDate) < 0)
            return BeforeCutoverMessage;
        return null;
    }

    public static bool SameCurrency(FinancialAccount a, FinancialAccount b) =>
        a.CurrencyCode is null ? b.CurrencyCode is null : CurrencyCatalog.Same(a.CurrencyCode, b.CurrencyCode ?? "");

    /// <summary>Amount entering the destination in its own currency, checked against the two currencies.</summary>
    public static long ReceivedAmount(FinancialAccount source, FinancialAccount destination, long amountMinor, long? receivedMinor)
    {
        if (!SameCurrency(source, destination))
            return receivedMinor is > 0 ? receivedMinor.Value : throw new ArgumentException(ReceivedRequiredMessage);
        return receivedMinor is null || receivedMinor == amountMinor
            ? amountMinor
            : throw new ArgumentException(SameCurrencyAmountMessage);
    }

    /// <summary>Base units for one foreign unit, when exactly one side is in the base currency.</summary>
    public static decimal? ImpliedRate(FinancialAccount source, FinancialAccount destination, long amountMinor, long receivedMinor)
    {
        if (source.IsForeign == destination.IsForeign)
            return null;
        var (baseMinor, foreignMinor) = source.IsForeign ? (receivedMinor, amountMinor) : (amountMinor, receivedMinor);
        return ExchangeRules.ValidateRate((decimal)baseMinor / foreignMinor);
    }

    /// <summary>Today keeps the real time; an earlier day is stamped at local noon so its business date matches.</summary>
    public static string EntryDateUtc(DateTime localDate, DateTime nowLocal)
    {
        if (localDate.Date >= nowLocal.Date)
            return UtcClock.ToIso(nowLocal.ToUniversalTime());
        var noon = DateTime.SpecifyKind(localDate.Date.AddHours(12), DateTimeKind.Local);
        return UtcClock.ToIso(noon.ToUniversalTime());
    }

    /// <summary>Payment method stamped on the journal line so cash statements keep their method column.</summary>
    public static string MethodForKind(string kind) => kind switch
    {
        FinancialAccountKinds.Cash => PaymentMethods.Cash,
        FinancialAccountKinds.Bank or FinancialAccountKinds.Wallet => PaymentMethods.BankTransfer,
        FinancialAccountKinds.Card => PaymentMethods.Card,
        _ => PaymentMethods.Other
    };

    /// <summary>Null when the source may send <paramref name="amountMinor"/>, otherwise the Arabic reason.</summary>
    public static string? NegativeBalanceError(FinancialAccount source, long amountMinor, string? currencySymbol = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.AllowNegativeBalance || source.NativeBalanceMinor - amountMinor >= 0)
            return null;
        currencySymbol = source.CurrencyCode ?? currencySymbol;
        return $"الرصيد المتاح في «{source.NameAr}» {Money.Format(Math.Max(0, source.NativeBalanceMinor), currencySymbol)} "
            + $"والمبلغ {Money.Format(amountMinor, currencySymbol)}. هذا الحساب لا يسمح برصيد سالب.";
    }

    public static string? InactiveError(FinancialAccount account) =>
        account.IsActive ? null : $"الحساب «{account.NameAr}» موقوف ولا يشارك في التحويلات.";

    public static string DescribeEntry(string fromName, string toName, long amountMinor, string? currencySymbol = null)
    {
        var amount = Money.Format(amountMinor, currencySymbol);
        return $"مدين: {toName} {amount}\nدائن: {fromName} {amount}";
    }

    private static string? Optional(string? value, int max, string caption)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > max)
            throw new ArgumentException($"{caption} أطول من {max} حرفاً.");
        return trimmed;
    }
}
