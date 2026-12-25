using Pharmacy.Core.Entities;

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

    /// <summary>
    /// Price of one packaging unit: its own price when set and positive, otherwise the base (حبة) price × factor.
    /// Stock never depends on it; it only seeds the price typed for a purchase / sale line.
    /// </summary>
    public static long UnitPrice(long basePriceMinor, int factorToBase, long? customUnitPriceMinor)
    {
        ValidateFactor(factorToBase);
        if (customUnitPriceMinor is > 0)
            return customUnitPriceMinor.Value;
        if (basePriceMinor < 0)
            throw new ArgumentException("السعر لا يمكن أن يكون سالباً.", nameof(basePriceMinor));
        try
        {
            return checked(basePriceMinor * factorToBase);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentException("سعر الوحدة أكبر من الحد المسموح.", nameof(basePriceMinor), ex);
        }
    }

    /// <summary>
    /// Exact line total from the price of the entered unit × the entered quantity. Unlike
    /// <see cref="ToBaseUnitPrice"/> × base quantity it never loses the remainder (1000 for a pack of 3 stays 1000, not 999).
    /// </summary>
    public static long LineTotal(long pricePerEnteredUnitMinor, int enteredQty)
    {
        if (pricePerEnteredUnitMinor < 0)
            throw new ArgumentException("السعر لا يمكن أن يكون سالباً.", nameof(pricePerEnteredUnitMinor));
        if (enteredQty < 0)
            throw new ArgumentException("الكمية لا يمكن أن تكون سالبة.", nameof(enteredQty));
        try
        {
            return checked(pricePerEnteredUnitMinor * enteredQty);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentException("إجمالي السطر أكبر من الحد المسموح.", nameof(enteredQty), ex);
        }
    }

    /// <summary>
    /// Share of an exact line total for one slice of its base quantity (e.g. one FEFO batch), given how many base units
    /// earlier slices took. Shares are cumulative floors, so the slices always add up to the line total exactly.
    /// </summary>
    public static long LineTotalShare(long lineTotalMinor, int takenBefore, int take, int baseQty)
    {
        if (baseQty <= 0 || takenBefore < 0 || take < 0 || takenBefore + take > baseQty)
            throw new ArgumentException("توزيع إجمالي السطر على التشغيلات غير صالح.");
        if (lineTotalMinor < 0)
            throw new ArgumentException("إجمالي السطر لا يمكن أن يكون سالباً.", nameof(lineTotalMinor));
        static long UpTo(long total, int taken, int all) => (long)((Int128)total * taken / all);
        return UpTo(lineTotalMinor, takenBefore + take, baseQty) - UpTo(lineTotalMinor, takenBefore, baseQty);
    }

    /// <summary>
    /// Line total when a price is quoted per one unit (e.g. per كرتون of 100) but the quantity is a mixed amount in base
    /// units (2 كرتون + 3 باكت = 230 حبة): price × baseQty ÷ factor, rounded half up. Never below the per-حبة floor
    /// (<see cref="ToBaseUnitPrice"/> × baseQty), so the stock-rounding difference stays ≥ 0.
    /// </summary>
    public static long ProratedLineTotal(long pricePerUnitMinor, int unitFactor, int baseQty)
    {
        ValidateFactor(unitFactor);
        if (pricePerUnitMinor < 0)
            throw new ArgumentException("السعر لا يمكن أن يكون سالباً.", nameof(pricePerUnitMinor));
        if (baseQty < 0)
            throw new ArgumentException("الكمية لا يمكن أن تكون سالبة.", nameof(baseQty));
        var total = ((Int128)pricePerUnitMinor * baseQty * 2 + unitFactor) / (2 * (Int128)unitFactor);
        if (total > long.MaxValue)
            throw new ArgumentException("إجمالي السطر أكبر من الحد المسموح.", nameof(baseQty));
        return (long)total;
    }

    private static readonly System.Text.Json.JsonSerializerOptions BreakdownJsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record BreakdownJsonPart(
        [property: System.Text.Json.Serialization.JsonPropertyName("u")] string U,
        [property: System.Text.Json.Serialization.JsonPropertyName("f")] int F,
        [property: System.Text.Json.Serialization.JsonPropertyName("q")] int Q);

    /// <summary>
    /// Compact audit note of a mixed quantity, e.g. [{"u":"كرتون","f":100,"q":2},{"u":"باكت","f":10,"q":3}].
    /// Zero parts are dropped; null when nothing is left.
    /// </summary>
    public static string? BreakdownToJson(IEnumerable<PackagingBreakdownPart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var kept = parts.Where(p => p.Quantity > 0).Select(p => new BreakdownJsonPart(p.UnitNameAr, p.FactorToBase, p.Quantity)).ToList();
        return kept.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(kept, BreakdownJsonOptions);
    }

    /// <summary>Reads <see cref="BreakdownToJson"/>; rejects malformed notes, blank names, invalid factors or negative counts.</summary>
    public static IReadOnlyList<PackagingBreakdownPart> BreakdownFromJson(string json)
    {
        List<BreakdownJsonPart>? raw;
        try
        {
            raw = System.Text.Json.JsonSerializer.Deserialize<List<BreakdownJsonPart>>(json, BreakdownJsonOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ArgumentException("تفصيل الكمية المركّبة غير صالح.", nameof(json), ex);
        }

        if (raw is null || raw.Count == 0)
            throw new ArgumentException("تفصيل الكمية المركّبة فارغ.", nameof(json));
        var parts = new List<PackagingBreakdownPart>();
        foreach (var p in raw)
        {
            ValidateUnitName(p.U);
            ValidateFactor(p.F);
            if (p.Q < 0)
                throw new ArgumentException("الكمية لا يمكن أن تكون سالبة.", nameof(json));
            parts.Add(new PackagingBreakdownPart(p.U.Trim(), p.F, p.Q));
        }
        return parts;
    }

    /// <summary>Throws unless the note's parts add up to exactly <paramref name="baseQty"/>.</summary>
    public static IReadOnlyList<PackagingBreakdownPart> ValidateBreakdown(string json, int baseQty, string? mismatchMessage = null)
    {
        var parts = BreakdownFromJson(json);
        if (CompositeToBase(parts.Select(p => (p.Quantity, p.FactorToBase))) != baseQty)
            throw new ArgumentException(mismatchMessage ?? "تفصيل الكمية المركّبة لا يطابق الكمية المستلمة.", nameof(json));
        return parts;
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

    /// <summary>
    /// Composite entry (e.g. 2 كرتون + 3 باكت + 5 حبة): sums every part converted to base. Rejects negative parts,
    /// invalid factors and overflow of the total.
    /// </summary>
    public static int CompositeToBase(IEnumerable<(int Quantity, int FactorToBase)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var total = 0;
        foreach (var (quantity, factor) in parts)
        {
            var part = ToBaseQuantity(quantity, factor);
            try
            {
                total = checked(total + part);
            }
            catch (OverflowException ex)
            {
                throw new ArgumentException("إجمالي الكمية بالحبة أكبر من الحد المسموح.", nameof(parts), ex);
            }
        }

        return total;
    }

    /// <summary>
    /// Splits a base quantity into the largest available units first, leaving the rest in حبة.
    /// Units with factor 1 (or named حبة) are covered by the base remainder; when two units share a factor the first wins.
    /// Zero quantity returns a single "0 حبة" part.
    /// </summary>
    public static IReadOnlyList<PackagingBreakdownPart> Decompose(
        int baseQty,
        IEnumerable<(string UnitNameAr, int FactorToBase)> units,
        string? baseUnitNameAr = null)
    {
        var baseName = string.IsNullOrWhiteSpace(baseUnitNameAr) ? BaseUnitNameAr : baseUnitNameAr.Trim();
        ArgumentNullException.ThrowIfNull(units);
        if (baseQty < 0)
            throw new ArgumentException("الكمية لا يمكن أن تكون سالبة.", nameof(baseQty));

        var ladder = new List<(string Name, int Factor)>();
        foreach (var (name, factor) in units)
        {
            ValidateFactor(factor);
            var trimmed = name?.Trim() ?? "";
            if (factor == 1 || trimmed.Length == 0 || trimmed == BaseUnitNameAr || trimmed == baseName || ladder.Any(u => u.Factor == factor))
                continue;
            ladder.Add((trimmed, factor));
        }

        var parts = new List<PackagingBreakdownPart>();
        var rest = baseQty;
        foreach (var (name, factor) in ladder.OrderByDescending(u => u.Factor))
        {
            var quantity = rest / factor;
            if (quantity == 0)
                continue;
            parts.Add(new PackagingBreakdownPart(name, factor, quantity));
            rest -= quantity * factor;
        }

        if (rest > 0 || parts.Count == 0)
            parts.Add(new PackagingBreakdownPart(baseName, BaseFactor, rest));
        return parts;
    }

    /// <summary>
    /// Name shown for the base unit. A medicine sold only by the pack stores an extra unit with factor 1 (e.g. باكت = 1)
    /// next to the internal حبة; that name then replaces حبة in displays and pickers.
    /// </summary>
    public static string BaseDisplayName(IEnumerable<(string UnitNameAr, int FactorToBase)> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        foreach (var (name, factor) in units)
        {
            var trimmed = name?.Trim() ?? "";
            if (factor == BaseFactor && trimmed.Length > 0 && trimmed != BaseUnitNameAr)
                return trimmed;
        }

        return BaseUnitNameAr;
    }

    /// <summary>Units offered in sale / purchase pickers: the internal حبة is hidden when a base display name replaces it.</summary>
    public static IReadOnlyList<MedicineUnit> SelectableUnits(IEnumerable<MedicineUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        var list = units.ToList();
        var baseName = BaseDisplayName(list.Select(u => (u.UnitNameAr, u.FactorToBase)));
        if (baseName == BaseUnitNameAr)
            return list;
        return list
            .Where(u => u.UnitNameAr != BaseUnitNameAr)
            .OrderBy(u => u.UnitNameAr == baseName ? 0 : 1)
            .ThenBy(u => u.FactorToBase)
            .ToList();
    }

    /// <summary>Display text such as "2 كرتون + 3 باكت + 5 حبة".</summary>
    public static string FormatComposite(IEnumerable<PackagingBreakdownPart> parts) =>
        string.Join(" + ", parts.Select(p => $"{p.Quantity} {p.UnitNameAr}"));

    /// <summary>
    /// Resolves nested definitions (كرتون = 5 باكت، باكت = 20 حبة) into direct factors to حبة (كرتون = 100، باكت = 20),
    /// in the input order. Rejects blank or duplicate names, redefining حبة, counts below 1, unknown or self references,
    /// cycles and overflow.
    /// </summary>
    /// <param name="baseUnitNameAr">Name of the smallest unit (default حبة). Another name such as باكت makes it the root of
    /// the chain; حبة is then still accepted as a synonym for it.</param>
    public static IReadOnlyList<(string UnitNameAr, int FactorToBase)> ResolveNestedFactors(
        IEnumerable<NestedUnitDefinition> definitions,
        string? baseUnitNameAr = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var root = string.IsNullOrWhiteSpace(baseUnitNameAr) ? BaseUnitNameAr : baseUnitNameAr.Trim();
        var defs = new List<(string Name, int Count, string Contains)>();
        foreach (var def in definitions)
        {
            var name = def.UnitNameAr?.Trim() ?? "";
            ValidateUnitName(name);
            if (name == BaseUnitNameAr || name == root)
                throw new ArgumentException($"«{name}» هي وحدة الأساس ولا تُعرَّف من جديد.");
            if (defs.Any(d => d.Name == name))
                throw new ArgumentException($"الوحدة «{name}» مكررة.");
            if (def.Count < 1)
                throw new ArgumentException($"عدد ما تحتويه «{name}» يجب أن يكون 1 أو أكثر.");
            var contains = string.IsNullOrWhiteSpace(def.ContainsUnitNameAr) ? root : def.ContainsUnitNameAr.Trim();
            if (contains == name)
                throw new ArgumentException($"الوحدة «{name}» لا يمكن أن تحتوي على نفسها.");
            defs.Add((name, def.Count, contains));
        }

        var resolved = new Dictionary<string, int>(StringComparer.Ordinal) { [BaseUnitNameAr] = BaseFactor, [root] = BaseFactor };
        var visiting = new HashSet<string>(StringComparer.Ordinal);

        int Resolve(string name)
        {
            if (resolved.TryGetValue(name, out var known))
                return known;
            var index = defs.FindIndex(d => d.Name == name);
            if (index < 0)
                throw new ArgumentException($"الوحدة «{name}» غير معرّفة.");
            if (!visiting.Add(name))
                throw new ArgumentException($"تعريف الوحدات دائري عند «{name}».");
            var (_, count, contains) = defs[index];
            int factor;
            try
            {
                factor = checked(count * Resolve(contains));
            }
            catch (OverflowException ex)
            {
                throw new ArgumentException($"معامل «{name}» بالحبة أكبر من الحد المسموح.", ex);
            }

            visiting.Remove(name);
            resolved[name] = factor;
            return factor;
        }

        return defs.Select(d => (d.Name, Resolve(d.Name))).ToList();
    }

    /// <summary>
    /// Inverse of <see cref="ResolveNestedFactors"/> for editing: expresses each unit through the largest smaller unit
    /// that divides it exactly (كرتون 100 with باكت 20 → كرتون = 5 باكت), otherwise directly in حبة.
    /// </summary>
    public static IReadOnlyList<NestedUnitDefinition> ToNestedDefinitions(IEnumerable<(string UnitNameAr, int FactorToBase)> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        var all = units.ToList();
        var root = BaseDisplayName(all);
        var list = all
            .Select(u => (Name: u.UnitNameAr?.Trim() ?? "", Factor: u.FactorToBase))
            .Where(u => u.Name.Length > 0 && u.Name != BaseUnitNameAr && u.Name != root)
            .ToList();
        foreach (var (_, factor) in list)
            ValidateFactor(factor);

        return list.Select(unit =>
        {
            var container = list
                .Where(other => other.Name != unit.Name && other.Factor > 1 && other.Factor < unit.Factor && unit.Factor % other.Factor == 0)
                .OrderByDescending(other => other.Factor)
                .Select(other => (Found: true, other.Name, other.Factor))
                .FirstOrDefault();
            return container.Found
                ? new NestedUnitDefinition(unit.Name, unit.Factor / container.Factor, container.Name)
                : new NestedUnitDefinition(unit.Name, unit.Factor, root);
        }).ToList();
    }
}

/// <summary>One part of a composite quantity, e.g. 3 باكت (factor 20).</summary>
public sealed record PackagingBreakdownPart(string UnitNameAr, int FactorToBase, int Quantity);

/// <summary>A unit defined by what it contains, e.g. كرتون = 5 × باكت. An empty container means حبة.</summary>
public sealed record NestedUnitDefinition(string UnitNameAr, int Count, string? ContainsUnitNameAr);
