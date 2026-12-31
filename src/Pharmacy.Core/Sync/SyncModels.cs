namespace Pharmacy.Core.Sync;

public static class SyncOutboxStatus
{
    public const string Pending = "Pending";
    public const string InFlight = "InFlight";
    public const string Synced = "Synced";
    public const string DeadLetter = "DeadLetter";
}

public static class SyncOperations
{
    public const string Upsert = "Upsert";
    public const string Append = "Append";
    public const string Delete = "Delete";
}

public static class SyncAggregateTypes
{
    public const string Medicine = "Medicine";
    public const string MedicineBatch = "MedicineBatch";
    public const string Supplier = "Supplier";
    public const string SupplierOpeningBalance = "SupplierOpeningBalance";
    public const string Customer = "Customer";
    public const string CustomerOpeningDebt = "CustomerOpeningDebt";
    public const string Sale = "Sale";
    public const string SaleReturn = "SaleReturn";
    public const string QuickSaleReturn = "QuickSaleReturn";
    public const string SalePayment = "SalePayment";
    public const string Purchase = "Purchase";
    public const string PurchaseReturn = "PurchaseReturn";
    public const string PurchasePayment = "PurchasePayment";
    public const string SupplierCreditReceipt = "SupplierCreditReceipt";
    public const string JournalEntry = "JournalEntry";
    public const string FinancialAccount = "FinancialAccount";
    public const string FinancialTransfer = "FinancialTransfer";
    public const string CashVoucher = "CashVoucher";
    public const string CashReconciliation = "CashReconciliation";
    public const string StockMovement = "StockMovement";
    public const string CashierBox = "CashierBox";
    public const string CashierProfile = "CashierProfile";
    public const string CashierShift = "CashierShift";
    public const string CashierFloat = "CashierFloat";
    public const string ShiftHandover = "ShiftHandover";
    public const string MedicinePackaging = "MedicinePackaging";
    public const string User = "User";
    public const string AppSettings = "AppSettings";
}

public sealed class SyncOutboxItem
{
    public long SeqNo { get; set; }
    public string EventId { get; set; } = Guid.NewGuid().ToString("D");
    public string AggregateType { get; set; } = string.Empty;
    public string AggregateId { get; set; } = string.Empty;
    public string Operation { get; set; } = SyncOperations.Upsert;
    public int SchemaVersion { get; set; } = 1;
    public string PayloadJson { get; set; } = "{}";
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string Status { get; set; } = SyncOutboxStatus.Pending;
    public int RetryCount { get; set; }
    public string? NextAttemptAtUtc { get; set; }
    public string? LastError { get; set; }
    public string? SyncedAtUtc { get; set; }
}

public sealed class SyncState
{
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceCode { get; set; } = "D01";
    public string CloudBaseUrl { get; set; } = string.Empty;
    public long LastPushedSeqNo { get; set; }
    public string? LastPulledCursor { get; set; }
    public string? LastSuccessfulSyncAtUtc { get; set; }
    public string? LastSyncError { get; set; }
}

public sealed class SyncStatusSnapshot
{
    public bool IsOnline { get; set; }
    public bool IsCloudConfigured { get; set; }
    public bool IsSyncing { get; set; }
    public int PendingCount { get; set; }
    public int DeadLetterCount { get; set; }
    public string? LastSuccessfulSyncAtUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class SyncEnvelope
{
    public string EventId { get; set; } = string.Empty;
    public long SeqNo { get; set; }
    public string AggregateType { get; set; } = string.Empty;
    public string AggregateId { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public int SchemaVersion { get; set; } = 1;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
}

public sealed class SyncPushRequest
{
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceCode { get; set; } = string.Empty;
    public List<SyncEnvelope> Events { get; set; } = [];
}

public enum SyncEventOutcome
{
    Applied,
    AlreadyApplied,
    Rejected
}

public sealed class SyncEventResult
{
    public string EventId { get; set; } = string.Empty;
    public SyncEventOutcome Outcome { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class SyncPushResponse
{
    public List<SyncEventResult> Results { get; set; } = [];
    public string? ServerTimeUtc { get; set; }
}

public sealed class SyncPullEvent
{
    public string EventId { get; set; } = string.Empty;
    public string AggregateType { get; set; } = string.Empty;
    public string AggregateId { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

public sealed class SyncPullResponse
{
    public List<SyncPullEvent> Events { get; set; } = [];
    public string? NextCursor { get; set; }
    public bool HasMore { get; set; }
}

public sealed class MedicinePackagingPayload
{
    public string MedicineId { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public List<Pharmacy.Core.Entities.MedicineUnit> Units { get; set; } = [];
}

public interface ISyncTransport
{
    bool IsConfigured { get; }
    Task<bool> CheckHealthAsync(CancellationToken ct = default);
    Task<SyncPushResponse> PushBatchAsync(SyncPushRequest request, CancellationToken ct = default);
    Task<SyncPullResponse> PullDeltasAsync(string pharmacyId, string deviceId, string? cursor, CancellationToken ct = default);
}
