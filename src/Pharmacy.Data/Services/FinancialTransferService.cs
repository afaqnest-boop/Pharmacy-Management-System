using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Transfers between financial accounts. Writes re-check the acting user inside the repository
/// transaction; reads use the same view permission as the financial accounts tab.
/// </summary>
public sealed class FinancialTransferService
{
    private readonly FinancialTransferRepository _transfers;

    public FinancialTransferService(FinancialTransferRepository transfers)
    {
        _transfers = transfers;
    }

    public List<FinancialTransfer> List(User actingUser, DateTime localFrom, DateTime localTo, string? financialAccountId = null) =>
        List(actingUser, ReportPeriod.Days(localFrom, localTo), financialAccountId);

    public List<FinancialTransfer> List(User actingUser, ReportPeriod period, string? financialAccountId = null)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsView);
        return _transfers.List(period, financialAccountId);
    }

    public FinancialTransfer? GetById(User actingUser, string id)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsView);
        return _transfers.GetById(id);
    }

    public FinancialTransferDateBounds GetDateBounds() => _transfers.GetDateBounds();

    public static bool CanTransfer(User? user)
    {
        if (user is null)
            return false;
        try
        {
            OperationAuthorization.Require(user, PharmacyOperation.FinancialAccountsTransfer);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public FinancialTransfer Create(FinancialTransferRequest request) => _transfers.Create(request);

    public FinancialTransfer Reverse(FinancialTransferReverseRequest request) => _transfers.Reverse(request);
}
