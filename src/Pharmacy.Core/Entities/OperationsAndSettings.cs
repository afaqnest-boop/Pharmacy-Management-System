using Pharmacy.Core.Common;

namespace Pharmacy.Core.Entities;

public static class StockMovementTypes
{
    public const string PurchaseIn = "PurchaseIn";
    /// <summary>Units the supplier gave free with a purchase. Stock like any other; kept apart only in the history.</summary>
    public const string PurchaseBonusIn = "PurchaseBonusIn";
    public const string SaleOut = "SaleOut";
    public const string SaleVoidIn = "SaleVoidIn";
    public const string SaleReturnIn = "SaleReturnIn";
    public const string SaleReturnWriteOff = "SaleReturnWriteOff";
    public const string PurchaseReturnOut = "PurchaseReturnOut";
    public const string PurchaseBonusReturnOut = "PurchaseBonusReturnOut";
    public const string Adjustment = "Adjustment";
    public const string ExpiredWriteOff = "ExpiredWriteOff";
    public const string DamagedWriteOff = "DamagedWriteOff";
    public const string UnfitWriteOff = "UnfitWriteOff";
}

public sealed class StockMovement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    public string MovementType { get; set; } = StockMovementTypes.Adjustment;
    public int QuantityDelta { get; set; }
    public long UnitCostMinor { get; set; }
    public string ReferenceType { get; set; } = string.Empty;
    public string? ReferenceId { get; set; }
    /// <summary>Permanent human-readable reference (e.g. ADJ-00001) assigned only to manual stock adjustments.</summary>
    public string? AdjustmentNumber { get; set; }
    public string? Notes { get; set; }
    public string OccurredAtUtc { get; set; } = string.Empty;
    /// <summary>Commit order of this movement. Assigned in the same transaction as the quantity change.</summary>
    public long MovementSeq { get; set; }
}

public static class UserRoles
{
    public const string Admin = "Admin";
    public const string Cashier = "Cashier";
    public const string Warehouse = "Warehouse";
    public const string Purchasing = "Purchasing";
    public const string DebtCollector = "DebtCollector";
    public const string Accountant = "Accountant";
    public const string AssistantManager = "AssistantManager";

    /// <summary>In the order the manager chooses from. What each may do is in <c>OperationAuthorization</c>.</summary>
    public static readonly (string Key, string Title)[] All =
    [
        (Cashier, "كاشير"),
        (Warehouse, "أمين مخازن"),
        (Purchasing, "موظف مشتريات"),
        (DebtCollector, "محصّل ديون"),
        (Accountant, "محاسب"),
        (AssistantManager, "مدير ثانوي"),
        (Admin, "مدير النظام")
    ];

    /// <summary>The stored spelling of a role. Anything unknown is the least trusted one.</summary>
    public static string Normalize(string? role) =>
        All.FirstOrDefault(r => string.Equals(r.Key, role, StringComparison.OrdinalIgnoreCase)).Key ?? Cashier;

    public static string Title(string? role) => All.First(r => r.Key == Normalize(role)).Title;
}

/// <summary>Sidebar navigation keys used for per-user tab permissions.</summary>
public static class AppNavKeys
{
    public const string Dashboard = "dashboard";
    public const string Pos = "pos";
    public const string SalesLog = "sales-log";
    public const string QuickReturn = "quick-return";
    public const string ReturnsLog = "returns-log";
    public const string DebtCollection = "customer-debt-collection";
    public const string Inventory = "inventory";
    public const string InventoryCount = "inventory-count";
    /// <summary>Sales beyond the book stock. Granted by the manager only; no other role has it by default.</summary>
    public const string SaleShortages = "sale-shortages";
    /// <summary>Shows purchase costs, so no role but the managers and the accountant has it by default.</summary>
    public const string InventoryReports = "inventory-reports";
    public const string Customers = "customers";
    public const string Purchases = "purchases";
    public const string PurchaseReturn = "purchase-return";
    public const string Suppliers = "suppliers";
    public const string Cashbox = "cashbox";
    /// <summary>The cashier's own shift. Follows the activation by the manager, not a stored tab.</summary>
    public const string MyShift = "my-shift";
    /// <summary>Cashier boxes, assignments, handover approval and shift reports. Only the manager has it by default.</summary>
    public const string CashierBoxes = "cashier-boxes";
    public const string Reports = "reports";
    public const string Accounting = "accounting";
    public const string Users = "users";
    public const string Settings = "settings";
    /// <summary>A permission without a screen: the bell, the alerts and the notifications in search.</summary>
    public const string Notifications = "notifications";
    /// <summary>A permission without a screen: today's sales on the dashboard, for someone who may not open the reports.</summary>
    public const string TodaySales = "today-sales";

    /// <summary>
    /// Canonical sidebar / permissions order (top→bottom): pinned → sales → customers/cash → inventory → purchasing → admin.
    /// </summary>
    public static readonly (string Key, string Title)[] All =
    [
        (Dashboard, "لوحة التحكم"),
        (Pos, "نقطة البيع"),
        (SalesLog, "سجل المبيعات"),
        (QuickReturn, "مرتجع سريع"),
        (ReturnsLog, "سجل المرتجعات"),
        (Customers, "العملاء"),
        (DebtCollection, "تحصيل ديون العملاء"),
        (Cashbox, "الصندوق"),
        (MyShift, "ورديتي"),
        (CashierBoxes, "صناديق الكاشير"),
        (Inventory, "المخزون"),
        (InventoryCount, "الجرد"),
        (SaleShortages, "تسوية النقص"),
        (InventoryReports, "تقارير المخزون"),
        (Purchases, "المشتريات"),
        (PurchaseReturn, "مرتجع للموردين"),
        (Suppliers, "الموردون"),
        (Reports, "التقارير"),
        (Accounting, "المحاسبة"),
        (Users, "المستخدمون"),
        (Settings, "الإعدادات")
    ];

    /// <summary>Everything a user can be granted: the screens, then the permissions that are not screens.</summary>
    public static readonly (string Key, string Title)[] Permissions =
        [.. All.Where(x => x.Key != MyShift), (Notifications, "الإشعارات"), (TodaySales, "بطاقة مبيعات اليوم")];

    /// <summary>Always visible above the collapsible sections.</summary>
    public static readonly string[] PinnedKeys = [Dashboard, Pos];
    public static readonly string[] SalesKeys = [SalesLog, QuickReturn, ReturnsLog];
    public static readonly string[] CustomersCashKeys = [Customers, DebtCollection, Cashbox, MyShift, CashierBoxes];
    public static readonly string[] InventoryKeys = [Inventory, InventoryCount, SaleShortages, InventoryReports];
    public static readonly string[] PurchasingKeys = [Purchases, PurchaseReturn, Suppliers];
    public static readonly string[] AdminKeys = [Reports, Accounting, Users, Settings];

    public static readonly string[] AdminDefaults =
        Permissions.Select(x => x.Key).ToArray();

    /// <summary>Also what an account without stored tabs may open, so removing a key here takes it from existing users.</summary>
    public static readonly string[] CashierDefaults =
        [Dashboard, Pos, SalesLog, QuickReturn, ReturnsLog, DebtCollection, Customers, Cashbox, Inventory, InventoryCount, Notifications];

    /// <summary>Ticked for a new cashier. Stock quantities are left for the manager to grant.</summary>
    public static readonly string[] NewCashierDefaults = CashierDefaults.Except([Inventory, InventoryCount]).ToArray();

    public static readonly string[] WarehouseDefaults = [Dashboard, Inventory, InventoryCount, Notifications];
    public static readonly string[] PurchasingDefaults = [Dashboard, Purchases, PurchaseReturn, Suppliers, Notifications];
    public static readonly string[] DebtCollectorDefaults = [Dashboard, DebtCollection, Cashbox, Notifications];
    /// <summary>Money and figures. Cashier boxes are left for the manager to grant.</summary>
    public static readonly string[] AccountantDefaults =
        [Dashboard, SalesLog, ReturnsLog, Customers, DebtCollection, Cashbox, InventoryReports, Suppliers, Reports, Accounting, Notifications, TodaySales];
    public static readonly string[] AssistantManagerDefaults = AdminDefaults.Except([SaleShortages, CashierBoxes, Accounting, Users, Settings]).ToArray();

    public static string[] DefaultsForRole(string? role) => UserRoles.Normalize(role) switch
    {
        UserRoles.Admin => AdminDefaults,
        UserRoles.AssistantManager => AssistantManagerDefaults,
        UserRoles.Warehouse => WarehouseDefaults,
        UserRoles.Purchasing => PurchasingDefaults,
        UserRoles.DebtCollector => DebtCollectorDefaults,
        UserRoles.Accountant => AccountantDefaults,
        _ => CashierDefaults
    };

    /// <summary>What the user editor ticks when a role is chosen.</summary>
    public static string[] NewUserDefaults(string? role) =>
        UserRoles.Normalize(role) == UserRoles.Cashier ? NewCashierDefaults : DefaultsForRole(role);

    public static string Serialize(IEnumerable<string> keys) =>
        string.Join(",", keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase));

    public static HashSet<string> Parse(string? csv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csv))
            return set;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set;
    }

    public static bool HasScreen(IEnumerable<string> keys) =>
        keys.Any(key => All.Any(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase)));

    public static HashSet<string> ResolveFor(User? user)
    {
        if (user is null)
            return new HashSet<string>(CashierDefaults, StringComparer.OrdinalIgnoreCase);

        // Stored tabs only: holding one tab never grants another (Settings no longer implies Users).
        var parsed = Parse(user.AllowedTabs);
        if (parsed.Count > 0)
            return parsed;

        return new HashSet<string>(DefaultsForRole(user.Role), StringComparer.OrdinalIgnoreCase);
    }

    public static string DefaultsCsvForRole(string role) =>
        Serialize(DefaultsForRole(role));
}

public sealed class User
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Code { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = UserRoles.Cashier;
    public string? JobDescription { get; set; }
    /// <summary>Comma-separated <see cref="AppNavKeys"/> values.</summary>
    public string? AllowedTabs { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>The manager moved this cashier to shifts and own boxes. Loaded with the user, never saved from here.</summary>
    public bool UsesCashierBoxes { get; set; }
    public long RowVersion { get; set; } = 1;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }
}

public static class PrinterFormats
{
    public const string Thermal80mm = "Thermal80mm";
    public const string A5 = "A5";
    public const string A4 = "A4";
}

public sealed class PharmacySettings
{
    public string PharmacyName { get; set; } = "صيدلية الشفاء";
    public string Phone { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string CurrencySymbol { get; set; } = Money.DefaultSymbol;
    /// <summary>Currencies the administrator added to <see cref="CurrencyCatalog.Defaults"/>.</summary>
    public IReadOnlyList<CurrencyOption> CustomCurrencies { get; set; } = [];
    public string ReceiptFooter { get; set; } = "نتمنى لكم دوام الصحة والعافية";
    public string PrinterFormat { get; set; } = PrinterFormats.Thermal80mm;
    public string PrinterName { get; set; } = string.Empty; // Empty = Windows Default
    public bool FirstRunCompleted { get; set; }
    public string CloudBaseUrl { get; set; } = string.Empty;
    public string CloudApiToken { get; set; } = string.Empty;
    public bool SyncEnabled { get; set; } = true;
    public string LastAutoBackupDate { get; set; } = string.Empty; // yyyy-MM-dd
    public int ExpiryAlertDays { get; set; } = Sales.SaleAlertRules.DefaultExpiryAlertDays;
    public decimal DiscountAlertPercent { get; set; } = Sales.SaleAlertRules.DefaultDiscountAlertPercent;
    public string CreditLimitMode { get; set; } = Sales.CustomerCreditRules.ModeWarn;
    /// <summary>Most units one sale may take beyond the book stock of a medicine; zero forbids it.</summary>
    public int MaxSaleShortageQuantity { get; set; } = Sales.SaleShortageRules.DefaultMaxQuantity;
}
