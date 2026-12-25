namespace Pharmacy.Core.Entities;

public sealed class PurchasePayment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PaymentNumber { get; set; } = string.Empty;
    public string? SupplierId { get; set; }
    public string? SupplierCode { get; set; }
    public string? SupplierName { get; set; }
    public long AmountMinor { get; set; }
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
    public List<PurchasePaymentAllocation> Allocations { get; set; } = [];
}

public sealed class PurchasePaymentAllocation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PaymentId { get; set; } = string.Empty;
    public string PurchaseId { get; set; } = string.Empty;
    public string? PurchaseInvoiceNumber { get; set; }
    public string? OpeningBalanceId { get; set; }
    public long AmountMinor { get; set; }
}

public sealed class SupplierPaymentRequest
{
    public string SupplierId { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    public string? FinancialAccountId { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? ClientRequestId { get; set; }
    public List<SupplierPaymentAllocationRequest> Allocations { get; set; } = [];
}

public sealed class SupplierPaymentAllocationRequest
{
    /// <summary>Empty when the allocation targets the supplier opening balance.</summary>
    public string PurchaseId { get; set; } = string.Empty;
    public string? OpeningBalanceId { get; set; }
    public long AmountMinor { get; set; }

    public bool IsOpeningBalance => !string.IsNullOrWhiteSpace(OpeningBalanceId);

    /// <summary>Distinct key used by allocation validation for either target.</summary>
    public string TargetKey => IsOpeningBalance ? "opening:" + OpeningBalanceId!.Trim() : PurchaseId;
}

public sealed class SupplierOverview
{
    public int TotalSuppliers { get; set; }
    public int SuppliersWithDebt { get; set; }
    public long TotalOutstandingMinor { get; set; }
}

public sealed class SupplierAccount
{
    public Supplier Supplier { get; set; } = new();
    public IReadOnlyList<Purchase> Purchases { get; set; } = [];
    public IReadOnlyList<Purchase> OutstandingPurchases { get; set; } = [];
    public IReadOnlyList<PurchasePayment> Payments { get; set; } = [];
    public SupplierOpeningBalance? OpeningBalance { get; set; }
}
