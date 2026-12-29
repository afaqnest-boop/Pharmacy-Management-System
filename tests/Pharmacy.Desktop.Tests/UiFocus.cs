using System.Runtime.InteropServices;

namespace Pharmacy.Desktop.Tests;

/// <summary>
/// Windows gives keyboard focus only to the active window, and any other process (such as a second test run) may take
/// activation while messages are handled. Focus is then gone although the screen did nothing wrong.
/// </summary>
internal static class UiFocus
{
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr window);

    /// <summary>
    /// Handles waiting messages, then makes the window of this control active again if it is not. Windows Forms puts focus
    /// back on the control that had it; this never chooses one, so a screen that focuses the wrong control still fails.
    /// </summary>
    public static void Settle(Control control)
    {
        Application.DoEvents();
        var window = control.FindForm()!.Handle;
        if (GetActiveWindow() != window)
            SetActiveWindow(window);
    }
}
