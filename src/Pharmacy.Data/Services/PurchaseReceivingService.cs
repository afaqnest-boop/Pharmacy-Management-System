using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Application service for purchase receiving. Desktop and a future ASP.NET Core Web API
/// should call this instead of embedding purchase rules in UI handlers.
/// </summary>
public sealed class PurchaseReceivingService
{
    private readonly PurchaseRepository _purchases;

    public PurchaseReceivingService(PurchaseRepository purchases)
    {
        _purchases = purchases;
    }

    /// <summary>
    /// Validates totals/payment rules then persists an atomic purchase receive
    /// (inventory, stock movements, optional supplier balance, sync outbox).
    /// </summary>
    public Purchase Receive(PurchaseCreateRequest request)
    {
        // Recompute through shared rules so callers cannot bypass validation by calling the repository alone
        // from outside this service. Repository also validates defensively.
        PurchaseReceivingRules.ValidateItems(request.Items.Select(i =>
            (i.MedicineId, i.Quantity, i.UnitCostMinor, i.UnitSalePriceMinor, i.ExpiryDate)).ToList());

        var subtotal = PurchaseReceivingRules.ComputeSubtotal(request.Items);
        var paidMinor = PurchaseReceivingRules.ResolvePaidAmount(
            request.PaymentMode, subtotal, request.DiscountMinor, request.PaidAmountMinor);
        var totals = PurchaseReceivingRules.ComputeTotals(subtotal, request.DiscountMinor, paidMinor);
        PurchaseReceivingRules.ValidateSupplierForBalance(request.SupplierId, totals.RemainingMinor);

        return _purchases.CreatePurchase(request);
    }

    public IReadOnlyList<Purchase> GetRecent(int limit = 50, string? search = null) => _purchases.GetRecent(limit, search);

    public Purchase? GetById(string purchaseId) => _purchases.GetById(purchaseId);
}
