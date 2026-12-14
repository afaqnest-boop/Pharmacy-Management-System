namespace Pharmacy.Core.Inventory;

/// <summary>
/// Exact integer conversion between packaging units and base stock (حبة).
/// baseQty = enteredQty × FactorToBase. All factors are relative to base — never nested.
/// </summary>
public static class PackagingUnitRules
{
    public const string BaseUnitNameAr = "حبة";
    public const int BaseFactor = 1;

    public static void ValidateFactor(int factorToBase)
    {
        if (factorToBase < 1)
            throw new ArgumentException("معامل التحويل إلى الحبة يجب أن يكون 1 أو أكبر.", nameof(factorToBase));
    }

    public static void ValidateUnitName(string? unitNameAr)
    {
        if (string.IsNullOrWhiteSpace(unitNameAr))
            throw new ArgumentException("اسم وحدة التعبئة مطلوب.", nameof(unitNameAr));
    }

    /// <summary>Convert entered packaging qty to base (حبة). Rejects overflow.</summary>
    public static int ToBaseQuantity(int enteredQty, int factorToBase)
    {
        ValidateFactor(factorToBase);
        if (enteredQty < 0)
            throw new ArgumentException("الكمية لا يمكن أن تكون سالبة.", nameof(enteredQty));
        if (enteredQty == 0)
            return 0;

        try
        {
            return checked(enteredQty * factorToBase);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentException("الكمية بعد التحويل إلى حبة أكبر من الحد المسموح.", nameof(enteredQty), ex);
        }
    }

    /// <summary>
    /// Normalize a price entered for a packaging unit down to per-base (حبة) minor units.
    /// Uses exact integer division; remainder is dropped only when price is not divisible
    /// (caller should prefer entering values divisible by factor).
    /// </summary>
    public static long ToBaseUnitPrice(long pricePerPackagingUnitMinor, int factorToBase)
    {
        ValidateFactor(factorToBase);
        if (pricePerPackagingUnitMinor < 0)
            throw new ArgumentException("السعر لا يمكن أن يكون سالباً.", nameof(pricePerPackagingUnitMinor));
        if (factorToBase == 1)
            return pricePerPackagingUnitMinor;
        return pricePerPackagingUnitMinor / factorToBase;
    }

    /// <summary>Display helper: whole packs + leftover base units.</summary>
    public static string FormatAsPacks(int baseQty, int factorToBase, string packNameAr)
    {
        ValidateFactor(factorToBase);
        if (factorToBase <= 1 || baseQty < 0)
            return $"{Math.Max(0, baseQty)} {BaseUnitNameAr}";

        var packs = baseQty / factorToBase;
        var rem = baseQty % factorToBase;
        if (packs == 0)
            return $"{rem} {BaseUnitNameAr}";
        if (rem == 0)
            return $"{packs} {packNameAr}";
        return $"{packs} {packNameAr} + {rem} {BaseUnitNameAr}";
    }

    /// <summary>Convert base qty to whole packaging units for display (floor).</summary>
    public static int FloorPacksFromBase(int baseQty, int factorToBase)
    {
        ValidateFactor(factorToBase);
        if (baseQty < 0)
            return 0;
        return baseQty / factorToBase;
    }

    /// <summary>
    /// Count entry: user counted <paramref name="enteredCounted"/> of the chosen unit;
    /// returns base qty for storage / variance.
    /// </summary>
    public static int CountedToBase(int enteredCounted, int factorToBase) =>
        ToBaseQuantity(enteredCounted, factorToBase);
}
