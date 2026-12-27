using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Sync;
using Xunit;

namespace Pharmacy.Tests;

/// <summary>
/// Thin gap-fillers for diagnose sequences not already asserted elsewhere.
/// Uses temp DB only (TestDatabaseFixture) — never LocalAppData live DB.
/// </summary>
public sealed class LogicalSequenceCoverageTests
{
    [Fact]
    public void Seq1_DiscountWithoutReason_IsRejected_AndReasonPersistsWhenProvided()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "خصم اختباري",
            Barcode = "SEQ1-DISC",
            SalePriceMinor = 10000,
            DefaultPurchasePriceMinor = 5000
        });
        fx.AdjustBatch(
            med.Id, "L1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            5, 5000, StockMovementTypes.Adjustment);

        Assert.ThrowsAny<Exception>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            DiscountMinor = 500,
            DiscountReason = "   ",
            PaidAmountMinor = 9500,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 10000 }]
        }));

        Assert.Equal(5, fx.Medicines.GetBatchesForMedicine(med.Id).Sum(b => b.QuantityRemaining));

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            DiscountMinor = 500,
            DiscountReason = "خصم موظف",
            PaidAmountMinor = 9500,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 10000 }]
        });
        Assert.Equal("خصم موظف", sale.DiscountReason);
        Assert.Equal(4, fx.Medicines.GetBatchesForMedicine(med.Id).Sum(b => b.QuantityRemaining));
    }

    [Fact]
    public void Seq8_CashierDefaults_ExcludeSettingsAndUsers_IncludeInventoryCount()
    {
        var cashierTabs = AppNavKeys.CashierDefaults;
        Assert.Contains(AppNavKeys.Pos, cashierTabs);
        Assert.Contains(AppNavKeys.QuickReturn, cashierTabs);
        Assert.Contains(AppNavKeys.DebtCollection, cashierTabs);
        Assert.Contains(AppNavKeys.Inventory, cashierTabs);
        Assert.Contains(AppNavKeys.InventoryCount, cashierTabs);
        Assert.DoesNotContain(AppNavKeys.Settings, cashierTabs);
        Assert.DoesNotContain(AppNavKeys.Users, cashierTabs);
        Assert.DoesNotContain(AppNavKeys.Reports, cashierTabs);
        Assert.DoesNotContain(AppNavKeys.PurchaseReturn, cashierTabs);
        Assert.Contains(AppNavKeys.PurchaseReturn, AppNavKeys.AdminDefaults);
    }

    [Fact]
    public async Task Seq9_SyncReject_DoesNotCorruptLocalSaleOrStock()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "مزامنة بيع",
            Barcode = "SEQ9-SALE",
            SalePriceMinor = 2000,
            DefaultPurchasePriceMinor = 1000
        });
        fx.AdjustBatch(
            med.Id, "S9", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            10, 1000, StockMovementTypes.Adjustment);

        // Full cash pay: 2 × 2000 = 4000 (underpay would require a customer and is not this scenario).
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = 4000,
            PaymentMethod = PaymentMethods.Cash,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 2000 }]
        });
        Assert.Equal(8, fx.Medicines.GetBatchesForMedicine(med.Id).Sum(b => b.QuantityRemaining));
        var pendingBefore = fx.SyncRepo.GetOutboxCounts().PendingCount;
        Assert.True(pendingBefore >= 1);

        var transport = new LogicalFakeTransport
        {
            PushHandler = req => new SyncPushResponse
            {
                Results = req.Events.Select(e => new SyncEventResult
                {
                    EventId = e.EventId,
                    Outcome = SyncEventOutcome.Rejected,
                    ErrorMessage = "forced reject"
                }).ToList()
            }
        };

        using var coordinator = new SyncCoordinator(
            fx.SyncRepo, fx.Settings, transport, connectivityMonitor: null, pollInterval: TimeSpan.FromHours(1));
        await coordinator.SyncNowAsync();

        Assert.NotNull(fx.Sales.GetById(sale.Id));
        Assert.Equal(8, fx.Medicines.GetBatchesForMedicine(med.Id).Sum(b => b.QuantityRemaining));
        Assert.True(fx.SyncRepo.GetOutboxCounts().DeadLetterCount >= 1);
    }

    [Fact]
    public void Seq10b_DemoAutoBackups_GoToBackupsDemo_WhileLiveStaysInBackups()
    {
        var live = SqliteConnectionFactory.GetDefaultDatabasePath();
        var demo = SqliteConnectionFactory.GetDemoDatabasePath();
        Assert.EndsWith("pharmacy.db", live, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("pharmacy-demo.db", demo, StringComparison.OrdinalIgnoreCase);

        Assert.True(SqliteConnectionFactory.IsDemoDatabasePath(demo));
        Assert.False(SqliteConnectionFactory.IsDemoDatabasePath(live));
        Assert.False(SqliteConnectionFactory.IsDemoDatabasePath(null));

        var liveBackups = SqliteConnectionFactory.GetDefaultBackupDirectory();
        var demoBackups = SqliteConnectionFactory.GetDemoBackupDirectory();
        Assert.Equal(Path.Combine(liveBackups, "Demo"), demoBackups);

        using var fx = new TestDatabaseFixture();
        Assert.False(fx.Factory.IsDemoDatabase);
        // Any other database keeps its copies beside itself, so it can never prune the live backups.
        Assert.Equal(Path.GetFullPath(fx.DbPath) + ".backups", fx.Factory.AutoBackupDirectory);

        // Path-only check: constructing the factory does not open or create the live database file.
        var liveFactory = new SqliteConnectionFactory(live);
        Assert.True(SqliteConnectionFactory.IsLiveDatabasePath(live.ToUpperInvariant()));
        Assert.Equal(liveBackups, liveFactory.AutoBackupDirectory);

        // Path-only check: constructing the factory does not open or create the demo database file.
        var demoFactory = new SqliteConnectionFactory(demo);
        Assert.True(demoFactory.IsDemoDatabase);
        Assert.Equal(demoBackups, demoFactory.AutoBackupDirectory);
    }

    [Fact]
    public void Seq10_BackupPath_IsSeparateFromLivePharmacyDb()
    {
        var live = SqliteConnectionFactory.GetDefaultDatabasePath();
        var backupDir = SqliteConnectionFactory.GetDefaultBackupDirectory();
        Assert.False(string.Equals(live, backupDir, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Backups", backupDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("pharmacy.db", live, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.DirectorySeparatorChar + "Backups" + Path.DirectorySeparatorChar, live);

        using var fx = new TestDatabaseFixture();
        var dest = Path.Combine(Path.GetTempPath(), $"seq10_bak_{Guid.NewGuid():N}.db");
        try
        {
            new DatabaseBackupService(fx.Factory).CreateBackup(dest);
            Assert.True(File.Exists(dest));
            Assert.False(string.Equals(Path.GetFullPath(dest), Path.GetFullPath(live), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch { /* ignore */ }
        }
    }

    private sealed class LogicalFakeTransport : ISyncTransport
    {
        public bool IsConfigured { get; set; } = true;
        public Func<SyncPushRequest, SyncPushResponse>? PushHandler { get; set; }

        public Task<bool> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<SyncPushResponse> PushBatchAsync(SyncPushRequest request, CancellationToken ct = default)
        {
            if (PushHandler is not null)
                return Task.FromResult(PushHandler(request));
            return Task.FromResult(new SyncPushResponse
            {
                Results = request.Events.Select(e => new SyncEventResult
                {
                    EventId = e.EventId,
                    Outcome = SyncEventOutcome.Applied
                }).ToList()
            });
        }

        public Task<SyncPullResponse> PullDeltasAsync(string pharmacyId, string deviceId, string? cursor, CancellationToken ct = default) =>
            Task.FromResult(new SyncPullResponse { Events = [], HasMore = false });
    }
}
