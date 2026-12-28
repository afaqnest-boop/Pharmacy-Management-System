using Pharmacy.Core.Notifications;

namespace Pharmacy.Data.Services;

/// <summary>
/// Keeps notifications current while the program runs. All work happens on background threads, one piece at a time:
/// requests that arrive during a refresh are merged into a single follow-up refresh.
/// </summary>
public sealed class NotificationMonitor : IDisposable
{
    private readonly NotificationService _service;
    private readonly Func<string?> _userId;
    private readonly Action _refresh;
    private readonly TimeSpan _period;
    private readonly TimeSpan _debounce;
    private readonly Timer _timer;
    private readonly Timer _debounceTimer;
    /// <summary>Held by whoever is using the database, so <see cref="Pause"/> can wait until nobody is.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _state = new();
    private Task _running = Task.CompletedTask;
    private bool _busy;
    private bool _again;
    private bool _started;
    private bool _requested;
    private volatile bool _disposed;

    /// <summary>Raised on a background thread with the figures of the signed-in user.</summary>
    public event Action<NotificationSnapshot>? Changed;

    /// <param name="refresh">Replaces the database refresh; used by tests.</param>
    public NotificationMonitor(
        NotificationService service, Func<string?> userId, TimeSpan? period = null, TimeSpan? debounce = null, Action? refresh = null)
    {
        _service = service;
        _userId = userId;
        _refresh = refresh ?? (() => service.Refresh());
        _period = period ?? TimeSpan.FromSeconds(60);
        _debounce = debounce ?? TimeSpan.FromMilliseconds(100);
        _timer = new Timer(_ => RefreshAsync());
        _debounceTimer = new Timer(_ =>
        {
            lock (_state)
                _requested = false;
            RefreshAsync();
        });
    }

    /// <summary>Refreshes now and then periodically, until <see cref="Stop"/>.</summary>
    public Task Start()
    {
        lock (_state)
        {
            if (_disposed)
                return Task.CompletedTask;
            _started = true;
            _timer.Change(_period, _period);
        }
        return RefreshAsync();
    }

    public void Stop()
    {
        lock (_state)
        {
            if (_disposed)
                return;
            _started = false;
            _requested = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>
    /// Call after a saved change, from any thread. Returns at once. Changes that follow within a moment share the
    /// refresh without postponing it.
    /// </summary>
    public void RequestRefresh()
    {
        lock (_state)
        {
            if (!_started || _disposed || _requested)
                return;
            _requested = true;
            _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The returned task ends when this request is served; it never fails.</summary>
    public Task RefreshAsync()
    {
        lock (_state)
        {
            if (_disposed)
                return Task.CompletedTask;
            if (_busy)
            {
                _again = true;
                return _running;
            }
            _busy = true;
            return _running = Task.Run(RefreshLoopAsync);
        }
    }

    /// <summary>Runs a query or a "mark as read" off the calling thread. Default when the program is closing.</summary>
    public async Task<T?> RunAsync<T>(Func<NotificationService, T> work)
    {
        // Task.Run first: an uncontended gate would otherwise let the work run on the caller, the UI thread.
        return await Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return _disposed ? default : work(_service);
            }
            finally
            {
                _gate.Release();
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Waits for current work to finish and holds off new work, for replacing the database file.</summary>
    public IDisposable Pause()
    {
        _gate.Wait();
        return new Releaser(_gate);
    }

    /// <summary>Records an unexpected failure in the background and updates the counter.</summary>
    public void ReportFailure(string operation, Exception ex, bool unhandled = false)
    {
        if (_disposed || (!unhandled && !NotificationRules.IsUnexpectedFailure(ex)))
            return;
        _ = ReportAsync(operation, ex.Message);
    }

    private async Task ReportAsync(string operation, string message)
    {
        await RunAsync(service =>
        {
            service.ReportFailure(operation, message);
            return true;
        }).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    private async Task RefreshLoopAsync()
    {
        while (true)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            NotificationSnapshot? snapshot = null;
            try
            {
                if (!_disposed)
                {
                    _refresh();
                    if (_userId() is { Length: > 0 } user)
                        snapshot = _service.GetSnapshot(user);
                }
            }
            catch (Exception ex)
            {
                // A busy or restored database: the next period tries again. Notifications must never stop the program.
                System.Diagnostics.Trace.TraceWarning("Notification refresh failed: " + ex.Message);
            }
            finally
            {
                _gate.Release();
            }

            if (snapshot is not null && !_disposed)
            {
                try { Changed?.Invoke(snapshot); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Notification listener failed: " + ex.Message); }
            }

            lock (_state)
            {
                if (!_again || _disposed)
                {
                    _busy = false;
                    _again = false;
                    return;
                }
                _again = false;
            }
        }
    }

    public void Dispose()
    {
        lock (_state)
        {
            if (_disposed)
                return;
            _disposed = true;
            _timer.Dispose();
            _debounceTimer.Dispose();
        }
        // Let the work in progress finish, so nothing touches the database after this returns.
        if (_gate.Wait(TimeSpan.FromSeconds(5)))
            _gate.Release();
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
