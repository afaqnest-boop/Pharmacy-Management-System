using System.Text;

namespace Pharmacy.Core.Search;

/// <summary>
/// One spelling for text that people write in several ways. The same table drives the C# side (what the user typed)
/// and the SQL side (what the index triggers store), so the two cannot disagree.
/// Changing it needs a new migration that rebuilds the triggers and the stored text.
/// </summary>
public static class SearchText
{
    /// <summary>Between the indexed fields of one record while it is normalized; becomes " | ".</summary>
    private const char FieldBreak = '\u001F';
    public const int MaxLength = 80;
    private const int MaxTerms = 6;

    private static readonly (string From, string To)[] Map = BuildMap();

    private static (string, string)[] BuildMap()
    {
        var map = new List<(string, string)>();
        void Each(string chars, string to)
        {
            foreach (var c in chars)
                map.Add((c.ToString(), to));
        }

        for (var digit = 0; digit < 10; digit++)
        {
            Each(((char)('\u0660' + digit)).ToString(), digit.ToString());
            Each(((char)('\u06F0' + digit)).ToString(), digit.ToString());
        }
        Each("أإآٱ", "ا");
        Each("ىیئ", "ي");
        Each("ؤ", "و");
        Each("ة", "ه");
        Each("ک", "ك");
        // Hamza, tatweel, diacritics, direction marks and the phone plus sign carry no meaning for a search.
        Each("ءـ\u064B\u064C\u064D\u064E\u064F\u0650\u0651\u0652\u0670\u200E\u200F\u202A\u202C+", "");
        Each("-/\\_.,،;؛:()[]\"'|*#—–·«»\t\r\n", " ");
        map.Add(("  ", " "));
        map.Add(("  ", " "));
        map.Add(("  ", " "));
        map.Add(("عبد ال", "عبدال"));
        map.Add((FieldBreak.ToString(), " | "));
        map.Add(("  ", " "));
        return [.. map];
    }

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var result = new StringBuilder(text.ToLowerInvariant());
        foreach (var (from, to) in Map)
            result.Replace(from, to);
        return result.ToString().Trim();
    }

    /// <summary>Stored form of a record's fields: <c>| first | second |</c>, each normalized.</summary>
    public static string Document(params string?[] fields) =>
        " | " + string.Join(" | ", fields.Select(Normalize)) + " | ";

    /// <summary>SQL that produces the stored form from column expressions.</summary>
    public static string SqlDocument(IEnumerable<string> fields)
    {
        var sql = "lower(char(31) || " + string.Join(" || char(31) || ", fields.Select(f => $"COALESCE({f}, '')")) + " || char(31))";
        foreach (var (from, to) in Map)
            sql = $"replace({sql}, {Literal(from)}, {Literal(to)})";
        return sql;
    }

    private static string Literal(string text) =>
        text.Any(char.IsControl) ? $"char({string.Join(", ", text.Select(c => (int)c))})" : "'" + text.Replace("'", "''") + "'";

    /// <summary>The words of a query; empty when it is too short to mean anything.</summary>
    public static IReadOnlyList<string> Terms(string? query)
    {
        var text = Normalize(query is null ? null : string.Concat(query.Select(c => char.IsControl(c) ? ' ' : c)));
        if (text.Length > MaxLength)
            text = text[..MaxLength].Trim();
        if (text.Length == 0 || (text.Length == 1 && !char.IsDigit(text[0])))
            return [];
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().Take(MaxTerms).ToArray();
    }

    /// <summary>
    /// Full-text conditions from the closest match to the loosest: a whole field, the start of a field, the start of
    /// words, then anywhere inside a word. A trigram index answers all of them because every word follows a space.
    /// </summary>
    public static IReadOnlyList<string> MatchTiers(string? query)
    {
        var terms = Terms(query);
        if (terms.Count == 0)
            return [];
        var whole = string.Join(' ', terms);
        var starts = string.Join(" AND ", terms.Select(t => Quote(StartOfWord(t))));
        var inside = string.Join(" AND ", terms.Select(t => Quote(Inside(t))));
        return new[] { Quote($"| {whole} |"), Quote($"| {whole}"), starts, inside }.Distinct().ToArray();
    }

    // A single character has only one trigram that starts a word: the character as a whole word.
    private static string StartOfWord(string term) => term.Length == 1 ? $" {term} " : " " + term;

    private static string Inside(string term)
    {
        // "البنادول" should also find "بنادول".
        if (term.Length >= 5 && term.StartsWith("ال", StringComparison.Ordinal))
            term = term[2..];
        return term.Length < 3 ? StartOfWord(term) : term;
    }

    private static string Quote(string phrase) => "\"" + phrase + "\"";

    /// <summary>Same tiers for a short list held in memory; null when it does not match.</summary>
    public static int? MatchTier(string? query, string document)
    {
        var terms = Terms(query);
        if (terms.Count == 0)
            return null;
        var whole = string.Join(' ', terms);
        if (document.Contains($"| {whole} |", StringComparison.Ordinal)) return 0;
        if (document.Contains($"| {whole}", StringComparison.Ordinal)) return 1;
        if (terms.All(t => document.Contains(StartOfWord(t), StringComparison.Ordinal))) return 2;
        return terms.All(t => document.Contains(Inside(t), StringComparison.Ordinal)) ? 3 : null;
    }
}
