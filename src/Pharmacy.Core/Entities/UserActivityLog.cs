namespace Pharmacy.Core.Entities;

public static class UserActivityActions
{
    public const string Login = "Login";
    public const string SaleCompleted = "SaleCompleted";
    public const string UserCreated = "UserCreated";
    public const string UserUpdated = "UserUpdated";
    public const string PasswordChanged = "PasswordChanged";
    public const string UserActivated = "UserActivated";
    public const string UserDeactivated = "UserDeactivated";
    public const string SaleVoided = "SaleVoided";
    public const string SaleReturnRecorded = "SaleReturnRecorded";
    public const string QuickSaleReturnRecorded = "QuickSaleReturnRecorded";
    public const string MedicineSaved = "MedicineSaved";
    public const string StockAdjusted = "StockAdjusted";
    public const string PurchaseReceived = "PurchaseReceived";
    public const string PurchaseReturnRecorded = "PurchaseReturnRecorded";
    public const string SupplierPaymentRecorded = "SupplierPaymentRecorded";
    public const string SupplierCreditReceived = "SupplierCreditReceived";
    public const string CustomerPaymentRecorded = "CustomerPaymentRecorded";
    public const string CustomerOpeningDebtRecorded = "CustomerOpeningDebtRecorded";
    public const string SupplierOpeningBalanceRecorded = "SupplierOpeningBalanceRecorded";
    public const string CountStarted = "CountStarted";
    public const string CountAccepted = "CountAccepted";
    public const string CountCompleted = "CountCompleted";
    public const string CountCancelled = "CountCancelled";
    public const string CashboxOpened = "CashboxOpened";
    public const string CashReceiptRecorded = "CashReceiptRecorded";
    public const string CashPaymentRecorded = "CashPaymentRecorded";
    public const string CashTransferRecorded = "CashTransferRecorded";
    public const string CashVoucherReversed = "CashVoucherReversed";
    public const string CashCountRecorded = "CashCountRecorded";
    public const string CashReconciliationApproved = "CashReconciliationApproved";
    public const string DayClosed = "DayClosed";
    public const string FinancialAccountCreated = "FinancialAccountCreated";
    public const string FinancialAccountUpdated = "FinancialAccountUpdated";
    public const string FinancialAccountDeactivated = "FinancialAccountDeactivated";
    public const string FinancialAccountActivated = "FinancialAccountActivated";
    public const string FinancialTransferRecorded = "FinancialTransferRecorded";
    public const string FinancialTransferReversed = "FinancialTransferReversed";
    public const string LoginFailed = "LoginFailed";
    public const string Logout = "Logout";
    public const string MedicineDeleted = "MedicineDeleted";
    public const string MedicinePriceChangedByPurchase = "MedicinePriceChangedByPurchase";
    public const string MedicineUnitsUpdated = "MedicineUnitsUpdated";
    public const string CustomerCreated = "CustomerCreated";
    public const string CustomerUpdated = "CustomerUpdated";
    public const string CustomerDeleted = "CustomerDeleted";
    public const string SupplierCreated = "SupplierCreated";
    public const string SupplierUpdated = "SupplierUpdated";
    public const string SupplierDeleted = "SupplierDeleted";
    public const string CountLineCleared = "CountLineCleared";
    public const string SaleShortageSettled = "SaleShortageSettled";
    public const string SettingsUpdated = "SettingsUpdated";
    public const string CloudPairingApplied = "CloudPairingApplied";
    public const string BackupCreated = "BackupCreated";
    public const string BackupRestored = "BackupRestored";
    public const string ReceiptReprinted = "ReceiptReprinted";
    public const string DataExported = "DataExported";
    public const string CashierBoxSaved = "CashierBoxSaved";
    public const string CashierActivationChanged = "CashierActivationChanged";
    public const string CashierFloatMoved = "CashierFloatMoved";
    public const string ShiftOpened = "ShiftOpened";
    public const string ShiftClosed = "ShiftClosed";
    public const string HandoverSubmitted = "HandoverSubmitted";
    public const string HandoverReturned = "HandoverReturned";
    public const string HandoverApproved = "HandoverApproved";
}

public sealed class UserActivityLog
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }
    public string Result { get; set; } = "نجاح";
    public string OccurredAtUtc { get; set; } = string.Empty;

    /// <summary>Filled by <c>UserActivityRepository.Search</c> only; not stored with the entry.</summary>
    public string UserFullName { get; set; } = string.Empty;
    public string UserCode { get; set; } = string.Empty;
}

/// <summary>Filters of the activity log. Every null or blank filter means "all".</summary>
public sealed class UserActivityQuery
{
    public string? UserId { get; set; }
    public string? Action { get; set; }
    public DateTime? LocalFrom { get; set; }
    /// <summary>Inclusive local day.</summary>
    public DateTime? LocalTo { get; set; }
    public string? Search { get; set; }
}
