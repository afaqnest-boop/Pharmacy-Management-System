using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Cashier boxes, shifts and handover vouchers. Letters are the acceptance scenarios. Amounts are in whole units.</summary>
public sealed class CashierShiftTests
{
    private const string Yer = Money.DefaultSymbol;
    private const string Sar = "ر.س";
    private const string Usd = "$";
    private static long M(decimal amount) => Money.FromDecimal(amount);

    // ── A: normal operation ─────────────────────────────────────────────────

    [Fact]
    public void A_ThreeCurrencies_FromOpeningToApproval_Reconcile()
    {
        using var w = new World(Yer, Sar, Usd);
        w.Float(Yer, 5_000);
        var shift = w.Open();
        Assert.Equal(M(5_000), Box(shift, Yer).OpeningMinor);

        w.Sell(1_000);
        w.Sell(3_000, Sar, 10);          // 4,000 riyals: 1,000 back
        w.Sell(1_500, Usd, 1);           // exact
        w.Sell(700, method: PaymentMethods.Card);
        w.Sell(900, method: PaymentMethods.BankTransfer);
        var customer = w.Fx.SaveCustomer(new Customer { Name = "آجل" });
        w.Sell(2_000, customer: customer, paid: 500);

        var live = w.Desk().OpenShift!;
        Assert.Equal((M(5_500), M(10), M(1)), (Box(live, Yer).ExpectedMinor, Box(live, Sar).ExpectedMinor, Box(live, Usd).ExpectedMinor));
        Assert.Equal((6, M(9_100), M(700), M(900), M(1_500)),
            (live.Totals.SalesCount, live.Totals.SalesNetMinor, live.Totals.CardMinor, live.Totals.BankMinor, live.Totals.CreditMinor));
        Assert.Equal(M(6_000), live.Totals.CashMinor);
        Assert.Equal(M(1_000), Box(live, Yer).ChangeOutMinor);

        var mainBefore = w.Main(Yer);
        var closed = w.Close(live);
        Assert.Equal(HandoverStatuses.Pending, closed.Handover!.Status);
        Assert.Equal(mainBefore, w.Main(Yer));
        Assert.Equal((0L, M(5_500), M(95_000)), w.Position(Yer));

        var approved = w.Approve(closed);
        Assert.Equal(HandoverStatuses.Approved, approved.Handover!.Status);
        Assert.Equal(w.Fx.Admin.Id, approved.Handover.DecidedByUserId);
        Assert.Equal((0L, 0L, M(100_500)), w.Position(Yer));
        Assert.Equal((0L, 0L, M(10)), w.Position(Sar));
        Assert.Equal((0L, 0L, M(1)), w.Position(Usd));
        Assert.Equal(closed.Totals.SalesNetMinor, approved.Totals.SalesNetMinor);
        w.Healthy();
    }

    // ── B and C: several shifts, manager away ───────────────────────────────

    [Fact]
    public void B_TwoShiftsInOneDay_StaySeparate()
    {
        using var w = new World(Yer);
        w.Open();
        w.Sell(1_000);
        var morning = w.Close(w.Desk().OpenShift!);
        var evening = w.Open();
        Assert.Equal(0, Box(evening, Yer).ExpectedMinor);
        w.Sell(400);
        evening = w.Close(w.Desk().OpenShift!);

        Assert.NotEqual(morning.ShiftNumber, evening.ShiftNumber);
        Assert.Equal((M(1_000), M(400)), (Box(morning, Yer).ExpectedMinor, Box(evening, Yer).ExpectedMinor));
        Assert.Equal((0L, M(1_400), M(100_000)), w.Position(Yer));

        // Approving one never touches the other.
        w.Approve(evening);
        Assert.Equal((0L, M(1_000), M(100_400)), w.Position(Yer));
        Assert.Equal(HandoverStatuses.Pending, w.Shifts.GetShift(morning.Id, w.Cashier.Id).Handover!.Status);
        w.Healthy();
    }

    [Fact]
    public void C_ManagerAwayThreeDays_VouchersWait_AndNoMoneyPassesToTheNextShift()
    {
        using var w = new World(Yer, Sar);
        // Approved before leaving, one for each coming shift.
        foreach (var amount in new[] { 2_000, 1_000, 500 })
            w.Move(Yer, amount, CashierFloatMove.Opening);
        var vouchers = new List<CashierShift>();
        for (var day = 1; day <= 3; day++)
        {
            var shift = w.Shifts.OpenShift(w.Cashier.Id, NewId());
            Assert.Equal(M(day == 1 ? 2_000 : day == 2 ? 1_000 : 500), Box(shift, Yer).OpeningMinor);
            Assert.Equal((shift.Id, w.Fx.Admin.Id), (Assert.Single(shift.OpeningFloats).ShiftId, shift.OpeningFloats[0].ApprovedByUserId));
            w.Sell(day * 100);
            w.Sell(3_900, Sar, 10);
            vouchers.Add(w.Close(w.Desk().OpenShift!));
        }
        Assert.Equal(CashierShiftRules.FloatRequiredMessage,
            Assert.Throws<InvalidOperationException>(() => w.Shifts.OpenShift(w.Cashier.Id, NewId())).Message);
        Assert.Equal([M(2_000), M(1_100), M(700)], vouchers.Select(v => v.Handover!.Lines.Single(l => l.CurrencyCode == Yer).HandoverMinor));
        Assert.Equal(3, w.Shifts.ListShifts(new CashierShiftQuery(HandoverStatus: HandoverStatuses.Pending), w.Fx.Admin.Id).Count);
        Assert.Equal(M(96_500), w.Main(Yer));

        foreach (var voucher in vouchers)
            w.Approve(voucher);
        Assert.Equal(M(30), w.Main(Sar));
        Assert.Equal((0L, 0L, M(100_000 - 300 + 600)), w.Position(Yer));
        Assert.Equal(3, vouchers.Select(v => v.Handover!.VoucherNumber).Distinct().Count());
        w.Healthy();
    }

    // ── D: change and rates ─────────────────────────────────────────────────

    [Fact]
    public void D_ForeignPayment_ReturnsRiyals_KeepsItsRate_AndLaterRatesChangeNothing()
    {
        using var w = new World(Yer, Sar);
        w.Float(Yer, 5_000);
        w.Open();
        var sale = w.Sell(3_600, Sar, 10);
        var before = w.Shifts.GetDesk(w.Cashier.Id).OpenShift!;
        w.Rate(Sar, 500);
        Assert.Equal(1L, w.Count($"""
            SalePayments p INNER JOIN SalePaymentAllocations a ON a.PaymentId = p.Id
            WHERE a.SaleId = '{sale.Id}' AND p.CurrencyCode = '{Sar}' AND p.ForeignMinor = {M(10)} AND p.ExchangeRate = '400' AND p.ChangeMinor = {M(400)}
            """));
        var after = w.Desk().OpenShift!;
        Assert.Equal(Box(before, Yer).ExpectedMinor, Box(after, Yer).ExpectedMinor);
        Assert.Equal((M(4_600), M(10)), (Box(after, Yer).ExpectedMinor, Box(after, Sar).ExpectedMinor));

        // An old rate is refused, a missing one too, and neither leaves a sale behind.
        var sales = w.Count("Sales");
        Assert.ThrowsAny<Exception>(() => w.Sell(3_600, Sar, 10, rate: 400));
        w.Rate(Sar, 0);
        Assert.ThrowsAny<Exception>(() => w.Sell(3_600, Sar, 10, rate: 500));
        Assert.Equal(sales, w.Count("Sales"));
        w.Healthy();
    }

    [Fact]
    public void D_WithoutEnoughRiyals_TheSaleIsRefused_EvenWhenOldMoneyWaitsForApproval()
    {
        using var w = new World(Yer, Sar);
        w.Open();
        w.Sell(5_000);
        w.Close(w.Desk().OpenShift!);
        w.Open();
        var error = Assert.Throws<InvalidOperationException>(() => w.Sell(3_600, Sar, 10));
        Assert.Contains("لا يكفي", error.Message);
        Assert.Equal(0, Box(w.Desk().OpenShift!, Sar).ExpectedMinor);
        w.Healthy();
    }

    // ── E: permissions ──────────────────────────────────────────────────────

    [Fact]
    public void E_CashierCannotSellBeforeOpening_OrReachAnythingElse()
    {
        using var w = new World(Yer, Sar);
        var other = w.AddCashier("other", Yer, Sar);
        Assert.Equal(CashierShiftRules.ShiftRequiredMessage, Assert.Throws<InvalidOperationException>(() => w.Sell(100)).Message);
        Assert.Equal(CashierShiftRules.ShiftRequiredMessage,
            Assert.Throws<InvalidOperationException>(() => w.Sell(100, method: PaymentMethods.Card)).Message);
        var shift = w.Open();
        var foreignShift = w.Open(other);

        foreach (var account in new[] { w.BoxOf(other, Yer).FinancialAccountId, FinancialAccountPaymentRules.SharedCashboxAccountId })
            Assert.Equal(CashierShiftRules.OwnBoxOnlyMessage,
                Assert.Throws<InvalidOperationException>(() => w.Sell(100, account: account)).Message);

        var id = w.Cashier.Id;
        Assert.Throws<InvalidOperationException>(() => w.Shifts.GetShift(foreignShift.Id, id));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.GetEvents(foreignShift.Id, id));
        Assert.Throws<InvalidOperationException>(() => w.Close(foreignShift, actor: id));
        Assert.All(w.Shifts.ListShifts(new CashierShiftQuery(other.Id), id), s => Assert.Equal(id, s.CashierUserId));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.ListBoxes(id));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.GetPosition(id));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.Assign(w.BoxOf(other, Yer).Id, id, id));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.SetActivated(id, false, id));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.MoveFloat(new CashierFloatRequest { BoxId = w.BoxOf(w.Cashier, Yer).Id, AmountMinor = M(1), ActingUserId = id }));

        var user = w.Fx.Users.GetById(id)!;
        Assert.True(AccessPolicy.CanOpen(user, AppNavKeys.MyShift));
        Assert.False(AccessPolicy.CanOpen(user, AppNavKeys.Cashbox));
        Assert.False(AccessPolicy.CanOpen(user, AppNavKeys.CashierBoxes));
        var offered = w.Accounts.ListForPayment(user, PaymentMethods.Cash, allowForeign: true);
        Assert.Equal(w.Shifts.GetDesk(id).Boxes.Select(b => b.FinancialAccountId).Order(), offered.Select(a => a.Id).Order());
        Assert.True(offered[0].IsDefault);
        Assert.Empty(w.Accounts.ListForPayment(w.Fx.Admin, PaymentMethods.Cash, allowForeign: true)
            .Where(a => CashierCustodyIds(w).Contains(a.Id)));
        _ = shift;
    }

    [Fact]
    public void E_OnlyTheManagerApproves_AndRefundsAreForManagers()
    {
        using var w = new World(Yer);
        var assistant = w.Fx.Users.Create("asst", "1234", "مساعد", UserRoles.AssistantManager,
            allowedTabs: AppNavKeys.Serialize(AppNavKeys.AdminDefaults.Except([AppNavKeys.CashierBoxes])), actingUserId: w.Fx.Admin.Id);
        w.Open();
        var sale = w.Sell(1_000);
        Assert.Throws<InvalidOperationException>(() => w.Refund(sale, w.Cashier.Id, null));
        w.Refund(sale, assistant.Id, w.BoxOf(w.Cashier, Yer).FinancialAccountId);
        var live = w.Desk().OpenShift!;
        Assert.Equal((0L, M(1_000)), (Box(live, Yer).ExpectedMinor, Box(live, Yer).RefundOutMinor));
        Assert.Equal((M(1_000), 1), (live.Totals.CashRefundMinor, live.Totals.SalesCount));

        w.Sell(500);
        var closed = w.Close(w.Desk().OpenShift!);
        foreach (var user in new[] { w.Cashier.Id, assistant.Id })
        {
            Assert.Throws<InvalidOperationException>(() => w.Approve(closed, user));
            Assert.Throws<InvalidOperationException>(() => w.Shifts.Return(closed.Handover!.Id, "x", user, NewId()));
        }
        Assert.Equal(0L, w.Count("JournalEntries WHERE SourceType = 'ShiftHandover'"));
        w.Healthy();
    }

    [Fact]
    public void E_GenericMoneyScreensCannotMoveACashierBox()
    {
        using var w = new World(Yer, Sar);
        w.Open();
        w.Sell(1_000);
        w.Float(Yer, 500);
        var box = w.BoxOf(w.Cashier, Yer);
        var transfers = new FinancialTransferRepository(w.Fx.Factory, w.Fx.UnitOfWork);
        var blocked = Assert.Throws<InvalidOperationException>(() => transfers.Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = box.FinancialAccountId, ToFinancialAccountId = FinancialAccountPaymentRules.SharedCashboxAccountId,
            AmountMinor = M(10), ActingUserId = w.Fx.Admin.Id, ClientRequestId = NewId()
        }));
        Assert.Equal(CashierShiftRules.BoxProtectedMessage, blocked.Message);
        var issued = Assert.Single(transfers.List(DateTime.Today, DateTime.Today), t => t.AmountMinor == M(500));
        Assert.Throws<InvalidOperationException>(() => transfers.Reverse(new FinancialTransferReverseRequest
        {
            TransferId = issued.Id, Reason = "x", ActingUserId = w.Fx.Admin.Id, ClientRequestId = NewId()
        }));
        Assert.Throws<InvalidOperationException>(() => w.Cash.RecordCount(new CashCountRequest
        {
            FinancialAccountId = w.BoxOf(w.Cashier, Sar).FinancialAccountId, CountedMinor = 0, ActingUserId = w.Fx.Admin.Id, ClientRequestId = NewId()
        }));
        // Even a direct journal entry is refused.
        Assert.Throws<InvalidOperationException>(() => w.Fx.UnitOfWork.ExecuteImmediate((conn, tx) =>
        {
            LedgerWriter.Post(conn, tx, new JournalEntryDraft
            {
                SourceType = JournalSourceTypes.CashVoucher, SourceId = NewId(), Description = "x", ResponsibleUserId = w.Fx.Admin.Id,
                Lines = PostingRules.FinancialTransfer(box.AccountCode, PaymentMethods.Cash, AccountCodes.Cash, PaymentMethods.Cash, M(1))
            });
        }));
        w.Healthy();
    }

    // ── F: integrity ────────────────────────────────────────────────────────

    [Fact]
    public async Task F_ApprovalPostsOnce_ForRepeatsAndForTwoDevicesAtOnce()
    {
        using var w = new World(Yer);
        w.Open();
        w.Sell(1_000);
        var closed = w.Close(w.Desk().OpenShift!);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => OwnThread.Run(() =>
        {
            try { w.Approve(closed); return true; }
            catch (Exception ex) when (ex is InvalidOperationException or SqliteException) { return false; }
        })));
        Assert.Single(outcomes, ok => ok);
        Assert.Equal(CashierShiftRules.AlreadyApprovedMessage, Assert.Throws<InvalidOperationException>(() => w.Approve(closed)).Message);
        Assert.Equal(1L, w.Count("JournalEntries WHERE SourceType = 'ShiftHandover'"));
        Assert.Equal(M(101_000), w.Main(Yer));

        w.Open();
        w.Sell(200);
        var second = w.Close(w.Desk().OpenShift!);
        var request = new HandoverApproveRequest { HandoverId = second.Handover!.Id, ActingUserId = w.Fx.Admin.Id };
        Assert.Equal(w.Shifts.Approve(request).Handover!.JournalEntryId, w.Shifts.Approve(request).Handover!.JournalEntryId);
        Assert.Equal(M(101_200), w.Main(Yer));
        w.Healthy();
    }

    [Theory]
    [InlineData("open")]
    [InlineData("close")]
    [InlineData("handover")]
    [InlineData("approve")]
    public void F_AnInterruptedStep_LeavesNothing_AndCanBeRepeated(string point)
    {
        using var w = new World(Yer);
        CashierShiftRepository.FaultForTests.Value = p => { if (p == point) throw new IOException("انقطاع"); };
        try
        {
            if (point == "open")
            {
                Assert.Throws<IOException>(() => w.Open());
                Assert.Equal((0L, 0L), (w.Count("CashierShifts"), w.Count("CashierShiftBoxes")));
                Assert.Single(w.BoxOf(w.Cashier, Yer).PendingFloats);
            }
            else
            {
                w.Open();
                w.Sell(1_000);
                if (point == "approve")
                {
                    var closed = w.Close(w.Desk().OpenShift!);
                    Assert.Throws<IOException>(() => w.Approve(closed));
                    Assert.Equal((0L, M(1_000), M(100_000)), w.Position(Yer));
                    Assert.Equal(0L, w.Count("JournalEntries WHERE SourceType = 'ShiftHandover'"));
                    Assert.Null(w.Shifts.GetShift(closed.Id, w.Fx.Admin.Id).Handover!.Lines[0].ReceivedMinor);
                }
                else
                {
                    Assert.Throws<IOException>(() => w.Close(w.Desk().OpenShift!));
                    Assert.NotNull(w.Desk().OpenShift);
                    Assert.Equal(0L, w.Count("ShiftHandovers"));
                }
            }
        }
        finally
        {
            CashierShiftRepository.FaultForTests.Value = null;
        }
        if (point == "open")
            w.Open();
        var open = w.Desk().OpenShift;
        var shift = open is null ? w.Shifts.ListShifts(new CashierShiftQuery(), w.Fx.Admin.Id)[0] : w.Close(open);
        w.Approve(shift);
        w.Healthy();
    }

    [Fact]
    public void F_Shortage_NeedsAReason_StaysVisible_AndIsBookedAtApproval()
    {
        using var w = new World(Yer, Sar);
        w.Open();
        w.Sell(4_000);
        w.Sell(4_000, Sar, 10);
        var live = w.Desk().OpenShift!;
        Assert.Throws<ArgumentException>(() => w.Close(live, new() { [Yer] = 3_900, [Sar] = 11 }, reason: null));
        var closed = w.Close(live, new() { [Yer] = 3_900, [Sar] = 11 }, "خطأ في العد");
        Assert.Equal((-M(100), M(1)), (Box(closed, Yer).DifferenceMinor!.Value, Box(closed, Sar).DifferenceMinor!.Value));
        // The ledger still says what the cashier must hold: nothing is corrected silently.
        Assert.Equal(M(4_000), w.BoxOf(w.Cashier, Yer).LedgerMinor);
        Assert.Equal(0, w.Ledger(AccountCodes.CashShort));

        // The manager receives another 50 less than declared and must explain it.
        var riyals = closed.Handover!.Lines.Single(l => l.CurrencyCode == Yer).BoxId;
        var request = new HandoverApproveRequest
        {
            HandoverId = closed.Handover.Id, ActingUserId = w.Fx.Admin.Id, ReceivedMinor = new() { [riyals] = M(3_850) }
        };
        Assert.Throws<ArgumentException>(() => w.Shifts.Approve(request));
        request.Notes = "ورقة تالفة";
        w.Shifts.Approve(request);
        Assert.Equal((M(103_850), M(11)), (w.Main(Yer), w.Main(Sar)));
        Assert.Equal((M(150), -M(400)), (w.Ledger(AccountCodes.CashShort), w.Ledger(AccountCodes.CashOver)));
        Assert.Equal((0L, 0L), (w.BoxOf(w.Cashier, Yer).LedgerMinor, w.BoxOf(w.Cashier, Sar).LedgerMinor));
        w.Healthy();
    }

    [Fact]
    public void F_ReturnedVoucher_IsReplaced_NotRewritten()
    {
        using var w = new World(Yer);
        w.Open();
        w.Sell(1_000);
        var closed = w.Close(w.Desk().OpenShift!, new() { [Yer] = 900 }, "عجز");
        Assert.Throws<ArgumentException>(() => w.Shifts.Return(closed.Handover!.Id, " ", w.Fx.Admin.Id, NewId()));
        w.Shifts.Return(closed.Handover!.Id, "أعد العد", w.Fx.Admin.Id, NewId());
        Assert.Throws<InvalidOperationException>(() => w.Approve(closed));
        Assert.Single(w.Desk().ToCorrect);
        Assert.Equal((0L, M(1_000), M(100_000)), w.Position(Yer));

        var fixedShift = w.Shifts.Resubmit(new HandoverResubmitRequest
        {
            HandoverId = closed.Handover.Id, ActingUserId = w.Cashier.Id,
            Lines = [new ShiftCountLine { BoxId = closed.Boxes[0].BoxId, CountedMinor = M(1_000) }]
        });
        Assert.Equal(2, fixedShift.Handovers.Count);
        Assert.Equal((HandoverStatuses.Returned, M(900)), (fixedShift.Handovers[0].Status, fixedShift.Handovers[0].Lines[0].HandoverMinor));
        Assert.Equal((2, 0L), (fixedShift.Handover!.RevisionNo, fixedShift.Handover.Lines[0].DifferenceMinor));
        Assert.Equal(M(900), Box(fixedShift, Yer).CountedMinor);
        w.Approve(fixedShift);
        Assert.Equal(M(101_000), w.Main(Yer));
        Assert.Contains(w.Shifts.GetEvents(closed.Id, w.Cashier.Id), e => e.EventType == CashierEventTypes.HandoverReturned);
        w.Healthy();
    }

    [Fact]
    public void F_ClosedShiftAndDecidedVoucher_CannotBeChangedOrDeleted_EvenWithSql()
    {
        using var w = new World(Yer);
        w.Open();
        w.Sell(1_000);
        var closed = w.Close(w.Desk().OpenShift!);
        Assert.Equal(CashierShiftRules.ShiftAlreadyClosedMessage, Assert.Throws<InvalidOperationException>(() => w.Close(closed)).Message);
        Assert.Throws<InvalidOperationException>(() => w.Sell(10));
        w.Approve(closed);
        using var conn = w.Fx.Factory.OpenConnection();
        foreach (var sql in new[]
                 {
                     "UPDATE CashierShifts SET CashierNotes = 'x';", "DELETE FROM CashierShifts;",
                     "UPDATE CashierShiftBoxes SET CountedMinor = 1;", "DELETE FROM CashierShiftBoxes;",
                     "UPDATE ShiftHandovers SET Status = 'Pending', DecidedAtUtc = NULL;", "DELETE FROM ShiftHandovers;",
                     "UPDATE ShiftHandoverLines SET ReceivedMinor = 1;", "UPDATE ShiftHandoverLines SET BookMinor = 1;", "DELETE FROM ShiftHandoverLines;",
                     "DELETE FROM CashierShiftEntries;", "UPDATE CashierEvents SET Notes = 'x';", "DELETE FROM CashierEvents;",
                     $"INSERT INTO CashierShiftEntries SELECT Id, '{closed.Id}', '' FROM JournalEntries WHERE SourceType = 'ShiftHandover';"
                 })
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            Assert.ThrowsAny<SqliteException>(() => cmd.ExecuteNonQuery());
        }
    }

    [Fact]
    public async Task F_OpeningAndClosingTwice_GivesOneShiftAndOneVoucher()
    {
        using var w = new World(Yer);
        w.Move(Yer, 10, CashierFloatMove.Opening);
        w.Move(Yer, 20, CashierFloatMove.Opening);
        var opened = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => OwnThread.Run(() =>
        {
            try { w.Shifts.OpenShift(w.Cashier.Id, NewId()); return true; }
            catch (Exception ex) when (ex is InvalidOperationException or SqliteException) { return false; }
        })));
        Assert.Single(opened, ok => ok);
        Assert.Equal((1L, 1L), (w.Count("CashierFloats WHERE ShiftId IS NOT NULL"), w.Count("CashierFloats WHERE ShiftId IS NULL")));
        w.Sell(100);
        var shift = w.Desk().OpenShift!;
        var request = w.CloseRequest(shift);
        Assert.Equal(w.Shifts.CloseShift(request).Handover!.Id, w.Shifts.CloseShift(request).Handover!.Id);
        Assert.Equal(1L, w.Count("ShiftHandovers"));

        // A sale between counting and saving makes the count out of date.
        var next = w.Open();
        w.Sell(50);
        Assert.Equal(CashierShiftRules.ExpectedChangedMessage, Assert.Throws<InvalidOperationException>(() => w.Close(next)).Message);
    }

    [Fact]
    public void ManagerCanCloseForAnAbsentCashier_OnlyWithAReason_AndSwitchOffWhenEmpty()
    {
        using var w = new World(Yer);
        w.Float(Yer, 300);
        w.Open();
        w.Sell(100);
        var id = w.Cashier.Id;
        Assert.Throws<InvalidOperationException>(() => w.Shifts.SetActivated(id, false, w.Fx.Admin.Id));
        var shift = w.Desk().OpenShift!;
        Assert.Throws<ArgumentException>(() => w.Close(shift, actor: w.Fx.Admin.Id));
        var closed = w.Close(shift, actor: w.Fx.Admin.Id, notes: "غادر الكاشير");
        Assert.Equal(w.Fx.Admin.Id, closed.ClosedByUserId);
        Assert.Throws<InvalidOperationException>(() => w.Shifts.SetActivated(id, false, w.Fx.Admin.Id));
        w.Approve(closed);
        w.Shifts.SetActivated(id, false, w.Fx.Admin.Id);

        // Back on the shared cashbox, with the shift history still readable.
        w.Sell(70);
        Assert.Equal(M(100_170), w.Main(Yer));
        Assert.Single(w.Shifts.ListShifts(new CashierShiftQuery(), id));
        w.Healthy();
    }

    [Fact]
    public void DebtCollectedLater_BelongsToTheShiftThatReceivedIt_AndRefundsAfterClosingLeaveTheOldShiftAlone()
    {
        using var w = new World(Yer);
        var customer = w.Fx.SaveCustomer(new Customer { Name = "آجل" });
        w.Open();
        var credit = w.Sell(1_000, customer: customer, paid: 0);
        var paid = w.Sell(600);
        var first = w.Close(w.Desk().OpenShift!);
        Assert.Equal((M(600), M(1_000)), (Box(first, Yer).ExpectedMinor, first.Totals.CreditMinor));

        var cashBox = w.BoxOf(w.Cashier, Yer).FinancialAccountId;
        Assert.Equal(CashierShiftRules.BoxClosedMessage,
            Assert.Throws<InvalidOperationException>(() => w.Refund(paid, w.Fx.Admin.Id, cashBox)).Message);
        w.Refund(paid, w.Fx.Admin.Id, null);
        Assert.Equal(M(99_400), w.Main(Yer));

        w.Open();
        w.Fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id, AmountMinor = M(400), RecordedByUserId = w.Cashier.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = credit.Id, AmountMinor = M(400) }]
        });
        var second = w.Close(w.Desk().OpenShift!);
        Assert.Equal((M(400), M(400), 0), (Box(second, Yer).ExpectedMinor, second.Totals.DebtCollectedMinor, second.Totals.SalesCount));
        Assert.Null(second.Boxes[0].DifferenceReason);
        Assert.Equal(M(600), Box(w.Shifts.GetShift(first.Id, w.Cashier.Id), Yer).ExpectedMinor);
        w.Healthy();
    }

    // ── G: everyone else ────────────────────────────────────────────────────

    [Fact]
    public void G_OtherCashiers_KeepTheSharedCashbox_AndTheMigrationKeepsEverything()
    {
        using var w = new World(Yer);
        var regular = w.Fx.Users.Create("regular", "1234", "كاشير عادي", UserRoles.Cashier, actingUserId: w.Fx.Admin.Id);
        w.Sell(1_000, by: regular);
        Assert.Equal(M(101_000), w.Main(Yer));
        Assert.Equal(0L, w.Count("CashierShiftEntries"));
        Assert.False(w.Shifts.GetDesk(regular.Id).IsActivated);
        Assert.True(AccessPolicy.CanOpen(w.Fx.Users.GetById(regular.Id), AppNavKeys.Cashbox));
        Assert.Equal(FinancialAccountPaymentRules.SharedCashboxAccountId,
            Assert.Single(w.Accounts.ListForPayment(regular, PaymentMethods.Cash)).Id);
        Assert.Throws<InvalidOperationException>(() => w.Shifts.OpenShift(regular.Id, NewId()));

        w.Open();
        w.Sell(100);
        var before = (w.Count("JournalLines"), w.Main(Yer), w.Count("Sales"), w.Count("CashierShiftEntries"), w.Count("CashierFloats"));
        using (var conn = w.Fx.Factory.OpenConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM SchemaMigrations WHERE Version >= 41;";
            cmd.ExecuteNonQuery();
        }
        w.Fx.Initializer.Initialize();
        Assert.Equal(before, (w.Count("JournalLines"), w.Main(Yer), w.Count("Sales"), w.Count("CashierShiftEntries"), w.Count("CashierFloats")));
        Assert.Equal(1L, w.Count("SchemaMigrations WHERE Version = 41"));
        Assert.Contains(AppNavKeys.CashierBoxes, AppNavKeys.ResolveFor(w.Fx.Users.GetById(w.Fx.Admin.Id)));
        Assert.False(AccessPolicy.CanOpen(new User { Role = UserRoles.AssistantManager }, AppNavKeys.CashierBoxes));
        w.Healthy();
    }

    [Fact]
    public void G_UpgradingADatabaseFromBeforeShifts_KeepsEveryRowAndBalance()
    {
        using var fx = new TestDatabaseFixture();
        var cash = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        cash.ConfirmOpening(new OpeningConfirmRequest { CountedCashMinor = M(5_000), ActingUserId = fx.Admin.Id, ClientRequestId = "open" });
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء", SalePriceMinor = M(100) });
        fx.AdjustBatch(med.Id, "B", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 10, StockMovementTypes.Adjustment);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id, PaidAmountMinor = M(100), Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = M(100) }]
        });
        string[] added = ["CashierFloats", "ShiftHandoverLines", "ShiftHandovers", "CashierShiftEntries", "CashierShiftBoxes", "CashierEvents", "CashierShifts",
            "CashierProfiles", "CashierBoxAssignments", "CashierBoxes"];
        using (var conn = fx.Factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_keys = OFF;" + string.Concat(added.Select(t => $"DROP TABLE {t};"))
                + "DELETE FROM SchemaMigrations WHERE Version >= 41; UPDATE Users SET AllowedTabs = 'pos,cashbox,users'; PRAGMA foreign_keys = ON;";
            cmd.ExecuteNonQuery();
        }
        string Everything()
        {
            using var conn = fx.Factory.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT (SELECT COUNT(*) FROM Sales) || '|' || (SELECT COUNT(*) FROM SalePayments) || '|' || (SELECT COUNT(*) FROM JournalEntries)
                    || '|' || (SELECT group_concat(x) FROM (SELECT AccountId || ':' || SUM(DebitMinor) || ':' || SUM(CreditMinor) AS x FROM JournalLines GROUP BY AccountId ORDER BY AccountId))
                    || '|' || (SELECT COUNT(*) FROM FinancialAccounts) || '|' || (SELECT SUM(QuantityRemaining) FROM MedicineBatches);
                """;
            return cmd.ExecuteScalar()!.ToString()!;
        }
        var before = Everything();
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();
        Assert.Equal(before, Everything());
        var admin = fx.Users.GetById(fx.Admin.Id)!;
        Assert.Equal("pos,cashbox,users,cashier-boxes", admin.AllowedTabs);
        var shifts = new CashierShiftRepository(fx.Factory, fx.UnitOfWork);
        Assert.Empty(shifts.ListBoxes(admin.Id));
        Assert.All(shifts.ListCashiers(admin.Id), c => Assert.False(c.IsActivated));
        Assert.Equal(M(5_100), shifts.GetPosition(admin.Id).Single(p => p.CurrencyCode == Yer).MainMinor);
        Assert.True(new AccountingReportRepository(fx.Factory).CheckIntegrity().Ok);
    }

    [Fact]
    public void Setup_OneBoxPerCurrency_NoReassignmentWithMoney_NoRoleChange_AndTheExistingMainBoxIsReused()
    {
        using var w = new World(Yer, Sar);
        Assert.Equal(1L, w.Count("FinancialAccounts WHERE CurrencyCode = 'ر.س' AND Id NOT IN (SELECT FinancialAccountId FROM CashierBoxes)"));
        var other = w.AddCashier("other", Yer, Sar);
        Assert.Equal(1L, w.Count("FinancialAccounts WHERE CurrencyCode = 'ر.س' AND Id NOT IN (SELECT FinancialAccountId FROM CashierBoxes)"));

        var spare = w.Shifts.CreateBox(new CashierBoxCreateRequest { NameAr = "احتياط", CurrencyCode = Yer, ActingUserId = w.Fx.Admin.Id });
        Assert.Throws<InvalidOperationException>(() => w.Shifts.Assign(spare.Id, other.Id, w.Fx.Admin.Id));
        w.Float(Yer, 100);
        Assert.Throws<InvalidOperationException>(() => w.Shifts.Assign(w.BoxOf(w.Cashier, Yer).Id, null, w.Fx.Admin.Id));
        Assert.Throws<InvalidOperationException>(() => w.Fx.Users.Update(w.Cashier.Id, "x", UserRoles.Admin, true, actingUserId: w.Fx.Admin.Id));
        Assert.Throws<ArgumentException>(() => w.Shifts.CreateBox(new CashierBoxCreateRequest { NameAr = "€", CurrencyCode = "€", ActingUserId = w.Fx.Admin.Id }));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.SetActivated(w.Fx.Admin.Id, true, w.Fx.Admin.Id));

        w.Float(Yer, 100, back: true);
        Assert.Equal((0L, 0L, M(100_000)), w.Position(Yer));
        w.Healthy();
    }

    // ── Full handover, then a new float ─────────────────────────────────────

    [Fact]
    public void Float_EverythingIsHandedOver_AndTheNextShiftStartsOnlyFromANewFloat()
    {
        using var w = new World(Yer, Sar);
        w.Open();
        w.Sell(8_000, Sar, 20);
        w.Approve(w.Close(w.Desk().OpenShift!));
        w.Float(Yer, 5_000);
        w.Float(Sar, 20);
        var first = w.Open();
        Assert.Equal((M(5_000), M(20), 2), (Box(first, Yer).OpeningMinor, Box(first, Sar).OpeningMinor, first.OpeningFloats.Count));
        w.Sell(1_000);
        w.Float(Yer, 300);      // during the shift: an addition, not an opening float
        first = w.Close(w.Desk().OpenShift!, new() { [Yer] = 6_250 }, "نقص");
        var line = first.Handover!.Lines.Single(l => l.CurrencyCode == Yer);
        Assert.Equal((M(6_300), M(6_250), -M(50), 0L, M(6_300), M(6_250)),
            (line.ExpectedMinor, line.CountedMinor, line.DifferenceMinor, line.RetainedMinor, line.BookMinor, line.HandoverMinor));
        Assert.Equal((0L, M(6_300), M(94_700)), w.Position(Yer));
        Assert.Equal((0L, M(20), 0L), w.Position(Sar));

        // The old voucher still waits; the new float is separate money from the main cashbox.
        w.Float(Yer, 2_000);
        Assert.Equal((M(2_000), M(6_300), M(92_700)), w.Position(Yer));
        var second = w.Open();
        Assert.Equal((M(2_000), 0L), (Box(second, Yer).OpeningMinor, Box(second, Sar).OpeningMinor));
        var source = Assert.Single(second.OpeningFloats);
        Assert.DoesNotContain(first.OpeningFloats, x => x.Id == source.Id);
        var transfer = Assert.Single(new FinancialTransferRepository(w.Fx.Factory, w.Fx.UnitOfWork).List(DateTime.Today, DateTime.Today), t => t.Id == source.TransferId);
        Assert.Equal((M(2_000), w.Fx.Admin.Id, "عهدة افتتاحية"), (transfer.AmountMinor, transfer.ResponsibleUserId, transfer.Reference));
        Assert.Contains(w.Shifts.GetEvents(second.Id, w.Cashier.Id), e => e.EventType == CashierEventTypes.OpeningFloat && e.Notes == source.Text);

        w.Approve(first);
        Assert.Equal((M(2_000), 0L, M(98_950)), w.Position(Yer));
        Assert.Equal(M(2_000), Box(w.Desk().OpenShift!, Yer).ExpectedMinor);
        w.Approve(w.Close(w.Desk().OpenShift!));
        // All the cash there is: 100,000 + 1,000 sold - 50 missing.
        Assert.Equal((0L, 0L, M(100_950)), w.Position(Yer));
        Assert.Equal(M(50), w.Ledger(AccountCodes.CashShort));
        w.Healthy();
    }

    [Fact]
    public void GrantedCashier_ManagesOthers_ButNeverTheirOwnBoxOrMoney()
    {
        using var w = new World(Yer);
        var id = w.Cashier.Id;
        w.Fx.Users.Update(id, w.Cashier.FullName, UserRoles.Cashier, true,
            allowedTabs: AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.CashierBoxes]), actingUserId: w.Fx.Admin.Id);
        var box = w.BoxOf(w.Cashier, Yer);
        Assert.NotEmpty(w.Shifts.ListBoxes(id));
        foreach (var own in new Action[]
                 {
                     () => w.Move(Yer, 100, CashierFloatMove.Opening, actor: id),
                     () => w.Shifts.Assign(box.Id, null, id),
                     () => w.Shifts.SetActivated(id, false, id)
                 })
            Assert.Equal(CashierShiftRules.OwnBoxMessage, Assert.Throws<InvalidOperationException>(own).Message);
        w.Open();
        w.Sell(500);
        var closed = w.Close(w.Desk().OpenShift!);
        Assert.Equal(CashierShiftRules.SelfApprovalMessage, Assert.Throws<InvalidOperationException>(() => w.Approve(closed, id)).Message);

        var accountant = w.Fx.Users.Create("acc", "1234", "محاسب", UserRoles.Accountant,
            allowedTabs: AppNavKeys.Serialize([.. AppNavKeys.AccountantDefaults, AppNavKeys.CashierBoxes]), actingUserId: w.Fx.Admin.Id);
        w.Approve(closed, accountant.Id);
        w.Healthy();
    }

    [Fact]
    public void Float_WithoutOneApprovedByTheManager_NoShiftOpens_AndNoneIsMadeUp()
    {
        using var w = new World(Yer, Sar);
        var assistant = w.Fx.Users.Create("asst", "1234", "مساعد", UserRoles.AssistantManager,
            allowedTabs: AppNavKeys.Serialize(AppNavKeys.AdminDefaults.Except([AppNavKeys.CashierBoxes])), actingUserId: w.Fx.Admin.Id);
        void Refused()
        {
            Assert.Equal(CashierShiftRules.FloatRequiredMessage,
                Assert.Throws<InvalidOperationException>(() => w.Shifts.OpenShift(w.Cashier.Id, NewId())).Message);
            Assert.Equal((0L, 0L, 0L), (w.Count("CashierShifts"), w.Count("CashierShiftBoxes"), w.Count("CashierFloats WHERE ShiftId IS NOT NULL")));
            Assert.Throws<InvalidOperationException>(() => w.Sell(100));
        }
        Refused();

        // Zero is not a float, and only the manager can approve one.
        Assert.ThrowsAny<Exception>(() => w.Move(Yer, 0, CashierFloatMove.Opening));
        foreach (var user in new[] { w.Cashier.Id, assistant.Id })
            Assert.Throws<InvalidOperationException>(() => w.Move(Yer, 100, CashierFloatMove.Opening, actor: user));
        Assert.Throws<InvalidOperationException>(() => w.Move(Yer, 100, CashierFloatMove.Addition));
        Assert.Equal(0L, w.Count("CashierFloats"));
        Refused();

        // Change is given in riyals, so a float in another currency does not replace it.
        w.Open();
        w.Sell(4_000, Sar, 10);
        w.Approve(w.Close(w.Desk().OpenShift!));
        w.Move(Sar, 5, CashierFloatMove.Opening);
        Assert.Equal(CashierShiftRules.FloatRequiredMessage,
            Assert.Throws<InvalidOperationException>(() => w.Shifts.OpenShift(w.Cashier.Id, NewId())).Message);

        // A cancelled one is gone as well, and the money is back.
        w.Move(Yer, 300, CashierFloatMove.Opening);
        var waiting = Assert.Single(w.BoxOf(w.Cashier, Yer).PendingFloats);
        w.Move(Yer, 0, CashierFloatMove.Cancel, floatId: waiting.Id);
        Assert.Equal(M(100_000), w.Main(Yer));
        Assert.Throws<InvalidOperationException>(() => w.Move(Yer, 0, CashierFloatMove.Cancel, floatId: waiting.Id));
        Assert.Throws<InvalidOperationException>(() => w.Shifts.OpenShift(w.Cashier.Id, NewId()));
        w.Healthy();
    }

    [Fact]
    public void Float_ApprovedInAdvance_WaitsForItsOwnShift_WhileAnotherIsStillOpen()
    {
        using var w = new World(Yer, Sar);
        w.Move(Yer, 500, CashierFloatMove.Opening);
        var morning = w.Shifts.OpenShift(w.Cashier.Id, NewId());
        // The manager leaves at noon and approves the evening float first.
        var transfer = w.Move(Yer, 800, CashierFloatMove.Opening);
        var box = w.BoxOf(w.Cashier, Yer);
        Assert.Equal((M(500), M(800)), (box.AvailableMinor, box.ReservedMinor));
        Assert.Equal((M(500), 0L), (Box(w.Desk().OpenShift!, Yer).ExpectedMinor, Box(w.Desk().OpenShift!, Yer).FloatMinor));

        // The morning shift cannot give change from it, nor can the manager take it back as loose cash.
        Assert.Contains("لا يكفي", Assert.Throws<InvalidOperationException>(() => w.Sell(3_400, Sar, 10)).Message);
        Assert.Throws<InvalidOperationException>(() => w.Move(Yer, 501, CashierFloatMove.Return));
        w.Sell(200);
        morning = w.Close(w.Desk().OpenShift!);
        Assert.Equal(M(700), morning.Handover!.Lines.Single(l => l.CurrencyCode == Yer).HandoverMinor);

        // Nobody approved the morning voucher yet, and the cashier opens alone.
        var evening = w.Shifts.OpenShift(w.Cashier.Id, NewId());
        var used = Assert.Single(evening.OpeningFloats);
        Assert.Equal((transfer.Id, M(800), Yer, w.Fx.Admin.Id, w.Fx.Admin.FullName, evening.Id, w.Cashier.Id),
            (used.TransferId, used.AmountMinor, used.CurrencyCode, used.ApprovedByUserId, used.ApprovedByName, used.ShiftId!, used.CashierUserId));
        Assert.False(string.IsNullOrWhiteSpace(used.SourceName));
        Assert.NotEqual(Assert.Single(morning.OpeningFloats).Id, used.Id);
        Assert.Equal(M(800), Box(evening, Yer).OpeningMinor);
        w.Approve(morning);
        w.Approve(w.Close(w.Desk().OpenShift!));
        Assert.Equal((0L, 0L, M(100_200)), w.Position(Yer));
        w.Healthy();
    }

    [Fact]
    public void Float_IsUsedOnce_WhateverTriesToUseItAgain()
    {
        using var w = new World(Yer);
        var request = new CashierFloatRequest { BoxId = w.BoxOf(w.Cashier, Yer).Id, AmountMinor = M(400), ActingUserId = w.Fx.Admin.Id };
        Assert.Equal(w.Shifts.MoveFloat(request).Id, w.Shifts.MoveFloat(request).Id);
        Assert.Equal((1L, M(99_600)), (w.Count("CashierFloats"), w.Main(Yer)));

        var openId = NewId();
        var shift = w.Shifts.OpenShift(w.Cashier.Id, openId);
        Assert.Equal(shift.Id, w.Shifts.OpenShift(w.Cashier.Id, openId).Id);
        var used = Assert.Single(shift.OpeningFloats);
        Assert.Throws<InvalidOperationException>(() => w.Move(Yer, 0, CashierFloatMove.Cancel, floatId: used.Id));
        w.Close(w.Desk().OpenShift!);
        Assert.Equal(CashierShiftRules.FloatRequiredMessage,
            Assert.Throws<InvalidOperationException>(() => w.Shifts.OpenShift(w.Cashier.Id, NewId())).Message);

        w.Move(Yer, 50, CashierFloatMove.Opening);
        using (var conn = w.Fx.Factory.OpenConnection())
            foreach (var sql in new[]
                     {
                         $"UPDATE CashierFloats SET ShiftId = NULL, UsedAtUtc = NULL WHERE Id = '{used.Id}';",
                         $"UPDATE CashierFloats SET ShiftId = '{shift.Id}', UsedAtUtc = 'x' WHERE ShiftId IS NULL;",
                         "UPDATE CashierFloats SET AmountMinor = 1 WHERE ShiftId IS NULL;", "DELETE FROM CashierFloats;"
                     })
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                Assert.ThrowsAny<SqliteException>(() => cmd.ExecuteNonQuery());
            }
        Assert.Equal(M(50), Box(w.Shifts.OpenShift(w.Cashier.Id, NewId()), Yer).OpeningMinor);
        w.Healthy();
    }

    [Fact]
    public void Float_UpgradeFromVersion41_ListsEarlierFloats_WithoutChangingMoney()
    {
        using var w = new World(Yer);
        var other = w.AddCashier("other", Yer);
        w.Move(Yer, 600, CashierFloatMove.Opening);
        var shift = w.Shifts.OpenShift(w.Cashier.Id, NewId());
        w.Close(shift);
        w.Move(Yer, 700, CashierFloatMove.Opening);
        // Taken back before use: in version 41 that was only two transfers.
        w.Move(Yer, 90, CashierFloatMove.Opening, other);
        w.Move(Yer, 0, CashierFloatMove.Cancel, other, w.BoxOf(other, Yer).PendingFloats[0].Id);
        var before = (w.Position(Yer), w.Count("JournalLines"));
        using (var conn = w.Fx.Factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DROP TABLE CashierFloats; DELETE FROM SchemaMigrations WHERE Version >= 42;";
            cmd.ExecuteNonQuery();
        }
        w.Fx.Initializer.Initialize();
        Assert.Equal(before, (w.Position(Yer), w.Count("JournalLines")));
        var linked = Assert.Single(w.Shifts.GetShift(shift.Id, w.Cashier.Id).OpeningFloats);
        Assert.Equal((M(600), w.Fx.Admin.Id), (linked.AmountMinor, linked.ApprovedByUserId));
        Assert.Equal(M(700), Assert.Single(w.BoxOf(w.Cashier, Yer).PendingFloats).AmountMinor);
        Assert.Empty(w.BoxOf(other, Yer).PendingFloats);
        Assert.Equal(M(700), Box(w.Shifts.OpenShift(w.Cashier.Id, NewId()), Yer).OpeningMinor);
        w.Healthy();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Float_MoneyKeptUnderTheEarlierRule_MustGoBackBeforeANewShift(bool approvedFirst)
    {
        using var w = new World(Yer);
        w.Float(Yer, 1_000);
        var old = w.Close(w.Open());
        // What the earlier rule stored: 300 stayed in the drawer.
        using (var conn = w.Fx.Factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"""
                DROP TRIGGER TR_CashierShiftBoxes_ClosedLocked; DROP TRIGGER TR_ShiftHandoverLines_AmountsLocked;
                UPDATE CashierShiftBoxes SET RetainedMinor = {M(300)}, BookMinor = {M(700)};
                UPDATE ShiftHandoverLines SET RetainedMinor = {M(300)}, BookMinor = {M(700)}, HandoverMinor = {M(700)};
                """;
            cmd.ExecuteNonQuery();
        }
        if (approvedFirst)
            w.Approve(old);
        w.Float(Yer, 500);
        Assert.Contains("300.00", Assert.Throws<InvalidOperationException>(() => w.Open()).Message);
        Assert.Null(w.Desk().OpenShift);
        w.Move(Yer, 300, CashierFloatMove.Return);
        Assert.Equal(M(500), Box(w.Open(), Yer).OpeningMinor);
        if (!approvedFirst)
            w.Approve(old);
        w.Approve(w.Close(w.Desk().OpenShift!));
        Assert.Equal((0L, 0L, M(100_000)), w.Position(Yer));
        w.Healthy();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string NewId() => Guid.NewGuid().ToString("D");
    private static CashierShiftBox Box(CashierShift shift, string currency) => shift.Boxes.Single(b => b.CurrencyCode == currency);
    private static List<string> CashierCustodyIds(World w) => w.Shifts.ListBoxes(w.Fx.Admin.Id).Select(b => b.FinancialAccountId).ToList();

    private sealed class World : IDisposable
    {
        public TestDatabaseFixture Fx { get; } = new();
        public CashierShiftRepository Shifts { get; }
        public CashboxRepository Cash { get; }
        public FinancialAccountService Accounts { get; }
        public User Cashier { get; }
        private readonly Medicine _medicine;

        public World(params string[] currencies)
        {
            Shifts = new CashierShiftRepository(Fx.Factory, Fx.UnitOfWork);
            Cash = new CashboxRepository(Fx.Factory, Fx.UnitOfWork);
            Accounts = new FinancialAccountService(new FinancialAccountRepository(Fx.Factory, Fx.UnitOfWork), new AccountingReportRepository(Fx.Factory));
            Cash.ConfirmOpening(new OpeningConfirmRequest { CountedCashMinor = M(100_000), ActingUserId = Fx.Admin.Id, ClientRequestId = "open" });
            Rate(Sar, 400);
            Rate(Usd, 1_500);
            _medicine = Fx.SaveMedicine(new Medicine { ArabicName = "دواء", SalePriceMinor = M(1) });
            Fx.AdjustBatch(_medicine.Id, "B", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 1_000, 10, StockMovementTypes.Adjustment);
            Cashier = AddCashier("pilot", currencies);
        }

        public User AddCashier(string name, params string[] currencies)
        {
            var user = Fx.Users.Create(name, "1234", "كاشير " + name, UserRoles.Cashier, actingUserId: Fx.Admin.Id);
            foreach (var currency in currencies)
            {
                var box = Shifts.CreateBox(new CashierBoxCreateRequest { NameAr = $"{name} {currency}", CurrencyCode = currency, ActingUserId = Fx.Admin.Id });
                Shifts.Assign(box.Id, user.Id, Fx.Admin.Id);
            }
            Shifts.SetActivated(user.Id, true, Fx.Admin.Id);
            return user;
        }

        public void Rate(string currency, decimal rate) =>
            new FinancialAccountRepository(Fx.Factory, Fx.UnitOfWork).SetSaleRates(new Dictionary<string, decimal> { [currency] = rate }, Fx.Admin.Id);

        public CashierDesk Desk() => Shifts.GetDesk(Cashier.Id);

        /// <summary>
        /// Opens with the approved float, if the test gave one. Tests about something else get one of 1 that the manager
        /// takes back at once, so their figures start from an empty drawer.
        /// </summary>
        public CashierShift Open(User? user = null)
        {
            var cashier = user ?? Cashier;
            var filler = BoxOf(cashier, Yer).PendingFloats.Count == 0;
            if (filler)
                Move(Yer, 1, CashierFloatMove.Opening, cashier);
            var shift = Shifts.OpenShift(cashier.Id, NewId());
            if (filler)
                Move(Yer, 1, CashierFloatMove.Return, cashier);
            return Shifts.GetShift(shift.Id, cashier.Id);
        }

        public FinancialTransfer Move(string currency, decimal amount, CashierFloatMove move, User? cashier = null, string? floatId = null, string? actor = null) =>
            Shifts.MoveFloat(new CashierFloatRequest
            {
                BoxId = BoxOf(cashier ?? Cashier, currency).Id, AmountMinor = M(amount), Move = move, FloatId = floatId, ActingUserId = actor ?? Fx.Admin.Id
            });

        public CashierBox BoxOf(User user, string currency) =>
            Shifts.ListBoxes(Fx.Admin.Id).Single(b => b.CashierUserId == user.Id && b.CurrencyCode == currency);

        /// <summary>The usual move: an addition while the shift is open, otherwise the float of the next one, or its cancellation.</summary>
        public void Float(string currency, decimal amount, bool back = false)
        {
            var box = BoxOf(Cashier, currency);
            var waiting = box.PendingFloats.FirstOrDefault();
            Move(currency, amount, back ? waiting is null ? CashierFloatMove.Return : CashierFloatMove.Cancel
                : box.HasOpenShift ? CashierFloatMove.Addition : CashierFloatMove.Opening, floatId: waiting?.Id);
        }

        /// <summary>Sells for a price; <paramref name="tender"/> is the foreign amount when a foreign currency is given.</summary>
        public Sale Sell(decimal price, string? currency = null, decimal tender = 0, string method = PaymentMethods.Cash, Customer? customer = null,
            decimal? paid = null, string? account = null, decimal? rate = null, User? by = null) => Fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = (by ?? Cashier).Id,
            CustomerId = customer?.Id,
            PaymentMethod = method,
            PaidAmountMinor = M(paid ?? price),
            FinancialAccountId = currency is null ? account : BoxOf(Cashier, currency).FinancialAccountId,
            ForeignTenderedMinor = currency is null ? null : M(tender),
            ExchangeRate = currency is null ? 0 : rate ?? (Accounts.SaleRate(currency) ?? 0),
            ClientRequestId = NewId(),
            Items = [new SaleCheckoutItemRequest { MedicineId = _medicine.Id, Quantity = 1, UnitPriceMinor = M(price) }]
        });

        public void Refund(Sale sale, string userId, string? account) => Fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id, ActingUserId = userId, ClientRequestId = NewId(), Reason = "إرجاع", RefundMethod = PaymentMethods.Cash,
            FinancialAccountId = account, Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });

        public ShiftCloseRequest CloseRequest(CashierShift shift, Dictionary<string, decimal>? counted = null, string? reason = null) => new()
        {
            ShiftId = shift.Id,
            ActingUserId = Cashier.Id,
            Lines = shift.Boxes.Select(b => new ShiftCountLine
            {
                BoxId = b.BoxId, ShownExpectedMinor = b.ExpectedMinor, Reason = reason,
                CountedMinor = counted is not null && counted.TryGetValue(b.CurrencyCode, out var value) ? M(value) : b.ExpectedMinor
            }).ToList()
        };

        public CashierShift Close(CashierShift shift, Dictionary<string, decimal>? counted = null, string? reason = null, string? actor = null, string? notes = null)
        {
            var request = CloseRequest(shift, counted, reason);
            request.ActingUserId = actor ?? Cashier.Id;
            request.Notes = notes;
            return Shifts.CloseShift(request);
        }

        public CashierShift Approve(CashierShift shift, string? actor = null) =>
            Shifts.Approve(new HandoverApproveRequest { HandoverId = shift.Handover!.Id, ActingUserId = actor ?? Fx.Admin.Id });

        public (long Cashiers, long Awaiting, long Main) Position(string currency)
        {
            var p = Shifts.GetPosition(Fx.Admin.Id).Single(x => x.CurrencyCode == currency);
            return (p.WithCashiersMinor + p.ReservedMinor, p.AwaitingMinor, p.MainMinor);
        }

        public long Main(string currency) => Position(currency).Main;

        public long Ledger(string code)
        {
            using var conn = Fx.Factory.OpenConnection();
            return LedgerWriter.AccountBalance(conn, null, code);
        }

        public long Count(string from)
        {
            using var conn = Fx.Factory.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {from};";
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        public void Healthy()
        {
            var report = new AccountingReportRepository(Fx.Factory).CheckIntegrity();
            Assert.True(report.Ok, string.Join("\n", report.Findings.Where(f => f.IsError).Select(f => f.ToString())));
            Assert.Equal(0L, Count("pragma_foreign_key_check"));
        }

        public void Dispose() => Fx.Dispose();
    }
}
