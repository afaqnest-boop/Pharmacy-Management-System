using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Security;

/// <summary>Who may open a sidebar screen: the tab key, any tab that also grants it, and the role it requires.</summary>
public sealed record ScreenAccessRule(string Key, string? RequiredRole, string[] AlsoGrantedBy)
{
    /// <summary>Screens with a required role are re-checked against the stored user, not only the signed-in copy.</summary>
    public bool RequiresDatabaseCheck => RequiredRole is not null;
}

/// <summary>
/// Single source of truth for screen access. The sidebar, the menu, the screens themselves and the
/// database-backed operation checks all call <see cref="CanOpen"/>; no tab is ever granted because another tab is.
/// </summary>
public static class AccessPolicy
{
    public const string DeniedMessage = "ليست لديك صلاحية لفتح هذه الشاشة.";

    private static readonly ScreenAccessRule[] RuleList =
    [
        new(AppNavKeys.SalesLog, null, [AppNavKeys.Pos]),
        new(AppNavKeys.QuickReturn, null, [AppNavKeys.Pos]),
        new(AppNavKeys.ReturnsLog, null, [AppNavKeys.Pos, AppNavKeys.SalesLog, AppNavKeys.QuickReturn, AppNavKeys.Purchases, AppNavKeys.PurchaseReturn, AppNavKeys.Reports]),
        new(AppNavKeys.DebtCollection, null, [AppNavKeys.Customers]),
        new(AppNavKeys.PurchaseReturn, null, [AppNavKeys.Purchases]),
        new(AppNavKeys.Reports, UserRoles.Admin, []),
        new(AppNavKeys.Users, UserRoles.Admin, []),
        new(AppNavKeys.Settings, UserRoles.Admin, [])
    ];

    public static readonly IReadOnlyDictionary<string, ScreenAccessRule> Rules =
        AppNavKeys.All.ToDictionary(
            x => x.Key,
            x => RuleList.FirstOrDefault(rule => rule.Key == x.Key) ?? new ScreenAccessRule(x.Key, null, []),
            StringComparer.OrdinalIgnoreCase);

    public static ScreenAccessRule RuleFor(string key) =>
        Rules.TryGetValue(key, out var rule) ? rule : new ScreenAccessRule(key, null, []);

    public static bool IsAdmin(User? user) =>
        user is not null && string.Equals(user.Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

    public static bool IsActive(User? user) =>
        user is not null && user.IsActive && user.DeletedAtUtc is null;

    public static bool HasRole(User? user, string? role) =>
        role is null || (user is not null && string.Equals(user.Role, role, StringComparison.OrdinalIgnoreCase));

    /// <summary>Tab check only (the stored tab or a tab that also grants this screen).</summary>
    public static bool HasTab(HashSet<string> tabs, string key)
    {
        if (tabs.Contains(key))
            return true;
        return RuleFor(key).AlsoGrantedBy.Any(tabs.Contains);
    }

    /// <summary>Tab check and role check together. Inactive or missing users can open nothing.</summary>
    public static bool CanOpen(User? user, string key)
    {
        if (!IsActive(user) || !Rules.ContainsKey(key))
            return false;
        var rule = RuleFor(key);
        return HasRole(user, rule.RequiredRole) && HasTab(AppNavKeys.ResolveFor(user), key);
    }

    public static void RequireOpen(User? user, string key)
    {
        if (!CanOpen(user, key))
            throw new UnauthorizedAccessException(DeniedMessage);
    }

    /// <summary>Tabs a role is allowed to hold. Admin-only tabs are not offered to other roles.</summary>
    public static bool IsTabAssignableTo(string role, string key) =>
        RuleFor(key).RequiredRole is not { } required
        || string.Equals(required, role, StringComparison.OrdinalIgnoreCase);
}
