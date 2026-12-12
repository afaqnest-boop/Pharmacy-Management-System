using System.Net.NetworkInformation;

namespace Pharmacy.Sync;

public sealed class ConnectivityMonitor : IDisposable
{
    private bool _disposed;
    private bool _lastKnownOnline;

    public event Action<bool>? NetworkStatusChanged;

    public bool IsNetworkAvailable => NetworkInterface.GetIsNetworkAvailable();

    public ConnectivityMonitor()
    {
        _lastKnownOnline = IsNetworkAvailable;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (_disposed) return;
        var isOnline = e.IsAvailable;
        if (isOnline != _lastKnownOnline)
        {
            _lastKnownOnline = isOnline;
            NetworkStatusChanged?.Invoke(isOnline);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
    }
}
