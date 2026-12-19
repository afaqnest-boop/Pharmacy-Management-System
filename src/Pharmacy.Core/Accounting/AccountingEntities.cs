namespace Pharmacy.Core.Accounting;

public sealed class Account
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string NormalSide { get; set; } = AccountSides.Debit;
    public bool IsSystem { get; set; }
    public bool IsPostable { get; set; } = true;
    public bool IsActive { get; set; } = true;
}

public sealed class JournalLineDraft
{
    public string AccountCode { get; set; } = string.Empty;
    public long DebitMinor { get; set; }
    public long CreditMinor { get; set; }
    public string? PaymentMethod { get; set; }
    public string? PartyType { get; set; }
    public string? PartyId { get; set; }
    public string? Memo { get; set; }
}

public sealed class JournalEntryDraft
{
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string SourcePurpose { get; set; } = JournalPurposes.Post;
    public string Description { get; set; } = string.Empty;
    public string ResponsibleUserId { get; set; } = string.Empty;
    public string EntryDateUtc { get; set; } = string.Empty;
    public string? ReversesEntryId { get; set; }
    public string? ClientRequestId { get; set; }
    public bool IsOpeningBalance { get; set; }
    public List<JournalLineDraft> Lines { get; set; } = [];
}

public sealed class JournalEntryRecord
{
    public string Id { get; set; } = string.Empty;
    public string EntryNumber { get; set; } = string.Empty;
    public long JournalSeq { get; set; }
    public string EntryDateUtc { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string SourcePurpose { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ResponsibleUserId { get; set; } = string.Empty;
    public string? ResponsibleFullName { get; set; }
    public string? ReversesEntryId { get; set; }
    public bool IsOpeningBalance { get; set; }
}

public sealed class CashboxSnapshot
{
    public string Id { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public bool IsOpened { get; set; }
    public long CurrentBalanceMinor { get; set; }
    public string? CutoverUtc { get; set; }
    public string? ClosedThroughBusinessDate { get; set; }
}

public sealed class CashStatementRow
{
    public string EntryDateUtc { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public long JournalSeq { get; set; }
    public string Direction { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? PaymentMethod { get; set; }
    public string ResponsibleName { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public long RunningBalanceMinor { get; set; }
}

public sealed class CashStatement
{
    public long OpeningMinor { get; set; }
    public long ClosingMinor { get; set; }
    public List<CashStatementRow> Rows { get; set; } = [];
}

public sealed class VoucherCategory
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public bool IsSystem { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class CashVoucher
{
    public string Id { get; set; } = string.Empty;
    public string VoucherNumber { get; set; } = string.Empty;
    public string VoucherType { get; set; } = string.Empty;
    public string VoucherDateUtc { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public string CategoryId { get; set; } = string.Empty;
    public string? CategoryNameAr { get; set; }
    public string? PartyName { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ResponsibleUserId { get; set; } = string.Empty;
    public string? ResponsibleFullName { get; set; }
    public string? ClientRequestId { get; set; }
    public string? ReversesVoucherId { get; set; }
    public string? ReversalReason { get; set; }
    public string? JournalEntryId { get; set; }
}

public sealed class CashVoucherRequest
{
    public string VoucherType { get; set; } = CashVoucherTypes.Receipt;
    public long AmountMinor { get; set; }
    public string PaymentMethod { get; set; } = "Cash";
    public string CategoryId { get; set; } = string.Empty;
    public string? PartyName { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
    /// <summary>For transfers: true moves cash to bank, false moves bank to cash.</summary>
    public bool CashToBank { get; set; } = true;
}

public sealed class CashVoucherReverseRequest
{
    public string VoucherId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
}

public sealed class OpeningPreview
{
    public string CutoverUtc { get; set; } = string.Empty;
    public long CountedCashMinor { get; set; }
    public long LedgerCashSinceCutoverMinor { get; set; }
    public long OpeningCashMinor { get; set; }
    public long InventoryMinor { get; set; }
    public long LedgerInventoryMinor { get; set; }
    public long OpeningInventoryMinor { get; set; }
    public long ReceivablesDerivedMinor { get; set; }
    public long ReceivablesCachedMinor { get; set; }
    public long LedgerReceivablesMinor { get; set; }
    public long OpeningReceivablesMinor { get; set; }
    public long PayablesDerivedMinor { get; set; }
    public long PayablesCachedMinor { get; set; }
    public long LedgerPayablesMinor { get; set; }
    public long OpeningPayablesMinor { get; set; }
    public long EquityPlugMinor { get; set; }
    public List<string> Discrepancies { get; set; } = [];
    public bool AlreadyOpened { get; set; }
}

public sealed class OpeningConfirmRequest
{
    public long CountedCashMinor { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
}

public sealed class CashCountRequest
{
    public long CountedMinor { get; set; }
    public string? DenominationsJson { get; set; }
    public string? Notes { get; set; }
    public bool IsDayClose { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
}

public sealed class CashReconciliationRecord
{
    public string Id { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public string CountedAtUtc { get; set; } = string.Empty;
    public string CountedByUserId { get; set; } = string.Empty;
    public long ThroughJournalSeq { get; set; }
    public long ExpectedMinor { get; set; }
    public long CountedMinor { get; set; }
    public long DifferenceMinor { get; set; }
    public string? Notes { get; set; }
    public bool IsDayClose { get; set; }
    public string? ApprovedByUserId { get; set; }
    public string? ApprovedAtUtc { get; set; }
    public string? AdjustmentEntryId { get; set; }
}

public sealed class IntegrityFinding
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool IsError { get; set; }
}

public sealed class IntegrityReport
{
    public bool Ok => Findings.All(f => !f.IsError);
    public List<IntegrityFinding> Findings { get; set; } = [];
}

public sealed class TrialBalanceRow
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountNameAr { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public long DebitMinor { get; set; }
    public long CreditMinor { get; set; }
    public long BalanceMinor { get; set; }
}

public sealed class IncomeStatement
{
    public long SalesMinor { get; set; }
    public long SalesDiscountMinor { get; set; }
    public long SalesReturnsMinor { get; set; }
    public long NetSalesMinor { get; set; }
    public long CogsMinor { get; set; }
    public long GrossProfitMinor { get; set; }
    public long ServiceIncomeMinor { get; set; }
    public long OtherIncomeMinor { get; set; }
    public long ExpensesMinor { get; set; }
    public long NetProfitMinor { get; set; }
    public List<TrialBalanceRow> ExpenseRows { get; set; } = [];
}

public sealed class LedgerLineRow
{
    public string EntryDateUtc { get; set; } = string.Empty;
    public string EntryNumber { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long DebitMinor { get; set; }
    public long CreditMinor { get; set; }
    public long RunningBalanceMinor { get; set; }
    public string ResponsibleName { get; set; } = string.Empty;
}

public sealed class FinancialHealthFinding
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class DailyCashSummary
{
    public string BusinessDate { get; set; } = string.Empty;
    public long OpeningMinor { get; set; }
    public long CashInMinor { get; set; }
    public long CashOutMinor { get; set; }
    public long ExpectedMinor { get; set; }
    public long? CountedMinor { get; set; }
    public long? DifferenceMinor { get; set; }
    public List<TrialBalanceRow> InBySource { get; set; } = [];
    public List<TrialBalanceRow> OutBySource { get; set; } = [];
}

public sealed class ChannelTotalRow
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountNameAr { get; set; } = string.Empty;
    public long InMinor { get; set; }
    public long OutMinor { get; set; }
    public long NetMinor { get; set; }
}

public sealed class EmployeeCashRow
{
    public string UserId { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public long CashInMinor { get; set; }
    public long CashOutMinor { get; set; }
    public int MovementCount { get; set; }
    public long CountDifferenceMinor { get; set; }
}
