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
    public string? CurrencyCode { get; init; }
    public long? ForeignMinor { get; init; }
    public decimal? ExchangeRate { get; init; }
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
        CurrencyCode = voucher.CurrencyCode,
        ForeignMinor = voucher.ForeignMinor,
        ExchangeRate = voucher.ExchangeRate,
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
