using Pharmacy.Core.Common;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Sync;

public sealed class SyncCoordinator : IDisposable
{
    private const int BatchSize = 50;
    private static readonly int[] BackoffSeconds = [5, 15, 45, 120, 300];

    private readonly SyncRepository _syncRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ISyncTransport _transport;
    private readonly ConnectivityMonitor? _connectivityMonitor;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly System.Threading.Timer _periodicTimer;
    private System.Threading.Timer? _debounceTimer;
    private bool _isSyncing;
    private bool _disposed;

    public event Action<SyncStatusSnapshot>? StatusChanged;

    public SyncCoordinator(
        SyncRepository syncRepository,
        SettingsRepository settingsRepository,
        ISyncTransport transport,
        ConnectivityMonitor? connectivityMonitor = null,
        TimeSpan? pollInterval = null)
    {
        _syncRepository = syncRepository;
        _settingsRepository = settingsRepository;
        _transport = transport;
        _connectivityMonitor = connectivityMonitor;

        if (_connectivityMonitor is not null)
        {
            _connectivityMonitor.NetworkStatusChanged += isOnline =>
            {
                PublishStatus();
                if (isOnline && IsAutoSyncEnabled())
                    _ = Task.Run(() => SyncNowAsync());
            };
        }

        var interval = pollInterval ?? TimeSpan.FromSeconds(60);
        _periodicTimer = new System.Threading.Timer(_ =>
        {
            if (IsAutoSyncEnabled())
                _ = Task.Run(() => SyncNowAsync());
        }, null, interval, interval);
    }

    public SyncStatusSnapshot GetCurrentStatus()
    {
        var (pending, deadLetter, _) = _syncRepository.GetOutboxCounts();
        var state = _settingsRepository.GetSyncState();
        var isOnline = _connectivityMonitor?.IsNetworkAvailable ?? true;

        return new SyncStatusSnapshot
        {
            IsOnline = isOnline,
            IsCloudConfigured = _transport.IsConfigured,
            IsSyncing = _isSyncing,
            PendingCount = pending,
            DeadLetterCount = deadLetter,
            LastSuccessfulSyncAtUtc = state.LastSuccessfulSyncAtUtc,
            LastError = state.LastSyncError
        };
    }

    /// <summary>
    /// Called after local transactions commit to update UI pending counter immediately
    /// and schedule a debounced background push when online.
    /// </summary>
    public void NotifyLocalChange()
    {
        PublishStatus();
        if (_disposed || !IsAutoSyncEnabled()) return;

        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(_ => _ = Task.Run(() => SyncNowAsync()), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    public async Task<SyncStatusSnapshot> SyncNowAsync(CancellationToken ct = default)
    {
        if (_disposed) return GetCurrentStatus();
        if (!await _syncLock.WaitAsync(0, ct).ConfigureAwait(false))
            return GetCurrentStatus();

        try
        {
            _isSyncing = true;
            PublishStatus();

            if (!_transport.IsConfigured)
            {
                _syncRepository.RecordSyncError("لم يتم إعداد المزامنة. أدخل رابط HTTPS ومفتاح الأمان ثم احفظ الإعدادات.");
                return GetCurrentStatus();
            }

            if (_connectivityMonitor is not null && !_connectivityMonitor.IsNetworkAvailable)
            {
                _syncRepository.RecordSyncError("لا يتوفر اتصال بالإنترنت. ستُرفع العمليات تلقائياً عند عودة الاتصال.");
                return GetCurrentStatus();
            }

            var healthy = await _transport.CheckHealthAsync(ct).ConfigureAwait(false);
            if (!healthy)
            {
                _syncRepository.RecordSyncError("تعذر الوصول إلى الخادم السحابي. تحقق من الرابط أو الشبكة ثم أعد المحاولة.");
                return GetCurrentStatus();
            }

            // 1. Push all due pending batches sequentially
            var state = _settingsRepository.GetSyncState();
            while (!ct.IsCancellationRequested)
            {
                var nowIso = UtcClock.NowIso();
                var batch = _syncRepository.GetPendingBatch(BatchSize, nowIso);
                if (batch.Count == 0)
                    break;

                var request = new SyncPushRequest
                {
                    PharmacyId = state.PharmacyId,
                    DeviceId = state.DeviceId,
                    DeviceCode = state.DeviceCode,
                    Events = batch.Select(x => new SyncEnvelope
                    {
                        EventId = x.EventId,
                        SeqNo = x.SeqNo,
                        AggregateType = x.AggregateType,
                        AggregateId = x.AggregateId,
                        Operation = x.Operation,
                        SchemaVersion = x.SchemaVersion,
                        CreatedAtUtc = x.CreatedAtUtc,
                        PayloadJson = x.PayloadJson
                    }).ToList()
                };

                try
                {
                    var response = await _transport.PushBatchAsync(request, ct).ConfigureAwait(false);
                    var appliedIds = new List<string>();
                    long maxSeqApplied = 0;
                    var batchByEventId = batch.ToDictionary(b => b.EventId, StringComparer.Ordinal);

                    foreach (var result in response.Results)
                    {
                        if (!batchByEventId.TryGetValue(result.EventId, out var item))
                            continue;

                        if (result.Outcome is SyncEventOutcome.Applied or SyncEventOutcome.AlreadyApplied)
                        {
                            appliedIds.Add(result.EventId);
                            if (item.SeqNo > maxSeqApplied)
                                maxSeqApplied = item.SeqNo;
                        }
                        else if (result.Outcome == SyncEventOutcome.Rejected)
                        {
                            _syncRepository.MarkEventDeadLetter(
                                result.EventId,
                                result.ErrorMessage ?? "تم رفض الحدث من الخادم السحابي.");
                        }
                    }

                    if (appliedIds.Count > 0)
                    {
                        _syncRepository.MarkEventsApplied(appliedIds, maxSeqApplied, UtcClock.NowIso());
                    }

                    // If fewer than BatchSize events were returned, we are caught up for now
                    if (batch.Count < BatchSize)
                        break;
                }
                catch (Exception ex)
                {
                    // Transient network or 5xx error -> apply capped exponential backoff with jitter
                    foreach (var item in batch)
                    {
                        var delay = ComputeBackoffDelay(item.RetryCount);
                        var nextAttempt = UtcClock.ToIso(DateTime.UtcNow.Add(delay));
                        _syncRepository.MarkEventRetry(item.EventId, ex.Message, nextAttempt);
                    }
                    break;
                }
            }

            // 2. Pull optional remote deltas from Phase 2 cloud
            try
            {
                state = _settingsRepository.GetSyncState();
                var cursor = state.LastPulledCursor;
                for (var page = 0; page < 10 && !ct.IsCancellationRequested; page++)
                {
                    var pullResp = await _transport.PullDeltasAsync(state.PharmacyId, state.DeviceId, cursor, ct).ConfigureAwait(false);
                    if (pullResp.Events.Count > 0 || !string.IsNullOrWhiteSpace(pullResp.NextCursor))
                    {
                        _syncRepository.ApplyPulledEvents(pullResp.Events, pullResp.NextCursor);
                    }

                    if (!pullResp.HasMore || string.IsNullOrWhiteSpace(pullResp.NextCursor) || pullResp.NextCursor == cursor)
                        break;

                    cursor = pullResp.NextCursor;
                }
            }
            catch (Exception ex)
            {
                _syncRepository.RecordSyncError(ex.Message);
            }

            // 3. Periodically prune synced events older than 30 days
            _syncRepository.PruneOldSyncedEvents(30);
        }
        finally
        {
            _isSyncing = false;
            _syncLock.Release();
            PublishStatus();
        }

        return GetCurrentStatus();
    }

    private bool IsAutoSyncEnabled()
    {
        try
        {
            return _settingsRepository.GetSettings().SyncEnabled && _transport.IsConfigured;
        }
        catch
        {
            return false;
        }
    }

    private static TimeSpan ComputeBackoffDelay(int retryCount)
    {
        var idx = Math.Clamp(retryCount, 0, BackoffSeconds.Length - 1);
        var baseSeconds = BackoffSeconds[idx];
        var jitterMs = Random.Shared.Next(250, 1500);
        return TimeSpan.FromSeconds(baseSeconds) + TimeSpan.FromMilliseconds(jitterMs);
    }

    private void PublishStatus()
    {
        StatusChanged?.Invoke(GetCurrentStatus());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _periodicTimer.Dispose();
        _debounceTimer?.Dispose();
        _syncLock.Dispose();
    }
}
