using System.Globalization;
using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Inventory;

/// <summary>Stock taken off the shelf for good. The movement type is the reason.</summary>
public static class StockWriteOffRules
{
    public const string QuantityMessage = "أدخل كمية إتلاف أكبر من صفر.";
    public const string ReasonMessage = "اختر سبب الإتلاف.";
    public const string NotExpiredMessage = "لم تنتهِ صلاحية هذه التشغيلة. اختر «تالف» أو «غير صالح للبيع».";

    /// <summary>In the order the screen lists them.</summary>
    public static readonly IReadOnlyList<string> MovementTypes =
        [StockMovementTypes.ExpiredWriteOff, StockMovementTypes.DamagedWriteOff, StockMovementTypes.UnfitWriteOff];

    public static bool IsWriteOff(string? movementType) => movementType is not null && MovementTypes.Contains(movementType);

    public static string ReasonLabel(string? movementType) => movementType switch
    {
        StockMovementTypes.ExpiredWriteOff => "منتهي الصلاحية",
        StockMovementTypes.DamagedWriteOff => "تالف",
        StockMovementTypes.UnfitWriteOff => "غير صالح للبيع",
        _ => "—"
    };

    /// <summary>A batch can still be sold on its expiry day, so it expires the day after.</summary>
    public static bool IsExpired(string expiryDate, DateTime today) =>
        string.CompareOrdinal(expiryDate, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) < 0;

    public static void Validate(string movementType, int quantity, int remaining, string expiryDate, DateTime today)
    {
        if (!IsWriteOff(movementType))
            throw new ArgumentException(ReasonMessage);
        if (quantity <= 0)
            throw new ArgumentException(QuantityMessage);
        if (quantity > remaining)
            throw new ArgumentException($"كمية الإتلاف أكبر من المتبقي في التشغيلة ({remaining} حبة).");
        if (movementType == StockMovementTypes.ExpiredWriteOff && !IsExpired(expiryDate, today))
            throw new ArgumentException(NotExpiredMessage);
    }
}

public sealed class StockWriteOffRow
{
    public string MovementId { get; init; } = string.Empty;
    public string? Number { get; init; }
    public string OccurredAtUtc { get; init; } = string.Empty;
    public string MovementType { get; init; } = string.Empty;
    public string MedicineCode { get; init; } = string.Empty;
    public string MedicineArabicName { get; init; } = string.Empty;
    public string BatchNumber { get; init; } = string.Empty;
    public string ExpiryDate { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public long UnitCostMinor { get; init; }
    public long LossMinor => Quantity * UnitCostMinor;
    public string RecordedByFullName { get; init; } = string.Empty;
    public string? Notes { get; init; }
}
