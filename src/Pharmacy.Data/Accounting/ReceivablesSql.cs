namespace Pharmacy.Data.Accounting;

internal static class ReceivablesSql
{
    public const string RemainingOpeningDebt = """
        COALESCE((
            SELECT SUM(CASE WHEN d.AmountMinor - d.PaidAmountMinor > 0
                            THEN d.AmountMinor - d.PaidAmountMinor ELSE 0 END)
            FROM CustomerOpeningDebts d
        ), 0)
        """;

    public const string RemainingSales = """
        COALESCE((
            SELECT SUM(
                CASE WHEN s.NetTotalMinor - s.PaidAmountMinor - COALESCE((
                    SELECT SUM(Debt) FROM (
                        SELECT r.DebtCancelledMinor AS Debt FROM SaleReturns r WHERE r.SaleId = s.Id
                        UNION ALL
                        SELECT q.DebtCancelledMinor FROM QuickSaleReturnSales q WHERE q.SaleId = s.Id
                    )), 0) > 0
                THEN s.NetTotalMinor - s.PaidAmountMinor - COALESCE((
                    SELECT SUM(Debt) FROM (
                        SELECT r.DebtCancelledMinor AS Debt FROM SaleReturns r WHERE r.SaleId = s.Id
                        UNION ALL
                        SELECT q.DebtCancelledMinor FROM QuickSaleReturnSales q WHERE q.SaleId = s.Id
                    )), 0)
                ELSE 0 END)
            FROM Sales s WHERE s.Status = 'Completed'
        ), 0)
        """;

    public const string Derived = RemainingSales + " + " + RemainingOpeningDebt;
}
