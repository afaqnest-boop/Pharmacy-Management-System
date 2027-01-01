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

public static class FinancialAccountKinds
{
    public const string Cash = "Cash";
    public const string Bank = "Bank";
    public const string Card = "Card";
    public const string Wallet = "Wallet";
    public const string Other = "Other";

    public static string DisplayName(string kind) => kind switch
    {
        Cash => "نقدي",
        Bank => "بنك",
        Card => "بطاقات",
        Wallet => "محفظة إلكترونية",
        _ => "أخرى"
    };
}

/// <summary>
/// Descriptive record for a money-holding ledger account (cash, bank, card clearing…).
/// The balance always comes from <c>JournalLines</c>; nothing is cached here.
/// </summary>
public sealed class FinancialAccount
{
    public string Id { get; set; } = string.Empty;
    /// <summary>Short employee-facing ID (e.g. A-00001). Distinct from GL <see cref="AccountCode"/>.</summary>
    public string Code { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string Kind { get; set; } = FinancialAccountKinds.Other;
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    /// <summary>Payment method posted to this account when none is chosen explicitly (one account per method).</summary>
    public string? DefaultPaymentMethod { get; set; }
    public bool AllowNegativeBalance { get; set; }
    public bool IsSystem { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Value in the base currency, also for a foreign account.</summary>
    public long BalanceMinor { get; set; }
    /// <summary>Currency symbol of a foreign account, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
    public long ForeignBalanceMinor { get; set; }
    public bool IsForeign => CurrencyCode is not null;
    /// <summary>What is really in the account, in its own currency.</summary>
    public long NativeBalanceMinor => IsForeign ? ForeignBalanceMinor : BalanceMinor;
    public string? Notes { get; set; }
    public string? OpeningJournalEntryId { get; set; }
    public string? ClientRequestId { get; set; }
    public long RowVersion { get; set; } = 1;
    public string? CreatedByUserId { get; set; }
    public string? UpdatedByUserId { get; set; }
    public string? DeactivatedAtUtc { get; set; }
    public string? DeactivatedByUserId { get; set; }
    /// <summary>True when the main cashbox (or any cashbox) is bound to this ledger account.</summary>
    public bool IsLinkedToCashbox { get; set; }
}

/// <summary>Payment-screen choice. No balance, account number, notes, or history.</summary>
public sealed class PaymentAccountOption
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    /// <summary>Currency symbol of a foreign account, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
    /// <summary>Available foreign amount; zero for the base currency.</summary>
    public long ForeignBalanceMinor { get; set; }
    /// <summary>Ledger value in the base currency.</summary>
    public long BalanceMinor { get; set; }
}

public sealed class FinancialAccountCreateRequest
{
    public string NameAr { get; set; } = string.Empty;
    public string Kind { get; set; } = FinancialAccountKinds.Bank;
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public string? Notes { get; set; }
    /// <summary>Signed: negative only when <see cref="AllowNegativeBalance"/> is set.</summary>
    public long OpeningBalanceMinor { get; set; }
    /// <summary>Foreign currency symbol; null or the base symbol makes an ordinary account.</summary>
    public string? CurrencyCode { get; set; }
    /// <summary>Needed only for a foreign opening balance.</summary>
    public decimal ExchangeRate { get; set; }
    public bool AllowNegativeBalance { get; set; }
    public string ClientRequestId { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
}

public sealed class FinancialAccountUpdateRequest
{
    public string Id { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public string? Notes { get; set; }
    public long ExpectedRowVersion { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
}

/// <summary>
/// Immutable transfer between two financial accounts. A reversal is its own row that points
/// back at the original through <see cref="ReversesTransferId"/>.
/// </summary>
public sealed class FinancialTransfer
{
    public string Id { get; set; } = string.Empty;
    public string TransferNumber { get; set; } = string.Empty;
    public string FromFinancialAccountId { get; set; } = string.Empty;
    public string ToFinancialAccountId { get; set; } = string.Empty;
    public string FromAccountId { get; set; } = string.Empty;
    public string ToAccountId { get; set; } = string.Empty;
    public string FromAccountName { get; set; } = string.Empty;
    public string ToAccountName { get; set; } = string.Empty;
    public string FromFinancialAccountCode { get; set; } = string.Empty;
    public string ToFinancialAccountCode { get; set; } = string.Empty;
    public string FromAccountCode { get; set; } = string.Empty;
    public string ToAccountCode { get; set; } = string.Empty;
    /// <summary>What left the source, in the source currency.</summary>
    public long AmountMinor { get; set; }
    /// <summary>What reached the destination, in the destination currency.</summary>
    public long ReceivedMinor { get; set; }
    /// <summary>Base currency value that entered the destination.</summary>
    public long BaseMinor { get; set; }
    public decimal? ExchangeRate { get; set; }
    public string? FromCurrencyCode { get; set; }
    public string? ToCurrencyCode { get; set; }
    public string TransferDateUtc { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public string ResponsibleUserId { get; set; } = string.Empty;
    public string ResponsibleFullName { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
    public string? JournalEntryId { get; set; }
    public string? ReversesTransferId { get; set; }
    public string? ReversesTransferNumber { get; set; }
    public string? ReversalReason { get; set; }
    public string? ReversedByTransferId { get; set; }
    public string? ReversedByTransferNumber { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;

    public bool IsReversal => ReversesTransferId is not null;
    public bool IsReversed => ReversedByTransferId is not null;
}

public sealed class FinancialTransferRequest
{
    public string FromFinancialAccountId { get; set; } = string.Empty;
    public string ToFinancialAccountId { get; set; } = string.Empty;
    /// <summary>What leaves the source, in the source currency.</summary>
    public long AmountMinor { get; set; }
    /// <summary>What reaches the destination, in the destination currency. Null when both sides share one currency.</summary>
    public long? ReceivedMinor { get; set; }
    /// <summary>Local business date; null means today.</summary>
    public DateTime? TransferDate { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public string ClientRequestId { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
}

public sealed class FinancialTransferReverseRequest
{
    public string TransferId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
    public string ActingUserId { get; set; } = string.Empty;
}

public sealed class FinancialTransferDateBounds
{
    public DateTime MinDate { get; set; }
    public DateTime MaxDate { get; set; }
    public bool AccountingEnabled { get; set; }
}

public sealed class FinancialAccountDeactivateRequest
{
    public string Id { get; set; } = string.Empty;
    public long ExpectedRowVersion { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
}

public sealed class FinancialAccountActivateRequest
{
    public string Id { get; set; } = string.Empty;
    public long ExpectedRowVersion { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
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
    public string? CurrencyCode { get; set; }
    /// <summary>Signed amount in <see cref="CurrencyCode"/>: positive with a debit, negative with a credit.</summary>
    public long? ForeignMinor { get; set; }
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
    /// <summary>Set only by the handover approval and the float given to a cashier; nothing else may move a cashier box.</summary>
    public bool MovesCashierCustody { get; set; }
    /// <summary>A float for a coming shift, or its cancellation: not a movement of the shift that is open now.</summary>
    public bool ReservesCashierFloat { get; set; }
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
    public string ReferenceNumber { get; set; } = string.Empty;
    public long RunningBalanceMinor { get; set; }
}

public sealed class CashStatement
{
    public long OpeningMinor { get; set; }
    public long ClosingMinor { get; set; }
    /// <summary>Currency of every amount here, or null for the base currency.</summary>
    public string? CurrencyCode { get; set; }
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
    /// <summary>Value in the base currency.</summary>
    public long AmountMinor { get; set; }
    /// <summary>Currency of a voucher on a foreign account, or null.</summary>
    public string? CurrencyCode { get; set; }
    public long? ForeignMinor { get; set; }
    public decimal? ExchangeRate { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    public string? LedgerAccountCode { get; set; }
    public string CategoryId { get; set; } = string.Empty;
    public string? CategoryNameAr { get; set; }
    public string? PartyName { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ResponsibleUserId { get; set; } = string.Empty;
    public string? ResponsibleCode { get; set; }
    public string? ResponsibleFullName { get; set; }
    public string? ClientRequestId { get; set; }
    public string? ReversesVoucherId { get; set; }
    public string? ReversalReason { get; set; }
    public string? JournalEntryId { get; set; }
}

public sealed class CashVoucherRequest
{
    public string VoucherType { get; set; } = CashVoucherTypes.Receipt;
    /// <summary>Base currency amount. Not used on a foreign account: its value comes from the foreign amount and the rate.</summary>
    public long AmountMinor { get; set; }
    /// <summary>Amount in the currency of a foreign account.</summary>
    public long? ForeignMinor { get; set; }
    public decimal ExchangeRate { get; set; }
    public string PaymentMethod { get; set; } = "Cash";
    public string? FinancialAccountId { get; set; }
    public string CategoryId { get; set; } = string.Empty;
    /// <summary>Typed category, used when <see cref="CategoryId"/> is empty. An unknown name is added to the list.</summary>
    public string? CategoryName { get; set; }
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
    /// <summary>A foreign cash account; null counts the main cashbox.</summary>
    public string? FinancialAccountId { get; set; }
    public string? DenominationsJson { get; set; }
    public string? Notes { get; set; }
    public bool IsDayClose { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
    public string ClientRequestId { get; set; } = string.Empty;
}

public sealed class CashReconciliationRecord
{
    public string Id { get; set; } = string.Empty;
    public string ReconciliationNumber { get; set; } = string.Empty;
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
    public string? FinancialAccountId { get; set; }
    /// <summary>Currency of the amounts; null is the base currency.</summary>
    public string? CurrencyCode { get; set; }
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
    /// <summary>Currency of the foreign amounts, or null for a line in the base currency.</summary>
    public string? CurrencyCode { get; set; }
    /// <summary>Signed: positive entered the account.</summary>
    public long ForeignMinor { get; set; }
    public long ForeignRunningMinor { get; set; }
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
    public string FinancialAccountCode { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public string AccountNameAr { get; set; } = string.Empty;
    public long InMinor { get; set; }
    public long OutMinor { get; set; }
    public long NetMinor { get; set; }
}

public sealed class EmployeeCashRow
{
    public string UserId { get; set; } = string.Empty;
    public string EmployeeCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public long CashInMinor { get; set; }
    public long CashOutMinor { get; set; }
    public int MovementCount { get; set; }
    public long CountDifferenceMinor { get; set; }
}

public sealed class UnifiedLedgerQuery
{
    /// <summary>Exact period. When null, the whole days <see cref="From"/> to <see cref="To"/> are used.</summary>
    public ReportPeriod? Period { get; set; }
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    /// <summary>Null or empty means every financial account. <c>1110</c> selects the shared cashbox.</summary>
    public string? FinancialAccountId { get; set; }
    public string? SourceType { get; set; }
    public string? Search { get; set; }
}

public sealed class UnifiedLedgerRow
{
    public string JournalLineId { get; set; } = string.Empty;
    public string EntryDateUtc { get; set; } = string.Empty;
    public string BusinessDate { get; set; } = string.Empty;
    public long JournalSeq { get; set; }
    public string FinancialAccountId { get; set; } = string.Empty;
    public string FinancialAccountCode { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public string AccountNameAr { get; set; } = string.Empty;
    public long DebitMinor { get; set; }
    public long CreditMinor { get; set; }
    public long RunningBalanceMinor { get; set; }
    public string Description { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string ReferenceNumber { get; set; } = string.Empty;
    public string ResponsibleName { get; set; } = string.Empty;
    public bool IsInternalTransfer { get; set; }
}

public sealed class PeriodStatementRow
{
    public string FinancialAccountId { get; set; } = string.Empty;
    public string FinancialAccountCode { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public string AccountNameAr { get; set; } = string.Empty;
    public long OpeningMinor { get; set; }
    public long InMinor { get; set; }
    public long OutMinor { get; set; }
    public long TransferInMinor { get; set; }
    public long TransferOutMinor { get; set; }
    public long ClosingMinor { get; set; }
}

public sealed class UnifiedLedgerResult
{
    public long OpeningMinor { get; set; }
    public long InMinor { get; set; }
    public long OutMinor { get; set; }
    public long TransferInMinor { get; set; }
    public long TransferOutMinor { get; set; }
    public long InternalTransferTotalMinor { get; set; }
    public long ClosingMinor { get; set; }
    public List<UnifiedLedgerRow> Rows { get; set; } = [];
    public List<PeriodStatementRow> PeriodRows { get; set; } = [];
}

public static class JournalSourceLabels
{
    public static string DisplayName(string? sourceType) => sourceType switch
    {
        JournalSourceTypes.Sale => "بيع",
        JournalSourceTypes.SalePayment => "تحصيل",
        JournalSourceTypes.SaleVoid => "إلغاء بيع",
        JournalSourceTypes.SaleReturn => "مردود بيع",
        JournalSourceTypes.QuickSaleReturn => "مردود سريع",
        JournalSourceTypes.Purchase => "مشتريات",
        JournalSourceTypes.PurchasePayment => "سداد مورد",
        JournalSourceTypes.PurchaseReturn => "مردود مشتريات",
        JournalSourceTypes.StockMovement => "حركة مخزون",
        JournalSourceTypes.CashVoucher => "سند صندوق",
        JournalSourceTypes.CashReconciliation => "مطابقة صندوق",
        JournalSourceTypes.Opening => "افتتاح",
        JournalSourceTypes.CustomerOpeningDebt => "دين افتتاحي",
        JournalSourceTypes.SupplierOpeningBalance => "رصيد مورد افتتاحي",
        JournalSourceTypes.FinancialAccountOpening => "افتتاح حساب مالي",
        JournalSourceTypes.FinancialTransfer => "تحويل مالي",
        JournalSourceTypes.SaleShortage => "تسوية نقص بيع",
        JournalSourceTypes.SupplierCreditReceipt => "استلام رصيد من مورد",
        JournalSourceTypes.ShiftHandover => "تسليم وردية كاشير",
        _ => sourceType ?? ""
    };
}

/// <summary>Builds CSV text from the unified ledger so export uniqueness can be asserted without a file dialog.</summary>
public static class UnifiedLedgerExport
{
    public static string ToCsv(UnifiedLedgerResult result, string? currencySymbol = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("التاريخ,الحساب,رمز_الحساب,المصدر,المرجع,البيان,مدين,دائن,الرصيد,الموظف");
        foreach (var row in result.Rows)
        {
            sb.AppendLine(string.Join(",",
                Csv(row.BusinessDate),
                Csv(row.AccountNameAr),
                Csv(row.AccountCode),
                Csv(JournalSourceLabels.DisplayName(row.SourceType)),
                Csv(row.ReferenceNumber),
                Csv(row.Description),
                Csv(Pharmacy.Core.Common.Money.Format(row.DebitMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.CreditMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.RunningBalanceMinor, currencySymbol)),
                Csv(row.ResponsibleName)));
        }

        return sb.ToString();
    }

    public static string PeriodToCsv(UnifiedLedgerResult result, string? currencySymbol = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("الحساب,رمز_الحساب,افتتاحي,وارد,صادر,تحويل_وارد,تحويل_صادر,ختامي");
        foreach (var row in result.PeriodRows)
        {
            sb.AppendLine(string.Join(",",
                Csv(row.AccountNameAr),
                Csv(row.AccountCode),
                Csv(Pharmacy.Core.Common.Money.Format(row.OpeningMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.InMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.OutMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.TransferInMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.TransferOutMinor, currencySymbol)),
                Csv(Pharmacy.Core.Common.Money.Format(row.ClosingMinor, currencySymbol))));
        }

        return sb.ToString();
    }

    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
