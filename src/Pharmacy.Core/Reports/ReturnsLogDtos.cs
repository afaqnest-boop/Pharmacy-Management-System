using Pharmacy.Core.Purchases;

namespace Pharmacy.Core.Reports;

public static class ReturnsLogKinds
{
    public const string SaleReturn = "SaleReturn";
    public const string QuickSaleReturn = "QuickSaleReturn";
    public const string PurchaseReturn = "PurchaseReturn";
    public const string UnspecifiedAccount = "__none__";

    public static string Label(string kind) => kind switch
    {
        SaleReturn => "مرتجع فاتورة",
        QuickSaleReturn => "مرتجع سريع",
        PurchaseReturn => "مرتجع مشتريات",
        _ => kind
    };
}

public sealed class ReturnsLogQuery
{
    public DateTime LocalFrom { get; set; }
    public DateTime LocalTo { get; set; }
    public string? Kind { get; set; }
    public string? FinancialAccountId { get; set; }
    public string? Search { get; set; }
}

public sealed class ReturnsLogRow
{
    public string Kind { get; set; } = string.Empty;
    public string KindLabel { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string ReturnNumber { get; set; } = string.Empty;
    public string ReturnDateUtc { get; set; } = string.Empty;
    public string PartyName { get; set; } = string.Empty;
    public string? PartyCode { get; set; }
    public string? FinancialAccountId { get; set; }
    public string? FinancialAccountNameAr
    {
        get => field ?? (SupplierCreditMinor > 0 ? SupplierCreditRules.AccountLabel : null);
        set;
    }
    public bool FinancialAccountIsActive { get; set; } = true;
    public long MerchandiseValueMinor { get; set; }
    public long DebtCancelledMinor { get; set; }
    public long RefundMinor { get; set; }
    /// <summary>The refund when the supplier kept it as credit instead of handing it over.</summary>
    public long SupplierCreditMinor { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? EmployeeCode { get; set; }
    public string? SourceDocumentId { get; set; }
    public string? SourceDocumentNumber { get; set; }
    public string ReturnReason { get; set; } = string.Empty;
}

public sealed class ReturnsLogAccountTotal
{
    public string? FinancialAccountId { get; set; }
    public string AccountLabel { get; set; } = string.Empty;
    public int ReturnCount { get; set; }
    public long RefundMinor { get; set; }
}

public sealed class ReturnsLogReport
{
    public List<ReturnsLogRow> Rows { get; set; } = [];
    public int ReturnCount => Rows.Count;
    public long MerchandiseValueMinor => Rows.Sum(r => r.MerchandiseValueMinor);
    public long DebtCancelledMinor => Rows.Sum(r => r.DebtCancelledMinor);
    public long RefundMinor => Rows.Sum(r => r.RefundMinor);
    public long SupplierCreditMinor => Rows.Sum(r => r.SupplierCreditMinor);
    public List<ReturnsLogAccountTotal> AccountTotals { get; set; } = [];
}

public sealed class ReturnsLogAccountOption
{
    public string Id { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}
