namespace Pharmacy.Core.Reports;

public sealed class DashboardSummary
{
    public long TodaySalesMinor { get; set; }
    public int TodaySalesCount { get; set; }
    public int TodayReturnCount { get; set; }
    public long TodayMerchandiseCreditMinor { get; set; }
    public long TodayRefundMinor { get; set; }
    public long TodayDebtCancelledMinor { get; set; }
    public long TodayUnsellableLossMinor { get; set; }
    public long TodayPurchasesMinor { get; set; }
    public int TodayPurchasesCount { get; set; }
    public long TodayProfitMinor { get; set; }
    public int LowStockCount { get; set; }
    public int ExpiringSoonCount { get; set; }
    public int TotalMedicinesCount { get; set; }
}

public sealed class SaleReportRow
{
    public string SaleId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string SaleDateUtc { get; set; } = string.Empty;
    public string? CustomerCode { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CashierCode { get; set; }
    public string CashierName { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = string.Empty;
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountCode { get; set; }
    public string? FinancialAccountNameAr { get; set; }
    public bool FinancialAccountIsActive { get; set; } = true;
    public int TotalUnits { get; set; }
    public long SubtotalMinor { get; set; }
    public long DiscountMinor { get; set; }
    public string? DiscountReason { get; set; }
    public long NetTotalMinor { get; set; }
    public long PaidAmountMinor { get; set; }
    public long RemainingMinor => Math.Max(0, NetTotalMinor - PaidAmountMinor);
    public long EstimatedCostMinor { get; set; }
    public long EstimatedProfitMinor => NetTotalMinor - EstimatedCostMinor;
    public string Status { get; set; } = string.Empty;
}

public sealed class SalesReportSummary
{
    public int InvoiceCount { get; set; }
    public int TotalUnitsSold { get; set; }
    public long TotalSalesMinor { get; set; }
    public long TotalDiscountsMinor { get; set; }
    public long TotalCollectedMinor { get; set; }
    public long TotalCostMinor { get; set; }
    public long TotalProfitMinor => TotalSalesMinor - TotalCostMinor;
    public List<SaleReportRow> Rows { get; set; } = [];
}

public sealed class PurchaseReportRow
{
    public string PurchaseId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string PurchaseDateUtc { get; set; } = string.Empty;
    public string? SupplierCode { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    public string SupplierInvoiceRef { get; set; } = string.Empty;
    public string? RecordedByCode { get; set; }
    public string RecordedByName { get; set; } = string.Empty;
    public int TotalUnits { get; set; }
    public long SubtotalMinor { get; set; }
    public long DiscountMinor { get; set; }
    public long TotalCostMinor { get; set; }
}

public sealed class PurchasesReportSummary
{
    public int InvoiceCount { get; set; }
    public int TotalUnitsPurchased { get; set; }
    public long TotalPurchasesMinor { get; set; }
    public long TotalDiscountsMinor { get; set; }
    public int ReturnCount { get; set; }
    public long MerchandiseCreditMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    public List<PurchaseReportRow> Rows { get; set; } = [];
}

public sealed class DailyFinancialPoint
{
    public string DateKey { get; set; } = string.Empty; // yyyy-MM-dd (local)
    public long SalesMinor { get; set; }
    public long SalesDiscountsMinor { get; set; }
    public long PurchasesMinor { get; set; }
    public long ProfitMinor { get; set; }
    public int SalesCount { get; set; }
    public int PurchasesCount { get; set; }
    public int PurchaseReturnCount { get; set; }
    public long PurchaseReturnCreditMinor { get; set; }
    public int ReturnCount { get; set; }
    public long MerchandiseCreditMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    public long UnsellableLossMinor { get; set; }
}

public sealed class TopSellingMedicineRow
{
    public string MedicineId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string ArabicName { get; set; } = string.Empty;
    public int TotalQuantitySold { get; set; }
    public long TotalRevenueMinor { get; set; }
    public long TotalProfitMinor { get; set; }
}

public sealed class FinancialPeriodSummary
{
    public long TotalSalesMinor { get; set; }
    public long TotalSalesDiscountsMinor { get; set; }
    public int DiscountedSalesCount { get; set; }
    public int SalesInvoiceCount { get; set; }
    public long TotalPurchasesMinor { get; set; }
    public long TotalPurchaseDiscountsMinor { get; set; }
    public int PurchaseInvoiceCount { get; set; }
    public int PurchaseReturnCount { get; set; }
    public long PurchaseReturnCreditMinor { get; set; }
    public long CostOfGoodsSoldMinor { get; set; }
    public long GrossProfitMinor => TotalSalesMinor - CostOfGoodsSoldMinor;
    public long NetCashFlowMinor => TotalSalesMinor - TotalPurchasesMinor;
    public int ReturnCount { get; set; }
    public long MerchandiseCreditMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    public long CogsReversedMinor { get; set; }
    /// <summary>Shown beside gross profit. Not subtracted again; this cost stays inside COGS.</summary>
    public long UnsellableLossMinor { get; set; }
    public List<ReportRefundTotal> RefundsByMethod { get; set; } = [];
    public List<DailyFinancialPoint> DailyBreakdown { get; set; } = [];
    public List<TopSellingMedicineRow> TopMedicines { get; set; } = [];
}

public sealed class ReportRefundTotal
{
    public string Method { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
}

/// <summary>Per-cashier totals for sales, discounts, and collections (مقبوضات) in a period.</summary>
public sealed class EmployeeSalesReportRow
{
    public string CashierUserId { get; set; } = string.Empty;
    public string CashierCode { get; set; } = string.Empty;
    public string CashierName { get; set; } = string.Empty;
    public int InvoiceCount { get; set; }
    public int DiscountedInvoiceCount { get; set; }
    public long SubtotalMinor { get; set; }
    public long DiscountsMinor { get; set; }
    public long NetSalesMinor { get; set; }
    public long CollectedMinor { get; set; }
    public long RemainingMinor { get; set; }
    public long EstimatedCostMinor { get; set; }
    public long EstimatedProfitMinor => NetSalesMinor - EstimatedCostMinor;
    public int ReturnCount { get; set; }
    public long MerchandiseCreditMinor { get; set; }
    public long RefundMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long UnsellableLossMinor { get; set; }
}

public sealed class EmployeeSalesReportSummary
{
    public int EmployeeCount { get; set; }
    public int InvoiceCount { get; set; }
    public long TotalNetSalesMinor { get; set; }
    public long TotalDiscountsMinor { get; set; }
    public long TotalCollectedMinor { get; set; }
    public long TotalRemainingMinor { get; set; }
    public int ReturnCount { get; set; }
    public long TotalMerchandiseCreditMinor { get; set; }
    public long TotalRefundMinor { get; set; }
    public long TotalDebtCancelledMinor { get; set; }
    public long TotalUnsellableLossMinor { get; set; }
    public List<EmployeeSalesReportRow> Rows { get; set; } = [];
}

public sealed class StockAlertItem
{
    public string MedicineId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Barcode { get; set; }
    public string ArabicName { get; set; } = string.Empty;
    public string? Category { get; set; }
    public int CurrentQuantity { get; set; }
    public int ReorderLevel { get; set; }
    public int Deficit => Math.Max(0, ReorderLevel - CurrentQuantity);
}

public sealed class ExpiryAlertItem
{
    public string BatchId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineCode { get; set; } = string.Empty;
    public string ArabicName { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty;
    public int QuantityRemaining { get; set; }
    public int DaysUntilExpiry { get; set; }
    public bool IsExpired => DaysUntilExpiry < 0;
}
