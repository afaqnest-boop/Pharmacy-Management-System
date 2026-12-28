using Pharmacy.Core.Notifications;
using Pharmacy.Data.Services;

namespace Pharmacy.Desktop.Services;

/// <summary>The Windows side of desktop alerts; replaced in tests so they never touch the real notification system.</summary>
public interface IToastPlatform : IDisposable
{
    /// <summary>Null when alerts can be shown, otherwise the reason in words for the user.</summary>
    string? Problem { get; }
    void Show(DesktopAlert alert);
    /// <summary>Removes this program's alerts from the Windows notification center.</summary>
    void Clear();
    /// <summary>Notification id, or null for a summary. May be raised on any thread.</summary>
    event Action<string?>? Clicked;
}

/// <summary>
/// Turns new notifications into Windows notifications while a user is signed in. It follows the background refresh,
/// not the main window, so it works the same when the window is minimized. Without a platform it does nothing.
/// </summary>
public sealed class DesktopNotifier : IDisposable
{
    private readonly NotificationMonitor _monitor;
    private readonly Func<string, DesktopAlertLevel> _level;
    private readonly Lock _state = new();
    private IToastPlatform? _platform;
    private string? _userId;
    private long? _lastShown;
    /// <summary>Delivers warnings that were held back, as soon as the interval has passed.</summary>
    private readonly System.Threading.Timer _heldBack;
    private readonly TimeSpan _warningInterval;

    public event Action<string?>? Clicked;

    public DesktopNotifier(NotificationMonitor monitor, Func<string, DesktopAlertLevel> level, TimeSpan? warningInterval = null)
    {
        _monitor = monitor;
        _level = level;
        _warningInterval = warningInterval ?? DesktopAlertRules.WarningInterval;
        _heldBack = new System.Threading.Timer(_ =>
        {
            string? user;
            lock (_state)
                user = _userId;
            if (user is not null)
                _ = DeliverAsync(user);
        });
        _monitor.Changed += OnChanged;
    }

    public string? Problem => _platform is null ? "إشعارات ويندوز غير متاحة على هذا الجهاز." : _platform.Problem;

    public void Attach(IToastPlatform platform)
    {
        _platform = platform;
        platform.Clicked += id => Clicked?.Invoke(id);
    }

    public void Start(string userId)
    {
        lock (_state)
        {
            _userId = userId;
            _lastShown = null;
        }
    }

    /// <summary>The next person at this computer must not find the alerts of the one who signed out.</summary>
    public void Stop()
    {
        lock (_state)
        {
            _userId = null;
            _heldBack.Change(Timeout.Infinite, Timeout.Infinite);
            Try(() => _platform?.Clear());
        }
    }

    /// <summary>Runs on the background thread of the refresh.</summary>
    private void OnChanged(NotificationSnapshot snapshot) => _ = DeliverAsync(snapshot.UserId);

    private async Task DeliverAsync(string userId)
    {
        try
        {
            if (_platform is not { Problem: null } platform)
                return;
            NotificationSeverity? threshold;
            lock (_state)
            {
                if (_userId != userId)
                    return;
                var since = _lastShown is { } last ? TimeSpan.FromMilliseconds(Environment.TickCount64 - last) : TimeSpan.MaxValue;
                threshold = DesktopAlertRules.Threshold(_level(userId), since, _warningInterval);
                if (since < _warningInterval)
                    _heldBack.Change(_warningInterval - since + TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
            }
            if (threshold is null)
                return;

            var fresh = await _monitor.RunAsync(s => s.ClaimForDesktop(userId, threshold.Value)).ConfigureAwait(false);
            if (fresh is not { Count: > 0 })
                return;
            lock (_state)
            {
                // Signed out while the query ran.
                if (_userId != userId)
                    return;
                _lastShown = Environment.TickCount64;
                foreach (var alert in DesktopAlertRules.Compose(fresh))
                    platform.Show(alert);
            }
        }
        catch (Exception ex)
        {
            // The notification is still in the notification center.
            System.Diagnostics.Trace.TraceWarning("Desktop alert failed: " + ex.Message);
        }
    }

    public void Dispose()
    {
        _monitor.Changed -= OnChanged;
        Stop();
        _heldBack.Dispose();
        Try(() => _platform?.Dispose());
    }

    private static void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Desktop alerts: " + ex.Message); }
    }
}
