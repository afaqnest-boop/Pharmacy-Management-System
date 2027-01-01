using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;

namespace Pharmacy.Desktop.Printing;

public sealed class PurchaseReturnReceiptLine
{
    public string MedicineCode { get; init; } = string.Empty;
    public string MedicineName { get; init; } = string.Empty;
    public string? BatchNumber { get; init; }
    public string? ExpiryDate { get; init; }
    /// <summary>Everything returned, free units included.</summary>
    public int Quantity { get; init; }
    public int FreeQuantity { get; init; }

    public string QuantityText => FreeQuantity == 0
        ? $"{Quantity} حبة"
        : Quantity == FreeQuantity ? $"{FreeQuantity} حبة مجانية"
        : $"{Quantity - FreeQuantity} حبة + {FreeQuantity} مجانية";
}

public sealed class PurchaseReturnReceiptDocument
{
    public string ReturnNumber { get; init; } = string.Empty;
    public string ReturnDateUtc { get; init; } = string.Empty;
    public string PurchaseNumber { get; init; } = string.Empty;
    public string SupplierName { get; init; } = "—";
    public string? SupplierCode { get; init; }
    public string RecordedByName { get; init; } = "—";
    public string? RecordedByCode { get; init; }
    public long MerchandiseValueMinor { get; init; }
    public long DebtCancelledMinor { get; init; }
    public long RefundMinor { get; init; }
    public string? RefundMethod { get; init; }
    /// <summary>Refund kept by the supplier, in the invoice currency: what was handed over at once, and what stayed.</summary>
    public long ReceivedNowMinor { get; init; }
    public long KeptCreditMinor { get; init; }
    public string? CreditCurrencyCode { get; init; }
    public string? FinancialAccountId { get; init; }
    public string? FinancialAccountCode { get; init; }
    public string? FinancialAccountNameAr { get; init; }
    public bool FinancialAccountIsActive { get; init; } = true;
    public List<PurchaseReturnReceiptLine> Lines { get; init; } = [];

    public static PurchaseReturnReceiptDocument From(
        PurchaseReturnRecord record,
        string purchaseNumber,
        string? supplierName,
        string? supplierCode = null) =>
        new()
        {
            ReturnNumber = record.ReturnNumber,
            ReturnDateUtc = record.ReturnDateUtc,
            PurchaseNumber = purchaseNumber,
            SupplierName = string.IsNullOrWhiteSpace(supplierName) ? "—" : supplierName,
            SupplierCode = supplierCode,
            RecordedByName = string.IsNullOrWhiteSpace(record.RecordedByFullName) ? "—" : record.RecordedByFullName,
            RecordedByCode = record.RecordedByCode,
            MerchandiseValueMinor = record.MerchandiseValueMinor,
            DebtCancelledMinor = record.DebtCancelledMinor,
            RefundMinor = record.RefundMinor,
            RefundMethod = record.RefundMethod,
            ReceivedNowMinor = record.ReceivedNowMinor,
            KeptCreditMinor = record.RefundMethod == PaymentMethods.SupplierCredit
                ? (record.RefundForeignMinor ?? record.RefundMinor) - record.ReceivedNowMinor
                : 0,
            CreditCurrencyCode = record.RefundCurrencyCode,
            FinancialAccountId = record.FinancialAccountId,
            FinancialAccountCode = record.FinancialAccountCode,
            FinancialAccountNameAr = record.FinancialAccountNameAr,
            FinancialAccountIsActive = record.FinancialAccountIsActive,
            Lines = record.Items.Select(item => new PurchaseReturnReceiptLine
            {
                MedicineName = item.MedicineArabicName,
                BatchNumber = item.BatchNumber,
                ExpiryDate = item.ExpiryDate,
                Quantity = item.Quantity,
                FreeQuantity = item.FreeQuantity
            }).ToList()
        };
}
