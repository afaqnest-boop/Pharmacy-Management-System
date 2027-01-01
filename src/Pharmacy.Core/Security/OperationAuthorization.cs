using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Security;

public enum PharmacyOperation
{
    SaleCheckout,
    /// <summary>Give, or approve for a cashier, a discount above the limit in the settings.</summary>
    SaleDiscountApprove,
    SaleVoid,
    SaleReturn,
    QuickSaleReturn,
    CustomerWrite,
    CustomerDebtCollect,
    /// <summary>Medicine data, prices, units and deletion.</summary>
    InventoryWrite,
    /// <summary>Quantities and batches only.</summary>
    StockAdjust,
    InventoryCountDraft,
    InventoryCountManage,
    SaleShortageSettle,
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
    FinancialAccountsSelect,
    /// <summary>Open, close and submit one's own shift.</summary>
    CashierShiftUse,
    /// <summary>Boxes, assignments, activation, floats and every shift of every cashier.</summary>
    CashierBoxesManage,
    ShiftHandoverApprove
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

    /// <summary>For enabling a button. The operation itself checks the stored user again.</summary>
    public static bool IsAllowed(User? user, PharmacyOperation operation)
    {
        if (user is null || !user.IsActive || user.DeletedAtUtc is not null)
            return false;

        var tabs = AppNavKeys.ResolveFor(user);
        var admin = AccessPolicy.IsAdmin(user);
        var manager = AccessPolicy.IsManager(user);
        var warehouse = AccessPolicy.HasRole(user, UserRoles.Warehouse);
        var purchasing = AccessPolicy.HasRole(user, UserRoles.Purchasing);
        var accountant = AccessPolicy.HasRole(user, UserRoles.Accountant);
        return operation switch
        {
            PharmacyOperation.SaleCheckout => tabs.Contains(AppNavKeys.Pos),
            PharmacyOperation.SaleDiscountApprove => manager,
            PharmacyOperation.SaleVoid => manager,
            PharmacyOperation.SaleReturn => manager,
            PharmacyOperation.QuickSaleReturn => manager,
            PharmacyOperation.CustomerWrite => tabs.Contains(AppNavKeys.Customers),
            PharmacyOperation.CustomerDebtCollect =>
                tabs.Contains(AppNavKeys.DebtCollection) || tabs.Contains(AppNavKeys.Customers),
            PharmacyOperation.InventoryWrite => manager && tabs.Contains(AppNavKeys.Inventory),
            PharmacyOperation.StockAdjust => (manager || warehouse) && tabs.Contains(AppNavKeys.Inventory),
            PharmacyOperation.InventoryCountDraft => tabs.Contains(AppNavKeys.InventoryCount),
            PharmacyOperation.InventoryCountManage => (manager || warehouse) && tabs.Contains(AppNavKeys.InventoryCount),
            PharmacyOperation.SaleShortageSettle => tabs.Contains(AppNavKeys.SaleShortages),
            PharmacyOperation.PurchaseReceive => tabs.Contains(AppNavKeys.Purchases),
            PharmacyOperation.PurchaseReturn => manager || (purchasing && AccessPolicy.CanOpen(user, AppNavKeys.PurchaseReturn)),
            PharmacyOperation.SupplierWrite => tabs.Contains(AppNavKeys.Suppliers),
            PharmacyOperation.UserAdmin => AccessPolicy.CanOpen(user, AppNavKeys.Users),
            PharmacyOperation.SettingsWrite => AccessPolicy.CanOpen(user, AppNavKeys.Settings),
            PharmacyOperation.PackagingBase => tabs.Contains(AppNavKeys.Pos)
                || tabs.Contains(AppNavKeys.Purchases)
                || tabs.Contains(AppNavKeys.Inventory),
            PharmacyOperation.CashboxView => tabs.Contains(AppNavKeys.Cashbox) && !user.UsesCashierBoxes,
            PharmacyOperation.CashReceiptWrite => tabs.Contains(AppNavKeys.Cashbox) && !user.UsesCashierBoxes,
            PharmacyOperation.CashPaymentWrite => (manager || accountant) && tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashVoucherReverse => manager && tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashCountWrite => tabs.Contains(AppNavKeys.Cashbox) && !user.UsesCashierBoxes,
            PharmacyOperation.CashReconciliationApprove => manager && tabs.Contains(AppNavKeys.Cashbox),
            PharmacyOperation.CashboxOpen => admin,
            PharmacyOperation.AccountingReports => tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsView => tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsManage => tabs.Contains(AppNavKeys.Accounting),
            PharmacyOperation.FinancialAccountsTransfer => tabs.Contains(AppNavKeys.Accounting),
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
            PharmacyOperation.CashierShiftUse => user.UsesCashierBoxes,
            PharmacyOperation.CashierBoxesManage => tabs.Contains(AppNavKeys.CashierBoxes),
            PharmacyOperation.ShiftHandoverApprove => tabs.Contains(AppNavKeys.CashierBoxes),
            _ => false
        };
    }
}
