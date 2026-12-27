using System.Runtime.CompilerServices;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

/// <summary>Keeps UI tests from writing sidebar preferences into the real user profile.</summary>
internal static class ShellPreferencesIsolation
{
    [ModuleInitializer]
    internal static void Register()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pharmacy_shell_prefs_{Guid.NewGuid():N}.json");
        ShellPreferences.FilePathOverride = path;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        };
    }
}
