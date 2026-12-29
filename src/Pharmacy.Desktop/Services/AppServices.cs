using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;
using Pharmacy.Sync;

namespace Pharmacy.Desktop.Services;

public sealed class AppServices : IDisposable
{
    public SqliteConnectionFactory ConnectionFactory { get; }
    public SqliteUnitOfWork UnitOfWork { get; }
    public DatabaseInitializer Initializer { get; }
    public DatabaseBackupService BackupService { get; }

    public UserRepository Users { get; }
    public UserActivityRepository UserActivity { get; }
    public SettingsRepository Settings { get; }
    public SupplierRepository Suppliers { get; }
    public MedicineRepository Medicines { get; }
    public MedicineUnitRepository MedicineUnits { get; }
    public MedicineRegistrationService MedicineRegistration { get; }
    public InventoryCountRepository InventoryCounts { get; }
    public PurchaseRepository Purchases { get; }
    public PurchaseReceivingService PurchaseReceiving { get; }
    public SupplierAccountService SupplierAccounts { get; }
    public CustomerRepository Customers { get; }
    public CustomerAccountService CustomerAccounts { get; }
    public SalesRepository Sales { get; }
    public SalesCheckoutService SalesCheckout { get; }
    public ReportRepository Reports { get; }
    public PartyStatementRepository PartyStatements { get; }
    public ReturnsLogRepository ReturnsLog { get; }
    public CashboxRepository CashboxRepo { get; }
    public AccountingReportRepository AccountingReports { get; }
    public CashboxService Cashbox { get; }
    public FinancialAccountService FinancialAccounts { get; }
    public FinancialTransferService FinancialTransfers { get; }
    public CashierShiftService CashierShifts { get; }
    public SyncRepository SyncRepo { get; }

    public ConnectivityMonitor Connectivity { get; }
    public HttpSyncTransport SyncTransport { get; }
    public SyncCoordinator SyncCoordinator { get; }
    public NotificationMonitor Notifications { get; }
    public DesktopNotifier DesktopAlerts { get; }
    public GlobalSearchService Search { get; }

    public User? CurrentUser { get; set; }

    public string RequireUserId()
    {
        var id = CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("يجب تسجيل الدخول قبل تنفيذ العملية.");
        return id;
    }

    /// <summary>
    /// Screen access through <see cref="AccessPolicy"/>: tab and role on the signed-in user, and for
    /// role-restricted screens the same check again on the stored user.
    /// </summary>
    public bool CanOpenScreen(string navKey)
    {
        if (!AccessPolicy.CanOpen(CurrentUser, navKey))
            return false;
        return !AccessPolicy.RuleFor(navKey).RequiresDatabaseCheck || Users.CanOpenScreen(CurrentUser!.Id, navKey);
    }

    public void RequireScreen(string navKey)
    {
        if (!CanOpenScreen(navKey))
            throw new UnauthorizedAccessException(AccessPolicy.DeniedMessage);
    }

    public PharmacySettings CurrentSettings { get; private set; }
    public Printing.PrintContext PrintContext => new(CurrentSettings, CurrentUser?.FullName);

    /// <summary>True when running on pharmacy-demo.db (launched with --demo).</summary>
    public bool IsDemo => ConnectionFactory.IsDemoDatabase;

    public AppServices(string? databasePath = null)
    {
        var dbPath = databasePath ?? SqliteConnectionFactory.GetDefaultDatabasePath();
        ConnectionFactory = new SqliteConnectionFactory(dbPath);
        UnitOfWork = new SqliteUnitOfWork(ConnectionFactory);
        Initializer = new DatabaseInitializer(ConnectionFactory);
        BackupService = new DatabaseBackupService(ConnectionFactory);

        // Zero-config first-run bootstrap + optional bundled cloud.config.json next to executable
        var bundledCloudConfig = Path.Combine(AppContext.BaseDirectory, "cloud.config.json");
        Initializer.Initialize(bundledCloudConfig);

        Users = new UserRepository(ConnectionFactory, UnitOfWork);
        UserActivity = new UserActivityRepository(ConnectionFactory);
        Settings = new SettingsRepository(ConnectionFactory, UnitOfWork);
        Suppliers = new SupplierRepository(ConnectionFactory, UnitOfWork);
        Medicines = new MedicineRepository(ConnectionFactory, UnitOfWork);
        MedicineUnits = new MedicineUnitRepository(ConnectionFactory, UnitOfWork);
        MedicineRegistration = new MedicineRegistrationService(Medicines);
        InventoryCounts = new InventoryCountRepository(ConnectionFactory, UnitOfWork);
        Purchases = new PurchaseRepository(ConnectionFactory, UnitOfWork);
        PurchaseReceiving = new PurchaseReceivingService(Purchases);
        SupplierAccounts = new SupplierAccountService(Suppliers, Purchases);
        Customers = new CustomerRepository(ConnectionFactory, UnitOfWork);
        Sales = new SalesRepository(ConnectionFactory, UnitOfWork);
        SalesCheckout = new SalesCheckoutService(Sales);
        CustomerAccounts = new CustomerAccountService(Customers, Sales);
        Reports = new ReportRepository(ConnectionFactory);
        PartyStatements = new PartyStatementRepository(ConnectionFactory);
        ReturnsLog = new ReturnsLogRepository(ConnectionFactory);
        CashboxRepo = new CashboxRepository(ConnectionFactory, UnitOfWork);
        AccountingReports = new AccountingReportRepository(ConnectionFactory);
        Cashbox = new CashboxService(CashboxRepo, AccountingReports);
        FinancialAccounts = new FinancialAccountService(new FinancialAccountRepository(ConnectionFactory, UnitOfWork), AccountingReports);
        FinancialTransfers = new FinancialTransferService(new FinancialTransferRepository(ConnectionFactory, UnitOfWork));
        CashierShifts = new CashierShiftService(new CashierShiftRepository(ConnectionFactory, UnitOfWork));
        SyncRepo = new SyncRepository(ConnectionFactory, UnitOfWork);

        CurrentSettings = Settings.GetSettings();

        // Silent automatic daily backup (14-day retention)
        try
        {
            var backupDir = ConnectionFactory.AutoBackupDirectory;
            var backedUpDate = BackupService.RunAutoDailyBackupIfDue(backupDir, CurrentSettings.LastAutoBackupDate);
            if (!string.IsNullOrEmpty(backedUpDate))
            {
                Settings.UpdateLastAutoBackupDate(backedUpDate);
                CurrentSettings.LastAutoBackupDate = backedUpDate;
            }
        }
        catch
        {
            // Never interrupt app startup if backup folder is temporarily unavailable
        }

        Connectivity = new ConnectivityMonitor();
        SyncTransport = new HttpSyncTransport(Settings);
        SyncCoordinator = new SyncCoordinator(SyncRepo, Settings, SyncTransport, Connectivity);
        // Idle until the main window starts it.
        Notifications = new NotificationMonitor(new NotificationService(ConnectionFactory), () => CurrentUser?.Id);
        Search = new GlobalSearchService(ConnectionFactory, SearchCatalog.All);
        // Every business operation goes through this unit of work, so none can be forgotten.
        UnitOfWork.Committed += Notifications.RequestRefresh;
        // Silent until Program attaches the Windows platform.
        DesktopAlerts = new DesktopNotifier(Notifications, ShellPreferences.GetDesktopAlerts);
    }

    /// <summary>Activity entry for the signed-in user; without one there is nobody to attribute it to, so nothing is written.</summary>
    public void LogActivity(string action, string details)
    {
        if (CurrentUser is { } user)
            UserActivity.Log(user.Id, action, details);
    }

    public void LogExport(string listName, int rowCount) =>
        LogActivity(UserActivityActions.DataExported, $"{listName} — عدد الصفوف: {rowCount}");

    public void LogReprint(string invoiceNumber, bool printed) =>
        LogActivity(UserActivityActions.ReceiptReprinted, $"فاتورة {invoiceNumber} — {(printed ? "أُرسلت إلى الطابعة" : "فُتحت المعاينة")}");

    public void LogLogout(bool programClosed) =>
        LogActivity(UserActivityActions.Logout, programClosed ? "إغلاق البرنامج" : "تسجيل خروج");

    public void RefreshSettings()
    {
        CurrentSettings = Settings.GetSettings();
    }

    public void Dispose()
    {
        UnitOfWork.Committed -= Notifications.RequestRefresh;
        DesktopAlerts.Dispose();
        Notifications.Dispose();
        SyncCoordinator.Dispose();
        SyncTransport.Dispose();
        Connectivity.Dispose();
    }
}
