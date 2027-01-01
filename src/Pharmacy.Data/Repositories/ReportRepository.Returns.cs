using Pharmacy.Core.Reports;

namespace Pharmacy.Data.Repositories;

public sealed partial class ReportRepository
{
    /// <summary>Medicines customers brought back through «مرتجع سريع».</summary>
    public ReturnItemsReport GetQuickReturnsReport(DateTime localFromDate, DateTime localToDate) =>
        LoadReturnItems(localFromDate, localToDate, """
            SELECT r.Id, r.ReturnNumber, r.ReturnDateUtc, c.Name, c.Code, NULL, 0,
                   i.MedicineArabicName, i.BatchNumber, i.ExpiryDate, i.Quantity, 0, i.ValueMinor, i.UnitCostMinor,
                   i.Disposition, i.WriteOffReason, r.ReturnReason, COALESCE(u.FullName, ''), u.Code,
                   r.DebtCancelledMinor, r.RefundMinor, 0, r.FinancialAccountId, fa.NameAr, COALESCE(fa.IsActive, 1)
            FROM QuickSaleReturnItems i
            INNER JOIN QuickSaleReturns r ON r.Id = i.QuickSaleReturnId
            LEFT JOIN Customers c ON c.Id = r.CustomerId
            LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
            LEFT JOIN Users u ON u.Id = r.RecordedByUserId
            WHERE r.ReturnDateUtc >= @From AND r.ReturnDateUtc < @To
            ORDER BY r.ReturnDateUtc DESC, r.ReturnNumber DESC, i.rowid;
            """);

    /// <summary>Medicines sent back to suppliers, cancelled purchase invoices included and marked.</summary>
    public ReturnItemsReport GetSupplierReturnsReport(DateTime localFromDate, DateTime localToDate) =>
        LoadReturnItems(localFromDate, localToDate, """
            SELECT r.Id, r.ReturnNumber, r.ReturnDateUtc, COALESCE(NULLIF(TRIM(s.Name), ''), 'مورد غير محدد'), s.Code, p.InvoiceNumber,
                   CASE WHEN r.ClientRequestId = 'purchase-cancel:' || p.Id THEN 1 ELSE 0 END,
                   i.MedicineArabicName, i.BatchNumber, i.ExpiryDate, i.Quantity, i.FreeQuantity, i.ValueMinor, i.UnitCostMinor,
                   NULL, NULL, r.ReturnReason, COALESCE(u.FullName, ''), u.Code,
                   r.DebtCancelledMinor, r.RefundMinor, r.SupplierCreditMinor, r.FinancialAccountId, fa.NameAr, COALESCE(fa.IsActive, 1)
            FROM PurchaseReturnItems i
            INNER JOIN PurchaseReturns r ON r.Id = i.PurchaseReturnId
            INNER JOIN Purchases p ON p.Id = r.PurchaseId
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            LEFT JOIN FinancialAccounts fa ON fa.Id = r.FinancialAccountId
            LEFT JOIN Users u ON u.Id = r.RecordedByUserId
            WHERE r.ReturnDateUtc >= @From AND r.ReturnDateUtc < @To
            ORDER BY r.ReturnDateUtc DESC, r.ReturnNumber DESC, i.rowid;
            """);

    private ReturnItemsReport LoadReturnItems(DateTime localFromDate, DateTime localToDate, string sql)
    {
        var (fromIso, toIso) = ToUtcRange(localFromDate, localToDate);
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);

        var report = new ReturnItemsReport();
        using var r = cmd.ExecuteReader();
        string? Text(int column) => r.IsDBNull(column) ? null : r.GetString(column);
        while (r.Read())
        {
            report.Rows.Add(new ReturnItemRow
            {
                ReturnId = r.GetString(0),
                ReturnNumber = r.GetString(1),
                ReturnDateUtc = r.GetString(2),
                PartyName = Text(3),
                PartyCode = Text(4),
                InvoiceNumber = Text(5),
                IsInvoiceCancellation = r.GetInt64(6) != 0,
                MedicineName = r.GetString(7),
                BatchNumber = Text(8),
                ExpiryDate = Text(9),
                Quantity = r.GetInt32(10),
                FreeQuantity = r.GetInt32(11),
                ValueMinor = r.GetInt64(12),
                UnitCostMinor = r.GetInt64(13),
                Disposition = Text(14),
                WriteOffReason = Text(15),
                Reason = Text(16) ?? "",
                EmployeeName = r.GetString(17),
                EmployeeCode = Text(18),
                DebtCancelledMinor = r.GetInt64(19),
                RefundMinor = r.GetInt64(20),
                SupplierCreditMinor = r.GetInt64(21),
                FinancialAccountId = Text(22),
                FinancialAccountNameAr = Text(23),
                FinancialAccountIsActive = r.GetInt64(24) != 0
            });
        }
        return report;
    }
}
