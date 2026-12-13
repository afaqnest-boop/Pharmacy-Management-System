using System.Globalization;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class ReportRepository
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

        using (var medCmd = conn.CreateCommand())
        {
            medCmd.CommandText = "SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL AND IsActive = 1;";
            summary.TotalMedicinesCount = Convert.ToInt32(medCmd.ExecuteScalar());
        }

        using (var lowCmd = conn.CreateCommand())
        {
            lowCmd.CommandText = """
                SELECT COUNT(*)
                FROM Medicines m
                WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
                  AND COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0), 0) <= m.ReorderLevel;
                """;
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
                s.Status
            FROM Sales s
            INNER JOIN Users u ON u.Id = s.CashierUserId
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
                Status = r.GetString(13)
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
                )), 0) AS EstCostMinor
            FROM Sales s
            LEFT JOIN Users u ON u.Id = s.CashierUserId
            WHERE s.Status = 'Completed'
              AND s.SaleDateUtc >= @From AND s.SaleDateUtc < @To
              {cashierFilter}
            GROUP BY s.CashierUserId, u.FullName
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
                EstimatedCostMinor = r.GetInt64(9)
            };
            report.Rows.Add(row);
            report.InvoiceCount += row.InvoiceCount;
            report.TotalNetSalesMinor += row.NetSalesMinor;
            report.TotalDiscountsMinor += row.DiscountsMinor;
            report.TotalCollectedMinor += row.CollectedMinor;
            report.TotalRemainingMinor += row.RemainingMinor;
        }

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
                p.TotalCostMinor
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
                TotalCostMinor = r.GetInt64(9)
            };
            report.Rows.Add(row);
            report.InvoiceCount++;
            report.TotalUnitsPurchased += row.TotalUnits;
            report.TotalPurchasesMinor += row.TotalCostMinor;
            report.TotalDiscountsMinor += row.DiscountMinor;
        }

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

        summary.DailyBreakdown = dailyMap.Values.OrderByDescending(d => d.DateKey).ToList();

        using var conn = _factory.OpenConnection();
        using var topCmd = conn.CreateCommand();
        topCmd.CommandText = """
            SELECT
                si.MedicineId,
                m.ArabicName,
                SUM(si.Quantity) AS QtySold,
                SUM(si.LineTotalMinor) AS Revenue,
                SUM(si.LineTotalMinor - (si.Quantity * si.UnitCostMinor)) AS Profit
            FROM SaleItems si
            INNER JOIN Sales s ON s.Id = si.SaleId
            INNER JOIN Medicines m ON m.Id = si.MedicineId
            WHERE s.Status = 'Completed' AND s.SaleDateUtc >= @From AND s.SaleDateUtc < @To
            GROUP BY si.MedicineId, m.ArabicName
            ORDER BY QtySold DESC, Revenue DESC
            LIMIT 15;
            """;
        topCmd.Parameters.AddWithValue("@From", fromIso);
        topCmd.Parameters.AddWithValue("@To", toIso);
        using var tr = topCmd.ExecuteReader();
        while (tr.Read())
        {
            summary.TopMedicines.Add(new TopSellingMedicineRow
            {
                MedicineId = tr.GetString(0),
                ArabicName = tr.GetString(1),
                TotalQuantitySold = tr.GetInt32(2),
                TotalRevenueMinor = tr.GetInt64(3),
                TotalProfitMinor = tr.GetInt64(4)
            });
        }

        return summary;
    }

    public List<StockAlertItem> GetLowStockAlerts()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                m.Id, m.Barcode, m.ArabicName, m.Category,
                COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0), 0) AS CurrentQty,
                m.ReorderLevel
            FROM Medicines m
            WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
              AND COALESCE((SELECT SUM(b.QuantityRemaining) FROM MedicineBatches b WHERE b.MedicineId = m.Id AND b.QuantityRemaining > 0), 0) <= m.ReorderLevel
            ORDER BY CurrentQty ASC, m.ArabicName ASC;
            """;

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
                ReorderLevel = r.GetInt32(5)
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
            SELECT b.Id, b.MedicineId, m.ArabicName, b.BatchNumber, b.ExpiryDate, b.QuantityRemaining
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
                DaysUntilExpiry = daysLeft
            });
        }
        return list;
    }
}
