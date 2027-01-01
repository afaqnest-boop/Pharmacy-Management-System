using System.Globalization;

namespace Pharmacy.Core.Sales;

/// <summary>
/// Point-of-sale warnings: near-expiry items and discounts above the approved percentage.
/// The discount percentage only warns a manager; anyone else needs a manager's approval to go above it.
/// The discount reason stays mandatory for any discount.
/// </summary>
public static class SaleAlertRules
{
    public const int DefaultExpiryAlertDays = 90;
    public const int MaxExpiryAlertDays = 730;
    public const decimal DefaultDiscountAlertPercent = 15m;
    public const decimal MaxDiscountAlertPercent = 100m;

    public static int NormalizeExpiryAlertDays(int days) =>
        days <= 0 ? DefaultExpiryAlertDays : Math.Min(days, MaxExpiryAlertDays);

    public static decimal NormalizeDiscountAlertPercent(decimal percent) =>
        percent <= 0 ? DefaultDiscountAlertPercent : Math.Min(Math.Round(percent, 1), MaxDiscountAlertPercent);

    public static int ParseExpiryAlertDays(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
            ? NormalizeExpiryAlertDays(days)
            : DefaultExpiryAlertDays;

    public static decimal ParseDiscountAlertPercent(string? raw) =>
        decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var percent)
            ? NormalizeDiscountAlertPercent(percent)
            : DefaultDiscountAlertPercent;

    /// <summary>Days from <paramref name="today"/> to a yyyy-MM-dd expiry; null when the date is missing or invalid.</summary>
    public static int? DaysUntilExpiry(string? expiryDate, DateTime today)
    {
        if (string.IsNullOrWhiteSpace(expiryDate))
            return null;
        if (!DateTime.TryParseExact(expiryDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            return null;
        return (expiry.Date - today.Date).Days;
    }

    /// <summary>True when the nearest sellable batch expires today or within the alert window.</summary>
    public static bool IsNearExpiry(string? expiryDate, DateTime today, int alertDays) =>
        DaysUntilExpiry(expiryDate, today) is int days && days >= 0 && days <= NormalizeExpiryAlertDays(alertDays);

    public static string NearExpiryMessage(string medicineName, string expiryDate, int daysLeft) =>
        daysLeft <= 0
            ? $"تنبيه صلاحية: «{medicineName}» تنتهي صلاحية أقرب تشغيلة اليوم ({expiryDate}). تأكد قبل البيع."
            : $"تنبيه صلاحية: «{medicineName}» تنتهي صلاحية أقرب تشغيلة بعد {daysLeft} يوماً ({expiryDate}).";

    /// <summary>Discount as a percentage of the subtotal, rounded to one decimal place.</summary>
    public static decimal DiscountPercent(long discountMinor, long subtotalMinor) =>
        discountMinor <= 0 || subtotalMinor <= 0
            ? 0m
            : Math.Round(discountMinor * 100m / subtotalMinor, 1, MidpointRounding.AwayFromZero);

    /// <summary>Compares exact amounts, so 15.04% still counts as above a 15% limit.</summary>
    public static bool ExceedsDiscountThreshold(long discountMinor, long subtotalMinor, decimal thresholdPercent) =>
        discountMinor > 0
        && subtotalMinor > 0
        && discountMinor * 100m > NormalizeDiscountAlertPercent(thresholdPercent) * subtotalMinor;

    public static string FormatPercent(decimal percent) =>
        percent.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    public const string DiscountApproverInvalidMessage = "موافقة الخصم غير صالحة. يعتمد الخصم فوق الحد المديرُ أو مساعد المدير فقط.";

    public static string DiscountApprovalRequiredMessage(decimal percent, decimal thresholdPercent) =>
        $"الخصم {FormatPercent(percent)} يتجاوز الحد المعتمد {FormatPercent(NormalizeDiscountAlertPercent(thresholdPercent))}، ولا يُحفظ البيع إلا بموافقة المدير أو مساعده. سبب الخصم إلزامي.";

    public static string DiscountThresholdMessage(decimal percent, decimal thresholdPercent) =>
        $"تنبيه خصم: الخصم {FormatPercent(percent)} يتجاوز الحد المعتمد {FormatPercent(NormalizeDiscountAlertPercent(thresholdPercent))}. سبب الخصم إلزامي ويُحفظ مع الفاتورة.";
}
