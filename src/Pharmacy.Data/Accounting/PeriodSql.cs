using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Accounting;

/// <summary>
/// WHERE conditions for a <see cref="ReportPeriod"/>. The business date decides the day and the exact time decides only
/// on the first and last day, so "before" and "in" never overlap and an opening balance always continues into the rows.
/// </summary>
internal static class PeriodSql
{
    public static string In(this ReportPeriod period, string businessDate, string utc) => period.IsWholeDays
        ? $"({businessDate} >= @From AND {businessDate} <= @To)"
        : $"""
           ({businessDate} >= @From AND {businessDate} <= @To
            AND ({businessDate} > @From OR {utc} >= @FromUtc) AND ({businessDate} < @To OR {utc} < @EndUtc))
           """;

    public static string Before(this ReportPeriod period, string businessDate, string utc) => period.IsWholeDays
        ? $"({businessDate} < @From)"
        : $"({businessDate} < @From OR ({businessDate} = @From AND {utc} < @FromUtc))";

    public static void Bind(this ReportPeriod period, SqliteCommand cmd)
    {
        cmd.Parameters.AddWithValue("@From", period.From.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@To", period.To.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@FromUtc", UtcClock.ToIso(period.From.ToUniversalTime()));
        cmd.Parameters.AddWithValue("@EndUtc", UtcClock.ToIso(period.To.AddMinutes(1).ToUniversalTime()));
    }
}
