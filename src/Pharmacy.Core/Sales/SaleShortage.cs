using System.Globalization;

namespace Pharmacy.Core.Sales;

/// <summary>
/// Quantity that was sold and taken off the shelf while the book stock did not cover it.
/// Batch balances never go negative; what is missing stays here until someone settles it.
/// </summary>
public sealed class SaleShortage
{
    public string Id { get; set; } = string.Empty;
    public string SaleId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string SaleDateUtc { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineCode { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    /// <summary>Base units still waiting for a batch.</summary>
    public int OpenQuantity { get; set; }
    public long EstimatedUnitCostMinor { get; set; }
    public string CashierUserId { get; set; } = string.Empty;
    public string CashierFullName { get; set; } = string.Empty;
}

/// <summary>A batch the missing quantity can be taken from.</summary>
public sealed class SaleShortageBatch
{
    public string Id { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty;
    public int QuantityRemaining { get; set; }
}

public sealed class SaleShortageSettleRequest
{
    public string ShortageId { get; set; } = string.Empty;
    public string BatchId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    /// <summary>Units the user agreed to add to the batch because its book balance is too low.</summary>
    public int CorrectionQuantity { get; set; }
    /// <summary>Required with a correction.</summary>
    public string? Reason { get; set; }
    public string ActingUserId { get; set; } = string.Empty;
}

public static class SaleShortageRules
{
    public const string MaxQuantitySettingKey = "MaxSaleShortageQty";
    public const int DefaultMaxQuantity = 100;
    public const int MaxQuantityLimit = 10000;

    public const string NotFoundMessage = "هذا النقص غير موجود أو سُوّي من قبل.";
    public const string OwnSaleMessage = "لا يمكنك تسوية نقص من فاتورة بعتها بنفسك. اطلب ذلك من المدير أو من زميل لديه الصلاحية.";
    public const string QuantityMessage = "الكمية يجب أن تكون بين 1 والكمية الناقصة.";
    public const string BatchMessage = "اختر تشغيلة لهذا الدواء كانت صالحة يوم البيع.";
    public const string ReasonRequiredMessage = "اكتب سبب تصحيح الرصيد.";
    public const string StockChangedMessage = "تغيّر رصيد التشغيلة. راجع الكميات ثم أعد التسوية.";
    public const string PartialAfterReturnMessage = "سُجل مرتجع على هذه الفاتورة، لذلك تُسوّى الكمية الناقصة كاملة من تشغيلة واحدة.";

    /// <summary>Zero is a valid choice: it forbids selling more than the book stock.</summary>
    public static int NormalizeMaxQuantity(int quantity) => Math.Clamp(quantity, 0, MaxQuantityLimit);

    public static int ParseMaxQuantity(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity)
            ? NormalizeMaxQuantity(quantity)
            : DefaultMaxQuantity;

    /// <summary>
    /// Why the sale must stop, or null when it may go through. The cashier reads the message, so it never says what is in stock.
    /// Expired units on the books mean the extra units on the shelf are probably the expired ones.
    /// </summary>
    public static string? Rejection(string medicineName, int requested, int shortage, int expiredQuantity, int maxQuantity)
    {
        if (shortage <= 0)
            return null;
        if (expiredQuantity > 0 || maxQuantity <= 0)
            return $"الكمية القابلة للبيع من '{medicineName}' غير كافية في المخزون غير منتهي الصلاحية. المطلوب: {requested} حبة.";
        return shortage > maxQuantity
            ? $"الكمية المطلوبة من '{medicineName}' كبيرة ({requested} حبة). تأكد منها أو راجع المدير."
            : null;
    }

    public static int CorrectionNeeded(int quantity, int batchRemaining) => Math.Max(0, quantity - Math.Max(0, batchRemaining));
}
