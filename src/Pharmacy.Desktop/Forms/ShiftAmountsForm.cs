using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// One amount per currency: the count that closes a shift, the corrected handover, or what the manager received.
/// The request id is fixed per dialog, so pressing save again after an error cannot record anything twice.
/// </summary>
public sealed class ShiftAmountsForm : FieldsForm
{
    private sealed record Line(string BoxId, string Currency, long CompareTo, KryptonNumericUpDown Input, Label Difference, Label ReasonCaption, KryptonTextBox Reason);

    private readonly List<Line> _lines = [];
    private KryptonTextBox _notes = null!;
    private readonly string _requestId = Guid.NewGuid().ToString("D");
    private readonly bool _reasonPerBox;

    public CashierShift? Result { get; private set; }

    private ShiftAmountsForm(string title, string save, string question, bool reasonPerBox, Action<ShiftAmountsForm> submit, ShiftAmountsForm?[] self)
        : base(title, save, () => submit(self[0]!), 600)
    {
        self[0] = this;
        _reasonPerBox = reasonPerBox;
        Confirm = () => question + "\n" + string.Join("\n", _lines.Select(l => $"{Money.Format(Amount(l), l.Currency)} ({CashierShiftRules.DifferenceText(Amount(l) - l.CompareTo, l.Currency)})"));
    }

    public static ShiftAmountsForm Close(AppServices services, CashierShift shift)
    {
        var onBehalf = services.CurrentUser?.Id != shift.CashierUserId;
        var form = new ShiftAmountsForm("إغلاق الوردية وتسليم النقد", "إغلاق الوردية", "لا يمكن التعديل على الوردية بعد إغلاقها. هل تريد الإغلاق بهذه المبالغ؟", true,
            f => f.Result = services.CashierShifts.CloseShift(new ShiftCloseRequest
            {
                ShiftId = shift.Id, ActingUserId = services.RequireUserId(), ClientRequestId = f._requestId, Notes = f._notes.Text,
                Lines = f.Counts(withExpected: true)
            }), new ShiftAmountsForm?[1]);
        form.AddNote($"الوردية {shift.ShiftNumber} — {shift.CashierName}\nعُدّ النقد في كل صندوق واكتب المبلغ كاملاً مع العهدة.\nيُسلَّم كل ما في الصندوق، ولا يبقى منه شيء للوردية التالية.\nيبقى النقد في عهدة الكاشير حتى يعتمد المدير السند.");
        foreach (var b in shift.Boxes)
            form.AddLine(b.BoxId, b.BoxName, b.CurrencyCode, "المتوقع", b.ExpectedMinor, "المبلغ المعدود", 0);
        form._notes = form.AddText(onBehalf ? "سبب الإغلاق نيابة عن الكاشير (إلزامي)" : "ملاحظات للمدير", tall: true);
        return form;
    }

    public static ShiftAmountsForm Correct(AppServices services, CashierShift shift)
    {
        var old = shift.Handover!;
        var form = new ShiftAmountsForm("تصحيح سند التسليم", "إرسال السند المصحّح", "إرسال سند جديد بهذه المبالغ؟", true,
            f => f.Result = services.CashierShifts.Resubmit(new HandoverResubmitRequest
            {
                HandoverId = old.Id, ActingUserId = services.RequireUserId(), ClientRequestId = f._requestId, Notes = f._notes.Text, Lines = f.Counts(withExpected: false)
            }), new ShiftAmountsForm?[1]);
        form.AddNote($"السند {old.VoucherNumber} للوردية {shift.ShiftNumber}\nسبب الإعادة من المدير: {old.DecisionNotes}\nيبقى السند القديم في السجل كما هو.");
        foreach (var l in old.Lines)
            form.AddLine(l.BoxId, l.BoxName, l.CurrencyCode, "المطلوب تسليمه", l.BookMinor, "المبلغ المسلَّم", l.HandoverMinor);
        form._notes = form.AddText("ملاحظات للمدير", tall: true);
        return form;
    }

    public static ShiftAmountsForm Approve(AppServices services, CashierShift shift)
    {
        var voucher = shift.Handover!;
        var form = new ShiftAmountsForm("اعتماد سند تسليم", "اعتماد واستلام", "سيدخل المبلغ المستلم إلى الصندوق الرئيسي، ولا يمكن التراجع عن الاعتماد. هل استلمت هذه المبالغ؟", false,
            f => f.Result = services.CashierShifts.Approve(new HandoverApproveRequest
            {
                HandoverId = voucher.Id, ActingUserId = services.RequireUserId(), ClientRequestId = f._requestId, Notes = f._notes.Text,
                ReceivedMinor = f._lines.ToDictionary(l => l.BoxId, Amount)
            }), new ShiftAmountsForm?[1]);
        form.AddNote($"السند {voucher.VoucherNumber} — الوردية {shift.ShiftNumber}\nالكاشير: {shift.CashierName}\nأُغلقت: {CashierShiftReports.Time(shift.ClosedAtUtc)}"
            + (voucher.CashierNotes is { } notes ? $"\nملاحظات الكاشير: {notes}" : ""));
        foreach (var l in voucher.Lines)
        {
            form.AddLine(l.BoxId, l.BoxName, l.CurrencyCode, "سلّمه الكاشير", l.HandoverMinor, "المبلغ المستلم فعلياً", l.HandoverMinor,
                l.DifferenceMinor == 0 ? "" : $"\nفرق الكاشير: {CashierShiftRules.DifferenceText(l.DifferenceMinor, l.CurrencyCode)} — {l.DifferenceReason}");
        }
        form._notes = form.AddText("ملاحظات المدير (إلزامية إذا اختلف المبلغ المستلم)", tall: true);
        return form;
    }

    private void AddLine(string boxId, string name, string currency, string compareCaption, long compareTo, string amountCaption, long amount, string extra = "")
    {
        AddNote($"{name} — {compareCaption}: {Money.Format(compareTo, currency)}{extra}", strong: true);
        var input = AddAmount($"{amountCaption} ({currency})", amount);
        var difference = AddNote("");
        var reason = new KryptonTextBox { RightToLeft = RightToLeft.Yes, MaxLength = CashierShiftRules.MaxNoteLength };
        AppTheme.StyleTextBox(reason, 10.5f);
        var caption = AddField("سبب الفرق (إلزامي)", reason);
        var line = new Line(boxId, currency, compareTo, input, difference, caption, reason);
        _lines.Add(line);
        input.ValueChanged += (_, _) => ShowDifference(line);
        ShowDifference(line);
    }

    private void ShowDifference(Line line)
    {
        var difference = Amount(line) - line.CompareTo;
        line.Difference.Text = PopupStyle.Rtl("الفرق: " + CashierShiftRules.DifferenceText(difference, line.Currency));
        line.ReasonCaption.Visible = line.Reason.Visible = _reasonPerBox && difference != 0;
        if (IsHandleCreated)
            FitHeight();
    }

    private List<ShiftCountLine> Counts(bool withExpected) => _lines.Select(l => new ShiftCountLine
    {
        BoxId = l.BoxId, CountedMinor = Amount(l), Reason = l.Reason.Text, ShownExpectedMinor = withExpected ? l.CompareTo : null
    }).ToList();

    private static long Amount(Line line) => Money.FromDecimal(line.Input.Value);

    public void SetForTests(string currency, decimal amount, string reason = "")
    {
        var line = _lines.Single(l => l.Currency == currency);
        line.Input.Value = amount;
        line.Reason.Text = reason;
    }

    public void SetNotesForTests(string text) => _notes.Text = text;
}
