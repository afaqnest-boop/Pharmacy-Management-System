namespace Pharmacy.Core.Medicines;

/// <summary>
/// Pure medicine-catalog rules reusable by desktop and future Web API.
/// Registration never creates stock, purchases, or supplier balances.
/// </summary>
public static class MedicineRegistrationRules
{
    public static void ValidateForRegistration(
        string arabicName,
        long salePriceMinor,
        long purchasePriceMinor,
        int reorderLevel,
        string? barcode)
    {
        if (string.IsNullOrWhiteSpace(arabicName))
            throw new ArgumentException("يرجى إدخال اسم الدواء.");
        if (salePriceMinor < 0)
            throw new ArgumentException("سعر البيع يجب ألا يكون سالباً.");
        if (purchasePriceMinor < 0)
            throw new ArgumentException("سعر الشراء يجب ألا يكون سالباً.");
        if (reorderLevel < 0)
            throw new ArgumentException("حد إعادة الطلب يجب ألا يكون سالباً.");
        if (barcode is not null && string.IsNullOrWhiteSpace(barcode))
            throw new ArgumentException("الباركود غير صالح.");
    }

    public static string NormalizeBarcode(string? barcode) =>
        string.IsNullOrWhiteSpace(barcode) ? string.Empty : barcode.Trim();

    public static string DuplicateBarcodeMessage(string barcode) =>
        $"الباركود '{barcode}' مسجّل مسبقاً لدواء آخر. يرجى استخدام باركود مختلف أو ترك الحقل فارغاً.";
}
