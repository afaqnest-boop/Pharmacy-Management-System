using Pharmacy.Core.Common;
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
    /// <summary>Active accounts for a manual transfer. Cashier boxes move only through shifts, floats and handovers.</summary>
    public List<FinancialAccount> ListForTransfer(User actingUser)
    {
        var boxes = _accounts.CashierAccess(actingUser.Id).Boxes;
        return List(actingUser, includeInactive: false).Where(a => !boxes.ContainsKey(a.Id)).ToList();
    }

    public List<PaymentAccountOption> ListForPayment(User actingUser, string paymentMethod, bool allowForeign = false, bool forRefund = false)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsSelect);
        var method = string.IsNullOrWhiteSpace(paymentMethod) ? PaymentMethods.Cash : paymentMethod.Trim();
        var (onShifts, boxes) = _accounts.CashierAccess(actingUser.Id);
        var cash = method == PaymentMethods.Cash;

        bool Offered(FinancialAccount account)
        {
            if (!boxes.TryGetValue(account.Id, out var box))
                return !(onShifts && cash) && FinancialAccountPaymentRules.EligibleForMethod(account, method, allowForeign);
            // A cashier sees only own boxes. Others see an open drawer only to refund from it.
            return cash && box.Open && account.IsActive && (allowForeign || !account.IsForeign)
                && (onShifts ? box.UserId == actingUser.Id : forRefund);
        }

        return _accounts.List(includeInactive: false)
            .Where(Offered)
            .OrderBy(account => account.IsForeign)
            .ThenByDescending(account => string.Equals(account.DefaultPaymentMethod, method, StringComparison.Ordinal))
            .Select(account => new PaymentAccountOption
            {
                Id = account.Id,
                Code = account.Code,
                NameAr = account.NameAr,
                Kind = account.Kind,
                AccountCode = account.AccountCode,
                CurrencyCode = account.CurrencyCode,
                ForeignBalanceMinor = account.IsForeign && boxes.TryGetValue(account.Id, out var drawer) ? drawer.Available : account.ForeignBalanceMinor,
                BalanceMinor = !account.IsForeign && boxes.TryGetValue(account.Id, out var baseDrawer) ? baseDrawer.Available : account.BalanceMinor,
                IsDefault = string.Equals(account.DefaultPaymentMethod, method, StringComparison.Ordinal)
                    || (onShifts && cash && !account.IsForeign)
            })
            .ToList();
    }

    /// <summary>Rate used last for this currency, offered as the default next time.</summary>
    public decimal? LastRate(string currency) => _accounts.LastRate(currency);
    public IReadOnlyDictionary<string, decimal> SaleRates() => _accounts.SaleRates();
    public decimal? SaleRate(string currency) =>
        SaleRates().TryGetValue(CurrencyCatalog.Clean(currency), out var rate) ? rate : null;
    public void SetSaleRates(IReadOnlyDictionary<string, decimal> rates, string actingUserId) => _accounts.SetSaleRates(rates, actingUserId);

    public List<LedgerLineRow> GetHistory(User actingUser, string financialAccountId, DateTime? localFrom = null, DateTime? localTo = null)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsView);
        var account = _accounts.GetById(financialAccountId)
            ?? throw new ArgumentException(FinancialAccountRules.NotFoundMessage);
        return _reports.GetAccountLedger(account.AccountCode, localFrom ?? HistoryStart, localTo ?? DateTime.Today);
    }

    public List<LedgerLineRow> GetHistory(User actingUser, string financialAccountId, ReportPeriod period)
    {
        OperationAuthorization.Require(actingUser, PharmacyOperation.FinancialAccountsView);
        var account = _accounts.GetById(financialAccountId)
            ?? throw new ArgumentException(FinancialAccountRules.NotFoundMessage);
        return _reports.GetAccountLedger(account.AccountCode, period);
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

    public FinancialAccount Activate(FinancialAccountActivateRequest request) => _accounts.Activate(request);
}
