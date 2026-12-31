namespace Pharmacy.Core.Sales;

/// <summary>Order of the sales log. Invoices that are equal in it stay newest first.</summary>
public enum SaleHistorySort
{
    Newest,
    Oldest,
    CustomerAscending,
    CustomerDescending,
    NetHighest,
    NetLowest,
    CashierAscending,
    UnpaidFirst,
    PaidFirst,
    InvoiceNumber,
    VoidedFirst
}

public sealed class SaleHistoryQuery
{
    public DateTime LocalFrom { get; set; }
    public DateTime LocalTo { get; set; }
    public string? Text { get; set; }
    /// <summary>Null or empty returns every status. Otherwise <see cref="Pharmacy.Core.Entities.SaleStatuses"/>.</summary>
    public string? Status { get; set; }
    public int Limit { get; set; } = SaleVoidRules.MaxHistoryResults;
    public SaleHistorySort Sort { get; set; }
    /// <summary>Rows to skip, in the order of <see cref="Sort"/>, for paging.</summary>
    public int Offset { get; set; }
}
