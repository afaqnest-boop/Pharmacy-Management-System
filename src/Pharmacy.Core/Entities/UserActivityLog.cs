namespace Pharmacy.Core.Entities;

public static class UserActivityActions
{
    public const string Login = "Login";
    public const string SaleCompleted = "SaleCompleted";
    public const string UserCreated = "UserCreated";
    public const string UserUpdated = "UserUpdated";
    public const string PasswordChanged = "PasswordChanged";
    public const string UserActivated = "UserActivated";
    public const string UserDeactivated = "UserDeactivated";
    public const string SaleVoided = "SaleVoided";
    public const string SaleReturnRecorded = "SaleReturnRecorded";
    public const string MedicineSaved = "MedicineSaved";
    public const string StockAdjusted = "StockAdjusted";
    public const string PurchaseReceived = "PurchaseReceived";
    public const string SupplierPaymentRecorded = "SupplierPaymentRecorded";
    public const string CustomerPaymentRecorded = "CustomerPaymentRecorded";
    public const string CountStarted = "CountStarted";
    public const string CountAccepted = "CountAccepted";
    public const string CountCompleted = "CountCompleted";
    public const string CountCancelled = "CountCancelled";
}

public sealed class UserActivityLog
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }
    public string Result { get; set; } = "نجاح";
    public string OccurredAtUtc { get; set; } = string.Empty;
}
