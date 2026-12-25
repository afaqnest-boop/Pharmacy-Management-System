using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Financial accounts over the existing ledger. Writes re-check the acting user inside the
/// repository transaction; history reuses <see cref="AccountingReportRepository.GetAccountLedger"/>.
/// </summary>
public sealed class FinancialAccountService
{
    /// <summary>Earliest business date used for "full history" (before any accounting cutover).</summary>
    public static readonly DateTime HistoryStart = new(2000, 1, 1);

    private readonly FinancialAccountRepository _accounts;
    private readonly AccountingReportRepository _reports;

    public FinancialAccountService(FinancialAccountRepository accounts, AccountingReportRepository reports)
    {
        _accounts = accounts;
        _reports = reports;
    }

    public List<FinancialAccount> List(User actingUser, bool includeInactive = true)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsView);
        return _accounts.List(includeInactive);
    }

    /// <summary>Active accounts a user may choose while posting a payment or refund.</summary>
    public List<PaymentAccountOption> ListForPayment(User actingUser, string paymentMethod)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsSelect);
        var method = string.IsNullOrWhiteSpace(paymentMethod) ? PaymentMethods.Cash : paymentMethod.Trim();
        return _accounts.List(includeInactive: false)
            .Where(account => FinancialAccountPaymentRules.EligibleForMethod(account, method))
            .OrderByDescending(account => string.Equals(account.DefaultPaymentMethod, method, StringComparison.Ordinal))
            .Select(account => new PaymentAccountOption
            {
                Id = account.Id,
                Code = account.Code,
                NameAr = account.NameAr,
                Kind = account.Kind,
                AccountCode = account.AccountCode,
                IsDefault = string.Equals(account.DefaultPaymentMethod, method, StringComparison.Ordinal)
            })
            .ToList();
    }

    public List<LedgerLineRow> GetHistory(User actingUser, string financialAccountId, DateTime? localFrom = null, DateTime? localTo = null)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsView);
        var account = _accounts.GetById(financialAccountId)
            ?? throw new ArgumentException(FinancialAccountRules.NotFoundMessage);
        return _reports.GetAccountLedger(account.AccountCode, localFrom ?? HistoryStart, localTo ?? DateTime.Today);
    }

    public static bool CanManage(User? user)
    {
        if (user is null)
            return false;
        try
        {
            OperationAuthorization.Require(user, PharmacyOperation.FinancialAccountsManage);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public FinancialAccount Create(FinancialAccountCreateRequest request) => _accounts.Create(request);

    public FinancialAccount Update(FinancialAccountUpdateRequest request) => _accounts.Update(request);

    public FinancialAccount Deactivate(FinancialAccountDeactivateRequest request) => _accounts.Deactivate(request);
}
