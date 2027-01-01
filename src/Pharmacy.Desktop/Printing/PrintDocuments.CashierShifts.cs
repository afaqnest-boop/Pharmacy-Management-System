using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;

namespace Pharmacy.Desktop.Printing;

public static partial class PrintDocuments
{
    // ── Cashier shifts ──────────────────────────────────────────────────────

    public static PrintSheet ShiftOpening(CashierShift shift, PrintContext context) =>
        OfficePaper("سند فتح وردية", "رقم الوردية", shift.ShiftNumber, context) with
        {
            Blocks =
            [
                new PrintFields([new("الكاشير", shift.CashierName, Strong: true), new("وقت الفتح", UtcClock.FormatLocalDateTime(shift.OpenedAtUtc))]),
                Table(["الصندوق", "العملة", "العهدة الافتتاحية"], shift.Boxes.Select(b => new[] { b.BoxName, b.CurrencyCode, b.OpeningMinor == 0 ? "بلا عهدة" : Plain(b.OpeningMinor) })),
                new PrintNote(shift.OpeningFloats.Count == 0 ? "لم تُسجَّل عهدة لهذه الوردية." : string.Join("\n", shift.OpeningFloats.Select(f => f.Text)), "مصدر العهدة"),
                new PrintSignatures(["الكاشير", "المدير"])
            ]
        };

    public static PrintSheet ShiftClosing(CashierShift shift, PrintContext context)
    {
        var cur = context.Settings.CurrencySymbol;
        var t = shift.Totals;
        return OfficePaper("تقرير إغلاق وردية", "رقم الوردية", shift.ShiftNumber, context) with
        {
            IsReport = true,
            Banner = shift.IsOpen ? "الوردية ما زالت مفتوحة" : null,
            Blocks =
            [
                new PrintFields(
                [
                    new("الكاشير", shift.CashierName, Strong: true),
                    new("وقت الفتح", UtcClock.FormatLocalDateTime(shift.OpenedAtUtc)),
                    new("وقت الإغلاق", shift.ClosedAtUtc is null ? null : UtcClock.FormatLocalDateTime(shift.ClosedAtUtc)),
                    new("أغلقها", shift.ClosedByUserId is null || shift.ClosedByUserId == shift.CashierUserId ? null : shift.ClosedByName),
                    new("سند التسليم", shift.Handover?.VoucherNumber)
                ]),
                new PrintFields(
                [
                    new("عدد الفواتير", t.SalesCount.ToString()),
                    new("صافي المبيعات", Money.Format(t.SalesNetMinor, cur), Strong: true),
                    new("مقبوض نقداً", Money.Format(t.CashMinor, cur)),
                    new("مقبوض بالبطاقة", Positive(t.CardMinor, cur)),
                    new("مقبوض بتحويل بنكي", Positive(t.BankMinor, cur)),
                    new("مقبوض بطرق أخرى", Positive(t.OtherMinor, cur)),
                    new("بيع آجل", Positive(t.CreditMinor, cur)),
                    new("تحصيل ديون سابقة", Positive(t.DebtCollectedMinor, cur)),
                    new("مرتجع نقدي", Positive(t.CashRefundMinor, cur))
                ]),
                // Each currency on its own: they are never added together.
                .. shift.Boxes.Select(b => new PrintTotals(
                    [
                        new($"{b.BoxName} - العهدة الافتتاحية", Money.Format(b.OpeningMinor, b.CurrencyCode)),
                        new("نقد مقبوض", Money.Format(b.SalesInMinor, b.CurrencyCode)),
                        new("باقٍ أُعيد للعملاء", Positive(b.ChangeOutMinor, b.CurrencyCode)),
                        new("مرتجعات نقدية", Positive(b.RefundOutMinor, b.CurrencyCode)),
                        new("عهدة إضافية", b.FloatMinor == 0 ? null : Money.Format(b.FloatMinor, b.CurrencyCode))
                    ],
                    new($"المتوقع ({b.CurrencyCode})", Money.Format(b.ExpectedMinor, b.CurrencyCode)),
                    [
                        new("المعدود", b.CountedMinor is { } counted ? Money.Format(counted, b.CurrencyCode) : null),
                        new("الفرق", b.DifferenceMinor is { } difference ? CashierShiftRules.DifferenceText(difference, b.CurrencyCode) : null),
                        new("سبب الفرق", b.DifferenceReason),
                        new("يبقى عهدة", Positive(b.RetainedMinor, b.CurrencyCode))
                    ])),
                .. Notes(shift.CashierNotes),
                new PrintSignatures(["الكاشير", "المدير"])
            ]
        };
    }

    public static PrintSheet Handover(CashierShift shift, ShiftHandover voucher, PrintContext context) =>
        OfficePaper("سند تسليم وردية", "رقم السند", voucher.VoucherNumber, context) with
        {
            Banner = HandoverStatuses.Label(voucher.Status),
            BannerDetail = voucher.Status == HandoverStatuses.Returned ? voucher.DecisionNotes : null,
            Blocks =
            [
                new PrintFields(
                [
                    new("الكاشير", shift.CashierName, Strong: true),
                    new("الوردية", shift.ShiftNumber),
                    new("وقت الإغلاق", UtcClock.FormatLocalDateTime(shift.ClosedAtUtc!)),
                    new("وقت الإرسال", UtcClock.FormatLocalDateTime(voucher.SubmittedAtUtc)),
                    new("تصحيح رقم", voucher.RevisionNo > 1 ? voucher.RevisionNo.ToString() : null)
                ]),
                Table(["الصندوق", "المتوقع", "المعدود", "الفرق", "المسلَّم"], voucher.Lines.Select(l => new[]
                {
                    l.BoxName, Money.Format(l.ExpectedMinor, l.CurrencyCode), Money.Format(l.CountedMinor, l.CurrencyCode),
                    CashierShiftRules.DifferenceText(l.DifferenceMinor, l.CurrencyCode), Money.Format(l.HandoverMinor, l.CurrencyCode)
                })),
                .. Reasons(voucher),
                .. Notes(voucher.CashierNotes),
                new PrintSignatures(["سلّمه (الكاشير)", "استلمه (المدير)"])
            ]
        };

    /// <summary>Proof for the cashier that the manager received the money.</summary>
    public static PrintSheet HandoverApproval(CashierShift shift, ShiftHandover voucher, PrintContext context) =>
        OfficePaper("إيصال استلام وردية", "رقم السند", voucher.VoucherNumber, context) with
        {
            Blocks =
            [
                new PrintFields(
                [
                    new("استلمه", voucher.DecidedByName, Strong: true),
                    new("وقت الاعتماد", voucher.DecidedAtUtc is null ? null : UtcClock.FormatLocalDateTime(voucher.DecidedAtUtc)),
                    new("من الكاشير", shift.CashierName, Strong: true),
                    new("الوردية", shift.ShiftNumber),
                    new("رقم القيد", voucher.JournalEntryNumber)
                ]),
                Table(["الصندوق الرئيسي", "المسلَّم", "المستلم"], voucher.Lines.Select(l => new[]
                {
                    l.MainAccountName ?? "—", Money.Format(l.HandoverMinor, l.CurrencyCode), Money.Format(l.ReceivedMinor ?? 0, l.CurrencyCode)
                })),
                .. Reasons(voucher),
                .. Notes(voucher.DecisionNotes),
                new PrintSignatures(["الكاشير", "المدير"])
            ]
        };

    private static PrintTable Table(string[] headers, IEnumerable<string[]> rows) =>
        new(headers.Select((h, i) => new PrintColumn(h, i == 0 ? 1.6f : 1f, Strong: i == headers.Length - 1)).ToList(),
            rows.Select(r => (IReadOnlyList<string>)r).ToList());

    private static IReadOnlyList<PrintBlock> Reasons(ShiftHandover voucher)
    {
        var lines = voucher.Lines.Where(l => !string.IsNullOrWhiteSpace(l.DifferenceReason)).Select(l => $"{l.BoxName}: {l.DifferenceReason}").ToList();
        return lines.Count == 0 ? [] : [new PrintNote(string.Join("\n", lines), "سبب الفرق")];
    }

    private static string Plain(long minor) => Money.FormatPlain(minor, null);
}
