using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Supplier registration and AP account operations reusable by desktop and future Web API.
/// </summary>
public sealed class SupplierAccountService
{
    private readonly SupplierRepository _suppliers;
    private readonly PurchaseRepository _purchases;

    public SupplierAccountService(SupplierRepository suppliers, PurchaseRepository purchases)
    {
        _suppliers = suppliers;
        _purchases = purchases;
    }

    public SupplierOverview GetOverview() => _suppliers.GetOverview();

    public IReadOnlyList<Supplier> Search(string? search = null) => _suppliers.GetAll(search);

    public Supplier? GetById(string supplierId) => _suppliers.GetById(supplierId);

    public Supplier RegisterOrUpdate(Supplier supplier, string? actingUserId = null) => _suppliers.Save(supplier, actingUserId);

    public void SoftDelete(string supplierId, string? actingUserId = null) => _suppliers.SoftDelete(supplierId, actingUserId);

    public SupplierAccount GetAccount(string supplierId) => _purchases.GetSupplierAccount(supplierId);

    public PurchaseReturnRecord PostReturn(PurchaseReturnRequest request) => _purchases.PostPurchaseReturn(request);

    public PurchaseReturnWorkspace? GetReturnWorkspace(string purchaseId) => _purchases.GetPurchaseReturnWorkspace(purchaseId);

    public PurchaseReturnRecord? GetPurchaseReturn(string returnId) => _purchases.GetPurchaseReturn(returnId);

    /// <summary>The supplier hands over money from the credit held for the pharmacy.</summary>
    public SupplierCreditMovement ReceiveCredit(SupplierCreditReceiptRequest request) => _purchases.ReceiveSupplierCredit(request);

    public PurchasePayment CollectPayment(SupplierPaymentRequest request)
    {
        PurchasePaymentRules.ValidateAllocations(
            request.AmountMinor,
            request.Allocations.Select(a => (a.TargetKey, a.AmountMinor)).ToList());
        return _purchases.RecordSupplierPayment(request);
    }

    /// <summary>All opening balances, at most one per currency.</summary>
    public IReadOnlyList<SupplierOpeningBalance> GetOpeningBalances(string supplierId) => _suppliers.GetOpeningBalances(supplierId);

    public SupplierOpeningBalance? GetOpeningBalance(string supplierId) => _suppliers.GetOpeningBalance(supplierId);

    public PurchasePayment CollectPaymentForOpeningBalance(
        string supplierId,
        string openingBalanceId,
        long amountMinor,
        string paymentMethod,
        string recordedByUserId,
        string? notes = null,
        string? clientRequestId = null,
        string? financialAccountId = null,
        string? debtCurrencyCode = null,
        long? paidMinor = null)
    {
        return CollectPayment(new SupplierPaymentRequest
        {
            SupplierId = supplierId,
            AmountMinor = amountMinor,
            PaymentMethod = paymentMethod,
            FinancialAccountId = financialAccountId,
            DebtCurrencyCode = debtCurrencyCode,
            PaidMinor = paidMinor,
            RecordedByUserId = recordedByUserId,
            Notes = notes,
            ClientRequestId = clientRequestId,
            Allocations =
            [
                new SupplierPaymentAllocationRequest { OpeningBalanceId = openingBalanceId, AmountMinor = amountMinor }
            ]
        });
    }

    public PurchasePayment CollectPaymentForPurchase(
        string supplierId,
        string purchaseId,
        long amountMinor,
        string paymentMethod,
        string recordedByUserId,
        string? notes = null,
        string? clientRequestId = null,
        string? financialAccountId = null,
        string? debtCurrencyCode = null,
        long? paidMinor = null)
    {
        return CollectPayment(new SupplierPaymentRequest
        {
            SupplierId = supplierId,
            AmountMinor = amountMinor,
            PaymentMethod = paymentMethod,
            FinancialAccountId = financialAccountId,
            DebtCurrencyCode = debtCurrencyCode,
            PaidMinor = paidMinor,
            RecordedByUserId = recordedByUserId,
            Notes = notes,
            ClientRequestId = clientRequestId,
            Allocations =
            [
                new SupplierPaymentAllocationRequest { PurchaseId = purchaseId, AmountMinor = amountMinor }
            ]
        });
    }
}