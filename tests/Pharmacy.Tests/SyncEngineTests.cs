using System.Text.Json;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Sync;
using Xunit;

namespace Pharmacy.Tests;

public sealed class SyncEngineTests
{
    private sealed class FakeSyncTransport : ISyncTransport
    {
        public bool IsConfigured { get; set; } = true;
        public bool IsHealthy { get; set; } = true;
        public Func<SyncPushRequest, SyncPushResponse>? PushHandler { get; set; }
        public Func<string?, SyncPullResponse>? PullHandler { get; set; }
        public List<SyncPushRequest> CapturedPushes { get; } = [];

        public Task<bool> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(IsHealthy);

        public Task<SyncPushResponse> PushBatchAsync(SyncPushRequest request, CancellationToken ct = default)
        {
            CapturedPushes.Add(request);
            if (PushHandler is not null)
                return Task.FromResult(PushHandler(request));

            return Task.FromResult(new SyncPushResponse
            {
                ServerTimeUtc = UtcClock.NowIso(),
                Results = request.Events.Select(e => new SyncEventResult
                {
                    EventId = e.EventId,
                    Outcome = SyncEventOutcome.Applied
                }).ToList()
            });
        }

        public Task<SyncPullResponse> PullDeltasAsync(string pharmacyId, string deviceId, string? cursor, CancellationToken ct = default)
        {
            if (PullHandler is not null)
                return Task.FromResult(PullHandler(cursor));

            return Task.FromResult(new SyncPullResponse { Events = [], HasMore = false });
        }
    }

    [Fact]
    public async Task SyncCoordinator_FlushesPendingOutbox_AndIsolatesDeadLetters()
    {
        using var fx = new TestDatabaseFixture();

        // Create 3 local offline mutations
        var m1 = fx.SaveMedicine(new Medicine { ArabicName = "دواء 1", SalePriceMinor = 1000 });
        var m2 = fx.SaveMedicine(new Medicine { ArabicName = "دواء 2", SalePriceMinor = 2000 });
        var m3 = fx.SaveMedicine(new Medicine { ArabicName = "دواء 3", SalePriceMinor = 3000 });

        Assert.Equal(6, fx.SyncRepo.GetOutboxCounts().PendingCount);

        var transport = new FakeSyncTransport
        {
            PushHandler = req => new SyncPushResponse
            {
                Results = req.Events.Select((ev, index) => new SyncEventResult
                {
                    EventId = ev.EventId,
                    Outcome = index == 1
                        ? SyncEventOutcome.Rejected
                        : index == 2
                            ? SyncEventOutcome.AlreadyApplied
                            : SyncEventOutcome.Applied,
                    ErrorMessage = index == 1 ? "Invalid payload" : null
                }).ToList()
            }
        };

        using var coordinator = new SyncCoordinator(fx.SyncRepo, fx.Settings, transport, connectivityMonitor: null, pollInterval: TimeSpan.FromHours(1));
        var status = await coordinator.SyncNowAsync();

        Assert.Single(transport.CapturedPushes);
        Assert.Equal(0, status.PendingCount);
        Assert.Equal(1, status.DeadLetterCount);

        var (pending, dead, synced) = fx.SyncRepo.GetOutboxCounts();
        Assert.Equal(0, pending);
        Assert.Equal(1, dead);
        Assert.Equal(5, synced);

        // Retry dead letters with now-succeeding server
        fx.SyncRepo.RetryAllDeadLetters();
        transport.PushHandler = null; // default all Applied
        status = await coordinator.SyncNowAsync();
        Assert.Equal(0, status.PendingCount);
        Assert.Equal(0, status.DeadLetterCount);
        Assert.Equal(6, fx.SyncRepo.GetOutboxCounts().SyncedCount);
    }

    [Fact]
    public async Task SyncCoordinator_PullsRemoteCatalogDeltas_WithoutReQueuingOutbox()
    {
        using var fx = new TestDatabaseFixture();
        var remoteMed = new Medicine
        {
            Id = Guid.NewGuid().ToString("D"),
            ArabicName = "دواء مضاف من تطبيق الويب",
            Barcode = "999888777",
            SalePriceMinor = 4500,
            RowVersion = 2,
            CreatedAtUtc = UtcClock.NowIso(),
            UpdatedAtUtc = UtcClock.NowIso()
        };

        var transport = new FakeSyncTransport
        {
            PullHandler = _ => new SyncPullResponse
            {
                NextCursor = "cursor-101",
                HasMore = false,
                Events =
                [
                    new SyncPullEvent
                    {
                        EventId = Guid.NewGuid().ToString("D"),
                        AggregateType = SyncAggregateTypes.Medicine,
                        AggregateId = remoteMed.Id,
                        Operation = SyncOperations.Upsert,
                        PayloadJson = JsonSerializer.Serialize(remoteMed),
                        UpdatedAtUtc = remoteMed.UpdatedAtUtc
                    }
                ]
            }
        };

        using var coordinator = new SyncCoordinator(fx.SyncRepo, fx.Settings, transport, connectivityMonitor: null, pollInterval: TimeSpan.FromHours(1));
        await coordinator.SyncNowAsync();

        var found = fx.Medicines.FindByBarcode("999888777");
        Assert.NotNull(found);
        Assert.Equal("دواء مضاف من تطبيق الويب", found.ArabicName);

        // Crucially: pulled events must NOT re-enter local SyncOutbox (prevents infinite echo loops)
        Assert.Equal(0, fx.SyncRepo.GetOutboxCounts().PendingCount);
        Assert.Equal("cursor-101", fx.Settings.GetSyncState().LastPulledCursor);
    }

    [Fact]
    public async Task SyncCoordinator_TransientNetworkError_SchedulesBackoffRetry()
    {
        using var fx = new TestDatabaseFixture();
        fx.SaveMedicine(new Medicine { ArabicName = "دواء اختبار الشبكة", SalePriceMinor = 1500 });

        var transport = new FakeSyncTransport
        {
            PushHandler = _ => throw new HttpRequestException("503 Service Unavailable")
        };

        using var coordinator = new SyncCoordinator(fx.SyncRepo, fx.Settings, transport, connectivityMonitor: null, pollInterval: TimeSpan.FromHours(1));
        var status = await coordinator.SyncNowAsync();

        Assert.Equal(2, status.PendingCount);
        Assert.Equal(0, status.DeadLetterCount);

        var items = fx.SyncRepo.GetRecentOutboxItems(10);
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Equal(1, item.RetryCount));
        Assert.False(string.IsNullOrWhiteSpace(items[0].NextAttemptAtUtc));
        Assert.Contains("503", items[0].LastError);
    }
}
