using System.Globalization;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed partial class ReportRepository
{
    private readonly SqliteConnectionFactory _factory;

    public ReportRepository(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    private static (string FromUtcIso, string ToUtcExclusiveIso) ToUtcRange(DateTime localFrom, DateTime localTo)
    {
        var startLocal = DateTime.SpecifyKind(
            new DateTime(localFrom.Year, localFrom.Month, localFrom.Day, localFrom.Hour, localFrom.Minute, localFrom.Second),
            DateTimeKind.Local);
        var endLocal = DateTime.SpecifyKind(
            new DateTime(localTo.Year, localTo.Month, localTo.Day, localTo.Hour, localTo.Minute, localTo.Second),
            DateTimeKind.Local);

        if (endLocal < startLocal)
            (startLocal, endLocal) = (endLocal, startLocal);

        // Date-only callers pass midnight for `to` and expect the whole calendar day (inclusive).
        // UI uses minute precision (HH:mm) → inclusive through the selected minute.
        // Second-level values stay inclusive to that second.
        var endExclusiveLocal = localTo.TimeOfDay == TimeSpan.Zero
            ? endLocal.Date.AddDays(1)
            : localTo.Second == 0 && localTo.Millisecond == 0
                ? endLocal.AddMinutes(1)
                : endLocal.AddSeconds(1);

        return (UtcClock.ToIso(startLocal.ToUniversalTime()), UtcClock.ToIso(endExclusiveLocal.ToUniversalTime()));
    }

    public DashboardSummary GetDashboardSummary(DateTime? localToday = null)
    {
        var today = (localToday ?? DateTime.Now).Date;
        var (fromIso, toIso) = ToUtcRange(today, today);
        var expiryCutoff = today.AddDays(90).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using var conn = _factory.OpenConnection();
        var summary = new DashboardSummary();

        using (var salesCmd = conn.CreateCommand())
        {
            salesCmd.CommandText = """
                SELECT
                    COUNT(DISTINCT s.Id),
                    COALESCE(SUM(s.NetTotalMinor), 0),
                    COALESCE((
                        SELECT SUM(si.Quantity * si.UnitCostMinor)
                        FROM SaleItems si
                        INNER JOIN Sales s2 ON s2.Id = si.SaleId
                        WHERE s2.Status = 'Completed' AND s2.SaleDateUtc >= @From AND s2.SaleDateUtc < @To
                    ), 0)
                FROM Sales s
                WHERE s.Status = 'Completed' AND s.SaleDateUtc >= @From AND s.SaleDateUtc < @To;
                """;
            salesCmd.Parameters.AddWithValue("@From", fromIso);
            salesCmd.Parameters.AddWithValue("@To", toIso);
            using var r = salesCmd.ExecuteReader();
            if (r.Read())
            {
                summary.TodaySalesCount = r.GetInt32(0);
                summary.TodaySalesMinor = r.GetInt64(1);
                var cogs = r.GetInt64(2);
                var returns = LoadReturnAdjustments(fromIso, toIso);
                summary.TodayReturnCount = returns.Count;
                summary.TodayMerchandiseCreditMinor = returns.Merchandise;
                summary.TodayRefundMinor = returns.Refund;
                summary.TodayDebtCancelledMinor = returns.Debt;
                summary.TodayUnsellableLossMinor = returns.UnsellableLoss;
                summary.TodaySalesMinor -= returns.Merchandise;
                cogs -= returns.CogsReversed;
                summary.TodayProfitMinor = summary.TodaySalesMinor - cogs;
            }
        }

        using (var purCmd = conn.CreateCommand())
        {
            purCmd.CommandText = """
                SELECT COUNT(*), COALESCE(SUM(TotalCostMinor), 0)
                FROM Purchases
                WHERE PurchaseDateUtc >= @From AND PurchaseDateUtc < @To;
                """;
            purCmd.Parameters.AddWithValue("@From", fromIso);
            purCmd.Parameters.AddWithValue("@To", toIso);
            using var r = purCmd.ExecuteReader();
            if (r.Read())
            {
                summary.TodayPurchasesCount = r.GetInt32(0);
                summary.TodayPurchasesMinor = r.GetInt64(1);
            }
        }

        summary.TodayPurchasesMinor -= LoadPurchaseReturnAdjustments(fromIso, toIso).Merchandise;

        using (var medCmd = conn.CreateCommand())
        {
            medCmd.CommandText = "SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL AND IsActive = 1;";
            summary.TotalMedicinesCount = Convert.ToInt32(medCmd.ExecuteScalar());
        }

        using (var lowCmd = conn.CreateCommand())
        {
            lowCmd.CommandText = $"""
                SELECT COUNT(*)
                FROM Medicines m
                WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
                  AND {SellableQuantitySql} <= m.ReorderLevel;
                """;
            lowCmd.Parameters.AddWithValue("@Today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            summary.LowStockCount = Convert.ToInt32(lowCmd.ExecuteScalar());
        }

        using (var expCmd = conn.CreateCommand())
        {
            expCmd.CommandText = """
                SELECT COUNT(*)
                FROM MedicineBatches b
                INNER JOIN Medicines m ON m.Id = b.MedicineId
                WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
                  AND b.QuantityRemaining > 0
                  AND b.ExpiryDate <= @Cutoff;
                """;
            expCmd.Parameters.AddWithValue("@Cutoff", expiryCutoff);
            summary.ExpiringSoonCount = Convert.ToInt32(expCmd.ExecuteScalar());
        }

        return summary;
    }

    public long GetInventoryValueMinor()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(QuantityRemaining * UnitCostMinor), 0)
            FROM MedicineBatches
            WHERE QuantityRemaining > 0;
            """;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public SalesReportSummary GetSalesReport(
        DateTime localFromDate,
        DateTime localToDate,
        bool includeVoided = false,
        string? cashierUserId = null)
    {
        var (fromIso, toIso) = ToUtcRange(localFromDate, localToDate);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var statusFilter = includeVoided ? "" : "AND s.Status = 'Completed'";
        var cashierFilter = string.IsNullOrWhiteSpace(cashierUserId) ? "" : "AND s.CashierUserId = @CashierUserId";

        cmd.CommandText = $"""
            SELECT
                s.Id,
                s.InvoiceNumber,
                s.SaleDateUtc,
                COALESCE(s.CustomerName, 'عميل نقدي'),
                u.FullName,
                s.PaymentMethod,
                COALESCE((SELECT SUM(si.Quantity) FROM SaleItems si WHERE si.SaleId = s.Id), 0) AS TotalUnits,
                s.SubtotalMinor,
                s.DiscountMinor,
                s.DiscountReason,
                s.NetTotalMinor,
                s.PaidAmountMinor,
                COALESCE((SELECT SUM(si.Quantity * si.UnitCostMinor) FROM SaleItems si WHERE si.SaleId = s.Id), 0) AS EstCost,
                s.Status,
                pay.FinancialAccountId,
                pay.NameAr,
                pay.IsActive,
                c.Code,
                u.Code,
                pay.Code
            FROM Sales s
            INNER JOIN Users u ON u.Id = s.CashierUserId
            LEFT JOIN Customers c ON c.Id = s.CustomerId
            LEFT JOIN (
                SELECT a.SaleId, p.FinancialAccountId, fa.NameAr, fa.IsActive, fa.Code,
                       ROW_NUMBER() OVER (PARTITION BY a.SaleId ORDER BY p.PaidAtUtc, p.Id) AS rn
                FROM SalePaymentAllocations a
                INNER JOIN SalePayments p ON p.Id = a.PaymentId
                LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            ) pay ON pay.SaleId = s.Id AND pay.rn = 1
            WHERE s.SaleDateUtc >= @From AND s.SaleDateUtc < @To {statusFilter} {cashierFilter}
            ORDER BY s.SaleDateUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        if (!string.IsNullOrWhiteSpace(cashierUserId))
            cmd.Parameters.AddWithValue("@CashierUserId", cashierUserId);

        var report = new SalesReportSummary();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new SaleReportRow
            {
                SaleId = r.GetString(0),
                InvoiceNumber = r.GetString(1),
                SaleDateUtc = r.GetString(2),
                CustomerName = r.GetString(3),
                CashierName = r.GetString(4),
                PaymentMethod = r.GetString(5),
                TotalUnits = r.GetInt32(6),
                SubtotalMinor = r.GetInt64(7),
                DiscountMinor = r.GetInt64(8),
                DiscountReason = r.IsDBNull(9) ? null : r.GetString(9),
                NetTotalMinor = r.GetInt64(10),
                PaidAmountMinor = r.GetInt64(11),
                EstimatedCostMinor = r.GetInt64(12),
                Status = r.GetString(13),
                FinancialAccountId = r.IsDBNull(14) ? null : r.GetString(14),
                FinancialAccountNameAr = r.IsDBNull(15) ? null : r.GetString(15),
                FinancialAccountIsActive = r.IsDBNull(16) || r.GetInt64(16) != 0,
                CustomerCode = r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null,
                CashierCode = r.FieldCount > 18 && !r.IsDBNull(18) ? r.GetString(18) : null,
                FinancialAccountCode = r.FieldCount > 19 && !r.IsDBNull(19) ? r.GetString(19) : null
            };
            report.Rows.Add(row);

            if (row.Status == SaleStatuses.Completed)
            {
                report.InvoiceCount++;
                report.TotalUnitsSold += row.TotalUnits;
                report.TotalSalesMinor += row.NetTotalMinor;
                report.TotalDiscountsMinor += row.DiscountMinor;
                report.TotalCollectedMinor += row.PaidAmountMinor;
                report.TotalCostMinor += row.EstimatedCostMinor;
            }
        }

        return report;
    }

    public EmployeeSalesReportSummary GetEmployeeSalesReport(
        DateTime localFromDate,
        DateTime localToDate,
        string? cashierUserId = null)
    {
        var (fromIso, toIso) = ToUtcRange(localFromDate, localToDate);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var cashierFilter = string.IsNullOrWhiteSpace(cashierUserId) ? "" : "AND s.CashierUserId = @CashierUserId";
        cmd.CommandText = $"""
            SELECT
                s.CashierUserId,
                COALESCE(u.FullName, 'موظف غير معروف') AS CashierName,
                COUNT(*) AS InvoiceCount,
                SUM(CASE WHEN s.DiscountMinor > 0 THEN 1 ELSE 0 END) AS DiscountedCount,
                COALESCE(SUM(s.SubtotalMinor), 0) AS SubtotalMinor,
                COALESCE(SUM(s.DiscountMinor), 0) AS DiscountsMinor,
                COALESCE(SUM(s.NetTotalMinor), 0) AS NetSalesMinor,
                COALESCE(SUM(s.PaidAmountMinor), 0) AS CollectedMinor,
                COALESCE(SUM(CASE
                    WHEN s.NetTotalMinor > s.PaidAmountMinor THEN s.NetTotalMinor - s.PaidAmountMinor
                    ELSE 0 END), 0) AS RemainingMinor,
                COALESCE(SUM((
                    SELECT COALESCE(SUM(si.Quantity * si.UnitCostMinor), 0)
                    FROM SaleItems si
                    WHERE si.SaleId = s.Id
                )), 0) AS EstCostMinor,
                u.Code
            FROM Sales s
            LEFT JOIN Users u ON u.Id = s.CashierUserId
            WHERE s.Status = 'Completed'
              AND s.SaleDateUtc >= @From AND s.SaleDateUtc < @To
              {cashierFilter}
            GROUP BY s.CashierUserId, u.FullName, u.Code
            ORDER BY NetSalesMinor DESC, CashierName ASC;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        if (!string.IsNullOrWhiteSpace(cashierUserId))
            cmd.Parameters.AddWithValue("@CashierUserId", cashierUserId);

        var report = new EmployeeSalesReportSummary();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new EmployeeSalesReportRow
            {
                CashierUserId = r.GetString(0),
                CashierName = r.GetString(1),
                InvoiceCount = r.GetInt32(2),
                DiscountedInvoiceCount = r.GetInt32(3),
                SubtotalMinor = r.GetInt64(4),
                DiscountsMinor = r.GetInt64(5),
                NetSalesMinor = r.GetInt64(6),
                CollectedMinor = r.GetInt64(7),
                RemainingMinor = r.GetInt64(8),
                EstimatedCostMinor = r.GetInt64(9),
                CashierCode = r.FieldCount > 10 && !r.IsDBNull(10) ? r.GetString(10) : string.Empty
            };
            report.Rows.Add(row);
            report.InvoiceCount += row.InvoiceCount;
            report.TotalNetSalesMinor += row.NetSalesMinor;
            report.TotalDiscountsMinor += row.DiscountsMinor;
            report.TotalCollectedMinor += row.CollectedMinor;
            report.TotalRemainingMinor += row.RemainingMinor;
        }

        var returns = LoadReturnAdjustments(fromIso, toIso, cashierUserId);
        foreach (var user in returns.Users.Values)
        {
            var row = report.Rows.FirstOrDefault(r => r.CashierUserId == user.UserId);
            if (row is null)
            {
                row = new EmployeeSalesReportRow
                {
                    CashierUserId = user.UserId,
                    CashierCode = user.Code ?? string.Empty,
                    CashierName = user.Name
                };
                report.Rows.Add(row);
            }
            else if (string.IsNullOrWhiteSpace(row.CashierCode) && !string.IsNullOrWhiteSpace(user.Code))
            {
                row.CashierCode = user.Code;
            }

            row.ReturnCount += user.Count;
            row.MerchandiseCreditMinor += user.Merchandise;
            row.RefundMinor += user.Refund;
            row.DebtCancelledMinor += user.Debt;
            row.UnsellableLossMinor += user.UnsellableLoss;
            row.NetSalesMinor -= user.Merchandise;
            row.EstimatedCostMinor -= user.CogsReversed;
        }

        report.InvoiceCount = report.Rows.Sum(r => r.InvoiceCount);
        report.TotalNetSalesMinor = report.Rows.Sum(r => r.NetSalesMinor);
        report.TotalDiscountsMinor = report.Rows.Sum(r => r.DiscountsMinor);
        report.TotalCollectedMinor = report.Rows.Sum(r => r.CollectedMinor);
        report.TotalRemainingMinor = report.Rows.Sum(r => r.RemainingMinor);
        report.ReturnCount = report.Rows.Sum(r => r.ReturnCount);
        report.TotalMerchandiseCreditMinor = report.Rows.Sum(r => r.MerchandiseCreditMinor);
        report.TotalRefundMinor = report.Rows.Sum(r => r.RefundMinor);
        report.TotalDebtCancelledMinor = report.Rows.Sum(r => r.DebtCancelledMinor);
        report.TotalUnsellableLossMinor = report.Rows.Sum(r => r.UnsellableLossMinor);
        report.EmployeeCount = report.Rows.Count;
        return report;
    }

    public PurchasesReportSummary GetPurchasesReport(DateTime localFromDate, DateTime localToDate)
    {
        var (fromIso, toIso) = ToUtcRange(localFromDate, localToDate);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                p.Id,
                p.InvoiceNumber,
                p.PurchaseDateUtc,
                COALESCE(s.Name, 'مورد غير محدد'),
                COALESCE(p.SupplierInvoiceRef, '-'),
                u.FullName,
                COALESCE((SELECT SUM(pi.Quantity) FROM PurchaseItems pi WHERE pi.PurchaseId = p.Id), 0) AS TotalUnits,
                COALESCE(p.DiscountMinor, 0) AS DiscountMinor,
                p.TotalCostMinor + COALESCE(p.DiscountMinor, 0) AS SubtotalMinor,
                p.TotalCostMinor,
                s.Code,
                u.Code,
                COALESCE((SELECT SUM(pi.FreeQuantity) FROM PurchaseItems pi WHERE pi.PurchaseId = p.Id), 0)
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            WHERE p.PurchaseDateUtc >= @From AND p.PurchaseDateUtc < @To
            ORDER BY p.PurchaseDateUtc DESC;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);

        var report = new PurchasesReportSummary();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new PurchaseReportRow
            {
                PurchaseId = r.GetString(0),
                InvoiceNumber = r.GetString(1),
                PurchaseDateUtc = r.GetString(2),
                SupplierName = r.GetString(3),
                SupplierInvoiceRef = r.GetString(4),
                RecordedByName = r.GetString(5),
                TotalUnits = r.GetInt32(6),
                DiscountMinor = r.GetInt64(7),
                SubtotalMinor = r.GetInt64(8),
                TotalCostMinor = r.GetInt64(9),
                SupplierCode = r.FieldCount > 10 && !r.IsDBNull(10) ? r.GetString(10) : null,
                RecordedByCode = r.FieldCount > 11 && !r.IsDBNull(11) ? r.GetString(11) : null,
                FreeUnits = r.GetInt32(12)
            };
            report.Rows.Add(row);
            report.InvoiceCount++;
            report.TotalUnitsPurchased += row.TotalUnits;
            report.TotalFreeUnits += row.FreeUnits;
            report.TotalPurchasesMinor += row.TotalCostMinor;
            report.TotalDiscountsMinor += row.DiscountMinor;
        }

        var credits = LoadPurchaseReturnAdjustments(fromIso, toIso);
        report.ReturnCount = credits.Count;
        report.MerchandiseCreditMinor = credits.Merchandise;
        report.DebtCancelledMinor = credits.Debt;
        report.RefundMinor = credits.Refund;
        report.TotalPurchasesMinor -= credits.Merchandise;
        return report;
    }

    public FinancialPeriodSummary GetFinancialSummary(DateTime localFromDate, DateTime localToDate)
    {
        var sales = GetSalesReport(localFromDate, localToDate, includeVoided: false);
        var purchases = GetPurchasesReport(localFromDate, localToDate);
        var (fromIso, toIso) = ToUtcRange(localFromDate, localToDate);

        var summary = new FinancialPeriodSummary
        {
            TotalSalesMinor = sales.TotalSalesMinor,
            TotalSalesDiscountsMinor = sales.TotalDiscountsMinor,
            DiscountedSalesCount = sales.Rows.Count(r => r.DiscountMinor > 0),
            SalesInvoiceCount = sales.InvoiceCount,
            TotalPurchasesMinor = purchases.TotalPurchasesMinor,
            TotalPurchaseDiscountsMinor = purchases.TotalDiscountsMinor,
            PurchaseInvoiceCount = purchases.InvoiceCount,
            PurchaseReturnCount = purchases.ReturnCount,
            PurchaseReturnCreditMinor = purchases.MerchandiseCreditMinor,
            CostOfGoodsSoldMinor = sales.TotalCostMinor
        };

        var dailyMap = new Dictionary<string, DailyFinancialPoint>();

        foreach (var s in sales.Rows)
        {
            var key = UtcClock.ParseUtc(s.SaleDateUtc).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!dailyMap.TryGetValue(key, out var pt))
            {
                pt = new DailyFinancialPoint { DateKey = key };
                dailyMap[key] = pt;
            }
            pt.SalesMinor += s.NetTotalMinor;
            pt.SalesDiscountsMinor += s.DiscountMinor;
            pt.ProfitMinor += s.EstimatedProfitMinor;
            pt.SalesCount++;
        }

        foreach (var p in purchases.Rows)
        {
            var key = UtcClock.ParseUtc(p.PurchaseDateUtc).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!dailyMap.TryGetValue(key, out var pt))
            {
                pt = new DailyFinancialPoint { DateKey = key };
                dailyMap[key] = pt;
            }
            pt.PurchasesMinor += p.TotalCostMinor;
            pt.PurchasesCount++;
        }

        var purchaseReturns = LoadPurchaseReturnAdjustments(fromIso, toIso);
        foreach (var day in purchaseReturns.Days.Values)
        {
            if (!dailyMap.TryGetValue(day.DateKey, out var pt))
            {
                pt = new DailyFinancialPoint { DateKey = day.DateKey };
                dailyMap[day.DateKey] = pt;
            }

            pt.PurchaseReturnCount += day.Count;
            pt.PurchaseReturnCreditMinor += day.Merchandise;
            pt.PurchasesMinor -= day.Merchandise;
        }

        var returns = LoadReturnAdjustments(fromIso, toIso);
        summary.ReturnCount = returns.Count;
        summary.MerchandiseCreditMinor = returns.Merchandise;
        summary.DebtCancelledMinor = returns.Debt;
        summary.RefundMinor = returns.Refund;
        summary.CogsReversedMinor = returns.CogsReversed;
        summary.UnsellableLossMinor = returns.UnsellableLoss;
        summary.TotalSalesMinor -= returns.Merchandise;
        summary.CostOfGoodsSoldMinor -= returns.CogsReversed;
        summary.RefundsByMethod = returns.RefundByMethod
            .Select(pair => new ReportRefundTotal { Method = pair.Key, AmountMinor = pair.Value })
            .OrderBy(row => row.Method, StringComparer.Ordinal)
            .ToList();

        foreach (var day in returns.Days.Values)
        {
            if (!dailyMap.TryGetValue(day.DateKey, out var pt))
            {
                pt = new DailyFinancialPoint { DateKey = day.DateKey };
                dailyMap[day.DateKey] = pt;
            }

            pt.ReturnCount += day.Count;
            pt.MerchandiseCreditMinor += day.Merchandise;
            pt.DebtCancelledMinor += day.Debt;
            pt.RefundMinor += day.Refund;
            pt.UnsellableLossMinor += day.UnsellableLoss;
            pt.SalesMinor -= day.Merchandise;
            pt.ProfitMinor += day.CogsReversed - day.Merchandise;
        }

        summary.DailyBreakdown = dailyMap.Values.OrderByDescending(d => d.DateKey).ToList();
        summary.TopMedicines = LoadTopMedicines(fromIso, toIso, returns);

        return summary;
    }

    private List<TopSellingMedicineRow> LoadTopMedicines(string fromIso, string toIso, ReturnAdjustment returns) =>
        LoadMedicineSales(fromIso, toIso, returns).Values
            .Select(row => new TopSellingMedicineRow
            {
                MedicineId = row.MedicineId,
                Code = row.Code,
                ArabicName = row.Name,
                TotalQuantitySold = row.Quantity,
                TotalRevenueMinor = row.Revenue,
                TotalProfitMinor = row.Revenue - row.Cost
            })
            .Where(row => row.TotalQuantitySold != 0 || row.TotalRevenueMinor != 0 || row.TotalProfitMinor != 0)
            .OrderByDescending(row => row.TotalQuantitySold)
            .ThenByDescending(row => row.TotalRevenueMinor)
            .Take(15)
            .ToList();

    private Dictionary<string, MedicineAccumulator> LoadMedicineSales(string fromIso, string toIso, ReturnAdjustment returns)
    {
        var byId = new Dictionary<string, MedicineAccumulator>(StringComparer.Ordinal);
        using (var conn = _factory.OpenConnection())
        using (var topCmd = conn.CreateCommand())
        {
            topCmd.CommandText = """
                SELECT
                    si.MedicineId,
                    m.ArabicName,
                    SUM(si.Quantity) AS QtySold,
                    SUM(si.LineTotalMinor) AS Revenue,
                    SUM(si.Quantity * si.UnitCostMinor) AS Cost,
                    m.Code
                FROM SaleItems si
                INNER JOIN Sales s ON s.Id = si.SaleId
                INNER JOIN Medicines m ON m.Id = si.MedicineId
                WHERE s.Status = 'Completed' AND s.SaleDateUtc >= @From AND s.SaleDateUtc < @To
                GROUP BY si.MedicineId, m.ArabicName, m.Code;
                """;
            topCmd.Parameters.AddWithValue("@From", fromIso);
            topCmd.Parameters.AddWithValue("@To", toIso);
            using var tr = topCmd.ExecuteReader();
            while (tr.Read())
            {
                byId[tr.GetString(0)] = new MedicineAccumulator
                {
                    MedicineId = tr.GetString(0),
                    Name = tr.GetString(1),
                    Quantity = tr.GetInt32(2),
                    Revenue = tr.GetInt64(3),
                    Cost = tr.GetInt64(4),
                    Code = tr.FieldCount > 5 && !tr.IsDBNull(5) ? tr.GetString(5) : string.Empty
                };
            }
        }

        foreach (var med in returns.Medicines.Values)
        {
            if (!byId.TryGetValue(med.MedicineId, out var row))
            {
                row = new MedicineAccumulator { MedicineId = med.MedicineId, Code = med.Code, Name = med.Name };
                byId[med.MedicineId] = row;
            }
            else if (string.IsNullOrWhiteSpace(row.Code) && !string.IsNullOrWhiteSpace(med.Code))
            {
                row.Code = med.Code;
            }

            row.Quantity -= med.Quantity;
            row.Revenue -= med.Value;
            row.Cost -= med.CogsReversed;
        }

        return byId;
    }

    /// <summary>Only units that can still be sold count, so a medicine whose whole stock has expired is a shortage.</summary>
    public List<StockAlertItem> GetLowStockAlerts()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT
                m.Id, m.Barcode, m.ArabicName, m.Category,
                {SellableQuantitySql} AS CurrentQty,
                m.ReorderLevel,
                m.Code
            FROM Medicines m
            WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
              AND {SellableQuantitySql} <= m.ReorderLevel
            ORDER BY CurrentQty ASC, m.ArabicName ASC;
            """;

        cmd.Parameters.AddWithValue("@Today", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var list = new List<StockAlertItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new StockAlertItem
            {
                MedicineId = r.GetString(0),
                Barcode = r.IsDBNull(1) ? null : r.GetString(1),
                ArabicName = r.GetString(2),
                Category = r.IsDBNull(3) ? null : r.GetString(3),
                CurrentQuantity = r.GetInt32(4),
                ReorderLevel = r.GetInt32(5),
                Code = r.FieldCount > 6 && !r.IsDBNull(6) ? r.GetString(6) : string.Empty
            });
        }
        return list;
    }

    public List<ExpiryAlertItem> GetExpiryAlerts(int withinDays = 90)
    {
        var today = DateTime.Today;
        var cutoff = today.AddDays(withinDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT b.Id, b.MedicineId, m.ArabicName, b.BatchNumber, b.ExpiryDate, b.QuantityRemaining, m.Code
            FROM MedicineBatches b
            INNER JOIN Medicines m ON m.Id = b.MedicineId
            WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
              AND b.QuantityRemaining > 0
              AND b.ExpiryDate <= @Cutoff
            ORDER BY b.ExpiryDate ASC;
            """;
        cmd.Parameters.AddWithValue("@Cutoff", cutoff);

        var list = new List<ExpiryAlertItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var expiryStr = r.GetString(4);
            var daysLeft = DateTime.TryParseExact(expiryStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expDate)
                ? (expDate - today).Days
                : 0;

            list.Add(new ExpiryAlertItem
            {
                BatchId = r.GetString(0),
                MedicineId = r.GetString(1),
                ArabicName = r.GetString(2),
                BatchNumber = r.GetString(3),
                ExpiryDate = expiryStr,
                QuantityRemaining = r.GetInt32(5),
                DaysUntilExpiry = daysLeft,
                MedicineCode = r.FieldCount > 6 && !r.IsDBNull(6) ? r.GetString(6) : string.Empty
            });
        }
        return list;
    }

    private ReturnAdjustment LoadReturnAdjustments(string fromIso, string toIso, string? recordedByUserId = null)
    {
        var result = new ReturnAdjustment();
        var userFilter = string.IsNullOrWhiteSpace(recordedByUserId)
            ? ""
            : "AND r.RecordedByUserId = @UserId";

        using var conn = _factory.OpenConnection();
        using (var headers = conn.CreateCommand())
        {
            headers.CommandText = $"""
                SELECT ReturnDateUtc, RecordedByUserId, RecordedByName, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor, RefundMethod, RecordedByCode
                FROM (
                    SELECT r.ReturnDateUtc, r.RecordedByUserId, COALESCE(u.FullName, 'موظف غير معروف') AS RecordedByName,
                           r.MerchandiseValueMinor, r.DebtCancelledMinor, r.RefundMinor, r.RefundMethod, u.Code AS RecordedByCode
                    FROM SaleReturns r
                    LEFT JOIN Users u ON u.Id = r.RecordedByUserId
                    WHERE r.ReturnDateUtc >= @From AND r.ReturnDateUtc < @To
                    {userFilter}
                    UNION ALL
                    SELECT r.ReturnDateUtc, r.RecordedByUserId, COALESCE(u.FullName, 'موظف غير معروف'),
                           r.MerchandiseValueMinor, r.DebtCancelledMinor, r.RefundMinor, r.RefundMethod, u.Code
                    FROM QuickSaleReturns r
                    LEFT JOIN Users u ON u.Id = r.RecordedByUserId
                    WHERE r.ReturnDateUtc >= @From AND r.ReturnDateUtc < @To
                    {userFilter}
                );
                """;
            headers.Parameters.AddWithValue("@From", fromIso);
            headers.Parameters.AddWithValue("@To", toIso);
            if (!string.IsNullOrWhiteSpace(recordedByUserId))
                headers.Parameters.AddWithValue("@UserId", recordedByUserId);

            using var reader = headers.ExecuteReader();
            while (reader.Read())
            {
                var dateKey = LocalDateKey(reader.GetString(0));
                var userId = reader.GetString(1);
                var merchandise = reader.GetInt64(3);
                var debt = reader.GetInt64(4);
                var refund = reader.GetInt64(5);
                var method = reader.IsDBNull(6) ? null : reader.GetString(6);
                var userCode = reader.FieldCount > 7 && !reader.IsDBNull(7) ? reader.GetString(7) : null;

                result.Count++;
                result.Merchandise += merchandise;
                result.Debt += debt;
                result.Refund += refund;

                var day = result.Day(dateKey);
                day.Count++;
                day.Merchandise += merchandise;
                day.Debt += debt;
                day.Refund += refund;

                var user = result.User(userId, reader.GetString(2), userCode);
                user.Count++;
                user.Merchandise += merchandise;
                user.Debt += debt;
                user.Refund += refund;

                if (refund > 0 && !string.IsNullOrWhiteSpace(method))
                {
                    result.RefundByMethod.TryGetValue(method, out var current);
                    result.RefundByMethod[method] = current + refund;
                }
            }
        }

        using var items = conn.CreateCommand();
        items.CommandText = $"""
            SELECT ReturnDateUtc, RecordedByUserId, RecordedByName, MedicineId, MedicineArabicName, Disposition, Quantity, ValueMinor, UnitCostMinor, RecordedByCode, MedicineCode
            FROM (
                SELECT r.ReturnDateUtc, r.RecordedByUserId, COALESCE(u.FullName, 'موظف غير معروف') AS RecordedByName,
                       i.MedicineId, i.MedicineArabicName, i.Disposition, i.Quantity, i.ValueMinor, i.UnitCostMinor,
                       u.Code AS RecordedByCode, COALESCE(m.Code, '') AS MedicineCode
                FROM SaleReturnItems i
                INNER JOIN SaleReturns r ON r.Id = i.SaleReturnId
                LEFT JOIN Users u ON u.Id = r.RecordedByUserId
                LEFT JOIN Medicines m ON m.Id = i.MedicineId
                WHERE r.ReturnDateUtc >= @From AND r.ReturnDateUtc < @To
                {userFilter}
                UNION ALL
                SELECT r.ReturnDateUtc, r.RecordedByUserId, COALESCE(u.FullName, 'موظف غير معروف'),
                       i.MedicineId, i.MedicineArabicName, i.Disposition, i.Quantity, i.ValueMinor, i.UnitCostMinor,
                       u.Code, COALESCE(m.Code, '')
                FROM QuickSaleReturnItems i
                INNER JOIN QuickSaleReturns r ON r.Id = i.QuickSaleReturnId
                LEFT JOIN Users u ON u.Id = r.RecordedByUserId
                LEFT JOIN Medicines m ON m.Id = i.MedicineId
                WHERE r.ReturnDateUtc >= @From AND r.ReturnDateUtc < @To
                {userFilter}
            );
            """;
        items.Parameters.AddWithValue("@From", fromIso);
        items.Parameters.AddWithValue("@To", toIso);
        if (!string.IsNullOrWhiteSpace(recordedByUserId))
            items.Parameters.AddWithValue("@UserId", recordedByUserId);

        using var itemReader = items.ExecuteReader();
        while (itemReader.Read())
        {
            var quantity = itemReader.GetInt32(6);
            var value = itemReader.GetInt64(7);
            var cost = itemReader.GetInt64(8) * quantity;
            var resellable = itemReader.GetString(5) == SaleReturnDispositions.Resellable;
            var reversed = resellable ? cost : 0;
            var loss = resellable ? 0 : cost;
            var userCode = itemReader.FieldCount > 9 && !itemReader.IsDBNull(9) ? itemReader.GetString(9) : null;
            var medCode = itemReader.FieldCount > 10 && !itemReader.IsDBNull(10) ? itemReader.GetString(10) : string.Empty;

            result.CogsReversed += reversed;
            result.UnsellableLoss += loss;
            result.Day(LocalDateKey(itemReader.GetString(0))).CogsReversed += reversed;
            result.Day(LocalDateKey(itemReader.GetString(0))).UnsellableLoss += loss;

            var user = result.User(itemReader.GetString(1), itemReader.GetString(2), userCode);
            user.CogsReversed += reversed;
            user.UnsellableLoss += loss;

            var medicine = result.Medicine(itemReader.GetString(3), itemReader.GetString(4), medCode);
            medicine.Quantity += quantity;
            medicine.Value += value;
            medicine.CogsReversed += reversed;
        }

        return result;
    }

    private sealed class PurchaseReturnAdjustments
    {
        public int Count { get; set; }
        public long Merchandise { get; set; }
        public long Debt { get; set; }
        public long Refund { get; set; }
        public Dictionary<string, PurchaseReturnDay> Days { get; } = new(StringComparer.Ordinal);
    }

    private sealed class PurchaseReturnDay
    {
        public string DateKey { get; init; } = string.Empty;
        public int Count { get; set; }
        public long Merchandise { get; set; }
    }

    private PurchaseReturnAdjustments LoadPurchaseReturnAdjustments(string fromIso, string toIso)
    {
        var result = new PurchaseReturnAdjustments();
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ReturnDateUtc, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor
            FROM PurchaseReturns
            WHERE ReturnDateUtc >= @From AND ReturnDateUtc < @To;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var merchandise = reader.GetInt64(1);
            result.Count++;
            result.Merchandise += merchandise;
            result.Debt += reader.GetInt64(2);
            result.Refund += reader.GetInt64(3);
            var key = LocalDateKey(reader.GetString(0));
            if (!result.Days.TryGetValue(key, out var day))
            {
                day = new PurchaseReturnDay { DateKey = key };
                result.Days[key] = day;
            }

            day.Count++;
            day.Merchandise += merchandise;
        }

        return result;
    }

    private static string LocalDateKey(string utcIso) =>
        UtcClock.ParseUtc(utcIso).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class ReturnAdjustment
    {
        public int Count;
        public long Merchandise;
        public long Debt;
        public long Refund;
        public long CogsReversed;
        public long UnsellableLoss;
        public Dictionary<string, long> RefundByMethod { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DayReturn> Days { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, UserReturn> Users { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, MedicineReturn> Medicines { get; } = new(StringComparer.Ordinal);

        public DayReturn Day(string key)
        {
            if (!Days.TryGetValue(key, out var day))
            {
                day = new DayReturn { DateKey = key };
                Days[key] = day;
            }
            return day;
        }

        public UserReturn User(string userId, string name, string? code = null)
        {
            if (!Users.TryGetValue(userId, out var user))
            {
                user = new UserReturn { UserId = userId, Code = code, Name = name };
                Users[userId] = user;
            }
            else if (string.IsNullOrWhiteSpace(user.Code) && !string.IsNullOrWhiteSpace(code))
            {
                user.Code = code;
            }
            return user;
        }

        public MedicineReturn Medicine(string medicineId, string name, string code = "")
        {
            if (!Medicines.TryGetValue(medicineId, out var medicine))
            {
                medicine = new MedicineReturn { MedicineId = medicineId, Code = code, Name = name };
                Medicines[medicineId] = medicine;
            }
            else if (string.IsNullOrWhiteSpace(medicine.Code) && !string.IsNullOrWhiteSpace(code))
            {
                medicine.Code = code;
            }
            return medicine;
        }
    }

    private sealed class DayReturn
    {
        public string DateKey = "";
        public int Count;
        public long Merchandise;
        public long Debt;
        public long Refund;
        public long CogsReversed;
        public long UnsellableLoss;
    }

    private sealed class UserReturn
    {
        public string UserId = "";
        public string? Code;
        public string Name = "";
        public int Count;
        public long Merchandise;
        public long Debt;
        public long Refund;
        public long CogsReversed;
        public long UnsellableLoss;
    }

    private sealed class MedicineReturn
    {
        public string MedicineId = "";
        public string Code = "";
        public string Name = "";
        public int Quantity;
        public long Value;
        public long CogsReversed;
    }

    private sealed class MedicineAccumulator
    {
        public string MedicineId = "";
        public string Code = "";
        public string Name = "";
        public int Quantity;
        public long Revenue;
        public long Cost;
    }
}
