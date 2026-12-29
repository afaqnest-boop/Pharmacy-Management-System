using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Data.Repositories;
using Pharmacy.Desktop.Printing;

namespace Pharmacy.Desktop.Services;

/// <summary>A table for the screen, the printer and CSV, with the shift behind each row when there is one.</summary>
public sealed record CashierReport(ReportTable Table, IReadOnlyList<string?> ShiftIds);

/// <summary>Shift reports, built from what the service allows this user to see. Currencies are never added together.</summary>
public static class CashierShiftReports
{
    public const string History = "سجل الورديات";
    public const string Sales = "مبيعات الورديات";
    public const string Collected = "النقد المحصّل حسب العملة";
    public const string Differences = "العجز والزيادة";
    public const string Vouchers = "سندات التسليم";
    public const string Position = "أين النقد الآن";
    public const string Balances = "أرصدة صناديق الكاشير";
    public const string MainMovements = "حركة الصندوق الرئيسي مع الكاشيرين";

    public static readonly string[] CashierTitles = [History, Sales, Collected, Differences, Vouchers];
    public static readonly string[] ManagerTitles = [.. CashierTitles, Position, Balances, MainMovements];

    /// <summary>These two show the present moment, so the filters do not apply.</summary>
    public static bool UsesFilters(string title) => title is not (Position or Balances);

    public static CashierReport Build(AppServices services, string title, CashierShiftQuery query)
    {
        var user = services.CurrentUser ?? throw new InvalidOperationException("سجّل الدخول أولاً.");
        var shifts = services.CashierShifts;
        var cur = services.CurrentSettings.CurrencySymbol;
        switch (title)
        {
            case Position:
                return Make(title, "", ["العملة", "مع الكاشيرين", "عهد لورديات قادمة", "بانتظار الاعتماد", "في الصندوق الرئيسي", "الإجمالي"],
                    shifts.GetPosition(user).Select(p => Row(null, p.CurrencyCode, M(p.WithCashiersMinor, p.CurrencyCode), M(p.ReservedMinor, p.CurrencyCode), M(p.AwaitingMinor, p.CurrencyCode),
                        M(p.MainMinor, p.CurrencyCode), M(p.TotalMinor, p.CurrencyCode))));
            case Balances:
                return Make(title, "", ["الكاشير", "الصندوق", "العملة", "متاح في الوردية", "عهد لورديات قادمة", "بانتظار الاعتماد", "الرصيد الدفتري"],
                    shifts.ListBoxes(user).Where(b => b.CashierUserId is not null || b.LedgerMinor != 0).Select(b => Row(null, b.CashierName ?? "—", b.NameAr,
                        b.CurrencyCode, M(b.AvailableMinor, b.CurrencyCode), M(b.ReservedMinor, b.CurrencyCode), M(b.AwaitingMinor, b.CurrencyCode), M(b.LedgerMinor, b.CurrencyCode))));
            case MainMovements:
                return MainCashMovements(services, query);
        }

        var list = shifts.ListShifts(user, query);
        var boxes = list.SelectMany(s => s.Boxes.Where(b => query.CurrencyCode is null || b.CurrencyCode == query.CurrencyCode).Select(b => (Shift: s, Box: b))).ToList();
        var subtitle = Subtitle(query, list);
        return title switch
        {
            Sales => Make(title, subtitle,
                ["الوردية", "الكاشير", "الفتح", "الإغلاق", "الفواتير", "صافي المبيعات", "نقداً", "بطاقة", "تحويل بنكي", "أخرى", "آجل", "ديون محصّلة", "مرتجع نقدي"],
                list.Select(s => Row(s.Id, s.ShiftNumber, s.CashierName, Time(s.OpenedAtUtc), Time(s.ClosedAtUtc), s.Totals.SalesCount.ToString(),
                    M(s.Totals.SalesNetMinor, cur), M(s.Totals.CashMinor, cur), M(s.Totals.CardMinor, cur), M(s.Totals.BankMinor, cur), M(s.Totals.OtherMinor, cur),
                    M(s.Totals.CreditMinor, cur), M(s.Totals.DebtCollectedMinor, cur), M(s.Totals.CashRefundMinor, cur))),
                totals: list.Count == 0 ? null : ["الإجمالي", "", "", "", list.Sum(s => s.Totals.SalesCount).ToString(),
                    M(list.Sum(s => s.Totals.SalesNetMinor), cur), M(list.Sum(s => s.Totals.CashMinor), cur), M(list.Sum(s => s.Totals.CardMinor), cur),
                    M(list.Sum(s => s.Totals.BankMinor), cur), M(list.Sum(s => s.Totals.OtherMinor), cur), M(list.Sum(s => s.Totals.CreditMinor), cur),
                    M(list.Sum(s => s.Totals.DebtCollectedMinor), cur), M(list.Sum(s => s.Totals.CashRefundMinor), cur)]),
            Collected => Make(title, subtitle, ["الكاشير", "العملة", "الورديات", "مقبوض", "باقٍ للعملاء", "مرتجعات", "صافي النقد"],
                boxes.GroupBy(x => (x.Shift.CashierUserId, x.Shift.CashierName, x.Box.CurrencyCode)).OrderBy(g => g.Key.CashierName).Select(g =>
                {
                    var (sales, change, refunds) = (g.Sum(x => x.Box.SalesInMinor), g.Sum(x => x.Box.ChangeOutMinor), g.Sum(x => x.Box.RefundOutMinor));
                    var code = g.Key.CurrencyCode;
                    return Row(null, g.Key.CashierName, code, g.Count().ToString(), M(sales, code), M(change, code), M(refunds, code), M(sales - change - refunds, code));
                })),
            // What the manager received less than the books said, not only what the cashier declared.
            Differences => Make(title, subtitle, ["الوردية", "الكاشير", "الإغلاق", "العملة", "المتوقع", "المعدود", "فرق العد", "الفرق النهائي", "السبب"],
                boxes.Select(x => (x.Shift, x.Box, Line: x.Shift.Handover?.Lines.FirstOrDefault(l => l.BoxId == x.Box.BoxId)))
                    .Where(x => x.Box.DifferenceMinor is not null and not 0 || (x.Line is { ReceivedMinor: { } r } && r != x.Line.BookMinor))
                    .Select(x => Row(x.Shift.Id, x.Shift.ShiftNumber, x.Shift.CashierName, Time(x.Shift.ClosedAtUtc), x.Box.CurrencyCode,
                        M(x.Box.ExpectedMinor, x.Box.CurrencyCode), M(x.Box.CountedMinor ?? 0, x.Box.CurrencyCode),
                        CashierShiftRules.DifferenceText(x.Box.DifferenceMinor ?? 0, x.Box.CurrencyCode),
                        x.Line?.ReceivedMinor is { } received ? CashierShiftRules.DifferenceText(received - x.Line.BookMinor, x.Box.CurrencyCode) : "بانتظار الاعتماد",
                        x.Line?.DifferenceReason ?? x.Box.DifferenceReason ?? x.Shift.Handover?.DecisionNotes ?? "—"))),
            Vouchers => Make(title, subtitle, ["السند", "الوردية", "الكاشير", "الإرسال", "العملة", "المسلَّم", "المستلم", "الحالة", "المعتمد", "وقت القرار"],
                list.SelectMany(s => s.Handovers.SelectMany(h => h.Lines.Where(l => query.CurrencyCode is null || l.CurrencyCode == query.CurrencyCode).Select(l =>
                    Row(s.Id, h.VoucherNumber, s.ShiftNumber, s.CashierName, Time(h.SubmittedAtUtc), l.CurrencyCode, M(l.HandoverMinor, l.CurrencyCode),
                        l.ReceivedMinor is { } received ? M(received, l.CurrencyCode) : "—", HandoverStatuses.Label(h.Status), h.DecidedByName ?? "—", Time(h.DecidedAtUtc)))))),
            _ => Make(query.CashierUserId is not null && list.Count > 0 ? $"كشف ورديات: {list[0].CashierName}" : title, subtitle,
                ["الوردية", "الكاشير", "الفترة", "الفتح", "الإغلاق", "العملة", "العهدة الافتتاحية", "المتوقع", "المعدود", "الفرق", "السند", "الحالة", "المعتمد"],
                boxes.Select(x => Row(x.Shift.Id, x.Shift.ShiftNumber, x.Shift.CashierName, DayPart(x.Shift.OpenedAtUtc), Time(x.Shift.OpenedAtUtc), Time(x.Shift.ClosedAtUtc),
                    x.Box.CurrencyCode, M(x.Box.OpeningMinor, x.Box.CurrencyCode), M(x.Box.ExpectedMinor, x.Box.CurrencyCode),
                    x.Box.CountedMinor is { } counted ? M(counted, x.Box.CurrencyCode) : "—",
                    x.Box.DifferenceMinor is { } difference ? CashierShiftRules.DifferenceText(difference, x.Box.CurrencyCode) : "—",
                    x.Shift.Handover?.VoucherNumber ?? "—", Status(x.Shift), x.Shift.Handover?.DecidedByName ?? "—")))
        };
    }

    /// <summary>What entered and left the main cashboxes because of cashiers, by the day it was posted.</summary>
    private static CashierReport MainCashMovements(AppServices services, CashierShiftQuery query)
    {
        var user = services.CurrentUser!;
        var from = query.From ?? DateTime.Today.AddYears(-1);
        var to = query.To ?? DateTime.Today;
        var rows = new List<(string At, (string? Id, string[] Cells) Row)>();
        var list = services.CashierShifts.ListShifts(user, new CashierShiftQuery(query.CashierUserId, HandoverStatus: HandoverStatuses.Approved, CurrencyCode: query.CurrencyCode));
        foreach (var shift in list)
        {
            var voucher = shift.Handover!;
            var day = UtcClock.ParseUtc(voucher.DecidedAtUtc!).ToLocalTime().Date;
            if (day < from.Date || day > to.Date)
                continue;
            foreach (var line in voucher.Lines.Where(l => l.ReceivedMinor > 0 && (query.CurrencyCode is null || l.CurrencyCode == query.CurrencyCode)))
                rows.Add((day.ToString("yyyy-MM-dd"), Row(shift.Id, day.ToString("yyyy/MM/dd"), "استلام وردية", voucher.VoucherNumber, shift.CashierName,
                    line.MainAccountName ?? "—", M(line.ReceivedMinor!.Value, line.CurrencyCode), "—", voucher.JournalEntryNumber ?? "—")));
        }

        var boxes = services.CashierShifts.ListBoxes(user).ToDictionary(b => b.FinancialAccountId, StringComparer.Ordinal);
        foreach (var transfer in services.FinancialTransfers.List(user, ReportPeriod.Days(from, to)))
        {
            var issued = boxes.TryGetValue(transfer.ToFinancialAccountId, out var box);
            if (!issued && !boxes.TryGetValue(transfer.FromFinancialAccountId, out box))
                continue;
            if ((query.CurrencyCode is not null && box!.CurrencyCode != query.CurrencyCode)
                || (query.CashierUserId is not null && box!.CashierUserId != query.CashierUserId))
                continue;
            var amount = M(transfer.AmountMinor, box!.CurrencyCode);
            rows.Add((transfer.BusinessDate, Row(null, transfer.BusinessDate.Replace('-', '/'), transfer.Reference ?? (issued ? "عهدة كاشير" : "استرداد عهدة"), transfer.TransferNumber,
                box.CashierName ?? box.NameAr, box.MainAccountName, issued ? "—" : amount, issued ? amount : "—", "—")));
        }
        return Make(MainMovements, $"من {from:yyyy/MM/dd} إلى {to:yyyy/MM/dd}" + Capped(list),
            ["التاريخ", "الحركة", "السند", "الكاشير", "الصندوق الرئيسي", "داخل", "خارج", "رقم القيد"], rows.OrderByDescending(r => r.At, StringComparer.Ordinal).Select(r => r.Row));
    }

    public static string Status(CashierShift shift) =>
        shift.IsOpen ? CashierShiftStatuses.Label(shift.Status) : HandoverStatuses.Label(shift.Handover?.Status);

    /// <summary>Morning until noon, evening after it.</summary>
    public static string DayPart(string openedAtUtc) => UtcClock.ParseUtc(openedAtUtc).ToLocalTime().Hour is >= 4 and < 12 ? "صباحية" : "مسائية";

    public static string Time(string? utc) => string.IsNullOrWhiteSpace(utc) ? "—" : UtcClock.FormatLocalDateTime(utc);
    private static string M(long minor, string currency) => Money.Format(minor, currency);
    private static (string? Id, string[] Cells) Row(string? shiftId, params string[] cells) => (shiftId, cells);

    private static string Subtitle(CashierShiftQuery q, List<CashierShift> list) =>
        (q.From is { } from && q.To is { } to ? $"من {from:yyyy/MM/dd} إلى {to:yyyy/MM/dd}" : "كل الفترات") + Capped(list);

    private static string Capped(List<CashierShift> list) =>
        list.Count >= CashierShiftRepository.MaxListedShifts ? $" — أحدث {CashierShiftRepository.MaxListedShifts} وردية فقط، ضيّق الفترة لرؤية الأقدم" : "";

    private static CashierReport Make(string title, string subtitle, string[] columns, IEnumerable<(string? Id, string[] Cells)> rows, string[]? totals = null)
    {
        var list = rows.ToList();
        return new CashierReport(new ReportTable
        {
            Title = title, Subtitle = subtitle, Columns = columns.Select(c => new ReportTableColumn(c)).ToList(),
            Rows = list.Select(r => (IReadOnlyList<string>)r.Cells).ToList(), TotalsRow = totals, Landscape = columns.Length > 6
        }, list.Select(r => r.Id).ToList());
    }
}
