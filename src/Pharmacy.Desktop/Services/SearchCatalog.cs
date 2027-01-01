using Pharmacy.Core.Entities;
using Pharmacy.Core.Search;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;

namespace Pharmacy.Desktop.Services;

/// <summary>Screens, tabs and reports that global search can open by name. Titles come from the screens themselves.</summary>
public static class SearchCatalog
{
    public static readonly IReadOnlyList<SearchDestination> All = Build();

    public static SearchDestination? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    // Only words people use that the title does not contain.
    private static string Keywords(string screen) => screen switch
    {
        AppNavKeys.Dashboard => "الرئيسية،dashboard",
        AppNavKeys.Pos => "كاشير،فاتورة بيع جديدة،pos",
        AppNavKeys.SalesLog => "فواتير البيع،sales",
        AppNavKeys.QuickReturn => "إرجاع،return",
        AppNavKeys.ReturnsLog => "مردودات،returns",
        AppNavKeys.Customers => "زبائن،customers",
        AppNavKeys.DebtCollection => "سداد،مستحقات العملاء،debts",
        AppNavKeys.Cashbox => "الخزينة،سند قبض،سند صرف،cashbox",
        AppNavKeys.MyShift => "فتح وردية،إغلاق وردية،تسليم النقد،shift",
        AppNavKeys.CashierBoxes => "ورديات،سندات تسليم،عهدة،اعتماد،shifts",
        AppNavKeys.Inventory => "الأدوية،الأصناف،التشغيلات،الصلاحية،inventory،stock",
        AppNavKeys.InventoryCount => "تسوية المخزون،count",
        AppNavKeys.SaleShortages => "بيع بالسالب،نقص المخزون،shortage",
        AppNavKeys.InventoryReports => "تقارير الأدوية،رصيد المخزون،حركة الأصناف،stock reports",
        AppNavKeys.Purchases => "فواتير الشراء،توريد،purchases",
        AppNavKeys.PurchaseReturn => "مرتجع مشتريات",
        AppNavKeys.Suppliers => "شركات،suppliers",
        AppNavKeys.Reports => "reports",
        AppNavKeys.Accounting => "الحسابات،القيود،accounting",
        AppNavKeys.Users => "الموظفون،الصلاحيات،users",
        AppNavKeys.Settings => "settings",
        _ => ""
    };

    /// <summary>
    /// Operations that start without choosing a record first. Search opens their window and never saves anything itself.
    /// Deleting, cancelling, printing and exporting are left out on purpose.
    /// </summary>
    private static IEnumerable<SearchDestination> Actions()
    {
        static SearchDestination Do(string screen, PharmacyOperation operation, string title, string? button, string keywords, int section = -1, string? details = null) =>
            new(SearchKinds.Action, $"{screen}/{SearchKinds.Action}/{title}", title, details ?? "عملية في " + AppNavKeys.All.First(s => s.Key == screen).Title,
                screen, section, keywords, Operation: operation, Button: button);
        static SearchDestination Setting(string title, string keywords) =>
            Do(AppNavKeys.Settings, PharmacyOperation.SettingsWrite, title, null, keywords, 0, "إعداد في " + SettingsControl.TabTitles[0]);

        return
        [
            Do(AppNavKeys.Cashbox, PharmacyOperation.CashReceiptWrite, "سند قبض", "سند قبض", "قبض مبلغ،إيراد،استلام نقد"),
            Do(AppNavKeys.Cashbox, PharmacyOperation.CashPaymentWrite, "سند صرف", "سند صرف", "صرف مبلغ،مصروف،مصروفات"),
            Do(AppNavKeys.Cashbox, PharmacyOperation.CashVoucherReverse, "عكس سند", "عكس سند", "تصحيح سند"),
            Do(AppNavKeys.Cashbox, PharmacyOperation.CashCountWrite, "مطابقة النقد", "مطابقة النقد", "عد النقد،عد الصندوق"),
            Do(AppNavKeys.Cashbox, PharmacyOperation.CashCountWrite, "إقفال اليوم", "إقفال اليوم", "إغلاق اليوم،إقفال الصندوق"),
            Do(AppNavKeys.Cashbox, PharmacyOperation.CashboxOpen, "تهيئة الصندوق", "تهيئة الصندوق", "فتح الصندوق،رصيد افتتاحي"),

            Do(AppNavKeys.Accounting, PharmacyOperation.FinancialAccountsManage, "أسعار الصرف", "أسعار الصرف", "سعر الصرف،صرف عملة،دولار،ريال،عملات", AccountingControl.AccountsTab),
            Do(AppNavKeys.Accounting, PharmacyOperation.FinancialAccountsTransfer, "تحويل بين الحسابات", "تحويل بين الحسابات", "تحويل جديد،نقل رصيد", AccountingControl.AccountsTab),
            Do(AppNavKeys.Accounting, PharmacyOperation.FinancialAccountsManage, "حساب مالي جديد", "حساب جديد", "إضافة حساب،بنك،محفظة،صندوق جديد", AccountingControl.AccountsTab),

            Do(AppNavKeys.Inventory, PharmacyOperation.InventoryWrite, "دواء جديد", "+ دواء جديد", "إضافة دواء،صنف جديد"),
            Do(AppNavKeys.InventoryCount, PharmacyOperation.InventoryCountManage, "بدء جرد جديد", "بدء جرد جديد", "جلسة جرد جديدة"),
            Do(AppNavKeys.Customers, PharmacyOperation.CustomerWrite, "إضافة عميل", "إضافة عميل", "عميل جديد،زبون جديد"),
            Do(AppNavKeys.Customers, PharmacyOperation.CustomerWrite, "أعمار الديون والتحصيل", "أعمار الديون والتحصيل", "ديون العملاء"),
            Do(AppNavKeys.DebtCollection, PharmacyOperation.CustomerDebtCollect, "تحصيل دين", null, "تسجيل التحصيل،سداد عميل،دفعة عميل"),
            Do(AppNavKeys.Suppliers, PharmacyOperation.SupplierWrite, "إضافة مورد", "إضافة مورد", "مورد جديد،شركة جديدة"),
            Do(AppNavKeys.Purchases, PharmacyOperation.PurchaseReceive, "فاتورة مشتريات جديدة", null, "شراء جديد،توريد بضاعة", 0),

            Do(AppNavKeys.Users, PharmacyOperation.UserAdmin, "إضافة مستخدم", "+ إضافة مستخدم جديد", "مستخدم جديد،موظف جديد،حساب مستخدم"),
            Do(AppNavKeys.Settings, PharmacyOperation.SettingsWrite, "إنشاء نسخة احتياطية", null, "نسخ احتياطي،استعادة نسخة،backup", 2),
            Setting("اسم الصيدلية", "عنوان الصيدلية،هاتف الصيدلية"),
            Setting("العملة", "رمز العملة"),
            Setting("رسالة أسفل الفاتورة", "تذييل الفاتورة"),
            Setting("الطابعة", "حجم الورق،ورق الفاتورة"),
            Setting("تنبيه الخصم", "حد الخصم،نسبة الخصم"),
            Setting("تنبيه قرب انتهاء الصلاحية", "أيام الصلاحية"),
            Setting("حد ائتمان العميل", "سقف الدين"),
            Setting("أقصى بيع فوق الرصيد", "البيع بالسالب،نقص المخزون")
        ];
    }

    private static List<SearchDestination> Build()
    {
        var list = AppNavKeys.All
            .Select(s => new SearchDestination(SearchKinds.Screen, s.Key, s.Title, "شاشة", s.Key, Keywords: Keywords(s.Key)))
            .ToList();

        void Add(string kind, string screen, string details, IReadOnlyList<string> titles, bool adminOnly, int first = 0)
        {
            for (var i = first; i < titles.Count; i++)
                list.Add(new SearchDestination(kind, $"{screen}/{kind}/{i}", titles[i], details, screen, i, AdminOnly: adminOnly));
        }

        // Every screen opens on its first tab, so that one needs no entry of its own.
        Add(SearchKinds.Screen, AppNavKeys.Accounting, "تبويب في المحاسبة", AccountingControl.TabTitles, adminOnly: false, first: 1);
        Add(SearchKinds.Screen, AppNavKeys.Settings, "تبويب في الإعدادات", SettingsControl.TabTitles, adminOnly: true);
        Add(SearchKinds.Report, AppNavKeys.Reports, "تقرير", ReportTypeChooser.Titles, adminOnly: false);
        Add(SearchKinds.Report, AppNavKeys.InventoryReports, "تقرير مخزون", InventoryReportCatalog.Titles, adminOnly: false);
        Add(SearchKinds.Report, AppNavKeys.Accounting, "تقرير محاسبي", AccountingControl.ReportTitles, adminOnly: false);
        // Its first tab is what the operation «فاتورة مشتريات جديدة» opens.
        list.Add(new SearchDestination(SearchKinds.Screen, $"{AppNavKeys.Purchases}/{SearchKinds.Screen}/1", "سجل المشتريات", "تبويب في المشتريات",
            AppNavKeys.Purchases, 1, "سجل الفواتير،فواتير المشتريات السابقة،حسب الفترة"));
        list.AddRange(Actions());
        return list;
    }
}
