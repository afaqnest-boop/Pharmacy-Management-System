using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Pharmacy.Core.Common;

/// <summary>A currency the pharmacy can show its amounts in. The symbol identifies it; amounts are never converted.</summary>
public sealed record CurrencyOption(string Name, string Symbol)
{
    public override string ToString() => $"{Name} ({Symbol})";
}

/// <summary>Built-in currencies plus the ones the administrator adds, kept as short JSON in one AppSettings value.</summary>
public static class CurrencyCatalog
{
    public const int MaxNameLength = 30;
    public const int MaxSymbolLength = 8;

    public static readonly IReadOnlyList<CurrencyOption> Defaults =
    [
        new("ريال يمني", Money.DefaultSymbol),
        new("دولار أمريكي", "$"),
        new("ريال سعودي", "ر.س")
    ];

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool IsDefault(string? symbol) => Defaults.Any(c => Same(c.Symbol, symbol));

    public static bool Same(string? a, string? b) =>
        string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Trims, joins repeated spaces and drops invisible direction and control characters.</summary>
    public static string Clean(string? text)
    {
        var clean = new StringBuilder();
        foreach (var c in text ?? "")
        {
            if (char.IsWhiteSpace(c))
            {
                if (clean.Length > 0 && clean[^1] != ' ')
                    clean.Append(' ');
            }
            else if (!char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            {
                clean.Append(c);
            }
        }
        return clean.ToString().TrimEnd();
    }

    /// <summary>Everything the user can pick, always including the active symbol even if it was typed before the list existed.</summary>
    public static IReadOnlyList<CurrencyOption> All(IEnumerable<CurrencyOption> customs, string? activeSymbol = null)
    {
        var all = Defaults.Concat(customs).ToList();
        var active = Clean(activeSymbol);
        if (active.Length > 0 && !all.Any(c => Same(c.Symbol, active)))
            all.Add(new CurrencyOption(active, active));
        return all;
    }

    /// <summary>Validates a new custom currency against the built-in and existing ones.</summary>
    public static bool TryCreate(
        IEnumerable<CurrencyOption> customs, string? name, string? symbol,
        [NotNullWhen(true)] out CurrencyOption? currency, out string error)
    {
        currency = null;
        var (cleanName, cleanSymbol) = (Clean(name), Clean(symbol));
        var existing = Defaults.Concat(customs).ToList();
        error = "";
        if (cleanName.Length == 0)
            error = "اسم العملة مطلوب.";
        else if (cleanName.Length > MaxNameLength)
            error = $"اسم العملة طويل. الحد {MaxNameLength} حرفاً.";
        else if (cleanSymbol.Length == 0)
            error = "رمز العملة مطلوب.";
        else if (cleanSymbol.Length > MaxSymbolLength)
            error = $"رمز العملة طويل. الحد {MaxSymbolLength} أحرف.";
        else if (cleanSymbol.Any(char.IsDigit) || !cleanSymbol.Any(c => char.IsLetter(c) || char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol))
            error = "رمز العملة يجب أن يكون حروفاً أو علامة عملة، دون أرقام.";
        else if (existing.FirstOrDefault(c => SymbolKey(c.Symbol) == SymbolKey(cleanSymbol)) is { } sameSymbol)
            error = $"الرمز «{cleanSymbol}» مستخدم للعملة «{sameSymbol.Name}».";
        else if (existing.Any(c => Same(c.Name, cleanName)))
            error = $"توجد عملة باسم «{cleanName}».";
        if (error.Length > 0)
            return false;
        currency = new CurrencyOption(cleanName, cleanSymbol);
        return true;
    }

    /// <summary>The list without <paramref name="symbol"/>; refuses built-in currencies and the active one.</summary>
    public static bool TryRemove(
        IReadOnlyList<CurrencyOption> customs, string? symbol, string? activeSymbol,
        out IReadOnlyList<CurrencyOption> remaining, out string error)
    {
        remaining = customs;
        error = IsDefault(symbol) ? "العملات الأساسية لا تُحذف."
            : Same(symbol, activeSymbol) ? "هذه العملة مستخدمة حالياً. اختر عملة أخرى واحفظ الإعدادات أولاً، ثم احذفها."
            : !customs.Any(c => Same(c.Symbol, symbol)) ? "العملة غير موجودة في القائمة."
            : "";
        if (error.Length > 0)
            return false;
        remaining = customs.Where(c => !Same(c.Symbol, symbol)).ToList();
        return true;
    }

    /// <summary>Keeps only valid, distinct custom currencies, in order.</summary>
    public static IReadOnlyList<CurrencyOption> Normalize(IEnumerable<CurrencyOption?>? customs)
    {
        var kept = new List<CurrencyOption>();
        foreach (var item in customs ?? [])
        {
            if (item is not null && TryCreate(kept, item.Name, item.Symbol, out var valid, out _))
                kept.Add(valid);
        }
        return kept;
    }

    public static string Serialize(IEnumerable<CurrencyOption> customs) =>
        JsonSerializer.Serialize(Normalize(customs), Json);

    /// <summary>Reads the stored list; damaged text counts as no custom currencies.</summary>
    public static IReadOnlyList<CurrencyOption> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return Normalize(JsonSerializer.Deserialize<List<CurrencyOption?>>(json, Json));
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // "ر.ي" and "ري" would look like two currencies while meaning one.
    private static string SymbolKey(string symbol) =>
        symbol.Replace(".", "").Replace(" ", "").ToUpperInvariant();
}
