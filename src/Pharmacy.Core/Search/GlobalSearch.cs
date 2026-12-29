using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;

namespace Pharmacy.Core.Search;

/// <summary>Three letters each: that makes the kind exactly one trigram of the index.</summary>
public static class SearchKinds
{
    public const string Medicine = "med";
    public const string Batch = "bat";
    public const string Customer = "cus";
    public const string Sale = "sal";
    public const string Return = "ret";
    public const string CustomerPayment = "cpy";
    public const string Supplier = "sup";
    public const string Purchase = "pur";
    public const string SupplierPayment = "spy";
    public const string Voucher = "vou";
    public const string FinancialAccount = "acc";
    public const string Transfer = "trf";
    public const string JournalEntry = "jrn";
    public const string InventoryCount = "cnt";
    public const string User = "usr";
    public const string Notification = "ntf";
    /// <summary>A button that opens a window, or a setting: things to do rather than to look at.</summary>
    public const string Action = "act";
    public const string Screen = "scr";
    public const string Report = "rep";
}

/// <param name="Screens">Screens that show this record; the first one the user may open is where a result leads.</param>
/// <param name="AdminOnly">The screen itself, or the information, is for managers even when a cashier holds the tab.</param>
public sealed record SearchCategory(string Kind, string Title, string[] Screens, bool AdminOnly = false);

/// <summary>Single source of truth for what each user can find and where it opens.</summary>
public static class GlobalSearchRules
{
    public const int InitialPerCategory = 5;
    public const int FilteredPerCategory = 40;

    /// <summary>Display order for groups that match equally well.</summary>
    public static readonly IReadOnlyList<SearchCategory> Categories =
    [
        new(SearchKinds.Medicine, "الأدوية", [AppNavKeys.Inventory, AppNavKeys.Pos]),
        new(SearchKinds.Customer, "العملاء", [AppNavKeys.Customers, AppNavKeys.DebtCollection]),
        new(SearchKinds.Sale, "فواتير البيع", [AppNavKeys.SalesLog]),
        new(SearchKinds.Supplier, "الموردون", [AppNavKeys.Suppliers]),
        new(SearchKinds.Purchase, "فواتير المشتريات", [AppNavKeys.Purchases, AppNavKeys.PurchaseReturn]),
        new(SearchKinds.Batch, "التشغيلات", [AppNavKeys.Inventory]),
        new(SearchKinds.Return, "المرتجعات", [AppNavKeys.ReturnsLog]),
        new(SearchKinds.CustomerPayment, "دفعات العملاء", [AppNavKeys.Customers]),
        new(SearchKinds.SupplierPayment, "دفعات الموردين", [AppNavKeys.Suppliers]),
        new(SearchKinds.Voucher, "سندات القبض والصرف", [AppNavKeys.Cashbox]),
        new(SearchKinds.FinancialAccount, "الحسابات المالية", [AppNavKeys.Accounting], AdminOnly: true),
        new(SearchKinds.Transfer, "التحويلات المالية", [AppNavKeys.Accounting], AdminOnly: true),
        new(SearchKinds.JournalEntry, "القيود المحاسبية", [AppNavKeys.Accounting], AdminOnly: true),
        new(SearchKinds.InventoryCount, "جلسات الجرد", [AppNavKeys.InventoryCount]),
        new(SearchKinds.User, "المستخدمون", [AppNavKeys.Users], AdminOnly: true),
        // Each notification type has its own rule, applied on top of this.
        new(SearchKinds.Notification, "الإشعارات", []),
        new(SearchKinds.Action, "العمليات", []),
        new(SearchKinds.Screen, "الشاشات", []),
        new(SearchKinds.Report, "التقارير", [])
    ];

    public static SearchCategory Category(string kind) => Categories.First(c => c.Kind == kind);

    /// <summary>Null when the user may not see this category at all.</summary>
    public static string? TargetScreen(User? user, SearchCategory category) =>
        category.AdminOnly && !AccessPolicy.IsAdmin(user)
            ? null
            : category.Screens.FirstOrDefault(screen => AccessPolicy.CanOpen(user, screen));

    public static bool CanSee(User? user, SearchDestination destination) =>
        AccessPolicy.CanOpen(user, destination.Screen) && (!destination.AdminOnly || AccessPolicy.IsManager(user))
        && (destination.Operation is not { } operation || OperationAuthorization.IsAllowed(user, operation));
}

/// <summary>A screen, a report or an operation that can be opened by name.</summary>
/// <param name="Section">Tab or report index inside the screen; -1 opens the screen as it is.</param>
/// <param name="Keywords">Other words people use for it, separated by «،».</param>
/// <param name="Operation">Listed only for those who may carry it out.</param>
/// <param name="Button">Text of the button to press on that screen; null only opens the screen.</param>
public sealed record SearchDestination(
    string Kind, string Id, string Title, string Details, string Screen, int Section = -1, string Keywords = "", bool AdminOnly = false,
    PharmacyOperation? Operation = null, string? Button = null);

/// <param name="Kind">One category only, or null for all of them.</param>
public sealed record GlobalSearchRequest(string UserId, string Text, string? Kind = null, string CurrencySymbol = "");

/// <param name="Identifier">Invoice number, code or barcode; shown left to right.</param>
/// <param name="Tier">0 whole field, 1 start of a field, 2 start of words, 3 inside a word, 4 related record.</param>
public sealed record GlobalSearchResult(
    string Kind, string Id, string Title, string Details, string Identifier, string Status, string Screen, int Tier);

public sealed record GlobalSearchGroup(SearchCategory Category, IReadOnlyList<GlobalSearchResult> Results, bool HasMore);

public sealed record GlobalSearchResponse(string Text, IReadOnlyList<GlobalSearchGroup> Groups)
{
    public static readonly GlobalSearchResponse Empty = new("", []);
}
