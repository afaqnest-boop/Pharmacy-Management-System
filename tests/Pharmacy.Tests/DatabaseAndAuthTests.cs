using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Database;
using Pharmacy.Data.Demo;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class TestDatabaseFixture : IDisposable
{
    private readonly bool _deleteOnDispose;

    public string DbPath { get; }
    public SqliteConnectionFactory Factory { get; }
    public SqliteUnitOfWork UnitOfWork { get; }
    public DatabaseInitializer Initializer { get; }
    public UserRepository Users { get; }
    public SettingsRepository Settings { get; }
    public SupplierRepository Suppliers { get; }
    public MedicineRepository Medicines { get; }
    public PurchaseRepository Purchases { get; }
    public CustomerRepository Customers { get; }
    public SalesRepository Sales { get; }
    public ReportRepository Reports { get; }
    public PartyStatementRepository PartyStatements { get; }
    public ReturnsLogRepository ReturnsLog { get; }
    public SyncRepository SyncRepo { get; }
    public User Admin { get; }

    public TestDatabaseFixture(string? databasePath = null, bool deleteOnDispose = true)
    {
        _deleteOnDispose = deleteOnDispose;
        DbPath = databasePath ?? Path.Combine(Path.GetTempPath(), $"pharmacy_test_{Guid.NewGuid():N}.db");
        Factory = new SqliteConnectionFactory(DbPath);
        UnitOfWork = new SqliteUnitOfWork(Factory);
        Initializer = new DatabaseInitializer(Factory);
        Initializer.Initialize();

        Users = new UserRepository(Factory, UnitOfWork);
        Settings = new SettingsRepository(Factory, UnitOfWork);
        Suppliers = new SupplierRepository(Factory, UnitOfWork);
        Medicines = new MedicineRepository(Factory, UnitOfWork);
        Purchases = new PurchaseRepository(Factory, UnitOfWork);
        Customers = new CustomerRepository(Factory, UnitOfWork);
        Sales = new SalesRepository(Factory, UnitOfWork);
        Reports = new ReportRepository(Factory);
        PartyStatements = new PartyStatementRepository(Factory);
        ReturnsLog = new ReturnsLogRepository(Factory);
        SyncRepo = new SyncRepository(Factory, UnitOfWork);
        Admin = Users.Authenticate("admin", "1234")
            ?? throw new InvalidOperationException("المستخدم التجريبي admin غير موجود.");
    }

    public Medicine SaveMedicine(Medicine medicine) => Medicines.Save(medicine, Admin.Id);

    public MedicineBatch AdjustBatch(
        string medicineId,
        string batchNumber,
        string expiryDateYyyyMmDd,
        int quantityDelta,
        long unitCostMinor,
        string movementType,
        string? notes = null) =>
        Medicines.AddOrAdjustBatch(
            medicineId, batchNumber, expiryDateYyyyMmDd, quantityDelta, unitCostMinor, movementType, notes, Admin.Id);

    public Supplier SaveSupplier(Supplier supplier) => Suppliers.Save(supplier, Admin.Id);

    public Customer SaveCustomer(Customer customer) => Customers.Save(customer, Admin.Id);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (!_deleteOnDispose) return;
        TryDelete(DbPath);
        TryDelete(DbPath + "-wal");
        TryDelete(DbPath + "-shm");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

public sealed class DatabaseAndAuthTests
{
    [Fact]
    public void Initialize_IsIdempotent_AndSeedsDefaultAdminAndSyncState()
    {
        using var fx = new TestDatabaseFixture();

        // Calling Initialize a second time must not fail or duplicate users
        fx.Initializer.Initialize();

        var admin = fx.Users.Authenticate("admin", "1234");
        Assert.NotNull(admin);
        Assert.Equal("Admin", admin.Role);

        var wrong = fx.Users.Authenticate("admin", "wrong-pass");
        Assert.Null(wrong);

        var syncState = fx.Settings.GetSyncState();
        Assert.False(string.IsNullOrWhiteSpace(syncState.PharmacyId));
        Assert.False(string.IsNullOrWhiteSpace(syncState.DeviceId));
        Assert.Equal("D01", syncState.DeviceCode);
    }

    [Fact]
    public void PairingToken_AppliesCloudConfig_AndEncryptsSecret()
    {
        using var fx = new TestDatabaseFixture();

        var payload = JsonSerializer.Serialize(new
        {
            cloudBaseUrl = "https://cloud.pharmacy.test",
            cloudApiToken = "secret-device-token-123",
            pharmacyId = "11111111-1111-1111-1111-111111111111",
            deviceCode = "BR2"
        });
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));

        var ok = fx.Settings.TryApplyPairingToken(token, out var err);
        Assert.True(ok, err);

        var settings = fx.Settings.GetSettings();
        Assert.Equal("https://cloud.pharmacy.test", settings.CloudBaseUrl);
        Assert.Equal("secret-device-token-123", settings.CloudApiToken);
        Assert.True(settings.SyncEnabled);

        var syncState = fx.Settings.GetSyncState();
        Assert.Equal("11111111-1111-1111-1111-111111111111", syncState.PharmacyId);
        Assert.Equal("BR2", syncState.DeviceCode);
    }

    [Fact]
    public void BackupAndRestore_PreservesDataSafely()
    {
        using var fx = new TestDatabaseFixture();
        var backupPath = Path.Combine(Path.GetTempPath(), $"pharmacy_bak_{Guid.NewGuid():N}.db");

        try
        {
            fx.SaveMedicine(new Pharmacy.Core.Entities.Medicine
            {
                ArabicName = "باراسيتامول 500",
                Barcode = "622100000001",
                SalePriceMinor = 2500
            });

            var backupSvc = new DatabaseBackupService(fx.Factory);
            backupSvc.CreateBackup(backupPath);
            Assert.True(File.Exists(backupPath));

            // Add another medicine after backup, then restore
            fx.SaveMedicine(new Pharmacy.Core.Entities.Medicine
            {
                ArabicName = "دواء بعد النسخ",
                SalePriceMinor = 1000
            });
            Assert.Equal(2, fx.Medicines.Search().Count);

            backupSvc.RestoreBackup(backupPath);
            var restored = fx.Medicines.Search();
            Assert.Single(restored);
            Assert.Equal("باراسيتامول 500", restored[0].ArabicName);
        }
        finally
        {
            try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
        }
    }

    [Fact]
    public void DemoSeed_RefusesLivePharmacyDatabase()
    {
        var live = SqliteConnectionFactory.GetDefaultDatabasePath();
        var existed = File.Exists(live);
        var length = existed ? new FileInfo(live).Length : -1L;
        var stamp = existed ? File.GetLastWriteTimeUtc(live) : DateTime.MinValue;

        Assert.Throws<InvalidOperationException>(() => DemoSeedService.Run(live));

        Assert.Equal(existed, File.Exists(live));
        if (existed)
        {
            Assert.Equal(length, new FileInfo(live).Length);
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(live));
        }
    }
}
