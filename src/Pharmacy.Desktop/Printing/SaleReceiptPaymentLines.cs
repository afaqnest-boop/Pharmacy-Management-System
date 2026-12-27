using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Desktop.Printing;

/// <summary>Payment lines printed on sale receipts. Account names appear only when a stored account exists.</summary>
public static class SaleReceiptPaymentLines
{
    public static IReadOnlyList<(string Label, string Value)> Lines(Sale sale)
    {
        if (sale.PaidAmountMinor <= 0)
            return [];

        var lines = new List<(string Label, string Value)>
        {
            ("طريقة الدفع:", SalePaymentRules.DescribePaymentMethod(sale.PaymentMethod))
        };
        var account = FinancialAccountDisplay.ReceiptAccountName(
            sale.FinancialAccountId, sale.FinancialAccountNameAr, sale.FinancialAccountIsActive);
        if (!string.IsNullOrWhiteSpace(account))
        {
            lines.Add(("الحساب المالي:", account));
            if (!string.IsNullOrWhiteSpace(sale.FinancialAccountCode))
                lines.Add(("رمز الحساب:", sale.FinancialAccountCode));
        }
        if (!string.IsNullOrWhiteSpace(sale.ForeignPaidText))
            lines.Add(("استُلم بعملة أجنبية:", sale.ForeignPaidText));
        return lines;
    }
}
