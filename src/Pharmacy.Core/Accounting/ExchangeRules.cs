using System.Globalization;
using Pharmacy.Core.Common;

namespace Pharmacy.Core.Accounting;

/// <summary>
/// Arithmetic between a foreign currency and the pharmacy's own (base) currency. The ledger stays in the base
/// currency; a foreign amount travels beside it. A rate is always "base units for one foreign unit".
/// </summary>
public static class ExchangeRules
{
    public const decimal MaxRate = 1_000_000m;
    public const int RateDecimals = 6;

    public const string RateRequiredMessage = "أدخل سعر صرف أكبر من صفر.";
    public const string TooSmallMessage = "المبلغ صغير جداً ولا تقابله قيمة بالعملة الأساسية.";
    public const string ForeignLedgerMessage = "هذا الحساب بعملة أجنبية، ولا تُسجَّل عليه حركة دون مبلغها بتلك العملة.";
    public const string AccountingDisabledMessage = "المحاسبة غير مفعّلة، لا يمكن استخدام حساب بعملة أجنبية.";

    public static decimal ValidateRate(decimal rate)
    {
        var rounded = Math.Round(rate, RateDecimals, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
            throw new ArgumentException(RateRequiredMessage);
        if (rounded > MaxRate)
            throw new ArgumentException($"سعر الصرف أكبر من الحد المسموح ({MaxRate:N0}).");
        return rounded;
    }

    public static long ToBase(long foreignMinor, decimal rate)
    {
        var value = Math.Round(foreignMinor * ValidateRate(rate), 0, MidpointRounding.AwayFromZero);
        if (value > long.MaxValue / 4m)
            throw new ArgumentException("المبلغ أكبر من الحد المسموح.");
        return foreignMinor > 0 && value == 0 ? throw new ArgumentException(TooSmallMessage) : (long)value;
    }

    public static long FromBase(long baseMinor, decimal rate) =>
        (long)Math.Round(baseMinor / ValidateRate(rate), 0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Base value that leaves with <paramref name="part"/> of a foreign amount carried at <paramref name="baseMinor"/>.
    /// Taking everything takes the whole value, so no rounding remainder is left behind.
    /// </summary>
    public static long CarryingValue(long baseMinor, long foreignMinor, long part)
    {
        if (part <= 0 || part > foreignMinor)
            throw new ArgumentOutOfRangeException(nameof(part));
        if (part == foreignMinor)
            return baseMinor;
        var share = Math.Round((decimal)baseMinor * part / foreignMinor, 0, MidpointRounding.AwayFromZero);
        // A remainder in the foreign currency always keeps some base value.
        var value = Math.Min((long)share, baseMinor - 1);
        return value > 0 ? value : throw new ArgumentException(TooSmallMessage);
    }

    /// <summary>
    /// Base value of a foreign tender against an amount due. A gap no larger than the smallest foreign unit cannot be
    /// paid in that currency, so it counts as exact.
    /// </summary>
    public static long TenderValue(long foreignMinor, decimal rate, long dueMinor)
    {
        var value = ToBase(foreignMinor, rate);
        return Math.Abs(value - dueMinor) <= Math.Ceiling(ValidateRate(rate)) ? dueMinor : value;
    }

    /// <summary>Foreign amount that covers a base amount, rounded up to the smallest unit.</summary>
    public static long ForeignFor(long baseMinor, decimal rate) =>
        (long)Math.Ceiling(baseMinor / ValidateRate(rate));

    /// <summary>Foreign share of a base reduction. Clearing the whole value clears the whole amount, and nothing less does.</summary>
    public static long ForeignShare(long baseMinor, long foreignMinor, long basePart)
    {
        if (basePart <= 0 || foreignMinor <= 0)
            return 0;
        if (basePart >= baseMinor)
            return foreignMinor;
        return Math.Min((long)Math.Round((decimal)foreignMinor * basePart / baseMinor, MidpointRounding.AwayFromZero), foreignMinor - 1);
    }

    public static bool SameCurrency(string? a, string? b) =>
        string.IsNullOrEmpty(a) ? string.IsNullOrEmpty(b) : CurrencyCatalog.Same(a, b ?? "");

    public static string RateText(decimal rate) => rate.ToString("0.######", CultureInfo.InvariantCulture);

    public static decimal? ParseRate(string? text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) && rate > 0 ? rate : null;

    /// <summary>Clean foreign symbol, or null when the amount is in the base currency.</summary>
    public static string? ForeignOrNull(string? symbol, string baseSymbol)
    {
        var clean = CurrencyCatalog.Clean(symbol);
        return clean.Length == 0 || CurrencyCatalog.Same(clean, baseSymbol) ? null : clean;
    }
}
