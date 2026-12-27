using Pharmacy.Core.Common;

namespace Pharmacy.Core.Entities;

public static class StockMovementTypes
{
    public const string PurchaseIn = "PurchaseIn";
    public const string SaleOut = "SaleOut";
    public const string SaleVoidIn = "SaleVoidIn";
    public const string SaleReturnIn = "SaleReturnIn";
    public const string SaleReturnWriteOff = "SaleReturnWriteOff";
    public const string PurchaseReturnOut = "PurchaseReturnOut";
    public const string Adjustment = "Adjustment";
    public const string ExpiredWriteOff = "ExpiredWriteOff";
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
    public const string Customers = "customers";
    public const string Purchases = "purchases";
    public const string PurchaseReturn = "purchase-return";
    public const string Suppliers = "suppliers";
    public const string Cashbox = "cashbox";
    public const string Reports = "reports";
    public const string Accounting = "accounting";
    public const string Users = "users";
    public const string Settings = "settings";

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
        (Inventory, "المخزون"),
        (InventoryCount, "الجرد"),
        (Purchases, "المشتريات"),
        (PurchaseReturn, "مرتجع للموردين"),
        (Suppliers, "الموردون"),
        (Reports, "التقارير"),
        (Accounting, "المحاسبة"),
        (Users, "المستخدمون"),
        (Settings, "الإعدادات")
    ];

    /// <summary>Always visible above the collapsible sections.</summary>
    public static readonly string[] PinnedKeys = [Dashboard, Pos];
    public static readonly string[] SalesKeys = [SalesLog, QuickReturn, ReturnsLog];
    public static readonly string[] CustomersCashKeys = [Customers, DebtCollection, Cashbox];
    public static readonly string[] InventoryKeys = [Inventory, InventoryCount];
    public static readonly string[] PurchasingKeys = [Purchases, PurchaseReturn, Suppliers];
    public static readonly string[] AdminKeys = [Reports, Accounting, Users, Settings];

    public static readonly string[] AdminDefaults =
        All.Select(x => x.Key).ToArray();

    public static readonly string[] CashierDefaults =
        [Dashboard, Pos, SalesLog, QuickReturn, ReturnsLog, DebtCollection, Customers, Cashbox, Inventory, InventoryCount];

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

    public static HashSet<string> ResolveFor(User? user)
    {
        if (user is null)
            return new HashSet<string>(CashierDefaults, StringComparer.OrdinalIgnoreCase);

        // Stored tabs only: holding one tab never grants another (Settings no longer implies Users).
        var parsed = Parse(user.AllowedTabs);
        if (parsed.Count > 0)
            return parsed;

        return user.Role == UserRoles.Admin
            ? new HashSet<string>(AdminDefaults, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(CashierDefaults, StringComparer.OrdinalIgnoreCase);
    }

    public static string DefaultsCsvForRole(string role) =>
        Serialize(role == UserRoles.Admin ? AdminDefaults : CashierDefaults);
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
    public long RowVersion { get; set; } = 1;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }
}

public static class PrinterFormats
{
    public const string Thermal80mm = "Thermal80mm";
    public const string A5 = "A5";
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
}
