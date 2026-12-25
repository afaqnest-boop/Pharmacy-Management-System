using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Security;

public enum PharmacyOperation
{
    SaleCheckout,
    SaleVoid,
    SaleReturn,
    QuickSaleReturn,
    CustomerWrite,
    CustomerDebtCollect,
    InventoryWrite,
    InventoryCountDraft,
    InventoryCountManage,
    PurchaseReceive,
    PurchaseReturn,
    SupplierWrite,
    UserAdmin,
    SettingsWrite,
    PackagingBase,
    CashboxView,
    CashReceiptWrite,
    CashPaymentWrite,
    CashVoucherReverse,
    CashCountWrite,
    CashReconciliationApprove,
    CashboxOpen,
    AccountingReports,
    FinancialAccountsView,
    FinancialAccountsManage,
    FinancialAccountsTransfer,
    FinancialAccountsSelect
}

/// <summary>
/// Tab and role checks shared by desktop and a future API. Call inside the business transaction.
/// </summary>
public static class OperationAuthorization
{
    public static void Require(User user, PharmacyOperation operation)
    {
        if (!IsAllowed(user, operation))
        {
            if (!user.IsActive || user.DeletedAtUtc is not null)
                throw new InvalidOperationException("المستخدم غير نشط.");
            throw new InvalidOperationException("ليست لديك صلاحية لهذه العملية.");
        }
    }

    private static bool IsAllowed(User user, PharmacyOperation operation)
    {
        if (!user.IsActive || user.DeletedAtUtc is not null)
            return false;

        var tabs = AppNavKeys.ResolveFor(user);
        var admin = AccessPolicy.IsAdmin(user);
        return operation switch
        {
            PharmacyOperation.SaleCheckout => tabs.Contains(AppNavKeys.Pos),
            PharmacyOperation.SaleVoid => admin,
            PharmacyOperation.SaleReturn => admin,
            PharmacyOperation.QuickSaleReturn => admin,
            PharmacyOperation.CustomerWrite => tabs.Contains(AppNavKeys.Customers),
            PharmacyOperation.CustomerDebtCollect =>
                tabs.Contains(AppNavKeys.DebtCollection) || tabs.Contains(AppNavKeys.Customers),
            PharmacyOperation.InventoryWrite => admin && tabs.Contains(AppNavKeys.Inventory),
            PharmacyOperation.InventoryCountDraft => tabs.Contains(AppNavKeys.InventoryCount),
            PharmacyOperation.InventoryCountManage => admin && tabs.Contains(AppNavKeys.InventoryCount),
            PharmacyOperation.PurchaseReceive => tabs.Contains(AppNavKeys.Purchases),
            PharmacyOperation.PurchaseReturn => admin,
            PharmacyOperation.SupplierWrite => tabs.Contains(AppNavKeys.Suppliers),
            PharmacyOperation.UserAdmin => AccessPolicy.CanOpen(user, AppNavKeys.Users),
            PharmacyOperation.SettingsWrite => AccessPolicy.CanOpen(user, AppNavKeys.Settings),
            PharmacyOperation.PackagingBase => tabs.Contains(AppNavKeys.Pos)
                || tabs.Contains(AppNavKeys.Purchases)
                || tabs.Contains(AppNavKeys.Inventory),
            PharmacyOperation.CashboxView => tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashReceiptWrite => tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashPaymentWrite => admin && tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashVoucherReverse => admin && tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashCountWrite => tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashReconciliationApprove => admin && tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashboxOpen => admin,
            PharmacyOperation.AccountingReports => admin && tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsView => admin && tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsManage => admin && tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsTransfer => admin && tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsSelect =>
                IsAllowed(user, PharmacyOperation.SaleCheckout)
                || IsAllowed(user, PharmacyOperation.CustomerWrite)
                || IsAllowed(user, PharmacyOperation.CustomerDebtCollect)
                || IsAllowed(user, PharmacyOperation.CashReceiptWrite)
                || IsAllowed(user, PharmacyOperation.PurchaseReceive)
                || IsAllowed(user, PharmacyOperation.SupplierWrite)
                || IsAllowed(user, PharmacyOperation.SaleReturn)
                || IsAllowed(user, PharmacyOperation.QuickSaleReturn)
                || IsAllowed(user, PharmacyOperation.PurchaseReturn)
                || IsAllowed(user, PharmacyOperation.CashPaymentWrite),
            _ => false
        };
    }
}
