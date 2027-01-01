namespace Pharmacy.Core.Reports;

public static class PartyStatementKinds
{
    public const string Opening = "Opening";
    public const string Invoice = "Invoice";
    public const string Payment = "Payment";
    public const string DebtCancel = "DebtCancel";
    public const string Refund = "Refund";
    public const string Void = "Void";
    /// <summary>A refund the supplier kept for the pharmacy.</summary>
    public const string CreditKept = "CreditKept";
    /// <summary>Money handed over from that credit.</summary>
    public const string CreditReceipt = "CreditReceipt";
}

public sealed class PartyStatementLine
{
    public string OccurredAtUtc { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string KindLabel { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long DebitMinor { get; set; }
    public long CreditMinor { get; set; }
    public long RefundMinor { get; set; }
    public long RunningBalanceMinor { get; set; }
    public int SortOrder { get; set; }
}

public sealed class PartyStatement
{
    public string PartyId { get; set; } = string.Empty;
    public string PartyName { get; set; } = string.Empty;
    public string? PartyCode { get; set; }
    /// <summary>Foreign currency of every amount in the statement, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
    public long OpeningBalanceMinor { get; set; }
    public long ClosingBalanceMinor { get; set; }
    public long PeriodDebitMinor { get; set; }
    public long PeriodCreditMinor { get; set; }
    public long PeriodRefundMinor { get; set; }
    /// <summary>What the supplier holds for the pharmacy at the end of the period. Not part of the running balance.</summary>
    public long SupplierCreditMinor { get; set; }
    public List<PartyStatementLine> Lines { get; set; } = [];
}

public sealed class CustomerAgingRow
{
    public string CustomerId { get; set; } = string.Empty;
    public string? CustomerCode { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public long CurrentMinor { get; set; }
    public long Days31To60Minor { get; set; }
    public long Days61To90Minor { get; set; }
    public long Over90Minor { get; set; }
    /// <summary>Last debt collection up to the report day. Money taken while selling does not count, as in the collection log.</summary>
    public string? LastPaymentAtUtc { get; set; }
    public long TotalMinor => CurrentMinor + Days31To60Minor + Days61To90Minor + Over90Minor;
}

public sealed class CustomerAgingReport
{
    public DateTime AsOfLocalDate { get; set; }
    public long TotalCurrentMinor { get; set; }
    public long TotalDays31To60Minor { get; set; }
    public long TotalDays61To90Minor { get; set; }
    public long TotalOver90Minor { get; set; }
    public long TotalMinor => TotalCurrentMinor + TotalDays31To60Minor + TotalDays61To90Minor + TotalOver90Minor;
    public List<CustomerAgingRow> Rows { get; set; } = [];
}

public sealed class CustomerCollectionLogRow
{
    public string PaymentId { get; set; } = string.Empty;
    public string PaymentNumber { get; set; } = string.Empty;
    public string PaidAtUtc { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public string? CustomerCode { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    public string EmployeeName { get; set; } = string.Empty;
    public string? EmployeeCode { get; set; }
    public long AmountMinor { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public string AllocationText { get; set; } = string.Empty;
    public string? Notes { get; set; }
}

public sealed class CustomerCollectionLog
{
    public int PaymentCount { get; set; }
    public long TotalMinor { get; set; }
    public List<CustomerCollectionLogRow> Rows { get; set; } = [];
}
