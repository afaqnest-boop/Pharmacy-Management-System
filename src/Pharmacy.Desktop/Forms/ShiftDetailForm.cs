using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Everything about one shift: its boxes, vouchers and steps, its papers, and the manager's decisions.</summary>
public sealed class ShiftDetailForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Label _summary = new() { Dock = DockStyle.Top, Padding = new Padding(16, 10, 16, 6), BackColor = Color.White, RightToLeft = RightToLeft.No, TextAlign = ContentAlignment.MiddleRight };
    private readonly KryptonDataGridView _boxes = CashierUi.Grid("الصندوق", "العهدة الافتتاحية", "مقبوض", "باقٍ للعملاء", "مرتجعات", "عهدة إضافية", "المتوقع", "المعدود", "الفرق", "السبب");
    private readonly KryptonDataGridView _vouchers = CashierUi.Grid("السند", "الحالة", "الصندوق", "المتوقع", "المعدود", "المسلَّم", "المستلم", "القرار", "بواسطة", "ملاحظات");
    private readonly KryptonDataGridView _events = CashierUi.Grid("الوقت", "العملية", "المستخدم", "من", "إلى", "ملاحظات");
    private readonly FlowLayoutPanel _buttons;
    private readonly Dictionary<string, KryptonButton> _actions = [];
    private CashierShift _shift;

    public ShiftDetailForm(AppServices services, string shiftId)
    {
        _services = services;
        _shift = services.CashierShifts.GetShift(services.CurrentUser!, shiftId);
        Text = "تفاصيل الوردية";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);
        AppTheme.CloseOnEscape(this);
        _summary.Font = AppTheme.FontRegular(10.5f);
        _summary.ForeColor = AppTheme.TextPrimary;
        PopupStyle.AutoHeight(_summary);

        var tabs = new PharmacyTabHost();
        tabs.AddPage("الصناديق", CashierUi.Card(_boxes));
        tabs.AddPage("سندات التسليم", CashierUi.Card(_vouchers));
        tabs.AddPage("سجل الخطوات", CashierUi.Card(_events));
        tabs.UseDialogLayout();

        _buttons = CashierUi.Bar(
            Action("اعتماد السند", () => Run(() => ShiftAmountsForm.Approve(_services, _shift)), primary: true),
            Action("إعادة للتصحيح", () => Run(() => CashierUi.ReturnForm(_services, _shift.Handover!))),
            Action("إغلاق نيابة عن الكاشير", () => Run(() => ShiftAmountsForm.Close(_services, _shift))),
            PrintAction("طباعة الفتح", () => Print(PrintDocuments.ShiftOpening(_shift, _services.PrintContext))),
            PrintAction("طباعة الإغلاق", () => Print(PrintDocuments.ShiftClosing(_shift, _services.PrintContext))),
            PrintAction("طباعة السند", () => Print(PrintDocuments.Handover(_shift, _shift.Handover!, _services.PrintContext))),
            PrintAction("إيصال الاعتماد", () => Print(PrintDocuments.HandoverApproval(_shift, _shift.Handover!, _services.PrintContext))));
        _buttons.Dock = DockStyle.Bottom;
        _buttons.Padding = new Padding(16, 8, 16, 12);

        var host = AppTheme.ClientHost(this);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 16, 0), BackColor = Color.White };
        body.Controls.Add(tabs);
        host.Controls.Add(body);
        host.Controls.Add(_summary);
        host.Controls.Add(_buttons);
        ClientSize = PopupStyle.FormSize(1060, 620);
        ShowShift();
        Load += (_, _) => AppTheme.PolishText(this);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PopupStyle.KeepOnScreen(this);
        };
    }

    public bool OffersForTests(string text) => _actions[text].Visible || _actions[text].Tag is true;
    public string SummaryForTests => PopupStyle.Plain(_summary.Text);

    private KryptonButton Action(string text, Action click, bool primary = false) => _actions[text] = PopupStyle.Button(text, click, primary);
    private KryptonButton PrintAction(string text, Action click) => Action(text, click).AsPrint();
    private void Print(PrintSheet sheet) => ReceiptPrinter.Preview(sheet, this);

    private void Run(Func<Form> create)
    {
        if (!CashierUi.Try(this, () =>
            {
                using var form = create();
                form.ShowDialog(this);
            }))
            return;
        _shift = _services.CashierShifts.GetShift(_services.CurrentUser!, _shift.Id);
        ShowShift();
    }

    private void ShowShift()
    {
        var s = _shift;
        var t = s.Totals;
        var cur = _services.CurrentSettings.CurrencySymbol;
        _summary.Text = PopupStyle.Rtl(
            $"{s.ShiftNumber} — {s.CashierName} — {CashierShiftReports.Status(s)}\n"
            + $"الفتح: {CashierShiftReports.Time(s.OpenedAtUtc)} · الإغلاق: {CashierShiftReports.Time(s.ClosedAtUtc)}"
            + (s.ClosedByUserId is { } by && by != s.CashierUserId ? $" (أغلقها {s.ClosedByName})" : "") + "\n"
            + CashierUi.TotalsText(t, cur));

        CashierUi.Fill(_boxes, s.Boxes.Select(b => new[]
        {
            b.BoxName, M(b.OpeningMinor, b), M(b.SalesInMinor, b), M(b.ChangeOutMinor, b), M(b.RefundOutMinor, b), M(b.FloatMinor, b), M(b.ExpectedMinor, b),
            b.CountedMinor is { } counted ? M(counted, b) : "—", b.DifferenceMinor is { } d ? CashierShiftRules.DifferenceText(d, b.CurrencyCode) : "—", b.DifferenceReason ?? "—"
        }));
        CashierUi.Fill(_vouchers, s.Handovers.SelectMany(h => h.Lines.Select(l => new[]
        {
            h.VoucherNumber, HandoverStatuses.Label(h.Status), l.BoxName, Money.Format(l.ExpectedMinor, l.CurrencyCode), Money.Format(l.CountedMinor, l.CurrencyCode),
            Money.Format(l.HandoverMinor, l.CurrencyCode), l.ReceivedMinor is { } r ? Money.Format(r, l.CurrencyCode) : "—",
            CashierShiftReports.Time(h.DecidedAtUtc), h.DecidedByName ?? "—", h.DecisionNotes ?? h.CashierNotes ?? "—"
        })));
        CashierUi.Fill(_events, _services.CashierShifts.GetEvents(_services.CurrentUser!, s.Id).Select(e => new[]
        {
            CashierShiftReports.Time(e.OccurredAtUtc), CashierEventTypes.Label(e.EventType), e.UserName, StatusText(e.PreviousStatus), StatusText(e.NewStatus), e.Notes ?? "—"
        }));

        var manager = OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.ShiftHandoverApprove);
        var pending = s.Handover?.Status == HandoverStatuses.Pending;
        Offer("اعتماد السند", manager && pending);
        Offer("إعادة للتصحيح", manager && pending);
        Offer("إغلاق نيابة عن الكاشير", s.IsOpen && _services.CurrentUser!.Id != s.CashierUserId);
        Offer("طباعة السند", s.Handover is not null);
        Offer("إيصال الاعتماد", s.Handover?.Status == HandoverStatuses.Approved);
    }

    private void Offer(string text, bool offered)
    {
        _actions[text].Visible = offered;
        _actions[text].Tag = offered;
    }

    private static string M(long minor, CashierShiftBox box) => Money.Format(minor, box.CurrencyCode);
    private static string StatusText(string? status) => status switch
    {
        null => "—",
        CashierShiftStatuses.Open or CashierShiftStatuses.Closed => CashierShiftStatuses.Label(status),
        _ => HandoverStatuses.Label(status)
    };
}
