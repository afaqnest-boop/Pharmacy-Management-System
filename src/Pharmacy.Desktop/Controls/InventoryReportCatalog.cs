using Pharmacy.Core.Common;
using Pharmacy.Core.Reports;
using Pharmacy.Desktop.Printing;

namespace Pharmacy.Desktop.Controls;

public enum InventoryReportKind
{
    Balances, Value, LowStock, OutOfStock, Expiry, Movements, Statement, Fast, Slow, Stagnant, Reorder, Counts, Adjustments, Purchases, FreeGoods
}

/// <summary>Filters that make sense for a report; the others are not shown.</summary>
[Flags]
public enum InventoryFilters
{
    None = 0, Period = 1, Category = 2, Supplier = 4, Status = 8, View = 16, Expiry = 32, MovementType = 64, Employee = 128,
    Medicine = 256, Days = 512, CoverDays = 1024, Difference = 2048
}

/// <param name="Hint">One sentence under the title: what the table shows and how its figures are worked out.</param>
/// <param name="Views">Ways to group the rows; the first one is where the report starts.</param>
public sealed record InventoryReport(
    InventoryReportKind Kind, int Section, string Title, string Hint, InventoryFilters Filters, params string[] Views);

public static class InventoryReportCatalog
{
    public static readonly string[] Sections =
        ["أرصدة المخزون", "النواقص والصلاحية", "حركة المخزون", "تحليل حركة الأدوية", "الجرد والتسويات", "المشتريات والمجاني"];

    private const InventoryFilters Item = InventoryFilters.Category | InventoryFilters.Supplier;

    /// <summary>In screen order. Global search opens a report by its place in this list.</summary>
    public static readonly IReadOnlyList<InventoryReport> All =
    [
        new(InventoryReportKind.Balances, 0, "تقرير أرصدة المخزون",
            "المتاح للبيع لا يشمل الكميات المنتهية. القيمة محسوبة بتكلفة الشراء.",
            Item | InventoryFilters.Status | InventoryFilters.View, "حسب الدواء", "حسب التشغيلة"),
        new(InventoryReportKind.Value, 0, "تقرير قيمة المخزون",
            "قيمة المخزون هي تكلفته عليك. الإيراد المتوقع هو ما ستحصل عليه لو بعته كله بسعر اليوم، وليس جزءاً من القيمة.",
            Item | InventoryFilters.View, "حسب الدواء", "حسب الفئة", "حسب التشغيلة"),
        new(InventoryReportKind.LowStock, 1, "تقرير الأدوية الناقصة",
            "أدوية وصل المتاح منها للبيع إلى الحد الأدنى أو أقل. الكمية المقترحة تكفي 30 يوماً فوق الحد الأدنى.", Item),
        new(InventoryReportKind.OutOfStock, 1, "تقرير الأدوية المنتهية من المخزون",
            "أدوية لا توجد منها أي كمية صالحة للبيع، حتى لو بقيت منها كمية منتهية الصلاحية على الرف.", Item),
        new(InventoryReportKind.Expiry, 1, "تقرير تواريخ الصلاحية",
            "كل تشغيلة عليها كمية، الأقرب انتهاءً أولاً. الكمية المنتهية لا تُحسب ضمن المتاح للبيع.", Item | InventoryFilters.Expiry),
        new(InventoryReportKind.Movements, 2, "تقرير حركة المخزون",
            "كل ما دخل المخزون أو خرج منه خلال الفترة، الأحدث أولاً. الرصيد هنا رصيد التشغيلة قبل الحركة وبعدها.",
            InventoryFilters.Period | InventoryFilters.Category | InventoryFilters.MovementType | InventoryFilters.Employee),
        new(InventoryReportKind.Statement, 2, "كشف حركة دواء محدد",
            "حركات دواء واحد بترتيب تسجيلها، ورصيده الكامل بعد كل حركة. آخر رصيد هو الموجود الآن إذا انتهت الفترة باليوم.",
            InventoryFilters.Period | InventoryFilters.Medicine | InventoryFilters.MovementType),
        new(InventoryReportKind.Fast, 3, "الأدوية سريعة الحركة",
            "الأدوية الأكثر مبيعاً التي تشكل معاً 80% من الكميات المباعة خلال المدة، بعد خصم المرتجع.", Item | InventoryFilters.Days),
        new(InventoryReportKind.Slow, 3, "الأدوية بطيئة الحركة",
            "أدوية بيع منها خلال المدة لكنها خارج الأكثر مبيعاً، وما زال منها رصيد. الأبطأ أولاً.", Item | InventoryFilters.Days),
        new(InventoryReportKind.Stagnant, 3, "الأدوية الراكدة",
            "أدوية عليها رصيد ولم يُبع منها شيء طوال المدة. لا يظهر ما دخل المخزون لأول مرة خلال المدة نفسها.", Item | InventoryFilters.Days),
        new(InventoryReportKind.Reorder, 3, "اقتراحات إعادة الطلب",
            "اقتراحات للمراجعة فقط، ولا يُنشأ منها أي طلب شراء. المقترح = الحد الأدنى + استهلاك مدة التغطية − المتاح للبيع.",
            Item | InventoryFilters.Days | InventoryFilters.CoverDays),
        new(InventoryReportKind.Counts, 4, "تقرير الجرد الفعلي",
            "ما عُدّ فعلاً مقارنة برصيد النظام لحظة العد. الفرق السالب عجز والموجب زيادة.",
            InventoryFilters.Period | InventoryFilters.Category | InventoryFilters.Employee | InventoryFilters.Difference),
        new(InventoryReportKind.Adjustments, 4, "تقرير تسويات المخزون",
            "كل تغيير على الكمية دون بيع أو شراء: تسوية يدوية، نتيجة جرد، أو إتلاف. مع من نفذه وسببه.",
            InventoryFilters.Period | InventoryFilters.Category | InventoryFilters.MovementType | InventoryFilters.Employee),
        new(InventoryReportKind.Purchases, 5, "تقرير المشتريات",
            "كل بند استلمته من الموردين خلال الفترة. القيمة بعد خصم الفاتورة وبعد ما أُرجع للمورد.", InventoryFilters.Period | Item),
        new(InventoryReportKind.FreeGoods, 5, "تقرير البضاعة المجانية من الموردين",
            "البنود التي جاءت معها كمية مجانية. المجاني يدخل المخزون ويخفض تكلفة الوحدة، ولا يزيد دين المورد.", InventoryFilters.Period | Item)
    ];

    public static readonly string[] Titles = All.Select(r => r.Title).ToArray();
}

/// <summary>What the user chose above the table.</summary>
public sealed record InventoryReportRequest(InventoryReport Report)
{
    public DateTime From { get; init; } = DateTime.Today;
    public DateTime To { get; init; } = DateTime.Today;
    /// <summary>Name, code, barcode, batch or document number; spelled any way Arabic is typed.</summary>
    public string Search { get; init; } = "";
    public string? Category { get; init; }
    public string? SupplierId { get; init; }
    public string? EmployeeId { get; init; }
    public string? MovementType { get; init; }
    public string? MedicineId { get; init; }
    public StockLevel? Level { get; init; }
    /// <summary>Only what still has expired units on the shelf.</summary>
    public bool WithExpiredOnly { get; init; }
    public int View { get; init; }
    /// <summary>-1 expired, 0 all, otherwise the days within which it expires; above 180 everything later.</summary>
    public int ExpiryDays { get; init; }
    public int Days { get; init; } = InventoryReportRules.DefaultAnalysisDays;
    public int CoverDays { get; init; } = InventoryReportRules.DefaultCoverDays;
    public bool DifferencesOnly { get; init; }
}

public enum ReportCellKind { Text, Number, Decimal, Money, DateTime }

/// <param name="Weight">Width share on paper.</param>
public sealed record InventoryReportColumn(string Key, string Header, ReportCellKind Kind, float Weight);

/// <summary>One row, with the records it stands for.</summary>
public sealed record InventoryReportLine(object?[] Values)
{
    public string? MedicineId { get; init; }
    public string? BatchId { get; init; }
    /// <summary>Reference type of the original transaction, as the stock history keeps it.</summary>
    public string? DocumentType { get; init; }
    public string? DocumentId { get; init; }
    /// <summary>Drawn dimmed: expired or out of stock.</summary>
    public bool Dimmed { get; init; }
}

/// <summary>A finished report: typed values, so sorting, screen, paper and spreadsheet all use the same ones.</summary>
public sealed class InventoryReportResult
{
    public required IReadOnlyList<InventoryReportColumn> Columns { get; init; }
    public required IReadOnlyList<InventoryReportLine> Lines { get; init; }
    /// <summary>One value per column, null where adding up means nothing.</summary>
    public required IReadOnlyList<object?> Totals { get; init; }
    public string? EmptyMessage { get; init; }

    public string Cell(int column, object? value, string? currency, bool isolate) => value switch
    {
        null => "—",
        "" => "—",
        string text => Columns[column].Kind == ReportCellKind.DateTime ? UtcClock.FormatLocalDateTime(text) : text,
        long minor when Columns[column].Kind == ReportCellKind.Money => isolate ? Money.Format(minor, currency) : Money.FormatPlain(minor, currency),
        decimal number => number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    /// <summary>For paper. No totals but the last row of the table.</summary>
    public ReportTable ToPrint(string title, string subtitle, string? currency) => new()
    {
        Title = title,
        Subtitle = subtitle,
        Landscape = Columns.Count > 6,
        Columns = Columns.Select(c => new ReportTableColumn(c.Header, c.Weight)).ToList(),
        Rows = Lines.Select(l => (IReadOnlyList<string>)Columns.Select((_, i) => Cell(i, l.Values[i], currency, isolate: false)).ToList()).ToList(),
        TotalsRow = Lines.Count == 0 || Totals.All(t => t is null) ? null
            : Totals.Select((t, i) => i == 0 && t is null ? "الإجمالي" : t is null ? "" : Cell(i, t, currency, isolate: false)).ToList()
    };

    /// <summary>For a spreadsheet: amounts are bare numbers and the currency is in the heading, so Excel can add them up.</summary>
    public ReportTable ToExport(string title, string? currency)
    {
        string Bare(int column, object? value) => value switch
        {
            null => "",
            long minor when Columns[column].Kind == ReportCellKind.Money =>
                Money.ToDecimal(minor).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            _ => Cell(column, value, currency, isolate: false)
        };
        return new ReportTable
        {
            Title = title,
            Columns = Columns.Select(c => new ReportTableColumn(c.Kind == ReportCellKind.Money ? $"{c.Header} ({currency})" : c.Header)).ToList(),
            Rows = Lines.Select(l => (IReadOnlyList<string>)Columns.Select((_, i) => Bare(i, l.Values[i])).ToList()).ToList(),
            TotalsRow = Lines.Count == 0 || Totals.All(t => t is null) ? null : Totals.Select((t, i) => i == 0 && t is null ? "الإجمالي" : Bare(i, t)).ToList()
        };
    }

    public InventoryReportResult SortedBy(int column, bool descending)
    {
        var comparer = Comparer<object>.Create((a, b) =>
            a is string x && b is string y ? StringComparer.CurrentCultureIgnoreCase.Compare(x, y) : Comparer<object>.Default.Compare(a, b));
        // Rows without a value stay last either way.
        var withValue = Lines.Where(l => l.Values[column] is not (null or ""));
        var sorted = descending ? withValue.OrderByDescending(l => l.Values[column]!, comparer) : withValue.OrderBy(l => l.Values[column]!, comparer);
        return new InventoryReportResult
        {
            Columns = Columns, Totals = Totals, EmptyMessage = EmptyMessage,
            Lines = sorted.Concat(Lines.Where(l => l.Values[column] is null or "")).ToList()
        };
    }
}
