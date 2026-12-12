using System.Globalization;

namespace Pharmacy.Core.Common;

public static class Money
{
    public const int MinorUnitsPerMajor = 100;

    public static long FromDecimal(decimal amount) =>
        (long)Math.Round(amount * MinorUnitsPerMajor, 0, MidpointRounding.AwayFromZero);

    public static decimal ToDecimal(long minorUnits) =>
        minorUnits / (decimal)MinorUnitsPerMajor;

    public static string Format(long minorUnits, string? currencySymbol = null)
    {
        var value = ToDecimal(minorUnits).ToString("N2", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(currencySymbol) ? value : $"{value} {currencySymbol}";
    }
}

public static class UtcClock
{
    public const string IsoFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    public static string NowIso() =>
        DateTime.UtcNow.ToString(IsoFormat, CultureInfo.InvariantCulture);

    public static string ToIso(DateTime utcDateTime)
    {
        var utc = utcDateTime.Kind == DateTimeKind.Utc
            ? utcDateTime
            : utcDateTime.ToUniversalTime();
        return utc.ToString(IsoFormat, CultureInfo.InvariantCulture);
    }

    public static DateTime ParseUtc(string iso) =>
        DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public static string FormatLocalDateTime(string iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return string.Empty;
        return ParseUtc(iso).ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string FormatLocalDate(string iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return string.Empty;
        return ParseUtc(iso).ToLocalTime().ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
    }
}
