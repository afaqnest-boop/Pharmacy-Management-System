using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Search;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;

namespace Pharmacy.Desktop.Forms;

/// <summary>From a notification to the exact record it is about.</summary>
public sealed partial class MainForm
{

    private void OpenNotification(Notification item)
    {
        if (!item.IsRead)
            _ = MarkNotificationsReadAsync(item);
        if (NotificationRules.TargetScreen(item.Type, item.EntityId) is not { } screen)
            return;
        // The list may be older than the user's permissions; without a word the click would seem to do nothing.
        if (!_services.CanOpenScreen(screen)
            || NotificationRules.Find(item.Type) is { } definition && !NotificationRules.CanSee(_services.CurrentUser, definition))
        {
            ShowSearchMessage(AccessPolicy.DeniedMessage, "الإشعارات");
            return;
        }
        if (_activeKey != screen)
            NavigateTo(screen);
        else if (_screens[screen] is InventoryControl open)
            open.RefreshData();
        // Refused, or the user chose to stay with unsaved settings.
        if (_activeKey != screen)
            return;
        try
        {
            if (!ShowNotificationSubject(item, _screens[screen]))
                ShowSearchMessage("لم يعد هذا السجل ظاهراً هنا. ربما عولجت المشكلة أو حُذف السجل بعد الإشعار.", "الإشعارات");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
        {
            ShowSearchMessage(ex.Message, "الإشعارات");
        }
    }

    /// <summary>False when the record is no longer on that screen.</summary>
    private bool ShowNotificationSubject(Notification item, Control screen)
    {
        var id = item.EntityId;
        var userId = _services.RequireUserId();
        switch (item.Type)
        {
            case NotificationTypes.ExpiredBatch or NotificationTypes.NearExpiryBatch when screen is InventoryControl inventory:
                return _services.Search.FindBatchMedicine(userId, id) is { } medicineId && inventory.ShowMedicine(medicineId, id);
            case NotificationTypes.LowStock or NotificationTypes.OutOfStock when screen is InventoryControl inventory:
                return inventory.ShowMedicine(id);
            case NotificationTypes.SaleShortage when screen is SaleShortagesControl shortages:
                return shortages.ShowShortage(id);

            case NotificationTypes.CustomerDebtOverdue or NotificationTypes.CustomerCreditExceeded when screen is CustomerDebtCollectionControl debts:
                return debts.ShowCustomer(id);
            case NotificationTypes.CustomerDueTomorrow or NotificationTypes.CustomerDue when screen is CustomerDebtCollectionControl debts:
                return _services.Sales.GetById(id)?.CustomerId is { } owing && debts.ShowCustomer(owing);
            case NotificationTypes.CustomerDebtsTotal when screen is CustomersControl customers:
                customers.HighlightList();
                return true;
            case NotificationTypes.CustomerPayment when screen is CustomersControl customers:
                return _services.Search.FindPaymentParty(userId, SearchKinds.CustomerPayment, id) is { } customerId && customers.OpenCustomer(customerId, id);
            case NotificationTypes.SupplierBalanceOverdue when screen is SuppliersControl suppliers:
                return suppliers.OpenSupplier(id, showDue: true);
            case NotificationTypes.SupplierCreditOld when screen is SuppliersControl suppliers:
                return suppliers.OpenSupplier(id, showCredit: true);
            case NotificationTypes.SupplierBalancesTotal when screen is SuppliersControl suppliers:
                suppliers.HighlightList();
                return true;
            case NotificationTypes.SupplierPayment when screen is SuppliersControl suppliers:
                return _services.Search.FindPaymentParty(userId, SearchKinds.SupplierPayment, id) is { } supplierId && suppliers.OpenSupplier(supplierId, id);

            case NotificationTypes.CashVoucher when screen is CashboxControl cashbox:
                // The statement lists cash of the last days only; any other voucher is shown in a window.
                return cashbox.ShowVoucher(id) || ShowRecordFields(SearchKinds.Voucher, id, "تفاصيل السند");
            case NotificationTypes.CashboxNegative or NotificationTypes.CashboxNotOpened when screen is CashboxControl cashbox:
                cashbox.HighlightState();
                return true;
            case NotificationTypes.FinancialTransfer when screen is AccountingControl accounting:
                return accounting.ShowTransfer(id) || ShowRecordFields(SearchKinds.Transfer, id, "تفاصيل التحويل");
            case NotificationTypes.AccountNegative when screen is AccountingControl accounting:
                return accounting.ShowAccount(id);
            case NotificationTypes.HandoverPending when screen is CashierBoxesControl boxes:
                return boxes.ShowHandover(id);

            case NotificationTypes.PurchaseReceived or NotificationTypes.PurchaseWithoutSupplier
                or NotificationTypes.PurchaseDueTomorrow or NotificationTypes.PurchaseDue when screen is PurchasesControl purchases:
                return purchases.ShowPurchase(id);
            case NotificationTypes.PurchaseReturned when screen is ReturnsLogControl returns:
                return returns.ShowPurchaseReturn(id);
            case NotificationTypes.SyncFailed when screen is SettingsControl settings:
                settings.HighlightSync();
                return true;
            case NotificationTypes.BackupOverdue when screen is SettingsControl settings:
                settings.HighlightBackup();
                return true;
            default:
                return true;
        }
    }
}
