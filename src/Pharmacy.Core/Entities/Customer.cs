namespace Pharmacy.Core.Entities;

public sealed class Customer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    /// <summary>Cached outstanding AR balance (minor units). Updated transactionally with sales/payments.</summary>
    public long BalanceMinor { get; set; }
    /// <summary>Used only when registering a new customer. Ignored on edit.</summary>
    public long OpeningDebtMinor { get; set; }
    /// <summary>Optional credit limit (minor units). Zero means no limit.</summary>
    public long CreditLimitMinor { get; set; }
    /// <summary>Optional idempotency key for a new-customer registration that records opening debt.</summary>
    public string? ClientRequestId { get; set; }
    public long RowVersion { get; set; } = 1;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }

    // Read-model aggregates
    public long TotalSalesMinor { get; set; }
    public long TotalPaidMinor { get; set; }
    public int SalesCount { get; set; }
}

public sealed class CustomerOverview
{
    public int TotalCustomers { get; set; }
    public int CustomersWithDebt { get; set; }
    public long TotalOutstandingMinor { get; set; }
}

public sealed class CustomerAccount
{
    public Customer Customer { get; set; } = new();
    public IReadOnlyList<Sale> Sales { get; set; } = [];
    public IReadOnlyList<Sale> OutstandingSales { get; set; } = [];
    public IReadOnlyList<SalePayment> Payments { get; set; } = [];
    public CustomerOpeningDebt? OpeningDebt { get; set; }
}
