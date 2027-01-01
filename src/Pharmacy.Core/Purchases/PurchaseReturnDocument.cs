using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Purchases;

public sealed class PurchaseReturnRequest
{
    public string PurchaseId { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? RefundMethod { get; set; }
    public string? FinancialAccountId { get; set; }
    /// <summary>Handed over now out of a refund kept as credit (method <see cref="PaymentMethods.SupplierCredit"/>).</summary>
    public SupplierCreditReceiptRequest? ReceivedNow { get; set; }
    /// <summary>What the supplier handed back in the account currency, when the account is a foreign one.</summary>
    public long? RefundForeignMinor { get; set; }
    public List<PurchaseReturnQuantityRequest> Lines { get; set; } = [];
}

public sealed class PurchaseReturnRecord
{
    public string Id { get; set; } = string.Empty;
    public string PurchaseId { get; set; } = string.Empty;
    public string ReturnNumber { get; set; } = string.Empty;
    public string? ClientRequestId { get; set; }
    public string ReturnDateUtc { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? RecordedByCode { get; set; }
    public string RecordedByFullName { get; set; } = string.Empty;
    public string ReturnReason { get; set; } = string.Empty;
    public long MerchandiseValueMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    /// <summary>Debt cancelled in the invoice currency, for a foreign invoice.</summary>
    public long ForeignDebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    public string? RefundCurrencyCode { get; set; }
    public long? RefundForeignMinor { get; set; }
    /// <summary>Handed over at the return itself out of a refund kept as credit, in the invoice currency.</summary>
    public long ReceivedNowMinor { get; set; }
    public string? RefundMethod { get; set; }
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    public string? FinancialAccountNameAr
    {
        get => field ?? (RefundMethod == PaymentMethods.SupplierCredit ? SupplierCreditRules.AccountLabel : null);
        set;
    }
    public bool FinancialAccountIsActive { get; set; } = true;
    public string? LedgerAccountCode { get; set; }
    public List<PurchaseReturnRecordItem> Items { get; set; } = [];
}

public sealed class PurchaseReturnRecordItem
{
    public string Id { get; set; } = string.Empty;
    public string PurchaseReturnId { get; set; } = string.Empty;
    public string PurchaseItemId { get; set; } = string.Empty;
    /// <summary>Everything that left the stock: purchased and free units together.</summary>
    public int Quantity { get; set; }
    /// <summary>Free part of <see cref="Quantity"/>, returned without value.</summary>
    public int FreeQuantity { get; set; }
    public int PurchasedQuantity => Quantity - FreeQuantity;
    public long ValueMinor { get; set; }
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    public string? BatchNumber { get; set; }
    public string? ExpiryDate { get; set; }
    public long UnitCostMinor { get; set; }
}

public sealed class PurchaseReturnLineOption
{
    public string PurchaseItemId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    public string? BatchNumber { get; set; }
    public string? ExpiryDate { get; set; }
    /// <summary>Units paid for; <see cref="FreeQuantity"/> came on top of them.</summary>
    public int PurchasedQuantity { get; set; }
    public int FreeQuantity { get; set; }
    public int ReceivedQuantity => PurchasedQuantity + FreeQuantity;
    public int PreviouslyReturnedQuantity { get; set; }
    public int PreviouslyReturnedFreeQuantity { get; set; }
    public long PreviouslyReturnedValueMinor { get; set; }
    /// <summary>Units of the line that can still leave the stock, purchased and free together.</summary>
    public int ReturnableQuantity { get; set; }
    /// <summary>Free units not returned yet, as far as the stock still covers them.</summary>
    public int ReturnableFreeQuantity => Math.Min(FreeQuantity - PreviouslyReturnedFreeQuantity, ReturnableQuantity);
    public int ReturnablePurchasedQuantity => Math.Min(PurchasedQuantity - PreviouslyReturnedQuantity, ReturnableQuantity);
    public bool ProvenanceEstablished { get; set; }
    public long UnitCostMinor { get; set; }
    public long LineTotalMinor { get; set; }
}

public sealed class PurchaseReturnWorkspace
{
    public Purchase Purchase { get; set; } = new();
    public List<PurchaseReturnLineOption> Lines { get; set; } = [];
    public List<PurchaseReturnRecord> Returns { get; set; } = [];
    /// <summary>Part of the invoice paid from supplier credit and not given back yet, in the invoice currency.</summary>
    public long CreditPaidMinor { get; set; }
}
