namespace Pharmacy.Core.Sales;

public sealed class QuickSaleReturnRequest
{
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? RefundMethod { get; set; }
    public string? FinancialAccountId { get; set; }
    /// <summary>Amount handed back in the account currency, when the account is a foreign one.</summary>
    public long? RefundForeignMinor { get; set; }
    public bool ApplyDebtCancellation { get; set; }
    public string? CustomerId { get; set; }
    public List<QuickSaleReturnMedicineRequest> Lines { get; set; } = [];
}

public sealed class QuickSaleReturnMedicineRequest
{
    public string MedicineId { get; set; } = string.Empty;
    public int ResellableQuantity { get; set; }
    public int WriteOffQuantity { get; set; }
    public string? WriteOffReason { get; set; }
    /// <summary>When set, the quantity is taken only from this invoice. Otherwise the oldest fully paid sales are used.</summary>
    public string? SourceSaleId { get; set; }
}

public sealed class QuickSaleReturnMedicineOption
{
    public string MedicineId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string ArabicName { get; set; } = string.Empty;
    public string? Barcode { get; set; }
    public int RemainingQuantity { get; set; }
}

public sealed class QuickSaleReturnRecord
{
    public string Id { get; set; } = string.Empty;
    public string ReturnNumber { get; set; } = string.Empty;
    public string? ClientRequestId { get; set; }
    public string ReturnDateUtc { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string RecordedByUserId { get; set; } = string.Empty;
    public string ReturnReason { get; set; } = string.Empty;
    public long MerchandiseValueMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    public string? RefundCurrencyCode { get; set; }
    public long? RefundForeignMinor { get; set; }
    public string? RefundMethod { get; set; }
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    public string? LedgerAccountCode { get; set; }
    public bool ApplyDebtCancellation { get; set; }
    public string? CustomerId { get; set; }
    public string? CustomerCode { get; set; }
    public List<QuickSaleReturnRecordItem> Items { get; set; } = [];
    public List<QuickSaleReturnAllocation> Allocations { get; set; } = [];
    public List<QuickSaleReturnSaleMoney> Sales { get; set; } = [];
}

public sealed class QuickSaleReturnRecordItem
{
    public string Id { get; set; } = string.Empty;
    public string QuickSaleReturnId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public long ValueMinor { get; set; }
    public string Disposition { get; set; } = string.Empty;
    public string? WriteOffReason { get; set; }
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    public string? BatchNumber { get; set; }
    public string? ExpiryDate { get; set; }
    public long UnitCostMinor { get; set; }
}

public sealed class QuickSaleReturnAllocation
{
    public string Id { get; set; } = string.Empty;
    public string QuickSaleReturnId { get; set; } = string.Empty;
    public string QuickSaleReturnItemId { get; set; } = string.Empty;
    public string SaleId { get; set; } = string.Empty;
    public string SaleItemId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public long ValueMinor { get; set; }
    public long UnitCostMinor { get; set; }
}

public sealed class QuickSaleReturnSaleMoney
{
    public string SaleId { get; set; } = string.Empty;
    public string? CustomerId { get; set; }
    public long MerchandiseValueMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
}

public sealed class QuickSaleReturnDebtSale
{
    public string SaleId { get; init; } = string.Empty;
    public string CustomerId { get; init; } = string.Empty;
    public long CollectibleRemainingMinor { get; init; }
}

public sealed class QuickSaleReturnDebtAllocation
{
    public string SaleId { get; init; } = string.Empty;
    public string CustomerId { get; init; } = string.Empty;
    public long DebtCancelledMinor { get; init; }
}

public sealed class QuickSaleReturnCalculation
{
    public long MerchandiseValueMinor { get; init; }
    public long DebtReliefMinor { get; init; }
    public long RefundMinor { get; init; }
    public long RemainingDebtMinor { get; init; }
    public string? RefundMethod { get; init; }
    public bool ApplyDebtCancellation { get; init; }
    public string? CustomerId { get; init; }
    public long CogsReversedMinor { get; init; }
    public IReadOnlyList<QuickSaleReturnCalculatedItem> Items { get; init; } = [];
    public IReadOnlyList<QuickSaleReturnCalculatedAllocation> Allocations { get; init; } = [];
    public IReadOnlyList<QuickSaleReturnSaleMoney> Sales { get; init; } = [];
    public IReadOnlyList<QuickSaleReturnDebtAllocation> DebtAllocations { get; init; } = [];
}

public sealed class QuickSaleReturnCalculatedItem
{
    public string Key { get; init; } = string.Empty;
    public string MedicineId { get; init; } = string.Empty;
    public string MedicineArabicName { get; init; } = string.Empty;
    public string? BatchId { get; init; }
    public string? BatchNumber { get; init; }
    public string? ExpiryDate { get; init; }
    public int Quantity { get; init; }
    public long ValueMinor { get; init; }
    public long UnitCostMinor { get; init; }
    public string Disposition { get; init; } = string.Empty;
    public string? WriteOffReason { get; init; }
}

public sealed class QuickSaleReturnCalculatedAllocation
{
    public string ItemKey { get; init; } = string.Empty;
    public string SaleId { get; init; } = string.Empty;
    public string SaleItemId { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public long ValueMinor { get; init; }
    public long UnitCostMinor { get; init; }
}
