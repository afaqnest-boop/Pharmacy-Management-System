using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;

namespace Pharmacy.Desktop.Printing;

public sealed class CashVoucherReceiptDocument
{
    public string VoucherNumber { get; init; } = string.Empty;
    public string VoucherType { get; init; } = string.Empty;
    public string VoucherDateUtc { get; init; } = string.Empty;
    public long AmountMinor { get; init; }
    public string PaymentMethod { get; init; } = string.Empty;
    public string? FinancialAccountId { get; init; }
    public string? FinancialAccountCode { get; init; }
    public string? FinancialAccountNameAr { get; init; }
    public bool FinancialAccountIsActive { get; init; } = true;
    public string CategoryNameAr { get; init; } = string.Empty;
    public string? PartyName { get; init; }
    public string Description { get; init; } = string.Empty;
    public string ResponsibleName { get; init; } = string.Empty;
    public string? ResponsibleCode { get; init; }
    public string? ReversalReason { get; init; }

    public static CashVoucherReceiptDocument From(CashVoucher voucher) => new()
    {
        VoucherNumber = voucher.VoucherNumber,
        VoucherType = voucher.VoucherType,
        VoucherDateUtc = voucher.VoucherDateUtc,
        AmountMinor = voucher.AmountMinor,
        PaymentMethod = voucher.PaymentMethod,
        FinancialAccountId = voucher.FinancialAccountId,
        FinancialAccountCode = voucher.FinancialAccountCode,
        FinancialAccountNameAr = voucher.FinancialAccountNameAr,
        FinancialAccountIsActive = voucher.FinancialAccountIsActive,
        CategoryNameAr = voucher.CategoryNameAr ?? "",
        PartyName = voucher.PartyName,
        Description = voucher.Description,
        ResponsibleName = voucher.ResponsibleFullName ?? "",
        ResponsibleCode = voucher.ResponsibleCode,
        ReversalReason = voucher.ReversalReason
    };
}

public static class CashVoucherReceiptLayout
{
    public static (int WidthHundredths, int HeightHundredths) PageSize(bool thermal) =>
        thermal ? (315, 560) : (583, 827);

    public static IReadOnlyList<string> Lines(CashVoucherReceiptDocument document, bool thermal, string? currencySymbol)
    {
        var title = document.VoucherType switch
        {
            CashVoucherTypes.Payment => "سند صرف",
            CashVoucherTypes.Transfer => "سند تحويل",
            _ => "سند قبض"
        };
        if (!string.IsNullOrWhiteSpace(document.ReversalReason))
            title = "سند عكسي";

        var responsible = string.IsNullOrWhiteSpace(document.ResponsibleName)
            ? "—"
            : HumanIdRules.FormatNameWithCode(document.ResponsibleName, document.ResponsibleCode);

        var lines = new List<string>
        {
            thermal ? "حراري 80مم" : "A5",
            title,
            $"رقم السند: {document.VoucherNumber}",
            $"التاريخ: {UtcClock.FormatLocalDateTime(document.VoucherDateUtc)}",
            $"التصنيف: {document.CategoryNameAr}",
            $"المبلغ: {Money.Format(document.AmountMinor, currencySymbol)}",
            $"طريقة الدفع: {SalePaymentRules.DescribePaymentMethod(document.PaymentMethod)}",
            $"الطرف: {(string.IsNullOrWhiteSpace(document.PartyName) ? "—" : document.PartyName)}",
            $"البيان: {document.Description}",
            $"الموظف: {responsible}"
        };
        var account = FinancialAccountDisplay.ReceiptAccountName(
            document.FinancialAccountId, document.FinancialAccountNameAr, document.FinancialAccountIsActive);
        if (!string.IsNullOrWhiteSpace(account))
        {
            lines.Insert(7, $"الحساب المالي: {account}");
            if (!string.IsNullOrWhiteSpace(document.FinancialAccountCode))
                lines.Insert(8, $"رمز الحساب: {document.FinancialAccountCode}");
        }
        if (!string.IsNullOrWhiteSpace(document.ReversalReason))
            lines.Add($"سبب العكس: {document.ReversalReason}");
        return lines;
    }
}
