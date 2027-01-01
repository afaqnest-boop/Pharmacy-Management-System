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
        Validate(request);
        return _purchases.CreatePurchase(request);
    }

    private static void Validate(PurchaseCreateRequest request)
    {
        // Recompute through shared rules so callers cannot bypass validation by calling the repository alone
        // from outside this service. Repository also validates defensively.
        PurchaseReceivingRules.ValidateItems(request.Items.Select(i =>
            (i.MedicineId, i.Quantity > 0 ? i.Quantity : i.Quantity < 0 ? -1 : i.FreeQuantity, i.UnitCostMinor, i.UnitSalePriceMinor, i.ExpiryDate)).ToList());

        var subtotal = PurchaseReceivingRules.ComputeSubtotal(request.Items);
        var paidMinor = PurchaseReceivingRules.ResolvePaidAmount(
            request.PaymentMode, subtotal, request.DiscountMinor, request.PaidAmountMinor, request.SupplierCreditMinor);
        var totals = PurchaseReceivingRules.ComputeTotals(subtotal, request.DiscountMinor, paidMinor);
        PurchaseReceivingRules.ValidateSupplierForBalance(request.SupplierId, totals.RemainingMinor);
    }

    public IReadOnlyList<Purchase> GetRecent(int limit = 50, string? search = null) => _purchases.GetRecent(limit, search);

    /// <summary>Every invoice of the period, both days included.</summary>
    public IReadOnlyList<Purchase> GetForPeriod(DateTime localFrom, DateTime localTo, string? search = null) =>
        _purchases.GetForPeriod(localFrom, localTo, search);

    /// <summary>Editable copy of a saved invoice. Posts nothing; <see cref="Correct"/> does when the copy is saved.</summary>
    public PurchaseCorrectionDraft PrepareCorrection(string purchaseId, Func<string, PurchaseCorrectionMedicine> medicineOf)
    {
        var workspace = Workspace(purchaseId);
        var draft = PurchaseCorrectionRules.BuildDraft(workspace, medicineOf);
        _purchases.EnsureReversible(workspace, draft.ReturnLines);
        return draft;
    }

    public Purchase Correct(PurchaseCorrectionDraft draft, PurchaseCreateRequest corrected)
    {
        Validate(corrected);
        return _purchases.CorrectPurchase(draft.PurchaseId, draft.ReturnLines, corrected);
    }

    /// <summary>What cancelling would take off the debt and give back; throws when the invoice cannot be cancelled.</summary>
    public PurchaseReturnCalculation PreviewCancellation(string purchaseId)
    {
        var workspace = Workspace(purchaseId);
        var lines = PurchaseCorrectionRules.CancellationLines(workspace);
        _purchases.EnsureReversible(workspace, lines);
        return PurchaseCorrectionRules.Calculate(workspace, lines);
    }

    /// <summary>Same preview for the cancel window: it also says when the paid part can only stay as supplier credit.</summary>
    public PurchaseCancellationPreview PreviewCancellationMoney(string purchaseId) =>
        _purchases.PreviewCancellation(Workspace(purchaseId));

    public PurchaseReturnRecord Cancel(string purchaseId, string reason, string actingUserId, bool keepAsCredit = false) =>
        _purchases.CancelPurchase(purchaseId, reason, actingUserId, keepAsCredit);

    private PurchaseReturnWorkspace Workspace(string purchaseId) =>
        _purchases.GetPurchaseReturnWorkspace(purchaseId)
        ?? throw new InvalidOperationException(PurchaseRepository.ReturnPurchaseNotFoundMessage);

    public Purchase? GetById(string purchaseId) => _purchases.GetById(purchaseId);
}
