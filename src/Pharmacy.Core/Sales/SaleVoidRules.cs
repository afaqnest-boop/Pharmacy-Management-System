using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Sales;

/// <summary>
/// Phase 5 void gate. Refunds of collected money are intentionally out of scope.
/// </summary>
public static class SaleVoidRules
{
    public const int MaxHistoryResults = 200;

    public const string ReasonRequiredMessage = "أدخل سبب الإلغاء.";
    public const string NotFoundMessage = "الفاتورة غير موجودة.";
    public const string AlreadyVoidedMessage = "هذه الفاتورة ملغاة مسبقاً.";
    public const string CollectedMoneyMessage =
        "لا يمكن إلغاء هذه الفاتورة لأن عليها مبلغاً محصّلاً. الإلغاء متاح فقط للفاتورة التي لم يُدفع منها شيء؛ لإرجاع أصناف فاتورة مدفوعة بالكامل استخدم شاشة «مرتجع سريع».";
    public const string PartiallyPaidMessage =
        "لا يمكن إلغاء فاتورة مدفوعة جزئياً. لإرجاع أصنافها استخدم «مرتجع الفاتورة» من تفاصيل الفاتورة: يُخصم المرتجع أولاً من دينها المتبقي، ويُرد الفائض فقط بما لا يتجاوز المحصّل.";
    public const string NotVoidableMessage = "لا يمكن إلغاء هذه الفاتورة.";
    public const string HasReturnMessage = "لا يمكن إلغاء هذه الفاتورة لأن عليها مرتجعاً مسجلاً.";
    public const string HasDebtDeductionMessage =
        "لا يمكن إلغاء هذه الفاتورة لأنه خُصم جزء من دينها عبر «خصم من الدين» في مرتجع سريع. الإلغاء متاح فقط لفاتورة لم يُدفع منها شيء ولم يُخصم من دينها شيء.";
    public const string MissingBatchLinkMessage = "لا يمكن إلغاء الفاتورة لأن أحد بنودها غير مرتبط بتشغيلة.";
    public const string MissingBatchMessage = "تعذر إرجاع الكمية لأن التشغيلة لم تعد موجودة.";

    public static bool IsEligible(string? status, long paidAmountMinor) =>
        status == SaleStatuses.Completed && paidAmountMinor == 0;

    /// <summary>Why an invoice with collected money cannot be voided.</summary>
    public static string CollectedRejectionMessage(long netTotalMinor, long paidAmountMinor) =>
        paidAmountMinor > 0 && paidAmountMinor < netTotalMinor ? PartiallyPaidMessage : CollectedMoneyMessage;
}
