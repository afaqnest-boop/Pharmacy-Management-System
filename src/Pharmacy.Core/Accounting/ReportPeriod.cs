using System.Globalization;

namespace Pharmacy.Core.Accounting;

/// <summary>
/// Period of an accounting report in local time, to the minute. The last minute is included, so 10:00 to 11:00 covers
/// everything saved up to 11:00:59.
/// </summary>
public sealed record ReportPeriod
{
    public DateTime From { get; }
    /// <summary>Last included minute.</summary>
    public DateTime To { get; }

    private ReportPeriod(DateTime from, DateTime to)
    {
        if (to < from)
            (from, to) = (to, from);
        From = Minute(from);
        To = Minute(to);
    }

    /// <summary>Whole days; the time of day of the arguments is ignored.</summary>
    public static ReportPeriod Days(DateTime from, DateTime to) =>
        from.Date <= to.Date
            ? new(from.Date, to.Date.AddDays(1).AddMinutes(-1))
            : new(to.Date, from.Date.AddDays(1).AddMinutes(-1));

    public static ReportPeriod Exact(DateTime from, DateTime to) => new(from, to);

    /// <summary>00:00 to 23:59, which is filtered by business date alone.</summary>
    public bool IsWholeDays => From.TimeOfDay == TimeSpan.Zero && To == To.Date.AddDays(1).AddMinutes(-1);

    /// <summary>The part that falls on the last day, for reports about one day.</summary>
    public ReportPeriod LastDay() => new(From.Date == To.Date ? From : To.Date, To);

    public string Describe()
    {
        var format = IsWholeDays ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm";
        return $"من {From.ToString(format, CultureInfo.InvariantCulture)} إلى {To.ToString(format, CultureInfo.InvariantCulture)}";
    }

    private static DateTime Minute(DateTime value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, DateTimeKind.Local);
}
