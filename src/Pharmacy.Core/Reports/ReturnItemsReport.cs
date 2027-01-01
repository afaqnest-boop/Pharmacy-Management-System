namespace Pharmacy.Core.Reports;

/// <summary>One returned medicine line. The settlement fields describe its whole document and repeat on each of its lines.</summary>
public sealed class ReturnItemRow
{
    public string ReturnId { get; set; } = string.Empty;
    public string ReturnNumber { get; set; } = string.Empty;
    public string ReturnDateUtc { get; set; } = string.Empty;
    /// <summary>Customer of a quick return, when one was chosen; supplier of a purchase return.</summary>
    public string? PartyName { get; set; }
    public string? PartyCode { get; set; }
    /// <summary>The purchase invoice. Null for quick returns, which may span several sales.</summary>
    public string? InvoiceNumber { get; set; }
    /// <summary>The document came from cancelling its whole purchase invoice.</summary>
    public bool IsInvoiceCancellation { get; set; }
    public string MedicineName { get; set; } = string.Empty;
    public string? BatchNumber { get; set; }
    public string? ExpiryDate { get; set; }
    /// <summary>Every unit of the line, free ones included.</summary>
    public int Quantity { get; set; }
    public int FreeQuantity { get; set; }
    public long ValueMinor { get; set; }
    public long UnitCostMinor { get; set; }
    /// <summary>Quick returns only: see SaleReturnDispositions and SaleReturnWriteOffReasons.</summary>
    public string? Disposition { get; set; }
    public string? WriteOffReason { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string? EmployeeCode { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    /// <summary>The part of the refund that stayed with the supplier as credit.</summary>
    public long SupplierCreditMinor { get; set; }
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
}

/// <summary>Returned medicines of a period, by the date of the return. Amounts are in the base currency.</summary>
public sealed class ReturnItemsReport
{
    public List<ReturnItemRow> Rows { get; set; } = [];

    private IEnumerable<ReturnItemRow> Documents => Rows.DistinctBy(r => r.ReturnId);

    public int ReturnCount => Documents.Count();
    public int CancellationCount => Documents.Count(r => r.IsInvoiceCancellation);
    public int Units => Rows.Sum(r => r.Quantity);
    public int FreeUnits => Rows.Sum(r => r.FreeQuantity);
    public long ValueMinor => Rows.Sum(r => r.ValueMinor);
    public long DebtCancelledMinor => Documents.Sum(r => r.DebtCancelledMinor);
    /// <summary>Money that changed hands, without what stayed as supplier credit.</summary>
    public long PaidBackMinor => Documents.Sum(r => r.RefundMinor - r.SupplierCreditMinor);
    public long SupplierCreditMinor => Documents.Sum(r => r.SupplierCreditMinor);
    public int UnsellableUnits => Rows.Where(r => r.WriteOffReason is not null).Sum(r => r.Quantity);
    public long UnsellableCostMinor => Rows.Where(r => r.WriteOffReason is not null).Sum(r => r.Quantity * r.UnitCostMinor);
}
