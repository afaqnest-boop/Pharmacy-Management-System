namespace Pharmacy.Core.Entities;

/// <summary>Amount owed to a supplier before the system was used. Paid down through supplier payments.</summary>
public sealed class SupplierOpeningBalance
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string SupplierId { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public long PaidAmountMinor { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;

    /// <summary>Currency owed, or null for the base currency. The amounts above are its value in the base currency.</summary>
    public string? CurrencyCode { get; set; }
    public decimal? ExchangeRate { get; set; }
    public long ForeignAmountMinor { get; set; }
    public long ForeignPaidMinor { get; set; }

    public long RemainingMinor => Math.Max(0, AmountMinor - PaidAmountMinor);
    public long NativeAmountMinor => CurrencyCode is null ? AmountMinor : ForeignAmountMinor;
    public long NativePaidMinor => CurrencyCode is null ? PaidAmountMinor : ForeignPaidMinor;
    public long NativeRemainingMinor => Math.Max(0, NativeAmountMinor - NativePaidMinor);

    public const string DisplayName = "رصيد افتتاحي";
}
