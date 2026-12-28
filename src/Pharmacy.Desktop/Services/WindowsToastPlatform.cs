using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;
using Pharmacy.Core.Notifications;
using Pharmacy.Desktop.Theme;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Pharmacy.Desktop.Services;

/// <summary>
/// Windows toast notifications for a program without package identity. Windows needs two per-user registry entries:
/// an application id (name and icon shown on the alert) and a COM class it calls when an alert is clicked, which also
/// works after the alert has moved to the notification center. Both are written at startup, without administrator rights.
/// </summary>
public sealed class WindowsToastPlatform : IToastPlatform
{
    public const string LiveAppId = "PharmacyManagement.Desktop";
    public const string TrialAppId = "PharmacyManagement.Desktop.Trial";
    private static readonly Guid LiveClassId = new("6B0B5E0C-3C1D-4C59-9E0B-52C2B8C0A5D1");
    private static readonly Guid TrialClassId = new("6B0B5E0C-3C1D-4C59-9E0B-52C2B8C0A5D2");
    private const string SummaryArgument = "center";
    private const int ElementNotFound = unchecked((int)0x80070490);

    private readonly string _appId;
    private readonly ToastNotifier? _notifier;
    private readonly string? _startProblem;
    private readonly uint _cookie;
    /// <summary>Keeps the COM object alive for as long as Windows may call it.</summary>
    private readonly ClassFactory? _factory;

    public event Action<string?>? Clicked;

    /// <summary>Call on the UI thread; clicks are delivered through its message loop.</summary>
    /// <param name="live">False for the demo and other databases, so their alerts carry a different name.</param>
    public WindowsToastPlatform(bool live)
    {
        _appId = live ? LiveAppId : TrialAppId;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            _startProblem = "إشعارات ويندوز تحتاج إلى ويندوز 10 (الإصدار 1809) أو أحدث.";
            return;
        }
        try
        {
            var classId = live ? LiveClassId : TrialClassId;
            Register(_appId, live ? "نظام إدارة الصيدلية" : "نظام إدارة الصيدلية (تجريبي)", classId);
            _factory = new ClassFactory(new Activator(this));
            Marshal.ThrowExceptionForHR(CoRegisterClassObject(ref classId, _factory, 4 /* local server */, 1 /* multiple use */, out _cookie));
            _notifier = ToastNotificationManager.CreateToastNotifier(_appId);
        }
        catch (Exception ex)
        {
            _startProblem = "تعذر تسجيل البرنامج في إشعارات ويندوز.";
            System.Diagnostics.Trace.TraceWarning("Toast registration failed: " + ex);
        }
    }

    public string? Problem
    {
        get
        {
            if (_notifier is null)
                return _startProblem;
            try
            {
                return _notifier.Setting switch
                {
                    NotificationSetting.Enabled => null,
                    NotificationSetting.DisabledForApplication => "إشعارات هذا البرنامج متوقفة من إعدادات ويندوز.",
                    NotificationSetting.DisabledForUser => "الإشعارات متوقفة من إعدادات ويندوز.",
                    _ => "الإشعارات متوقفة بسياسة هذا الجهاز."
                };
            }
            catch (Exception ex) when (ex.HResult == ElementNotFound)
            {
                // Windows knows the program only after its first alert.
                return null;
            }
            catch (Exception)
            {
                return "تعذر الوصول إلى إشعارات ويندوز.";
            }
        }
    }

    public void Show(DesktopAlert alert)
    {
        if (_notifier is null)
            return;
        var xml = new XmlDocument();
        xml.LoadXml(BuildXml(alert, urgent: OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)));
        var toast = new ToastNotification(xml)
        {
            // Same tag = replaced instead of stacked.
            Tag = alert.NotificationId ?? SummaryArgument,
            Group = "pharmacy",
            ExpirationTime = DateTimeOffset.Now.AddDays(1)
        };
        toast.Failed += (_, e) => System.Diagnostics.Trace.TraceWarning("Toast failed: " + e.ErrorCode?.Message);
        _notifier.Show(toast);
    }

    /// <param name="urgent">Windows 11 shows urgent alerts first and, if the user agrees, during "do not disturb".</param>
    public static string BuildXml(DesktopAlert alert, bool urgent)
    {
        var critical = alert.Severity == NotificationSeverity.Critical;
        var mark = alert.Severity switch
        {
            NotificationSeverity.Critical => "⛔",
            NotificationSeverity.Warning => "⚠",
            NotificationSeverity.Success => "✔",
            _ => "ℹ"
        };
        return new XElement("toast",
            new XAttribute("launch", alert.NotificationId ?? SummaryArgument),
            critical ? new XAttribute("duration", "long") : null,
            critical && urgent ? new XAttribute("scenario", "urgent") : null,
            new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
                new XElement("text", $"\u200F{mark} {NotificationRules.SeverityLabel(alert.Severity)}: {alert.Title}"),
                new XElement("text", "\u200F" + alert.Message))),
            new XElement("audio", new XAttribute("src",
                critical ? "ms-winsoundevent:Notification.Reminder" : "ms-winsoundevent:Notification.Default")))
            .ToString(SaveOptions.DisableFormatting);
    }

    public void Clear()
    {
        if (_notifier is not null)
            ToastNotificationManager.History.Clear(_appId);
    }

    public void Dispose()
    {
        if (_cookie != 0)
            CoRevokeClassObject(_cookie);
    }

    private static void Register(string appId, string name, Guid classId)
    {
        var id = classId.ToString("B");
        using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{id}\LocalServer32"))
            Set(key, "", $"\"{Environment.ProcessPath}\" -ToastActivated");
        using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{appId}"))
        {
            Set(key, "DisplayName", name);
            Set(key, "CustomActivator", id);
            if (EnsureIcon() is { } icon)
                Set(key, "IconUri", icon);
        }
    }

    private static void Set(RegistryKey key, string name, string value)
    {
        if (key.GetValue(name) as string != value)
            key.SetValue(name, value);
    }

    /// <summary>The white cross on teal of the sidebar. An alert without an icon is still a working alert.</summary>
    private static string? EnsureIcon()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PharmacyManagement", "notification-icon.png");
            if (File.Exists(path))
                return path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var bitmap = new Bitmap(96, 96);
            using (var g = Graphics.FromImage(bitmap))
            using (var teal = new SolidBrush(AppTheme.Primary))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(teal, 0, 0, 95, 95);
                g.FillRectangle(Brushes.White, 41, 22, 14, 52);
                g.FillRectangle(Brushes.White, 22, 41, 52, 14);
            }
            bitmap.Save(path, ImageFormat.Png);
            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(
        ref Guid classId, [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint cookie);

    [ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INotificationActivationCallback
    {
        void Activate([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, IntPtr inputs, uint inputCount);
    }

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr outer, ref Guid interfaceId, out IntPtr instance);
        [PreserveSig]
        int LockServer(bool locked);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Activator(WindowsToastPlatform owner) : INotificationActivationCallback
    {
        public void Activate(string appUserModelId, string? arguments, IntPtr inputs, uint inputCount) =>
            owner.Clicked?.Invoke(Guid.TryParse(arguments, out _) ? arguments : null);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ClassFactory(Activator activator) : IClassFactory
    {
        public int CreateInstance(IntPtr outer, ref Guid interfaceId, out IntPtr instance)
        {
            instance = IntPtr.Zero;
            if (outer != IntPtr.Zero)
                return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
            var unknown = Marshal.GetIUnknownForObject(activator);
            try { return Marshal.QueryInterface(unknown, in interfaceId, out instance); }
            finally { Marshal.Release(unknown); }
        }

        public int LockServer(bool locked) => 0;
    }
}
