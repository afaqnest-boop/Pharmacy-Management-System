namespace Pharmacy.Core.Entities;

public sealed class SalePayment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public long AmountMinor { get; set; }
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    public string PaidAtUtc { get; set; } = string.Empty;
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? RecordedByFullName { get; set; }
    public string? Notes { get; set; }
    public string? ClientRequestId { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public List<SalePaymentAllocation> Allocations { get; set; } = [];
}

public sealed class SalePaymentAllocation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PaymentId { get; set; } = string.Empty;
    public string SaleId { get; set; } = string.Empty;
    public string? OpeningDebtId { get; set; }
    public string? SaleInvoiceNumber { get; set; }
    public long AmountMinor { get; set; }
}

public sealed class CustomerPaymentRequest
{
    public string CustomerId { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? ClientRequestId { get; set; }
    /// <summary>Explicit allocations. Sum must equal AmountMinor.</summary>
    public List<CustomerPaymentAllocationRequest> Allocations { get; set; } = [];
}

public sealed class CustomerPaymentAllocationRequest
{
    public string SaleId { get; set; } = string.Empty;
    public string? OpeningDebtId { get; set; }
    public long AmountMinor { get; set; }
}
