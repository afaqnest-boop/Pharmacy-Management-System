using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

/// <summary>
/// Cashier boxes, shifts and handover vouchers over the existing ledger. Every write re-checks the stored user inside
/// one immediate transaction, so two devices or a double click cannot open, close or approve twice.
/// </summary>
public sealed partial class CashierShiftRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    /// <summary>Tests throw here to prove that an interrupted write leaves nothing behind.</summary>
    public static readonly AsyncLocal<Action<string>?> FaultForTests = new();

    public CashierShiftRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    // ── Boxes, assignments and activation (manager) ─────────────────────────

    public CashierBox CreateBox(CashierBoxCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var currency = CashierShiftRules.RequireCurrency(request.CurrencyCode);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.CashierBoxesManage);
            if (Scalar(conn, tx, "SELECT Id FROM CashierBoxes WHERE ClientRequestId = @Id;", request.ClientRequestId) is { } existing)
                return LoadBox(conn, tx, existing);
            RequireReady(conn, tx);

            var isBase = CashierShiftRules.IsBase(currency);
            var mainId = isBase
                ? FinancialAccountPaymentRules.SharedCashboxAccountId
                : ResolveMain(conn, tx, currency, request.MainFinancialAccountId, actor, request.ClientRequestId);
            var account = FinancialAccountRepository.CreateInTx(conn, tx, Prepared(new FinancialAccountCreateRequest
            {
                NameAr = request.NameAr,
                Kind = FinancialAccountKinds.Cash,
                CurrencyCode = isBase ? null : currency,
                Notes = "صندوق كاشير",
                ClientRequestId = "cashier-box:" + request.ClientRequestId
            }), actor);

            var id = NewId();
            var now = UtcClock.NowIso();
            Execute(conn, tx, """
                INSERT INTO CashierBoxes (Id, FinancialAccountId, CurrencyCode, MainFinancialAccountId, IsActive,
                    ClientRequestId, RowVersion, CreatedByUserId, CreatedAtUtc, UpdatedAtUtc)
                VALUES (@Id, @Account, @Currency, @Main, 1, @Request, 1, @User, @Now, @Now);
                """,
                ("@Id", id), ("@Account", account.Id), ("@Currency", currency), ("@Main", mainId),
                ("@Request", request.ClientRequestId), ("@User", actor.Id), ("@Now", now));
            Log(conn, tx, CashierEventTypes.BoxCreated, actor.Id, boxId: id, notes: account.NameAr);
            Activity(conn, tx, actor.Id, UserActivityActions.CashierBoxSaved, $"إنشاء {account.NameAr} ({currency})");
            return SyncBox(conn, tx, id);
        });
    }

    public CashierBox UpdateBox(string boxId, bool isActive, long expectedRowVersion, string actingUserId)
    {
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
            var box = LoadBox(conn, tx, boxId);
            if (box.RowVersion != expectedRowVersion)
                throw new InvalidOperationException(FinancialAccountRules.ConcurrencyMessage);
            if (!isActive && box.IsActive && (box.CashierUserId is not null || box.LedgerMinor != 0))
                throw new InvalidOperationException("اسحب الصندوق من الكاشير وفرّغه قبل إيقافه.");
            if (isActive && !box.IsActive && CashierCustody.HasStoppedAccount(conn, tx, boxId))
                throw new InvalidOperationException("حساب الصندوق أو الحساب الذي يُسلَّم إليه موقوف. فعّله أولاً من «المحاسبة» ثم «الحسابات المالية».");
            Execute(conn, tx, """
                UPDATE CashierBoxes SET IsActive = @Active, RowVersion = RowVersion + 1, UpdatedAtUtc = @Now WHERE Id = @Id;
                """, ("@Active", isActive ? 1 : 0), ("@Now", UtcClock.NowIso()), ("@Id", boxId));
            var text = $"{box.NameAr}: {(isActive ? "نشط" : "موقوف")}";
            Log(conn, tx, CashierEventTypes.BoxUpdated, actor.Id, boxId: boxId, notes: text);
            Activity(conn, tx, actor.Id, UserActivityActions.CashierBoxSaved, text);
            return SyncBox(conn, tx, boxId);
        });
    }

    /// <summary>Gives a box to a cashier, or takes it back when <paramref name="cashierUserId"/> is null.</summary>
    public CashierBox Assign(string boxId, string? cashierUserId, string actingUserId) =>
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
            var box = LoadBox(conn, tx, boxId);
            RequireSomeoneElse(actor, cashierUserId);
            RequireSomeoneElse(actor, box.CashierUserId);
            var target = string.IsNullOrWhiteSpace(cashierUserId) ? null : cashierUserId.Trim();
            if (box.CashierUserId == target)
                return box;
            if (!box.IsActive)
                throw new InvalidOperationException("الصندوق موقوف.");
            var now = UtcClock.NowIso();
            if (box.CashierUserId is { } holder)
            {
                RequireNoOpenShift(conn, tx, holder);
                if (box.LedgerMinor != 0 || box.AwaitingMinor != 0)
                    throw new InvalidOperationException(CashierShiftRules.BoxNotEmptyMessage);
                if (CashierShiftRules.IsBase(box.CurrencyCode) && CashierCustody.IsOnShifts(conn, tx, holder))
                    throw new InvalidOperationException("أوقف نظام الورديات لهذا الكاشير قبل سحب صندوق الريال اليمني منه.");
                Execute(conn, tx, "UPDATE CashierBoxAssignments SET EndedAtUtc = @Now, EndedByUserId = @User WHERE BoxId = @Box AND EndedAtUtc IS NULL;",
                    ("@Now", now), ("@User", actor.Id), ("@Box", boxId));
                Log(conn, tx, CashierEventTypes.BoxUnassigned, actor.Id, cashierUserId: holder, boxId: boxId);
            }

            if (target is not null)
            {
                var user = RequireCashier(conn, tx, target);
                RequireNoOpenShift(conn, tx, target);
                if (Scalar(conn, tx, "SELECT 1 FROM CashierBoxAssignments WHERE UserId = @Id AND CurrencyCode = @Currency AND EndedAtUtc IS NULL;",
                        target, ("@Currency", box.CurrencyCode)) is not null)
                    throw new InvalidOperationException($"لدى {user.FullName} صندوق آخر بعملة {box.CurrencyCode}. لكل كاشير صندوق واحد لكل عملة.");
                Execute(conn, tx, """
                    INSERT INTO CashierBoxAssignments (Id, BoxId, UserId, CurrencyCode, AssignedAtUtc, AssignedByUserId)
                    VALUES (@Id, @Box, @Cashier, @Currency, @Now, @User);
                    """, ("@Id", NewId()), ("@Box", boxId), ("@Cashier", target), ("@Currency", box.CurrencyCode), ("@Now", now), ("@User", actor.Id));
                Log(conn, tx, CashierEventTypes.BoxAssigned, actor.Id, cashierUserId: target, boxId: boxId);
            }
            Execute(conn, tx, "UPDATE CashierBoxes SET RowVersion = RowVersion + 1, UpdatedAtUtc = @Now WHERE Id = @Id;", ("@Now", now), ("@Id", boxId));
            var updated = SyncBox(conn, tx, boxId);
            Activity(conn, tx, actor.Id, UserActivityActions.CashierBoxSaved, $"{box.NameAr}: من {box.CashierName ?? "بلا كاشير"} إلى {updated.CashierName ?? "بلا كاشير"}");
            return updated;
        });

    /// <summary>Moves one cashier to shifts, or back to the shared cashbox. Nobody else is affected.</summary>
    public void SetActivated(string cashierUserId, bool active, string actingUserId) =>
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CashierBoxesManage);
            RequireSomeoneElse(actor, cashierUserId);
            if (CashierCustody.IsOnShifts(conn, tx, cashierUserId) == active)
                return;
            var boxes = LoadBoxes(conn, tx, cashierUserId);
            string name;
            if (active)
            {
                name = RequireCashier(conn, tx, cashierUserId).FullName;
                RequireReady(conn, tx);
                if (!boxes.Any(b => CashierShiftRules.IsBase(b.CurrencyCode)))
                    throw new InvalidOperationException(CashierShiftRules.YerBoxRequiredMessage);
            }
            else
            {
                name = UserAccess.Load(conn, tx, cashierUserId)?.FullName ?? "";
                RequireNoOpenShift(conn, tx, cashierUserId);
                if (boxes.Any(b => b.LedgerMinor != 0 || b.AwaitingMinor != 0)
                    || Scalar(conn, tx, """
                        SELECT 1 FROM CashierShifts s WHERE s.CashierUserId = @Id
                          AND NOT EXISTS (SELECT 1 FROM ShiftHandovers h WHERE h.ShiftId = s.Id AND h.Status = 'Approved') LIMIT 1;
                        """, cashierUserId) is not null)
                    throw new InvalidOperationException("لدى الكاشير نقد أو سندات لم تُعتمد. اعتمدها واسترد العهدة قبل إيقاف النظام.");
            }
            var now = UtcClock.NowIso();
            Execute(conn, tx, """
                INSERT INTO CashierProfiles (UserId, IsActive, ChangedAtUtc, ChangedByUserId, RowVersion) VALUES (@User, @Active, @Now, @Actor, 1)
                ON CONFLICT(UserId) DO UPDATE SET IsActive = @Active, ChangedAtUtc = @Now, ChangedByUserId = @Actor, RowVersion = RowVersion + 1;
                """, ("@User", cashierUserId), ("@Active", active ? 1 : 0), ("@Now", now), ("@Actor", actor.Id));
            Log(conn, tx, active ? CashierEventTypes.CashierActivated : CashierEventTypes.CashierDeactivated, actor.Id, cashierUserId: cashierUserId);
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashierProfile, cashierUserId, SyncOperations.Upsert,
                new { UserId = cashierUserId, IsActive = active, ChangedAtUtc = now, ChangedByUserId = actor.Id });
            Activity(conn, tx, actor.Id, UserActivityActions.CashierActivationChanged, $"{name}: {(active ? "تفعيل" : "إيقاف")} نظام الورديات");
        });

    /// <summary>
    /// Change money between the main cashbox and a cashier box, always as an internal transfer in the ledger. An opening
    /// float is reserved for one coming shift and stays outside the shift that may be open now.
    /// </summary>
    public FinancialTransfer MoveFloat(CashierFloatRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = CashierShiftRules.Note(request.Notes);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.CashierBoxesManage);
            var clientRequestId = "float:" + request.ClientRequestId;
            if (Scalar(conn, tx, "SELECT Id FROM FinancialTransfers WHERE ClientRequestId = @Id;", clientRequestId) is { } done)
                return FinancialTransferRepository.Load(conn, tx, done)!;
            var box = LoadBox(conn, tx, request.BoxId);
            RequireSomeoneElse(actor, box.CashierUserId);
            if (box.CashierUserId is null || !CashierCustody.IsOnShifts(conn, tx, box.CashierUserId))
                throw new InvalidOperationException("عيّن الصندوق لكاشير وفعّل له نظام الورديات أولاً.");
            var openShift = CashierCustody.OpenShiftId(conn, tx, box.CashierUserId);
            if (request.Move == CashierFloatMove.Addition && openShift is null)
                throw new InvalidOperationException("العهدة الإضافية لوردية مفتوحة فقط. سجّل عهدة افتتاحية للوردية القادمة.");
            var cancelled = request.Move == CashierFloatMove.Cancel
                ? box.PendingFloats.FirstOrDefault(x => x.Id == request.FloatId) ?? throw new InvalidOperationException(CashierShiftRules.FloatGoneMessage)
                : null;
            var back = request.Move is CashierFloatMove.Return or CashierFloatMove.Cancel;
            var reserve = request.Move is CashierFloatMove.Opening or CashierFloatMove.Cancel;
            var transfer = new FinancialTransferRequest
            {
                FromFinancialAccountId = back ? box.FinancialAccountId : box.MainFinancialAccountId,
                ToFinancialAccountId = back ? box.MainFinancialAccountId : box.FinancialAccountId,
                AmountMinor = cancelled?.AmountMinor ?? request.AmountMinor,
                Reference = request.Move switch
                {
                    CashierFloatMove.Opening => "عهدة افتتاحية",
                    CashierFloatMove.Addition => "عهدة إضافية",
                    CashierFloatMove.Cancel => "إلغاء عهدة " + cancelled!.TransferNumber,
                    _ => "استرداد عهدة"
                },
                Notes = notes,
                ActingUserId = actor.Id,
                ClientRequestId = clientRequestId
            };
            var nowLocal = DateTime.Now;
            FinancialTransferRules.Validate(transfer, nowLocal.Date);
            // Released first, so the money may leave the box.
            if (cancelled is not null && Execute(conn, tx, """
                    UPDATE CashierFloats SET CancelledAtUtc = @Now, CancelledByUserId = @User WHERE Id = @Id AND ShiftId IS NULL AND CancelledAtUtc IS NULL;
                    """, ("@Now", UtcClock.NowIso()), ("@User", actor.Id), ("@Id", cancelled.Id)) != 1)
                throw new InvalidOperationException(CashierShiftRules.FloatGoneMessage);
            var saved = FinancialTransferRepository.CreateInTx(conn, tx, transfer, actor, nowLocal, movesCashierCustody: true, reservesCashierFloat: reserve);
            if (request.Move == CashierFloatMove.Opening)
            {
                var id = NewId();
                Execute(conn, tx, """
                    INSERT INTO CashierFloats (Id, TransferId, CashierUserId, BoxId, CurrencyCode, AmountMinor, ApprovedByUserId, ApprovedAtUtc)
                    VALUES (@Id, @Transfer, @Cashier, @Box, @Currency, @Amount, @User, @Now);
                    """, ("@Id", id), ("@Transfer", saved.Id), ("@Cashier", box.CashierUserId), ("@Box", box.Id), ("@Currency", box.CurrencyCode),
                    ("@Amount", saved.AmountMinor), ("@User", actor.Id), ("@Now", UtcClock.NowIso()));
                SyncFloat(conn, tx, id);
            }
            else if (cancelled is not null)
                SyncFloat(conn, tx, cancelled.Id);
            Fault("float");

            var text = $"{saved.TransferNumber}: {box.NameAr} {Money.FormatPlain(saved.AmountMinor, box.CurrencyCode)}";
            var type = cancelled is not null ? CashierEventTypes.FloatCancelled : back ? CashierEventTypes.FloatReturned : CashierEventTypes.FloatIssued;
            Log(conn, tx, type, actor.Id, cashierUserId: box.CashierUserId, boxId: box.Id, shiftId: reserve ? null : openShift, notes: $"{transfer.Reference} — {text}");
            Activity(conn, tx, actor.Id, UserActivityActions.CashierFloatMoved, $"{transfer.Reference} — {text}");
            return saved;
        });
    }

    // ── Shifts ──────────────────────────────────────────────────────────────

    public CashierShift OpenShift(string cashierUserId, string clientRequestId) =>
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, cashierUserId, PharmacyOperation.CashierShiftUse);
            if (Scalar(conn, tx, "SELECT Id FROM CashierShifts WHERE OpenRequestId = @Id AND CashierUserId = @User;", clientRequestId, ("@User", actor.Id)) is { } existing)
                return LoadShift(conn, tx, existing)!;
            RequireReady(conn, tx);
            if (CashierCustody.OpenShiftId(conn, tx, actor.Id) is not null)
                throw new InvalidOperationException(CashierShiftRules.ShiftAlreadyOpenMessage);
            var boxes = LoadBoxes(conn, tx, actor.Id);
            if (!boxes.Any(b => CashierShiftRules.IsBase(b.CurrencyCode)))
                throw new InvalidOperationException(CashierShiftRules.YerBoxRequiredMessage);
            if (boxes.FirstOrDefault(b => b.AvailableMinor != 0) is { } old)
                throw new InvalidOperationException(CashierShiftRules.OldMoneyMessage(old.NameAr, old.AvailableMinor, old.CurrencyCode));
            // Change is always given in riyals, so that box needs the float. No float is ever made up, not even of zero.
            if (!boxes.Any(b => CashierShiftRules.IsBase(b.CurrencyCode) && b.PendingFloats.Count > 0))
                throw new InvalidOperationException(CashierShiftRules.FloatRequiredMessage);

            var (_, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var id = NewId();
            var now = UtcClock.NowIso();
            var number = NextNumber(conn, tx, "SHF", now);
            Execute(conn, tx, """
                INSERT INTO CashierShifts (Id, ShiftNumber, CashierUserId, DeviceId, BusinessDate, OpenedAtUtc, Status, OpenRequestId, RowVersion)
                VALUES (@Id, @Number, @User, @Device, @Day, @Now, 'Open', @Request, 1);
                """, ("@Id", id), ("@Number", number), ("@User", actor.Id), ("@Device", deviceId), ("@Day", LedgerWriter.BusinessDate(now)),
                ("@Now", now), ("@Request", clientRequestId));
            foreach (var box in boxes)
            {
                // The oldest approved float of the box, and only that one: the others wait for later shifts.
                var opening = box.PendingFloats.FirstOrDefault();
                Execute(conn, tx, "INSERT INTO CashierShiftBoxes (ShiftId, BoxId, CurrencyCode, OpeningMinor) VALUES (@Shift, @Box, @Currency, @Opening);",
                    ("@Shift", id), ("@Box", box.Id), ("@Currency", box.CurrencyCode), ("@Opening", opening?.AmountMinor ?? 0));
                if (opening is null)
                    continue;
                if (Execute(conn, tx, """
                        UPDATE CashierFloats SET ShiftId = @Shift, UsedAtUtc = @Now
                        WHERE Id = @Id AND CashierUserId = @User AND ShiftId IS NULL AND CancelledAtUtc IS NULL;
                        """, ("@Shift", id), ("@Now", now), ("@Id", opening.Id), ("@User", actor.Id)) != 1)
                    throw new InvalidOperationException(CashierShiftRules.FloatGoneMessage);
                SyncFloat(conn, tx, opening.Id);
                Log(conn, tx, CashierEventTypes.OpeningFloat, actor.Id, cashierUserId: actor.Id, boxId: box.Id, shiftId: id, notes: opening.Text);
            }
            Fault("open");
            Log(conn, tx, CashierEventTypes.ShiftOpened, actor.Id, cashierUserId: actor.Id, shiftId: id, after: CashierShiftStatuses.Open);
            Activity(conn, tx, actor.Id, UserActivityActions.ShiftOpened, number);
            return SyncShift(conn, tx, id);
        });

    /// <summary>
    /// Freezes the shift and creates its handover voucher. Nothing is posted: the money stays on the cashier box, with
    /// any shortage or surplus still visible, until the manager approves. The whole count is handed over: nothing stays
    /// for the next shift.
    /// </summary>
    public CashierShift CloseShift(ShiftCloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = CashierShiftRules.Note(request.Notes);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var (actor, shift) = RequireOwnerOrManager(conn, tx, request.ActingUserId, request.ShiftId);
            if (Scalar(conn, tx, "SELECT Id FROM CashierShifts WHERE CloseRequestId = @Id AND Id = @Shift;", request.ClientRequestId, ("@Shift", shift.Id)) is not null)
                return shift;
            if (!shift.IsOpen)
                throw new InvalidOperationException(CashierShiftRules.ShiftAlreadyClosedMessage);
            if (actor.Id != shift.CashierUserId && notes is null)
                throw new ArgumentException(CashierShiftRules.OnBehalfReasonMessage);
            var counts = Counts(request.Lines, shift.Boxes.Select(b => b.BoxId));

            var now = UtcClock.NowIso();
            foreach (var box in shift.Boxes)
            {
                // Opening plus linked movements must equal what the ledger holds; otherwise something bypassed the shift.
                if (box.ExpectedMinor != CashierCustody.Available(conn, tx, box.BoxId))
                    throw new InvalidOperationException($"رصيد «{box.BoxName}» لا يطابق حركات الوردية. أوقف الإغلاق وأبلغ المدير.");
                var line = counts[box.BoxId];
                if (line.ShownExpectedMinor is { } shown && shown != box.ExpectedMinor)
                    throw new InvalidOperationException(CashierShiftRules.ExpectedChangedMessage);
                var difference = checked(line.CountedMinor - box.ExpectedMinor);
                var reason = CashierShiftRules.Reason(difference, line.Reason, box.BoxName);
                Execute(conn, tx, """
                    UPDATE CashierShiftBoxes SET ExpectedMinor = @Expected, CountedMinor = @Counted, DifferenceMinor = @Difference,
                        DifferenceReason = @Reason, RetainedMinor = 0, BookMinor = @Expected
                    WHERE ShiftId = @Shift AND BoxId = @Box;
                    """, ("@Expected", box.ExpectedMinor), ("@Counted", line.CountedMinor), ("@Difference", difference), ("@Reason", reason),
                    ("@Shift", shift.Id), ("@Box", box.BoxId));
            }

            var changed = Execute(conn, tx, """
                UPDATE CashierShifts SET Status = 'Closed', ClosedAtUtc = @Now, ClosedByUserId = @User, CashierNotes = @Notes,
                    SummaryJson = @Summary, CloseRequestId = @Request, RowVersion = RowVersion + 1
                WHERE Id = @Id AND Status = 'Open';
                """, ("@Now", now), ("@User", actor.Id), ("@Notes", notes), ("@Summary", JsonSerializer.Serialize(shift.Totals)),
                ("@Request", request.ClientRequestId), ("@Id", shift.Id));
            if (changed != 1)
                throw new InvalidOperationException(CashierShiftRules.ShiftAlreadyClosedMessage);
            Fault("close");
            Log(conn, tx, CashierEventTypes.ShiftClosed, actor.Id, cashierUserId: shift.CashierUserId, shiftId: shift.Id,
                before: CashierShiftStatuses.Open, after: CashierShiftStatuses.Closed, notes: notes);
            Activity(conn, tx, actor.Id, UserActivityActions.ShiftClosed,
                shift.ShiftNumber + (actor.Id == shift.CashierUserId ? "" : $" — نيابة عن {shift.CashierName}: {notes}"));

            var closed = LoadShift(conn, tx, shift.Id)!;
            InsertHandover(conn, tx, closed, actor, notes, "close:" + request.ClientRequestId, replaces: null,
                closed.Boxes.Select(b => new ShiftHandoverLine
                {
                    BoxId = b.BoxId, CurrencyCode = b.CurrencyCode, ExpectedMinor = b.ExpectedMinor, CountedMinor = b.CountedMinor!.Value,
                    DifferenceMinor = b.DifferenceMinor!.Value, DifferenceReason = b.DifferenceReason, RetainedMinor = b.RetainedMinor,
                    BookMinor = b.BookMinor, HandoverMinor = b.CountedMinor.Value - b.RetainedMinor
                }), now);
            return SyncShift(conn, tx, shift.Id);
        });
    }

    // ── Handover vouchers ───────────────────────────────────────────────────

    /// <summary>A corrected voucher after the manager sent one back. The closed shift and the old voucher stay as they were.</summary>
    public CashierShift Resubmit(HandoverResubmitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = CashierShiftRules.Note(request.Notes);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var old = LoadHandover(conn, tx, request.HandoverId);
            var (actor, shift) = RequireOwnerOrManager(conn, tx, request.ActingUserId, old.ShiftId);
            if (Scalar(conn, tx, "SELECT Id FROM ShiftHandovers WHERE ClientRequestId = @Id;", request.ClientRequestId) is not null)
                return shift;
            if (shift.Handover?.Id != old.Id || old.Status != HandoverStatuses.Returned)
                throw new InvalidOperationException(CashierShiftRules.NotReturnedMessage);
            if (actor.Id != shift.CashierUserId && notes is null)
                throw new ArgumentException(CashierShiftRules.OnBehalfReasonMessage);
            var counts = Counts(request.Lines, old.Lines.Select(l => l.BoxId));
            InsertHandover(conn, tx, shift, actor, notes, request.ClientRequestId, old, old.Lines.Select(l =>
            {
                var line = counts[l.BoxId];
                var difference = checked(line.CountedMinor - l.BookMinor);
                return new ShiftHandoverLine
                {
                    BoxId = l.BoxId, CurrencyCode = l.CurrencyCode, ExpectedMinor = l.ExpectedMinor,
                    CountedMinor = checked(line.CountedMinor + l.RetainedMinor), DifferenceMinor = difference,
                    DifferenceReason = CashierShiftRules.Reason(difference, line.Reason, l.BoxName),
                    RetainedMinor = l.RetainedMinor, BookMinor = l.BookMinor, HandoverMinor = line.CountedMinor
                };
            }), UtcClock.NowIso());
            return SyncShift(conn, tx, shift.Id);
        });
    }

    public CashierShift Return(string handoverId, string reason, string actingUserId, string clientRequestId)
    {
        var text = CashierShiftRules.Note(reason) ?? throw new ArgumentException(CashierShiftRules.ReturnReasonMessage);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.ShiftHandoverApprove);
            var voucher = LoadHandover(conn, tx, handoverId);
            if (Decided(conn, tx, handoverId, clientRequestId, HandoverStatuses.Returned))
                return LoadShift(conn, tx, voucher.ShiftId)!;
            RequirePending(voucher);
            Decide(conn, tx, voucher, HandoverStatuses.Returned, actor.Id, text, null, clientRequestId);
            Log(conn, tx, CashierEventTypes.HandoverReturned, actor.Id, cashierUserId: voucher.CashierUserId, shiftId: voucher.ShiftId,
                handoverId: voucher.Id, before: HandoverStatuses.Pending, after: HandoverStatuses.Returned, notes: text);
            Activity(conn, tx, actor.Id, UserActivityActions.HandoverReturned, $"{voucher.VoucherNumber}: {text}");
            return SyncShift(conn, tx, voucher.ShiftId);
        });
    }

    /// <summary>
    /// The only operation that brings shift money into the main cashboxes: one journal entry, the voucher status and the
    /// audit row together, or nothing.
    /// </summary>
    public CashierShift Approve(HandoverApproveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = CashierShiftRules.Note(request.Notes);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, request.ActingUserId, PharmacyOperation.ShiftHandoverApprove);
            var voucher = LoadHandover(conn, tx, request.HandoverId);
            if (Decided(conn, tx, voucher.Id, request.ClientRequestId, HandoverStatuses.Approved))
                return LoadShift(conn, tx, voucher.ShiftId)!;
            RequirePending(voucher);
            if (actor.Id == voucher.CashierUserId)
                throw new InvalidOperationException(CashierShiftRules.SelfApprovalMessage);
            RequireReady(conn, tx);
            if (request.ReceivedMinor.Keys.Any(id => voucher.Lines.All(l => l.BoxId != id)) || request.ReceivedMinor.Values.Any(v => v < 0))
                throw new ArgumentException("المبلغ المستلم غير صالح.");

            var journal = new List<JournalLineDraft>();
            foreach (var line in voucher.Lines)
            {
                var received = request.ReceivedMinor.TryGetValue(line.BoxId, out var given) ? given : line.HandoverMinor;
                if (received != line.HandoverMinor && notes is null)
                    throw new ArgumentException(CashierShiftRules.ReceivedNoteMessage);
                var box = LoadBox(conn, tx, line.BoxId);
                var main = FinancialAccountRepository.Load(conn, tx, box.MainFinancialAccountId)
                    ?? throw new InvalidOperationException(FinancialAccountRules.NotFoundMessage);
                if (!main.IsActive)
                    throw new InvalidOperationException(FinancialTransferRules.InactiveError(main));
                journal.AddRange(HandoverLines(conn, tx, box, main, line.BookMinor, received));
                Execute(conn, tx, "UPDATE ShiftHandoverLines SET ReceivedMinor = @Received, MainFinancialAccountId = @Main WHERE HandoverId = @Id AND BoxId = @Box;",
                    ("@Received", received), ("@Main", main.Id), ("@Id", voucher.Id), ("@Box", line.BoxId));
            }

            var shift = LoadShift(conn, tx, voucher.ShiftId)!;
            string? entryId = null;
            // A shift without any cash still ends with an approved voucher, but has nothing to post.
            if (journal.Count > 0)
                entryId = LedgerWriter.Post(conn, tx, new JournalEntryDraft
                {
                    SourceType = JournalSourceTypes.ShiftHandover,
                    SourceId = voucher.Id,
                    Description = $"استلام {voucher.VoucherNumber} — وردية {shift.ShiftNumber} — {shift.CashierName}",
                    ResponsibleUserId = actor.Id,
                    EntryDateUtc = UtcClock.NowIso(),
                    ClientRequestId = "handover:" + voucher.Id,
                    MovesCashierCustody = true,
                    Lines = journal
                }) ?? throw new InvalidOperationException(FinancialTransferRules.AccountingDisabledMessage);
            Fault("approve");
            Decide(conn, tx, voucher, HandoverStatuses.Approved, actor.Id, notes, entryId, request.ClientRequestId);
            Log(conn, tx, CashierEventTypes.HandoverApproved, actor.Id, cashierUserId: voucher.CashierUserId, shiftId: voucher.ShiftId,
                handoverId: voucher.Id, before: HandoverStatuses.Pending, after: HandoverStatuses.Approved, notes: notes);
            var result = SyncShift(conn, tx, voucher.ShiftId);
            Activity(conn, tx, actor.Id, UserActivityActions.HandoverApproved, voucher.VoucherNumber + ": "
                + string.Join(" + ", result.Handover!.Lines.Select(l => Money.FormatPlain(l.ReceivedMinor ?? 0, l.CurrencyCode))));
            return result;
        });
    }

    /// <summary>Main cashbox takes what was received, the box gives up its book amount, the gap goes to shortage or surplus.</summary>
    private static List<JournalLineDraft> HandoverLines(
        SqliteConnection conn, SqliteTransaction tx, CashierBox box, FinancialAccount main, long book, long received)
    {
        if (CashierShiftRules.IsBase(box.CurrencyCode))
            return PostingRules.ShiftHandover(box.AccountCode, main.AccountCode, book, received, null, null);

        var bookValue = book == 0 ? 0 : ForeignLedger.CarryingValue(conn, tx, box.AccountCode, book);
        long receivedValue;
        if (received == 0)
            receivedValue = 0;
        else if (received <= book)
            receivedValue = ExchangeRules.CarryingValue(bookValue, book, received);
        else if (book > 0)
            receivedValue = checked((long)Math.Round((decimal)bookValue * received / book, MidpointRounding.AwayFromZero));
        else
            receivedValue = ExchangeRules.ToBase(received,
                SaleRateStore.Load(conn, tx).TryGetValue(box.CurrencyCode, out var rate) ? rate
                : ForeignLedger.LoadRates(conn, tx).TryGetValue(box.CurrencyCode, out var last) ? last
                : throw new InvalidOperationException($"لا يوجد سعر صرف لعملة {box.CurrencyCode} لتقييم الزيادة. حدّد السعر من الإعدادات أولاً."));
        return PostingRules.ShiftHandover(box.AccountCode, main.AccountCode, bookValue, receivedValue, book, received);
    }

    private static void InsertHandover(
        SqliteConnection conn, SqliteTransaction tx, CashierShift shift, User actor, string? notes, string clientRequestId,
        ShiftHandover? replaces, IEnumerable<ShiftHandoverLine> lines, string now)
    {
        var id = NewId();
        var number = NextNumber(conn, tx, "SHV", now);
        Execute(conn, tx, """
            INSERT INTO ShiftHandovers (Id, VoucherNumber, ShiftId, CashierUserId, RevisionNo, ReplacesHandoverId, Status,
                SubmittedAtUtc, SubmittedByUserId, CashierNotes, ClientRequestId, RowVersion)
            VALUES (@Id, @Number, @Shift, @Cashier, @Revision, @Replaces, 'Pending', @Now, @User, @Notes, @Request, 1);
            """, ("@Id", id), ("@Number", number), ("@Shift", shift.Id), ("@Cashier", shift.CashierUserId), ("@Revision", (replaces?.RevisionNo ?? 0) + 1),
            ("@Replaces", replaces?.Id), ("@Now", now), ("@User", actor.Id), ("@Notes", notes), ("@Request", clientRequestId));
        foreach (var l in lines)
            Execute(conn, tx, """
                INSERT INTO ShiftHandoverLines (HandoverId, BoxId, CurrencyCode, ExpectedMinor, CountedMinor, DifferenceMinor,
                    DifferenceReason, RetainedMinor, BookMinor, HandoverMinor)
                VALUES (@Id, @Box, @Currency, @Expected, @Counted, @Difference, @Reason, @Retained, @Book, @Handover);
                """, ("@Id", id), ("@Box", l.BoxId), ("@Currency", l.CurrencyCode), ("@Expected", l.ExpectedMinor), ("@Counted", l.CountedMinor),
                ("@Difference", l.DifferenceMinor), ("@Reason", l.DifferenceReason), ("@Retained", l.RetainedMinor), ("@Book", l.BookMinor),
                ("@Handover", l.HandoverMinor));
        Fault("handover");
        Log(conn, tx, CashierEventTypes.HandoverSubmitted, actor.Id, cashierUserId: shift.CashierUserId, shiftId: shift.Id, handoverId: id,
            before: replaces?.Status, after: HandoverStatuses.Pending, notes: notes);
        Activity(conn, tx, actor.Id, UserActivityActions.HandoverSubmitted, $"{number} — وردية {shift.ShiftNumber}");
    }

    private static void Decide(
        SqliteConnection conn, SqliteTransaction tx, ShiftHandover voucher, string status, string userId, string? notes, string? entryId, string requestId)
    {
        var changed = Execute(conn, tx, """
            UPDATE ShiftHandovers SET Status = @Status, DecidedAtUtc = @Now, DecidedByUserId = @User, DecisionNotes = @Notes,
                JournalEntryId = @Entry, DecisionRequestId = @Request, RowVersion = RowVersion + 1
            WHERE Id = @Id AND Status = 'Pending' AND RowVersion = @Version;
            """, ("@Status", status), ("@Now", UtcClock.NowIso()), ("@User", userId), ("@Notes", notes), ("@Entry", entryId),
            ("@Request", requestId), ("@Id", voucher.Id), ("@Version", voucher.RowVersion));
        if (changed != 1)
            throw new InvalidOperationException(CashierShiftRules.NotPendingMessage);
    }

    private static bool Decided(SqliteConnection conn, SqliteTransaction tx, string handoverId, string requestId, string status) =>
        Scalar(conn, tx, "SELECT 1 FROM ShiftHandovers WHERE Id = @Id AND DecisionRequestId = @Request AND Status = @Status;",
            handoverId, ("@Request", requestId), ("@Status", status)) is not null;

    private static void RequirePending(ShiftHandover voucher)
    {
        if (voucher.Status == HandoverStatuses.Approved)
            throw new InvalidOperationException(CashierShiftRules.AlreadyApprovedMessage);
        if (voucher.Status != HandoverStatuses.Pending)
            throw new InvalidOperationException(CashierShiftRules.NotPendingMessage);
    }

    // ── Shared checks ───────────────────────────────────────────────────────

    /// <summary>The cashier for an own shift, or the manager on behalf of a cashier who is not there.</summary>
    private static (User Actor, CashierShift Shift) RequireOwnerOrManager(SqliteConnection conn, SqliteTransaction tx, string userId, string shiftId)
    {
        var actor = UserAccess.Load(conn, tx, userId ?? "") ?? throw new InvalidOperationException("المستخدم غير موجود.");
        var shift = LoadShift(conn, tx, shiftId) ?? throw new InvalidOperationException(CashierShiftRules.ShiftNotFoundMessage);
        if (shift.CashierUserId == actor.Id)
            OperationAuthorization.Require(actor, PharmacyOperation.CashierShiftUse);
        else if (!OperationAuthorization.IsAllowed(actor, PharmacyOperation.CashierBoxesManage))
            throw new InvalidOperationException(CashierShiftRules.NotYoursMessage);
        return (actor, shift);
    }

    /// <summary>The permission can be held by a cashier, who must not hand out a box or money to themselves.</summary>
    private static void RequireSomeoneElse(User actor, string? cashierUserId)
    {
        if (actor.Id == cashierUserId)
            throw new InvalidOperationException(CashierShiftRules.OwnBoxMessage);
    }

    private static User RequireCashier(SqliteConnection conn, SqliteTransaction tx, string userId)
    {
        var user = UserAccess.Load(conn, tx, userId);
        return AccessPolicy.IsActive(user) && AccessPolicy.HasRole(user, UserRoles.Cashier)
            ? user!
            : throw new InvalidOperationException(CashierShiftRules.CashierOnlyMessage);
    }

    private static void RequireNoOpenShift(SqliteConnection conn, SqliteTransaction tx, string userId)
    {
        if (CashierCustody.OpenShiftId(conn, tx, userId) is not null)
            throw new InvalidOperationException("لدى الكاشير وردية مفتوحة. أغلقها أولاً.");
    }

    private static void RequireReady(SqliteConnection conn, SqliteTransaction tx)
    {
        if (!CashierShiftRules.IsBase(LedgerWriter.CurrencySymbol(conn, tx)))
            throw new InvalidOperationException(CashierShiftRules.BaseCurrencyMessage);
        if (!LedgerWriter.IsEnabled(conn, tx) || !LedgerWriter.CashboxOpened(conn, tx))
            throw new InvalidOperationException(CashierShiftRules.CashboxNotOpenedMessage);
    }

    /// <summary>The existing main box of a foreign currency. One is created only when the pharmacy has none.</summary>
    private static string ResolveMain(
        SqliteConnection conn, SqliteTransaction tx, string currency, string? chosenId, User actor, string requestId)
    {
        var mains = LoadMainAccounts(conn, tx).Where(a => CurrencyCatalog.Same(a.CurrencyCode, currency)).ToList();
        if (!string.IsNullOrWhiteSpace(chosenId))
            return mains.FirstOrDefault(a => a.Id == chosenId.Trim())?.Id
                ?? throw new ArgumentException("الصندوق الرئيسي المختار ليس صندوقاً نقدياً نشطاً بهذه العملة.");
        if (mains.Count > 1)
            throw new InvalidOperationException($"يوجد أكثر من صندوق رئيسي بعملة {currency}. اختر الصندوق الذي تُسلَّم إليه المبالغ.");
        if (mains.Count == 1)
            return mains[0].Id;
        return FinancialAccountRepository.CreateInTx(conn, tx, Prepared(new FinancialAccountCreateRequest
        {
            NameAr = "الصندوق الرئيسي " + currency,
            Kind = FinancialAccountKinds.Cash,
            CurrencyCode = currency,
            ClientRequestId = "cashier-main:" + requestId
        }), actor).Id;
    }

    private static FinancialAccountCreateRequest Prepared(FinancialAccountCreateRequest request)
    {
        FinancialAccountRules.NormalizeAndValidate(request);
        return request;
    }

    private static Dictionary<string, ShiftCountLine> Counts(List<ShiftCountLine> lines, IEnumerable<string> boxIds)
    {
        var ids = boxIds.ToHashSet(StringComparer.Ordinal);
        if (lines.Count != ids.Count || lines.Select(l => l.BoxId).Distinct().Count() != ids.Count || lines.Any(l => !ids.Contains(l.BoxId)))
            throw new ArgumentException(CashierShiftRules.CountEveryBoxMessage);
        if (lines.Any(l => l.CountedMinor < 0))
            throw new ArgumentException("المبلغ المعدود لا يكون سالباً.");
        return lines.ToDictionary(l => l.BoxId, StringComparer.Ordinal);
    }

    private static string NextNumber(SqliteConnection conn, SqliteTransaction tx, string prefix, string nowUtc)
    {
        var (_, _, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
        var year = UtcClock.ParseUtc(nowUtc).Year;
        return $"{prefix}-{deviceCode}-{year}-{SqliteUnitOfWork.NextSequence(conn, tx, $"{prefix}_{year}"):D6}";
    }

    private static void Log(
        SqliteConnection conn, SqliteTransaction tx, string type, string userId, string? cashierUserId = null, string? boxId = null,
        string? shiftId = null, string? handoverId = null, string? before = null, string? after = null, string? notes = null) =>
        Execute(conn, tx, """
            INSERT INTO CashierEvents (Id, EventType, UserId, OccurredAtUtc, CashierUserId, BoxId, ShiftId, HandoverId, PreviousStatus, NewStatus, Notes)
            VALUES (@Id, @Type, @User, @Now, @Cashier, @Box, @Shift, @Handover, @Before, @After, @Notes);
            """, ("@Id", NewId()), ("@Type", type), ("@User", userId), ("@Now", UtcClock.NowIso()), ("@Cashier", cashierUserId), ("@Box", boxId),
            ("@Shift", shiftId), ("@Handover", handoverId), ("@Before", before), ("@After", after), ("@Notes", notes));

    private static void Activity(SqliteConnection conn, SqliteTransaction tx, string userId, string action, string details) =>
        UserActivityRepository.Insert(conn, tx, userId, action, details);

    private static CashierBox SyncBox(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        var box = LoadBox(conn, tx, id);
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashierBox, id, SyncOperations.Upsert, new
        {
            box.Id, box.FinancialAccountId, box.CurrencyCode, box.MainFinancialAccountId, box.IsActive, box.CashierUserId, box.RowVersion
        });
        return box;
    }

    private static void SyncFloat(SqliteConnection conn, SqliteTransaction tx, string id) =>
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashierFloat, id, SyncOperations.Upsert, LoadFloats(conn, tx, "c.Id = @Id", id)[0]);

    /// <summary>Queues the whole shift with its vouchers, so a receiver never needs the parts in order.</summary>
    private static CashierShift SyncShift(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        var shift = LoadShift(conn, tx, id)!;
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CashierShift, id, SyncOperations.Upsert, shift);
        if (shift.Handover is { } voucher)
            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.ShiftHandover, voucher.Id, SyncOperations.Upsert, voucher);
        return shift;
    }

    private static void Fault(string point) => FaultForTests.Value?.Invoke(point);
    private static string NewId() => Guid.NewGuid().ToString("D");

    private static SqliteCommand Command(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static int Execute(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(conn, tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    private static string? Scalar(SqliteConnection conn, SqliteTransaction? tx, string sql, string id, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(conn, tx, sql, [("@Id", id), .. args]);
        return cmd.ExecuteScalar()?.ToString();
    }
}
