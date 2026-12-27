using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Sales;

public sealed class SaleReturnRequest
{
    public string SaleId { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? RefundMethod { get; set; }
    public string? FinancialAccountId { get; set; }
    /// <summary>Amount handed back in the account currency, when the account is a foreign one.</summary>
    public long? RefundForeignMinor { get; set; }
    public List<SaleReturnQuantityRequest> Lines { get; set; } = [];
}

public sealed class SaleReturnRecord
{
    public string Id { get; set; } = string.Empty;
    public string SaleId { get; set; } = string.Empty;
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
    public List<SaleReturnRecordItem> Items { get; set; } = [];
}

/// <summary>
/// Read model for the return screen. Line order matches return posting.
/// </summary>
public sealed class SaleReturnWorkspace
{
    public Sale Sale { get; set; } = new();
    public List<SaleReturnLineOption> Lines { get; set; } = [];
    public List<SaleReturnRecord> Returns { get; set; } = [];
    public long PreviouslyCancelledDebtMinor { get; set; }
    public long PreviouslyRefundedMinor { get; set; }
}

public sealed class SaleReturnLineOption
{
    public string SaleItemId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? BatchNumber { get; set; }
    public string? ExpiryDate { get; set; }
    public bool BatchExpired { get; set; }
    public int SoldQuantity { get; set; }
    public int PreviouslyReturnedQuantity { get; set; }
    public long PreviouslyReturnedValueMinor { get; set; }
    public int RemainingQuantity => Math.Max(0, SoldQuantity - PreviouslyReturnedQuantity);
    public long UnitPriceMinor { get; set; }
    public long LineTotalMinor { get; set; }
    public long UnitCostMinor { get; set; }
    public string? PackagingUnitNameAr { get; set; }
    public int? PackagingQty { get; set; }
    public int PackagingFactor { get; set; } = 1;
}

public sealed class SaleReturnRecordItem
{
    public string Id { get; set; } = string.Empty;
    public string SaleReturnId { get; set; } = string.Empty;
    public string SaleItemId { get; set; } = string.Empty;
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
