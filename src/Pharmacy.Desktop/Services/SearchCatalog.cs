using Pharmacy.Core.Entities;
using Pharmacy.Core.Search;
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
        AppNavKeys.Purchases => "فواتير الشراء،توريد،purchases",
        AppNavKeys.PurchaseReturn => "مرتجع مشتريات",
        AppNavKeys.Suppliers => "شركات،suppliers",
        AppNavKeys.Reports => "reports",
        AppNavKeys.Accounting => "الحسابات،القيود،accounting",
        AppNavKeys.Users => "الموظفون،الصلاحيات،users",
        AppNavKeys.Settings => "settings",
        _ => ""
    };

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
        Add(SearchKinds.Screen, AppNavKeys.Accounting, "تبويب في المحاسبة", AccountingControl.TabTitles, adminOnly: true, first: 1);
        Add(SearchKinds.Screen, AppNavKeys.Settings, "تبويب في الإعدادات", SettingsControl.TabTitles, adminOnly: true);
        Add(SearchKinds.Report, AppNavKeys.Reports, "تقرير", ReportTypeChooser.Titles, adminOnly: true);
        Add(SearchKinds.Report, AppNavKeys.Accounting, "تقرير محاسبي", AccountingControl.ReportTitles, adminOnly: true);
        return list;
    }
}
