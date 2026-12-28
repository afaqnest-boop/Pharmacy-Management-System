using System.Text.Json;
using Pharmacy.Core.Notifications;

namespace Pharmacy.Desktop.Services;

/// <summary>
/// Per-user window-chrome preferences kept outside the pharmacy database
/// (%LocalAppData%\PharmacyManagement\shell-prefs.json). Failures fall back to defaults.
/// </summary>
public static class ShellPreferences
{
    private sealed class UserPrefs
    {
        public bool SidebarHidden { get; set; }
        /// <summary>Null until the user first opens or closes a section.</summary>
        public string[]? ExpandedSections { get; set; }
        public DesktopAlertLevel DesktopAlerts { get; set; }
    }

    /// <summary>Lets tests avoid writing to the real user profile.</summary>
    public static string? FilePathOverride { get; set; }

    private static string FilePath => FilePathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PharmacyManagement",
        "shell-prefs.json");

    public static bool IsSidebarHidden(string? userId)
    {
        if (string.IsNullOrEmpty(userId))
            return false;
        return Load().TryGetValue(userId, out var p) && p.SidebarHidden;
    }

    public static void SetSidebarHidden(string? userId, bool hidden) =>
        Update(userId, p => p.SidebarHidden = hidden);

    public static string[]? GetExpandedSections(string? userId)
    {
        if (string.IsNullOrEmpty(userId))
            return null;
        return Load().TryGetValue(userId, out var p) ? p.ExpandedSections : null;
    }

    public static void SetExpandedSections(string? userId, string[] sectionIds) =>
        Update(userId, p => p.ExpandedSections = sectionIds);

    public static DesktopAlertLevel GetDesktopAlerts(string? userId) =>
        !string.IsNullOrEmpty(userId) && Load().TryGetValue(userId, out var p) ? p.DesktopAlerts : DesktopAlertLevel.Important;

    public static void SetDesktopAlerts(string? userId, DesktopAlertLevel level) =>
        Update(userId, p => p.DesktopAlerts = level);

    private static void Update(string? userId, Action<UserPrefs> change)
    {
        if (string.IsNullOrEmpty(userId))
            return;
        try
        {
            var all = Load();
            if (!all.TryGetValue(userId, out var prefs))
                all[userId] = prefs = new UserPrefs();
            change(prefs);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all));
        }
        catch
        {
            // Preference only; never block the UI.
        }
    }

    private static Dictionary<string, UserPrefs> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, UserPrefs>>(File.ReadAllText(FilePath))
                       ?? new Dictionary<string, UserPrefs>();
        }
        catch
        {
            // Corrupt or unreadable file: use defaults.
        }
        return new Dictionary<string, UserPrefs>();
    }
}
