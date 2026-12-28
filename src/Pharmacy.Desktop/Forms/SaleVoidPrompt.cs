using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

internal static class SaleVoidPrompt
{
    public static bool TryVoid(IWin32Window owner, AppServices services, Sale sale)
    {
        if (!CanReverse(services))
        {
            AppTheme.ShowRtlMessage(owner, "ليست لديك صلاحية لهذه العملية.", "صلاحيات",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (sale.PaidAmountMinor > 0)
        {
            AppTheme.ShowRtlMessage(owner, SaleVoidRules.CollectedRejectionMessage(sale.NetTotalMinor, sale.PaidAmountMinor), "إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (!SaleVoidRules.IsEligible(sale.Status, sale.PaidAmountMinor))
        {
            var message = sale.Status == SaleStatuses.Voided
                ? SaleVoidRules.AlreadyVoidedMessage
                : SaleVoidRules.NotVoidableMessage;
            AppTheme.ShowRtlMessage(owner, message, "إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        using var reason = new SaleVoidReasonForm(sale.InvoiceNumber);
        AppTheme.PolishText(reason);
        if (reason.ShowDialog(owner) != DialogResult.OK)
            return false;

        var confirm = AppTheme.ShowRtlMessage(
            owner,
            $"إلغاء الفاتورة {sale.InvoiceNumber} وإرجاع الكميات إلى المخزون؟ لا يمكن التراجع عن الإلغاء.",
            "تأكيد الإلغاء",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes)
            return false;

        services.SalesCheckout.VoidSale(sale.Id, reason.Reason, services.RequireUserId());
        return true;
    }

    /// <summary>Voiding and returning a sale are allowed to the same people.</summary>
    public static bool CanReverse(AppServices services) =>
        OperationAuthorization.IsAllowed(services.CurrentUser, PharmacyOperation.SaleVoid);
}
