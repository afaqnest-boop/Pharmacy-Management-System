using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Application service for POS checkout with cash, partial, and credit sales.
/// </summary>
public sealed class SalesCheckoutService
{
    private readonly SalesRepository _sales;

    public SalesCheckoutService(SalesRepository sales)
    {
        _sales = sales;
    }

    public Sale CompleteSale(SaleCheckoutRequest request)
    {
        if (request.Items.Count == 0)
            throw new ArgumentException("السلة فارغة. يرجى إضافة دواء واحد على الأقل.");

        // Pre-validate payment rules before stock work (repository re-validates atomically).
        var estimatedSubtotal = request.Items.Sum(i => i.UnitPriceMinor * (long)i.Quantity);
        if (request.DiscountMinor < 0)
            throw new ArgumentException("الخصم لا يمكن أن يكون سالباً.");
        if (request.DiscountMinor > estimatedSubtotal)
            throw new ArgumentException("قيمة الخصم أكبر من إجمالي الفاتورة.");
        var estimatedNet = estimatedSubtotal - request.DiscountMinor;
        _ = SalePaymentRules.ComputeCheckoutPayment(
            estimatedNet,
            request.PaidAmountMinor,
            !string.IsNullOrWhiteSpace(request.CustomerId),
            request.PaymentMethod);

        return _sales.CompleteSale(request);
    }

    public Sale? GetById(string saleId) => _sales.GetById(saleId);

    public IReadOnlyList<Sale> GetRecent(int limit = 25) => _sales.GetRecent(limit);

    public IReadOnlyList<Sale> Search(SaleHistoryQuery query) => _sales.Search(query);

    public int CountSearch(SaleHistoryQuery query) => _sales.CountSearch(query);

    public (DateTime? OldestLocal, DateTime? NewestLocal) GetSaleDateBounds() => _sales.GetSaleDateBounds();

    public void VoidSale(string saleId, string reason, string actingUserId) =>
        _sales.VoidSale(saleId, reason, actingUserId);

    public SaleReturnRecord PostSaleReturn(SaleReturnRequest request) =>
        _sales.PostSaleReturn(request);

    public SaleReturnWorkspace? GetSaleReturnWorkspace(string saleId) =>
        _sales.GetSaleReturnWorkspace(saleId);

    public SaleReturnRecord? GetSaleReturn(string returnId) =>
        _sales.GetSaleReturn(returnId);

    public bool HasPostedReturn(string saleId) =>
        _sales.HasPostedReturn(saleId);

    public List<QuickSaleReturnMedicineOption> SearchQuickReturnMedicines(string? query) =>
        _sales.SearchQuickReturnMedicines(query);

    public QuickSaleReturnMedicineOption? FindQuickReturnMedicineByBarcode(string barcode) =>
        _sales.FindQuickReturnMedicineByBarcode(barcode);

    public QuickSaleReturnCalculation PreviewQuickSaleReturn(QuickSaleReturnRequest request) =>
        _sales.PreviewQuickSaleReturn(request);

    public QuickSaleReturnRecord PostQuickSaleReturn(QuickSaleReturnRequest request) =>
        _sales.PostQuickSaleReturn(request);

    public QuickSaleReturnRecord? GetQuickSaleReturn(string returnId) =>
        _sales.GetQuickSaleReturn(returnId);
}
