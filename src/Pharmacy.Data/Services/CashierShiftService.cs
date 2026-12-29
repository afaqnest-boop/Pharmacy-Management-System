using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Shifts and handovers for the screens. The signed-in copy is checked here, and the stored user again inside every
/// repository transaction.
/// </summary>
public sealed class CashierShiftService
{
    private readonly CashierShiftRepository _shifts;

    public CashierShiftService(CashierShiftRepository shifts) => _shifts = shifts;

    public CashierDesk GetDesk(User user) => _shifts.GetDesk(user.Id);
    public CashierShift OpenShift(User user, string clientRequestId) => _shifts.OpenShift(user.Id, clientRequestId);
    public CashierShift CloseShift(ShiftCloseRequest request) => _shifts.CloseShift(request);
    public CashierShift Resubmit(HandoverResubmitRequest request) => _shifts.Resubmit(request);
    public List<CashierShift> ListShifts(User user, CashierShiftQuery query) => _shifts.ListShifts(query, user.Id);
    public CashierShift GetShift(User user, string shiftId) => _shifts.GetShift(shiftId, user.Id);
    public List<CashierEvent> GetEvents(User user, string shiftId) => _shifts.GetEvents(shiftId, user.Id);

    public List<CashierBox> ListBoxes(User manager) => _shifts.ListBoxes(Manager(manager));
    public List<CashierSetup> ListCashiers(User manager) => _shifts.ListCashiers(Manager(manager));
    public List<FinancialAccount> ListMainAccounts(User manager) => _shifts.ListMainAccounts(Manager(manager));
    public List<CustodyPosition> GetPosition(User manager) => _shifts.GetPosition(Manager(manager));
    public CashierBox CreateBox(CashierBoxCreateRequest request) => _shifts.CreateBox(request);
    public CashierBox UpdateBox(CashierBox box, bool isActive, User manager) =>
        _shifts.UpdateBox(box.Id, isActive, box.RowVersion, Manager(manager));
    public CashierBox Assign(string boxId, string? cashierUserId, User manager) => _shifts.Assign(boxId, cashierUserId, Manager(manager));
    public void SetActivated(string cashierUserId, bool active, User manager) => _shifts.SetActivated(cashierUserId, active, Manager(manager));
    public FinancialTransfer MoveFloat(CashierFloatRequest request) => _shifts.MoveFloat(request);

    public CashierShift Approve(HandoverApproveRequest request) => _shifts.Approve(request);

    public CashierShift Return(string handoverId, string reason, User manager, string clientRequestId)
    {
        OperationAuthorization.Require(manager, PharmacyOperation.ShiftHandoverApprove);
        return _shifts.Return(handoverId, reason, manager.Id, clientRequestId);
    }

    private static string Manager(User user)
    {
        OperationAuthorization.Require(user, PharmacyOperation.CashierBoxesManage);
        return user.Id;
    }
}
