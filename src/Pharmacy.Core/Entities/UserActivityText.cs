using System.Globalization;
using Pharmacy.Core.Common;

namespace Pharmacy.Core.Entities;

/// <summary>Arabic names of every <see cref="UserActivityActions"/> code, shared by the screen, its filter and the search.</summary>
public static class UserActivityLabels
{
    public const string Unknown = "عملية أخرى";

    /// <summary>Filter order: sessions, sales, stock, purchases, parties, cash, accounts, administration.</summary>
    public static readonly IReadOnlyList<(string Action, string Label)> All =
    [
        (UserActivityActions.Login, "تسجيل الدخول"),
        (UserActivityActions.LoginFailed, "محاولة دخول فاشلة"),
        (UserActivityActions.Logout, "تسجيل الخروج"),
        (UserActivityActions.SaleCompleted, "إتمام بيع"),
        (UserActivityActions.SaleVoided, "إلغاء فاتورة"),
        (UserActivityActions.SaleReturnRecorded, "تسجيل مرتجع"),
        (UserActivityActions.QuickSaleReturnRecorded, "تسجيل مرتجع سريع"),
        (UserActivityActions.ReceiptReprinted, "إعادة طباعة فاتورة"),
        (UserActivityActions.MedicineSaved, "حفظ دواء"),
        (UserActivityActions.MedicineDeleted, "حذف دواء"),
        (UserActivityActions.MedicinePriceChangedByPurchase, "تغيّر سعر دواء عبر الشراء"),
        (UserActivityActions.MedicineUnitsUpdated, "تعديل وحدات التعبئة"),
        (UserActivityActions.StockAdjusted, "تعديل كمية المخزون"),
        (UserActivityActions.CountStarted, "بدء جرد"),
        (UserActivityActions.CountAccepted, "تسجيل عدّ في الجرد"),
        (UserActivityActions.CountLineCleared, "مسح عدّ سطر جرد"),
        (UserActivityActions.CountCompleted, "إتمام جرد"),
        (UserActivityActions.CountCancelled, "إلغاء جرد"),
        (UserActivityActions.SaleShortageSettled, "تسوية نقص بيع"),
        (UserActivityActions.PurchaseReceived, "استلام مشتريات"),
        (UserActivityActions.PurchaseReturnRecorded, "تسجيل مرتجع مشتريات"),
        (UserActivityActions.SupplierPaymentRecorded, "دفعة لمورد"),
        (UserActivityActions.SupplierCreditReceived, "استلام رصيد من مورد"),
        (UserActivityActions.SupplierCreated, "إضافة مورد"),
        (UserActivityActions.SupplierUpdated, "تعديل مورد"),
        (UserActivityActions.SupplierDeleted, "حذف مورد"),
        (UserActivityActions.SupplierOpeningBalanceRecorded, "تسجيل رصيد افتتاحي لمورد"),
        (UserActivityActions.CustomerPaymentRecorded, "تحصيل دفعة من العميل"),
        (UserActivityActions.CustomerCreated, "إضافة عميل"),
        (UserActivityActions.CustomerUpdated, "تعديل عميل"),
        (UserActivityActions.CustomerDeleted, "حذف عميل"),
        (UserActivityActions.CustomerOpeningDebtRecorded, "تسجيل دين افتتاحي لعميل"),
        (UserActivityActions.CashboxOpened, "افتتاح الصندوق"),
        (UserActivityActions.CashReceiptRecorded, "سند قبض"),
        (UserActivityActions.CashPaymentRecorded, "سند صرف"),
        (UserActivityActions.CashTransferRecorded, "سند تحويل"),
        (UserActivityActions.CashVoucherReversed, "عكس سند"),
        (UserActivityActions.CashCountRecorded, "عدّ نقدية الصندوق"),
        (UserActivityActions.CashReconciliationApproved, "اعتماد تسوية الصندوق"),
        (UserActivityActions.DayClosed, "إقفال اليوم"),
        (UserActivityActions.CashierBoxSaved, "إعداد صناديق الكاشير"),
        (UserActivityActions.CashierActivationChanged, "تفعيل أو إيقاف الورديات"),
        (UserActivityActions.CashierFloatMoved, "عهدة كاشير"),
        (UserActivityActions.ShiftOpened, "فتح وردية"),
        (UserActivityActions.ShiftClosed, "إغلاق وردية"),
        (UserActivityActions.HandoverSubmitted, "إرسال سند تسليم"),
        (UserActivityActions.HandoverReturned, "إعادة سند تسليم"),
        (UserActivityActions.HandoverApproved, "اعتماد سند تسليم"),
        (UserActivityActions.FinancialAccountCreated, "إضافة حساب مالي"),
        (UserActivityActions.FinancialAccountUpdated, "تعديل حساب مالي"),
        (UserActivityActions.FinancialAccountDeactivated, "إيقاف حساب مالي"),
        (UserActivityActions.FinancialAccountActivated, "تفعيل حساب مالي"),
        (UserActivityActions.FinancialTransferRecorded, "تحويل بين الحسابات"),
        (UserActivityActions.FinancialTransferReversed, "عكس تحويل بين الحسابات"),
        (UserActivityActions.UserCreated, "إضافة مستخدم"),
        (UserActivityActions.UserUpdated, "تعديل مستخدم"),
        (UserActivityActions.PasswordChanged, "تغيير كلمة المرور"),
        (UserActivityActions.UserActivated, "تفعيل مستخدم"),
        (UserActivityActions.UserDeactivated, "تعطيل مستخدم"),
        (UserActivityActions.SettingsUpdated, "حفظ الإعدادات"),
        (UserActivityActions.CloudPairingApplied, "تطبيق رمز الربط السحابي"),
        (UserActivityActions.BackupCreated, "إنشاء نسخة احتياطية"),
        (UserActivityActions.BackupRestored, "استعادة نسخة احتياطية"),
        (UserActivityActions.DataExported, "تصدير بيانات")
    ];

    private static readonly Dictionary<string, string> Map =
        All.ToDictionary(x => x.Action, x => x.Label, StringComparer.Ordinal);

    public static string Label(string? action) =>
        action is not null && Map.TryGetValue(action, out var label) ? label : Unknown;

    /// <summary>Codes whose Arabic name contains the text, so searching "حذف" also finds deletions.</summary>
    public static IReadOnlyList<string> ActionsMatching(string text) =>
        All.Where(x => x.Label.Contains(text, StringComparison.OrdinalIgnoreCase)).Select(x => x.Action).ToList();
}

/// <summary>Collects "what changed" for one activity entry as readable Arabic text.</summary>
public sealed class ActivityChanges
{
    public const string NoChange = "دون تغيير في البيانات";
    private readonly List<string> _parts = [];

    public bool Any => _parts.Count > 0;

    /// <summary>Amount with the currency in use when the entry was written; the stored text never changes later.</summary>
    public static string Amount(long minor, string? currencySymbol) => Money.FormatPlain(minor, currencySymbol);

    public ActivityChanges Add(string text)
    {
        _parts.Add(text);
        return this;
    }

    public ActivityChanges Text(string label, string? before, string? after)
    {
        var (old, now) = (Clean(before), Clean(after));
        if (!string.Equals(old, now, StringComparison.Ordinal))
            _parts.Add($"{label}: من {Show(old)} إلى {Show(now)}");
        return this;
    }

    public ActivityChanges Price(string label, long before, long after, string? currencySymbol)
    {
        if (before != after)
            _parts.Add($"{label}: من {Amount(before, currencySymbol)} إلى {Amount(after, currencySymbol)}");
        return this;
    }

    /// <summary>Says that a field changed without copying its content (secrets, long text).</summary>
    public ActivityChanges Touched(string label, string? before, string? after)
    {
        if (!string.Equals(Clean(before), Clean(after), StringComparison.Ordinal))
            _parts.Add($"تغيير {label}");
        return this;
    }

    public string Describe(string subject) =>
        $"{subject} — {(Any ? string.Join("، ", _parts) : NoChange)}";

    public override string ToString() => Any ? string.Join("، ", _parts) : NoChange;

    private static string Clean(string? value) => value?.Trim() ?? "";
    private static string Show(string value) => value.Length == 0 ? "فارغ" : $"«{value}»";
}
