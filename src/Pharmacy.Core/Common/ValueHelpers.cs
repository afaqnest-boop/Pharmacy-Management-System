using System.Globalization;

namespace Pharmacy.Core.Common;

public static class Money
{
    public const int MinorUnitsPerMajor = 100;
    public const string DefaultSymbol = "ر.ي";

    public static long FromDecimal(decimal amount) =>
        (long)Math.Round(amount * MinorUnitsPerMajor, 0, MidpointRounding.AwayFromZero);

    public static decimal ToDecimal(long minorUnits) =>
        minorUnits / (decimal)MinorUnitsPerMajor;

    public static string Format(long minorUnits, string? currencySymbol = null)
    {
        var value = ToDecimal(minorUnits).ToString("N2", CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(currencySymbol))
            return "\u200E" + value;
        // Isolate the digits and the Arabic abbreviation so "ر.ي" does not split or flip.
        return "\u200E" + value + "\u00A0\u202A" + currencySymbol + "\u202C";
    }

    /// <summary>
    /// The same amount without invisible direction marks, for text that is stored, searched, printed or exported.
    /// </summary>
    public static string FormatPlain(long minorUnits, string? currencySymbol)
    {
        var value = ToDecimal(minorUnits).ToString("N2", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(currencySymbol) ? value : $"{value} {currencySymbol.Trim()}";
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
