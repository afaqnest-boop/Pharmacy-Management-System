using Pharmacy.Core.Accounting;
using Pharmacy.Core.Purchases;

namespace Pharmacy.Core.Entities;

public sealed class Purchase
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string? SupplierId { get; set; }
    public string? SupplierCode { get; set; }
    public string? SupplierName { get; set; }
    public string? SupplierInvoiceRef { get; set; }
    public string PurchaseDateUtc { get; set; } = string.Empty;
    /// <summary>Net payable after discount (kept as TotalCostMinor for report compatibility).</summary>
    public long TotalCostMinor { get; set; }
    public long DiscountMinor { get; set; }
    public long PaidAmountMinor { get; set; }
    public long RemainingMinor => Math.Max(0, TotalCostMinor - PaidAmountMinor);
    /// <summary>Debt cancelled by posted supplier returns. PaidAmountMinor is not reduced.</summary>
    public long ReturnDebtCancelledMinor { get; set; }
    public long CollectibleRemainingMinor => Math.Max(0, RemainingMinor - ReturnDebtCancelledMinor);
    /// <summary>
    /// Currency the supplier invoice is owed in, or null for the base currency. The plain amounts above are always in
    /// the base currency, valued at <see cref="ExchangeRate"/>; the Foreign ones are what the supplier is really owed.
    /// </summary>
    public string? CurrencyCode { get; set; }
    public decimal? ExchangeRate { get; set; }
    public long ForeignTotalMinor { get; set; }
    public long ForeignPaidMinor { get; set; }
    public long ForeignDebtCancelledMinor { get; set; }
    public bool IsForeign => CurrencyCode is not null;
    /// <summary>Invoice value taken back by supplier returns, in the base currency.</summary>
    public long ReturnedValueMinor { get; set; }
    public long NativeReturnedMinor => IsForeign ? ExchangeRules.ForeignShare(TotalCostMinor, ForeignTotalMinor, ReturnedValueMinor) : ReturnedValueMinor;
    /// <summary>Reversed as a whole. The invoice stays in the log; see PurchaseCorrectionRules.CancellationRequestId.</summary>
    public bool IsCancelled { get; set; }
    /// <summary>Everything on the invoice went back to the supplier, so nothing of it is left to pay.</summary>
    public bool IsFullyReturned => TotalCostMinor > 0 && ReturnedValueMinor >= TotalCostMinor;
    /// <summary>Some of the free goods on the invoice were not returned to the supplier.</summary>
    public bool KeepsFreeGoods { get; set; }
    public long NativeTotalMinor => IsForeign ? ForeignTotalMinor : TotalCostMinor;
    public long NativePaidMinor => IsForeign ? ForeignPaidMinor : PaidAmountMinor;
    public long NativeDebtCancelledMinor => IsForeign ? ForeignDebtCancelledMinor : ReturnDebtCancelledMinor;
    /// <summary>What is still owed, in the invoice currency.</summary>
    public long NativeRemainingMinor => Math.Max(0, NativeTotalMinor - NativePaidMinor - NativeDebtCancelledMinor);
    public string PaymentStatus { get; set; } = PurchasePaymentStatuses.Unpaid;
    public string? PaymentMethod { get; set; }
    /// <summary>Account used for invoice payments. Null when unpaid or when every payment is historical.</summary>
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    public string? ClientRequestId { get; set; }
    public string? Notes { get; set; }
    /// <summary>Agreed day (yyyy-MM-dd, local) for paying what is still owed. Null when none was set.</summary>
    public string? DueDate { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? RecordedByCode { get; set; }
    public string? RecordedByFullName { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public List<PurchaseItem> Items { get; set; } = [];
}

public sealed class PurchaseItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PurchaseId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string BatchId { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty; // yyyy-MM-dd
    /// <summary>Everything received in base units (حبة): purchased and free together.</summary>
    public int Quantity { get; set; }
    /// <summary>Part of <see cref="Quantity"/> the supplier gave free. It is stocked but never owed.</summary>
    public int FreeQuantity { get; set; }
    public int PurchasedQuantity => Quantity - FreeQuantity;
    /// <summary>Stock cost per base unit. With free goods it is the line's cost spread over all units received.</summary>
    public long UnitCostMinor { get; set; }
    public long UnitSalePriceMinor { get; set; }
    public long LineTotalMinor { get; set; }
    /// <summary>Line total in the invoice currency, when that is a foreign one.</summary>
    public long? ForeignLineTotalMinor { get; set; }
    public string? PackagingUnitNameAr { get; set; }
    public int? PackagingQty { get; set; }
    public int PackagingFactor { get; set; } = 1;
    /// <summary>Mixed-quantity note for display and audit only (JSON, see PackagingUnitRules.BreakdownToJson).</summary>
    public string? PackagingBreakdown { get; set; }
}

public enum PurchasePaymentMode
{
    /// <summary>Pay <see cref="PurchaseCreateRequest.PaidAmountMinor"/> (existing behavior).</summary>
    ManualAmount = 0,
    /// <summary>Pay the whole net total as calculated on receive.</summary>
    PayFullAmount = 1,
    /// <summary>Pay nothing now; the whole net total becomes supplier debt.</summary>
    SupplierDebt = 2
}

public sealed class PurchaseCreateRequest
{
    public string? SupplierId { get; set; }
    public string? SupplierInvoiceRef { get; set; }
    public string? Notes { get; set; }
    /// <summary>Optional day for paying the rest; kept only when something stays owed.</summary>
    public DateTime? DueDate { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public DateTime? PurchaseDateUtcOverride { get; set; }
    public long DiscountMinor { get; set; }
    /// <summary>Used only when <see cref="PaymentMode"/> is <see cref="PurchasePaymentMode.ManualAmount"/>.</summary>
    public long PaidAmountMinor { get; set; }
    /// <summary>How the amount paid at receive is decided; resolved against the authoritative net total.</summary>
    public PurchasePaymentMode PaymentMode { get; set; } = PurchasePaymentMode.ManualAmount;
    /// <summary>Method for the initial amount paid at receive. Defaults to Cash.</summary>
    public string PaymentMethod { get; set; } = PaymentMethods.Cash;
    public string? FinancialAccountId { get; set; }
    /// <summary>Foreign invoice currency. Item costs, discount and paid amount are then in it; sale prices stay in the base currency.</summary>
    public string? CurrencyCode { get; set; }
    public decimal ExchangeRate { get; set; }
    /// <summary>What leaves the paying account in its own currency, when that differs from the invoice currency.</summary>
    public long? PaidFromAccountMinor { get; set; }
    /// <summary>Taken from what the supplier holds for the pharmacy, in the invoice currency. Comes on top of the paid amount.</summary>
    public long SupplierCreditMinor { get; set; }
    /// <summary>Optional idempotency key to prevent duplicate stock increases on double-submit.</summary>
    public string? ClientRequestId { get; set; }
    public List<PurchaseCreateItemRequest> Items { get; set; } = [];
}

public sealed class PurchaseCreateItemRequest
{
    public string MedicineId { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty; // yyyy-MM-dd
    /// <summary>Entered purchased quantity in the chosen packaging unit. 0 only when the line is free goods alone.</summary>
    public int Quantity { get; set; }
    /// <summary>Units the supplier gave free on top of <see cref="Quantity"/>, counted in <see cref="FreeUnitFactor"/>.</summary>
    public int FreeQuantity { get; set; }
    /// <summary>Factor of the unit the free quantity is counted in. 0 means the unit the cost is quoted in.</summary>
    public int FreeUnitFactor { get; set; }
    /// <summary>Cost per chosen packaging unit; normalized to per-base on receive.</summary>
    public long UnitCostMinor { get; set; }
    /// <summary>When &gt; 0, sale price per packaging unit → normalized to per-base on Medicines.</summary>
    public long UnitSalePriceMinor { get; set; }
    public string? PackagingUnitNameAr { get; set; }
    public int PackagingFactor { get; set; } = 1;
    /// <summary>
    /// Factor of the unit the cost and sale price are quoted in, when it differs from the quantity's unit: a mixed
    /// quantity is sent in base units (factor 1) while its price stays per carton, say. 0 means <see cref="PackagingFactor"/>.
    /// </summary>
    public int PriceUnitFactor { get; set; }
    /// <summary>Optional mixed-quantity note (JSON); its parts must add up to the received base quantity.</summary>
    public string? PackagingBreakdown { get; set; }
}
