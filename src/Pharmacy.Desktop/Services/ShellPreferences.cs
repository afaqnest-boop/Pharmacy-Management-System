using System.Text.Json;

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
    }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PharmacyManagement",
        "shell-prefs.json");

    public static bool IsSidebarHidden(string? userId)
    {
        if (string.IsNullOrEmpty(userId))
            return false;
        return Load().TryGetValue(userId, out var p) && p.SidebarHidden;
    }

    public static void SetSidebarHidden(string? userId, bool hidden)
    {
        if (string.IsNullOrEmpty(userId))
            return;
        try
        {
            var all = Load();
            all[userId] = new UserPrefs { SidebarHidden = hidden };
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
