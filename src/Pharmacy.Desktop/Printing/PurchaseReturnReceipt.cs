using Pharmacy.Core.Common;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;

namespace Pharmacy.Desktop.Printing;

public sealed class PurchaseReturnReceiptLine
{
    public string MedicineName { get; init; } = string.Empty;
    public string? BatchNumber { get; init; }
    public string? ExpiryDate { get; init; }
    public int Quantity { get; init; }
}

public sealed class PurchaseReturnReceiptDocument
{
    public string ReturnNumber { get; init; } = string.Empty;
    public string ReturnDateUtc { get; init; } = string.Empty;
    public string PurchaseNumber { get; init; } = string.Empty;
    public string SupplierName { get; init; } = "—";
    public string RecordedByName { get; init; } = "—";
    public long MerchandiseValueMinor { get; init; }
    public long DebtCancelledMinor { get; init; }
    public long RefundMinor { get; init; }
    public string? RefundMethod { get; init; }
    public List<PurchaseReturnReceiptLine> Lines { get; init; } = [];

    public static PurchaseReturnReceiptDocument From(
        PurchaseReturnRecord record,
        string purchaseNumber,
        string? supplierName) =>
        new()
        {
            ReturnNumber = record.ReturnNumber,
            ReturnDateUtc = record.ReturnDateUtc,
            PurchaseNumber = purchaseNumber,
            SupplierName = string.IsNullOrWhiteSpace(supplierName) ? "—" : supplierName,
            RecordedByName = string.IsNullOrWhiteSpace(record.RecordedByFullName) ? "—" : record.RecordedByFullName,
            MerchandiseValueMinor = record.MerchandiseValueMinor,
            DebtCancelledMinor = record.DebtCancelledMinor,
            RefundMinor = record.RefundMinor,
            RefundMethod = record.RefundMethod,
            Lines = record.Items.Select(item => new PurchaseReturnReceiptLine
            {
                MedicineName = item.MedicineArabicName,
                BatchNumber = item.BatchNumber,
                ExpiryDate = item.ExpiryDate,
                Quantity = item.Quantity
            }).ToList()
        };
}

public static class PurchaseReturnReceiptLayout
{
    public static (int WidthHundredths, int HeightHundredths) PageSize(bool thermal, int lineCount)
    {
        if (thermal)
            return (315, Math.Max(480, 360 + Math.Max(1, lineCount) * 36));
        return (583, 827);
    }

    public static IReadOnlyList<string> Lines(PurchaseReturnReceiptDocument document, bool thermal, string? currencySymbol)
    {
        var lines = new List<string>
        {
            thermal ? "حراري 80مم" : "A5",
            "سند مرتجع مشتريات",
            $"رقم المرتجع: {document.ReturnNumber}",
            $"التاريخ: {UtcClock.FormatLocalDateTime(document.ReturnDateUtc)}",
            $"فاتورة المشتريات: {document.PurchaseNumber}",
            $"المورد: {document.SupplierName}",
            $"سجّله: {document.RecordedByName}"
        };

        foreach (var line in document.Lines)
            lines.Add($"{line.MedicineName} | {line.BatchNumber ?? "—"} | {line.ExpiryDate ?? "—"} | {line.Quantity} حبة");

        lines.Add($"قيمة البضاعة: {Money.Format(document.MerchandiseValueMinor, currencySymbol)}");
        lines.Add($"إلغاء الدين: {Money.Format(document.DebtCancelledMinor, currencySymbol)}");
        if (document.RefundMinor > 0)
        {
            lines.Add($"المبلغ المرتجع: {Money.Format(document.RefundMinor, currencySymbol)}");
            lines.Add($"طريقة الرد: {SalePaymentRules.DescribePaymentMethod(document.RefundMethod ?? "")}");
        }
        else
        {
            lines.Add($"المبلغ المرتجع: {Money.Format(0, currencySymbol)}");
        }

        return lines;
    }
}
