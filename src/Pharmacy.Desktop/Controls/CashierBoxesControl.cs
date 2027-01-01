using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>The manager's side: vouchers to approve, cashiers and their boxes, and shift reports.</summary>
public sealed class CashierBoxesControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonDataGridView _pending = CashierUi.Grid("السند", "الكاشير", "الوردية", "الإغلاق", "العملة", "المتوقع", "المعدود", "الفرق", "المسلَّم", "سبب الفرق", "ملاحظات");
    private readonly KryptonDataGridView _cashiers = CashierUi.Grid("الكاشير", "نظام الورديات", "الصناديق", "الوردية المفتوحة", "سندات معلّقة");
    private readonly KryptonDataGridView _boxes = CashierUi.Grid("الصندوق", "العملة", "الكاشير", "المتاح", "عهد لورديات قادمة", "بانتظار الاعتماد", "الصندوق الرئيسي", "الحالة");
    private readonly Label _pendingNote = CashierUi.Note();
    private readonly Label _boxesNote = CashierUi.Note();
    private readonly ShiftReportsPanel _reports;
    private readonly PharmacyTabHost _tabs = new();
    private List<CashierShift> _vouchers = [];
    private List<CashierSetup> _setups = [];
    private List<CashierBox> _allBoxes = [];

    public CashierBoxesControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        var pending = CashierUi.Card(_pending);
        pending.Controls.Add(_pendingNote);
        pending.Controls.Add(CashierUi.Bar(
            PopupStyle.Button("مراجعة واعتماد", () => WithVoucher(s => Show(() => ShiftAmountsForm.Approve(_services, s))), primary: true),
            PopupStyle.Button("إعادة للتصحيح", () => WithVoucher(s => Show(() => CashierUi.ReturnForm(_services, s.Handover!)))),
            PopupStyle.PrintButton("التفاصيل والطباعة", () => WithVoucher(s =>
            {
                CashierUi.OpenShift(this, _services, s.Id);
                RefreshData();
            }))));

        var cashiers = CashierUi.Card(_cashiers);
        cashiers.Dock = DockStyle.Top;
        cashiers.Height = 250;
        cashiers.Controls.Add(CashierUi.Bar(
            PopupStyle.Button("تفعيل أو إيقاف نظام الورديات", ToggleCashier, primary: true),
            PopupStyle.Button("عرض الوردية المفتوحة", OpenCashierShift)));
        var boxes = CashierUi.Card(_boxes);
        boxes.Controls.Add(_boxesNote);
        boxes.Controls.Add(CashierUi.Bar(
            PopupStyle.Button("صندوق جديد", () => Show(NewBoxForm), primary: true),
            PopupStyle.Button("تعيين لكاشير", () => WithBox(b => Show(() => AssignForm(b)))),
            PopupStyle.Button("تسليم أو استرداد عهدة", () => WithBox(b => Show(() => FloatForm(b)))),
            PopupStyle.Button("تعديل", () => WithBox(b => Show(() => EditForm(b))))));
        var setup = new UserControl { BackColor = AppTheme.CanvasBg };
        setup.Controls.Add(boxes);
        setup.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        setup.Controls.Add(cashiers);
        var scroll = GridPageScrollHost.Wrap(setup, null, _boxes);
        scroll.MinimumContentHeight = 720;

        _reports = new ShiftReportsPanel(services, manager: true);
        _tabs.AddPage("سندات بانتظار الاعتماد", pending);
        _tabs.AddPage("الكاشيرون والصناديق", setup);
        _tabs.AddPage("السجل والتقارير", _reports);
        Controls.Add(_tabs);
    }

    public int PendingForTests => _vouchers.Count;
    public (int Cashiers, int Boxes) SetupForTests => (_cashiers.Rows.Count, _boxes.Rows.Count);
    public ShiftReportsPanel ReportsForTests => _reports;

    public void RefreshData()
    {
        if (_services.CurrentUser is not { } user)
            return;
        CashierUi.Try(this, () =>
        {
            var shifts = _services.CashierShifts;
            _vouchers = shifts.ListShifts(user, new CashierShiftQuery(HandoverStatus: HandoverStatuses.Pending));
            _setups = shifts.ListCashiers(user);
            _allBoxes = shifts.ListBoxes(user);
            var position = shifts.GetPosition(user);

            // A row per currency; every row opens the whole voucher.
            var rows = _vouchers.SelectMany(s => s.Handover!.Lines.Select(l => (Shift: s, Line: l))).ToList();
            CashierUi.Fill(_pending, rows.Select(x => new[]
            {
                x.Shift.Handover!.VoucherNumber, x.Shift.CashierName, x.Shift.ShiftNumber, CashierShiftReports.Time(x.Shift.ClosedAtUtc), x.Line.CurrencyCode,
                Money.Format(x.Line.ExpectedMinor, x.Line.CurrencyCode), Money.Format(x.Line.CountedMinor, x.Line.CurrencyCode),
                CashierShiftRules.DifferenceText(x.Line.DifferenceMinor, x.Line.CurrencyCode), Money.Format(x.Line.HandoverMinor, x.Line.CurrencyCode),
                x.Line.DifferenceReason ?? "—", x.Shift.Handover.CashierNotes ?? "—"
            }), rows.Select(x => x.Shift).ToList());
            _pendingNote.Text = PopupStyle.Rtl((_vouchers.Count == 0 ? "لا توجد سندات بانتظار الاعتماد." : $"سندات بانتظار الاعتماد: {_vouchers.Count}")
                + "\nنقد مع الكاشيرين: " + Sums(position, p => p.WithCashiersMinor)
                + "\nعهد لورديات قادمة: " + Sums(position, p => p.ReservedMinor)
                + "\nبانتظار الاعتماد: " + Sums(position, p => p.AwaitingMinor)
                + "\nفي الصندوق الرئيسي: " + Sums(position, p => p.MainMinor));

            CashierUi.Fill(_cashiers, _setups.Select(c => new[]
            {
                HumanIdRules.FormatNameWithCode(c.FullName, c.UserCode), c.IsActivated ? "مفعّل" : "غير مفعّل (الصندوق المشترك)",
                c.Boxes.Count == 0 ? "—" : string.Join("، ", c.Boxes.Select(b => b.CurrencyCode)), c.OpenShiftNumber ?? "—", c.PendingHandovers.ToString()
            }), _setups);
            CashierUi.Fill(_boxes, _allBoxes.Select(b => new[]
            {
                b.NameAr, b.CurrencyCode, b.CashierName ?? "—", Money.Format(b.AvailableMinor, b.CurrencyCode),
                b.PendingFloats.Count == 0 ? "—" : string.Join(" + ", b.PendingFloats.Select(f => Money.Format(f.AmountMinor, b.CurrencyCode))),
                Money.Format(b.AwaitingMinor, b.CurrencyCode),
                b.MainAccountName, b.IsActive ? "نشط" : "موقوف"
            }), _allBoxes);
            _boxesNote.Text = PopupStyle.Rtl("أنشئ صندوقاً لكل عملة، ثم عيّنه لكاشير، ثم فعّل نظام الورديات له.\nلا تُفتح وردية دون عهدة افتتاحية تعتمدها أنت. سجّلها مسبقاً إن كنت ستغيب: عهدة لكل وردية. بقية الموظفين يستمرون على الصندوق المشترك.");
        });
        _reports.RefreshData();
    }

    /// <summary>Points at every row of a pending voucher, one per currency. False when it has been decided since.</summary>
    public bool ShowHandover(string handoverId)
    {
        _tabs.SelectPage(0);
        RefreshData();
        return AttentionFlash.Rows(_pending, _pending.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Tag is CashierShift { Handover: { } voucher } && voucher.Id == handoverId).Select(r => r.Index).ToList());
    }

    private static string Sums(IEnumerable<CustodyPosition> position, Func<CustodyPosition, long> amount) =>
        string.Join(" · ", position.Select(p => Money.Format(amount(p), p.CurrencyCode)));

    // ── Dialogs ─────────────────────────────────────────────────────────────

    public FieldsForm NewBoxForm()
    {
        var manager = _services.CurrentUser!;
        var currencies = CashierShiftRules.Currencies;
        var mains = _services.CashierShifts.ListMainAccounts(manager);
        var requestId = Guid.NewGuid().ToString("D");
        KryptonTextBox name = null!;
        KryptonComboBox currency = null!, main = null!;
        List<FinancialAccount> offered = [];
        var form = new FieldsForm("صندوق كاشير جديد", "حفظ الصندوق", () => _services.CashierShifts.CreateBox(new CashierBoxCreateRequest
        {
            NameAr = name.Text, CurrencyCode = currencies[currency.SelectedIndex].Symbol, ActingUserId = manager.Id,
            ClientRequestId = requestId, MainFinancialAccountId = main.SelectedIndex >= 0 && main.SelectedIndex < offered.Count ? offered[main.SelectedIndex].Id : null
        }));
        name = form.AddText("اسم الصندوق");
        currency = form.AddChoice("العملة", currencies.Select(c => c.Symbol));
        main = form.AddChoice("يُسلَّم إلى", []);

        void Offer()
        {
            var symbol = currencies[currency.SelectedIndex].Symbol;
            offered = mains.Where(a => CurrencyCatalog.Same(a.CurrencyCode ?? Money.DefaultSymbol, symbol)
                && (a.IsForeign || a.Id == FinancialAccountPaymentRules.SharedCashboxAccountId)).ToList();
            main.Items.Clear();
            foreach (var account in offered)
                main.Items.Add(account.NameAr);
            if (offered.Count == 0)
                main.Items.Add("سيُنشأ صندوق رئيسي بهذه العملة");
            main.SelectedIndex = 0;
        }
        currency.SelectedIndexChanged += (_, _) => Offer();
        Offer();
        return form;
    }

    public FieldsForm AssignForm(CashierBox box)
    {
        KryptonComboBox cashier = null!;
        var form = new FieldsForm("تعيين صندوق", "حفظ التعيين", () => _services.CashierShifts.Assign(
            box.Id, cashier.SelectedIndex > 0 ? _setups[cashier.SelectedIndex - 1].UserId : null, _services.CurrentUser!));
        form.AddNote($"{box.NameAr} ({box.CurrencyCode})");
        cashier = form.AddChoice("الكاشير", ["بلا كاشير", .. _setups.Select(s => s.FullName)], _setups.FindIndex(s => s.UserId == box.CashierUserId) + 1);
        return form;
    }

    public FieldsForm FloatForm(CashierBox box)
    {
        var moves = new List<(string Text, CashierFloatMove Move, CashierFloat? Float)> { ("اعتماد عهدة افتتاحية لوردية قادمة", CashierFloatMove.Opening, null) };
        if (box.HasOpenShift)
            moves.Add(("عهدة إضافية للوردية المفتوحة", CashierFloatMove.Addition, null));
        if (box.AvailableMinor > 0)
            moves.Add(("استرداد من النقد المتاح إلى الصندوق الرئيسي", CashierFloatMove.Return, null));
        moves.AddRange(box.PendingFloats.Select(f => ($"إلغاء العهدة {f.TransferNumber}", CashierFloatMove.Cancel, (CashierFloat?)f)));

        KryptonComboBox choice = null!;
        KryptonNumericUpDown amount = null!;
        KryptonTextBox notes = null!;
        var requestId = Guid.NewGuid().ToString("D");
        var form = new FieldsForm("عهدة الكاشير", "حفظ الحركة", () => _services.CashierShifts.MoveFloat(new CashierFloatRequest
        {
            BoxId = box.Id, AmountMinor = Money.FromDecimal(amount.Value), Move = moves[choice.SelectedIndex].Move, FloatId = moves[choice.SelectedIndex].Float?.Id,
            Notes = notes.Text, ActingUserId = _services.CurrentUser!.Id, ClientRequestId = requestId
        }));
        form.AddNote($"{box.NameAr} — {box.CashierName ?? "بلا كاشير"}\nالمتاح الآن: {Money.Format(box.AvailableMinor, box.CurrencyCode)}\n"
            + (box.PendingFloats.Count == 0 ? "لا توجد عهدة معتمدة لوردية قادمة." : "عهد معتمدة لورديات قادمة:\n" + string.Join("\n", box.PendingFloats.Select(f => f.Text)))
            + "\nكل عهدة افتتاحية تُستخدم لوردية واحدة، بالأقدم أولاً.");
        choice = form.AddChoice("الحركة", moves.Select(m => m.Text));
        amount = form.AddAmount($"المبلغ ({box.CurrencyCode})", 0);
        notes = form.AddText("ملاحظات");
        choice.SelectedIndexChanged += (_, _) =>
        {
            var cancelled = moves[choice.SelectedIndex].Float;
            amount.Enabled = cancelled is null;
            if (cancelled is not null)
                amount.Value = Money.ToDecimal(cancelled.AmountMinor);
        };
        return form;
    }

    public FieldsForm EditForm(CashierBox box)
    {
        KryptonComboBox state = null!;
        var form = new FieldsForm("تعديل صندوق كاشير", "حفظ", () => _services.CashierShifts.UpdateBox(
            box, state.SelectedIndex == 0, _services.CurrentUser!));
        form.AddNote($"{box.NameAr} ({box.CurrencyCode})");
        state = form.AddChoice("الحالة", ["نشط", "موقوف"], box.IsActive ? 0 : 1);
        return form;
    }

    // ── Actions ─────────────────────────────────────────────────────────────

    private void ToggleCashier()
    {
        if (_cashiers.CurrentRow?.Tag is not CashierSetup cashier)
        {
            CashierUi.Hint(this, "اختر كاشيراً من الجدول أولاً.");
            return;
        }
        var question = cashier.IsActivated
            ? $"إيقاف نظام الورديات لـ {cashier.FullName}؟ سيعود إلى الصندوق المشترك."
            : $"تفعيل نظام الورديات لـ {cashier.FullName}؟\nلن يبيع إلا بعد فتح وردية، وتدخل مبيعاته النقدية صناديقه فقط.\nيسجّل الكاشير الخروج ثم الدخول ليظهر له «ورديتي».";
        if (AppTheme.ShowRtlMessage(FindForm(), question, "نظام الورديات", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        CashierUi.Try(this, () => _services.CashierShifts.SetActivated(cashier.UserId, !cashier.IsActivated, _services.CurrentUser!));
        RefreshData();
    }

    private void OpenCashierShift()
    {
        if (_cashiers.CurrentRow?.Tag is not CashierSetup cashier)
        {
            CashierUi.Hint(this, "اختر كاشيراً من الجدول أولاً.");
            return;
        }
        if (cashier.OpenShiftNumber is null)
        {
            CashierUi.Hint(this, $"لا توجد وردية مفتوحة للكاشير {cashier.FullName}.");
            return;
        }
        var shift = _services.CashierShifts.ListShifts(_services.CurrentUser!, new CashierShiftQuery(cashier.UserId, ShiftStatus: CashierShiftStatuses.Open)).FirstOrDefault();
        CashierUi.OpenShift(this, _services, shift?.Id);
        RefreshData();
    }

    private void WithVoucher(Action<CashierShift> work)
    {
        if (_pending.CurrentRow?.Tag is CashierShift shift)
            work(shift);
        else
            CashierUi.Hint(this, _vouchers.Count == 0 ? "لا توجد سندات بانتظار الاعتماد." : "اختر سنداً من الجدول أولاً.");
    }

    private void WithBox(Action<CashierBox> work)
    {
        if (_boxes.CurrentRow?.Tag is CashierBox box)
            work(box);
        else
            CashierUi.Hint(this, _boxes.Rows.Count == 0 ? "لا يوجد صندوق بعد. اضغط «صندوق جديد» أولاً." : "اختر صندوقاً من الجدول أولاً.");
    }

    private void Show(Func<Form> create)
    {
        CashierUi.Try(this, () =>
        {
            using var form = create();
            form.ShowDialog(FindForm());
        });
        RefreshData();
    }
}
