using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Sales;

public enum SaleActionRoute
{
    ViewOnly,
    Void,
    QuickReturn,
    InvoiceReturn,
    AdminRequired
}

public readonly record struct SaleActionAdvice(SaleActionRoute Route, string Text);

/// <summary>
/// The one correct after-sale path for an invoice, given its state and whether the user is an admin.
/// Mirrors the posting rules: void only when nothing was collected and nothing was returned,
/// quick return for fully paid invoices, and invoice return for partially paid ones.
/// </summary>
public static class SaleActionGuide
{
    public const string QuickReturnTitle = "مرتجع سريع";

    public static SaleActionAdvice Advise(string? status, long netTotalMinor, long paidAmountMinor, bool hasPostedReturn, bool isAdmin)
    {
        if (status == SaleStatuses.Voided)
            return new(SaleActionRoute.ViewOnly, "فاتورة ملغاة: متاح عرض التفاصيل وإعادة الطباعة فقط، ولا يمكن إرجاعها أو إلغاؤها مجدداً.");
        if (status != SaleStatuses.Completed)
            return new(SaleActionRoute.ViewOnly, "متاح عرض التفاصيل وإعادة الطباعة فقط.");

        if (!isAdmin)
            return new(SaleActionRoute.AdminRequired, "متاح لك عرض التفاصيل وإعادة الطباعة. المرتجع والإلغاء من صلاحيات المدير.");

        if (SaleVoidRules.IsEligible(status, paidAmountMinor))
        {
            return hasPostedReturn
                ? new(SaleActionRoute.ViewOnly, "لا يمكن إلغاء هذه الفاتورة لأن عليها مرتجعاً أو خصماً مسجلاً. راجع التفاصيل.")
                : new(SaleActionRoute.Void, $"المسار الصحيح: إلغاء الفاتورة (غير مدفوعة) من شاشة «{QuickReturnTitle}» بعد تحميلها برقمها.");
        }

        if (SaleReturnRoutes.UsesInvoiceReturn(status, netTotalMinor, paidAmountMinor))
        {
            return new(SaleActionRoute.InvoiceReturn,
                $"المسار الصحيح: «تفاصيل» ثم «{SaleReturnRoutes.InvoiceReturnTitle}» (مدفوعة جزئياً). يُخصم المرتجع من الدين أولاً، ولا يمكن إلغاؤها.");
        }

        return new(SaleActionRoute.QuickReturn,
            $"المسار الصحيح: «{QuickReturnTitle}» بتحميل الفاتورة برقمها لإرجاع أصنافها (مدفوعة بالكامل). الإلغاء غير متاح.");
    }
}
