namespace Pharmacy.Core.Entities;

public sealed class SalePayment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PaymentNumber { get; set; } = string.Empty;
    public string? CustomerId { get; set; }
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    /// <summary>Applied to the customer's debt or invoice, in the base currency.</summary>
    public long AmountMinor { get; set; }
    /// <summary>Currency received, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
    public long? ForeignMinor { get; set; }
    public decimal? ExchangeRate { get; set; }
    /// <summary>Change handed back from the base cash drawer against foreign money.</summary>
    public long ChangeMinor { get; set; }
    /// <summary>Ledger code the change left from. Not stored on the payment row.</summary>
    public string? ChangeAccountCode { get; set; }
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    /// <summary>Selected financial account. Historical rows stay null and keep using the method fallback.</summary>
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    /// <summary>Arabic name of the stored account. Null for historical rows.</summary>
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    /// <summary>Resolved ledger code for posting. Not stored on the payment row.</summary>
    public string? LedgerAccountCode { get; set; }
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
    public string? FinancialAccountId { get; set; }
    /// <summary>Amount received in the account currency, when the account is a foreign one. Anything above AmountMinor is change.</summary>
    public long? ForeignMinor { get; set; }
    public decimal ExchangeRate { get; set; }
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
