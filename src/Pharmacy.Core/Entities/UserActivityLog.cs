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
