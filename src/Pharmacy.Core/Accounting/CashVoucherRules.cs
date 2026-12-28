using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Accounting;

public static class CashVoucherRules
{
    public const string AmountRequiredMessage = "مبلغ السند يجب أن يكون أكبر من صفر.";
    public const string DescriptionRequiredMessage = "أدخل بيان السند.";
    public const string CategoryRequiredMessage = "اختر تصنيف السند أو اكتبه.";
    public const string ClientRequestRequiredMessage = "أدخل معرف طلب السند.";
    public const string ReasonRequiredMessage = "أدخل سبب عكس السند.";
    public const string MethodRequiredMessage = "اختر طريقة الدفع.";

    public const string ForeignAmountRequiredMessage = "أدخل مبلغ السند بعملة الحساب المختار.";
    public const string ForeignAmountNotAllowedMessage = "حساب السند بالعملة الأساسية، ولا يحتاج مبلغاً أجنبياً.";

    public const int MaxCategoryLength = 60;
    public static readonly string CategoryTooLongMessage = $"اسم التصنيف أطول من {MaxCategoryLength} حرفاً.";

    /// <summary>Typed category name with single spaces and no direction marks.</summary>
    public static string CleanCategoryName(string? name) => string.Join(' ',
        new string((name ?? "").Where(c => c is not ('\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E'))).ToArray())
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static void ValidateCreate(CashVoucherRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.ForeignMinor ?? request.AmountMinor) <= 0)
            throw new ArgumentException(AmountRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.Description))
            throw new ArgumentException(DescriptionRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(ClientRequestRequiredMessage);
        if (request.VoucherType is not (CashVoucherTypes.Receipt or CashVoucherTypes.Payment or CashVoucherTypes.Transfer))
            throw new ArgumentException("نوع السند غير معروف.");
        if (request.VoucherType != CashVoucherTypes.Transfer && string.IsNullOrWhiteSpace(request.CategoryId)
            && CleanCategoryName(request.CategoryName).Length == 0)
            throw new ArgumentException(CategoryRequiredMessage);
        if (!IsMethod(request.PaymentMethod) && request.VoucherType != CashVoucherTypes.Transfer)
            throw new ArgumentException(MethodRequiredMessage);
    }

    public static void ValidateReverse(CashVoucherReverseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.VoucherId))
            throw new ArgumentException("السند غير محدد.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException(ReasonRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(ClientRequestRequiredMessage);
    }

    public static bool IsMethod(string? method) =>
        method is PaymentMethods.Cash or PaymentMethods.Card or PaymentMethods.BankTransfer or PaymentMethods.Other;
}

public static class CashReconciliationRules
{
    public const string CountRequiredMessage = "أدخل المبلغ النقدي المعدود.";
    public const string ClientRequestRequiredMessage = "أدخل معرف طلب الجرد النقدي.";

    public static void ValidateCount(CashCountRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CountedMinor < 0)
            throw new ArgumentException(CountRequiredMessage);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException(ClientRequestRequiredMessage);
    }

    public static long Difference(long countedMinor, long expectedMinor) =>
        JournalValidator.Add(countedMinor, -expectedMinor);
}
