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
    /// <summary>Opening debts in foreign currencies, recorded once per currency.</summary>
    public List<SupplierForeignOpening> ForeignOpenings { get; set; } = [];
    /// <summary>Read model: what is owed in each foreign currency. <see cref="BalanceMinor"/> includes its book value.</summary>
    public IReadOnlyList<CurrencyDebt> ForeignDebts { get; set; } = [];
    /// <summary>Read model: what the supplier holds for the pharmacy, per currency. Not part of the balance.</summary>
    public IReadOnlyList<Purchases.SupplierCreditBalance> Credits { get; set; } = [];
    /// <summary>Read model: the part of the balance owed in the base currency itself.</summary>
    public long BaseCurrencyDebtMinor => BalanceMinor - ForeignDebts.Sum(d => d.BaseMinor);
    public long RowVersion { get; set; } = 1;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }

    // Read-model aggregates
    public long TotalPurchasesMinor { get; set; }
    public long TotalPaidMinor { get; set; }
    public int PurchasesCount { get; set; }
}

public sealed class SupplierForeignOpening
{
    public string CurrencyCode { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public decimal ExchangeRate { get; set; }
}
