namespace Pharmacy.Core.Sales;

public sealed class SaleHistoryQuery
{
    public DateTime LocalFrom { get; set; }
    public DateTime LocalTo { get; set; }
    public string? Text { get; set; }
    /// <summary>Null or empty returns every status. Otherwise <see cref="Pharmacy.Core.Entities.SaleStatuses"/>.</summary>
    public string? Status { get; set; }
    public int Limit { get; set; } = SaleVoidRules.MaxHistoryResults;
}
