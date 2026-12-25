using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Desktop.Printing;

public sealed class ReturnReceiptLine
{
    public string MedicineCode { get; init; } = string.Empty;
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
    public string? CustomerCode { get; init; }
    public string RecordedByName { get; init; } = "—";
    public string? RecordedByCode { get; init; }
    public long MerchandiseValueMinor { get; init; }
    public long DebtCancelledMinor { get; init; }
    public long RefundMinor { get; init; }
    public long RemainingDebtMinor { get; init; }
    public string? RefundMethod { get; init; }
    public string? FinancialAccountId { get; init; }
    public string? FinancialAccountCode { get; init; }
    public string? FinancialAccountNameAr { get; init; }
    public bool FinancialAccountIsActive { get; init; } = true;
    public bool IsQuick { get; init; }
    /// <summary>Quick returns only: which invoices the quantity came from and how it was chosen.</summary>
    public string? AllocationNote { get; init; }
    public List<ReturnReceiptLine> Lines { get; init; } = [];

    public const string NoInvoice = "بدون فاتورة";

    /// <summary>
    /// Describes where a quick return was taken from. Lines bound to an invoice name it; automatic
    /// allocation names the oldest fully paid invoices the system used.
    /// </summary>
    public static string DescribeAllocation(IReadOnlyCollection<string> boundInvoices, IReadOnlyCollection<string> autoInvoices)
    {
        var parts = new List<string>();
        if (boundInvoices.Count > 0)
            parts.Add($"من الفاتورة المحددة فقط: {string.Join("، ", boundInvoices)}");
        if (autoInvoices.Count > 0)
            parts.Add($"وُزّع تلقائياً على أقدم المبيعات المدفوعة بالكامل: {string.Join("، ", autoInvoices)}");
        return parts.Count == 0 ? "" : "توزيع المرتجع: " + string.Join(" · ", parts);
    }

    public static ReturnReceiptDocument From(
        SaleReturnRecord record,
        string invoiceNumber,
        string? customerName,
        string? recordedByName,
        string? customerCode = null,
        string? recordedByCode = null) =>
        new()
        {
            ReturnNumber = record.ReturnNumber,
            ReturnDateUtc = record.ReturnDateUtc,
            InvoiceNumber = invoiceNumber,
            CustomerName = string.IsNullOrWhiteSpace(customerName) ? "عميل نقدي" : customerName,
            CustomerCode = customerCode,
            RecordedByName = string.IsNullOrWhiteSpace(recordedByName) ? "—" : recordedByName,
            RecordedByCode = recordedByCode,
            MerchandiseValueMinor = record.MerchandiseValueMinor,
            DebtCancelledMinor = record.DebtCancelledMinor,
            RefundMinor = record.RefundMinor,
            RefundMethod = record.RefundMethod,
            FinancialAccountId = record.FinancialAccountId,
            FinancialAccountCode = record.FinancialAccountCode,
            FinancialAccountNameAr = record.FinancialAccountNameAr,
            FinancialAccountIsActive = record.FinancialAccountIsActive,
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
        long remainingDebtMinor = 0,
        IReadOnlyCollection<string>? boundInvoices = null,
        IReadOnlyCollection<string>? autoInvoices = null,
        string? customerCode = null,
        string? recordedByCode = null) =>
        new()
        {
            ReturnNumber = record.ReturnNumber,
            ReturnDateUtc = record.ReturnDateUtc,
            InvoiceNumber = boundInvoices is { Count: > 0 } ? string.Join("، ", boundInvoices) : NoInvoice,
            IsQuick = true,
            AllocationNote = DescribeAllocation(boundInvoices ?? [], autoInvoices ?? []),
            CustomerName = string.IsNullOrWhiteSpace(customerName) ? "مرتجع سريع" : customerName,
            CustomerCode = customerCode,
            RecordedByName = string.IsNullOrWhiteSpace(recordedByName) ? "—" : recordedByName,
            RecordedByCode = recordedByCode,
            MerchandiseValueMinor = record.MerchandiseValueMinor,
            DebtCancelledMinor = record.DebtCancelledMinor,
            RefundMinor = record.RefundMinor,
            RemainingDebtMinor = remainingDebtMinor,
            RefundMethod = record.RefundMethod,
            FinancialAccountId = record.FinancialAccountId,
            FinancialAccountCode = record.FinancialAccountCode,
            FinancialAccountNameAr = record.FinancialAccountNameAr,
            FinancialAccountIsActive = record.FinancialAccountIsActive,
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
            document.IsQuick ? "سند مرتجع سريع" : "سند مرتجع",
            $"رقم المرتجع: {document.ReturnNumber}",
            $"التاريخ: {UtcClock.FormatLocalDateTime(document.ReturnDateUtc)}",
            $"فاتورة أصلية: {document.InvoiceNumber}",
            $"العميل: {HumanIdRules.FormatNameWithCode(document.CustomerName, document.CustomerCode)}",
            $"سجّله: {HumanIdRules.FormatNameWithCode(document.RecordedByName, document.RecordedByCode)}"
        };
        if (!string.IsNullOrWhiteSpace(document.AllocationNote))
            lines.Add(document.AllocationNote);

        foreach (var line in document.Lines)
        {
            var disposition = line.Disposition == SaleReturnDispositions.Resellable ? "قابلة للبيع" : "غير قابلة للبيع";
            var reason = ReasonLabel(line.WriteOffReason);
            lines.Add($"{line.MedicineName} | {line.BatchNumber ?? "—"} | {line.ExpiryDate ?? "—"} | {line.Quantity} حبة | {disposition} | {reason}");
        }

        if (document.IsQuick)
        {
            lines.Add($"قيمة المرتجع: {Money.Format(document.MerchandiseValueMinor, currencySymbol)}");
            lines.Add($"المبلغ المخصوم من الدين: {Money.Format(document.DebtCancelledMinor, currencySymbol)}");
            lines.Add($"المبلغ النقدي المسترد: {Money.Format(document.RefundMinor, currencySymbol)}");
            lines.Add($"الدين المتبقي: {Money.Format(document.RemainingDebtMinor, currencySymbol)}");
            if (document.RefundMinor > 0)
            {
                lines.Add($"طريقة الرد: {SalePaymentRules.DescribePaymentMethod(document.RefundMethod ?? "")}");
                AddAccountLine(lines, document);
            }
        }
        else
        {
            lines.Add($"قيمة البضاعة: {Money.Format(document.MerchandiseValueMinor, currencySymbol)}");
            lines.Add($"إلغاء الدين: {Money.Format(document.DebtCancelledMinor, currencySymbol)}");
            if (document.RefundMinor > 0)
            {
                lines.Add($"المبلغ المرتجع: {Money.Format(document.RefundMinor, currencySymbol)}");
                lines.Add($"طريقة الرد: {SalePaymentRules.DescribePaymentMethod(document.RefundMethod ?? "")}");
                AddAccountLine(lines, document);
            }
            else
            {
                lines.Add($"المبلغ المرتجع: {Money.Format(0, currencySymbol)}");
            }
        }

        return lines;
    }

    private static void AddAccountLine(List<string> lines, ReturnReceiptDocument document)
    {
        var account = FinancialAccountDisplay.ReceiptAccountName(
            document.FinancialAccountId, document.FinancialAccountNameAr, document.FinancialAccountIsActive);
        if (!string.IsNullOrWhiteSpace(account))
        {
            lines.Add($"الحساب المالي: {account}");
            if (!string.IsNullOrWhiteSpace(document.FinancialAccountCode))
                lines.Add($"رمز الحساب: {document.FinancialAccountCode}");
        }
    }

    private static string ReasonLabel(string? reason) => reason switch
    {
        SaleReturnWriteOffReasons.Expired => "منتهي",
        SaleReturnWriteOffReasons.Damaged => "تالف",
        SaleReturnWriteOffReasons.Unfit => "غير صالح",
        _ => "—"
    };
}
