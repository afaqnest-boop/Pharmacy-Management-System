using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>The cashier's day: open a shift, see what each drawer should hold, count and hand over, and own history.</summary>
public sealed class MyShiftControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly Label _status = CashierUi.Note();
    private readonly KryptonDataGridView _boxes = CashierUi.Grid("الصندوق", "العملة", "العهدة الافتتاحية", "مقبوض", "باقٍ للعملاء", "مرتجعات", "عهدة إضافية", "الموجود الآن");
    private readonly KryptonButton _open;
    private readonly KryptonButton _close;
    private readonly KryptonButton _correct;
    private readonly KryptonButton _details;
    private readonly ShiftReportsPanel _history;
    private CashierDesk _desk = new();

    public MyShiftControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);
        _status.Font = AppTheme.FontBold(11.5f);

        _open = PopupStyle.Button("فتح وردية", OpenShift, primary: true);
        _close = PopupStyle.Button("إغلاق الوردية وتسليم النقد", CloseShift, primary: true);
        _correct = PopupStyle.Button("تصحيح سند أعاده المدير", CorrectVoucher, primary: true);
        _details = PopupStyle.Button("تفاصيل وطباعة", () =>
        {
            CashierUi.OpenShift(this, _services, _desk.OpenShift?.Id);
            RefreshData();
        });

        var card = CashierUi.Card(_boxes);
        card.Controls.Add(_status);
        card.Controls.Add(CashierUi.Bar(_open, _close, _correct, _details));
        var now = new UserControl { BackColor = AppTheme.CanvasBg };
        now.Controls.Add(card);
        GridPageScrollHost.Wrap(now, null, _boxes);

        _history = new ShiftReportsPanel(services, manager: false);
        var tabs = new PharmacyTabHost();
        tabs.AddPage("ورديتي الآن", now);
        tabs.AddPage("سجل وردياتي", _history);
        Controls.Add(tabs);
    }

    public string StatusForTests => PopupStyle.Plain(_status.Text);
    public (bool Open, bool Close, bool Correct) ActionsForTests => (_open.Enabled, _close.Enabled, _correct.Enabled);
    public ShiftReportsPanel HistoryForTests => _history;

    public void RefreshData()
    {
        if (_services.CurrentUser is not { } user)
            return;
        _desk = _services.CashierShifts.GetDesk(user);
        var shift = _desk.OpenShift;
        _open.Enabled = _open.Visible = _desk.IsActivated && shift is null && HasFloat;
        _close.Enabled = _close.Visible = shift is not null;
        _details.Visible = shift is not null;
        _correct.Enabled = _correct.Visible = _desk.ToCorrect.Count > 0;

        var text = !_desk.IsActivated ? CashierShiftRules.NotActivatedMessage
            : shift is null && !HasFloat ? CashierShiftRules.FloatRequiredMessage
            : shift is null ? "لا توجد وردية مفتوحة. افتح وردية لتتمكن من البيع والتحصيل."
            : $"الوردية {shift.ShiftNumber} مفتوحة منذ {CashierShiftReports.Time(shift.OpenedAtUtc)}\n{CashierUi.TotalsText(shift.Totals, _services.CurrentSettings.CurrencySymbol)}";
        if (_desk.ToCorrect.Count > 0)
            text += $"\nأعاد المدير {_desk.ToCorrect.Count} سند تسليم للتصحيح: {_desk.ToCorrect[^1].Handover!.DecisionNotes}";
        if (_desk.PendingCount > 0)
            text += $"\nسندات بانتظار اعتماد المدير: {_desk.PendingCount}. يبقى نقدها في عهدتك حتى الاعتماد، ولا يُستخدم في وردية جديدة.";
        _status.Text = PopupStyle.Rtl(text);

        CashierUi.Fill(_boxes, shift is null
            ? _desk.Boxes.Select(b => new[]
            {
                b.NameAr, b.CurrencyCode, NextFloat(b), "—", "—", "—", "—", Money.Format(b.AvailableMinor, b.CurrencyCode)
            })
            : shift.Boxes.Select(b => new[]
            {
                b.BoxName, b.CurrencyCode, Money.Format(b.OpeningMinor, b.CurrencyCode), Money.Format(b.SalesInMinor, b.CurrencyCode),
                Money.Format(b.ChangeOutMinor, b.CurrencyCode), Money.Format(b.RefundOutMinor, b.CurrencyCode), Money.Format(b.FloatMinor, b.CurrencyCode),
                Money.Format(b.ExpectedMinor, b.CurrencyCode)
            }));
        _history.RefreshData();
    }

    private bool HasFloat => _desk.Boxes.Any(b => CashierShiftRules.IsBase(b.CurrencyCode) && b.PendingFloats.Count > 0);

    private static string NextFloat(CashierBox box) =>
        box.PendingFloats.Count == 0 ? "بلا عهدة" : Money.Format(box.PendingFloats[0].AmountMinor, box.CurrencyCode);

    private void OpenShift()
    {
        var question = "هذه عهدتك الافتتاحية المعتمدة. عُدّها وتأكد أنها لديك، ثم افتح الوردية:\n"
            + string.Join("\n", _desk.Boxes.Select(b => b.PendingFloats.Count == 0 ? $"{b.NameAr}: بلا عهدة" : $"{b.NameAr}: {b.PendingFloats[0].Text}"));
        if (AppTheme.ShowRtlMessage(FindForm(), question, "فتح وردية",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        OpenConfirmed();
    }

    public void OpenConfirmed()
    {
        CashierUi.Try(this, () => _services.CashierShifts.OpenShift(_services.CurrentUser!, Guid.NewGuid().ToString("D")));
        RefreshData();
    }

    private void CloseShift()
    {
        RefreshData();
        if (_desk.OpenShift is { } shift)
            Submit(ShiftAmountsForm.Close(_services, shift));
    }

    private void CorrectVoucher()
    {
        if (_desk.ToCorrect.Count > 0)
            Submit(ShiftAmountsForm.Correct(_services, _desk.ToCorrect[^1]));
    }

    private void Submit(ShiftAmountsForm form)
    {
        using (form)
        {
            form.ShowDialog(FindForm());
            RefreshData();
            if (form.Result is not { } shift)
                return;
            if (AppTheme.ShowRtlMessage(FindForm(), $"أُرسل سند التسليم {shift.Handover!.VoucherNumber} إلى المدير. هل تريد طباعته؟", "سند التسليم",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                ReceiptPrinter.PrintOrPreview(PrintDocuments.Handover(shift, shift.Handover, _services.PrintContext), previewOnly: true, FindForm());
        }
    }
}
