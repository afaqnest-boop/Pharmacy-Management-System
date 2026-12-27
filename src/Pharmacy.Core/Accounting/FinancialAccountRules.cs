using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;

namespace Pharmacy.Core.Accounting;

/// <summary>
/// Validation, code allocation and deactivation rules for financial accounts.
/// Balances are never stored here; callers pass the ledger balance in.
/// </summary>
public static class FinancialAccountRules
{
    public const int MaxNameLength = 100;
    public const int MaxDetailLength = 100;
    public const int MaxNotesLength = 500;

    public const string NameRequiredMessage = "أدخل اسم الحساب.";
    public const string InvalidKindMessage = "نوع الحساب غير صالح.";
    public const string NegativeOpeningMessage = "الرصيد الافتتاحي السالب غير مسموح لهذا الحساب. فعّل «السماح برصيد سالب» أولاً إذا كان ذلك مقصوداً.";
    public const string ConcurrencyMessage = "تم تعديل الحساب من مستخدم آخر. أعد تحميل القائمة ثم حاول مجدداً.";
    public const string NotFoundMessage = "الحساب المالي غير موجود.";
    public const string OpeningNotPostedMessage = "تعذر ترحيل القيد الافتتاحي في دفتر اليومية (المحاسبة غير مفعّلة). لم يُنشأ الحساب.";
    public const string DuplicateNameMessage = "يوجد حساب مالي نشط بنفس الاسم.";
    public const string ExtraCashAccountMessage = "الصندوق الرئيسي هو الحساب النقدي الوحيد بالعملة الأساسية. الصندوق الإضافي يكون بعملة أجنبية فقط.";

    public static IReadOnlyList<string> Kinds { get; } =
    [
        FinancialAccountKinds.Cash,
        FinancialAccountKinds.Bank,
        FinancialAccountKinds.Card,
        FinancialAccountKinds.Wallet,
        FinancialAccountKinds.Other
    ];

    /// <summary>A foreign account can also be a cashbox of its own.</summary>
    public static IReadOnlyList<string> ForeignCreatableKinds { get; } =
        [FinancialAccountKinds.Cash, .. new[] { FinancialAccountKinds.Bank, FinancialAccountKinds.Wallet, FinancialAccountKinds.Other }];

    /// <summary>Kinds offered when creating a new account. Cash stays reserved for the shared cashbox.</summary>
    public static IReadOnlyList<string> CreatableKinds { get; } =
    [
        FinancialAccountKinds.Bank,
        FinancialAccountKinds.Card,
        FinancialAccountKinds.Wallet,
        FinancialAccountKinds.Other
    ];

    public static bool IsValidKind(string? kind) => kind is not null && Kinds.Contains(kind);

    /// <summary>Bank name / account number only describe bank accounts and e-wallets.</summary>
    public static bool SupportsBankDetails(string? kind) =>
        kind is FinancialAccountKinds.Bank or FinancialAccountKinds.Wallet;

    public static void NormalizeAndValidate(FinancialAccountCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsValidKind(request.Kind))
            throw new ArgumentException(InvalidKindMessage);
        request.NameAr = ValidateName(request.NameAr);
        (request.BankName, request.AccountNumber) = NormalizeBankDetails(request.Kind, request.BankName, request.AccountNumber);
        request.Notes = NormalizeNotes(request.Notes);
        request.CurrencyCode = CurrencyCatalog.Clean(request.CurrencyCode) is { Length: > 0 } symbol ? symbol : null;
        if (request.CurrencyCode is not null)
        {
            if (!ForeignCreatableKinds.Contains(request.Kind))
                throw new ArgumentException("هذا النوع غير متاح لحساب بعملة أجنبية.");
            if (request.AllowNegativeBalance || request.OpeningBalanceMinor < 0)
                throw new ArgumentException("لا يُسمح برصيد سالب في حساب بعملة أجنبية.");
            if (request.OpeningBalanceMinor > 0)
                request.ExchangeRate = ExchangeRules.ValidateRate(request.ExchangeRate);
        }
        ValidateOpening(request.OpeningBalanceMinor, request.AllowNegativeBalance);
        if (string.IsNullOrWhiteSpace(request.ClientRequestId))
            throw new ArgumentException("معرف الطلب مفقود.");
        request.ClientRequestId = request.ClientRequestId.Trim();
    }

    public static void NormalizeAndValidate(FinancialAccountUpdateRequest request, string kind)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.NameAr = ValidateName(request.NameAr);
        (request.BankName, request.AccountNumber) = NormalizeBankDetails(kind, request.BankName, request.AccountNumber);
        request.Notes = NormalizeNotes(request.Notes);
    }

    public static void ValidateOpening(long openingMinor, bool allowNegative)
    {
        if (openingMinor < 0 && !allowNegative)
            throw new ArgumentException(NegativeOpeningMessage);
    }

    /// <summary>
    /// Device-scoped ledger code: "115k-DEVICEID-nnn". The full device GUID keeps two offline
    /// devices from ever generating the same code; the 115k prefix keeps it in the 11xx asset group.
    /// </summary>
    public static string ComposeAccountCode(string kind, string deviceId, long sequence)
    {
        var token = new string((deviceId ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        if (token.Length == 0)
            throw new InvalidOperationException("معرف الجهاز غير متاح لتوليد رمز الحساب.");
        if (sequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(sequence));
        return $"{CodePrefix(kind)}-{token}-{sequence:D3}";
    }

    public static string CodePrefix(string kind) => kind switch
    {
        FinancialAccountKinds.Cash => "1151",
        FinancialAccountKinds.Bank => "1152",
        FinancialAccountKinds.Card => "1153",
        FinancialAccountKinds.Wallet => "1154",
        _ => "1159"
    };

    /// <summary>Short form for screens; the full code stays the ledger identity.</summary>
    public static string DisplayCode(string code)
    {
        var parts = code.Split('-');
        if (parts.Length != 3 || parts[1].Length <= 6)
            return code;
        return $"{parts[0]}-{parts[1][..6]}-{parts[2]}";
    }

    /// <summary>Returns null when the account may be deactivated, otherwise the Arabic reason.</summary>
    public static string? DeactivationBlockReason(FinancialAccount account, string? currencySymbol = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.IsSystem)
            return "لا يمكن إيقاف حسابات النظام الأساسية (الصندوق، البنك، البطاقات، الطرق الأخرى) لأن ترحيل المبيعات والمشتريات يعتمد عليها.";
        if (!account.IsActive)
            return "الحساب موقوف مسبقاً.";
        if (!string.IsNullOrWhiteSpace(account.DefaultPaymentMethod))
            return $"الحساب هو الحساب الافتراضي لطريقة الدفع «{SalePaymentRules.DescribePaymentMethod(account.DefaultPaymentMethod)}». لا يمكن إيقافه.";
        if (account.IsLinkedToCashbox)
            return "الحساب مرتبط بصندوق. لا يمكن إيقافه.";
        if (account.NativeBalanceMinor != 0 || account.BalanceMinor != 0)
            return $"رصيد الحساب في دفتر اليومية {Money.Format(account.NativeBalanceMinor, account.CurrencyCode ?? currencySymbol)} وليس صفراً. يجب أن يكون الرصيد صفراً قبل الإيقاف.";
        return null;
    }

    /// <summary>Human-readable opening entry; <c>Valid</c> is false when the amount is not allowed.</summary>
    public static (bool Valid, string Text) DescribeOpeningEntry(string accountName, long openingMinor, bool allowNegative, string? currencySymbol = null)
    {
        var name = string.IsNullOrWhiteSpace(accountName) ? "الحساب الجديد" : accountName.Trim();
        if (openingMinor == 0)
            return (true, "لا يُنشأ قيد افتتاحي — الرصيد الافتتاحي صفر.");
        if (openingMinor < 0 && !allowNegative)
            return (false, NegativeOpeningMessage);

        var amount = Money.Format(Math.Abs(openingMinor), currencySymbol);
        const string equity = "أرصدة افتتاحية (" + AccountCodes.OpeningEquity + ")";
        return openingMinor > 0
            ? (true, $"مدين: {name} {amount}\nدائن: {equity} {amount}")
            : (true, $"مدين: {equity} {amount}\nدائن: {name} {amount}");
    }

    private static string ValidateName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException(NameRequiredMessage);
        if (trimmed.Length > MaxNameLength)
            throw new ArgumentException($"اسم الحساب أطول من {MaxNameLength} حرفاً.");
        return trimmed;
    }

    private static (string? BankName, string? AccountNumber) NormalizeBankDetails(string kind, string? bankName, string? accountNumber)
    {
        if (!SupportsBankDetails(kind))
            return (null, null);
        var bank = Optional(bankName, "اسم البنك");
        var number = Optional(accountNumber, "رقم الحساب");
        return (bank, number);
    }

    private static string? NormalizeNotes(string? notes)
    {
        var trimmed = notes?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > MaxNotesLength)
            throw new ArgumentException($"الملاحظات أطول من {MaxNotesLength} حرفاً.");
        return trimmed;
    }

    private static string? Optional(string? value, string caption)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > MaxDetailLength)
            throw new ArgumentException($"{caption} أطول من {MaxDetailLength} حرفاً.");
        return trimmed;
    }
}
