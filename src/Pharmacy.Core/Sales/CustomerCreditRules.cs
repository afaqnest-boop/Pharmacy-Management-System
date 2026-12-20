using Pharmacy.Core.Common;

namespace Pharmacy.Core.Sales;

/// <summary>
/// Optional per-customer credit limit. A limit of zero means no limit, which is the value for
/// every existing customer. Only sales that add new debt are checked.
/// </summary>
public static class CustomerCreditRules
{
    public const string ModeWarn = "Warn";
    public const string ModeBlock = "Block";

    public static string NormalizeMode(string? mode) =>
        string.Equals(mode?.Trim(), ModeBlock, StringComparison.OrdinalIgnoreCase) ? ModeBlock : ModeWarn;

    public static string DescribeMode(string? mode) =>
        NormalizeMode(mode) == ModeBlock ? "منع البيع الآجل" : "تحذير فقط";

    public static CreditLimitCheck Evaluate(long creditLimitMinor, long currentBalanceMinor, long newDebtMinor)
    {
        var limit = Math.Max(0, creditLimitMinor);
        var balance = Math.Max(0, currentBalanceMinor);
        var debt = Math.Max(0, newDebtMinor);
        var projected = balance + debt;
        var excess = limit > 0 && debt > 0 && projected > limit ? projected - limit : 0;
        return new CreditLimitCheck(limit, balance, debt, projected, excess);
    }

    public static string WarningMessage(CreditLimitCheck check, string currency) =>
        $"تنبيه حد الائتمان: رصيد العميل بعد هذا البيع {Money.Format(check.ProjectedBalanceMinor, currency)} " +
        $"يتجاوز حده {Money.Format(check.LimitMinor, currency)} بمقدار {Money.Format(check.ExcessMinor, currency)}.";

    public static string BlockedMessage(CreditLimitCheck check, string currency) =>
        WarningMessage(check, currency) + " الإعدادات تمنع البيع الآجل فوق الحد: اطلب دفعاً أكبر أو سدّد جزءاً من الرصيد.";
}

public readonly record struct CreditLimitCheck(
    long LimitMinor,
    long CurrentBalanceMinor,
    long NewDebtMinor,
    long ProjectedBalanceMinor,
    long ExcessMinor)
{
    public bool HasLimit => LimitMinor > 0;
    public bool Exceeds => ExcessMinor > 0;
}
