using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>The cashier's and the manager's shift screens, from opening to approval. Amounts are in whole units.</summary>
public sealed class CashierShiftUiTests
{
    private const string Yer = Money.DefaultSymbol;
    private const string Sar = "ر.س";

    [Fact]
    public void Cashier_OpensSellsCloses_AndTheManagerApproves_ThroughTheScreens()
    {
        Run((services, admin, cashier) =>
        {
            services.CurrentUser = cashier;
            using (var main = Show(services))
            {
                var nav = Flatten(main).OfType<SidebarNavItem>().ToDictionary(i => i.Name);
                main.NavigateTo(AppNavKeys.MyShift);
                Application.DoEvents();
                Assert.True(nav["nav_my-shift"].Visible);
                Assert.False(nav["nav_cashbox"].Visible);
                Assert.False(nav["nav_cashier-boxes"].Visible);
                var mine = Assert.Single(Flatten(main).OfType<MyShiftControl>());
                Assert.Equal((false, false, false), mine.ActionsForTests);
                Assert.Contains("لم يعتمد المدير عهدة افتتاحية", mine.StatusForTests);
                Snap(main, "no-float");
                GiveFloat(services, admin, 500);
                mine.RefreshData();
                Assert.Equal((true, false, false), mine.ActionsForTests);
                Snap(main, "float-ready");
                mine.OpenConfirmed();
                Assert.Equal((false, true, false), mine.ActionsForTests);
                Assert.Contains("SHF-", mine.StatusForTests);
                Snap(main, "my-shift");
            }

            Sell(services, cashier, 1_000);
            var shift = services.CashierShifts.GetDesk(cashier).OpenShift!;
            using (var close = ShiftAmountsForm.Close(services, shift))
            {
                ShowOff(close);
                close.SetForTests(Yer, 1_400);
                close.SetForTests(Sar, 0);
                // A difference without a reason keeps the dialog open with what was typed.
                Assert.False(close.Submit(ask: false));
                Assert.Contains("سبب الفرق", close.ErrorText);
                Snap(close, "close-shift");
                close.SetForTests(Yer, 1_400, "خطأ في الباقي");
                Assert.True(close.Submit(ask: false), close.ErrorText);
                Assert.Equal(HandoverStatuses.Pending, close.Result!.Handover!.Status);
                Assert.Equal(Money.FromDecimal(1_400), close.Result.Handover.Lines.Single(l => l.CurrencyCode == Yer).HandoverMinor);
            }

            services.CurrentUser = admin;
            using (var main = Show(services))
            {
                main.NavigateTo(AppNavKeys.CashierBoxes);
                Application.DoEvents();
                var boxes = Assert.Single(Flatten(main).OfType<CashierBoxesControl>());
                Assert.Equal((1, 2), (boxes.PendingForTests, boxes.SetupForTests.Boxes));
                Assert.DoesNotContain(Flatten(main).OfType<MyShiftControl>(), _ => true);
                Snap(main, "pending");
                var tabs = Flatten(boxes).OfType<PharmacyTabHost>().Single();
                tabs.SelectPage(1);
                Application.DoEvents();
                Snap(main, "setup");
                tabs.SelectPage(2);
                Application.DoEvents();
                Snap(main, "reports");
                foreach (var title in CashierShiftReports.ManagerTitles)
                {
                    boxes.ReportsForTests.SelectReportForTests(title);
                    if (title != CashierShiftReports.MainMovements)
                        Assert.True(boxes.ReportsForTests.RowCountForTests > 0, title);
                }
                using var add = boxes.NewBoxForm();
                ShowOff(add);
                Assert.False(add.Submit(ask: false));
                Snap(add, "new-box");
                GiveFloat(services, admin, 250);
                using var give = boxes.FloatForm(services.CashierShifts.ListBoxes(admin)[0]);
                ShowOff(give);
                Snap(give, "float");
                using var edit = boxes.EditForm(services.CashierShifts.ListBoxes(admin)[0]);
                ShowOff(edit);
                Snap(edit, "edit-box");
            }

            var waiting = services.CashierShifts.GetShift(admin, shift.Id);
            using (var approve = ShiftAmountsForm.Approve(services, waiting))
            {
                ShowOff(approve);
                Snap(approve, "approve");
                approve.SetForTests(Yer, 1_300);
                Assert.False(approve.Submit(ask: false));
                approve.SetNotesForTests("نقص عند الاستلام");
                Assert.True(approve.Submit(ask: false), approve.ErrorText);
            }
            using var detail = new ShiftDetailForm(services, shift.Id);
            ShowOff(detail);
            Snap(detail, "detail");
            Assert.True(detail.OffersForTests("إيصال الاعتماد"));
            Assert.False(detail.OffersForTests("اعتماد السند"));
            Assert.Contains(HandoverStatuses.Label(HandoverStatuses.Approved), detail.SummaryForTests);
            Assert.Equal(Money.FromDecimal(100_550),
                services.CashierShifts.GetPosition(admin).Single(p => p.CurrencyCode == Yer).MainMinor);
        });
    }

    [Fact]
    public void CashierSeesOnlyOwnBoxesAtCheckout_AndNoneWithoutAShift()
    {
        Run((services, admin, cashier) =>
        {
            services.CurrentUser = cashier;
            Assert.Empty(services.FinancialAccounts.ListForPayment(services.CurrentUser!, PaymentMethods.Cash, allowForeign: true));
            GiveFloat(services, admin, 100);
            services.CashierShifts.OpenShift(cashier, "s");
            Assert.Equal([Yer, Sar], services.FinancialAccounts.ListForPayment(services.CurrentUser!, PaymentMethods.Cash, allowForeign: true).Select(a => a.CurrencyCode ?? Yer));

            // The manager may refund from the open drawer but is never offered it for anything else.
            services.CurrentUser = admin;
            var own = services.CashierShifts.ListBoxes(admin).Select(b => b.FinancialAccountId).ToList();
            Assert.DoesNotContain(services.FinancialAccounts.ListForPayment(services.CurrentUser!, PaymentMethods.Cash, allowForeign: true), a => own.Contains(a.Id));
            Assert.Equal(2, services.FinancialAccounts.ListForPayment(services.CurrentUser!, PaymentMethods.Cash, allowForeign: true, forRefund: true).Count(a => own.Contains(a.Id)));
            Assert.DoesNotContain(services.FinancialAccounts.ListForTransfer(admin), a => own.Contains(a.Id));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Papers_SayWhoWhatAndHowMuch_AndFitThePage(bool thermal)
    {
        Run((services, admin, cashier) =>
        {
            GiveFloat(services, admin, 200);
            var shift = services.CashierShifts.OpenShift(cashier, "s");
            Sell(services, cashier, 1_000);
            shift = services.CashierShifts.GetDesk(cashier).OpenShift!;
            shift = services.CashierShifts.CloseShift(new ShiftCloseRequest
            {
                ShiftId = shift.Id, ActingUserId = cashier.Id, Notes = "مساءً",
                Lines = shift.Boxes.Select(b => new ShiftCountLine { BoxId = b.BoxId, CountedMinor = Math.Max(0, b.ExpectedMinor - 5_000), Reason = "عجز" }).ToList()
            });
            shift = services.CashierShifts.Approve(new HandoverApproveRequest { HandoverId = shift.Handover!.Id, ActingUserId = admin.Id });
            var context = PrintedLines.Context(thermal);
            var statement = CashierShiftReports.Build(services, CashierShiftReports.History, new CashierShiftQuery(cashier.Id)).Table;
            var papers = new (PrintSheet Sheet, string[] Says)[]
            {
                (PrintDocuments.ShiftOpening(shift, context), ["سند فتح وردية", shift.ShiftNumber, "صندوق أحمد", "مصدر العهدة", shift.OpeningFloats[0].Text]),
                (PrintDocuments.ShiftClosing(shift, context), ["تقرير إغلاق وردية", "العهدة الافتتاحية: 200.00 ر.ي", "المتوقع (ر.ي): 1,200.00 ر.ي", "المعدود: 1,150.00 ر.ي", "عجز 50.00 ر.ي"]),
                (PrintDocuments.Handover(shift, shift.Handover!, context), ["سند تسليم وردية", shift.Handover!.VoucherNumber, "1,150.00 ر.ي"]),
                (PrintDocuments.HandoverApproval(shift, shift.Handover!, context), ["إيصال استلام وردية", "استلمه: " + admin.FullName, shift.Handover!.JournalEntryNumber!]),
                (PrintDocuments.Report(statement, context), ["كشف ورديات: " + cashier.FullName, shift.ShiftNumber])
            };
            foreach (var (sheet, says) in papers)
            {
                var text = PopupStyle.Plain(string.Join("\n", sheet.TextLines())).Replace('\u00A0', ' ');
                Assert.All(says, s => Assert.Contains(s, text));
                Assert.Equal(sheet.Title.StartsWith("كشف") ? PrintPaper.A4Landscape : thermal ? PrintPaper.Thermal80 : PrintPaper.A5, sheet.Paper);
                var (width, _) = PrintedLines.Content(sheet);
                Assert.All(PrintedLines.Drawn(sheet).SelectMany(p => p), l => Assert.True(l.Place.Left >= -1 && l.Place.Right <= width + 1, $"{sheet.Title}: {l.Text}"));
                SnapPaper(sheet, $"{(thermal ? "thermal" : "a5")}-{Array.FindIndex(papers, p => p.Sheet == sheet)}");
            }
        });
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    [Fact]
    public void HandoverNotification_MarksItsOwnVoucher_UntilItIsDecided()
    {
        Run((services, admin, cashier) =>
        {
            GiveFloat(services, admin, 200);
            var shift = services.CashierShifts.OpenShift(cashier, "s");
            shift = services.CashierShifts.CloseShift(new ShiftCloseRequest
            {
                ShiftId = shift.Id, ActingUserId = cashier.Id,
                Lines = shift.Boxes.Select(b => new ShiftCountLine { BoxId = b.BoxId, CountedMinor = b.ExpectedMinor }).ToList()
            });
            using var main = Show(services);
            var messages = new List<string>();
            main.SearchMessageForTests = messages.Add;
            var notice = new Notification { Id = "n", Type = NotificationTypes.HandoverPending, EntityId = shift.Handover!.Id, IsRead = true };

            AttentionFlash.LastForTests = null;
            main.OpenNotificationForTests(notice);
            Assert.IsType<CashierBoxesControl>(main.ScreenForTests);
            var (target, row) = AttentionFlash.LastForTests!.Value;
            var marked = Assert.IsAssignableFrom<DataGridView>(target).Rows[row];
            Assert.True(marked.Selected);
            Assert.Equal(shift.Handover.Id, Assert.IsType<CashierShift>(marked.Tag).Handover!.Id);
            Assert.Empty(messages);

            services.CashierShifts.Approve(new HandoverApproveRequest { HandoverId = shift.Handover.Id, ActingUserId = admin.Id });
            AttentionFlash.LastForTests = null;
            main.OpenNotificationForTests(notice);
            Assert.Null(AttentionFlash.LastForTests);
            Assert.Single(messages);
        });
    }

    private static void GiveFloat(AppServices services, User admin, decimal amount) => services.CashierShifts.MoveFloat(new CashierFloatRequest
    {
        BoxId = services.CashierShifts.ListBoxes(admin).Single(b => b.CurrencyCode == Yer).Id, AmountMinor = Money.FromDecimal(amount), ActingUserId = admin.Id
    });

    private static void Sell(AppServices services, User cashier, decimal price)
    {
        var medicine = services.Medicines.Search("").First();
        services.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = cashier.Id, PaidAmountMinor = Money.FromDecimal(price),
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = Money.FromDecimal(price) }]
        });
    }

    private static MainForm Show(AppServices services)
    {
        var main = new MainForm(services) { StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400), Size = new Size(1366, 768) };
        main.Show();
        Application.DoEvents();
        return main;
    }

    private static void ShowOff(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-2400, -2400);
        form.Show();
        form.Location = new Point(-2400, -2400);
        Application.DoEvents();
    }

    /// <summary>Pictures for a person to look at; only when a folder is named.</summary>
    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        Application.DoEvents();
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static void SnapPaper(PrintSheet sheet, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        var (width, height) = PrintedLines.Content(sheet);
        var shown = Math.Min(height, 1_000);
        using var layout = new PrintLayout(sheet, width, height);
        using var bitmap = new Bitmap((int)width + 20, (int)shown + 20);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        layout.Draw(g, 0, 10, 10, height, smooth: true);
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
            foreach (var nested in Flatten(child))
                yield return nested;
    }

    private static void Run(Action<AppServices, User, User> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_shift_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                var admin = services.Users.Authenticate("admin", "1234")!;
                services.CurrentUser = admin;
                services.Cashbox.ConfirmOpening(new OpeningConfirmRequest { CountedCashMinor = Money.FromDecimal(100_000), ActingUserId = admin.Id, ClientRequestId = "open" });
                var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء", SalePriceMinor = 100, IsActive = true }, admin.Id);
                services.Medicines.AddOrAdjustBatch(medicine.Id, "B", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 100, 10,
                    StockMovementTypes.Adjustment, actingUserId: admin.Id);
                var created = services.Users.Create("shift-ui", "1234", "أحمد الكاشير", UserRoles.Cashier, actingUserId: admin.Id);
                foreach (var currency in new[] { Yer, Sar })
                {
                    var box = services.CashierShifts.CreateBox(new CashierBoxCreateRequest { NameAr = "صندوق أحمد " + currency, CurrencyCode = currency, ActingUserId = admin.Id });
                    services.CashierShifts.Assign(box.Id, created.Id, admin);
                }
                services.CashierShifts.SetActivated(created.Id, true, admin);
                body(services, admin, services.Users.Authenticate("shift-ui", "1234")!);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار شاشات الورديات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // A leftover temporary file does not matter.
            }
        }
    }
}
