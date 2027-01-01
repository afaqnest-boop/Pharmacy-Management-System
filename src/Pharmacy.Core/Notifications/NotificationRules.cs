using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;

namespace Pharmacy.Core.Notifications;

public static class NotificationTypes
{
    public const string ExpiredBatch = "ExpiredBatch";
    public const string NearExpiryBatch = "NearExpiryBatch";
    public const string LowStock = "LowStock";
    public const string OutOfStock = "OutOfStock";
    public const string SaleShortage = "SaleShortage";
    public const string CustomerDebtsTotal = "CustomerDebtsTotal";
    public const string CustomerDebtOverdue = "CustomerDebtOverdue";
    public const string CustomerCreditExceeded = "CustomerCreditExceeded";
    /// <summary>The day the customer agreed to pay a credit sale is tomorrow.</summary>
    public const string CustomerDueTomorrow = "CustomerDueTomorrow";
    /// <summary>That day has come. Stays until the invoice is paid.</summary>
    public const string CustomerDue = "CustomerDue";
    public const string SupplierBalancesTotal = "SupplierBalancesTotal";
    public const string SupplierBalanceOverdue = "SupplierBalanceOverdue";
    /// <summary>The supplier has been holding pharmacy money for long: collect it or use it.</summary>
    public const string SupplierCreditOld = "SupplierCreditOld";
    public const string AccountNegative = "AccountNegative";
    public const string CashboxNegative = "CashboxNegative";
    public const string CashboxNotOpened = "CashboxNotOpened";
    public const string HandoverPending = "HandoverPending";
    /// <summary>Receipt, payment or transfer voucher of the cashbox, or the reversal of one.</summary>
    public const string CashVoucher = "CashVoucher";
    public const string FinancialTransfer = "FinancialTransfer";
    public const string CustomerPayment = "CustomerPayment";
    public const string SupplierPayment = "SupplierPayment";
    public const string PurchaseReceived = "PurchaseReceived";
    public const string PurchaseReturned = "PurchaseReturned";
    public const string PurchaseWithoutSupplier = "PurchaseWithoutSupplier";
    /// <summary>The agreed payment day of a credit purchase is tomorrow.</summary>
    public const string PurchaseDueTomorrow = "PurchaseDueTomorrow";
    /// <summary>The payment day has come. Stays until the invoice is paid.</summary>
    public const string PurchaseDue = "PurchaseDue";
    public const string OperationFailed = "OperationFailed";
    public const string SyncFailed = "SyncFailed";
    public const string BackupOverdue = "BackupOverdue";
}

public static class NotificationCategories
{
    public const string Inventory = "Inventory";
    public const string Financial = "Financial";
    public const string Operations = "Operations";
}

/// <summary>Entity ids of <see cref="NotificationTypes.OperationFailed"/>.</summary>
public static class NotificationOperations
{
    public const string Sale = "sale";
    public const string Purchase = "purchase";
    public const string Application = "application";
}

/// <param name="Screen">Screen the user must be able to open to see the notification, and the one it leads to.</param>
/// <param name="AdminOnly">Management or financial information that a cashier must not see even with the tab. The accountant sees the financial ones.</param>
public sealed record NotificationDefinition(string Type, string Category, string Screen, bool AdminOnly);

/// <summary>Single source of truth for who sees each notification type and where it leads.</summary>
public static class NotificationRules
{
    /// <summary>Unpaid customer or supplier debt older than this is reported by name.</summary>
    public const int OverdueDebtDays = 30;
    /// <summary>How long a purchase or purchase return stays in the active list.</summary>
    public const int PurchaseEventDays = 2;
    /// <summary>How long a voucher, transfer, collection or supplier payment stays in the active list.</summary>
    public const int MoneyEventDays = 2;
    /// <summary>The copy is taken once a day at startup; a few closed days are normal.</summary>
    public const int BackupOverdueDays = 3;
    /// <summary>A failure that no later success cleared leaves the active list after this many days.</summary>
    public const int FailureDays = 7;
    /// <summary>Resolved notifications are kept in the history for this long.</summary>
    public const int HistoryDays = 180;
    public const int RecentCount = 6;

    public static readonly IReadOnlyList<NotificationDefinition> All =
    [
        new(NotificationTypes.ExpiredBatch, NotificationCategories.Inventory, AppNavKeys.Inventory, false),
        new(NotificationTypes.NearExpiryBatch, NotificationCategories.Inventory, AppNavKeys.Inventory, false),
        new(NotificationTypes.LowStock, NotificationCategories.Inventory, AppNavKeys.Inventory, false),
        new(NotificationTypes.OutOfStock, NotificationCategories.Inventory, AppNavKeys.Inventory, false),
        new(NotificationTypes.SaleShortage, NotificationCategories.Inventory, AppNavKeys.SaleShortages, false),
        new(NotificationTypes.CustomerDebtsTotal, NotificationCategories.Financial, AppNavKeys.Customers, true),
        new(NotificationTypes.CustomerDebtOverdue, NotificationCategories.Financial, AppNavKeys.DebtCollection, false),
        new(NotificationTypes.CustomerCreditExceeded, NotificationCategories.Financial, AppNavKeys.DebtCollection, false),
        new(NotificationTypes.CustomerDueTomorrow, NotificationCategories.Financial, AppNavKeys.DebtCollection, false),
        new(NotificationTypes.CustomerDue, NotificationCategories.Financial, AppNavKeys.DebtCollection, false),
        new(NotificationTypes.SupplierBalancesTotal, NotificationCategories.Financial, AppNavKeys.Suppliers, true),
        new(NotificationTypes.SupplierBalanceOverdue, NotificationCategories.Financial, AppNavKeys.Suppliers, true),
        new(NotificationTypes.SupplierCreditOld, NotificationCategories.Financial, AppNavKeys.Suppliers, true),
        new(NotificationTypes.AccountNegative, NotificationCategories.Financial, AppNavKeys.Accounting, false),
        new(NotificationTypes.CashboxNegative, NotificationCategories.Financial, AppNavKeys.Cashbox, true),
        new(NotificationTypes.CashboxNotOpened, NotificationCategories.Financial, AppNavKeys.Cashbox, true),
        new(NotificationTypes.HandoverPending, NotificationCategories.Financial, AppNavKeys.CashierBoxes, false),
        new(NotificationTypes.CashVoucher, NotificationCategories.Financial, AppNavKeys.Cashbox, true),
        new(NotificationTypes.FinancialTransfer, NotificationCategories.Financial, AppNavKeys.Accounting, false),
        new(NotificationTypes.CustomerPayment, NotificationCategories.Financial, AppNavKeys.Customers, true),
        new(NotificationTypes.SupplierPayment, NotificationCategories.Financial, AppNavKeys.Suppliers, true),
        new(NotificationTypes.PurchaseReceived, NotificationCategories.Operations, AppNavKeys.Purchases, false),
        new(NotificationTypes.PurchaseReturned, NotificationCategories.Operations, AppNavKeys.PurchaseReturn, false),
        new(NotificationTypes.PurchaseWithoutSupplier, NotificationCategories.Operations, AppNavKeys.Purchases, true),
        new(NotificationTypes.PurchaseDueTomorrow, NotificationCategories.Financial, AppNavKeys.Purchases, false),
        new(NotificationTypes.PurchaseDue, NotificationCategories.Financial, AppNavKeys.Purchases, false),
        new(NotificationTypes.OperationFailed, NotificationCategories.Operations, AppNavKeys.Settings, true),
        new(NotificationTypes.SyncFailed, NotificationCategories.Operations, AppNavKeys.Settings, true),
        new(NotificationTypes.BackupOverdue, NotificationCategories.Operations, AppNavKeys.Settings, true)
    ];

    /// <summary>Stable identity of a problem: at most one active notification exists per key.</summary>
    public static string Key(string type, string entityId) => type + ":" + entityId;

    public static NotificationDefinition? Find(string type) => All.FirstOrDefault(d => d.Type == type);

    /// <summary>The permission itself. What is shown still follows the screens, see <see cref="CanSee"/>.</summary>
    public static bool IsGranted(User? user) =>
        AccessPolicy.IsActive(user) && AppNavKeys.ResolveFor(user).Contains(AppNavKeys.Notifications);

    public static bool CanSee(User? user, NotificationDefinition definition) =>
        IsGranted(user) && AccessPolicy.CanOpen(user, definition.Screen) && (!definition.AdminOnly || AccessPolicy.IsManager(user)
            || (definition.Category == NotificationCategories.Financial && AccessPolicy.HasRole(user, UserRoles.Accountant)));

    public static IReadOnlyList<string> VisibleTypes(User? user, string? category = null) =>
        All.Where(d => (category is null || d.Category == category) && CanSee(user, d)).Select(d => d.Type).ToList();

    /// <summary>
    /// Screen to open for a notification. A failed operation leads to the screen it failed on, and a purchase return to
    /// the log that can show it: whoever has the purchase return tab may open that log too.
    /// </summary>
    public static string? TargetScreen(string type, string entityId) => type switch
    {
        NotificationTypes.OperationFailed => entityId switch
        {
            NotificationOperations.Sale => AppNavKeys.Pos,
            NotificationOperations.Purchase => AppNavKeys.Purchases,
            _ => null
        },
        NotificationTypes.PurchaseReturned => AppNavKeys.ReturnsLog,
        _ => Find(type)?.Screen
    };

    /// <summary>
    /// Rejected input and business rules use these exception types and were already explained to the user on screen.
    /// </summary>
    public static bool IsUnexpectedFailure(Exception ex) =>
        ex is ObjectDisposedException
        || ex is not (ArgumentException or InvalidOperationException or UnauthorizedAccessException);

    public static string SeverityLabel(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Critical => "حرج",
        NotificationSeverity.Warning => "تحذير",
        NotificationSeverity.Success => "نجاح",
        _ => "معلومة"
    };

    public static string CategoryLabel(string category) => category switch
    {
        NotificationCategories.Inventory => "المخزون",
        NotificationCategories.Financial => "المالية",
        _ => "العمليات والنظام"
    };
}
