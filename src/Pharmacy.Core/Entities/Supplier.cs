namespace Pharmacy.Core.Entities;

public sealed class Supplier
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    /// <summary>Amount the pharmacy currently owes this supplier (minor units).</summary>
    public long BalanceMinor { get; set; }
    /// <summary>Recorded once, on registration or on the first edit while none exists. Ignored afterwards.</summary>
    public long OpeningBalanceMinor { get; set; }
    public long RowVersion { get; set; } = 1;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }

    // Read-model aggregates
    public long TotalPurchasesMinor { get; set; }
    public long TotalPaidMinor { get; set; }
    public int PurchasesCount { get; set; }
}
