namespace Pharmacy.Core.Accounting;

public static class JournalValidator
{
    public const string UnbalancedMessage = "القيد غير متوازن. مجموع المدين يجب أن يساوي مجموع الدائن.";
    public const string LineSideMessage = "كل سطر يجب أن يكون مديناً أو دائناً فقط وبمبلغ أكبر من صفر.";
    public const string MinimumLinesMessage = "القيد يحتاج سطرين على الأقل.";
    public const string OverflowMessage = "مبالغ القيد تتجاوز الحد المسموح.";

    public static void Validate(IReadOnlyList<JournalLineDraft> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count < 2)
            throw new InvalidOperationException(MinimumLinesMessage);

        long debit = 0;
        long credit = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.AccountCode))
                throw new InvalidOperationException("رمز الحساب مطلوب لكل سطر.");
            if (line.DebitMinor < 0 || line.CreditMinor < 0)
                throw new InvalidOperationException(LineSideMessage);
            var debitSide = line.DebitMinor > 0;
            var creditSide = line.CreditMinor > 0;
            if (debitSide == creditSide)
                throw new InvalidOperationException(LineSideMessage);

            debit = Add(debit, line.DebitMinor);
            credit = Add(credit, line.CreditMinor);
        }

        if (debit != credit || debit <= 0)
            throw new InvalidOperationException(UnbalancedMessage);
    }

    public static long Add(long left, long right)
    {
        try { return checked(left + right); }
        catch (OverflowException) { throw new InvalidOperationException(OverflowMessage); }
    }

    public static long Multiply(long left, int right)
    {
        try { return checked(left * right); }
        catch (OverflowException) { throw new InvalidOperationException(OverflowMessage); }
    }
}
