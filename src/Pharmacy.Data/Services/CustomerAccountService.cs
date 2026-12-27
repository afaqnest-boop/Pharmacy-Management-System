using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Customer registration and AR account operations reusable by desktop and future Web API.
/// </summary>
public sealed class CustomerAccountService
{
    private readonly CustomerRepository _customers;
    private readonly SalesRepository _sales;

    public CustomerAccountService(CustomerRepository customers, SalesRepository sales)
    {
        _customers = customers;
        _sales = sales;
    }

    public CustomerOverview GetOverview() => _customers.GetOverview();

    public IReadOnlyList<Customer> Search(string? search = null) => _customers.Search(search);

    public Customer? GetById(string customerId) => _customers.GetById(customerId);

    public Customer RegisterOrUpdate(Customer customer, string? actingUserId = null) => _customers.Save(customer, actingUserId);

    public void SoftDelete(string customerId, string? actingUserId = null) => _customers.SoftDelete(customerId, actingUserId);

    public CustomerAccount GetAccount(string customerId) => _sales.GetCustomerAccount(customerId);

    public SalePayment CollectPayment(CustomerPaymentRequest request)
    {
        SalePaymentRules.ValidateAllocations(
            request.AmountMinor,
            request.Allocations.Select(a => ((string?)a.SaleId, a.OpeningDebtId, a.AmountMinor)).ToList());
        return _sales.RecordCustomerPayment(request);
    }

    /// <summary>Convenience: allocate an entire payment to a single outstanding invoice.</summary>
    public SalePayment CollectPaymentForSale(
        string customerId,
        string saleId,
        long amountMinor,
        string paymentMethod,
        string recordedByUserId,
        string? notes = null,
        string? clientRequestId = null,
        string? financialAccountId = null,
        long? foreignMinor = null,
        decimal exchangeRate = 0)
    {
        return CollectPayment(new CustomerPaymentRequest
        {
            CustomerId = customerId,
            AmountMinor = amountMinor,
            PaymentMethod = paymentMethod,
            FinancialAccountId = financialAccountId,
            ForeignMinor = foreignMinor,
            ExchangeRate = exchangeRate,
            RecordedByUserId = recordedByUserId,
            Notes = notes,
            ClientRequestId = clientRequestId,
            Allocations =
            [
                new CustomerPaymentAllocationRequest { SaleId = saleId, AmountMinor = amountMinor }
            ]
        });
    }

    public SalePayment CollectOutstandingDebt(
        string customerId,
        long amountMinor,
        string paymentMethod,
        string recordedByUserId,
        string? notes = null,
        string? clientRequestId = null,
        string? financialAccountId = null,
        long? foreignMinor = null,
        decimal exchangeRate = 0) =>
        _sales.CollectOutstandingDebt(
            customerId, amountMinor, paymentMethod, recordedByUserId, notes, clientRequestId, financialAccountId, foreignMinor, exchangeRate);

    public SalePayment CollectPaymentForOpeningDebt(
        string customerId,
        string openingDebtId,
        long amountMinor,
        string paymentMethod,
        string recordedByUserId,
        string? notes = null,
        string? clientRequestId = null,
        string? financialAccountId = null,
        long? foreignMinor = null,
        decimal exchangeRate = 0)
    {
        return CollectPayment(new CustomerPaymentRequest
        {
            CustomerId = customerId,
            AmountMinor = amountMinor,
            PaymentMethod = paymentMethod,
            FinancialAccountId = financialAccountId,
            ForeignMinor = foreignMinor,
            ExchangeRate = exchangeRate,
            RecordedByUserId = recordedByUserId,
            Notes = notes,
            ClientRequestId = clientRequestId,
            Allocations =
            [
                new CustomerPaymentAllocationRequest { OpeningDebtId = openingDebtId, AmountMinor = amountMinor }
            ]
        });
    }
}
