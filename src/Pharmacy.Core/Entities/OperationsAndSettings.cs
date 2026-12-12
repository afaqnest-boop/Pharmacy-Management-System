using Pharmacy.Core.Common;

namespace Pharmacy.Core.Entities;

public static class StockMovementTypes
{
    public const string PurchaseIn = "PurchaseIn";
    public const string SaleOut = "SaleOut";
    public const string SaleVoidIn = "SaleVoidIn";
    public const string Adjustment = "Adjustment";
    public const string ExpiredWriteOff = "ExpiredWriteOff";
}

public sealed class StockMovement
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    public string MovementType { get; set; } = StockMovementTypes.Adjustment;
    public int QuantityDelta { get; set; }
    public long UnitCostMinor { get; set; }
    public string ReferenceType { get; set; } = string.Empty;
    public string? ReferenceId { get; set; }
    public string? Notes { get; set; }
    public string OccurredAtUtc { get; set; } = string.Empty;
}

public static class UserRoles
{
    public const string Admin = "Admin";
    public const string Cashier = "Cashier";
}

public sealed class User
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = UserRoles.Cashier;
    public bool IsActive { get; set; } = true;
    public long RowVersion { get; set; } = 1;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }
}

public static class PrinterFormats
{
    public const string Thermal80mm = "Thermal80mm";
    public const string A5 = "A5";
}

public sealed class PharmacySettings
{
    public string PharmacyName { get; set; } = "صيدلية الشفاء";
    public string Phone { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string CurrencySymbol { get; set; } = Money.DefaultSymbol;
    public string ReceiptFooter { get; set; } = "نتمنى لكم دوام الصحة والعافية";
    public string PrinterFormat { get; set; } = PrinterFormats.Thermal80mm;
    public string PrinterName { get; set; } = string.Empty; // Empty = Windows Default
    public bool FirstRunCompleted { get; set; }
    public string CloudBaseUrl { get; set; } = string.Empty;
    public string CloudApiToken { get; set; } = string.Empty;
    public bool SyncEnabled { get; set; } = true;
    public string LastAutoBackupDate { get; set; } = string.Empty; // yyyy-MM-dd
}
