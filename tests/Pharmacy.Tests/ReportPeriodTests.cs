using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class ReportPeriodTests
{
    private static readonly DateTime Day = DateTime.Today.AddDays(-1);

    [Fact]
    public void Period_KeepsMinutes_SwapsReversedTimes_AndDescribesTimesOnlyWhenNarrowed()
    {
        var day = new DateTime(2026, 12, 27);
        var hour = ReportPeriod.Exact(day.AddHours(11).AddSeconds(40), day.AddHours(10).AddSeconds(20));
        Assert.Equal(day.AddHours(10), hour.From);
        Assert.Equal(day.AddHours(11), hour.To);
        Assert.False(hour.IsWholeDays);
        Assert.Equal("من 2026-12-27 10:00 إلى 2026-12-27 11:00", hour.Describe());

        var days = ReportPeriod.Days(day.AddHours(15), day.AddDays(-2).AddHours(9));
        Assert.True(days.IsWholeDays);
        Assert.Equal("من 2026-12-25 إلى 2026-12-27", days.Describe());
        Assert.Equal(days, ReportPeriod.Exact(day.AddDays(-2), day.AddDays(1).AddMinutes(-1)));
        Assert.Equal(day, days.LastDay().From);
        Assert.Equal(hour, hour.LastDay());
    }

    [Fact]
    public void OneHour_CoversExactlyThatHour_InEveryReport()
    {
        using var fx = new TestDatabaseFixture();
        Seed(fx);
        var reports = new AccountingReportRepository(fx.Factory);
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        var hour = ReportPeriod.Exact(Day.AddHours(10), Day.AddHours(11));

        // 10:00:00, 10:30:00 and 11:00:59 are in; 09:59:59 and 11:01:00 are out.
        const long inside = 10 + 100 + 1_000;
        const long before = 1;

        Assert.Equal(inside, reports.GetIncomeStatement(hour).SalesMinor);

        var ledger = reports.GetAccountLedger(AccountCodes.Cash, hour);
        Assert.Equal(3, ledger.Count);
        Assert.Equal(before, reports.GetAccountOpeningMinor(AccountCodes.Cash, hour));
        Assert.Equal(before + inside, ledger[^1].RunningBalanceMinor);

        var statement = cashbox.GetStatement(hour);
        Assert.Equal((before, 3, before + inside), (statement.OpeningMinor, statement.Rows.Count, statement.ClosingMinor));

        var daily = reports.GetDailyCashSummary(hour);
        Assert.Equal((before, inside, before + inside), (daily.OpeningMinor, daily.CashInMinor, daily.ExpectedMinor));

        var staff = Assert.Single(reports.GetEmployeeCashAccountability(hour));
        Assert.Equal((inside, 3), (staff.CashInMinor, staff.MovementCount));

        var unified = reports.GetUnifiedLedger(new UnifiedLedgerQuery { Period = hour, FinancialAccountId = AccountCodes.Cash });
        Assert.Equal((before, inside, before + inside), (unified.OpeningMinor, unified.InMinor, unified.ClosingMinor));
        Assert.Equal(3, unified.Rows.Count);

        Assert.Equal(20, reports.GetNonCashSummary(hour).Single(r => r.AccountCode == AccountCodes.CardClearing).InMinor);
    }

    [Fact]
    public void TimesApplyToTheFirstAndLastDayOnly_AndConsecutivePeriodsAddUp()
    {
        using var fx = new TestDatabaseFixture();
        Seed(fx);
        var reports = new AccountingReportRepository(fx.Factory);

        // From yesterday 11:01 to today 00:00: yesterday evening is included, not only the 11:01-00:00 hours of each day.
        Assert.Equal(10_000, Sales(ReportPeriod.Exact(Day.AddHours(11).AddMinutes(1), DateTime.Today)));

        var whole = Sales(ReportPeriod.Days(Day, Day));
        Assert.Equal(11_111, whole);
        Assert.Equal(whole,
            Sales(ReportPeriod.Exact(Day, Day.AddHours(10).AddMinutes(-1)))
            + Sales(ReportPeriod.Exact(Day.AddHours(10), Day.AddHours(11)))
            + Sales(ReportPeriod.Exact(Day.AddHours(11).AddMinutes(1), Day.AddDays(1).AddMinutes(-1))));

        // The date overloads still mean whole days whatever time they carry.
        Assert.Equal(whole, reports.GetIncomeStatement(Day.AddHours(10), Day.AddHours(11)).SalesMinor);

        long Sales(ReportPeriod period) => reports.GetIncomeStatement(period).SalesMinor;
    }

    [Fact]
    public void CashCountDifference_FollowsTheTimeOfTheCount()
    {
        using var fx = new TestDatabaseFixture();
        Seed(fx);
        fx.UnitOfWork.ExecuteImmediate((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO CashReconciliations (Id, ReconciliationNumber, CashboxId, BusinessDate, CountedAtUtc, CountedByUserId,
                    ThroughJournalSeq, ExpectedMinor, CountedMinor, DifferenceMinor, ClientRequestId, CreatedAtUtc)
                SELECT 'count-1', 'CNT-T-1', Id, @Day, @At, @User, 1, 100, 93, -7, 'count-1', @At FROM Cashboxes LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("@Day", Day.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@At", UtcClock.ToIso(Day.AddHours(10.5).ToUniversalTime()));
            cmd.Parameters.AddWithValue("@User", fx.Admin.Id);
            Assert.Equal(1, cmd.ExecuteNonQuery());
        });
        var reports = new AccountingReportRepository(fx.Factory);
        var inside = ReportPeriod.Exact(Day.AddHours(10), Day.AddHours(11));
        var after = ReportPeriod.Exact(Day.AddHours(11), Day.AddHours(12));

        Assert.Equal(-7, reports.GetEmployeeCashAccountability(inside).Single().CountDifferenceMinor);
        Assert.Equal(0, reports.GetEmployeeCashAccountability(after).Single().CountDifferenceMinor);
        Assert.Equal(93, reports.GetDailyCashSummary(inside).CountedMinor);
        Assert.Null(reports.GetDailyCashSummary(after).CountedMinor);
    }

    private static void Seed(TestDatabaseFixture fx)
    {
        Post(fx, Day.Add(new TimeSpan(9, 59, 59)), AccountCodes.Cash, 1);
        Post(fx, Day.AddHours(10), AccountCodes.Cash, 10);
        Post(fx, Day.AddHours(10.5), AccountCodes.Cash, 100);
        Post(fx, Day.Add(new TimeSpan(11, 0, 59)), AccountCodes.Cash, 1_000);
        Post(fx, Day.Add(new TimeSpan(11, 1, 0)), AccountCodes.Cash, 10_000);
        Post(fx, Day.AddHours(10.5), AccountCodes.CardClearing, 20, AccountCodes.OtherIncome);
        Post(fx, Day.AddHours(12), AccountCodes.CardClearing, 40, AccountCodes.OtherIncome);
    }

    private static void Post(TestDatabaseFixture fx, DateTime local, string debit, long amount, string credit = AccountCodes.Sales) =>
        fx.UnitOfWork.ExecuteImmediate((conn, tx) => Assert.NotNull(LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.CashVoucher,
            SourceId = Guid.NewGuid().ToString("D"),
            Description = "test",
            ResponsibleUserId = fx.Admin.Id,
            EntryDateUtc = UtcClock.ToIso(local.ToUniversalTime()),
            Lines =
            [
                new JournalLineDraft { AccountCode = debit, DebitMinor = amount },
                new JournalLineDraft { AccountCode = credit, CreditMinor = amount }
            ]
        })));
}
