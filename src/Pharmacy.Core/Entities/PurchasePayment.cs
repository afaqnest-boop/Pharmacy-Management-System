namespace Pharmacy.Core.Entities;

public sealed class PurchasePayment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PaymentNumber { get; set; } = string.Empty;
    public string? SupplierId { get; set; }
    public string? SupplierCode { get; set; }
    public string? SupplierName { get; set; }
    /// <summary>Debt cleared, valued in the base currency at the rate the debt was recorded with.</summary>
    public long AmountMinor { get; set; }
    /// <summary>Currency of the debt, or null for the base currency.</summary>
    public string? DebtCurrencyCode { get; set; }
    public long? DebtForeignMinor { get; set; }
    /// <summary>Currency of the paying account, or null for the base currency.</summary>
    public string? PaidCurrencyCode { get; set; }
    /// <summary>What left the account in its own currency. Null for an ordinary payment in the base currency.</summary>
    public long? PaidMinor { get; set; }
    public long? PaidBaseMinor { get; set; }
    public decimal? ExchangeRate { get; set; }
    /// <summary>Debt cleared, in the debt currency.</summary>
    public long NativeDebtMinor => DebtForeignMinor ?? AmountMinor;
    public long NativePaidMinor => PaidMinor ?? AmountMinor;
    public bool IsCrossCurrency => (DebtCurrencyCode ?? "") != (PaidCurrencyCode ?? "");
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    /// <summary>Selected financial account. Historical rows stay null and keep using the method fallback.</summary>
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    /// <summary>Arabic name of the stored account. Null for historical rows.</summary>
    public string? FinancialAccountNameAr
    {
        get => field ?? (PaymentMethod == PaymentMethods.SupplierCredit ? Purchases.SupplierCreditRules.AccountLabel : null);
        set;
    }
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
    public long? ForeignMinor { get; set; }
}

public sealed class SupplierPaymentRequest
{
    public string SupplierId { get; set; } = string.Empty;
    /// <summary>Debt to clear, in <see cref="DebtCurrencyCode"/>. Allocations use the same currency.</summary>
    public long AmountMinor { get; set; }
    public string? DebtCurrencyCode { get; set; }
    /// <summary>What leaves the account in its own currency; needed only when that differs from the debt currency.</summary>
    public long? PaidMinor { get; set; }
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

/// <summary>Amount owed in one foreign currency, with its value in the base currency at the recorded rates.</summary>
public sealed record CurrencyDebt(string CurrencyCode, long ForeignMinor, long BaseMinor);

public sealed class SupplierOverview
{
    public int TotalSuppliers { get; set; }
    public int SuppliersWithDebt { get; set; }
    public long TotalOutstandingMinor { get; set; }
    /// <summary>Debt in each foreign currency; the total above already includes it at book value.</summary>
    public IReadOnlyList<CurrencyDebt> ForeignDebts { get; set; } = [];
}

public sealed class SupplierAccount
{
    public Supplier Supplier { get; set; } = new();
    public IReadOnlyList<Purchase> Purchases { get; set; } = [];
    public IReadOnlyList<Purchase> OutstandingPurchases { get; set; } = [];
    public IReadOnlyList<PurchasePayment> Payments { get; set; } = [];
    /// <summary>Opening balance in the base currency.</summary>
    public SupplierOpeningBalance? OpeningBalance { get; set; }
    /// <summary>All opening balances, at most one per currency.</summary>
    public IReadOnlyList<SupplierOpeningBalance> OpeningBalances { get; set; } = [];
    /// <summary>What the supplier holds for the pharmacy, per currency. Separate from what the pharmacy owes.</summary>
    public IReadOnlyList<Purchases.SupplierCreditBalance> Credits { get; set; } = [];
}
