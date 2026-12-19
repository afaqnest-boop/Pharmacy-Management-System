namespace Pharmacy.Core.Entities;

public sealed class CustomerOpeningDebt
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string CustomerId { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public long PaidAmountMinor { get; set; }
    public string? ClientRequestId { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;

    public long RemainingMinor => Math.Max(0, AmountMinor - PaidAmountMinor);
    public string PaymentStatus =>
        RemainingMinor <= 0 ? "Paid" : PaidAmountMinor <= 0 ? "Unpaid" : "Partial";
}
