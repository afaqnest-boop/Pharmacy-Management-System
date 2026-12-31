using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pharmacy.Core.Common;

/// <summary>
/// Formatting, normalization, and lookup helpers for permanent human-readable business IDs
/// (e.g. M-00001, C-00001, S-00001, E-00001, A-00001, CP-00001, SP-00001, IC-00001, RC-00001, ADJ-00001).
/// </summary>
public static partial class HumanIdRules
{
    public const string PrimaryDeviceCode = "D01";
    public const int MinDigits = 5;

    public const string MedicinePrefix = "M";
    public const string CustomerPrefix = "C";
    public const string SupplierPrefix = "S";
    public const string EmployeePrefix = "E";
    public const string FinancialAccountPrefix = "A";
    public const string CustomerPaymentPrefix = "CP";
    public const string SupplierPaymentPrefix = "SP";
    public const string InventoryCountPrefix = "IC";
    public const string CashReconciliationPrefix = "RC";
    public const string ManualStockAdjustmentPrefix = "ADJ";
    public const string SupplierCreditReceiptPrefix = "SR";

    public const string MedicineSequence = "EntityCode_M";
    public const string CustomerSequence = "EntityCode_C";
    public const string SupplierSequence = "EntityCode_S";
    public const string EmployeeSequence = "EntityCode_E";
    public const string FinancialAccountSequence = "EntityCode_A";
    public const string CustomerPaymentSequence = "EntityCode_CP";
    public const string SupplierPaymentSequence = "EntityCode_SP";
    public const string InventoryCountSequence = "EntityCode_IC";
    public const string CashReconciliationSequence = "EntityCode_RC";
    public const string ManualStockAdjustmentSequence = "EntityCode_ADJ";
    public const string SupplierCreditReceiptSequence = "EntityCode_SR";

    private static readonly HashSet<string> KnownPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        MedicinePrefix,
        CustomerPrefix,
        SupplierPrefix,
        EmployeePrefix,
        FinancialAccountPrefix,
        CustomerPaymentPrefix,
        SupplierPaymentPrefix,
        InventoryCountPrefix,
        CashReconciliationPrefix,
        ManualStockAdjustmentPrefix,
        SupplierCreditReceiptPrefix
    };

    /// <summary>
    /// Formats a permanent short ID with at least 5 digits and natural growth beyond 99,999.
    /// Primary/default device (<c>D01</c> or unset) produces <c>M-00001</c>; secondary paired devices
    /// produce device-qualified IDs such as <c>M-D02-00001</c> so offline terminals never collide.
    /// </summary>
    public static string Format(string prefix, long sequence, string? deviceCode = null)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            throw new ArgumentException("بادئة الرمز مطلوبة.", nameof(prefix));
        if (sequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "الرقم التسلسلي يجب أن يكون أكبر من الصفر.");

        var cleanPrefix = NormalizeAsciiToken(prefix);
        if (cleanPrefix.Length == 0)
            throw new ArgumentException("بادئة الرمز غير صالحة.", nameof(prefix));

        var digits = sequence.ToString($"D{MinDigits}", CultureInfo.InvariantCulture);
        var secondaryDevice = NormalizeSecondaryDevice(deviceCode);
        return secondaryDevice is null
            ? $"{cleanPrefix}-{digits}"
            : $"{cleanPrefix}-{secondaryDevice}-{digits}";
    }

    /// <summary>
    /// Returns null for the primary/default device (<c>D01</c> or empty), or the uppercase ASCII
    /// device token (e.g. <c>D02</c>) for secondary paired devices.
    /// </summary>
    public static string? NormalizeSecondaryDevice(string? deviceCode)
    {
        if (string.IsNullOrWhiteSpace(deviceCode))
            return null;

        var token = NormalizeAsciiToken(deviceCode);
        if (token.Length == 0 || string.Equals(token, PrimaryDeviceCode, StringComparison.OrdinalIgnoreCase))
            return null;

        return token;
    }

    /// <summary>
    /// Converts Eastern/Extended Arabic-Indic digits (٠-٩ / ۰-۹) to ASCII digits (0-9),
    /// strips invisible bidi control characters, normalizes dash variants when part of a code, and trims.
    /// </summary>
    public static string NormalizeSearchQuery(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch is '\u200E' or '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')
                continue;

            if (ch is >= '\u0660' and <= '\u0669')
            {
                sb.Append((char)('0' + (ch - '\u0660')));
            }
            else if (ch is >= '\u06F0' and <= '\u06F9')
            {
                sb.Append((char)('0' + (ch - '\u06F0')));
            }
            else if (ch is '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2212')
            {
                sb.Append('-');
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Attempts to canonicalize a user-entered short ID (e.g. <c>m-1</c>, <c>M-٠٠٠٠١</c>, <c>m-d02-12</c>)
    /// into its stored canonical form (<c>M-00001</c>, <c>M-D02-00012</c>).
    /// If <paramref name="expectedPrefix"/> is specified, only codes with that prefix match.
    /// </summary>
    public static bool TryCanonicalize(string? rawInput, out string canonical, string? expectedPrefix = null)
    {
        canonical = string.Empty;
        var normalized = NormalizeSearchQuery(rawInput);
        if (normalized.Length == 0)
            return false;

        var match = CodePattern().Match(normalized);
        if (!match.Success)
            return false;

        var prefix = match.Groups["prefix"].Value.ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(expectedPrefix))
        {
            if (!string.Equals(prefix, expectedPrefix.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        else if (!KnownPrefixes.Contains(prefix))
        {
            return false;
        }

        var numText = match.Groups["num"].Value;
        if (!long.TryParse(numText, NumberStyles.None, CultureInfo.InvariantCulture, out var seq) || seq <= 0)
            return false;

        var devGroup = match.Groups["dev"];
        var device = devGroup.Success ? devGroup.Value : null;
        canonical = Format(prefix, seq, device);
        return true;
    }

    /// <summary>
    /// Evaluates whether an entity's short code matches a user search query (supports partial match,
    /// case-insensitive prefix, Arabic-Indic digits, and shorthand numeric forms like <c>M-1</c> for <c>M-00001</c>).
    /// </summary>
    public static bool MatchesCode(string? entityCode, string? rawQuery, string? expectedPrefix = null)
    {
        if (string.IsNullOrWhiteSpace(entityCode))
            return false;

        var normalized = NormalizeSearchQuery(rawQuery);
        if (normalized.Length == 0)
            return false;

        if (entityCode.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            return true;

        return TryCanonicalize(normalized, out var canonical, expectedPrefix)
               && string.Equals(entityCode, canonical, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Formats Name + optional Code in parentheses, e.g. <c>أحمد صالح (C-00001)</c>.</summary>
    public static string FormatNameWithCode(string? name, string? code, string fallback = "—")
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var cleanCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        if (cleanName is null && cleanCode is null)
            return fallback;
        if (cleanName is null)
            return cleanCode!;
        if (cleanCode is null)
            return cleanName;
        return $"{cleanName} ({cleanCode})";
    }

    private static string NormalizeAsciiToken(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsAsciiLetterOrDigit(ch))
                sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"^(?<prefix>[A-Za-z]{1,4})-(?:(?<dev>[A-Za-z0-9]{2,8})-)?(?<num>\d{1,12})$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
