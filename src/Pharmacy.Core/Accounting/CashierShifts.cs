using Pharmacy.Core.Common;

namespace Pharmacy.Core.Accounting;

public static class CashierShiftStatuses
{
    public const string Open = "Open";
    public const string Closed = "Closed";

    public static string Label(string status) => status == Open ? "مفتوحة" : "مغلقة";
}

public static class HandoverStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    /// <summary>Sent back to the cashier. The row stays as it is; the correction is a new voucher.</summary>
    public const string Returned = "Returned";

    public static string Label(string? status) => status switch
    {
        Pending => "بانتظار الاعتماد",
        Approved => "معتمد ومرحّل",
        Returned => "معاد للتصحيح",
        _ => "—"
    };
}

/// <summary>Drawer of one cashier in one currency. The money is on a financial account of the existing ledger.</summary>
public sealed class CashierBox
{
    public string Id { get; set; } = string.Empty;
    public string FinancialAccountId { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    /// <summary>Where approved handovers of this box are received.</summary>
    public string MainFinancialAccountId { get; set; } = string.Empty;
    public string MainAccountName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public long RowVersion { get; set; }
    public string? CashierUserId { get; set; }
    public string? CashierName { get; set; }
    public bool HasOpenShift { get; set; }
    /// <summary>Everything the ledger holds for this box, in its own currency.</summary>
    public long LedgerMinor { get; set; }
    /// <summary>Part of the ledger balance that belongs to closed shifts and is not approved yet.</summary>
    public long AwaitingMinor { get; set; }
    /// <summary>Approved floats waiting for coming shifts, oldest first. Each opens one shift.</summary>
    public List<CashierFloat> PendingFloats { get; set; } = [];
    public long ReservedMinor => PendingFloats.Sum(f => f.AmountMinor);
    /// <summary>What the open shift may use. Without a shift it must be zero.</summary>
    public long AvailableMinor => LedgerMinor - AwaitingMinor - ReservedMinor;
}

/// <summary>An opening float the manager approved. It is used by one shift, or cancelled, and never changed.</summary>
public sealed class CashierFloat
{
    public string Id { get; set; } = string.Empty;
    public string TransferId { get; set; } = string.Empty;
    public string TransferNumber { get; set; } = string.Empty;
    /// <summary>The main cashbox the money came from.</summary>
    public string SourceName { get; set; } = string.Empty;
    public string CashierUserId { get; set; } = string.Empty;
    public string BoxId { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public string ApprovedByUserId { get; set; } = string.Empty;
    public string ApprovedByName { get; set; } = string.Empty;
    public string ApprovedAtUtc { get; set; } = string.Empty;
    public string? ShiftId { get; set; }
    public string? UsedAtUtc { get; set; }
    public string? CancelledAtUtc { get; set; }

    public string Text => $"{TransferNumber}: {Money.FormatPlain(AmountMinor, CurrencyCode)} من {SourceName}، اعتمدها {ApprovedByName}";
}

public sealed class CashierBoxCreateRequest
{
    public string NameAr { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = Money.DefaultSymbol;
    /// <summary>Only needed when several main boxes exist in this currency.</summary>
    public string? MainFinancialAccountId { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = Guid.NewGuid().ToString("D");
}

/// <summary>A user as the manager sees them on the assignment screen.</summary>
public sealed class CashierSetup
{
    public string UserId { get; set; } = string.Empty;
    public string UserCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    /// <summary>True once the manager moved this cashier to shifts. Everyone else keeps the shared cashbox.</summary>
    public bool IsActivated { get; set; }
    public string? ActivatedAtUtc { get; set; }
    public string? OpenShiftNumber { get; set; }
    public int PendingHandovers { get; set; }
    public List<CashierBox> Boxes { get; set; } = [];
}

public sealed class CashierShiftBox
{
    public string BoxId { get; set; } = string.Empty;
    public string BoxName { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    /// <summary>The new float the manager gave for this shift. Never money left from an earlier one.</summary>
    public long OpeningMinor { get; set; }
    public long SalesInMinor { get; set; }
    public long ChangeOutMinor { get; set; }
    public long RefundOutMinor { get; set; }
    /// <summary>Change money given by the manager during the shift, minus what was taken back.</summary>
    public long FloatMinor { get; set; }
    /// <summary>Live while the shift is open, frozen at closing.</summary>
    public long ExpectedMinor { get; set; }
    public long? CountedMinor { get; set; }
    public long? DifferenceMinor { get; set; }
    public string? DifferenceReason { get; set; }
    /// <summary>Always zero: the whole count is handed over. Only shifts closed under the earlier rule hold an amount.</summary>
    public long RetainedMinor { get; set; }
    /// <summary>What leaves this box in the ledger when the handover is approved.</summary>
    public long BookMinor { get; set; }
}

/// <summary>Figures of a shift in the pharmacy's own currency. Frozen with the shift.</summary>
public sealed class CashierShiftTotals
{
    public int SalesCount { get; set; }
    public long SalesNetMinor { get; set; }
    public long CashMinor { get; set; }
    public long CardMinor { get; set; }
    public long BankMinor { get; set; }
    public long OtherMinor { get; set; }
    /// <summary>Sold on credit in this shift and not collected in it.</summary>
    public long CreditMinor { get; set; }
    /// <summary>Payments received for debts of earlier shifts.</summary>
    public long DebtCollectedMinor { get; set; }
    public int RefundCount { get; set; }
    public long CashRefundMinor { get; set; }
}

public sealed class CashierShift
{
    public string Id { get; set; } = string.Empty;
    public string ShiftNumber { get; set; } = string.Empty;
    public string CashierUserId { get; set; } = string.Empty;
    public string CashierName { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public string OpenedAtUtc { get; set; } = string.Empty;
    public string? ClosedAtUtc { get; set; }
    public string? ClosedByUserId { get; set; }
    public string? ClosedByName { get; set; }
    public string Status { get; set; } = CashierShiftStatuses.Open;
    public string? CashierNotes { get; set; }
    public long RowVersion { get; set; }
    public CashierShiftTotals Totals { get; set; } = new();
    public List<CashierShiftBox> Boxes { get; set; } = [];
    /// <summary>The approved floats this shift was opened with, one per box at most.</summary>
    public List<CashierFloat> OpeningFloats { get; set; } = [];
    /// <summary>Oldest first. Only the last one can be pending or approved.</summary>
    public List<ShiftHandover> Handovers { get; set; } = [];

    public bool IsOpen => Status == CashierShiftStatuses.Open;
    public ShiftHandover? Handover => Handovers.Count == 0 ? null : Handovers[^1];
}

public sealed class ShiftHandoverLine
{
    public string BoxId { get; set; } = string.Empty;
    public string BoxName { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public long ExpectedMinor { get; set; }
    public long CountedMinor { get; set; }
    public long DifferenceMinor { get; set; }
    public string? DifferenceReason { get; set; }
    public long RetainedMinor { get; set; }
    public long BookMinor { get; set; }
    /// <summary>What the cashier says is being handed over.</summary>
    public long HandoverMinor { get; set; }
    /// <summary>What the manager actually received; null until approval.</summary>
    public long? ReceivedMinor { get; set; }
    public string? MainAccountName { get; set; }
}

public sealed class ShiftHandover
{
    public string Id { get; set; } = string.Empty;
    public string VoucherNumber { get; set; } = string.Empty;
    public string ShiftId { get; set; } = string.Empty;
    public string CashierUserId { get; set; } = string.Empty;
    public int RevisionNo { get; set; } = 1;
    public string? ReplacesHandoverId { get; set; }
    public string Status { get; set; } = HandoverStatuses.Pending;
    public string SubmittedAtUtc { get; set; } = string.Empty;
    public string? CashierNotes { get; set; }
    public string? DecidedAtUtc { get; set; }
    public string? DecidedByUserId { get; set; }
    public string? DecidedByName { get; set; }
    public string? DecisionNotes { get; set; }
    public string? JournalEntryId { get; set; }
    public string? JournalEntryNumber { get; set; }
    public long RowVersion { get; set; }
    public List<ShiftHandoverLine> Lines { get; set; } = [];
}

/// <summary>One step in the life of a shift or voucher, never changed afterwards.</summary>
public sealed class CashierEvent
{
    public string EventType { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string OccurredAtUtc { get; set; } = string.Empty;
    public string? PreviousStatus { get; set; }
    public string? NewStatus { get; set; }
    public string? Notes { get; set; }
}

public static class CashierEventTypes
{
    public const string BoxCreated = "BoxCreated";
    public const string BoxUpdated = "BoxUpdated";
    public const string BoxAssigned = "BoxAssigned";
    public const string BoxUnassigned = "BoxUnassigned";
    public const string CashierActivated = "CashierActivated";
    public const string CashierDeactivated = "CashierDeactivated";
    public const string FloatIssued = "FloatIssued";
    public const string FloatReturned = "FloatReturned";
    public const string FloatCancelled = "FloatCancelled";
    public const string OpeningFloat = "OpeningFloat";
    public const string ShiftOpened = "ShiftOpened";
    public const string ShiftClosed = "ShiftClosed";
    public const string HandoverSubmitted = "HandoverSubmitted";
    public const string HandoverReturned = "HandoverReturned";
    public const string HandoverApproved = "HandoverApproved";

    public static string Label(string type) => type switch
    {
        BoxCreated => "إنشاء صندوق كاشير",
        BoxUpdated => "تعديل صندوق كاشير",
        BoxAssigned => "تعيين صندوق لكاشير",
        BoxUnassigned => "سحب صندوق من كاشير",
        CashierActivated => "تفعيل نظام الورديات لكاشير",
        CashierDeactivated => "إيقاف نظام الورديات لكاشير",
        FloatIssued => "تسليم عهدة لصندوق كاشير",
        FloatReturned => "استرداد عهدة من صندوق كاشير",
        FloatCancelled => "إلغاء عهدة لم تُستلم",
        OpeningFloat => "استلام العهدة الافتتاحية",
        ShiftOpened => "فتح وردية",
        ShiftClosed => "إغلاق وردية",
        HandoverSubmitted => "إرسال سند تسليم",
        HandoverReturned => "إعادة سند تسليم للتصحيح",
        HandoverApproved => "اعتماد سند تسليم",
        _ => type
    };
}

/// <summary>One counted amount per box of the shift.</summary>
public sealed class ShiftCountLine
{
    public string BoxId { get; set; } = string.Empty;
    public long CountedMinor { get; set; }
    public string? Reason { get; set; }
    /// <summary>Expected amount the cashier saw. Closing is refused when a movement changed it since.</summary>
    public long? ShownExpectedMinor { get; set; }
}

public sealed class ShiftCloseRequest
{
    public string ShiftId { get; set; } = string.Empty;
    public List<ShiftCountLine> Lines { get; set; } = [];
    public string? Notes { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = Guid.NewGuid().ToString("D");
}

public sealed class HandoverResubmitRequest
{
    public string HandoverId { get; set; } = string.Empty;
    /// <summary>Corrected amounts handed over; <see cref="ShiftCountLine.CountedMinor"/> is the handed amount.</summary>
    public List<ShiftCountLine> Lines { get; set; } = [];
    public string? Notes { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = Guid.NewGuid().ToString("D");
}

public sealed class HandoverApproveRequest
{
    public string HandoverId { get; set; } = string.Empty;
    /// <summary>Amount received by box id. A box left out was received as declared.</summary>
    public Dictionary<string, long> ReceivedMinor { get; set; } = [];
    public string? Notes { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = Guid.NewGuid().ToString("D");
}

public enum CashierFloatMove
{
    /// <summary>Approves the opening float of one coming shift. Allowed while another shift is still open.</summary>
    Opening,
    /// <summary>More change money for the shift that is open now.</summary>
    Addition,
    /// <summary>Takes back money that is not reserved for a coming shift.</summary>
    Return,
    /// <summary>Takes back a whole opening float that no shift has used.</summary>
    Cancel
}

public sealed class CashierFloatRequest
{
    public string BoxId { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public CashierFloatMove Move { get; set; }
    /// <summary>The float to cancel. Its own amount is used.</summary>
    public string? FloatId { get; set; }
    public string? Notes { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = Guid.NewGuid().ToString("D");
}

/// <summary>Null filters mean "all". Dates are inclusive local days.</summary>
public sealed record CashierShiftQuery(
    string? CashierUserId = null,
    DateTime? From = null,
    DateTime? To = null,
    string? CurrencyCode = null,
    string? ShiftStatus = null,
    string? HandoverStatus = null);

/// <summary>Where the cash of one currency is. Currencies are never added together.</summary>
public sealed class CustodyPosition
{
    public string CurrencyCode { get; set; } = string.Empty;
    public long WithCashiersMinor { get; set; }
    /// <summary>Approved floats that no shift has started with yet.</summary>
    public long ReservedMinor { get; set; }
    public long AwaitingMinor { get; set; }
    public long MainMinor { get; set; }
    public long TotalMinor => WithCashiersMinor + ReservedMinor + AwaitingMinor + MainMinor;
}

/// <summary>What the signed-in cashier needs to start, run and end a shift.</summary>
public sealed class CashierDesk
{
    public bool IsActivated { get; set; }
    public CashierShift? OpenShift { get; set; }
    public List<CashierBox> Boxes { get; set; } = [];
    /// <summary>Vouchers the manager sent back and the cashier has not corrected yet.</summary>
    public List<CashierShift> ToCorrect { get; set; } = [];
    public int PendingCount { get; set; }
}

public static class CashierShiftRules
{
    public const int MaxNoteLength = 500;
    public const string ShiftRequiredMessage = "افتح ورديتك أولاً من شاشة «ورديتي» قبل البيع أو التحصيل.";
    public const string OwnBoxOnlyMessage = "النقد في ورديتك يُسجَّل على صناديقك فقط. اختر أحد صناديقك.";
    public const string NoBoxForCurrencyMessage = "لا يوجد لديك صندوق بهذه العملة. اطلب من المدير تعيينه.";
    public const string BoxClosedMessage = "هذا الصندوق ليس في وردية مفتوحة. الوردية المغلقة لا تقبل حركات جديدة.";
    public const string BoxProtectedMessage = "هذا صندوق كاشير. حركته تتم من البيع أو سند التسليم أو شاشة «صناديق الكاشير» فقط.";
    public const string ShiftAlreadyOpenMessage = "لديك وردية مفتوحة بالفعل. أغلقها قبل فتح وردية جديدة.";
    public const string ShiftAlreadyClosedMessage = "الوردية مغلقة مسبقاً.";
    public const string NotActivatedMessage = "نظام الورديات غير مفعّل لهذا المستخدم.";
    public const string NotYoursMessage = "لا يمكنك الوصول إلى وردية موظف آخر.";
    public const string ShiftNotFoundMessage = "الوردية غير موجودة.";
    public const string HandoverNotFoundMessage = "سند التسليم غير موجود.";
    public const string AlreadyApprovedMessage = "سند التسليم معتمد ومرحّل مسبقاً، ولا يُرحَّل مرتين.";
    public const string NotPendingMessage = "سند التسليم ليس بانتظار الاعتماد.";
    public const string NotReturnedMessage = "لا يُصحَّح إلا سند أعاده المدير.";
    public const string OwnBoxMessage = "لا يدير الموظف صندوقه أو عهدته بنفسه. اطلب ذلك من موظف آخر لديه الصلاحية.";
    public const string SelfApprovalMessage = "لا يعتمد الموظف سند تسليم ورديته بنفسه.";
    public const string ExpectedChangedMessage = "تغيّر الرصيد المتوقع أثناء العد. راجع الأرقام الجديدة ثم أغلق الوردية.";
    public const string CountEveryBoxMessage = "أدخل المبلغ المعدود لكل صندوق في الوردية.";
    public const string ReceivedNoteMessage = "اكتب سبب اختلاف المبلغ المستلم عن المبلغ المسلَّم.";
    public const string ReturnReasonMessage = "اكتب سبب إعادة السند للكاشير.";
    public const string OnBehalfReasonMessage = "اكتب سبب إغلاق وردية موظف آخر.";
    public const string BaseCurrencyMessage = "نظام الورديات يعمل عندما تكون عملة الصيدلية الأساسية هي الريال اليمني، لأن الباقي يُرد بالريال اليمني دائماً.";
    public const string YerBoxRequiredMessage = "عيّن للكاشير صندوقاً بالريال اليمني أولاً، لأن الباقي يُرد منه.";
    public const string CashboxNotOpenedMessage = "افتتح الصندوق الرئيسي أولاً من شاشة «الصندوق».";
    public const string CashierOnlyMessage = "نظام الورديات يُفعَّل لمستخدم نشط بدور «كاشير» فقط.";
    public const string BoxNotEmptyMessage = "في الصندوق مبلغ أو سند تسليم لم يُعتمد. سلّمه أولاً ثم غيّر التعيين.";

    /// <summary>The three currencies of the shift system.</summary>
    public static IReadOnlyList<CurrencyOption> Currencies => CurrencyCatalog.Defaults;

    public static string RequireCurrency(string? symbol) =>
        Currencies.FirstOrDefault(c => CurrencyCatalog.Same(c.Symbol, symbol))?.Symbol
        ?? throw new ArgumentException("عملة الصندوق يجب أن تكون الريال اليمني أو الريال السعودي أو الدولار.");

    public static bool IsBase(string currency) => CurrencyCatalog.Same(currency, Money.DefaultSymbol);

    public const string FloatRequiredMessage = "لا يمكن فتح الوردية: لم يعتمد المدير عهدة افتتاحية لك بالريال اليمني. اطلب منه تسجيلها من شاشة «صناديق الكاشير».";
    public const string FloatGoneMessage = "هذه العهدة استُخدمت أو أُلغيت من قبل.";

    public static string OldMoneyMessage(string boxName, long amountMinor, string currency) =>
        $"في «{boxName}» {Money.FormatPlain(amountMinor, currency)} من وردية سابقة. يسترده المدير إلى الصندوق الرئيسي من شاشة «صناديق الكاشير»، ثم تُفتح الوردية بعهدة جديدة.";

    public static string? Reason(long differenceMinor, string? reason, string boxName)
    {
        var text = Note(reason);
        if (differenceMinor != 0 && text is null)
            throw new ArgumentException($"اكتب سبب الفرق في «{boxName}».");
        // A reason typed before the amount was corrected explains nothing.
        return differenceMinor == 0 ? null : text;
    }

    public static string? Note(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length <= MaxNoteLength ? trimmed : throw new ArgumentException($"النص أطول من {MaxNoteLength} حرفاً.");
    }

    public static string DifferenceText(long differenceMinor, string currency) => differenceMinor switch
    {
        0 => "مطابق",
        < 0 => "عجز " + Money.FormatPlain(-differenceMinor, currency),
        _ => "زيادة " + Money.FormatPlain(differenceMinor, currency)
    };
}
