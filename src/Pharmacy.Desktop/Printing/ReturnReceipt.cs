using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Desktop.Printing;

public sealed class ReturnReceiptLine
{
    public string MedicineName { get; init; } = string.Empty;
    public string? BatchNumber { get; init; }
    public string? ExpiryDate { get; init; }
    public int Quantity { get; init; }
    public string Disposition { get; init; } = string.Empty;
    public string? WriteOffReason { get; init; }
}

public sealed class ReturnReceiptDocument
{
    public string ReturnNumber { get; init; } = string.Empty;
    public string ReturnDateUtc { get; init; } = string.Empty;
    public string InvoiceNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = "عميل نقدي";
    public string RecordedByName { get; init; } = "—";
    public long MerchandiseValueMinor { get; init; }
    public long DebtCancelledMinor { get; init; }
    public long RefundMinor { get; init; }
    public long RemainingDebtMinor { get; init; }
    public string? RefundMethod { get; init; }
    public List<ReturnReceiptLine> Lines { get; init; } = [];

    public static ReturnReceiptDocument From(
        SaleReturnRecord record,
        string invoiceNumber,
        string? customerName,
        string? recordedByName) =>
        new()
        {
            ReturnNumber = record.ReturnNumber,
            ReturnDateUtc = record.ReturnDateUtc,
            InvoiceNumber = invoiceNumber,
            CustomerName = string.IsNullOrWhiteSpace(customerName) ? "عميل نقدي" : customerName,
            RecordedByName = string.IsNullOrWhiteSpace(recordedByName) ? "—" : recordedByName,
            MerchandiseValueMinor = record.MerchandiseValueMinor,
            DebtCancelledMinor = record.DebtCancelledMinor,
            RefundMinor = record.RefundMinor,
            RefundMethod = record.RefundMethod,
            Lines = record.Items.Select(item => new ReturnReceiptLine
            {
                MedicineName = item.MedicineArabicName,
                BatchNumber = item.BatchNumber,
                ExpiryDate = item.ExpiryDate,
                Quantity = item.Quantity,
                Disposition = item.Disposition,
                WriteOffReason = item.WriteOffReason
            }).ToList()
        };

    public static ReturnReceiptDocument FromQuick(
        QuickSaleReturnRecord record,
        string? recordedByName,
        string? customerName = null,
        long remainingDebtMinor = 0) =>
        new()
        {
            ReturnNumber = record.ReturnNumber,
            ReturnDateUtc = record.ReturnDateUtc,
            InvoiceNumber = "بدون فاتورة",
            CustomerName = string.IsNullOrWhiteSpace(customerName) ? "مرتجع سريع" : customerName,
            RecordedByName = string.IsNullOrWhiteSpace(recordedByName) ? "—" : recordedByName,
            MerchandiseValueMinor = record.MerchandiseValueMinor,
            DebtCancelledMinor = record.DebtCancelledMinor,
            RefundMinor = record.RefundMinor,
            RemainingDebtMinor = remainingDebtMinor,
            RefundMethod = record.RefundMethod,
            Lines = record.Items.Select(item => new ReturnReceiptLine
            {
                MedicineName = item.MedicineArabicName,
                BatchNumber = item.BatchNumber,
                ExpiryDate = item.ExpiryDate,
                Quantity = item.Quantity,
                Disposition = item.Disposition,
                WriteOffReason = item.WriteOffReason
            }).ToList()
        };
}

public static class ReturnReceiptLayout
{
    public static (int WidthHundredths, int HeightHundredths) PageSize(bool thermal, int portionCount)
    {
        if (thermal)
            return (315, Math.Max(480, 360 + Math.Max(1, portionCount) * 36));
        return (583, 827);
    }

    public static IReadOnlyList<string> Lines(ReturnReceiptDocument document, bool thermal, string? currencySymbol)
    {
        var lines = new List<string>
        {
            thermal ? "حراري 80مم" : "A5",
            document.InvoiceNumber == "بدون فاتورة" ? "سند مرتجع سريع" : "سند مرتجع",
            $"رقم المرتجع: {document.ReturnNumber}",
            $"التاريخ: {UtcClock.FormatLocalDateTime(document.ReturnDateUtc)}",
            $"فاتورة أصلية: {document.InvoiceNumber}",
            $"العميل: {document.CustomerName}",
            $"سجّله: {document.RecordedByName}"
        };

        foreach (var line in document.Lines)
        {
            var disposition = line.Disposition == SaleReturnDispositions.Resellable ? "قابلة للبيع" : "غير قابلة للبيع";
            var reason = ReasonLabel(line.WriteOffReason);
            lines.Add($"{line.MedicineName} | {line.BatchNumber ?? "—"} | {line.ExpiryDate ?? "—"} | {line.Quantity} حبة | {disposition} | {reason}");
        }

        if (document.InvoiceNumber == "بدون فاتورة")
        {
            lines.Add($"قيمة المرتجع: {Money.Format(document.MerchandiseValueMinor, currencySymbol)}");
            lines.Add($"المبلغ المخصوم من الدين: {Money.Format(document.DebtCancelledMinor, currencySymbol)}");
            lines.Add($"المبلغ النقدي المسترد: {Money.Format(document.RefundMinor, currencySymbol)}");
            lines.Add($"الدين المتبقي: {Money.Format(document.RemainingDebtMinor, currencySymbol)}");
            if (document.RefundMinor > 0)
                lines.Add($"طريقة الرد: {SalePaymentRules.DescribePaymentMethod(document.RefundMethod ?? "")}");
        }
        else
        {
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
        }

        return lines;
    }

    private static string ReasonLabel(string? reason) => reason switch
    {
        SaleReturnWriteOffReasons.Expired => "منتهي",
        SaleReturnWriteOffReasons.Damaged => "تالف",
        SaleReturnWriteOffReasons.Unfit => "غير صالح",
        _ => "—"
    };
}
