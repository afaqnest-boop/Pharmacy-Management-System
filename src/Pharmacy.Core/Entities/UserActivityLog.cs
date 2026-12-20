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
    public const string FinancialTransferRecorded = "FinancialTransferRecorded";
    public const string FinancialTransferReversed = "FinancialTransferReversed";
}

public sealed class UserActivityLog
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }
    public string Result { get; set; } = "نجاح";
    public string OccurredAtUtc { get; set; } = string.Empty;
}
