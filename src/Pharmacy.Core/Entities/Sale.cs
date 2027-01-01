using Pharmacy.Core.Sales;

namespace Pharmacy.Core.Entities;

public static class PaymentMethods
{
    public const string Cash = "Cash";
    public const string Card = "Card";
    public const string BankTransfer = "BankTransfer";
    public const string Other = "Other";
    /// <summary>Not money: what the supplier holds for the pharmacy after a return. Only supplier documents use it.</summary>
    public const string SupplierCredit = "SupplierCredit";
}

public static class SaleStatuses
{
    public const string Completed = "Completed";
    public const string Voided = "Voided";

    public static string Describe(string? status) => status switch
    {
        Completed => "مكتملة",
        Voided => "ملغاة",
        _ => status ?? ""
    };
}

public sealed class Sale
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string SaleDateUtc { get; set; } = string.Empty;
    public string? CustomerId { get; set; }
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public long SubtotalMinor { get; set; }
    public long DiscountMinor { get; set; }
    /// <summary>Internal review only — never printed on the customer receipt.</summary>
    public string? DiscountReason { get; set; }
    public long NetTotalMinor { get; set; }
    /// <summary>Total amount applied to this sale (never exceeds NetTotalMinor).</summary>
    public long PaidAmountMinor { get; set; }
    public long ChangeAmountMinor { get; set; }
    public long RemainingMinor => Math.Max(0, NetTotalMinor - PaidAmountMinor);

    /// <summary>Debt cancelled by posted returns. PaidAmountMinor is not reduced by this amount.</summary>
    public long ReturnDebtCancelledMinor { get; set; }

    /// <summary>Unpaid debt still collectible after returns. Original payments stay unchanged.</summary>
    public long CollectibleRemainingMinor => Math.Max(0, RemainingMinor - ReturnDebtCancelledMinor);
    public string PaymentStatus { get; set; } = SalePaymentStatuses.Paid;
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    /// <summary>Checkout/collection account. Null when unpaid or when every payment is historical.</summary>
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    /// <summary>What was received in foreign currencies, for receipts and details. Null when all payments were in the base currency.</summary>
    public string? ForeignPaidText { get; set; }
    public string? ClientRequestId { get; set; }
    /// <summary>Day (yyyy-MM-dd) the customer agreed to pay the rest. Null when none was agreed or nothing was left.</summary>
    public string? DueDate { get; set; }
    public string Status { get; set; } = SaleStatuses.Completed;
    public string CashierUserId { get; set; } = string.Empty;
    public string? CashierCode { get; set; }
    public string? CashierFullName { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string? VoidedAtUtc { get; set; }
    public string? VoidedByUserId { get; set; }
    public string? VoidedByFullName { get; set; }
    public string? VoidReason { get; set; }
    public List<SaleItem> Items { get; set; } = [];
}

public sealed class SaleItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string SaleId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string? MedicineCode { get; set; }
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    /// <summary>Quantity in base units (حبة) — source of truth for stock.</summary>
    public int Quantity { get; set; }
    public long UnitPriceMinor { get; set; }
    public long UnitCostMinor { get; set; }
    public long LineTotalMinor { get; set; }
    /// <summary>Sold packaging label for receipt (optional).</summary>
    public string? PackagingUnitNameAr { get; set; }
    /// <summary>Entered qty in packaging unit (optional display).</summary>
    public int? PackagingQty { get; set; }
    public int PackagingFactor { get; set; } = 1;
}

public sealed class SaleCheckoutRequest
{
    public string? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public long DiscountMinor { get; set; }
    public string? DiscountReason { get; set; }
    /// <summary>Manager who approved a discount above the limit, when the cashier may not give it alone.</summary>
    public string? DiscountApprovedByUserId { get; set; }
    /// <summary>Cash tendered / amount received at checkout. May exceed net for change.</summary>
    public long PaidAmountMinor { get; set; }
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    public string? FinancialAccountId { get; set; }
    /// <summary>Amount received in the account currency, when it is a foreign one. Replaces <see cref="PaidAmountMinor"/>.</summary>
    public long? ForeignTenderedMinor { get; set; }
    public decimal ExchangeRate { get; set; }
    public string CashierUserId { get; set; } = string.Empty;
    public string? ClientRequestId { get; set; }
    public DateTime? SaleDateUtcOverride { get; set; }
    /// <summary>Optional. Kept only when the customer still owes something.</summary>
    public DateTime? DueDate { get; set; }
    public List<SaleCheckoutItemRequest> Items { get; set; } = [];
}

public sealed class SaleCheckoutItemRequest
{
    public string MedicineId { get; set; } = string.Empty;
    /// <summary>Entered quantity in the chosen packaging unit (converted to base before FEFO).</summary>
    public int Quantity { get; set; }
    /// <summary>Price per chosen packaging unit; converted to per-base for storage.</summary>
    public long UnitPriceMinor { get; set; }
    public string? PackagingUnitNameAr { get; set; }
    public int PackagingFactor { get; set; } = 1;
}
