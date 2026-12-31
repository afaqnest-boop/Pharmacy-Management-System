using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Reports;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <param name="Column">Column whose title chooses this order when clicked.</param>
internal sealed record SortOption<T>(string Label, string Column, bool Descending, Func<IEnumerable<T>, IEnumerable<T>> Sort);

/// <summary>
/// Orders the records behind a paged table, from a list or by clicking a column title. The table's own sorting would
/// order only the page in view, and amounts as text.
/// </summary>
internal sealed class GridSorter<T>
{
    private readonly DataGridView _grid;
    private readonly IReadOnlyList<SortOption<T>> _options;

    public GridSorter(DataGridView grid, IReadOnlyList<SortOption<T>> options, Action changed)
    {
        _grid = grid;
        _options = options;
        Combo.Items.AddRange(options.Select(o => o.Label).ToArray());
        AppTheme.StyleCombo(Combo);
        AppTheme.FitCombo(Combo);
        Combo.SelectedIndex = 0;
        Combo.SelectedIndexChanged += (_, _) => changed();
        foreach (DataGridViewColumn column in grid.Columns)
            column.SortMode = options.Any(o => o.Column == column.Name) ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable;
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.ColumnIndex >= 0)
                ClickColumn(grid.Columns[e.ColumnIndex].Name);
        };
    }

    public KryptonComboBox Combo { get; } = new() { DropDownStyle = ComboBoxStyle.DropDownList };

    public SortOption<T> Current => _options[Math.Max(0, Combo.SelectedIndex)];

    /// <summary>The first order of that column, then its next one on every further click.</summary>
    public void ClickColumn(string column)
    {
        var own = Enumerable.Range(0, _options.Count).Where(i => _options[i].Column == column).ToList();
        if (own.Count > 0)
            Combo.SelectedIndex = own[(own.IndexOf(Combo.SelectedIndex) + 1) % own.Count];
    }

    /// <summary>The records in the chosen order, with the arrow on its column title.</summary>
    public List<T> Apply(IEnumerable<T> records)
    {
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            if (column.SortMode == DataGridViewColumnSortMode.Programmatic)
                column.HeaderCell.SortGlyphDirection = column.Name != Current.Column ? SortOrder.None
                    : Current.Descending ? SortOrder.Descending : SortOrder.Ascending;
        }
        return Current.Sort(records).ToList();
    }
}

internal static class SortOptions
{
    private static readonly StringComparer Text = StringComparer.CurrentCultureIgnoreCase;

    /// <summary>Amounts are compared by their value in the base currency, or 100 $ would come after 200 ر.ي.</summary>
    public static readonly IReadOnlyList<SortOption<Purchase>> Purchases =
    [
        new("التاريخ: الأحدث أولاً", "Date", true, p => p.OrderByDescending(x => x.PurchaseDateUtc, StringComparer.Ordinal)),
        new("التاريخ: الأقدم أولاً", "Date", false, p => p.OrderBy(x => x.PurchaseDateUtc, StringComparer.Ordinal)),
        new("المورد: أ - ي", "Supplier", false, p => p.OrderBy(x => string.IsNullOrWhiteSpace(x.SupplierName)).ThenBy(x => x.SupplierName, Text)),
        new("المورد: ي - أ", "Supplier", true, p => p.OrderByDescending(x => x.SupplierName, Text)),
        new("الإجمالي: الأعلى أولاً", "Total", true, p => p.OrderByDescending(x => x.TotalCostMinor)),
        new("الإجمالي: الأقل أولاً", "Total", false, p => p.OrderBy(x => x.TotalCostMinor)),
        new("المتبقي: الأعلى أولاً", "Remaining", true, p => p.OrderByDescending(x => x.CollectibleRemainingMinor)),
        new("المتبقي: الأقل أولاً", "Remaining", false, p => p.OrderBy(x => x.CollectibleRemainingMinor)),
        new("المدفوع: الأعلى أولاً", "Paid", true, p => p.OrderByDescending(x => x.PaidAmountMinor)),
        new("المدفوع: الأقل أولاً", "Paid", false, p => p.OrderBy(x => x.PaidAmountMinor)),
        new("المرتجع: الأعلى أولاً", "Returned", true, p => p.OrderByDescending(x => x.ReturnedValueMinor)),
        new("رقم الفاتورة", "Inv", false, p => p.OrderBy(x => x.InvoiceNumber, StringComparer.Ordinal)),
        new("الحالة", "Status", false, p => p.OrderBy(Pharmacy.Core.Purchases.PurchaseReceivingRules.DescribeStatus, Text))
    ];

    public static readonly IReadOnlyList<SortOption<ReturnsLogRow>> Returns =
    [
        new("التاريخ: الأحدث أولاً", "Date", true, r => r),
        new("التاريخ: الأقدم أولاً", "Date", false, r => r.Reverse()),
        new("الطرف: أ - ي", "Party", false, r => r.OrderBy(x => x.PartyName, Text)),
        new("الطرف: ي - أ", "Party", true, r => r.OrderByDescending(x => x.PartyName, Text)),
        new("قيمة البضاعة: الأعلى أولاً", "Merchandise", true, r => r.OrderByDescending(x => x.MerchandiseValueMinor)),
        new("قيمة البضاعة: الأقل أولاً", "Merchandise", false, r => r.OrderBy(x => x.MerchandiseValueMinor)),
        new("المردود النقدي: الأعلى أولاً", "Refund", true, r => r.OrderByDescending(x => x.RefundMinor)),
        new("المردود النقدي: الأقل أولاً", "Refund", false, r => r.OrderBy(x => x.RefundMinor)),
        new("إلغاء الدين: الأعلى أولاً", "Debt", true, r => r.OrderByDescending(x => x.DebtCancelledMinor)),
        new("إلغاء الدين: الأقل أولاً", "Debt", false, r => r.OrderBy(x => x.DebtCancelledMinor)),
        new("النوع", "KindLabel", false, r => r.OrderBy(x => x.KindLabel, Text)),
        new("الموظف: أ - ي", "Employee", false, r => r.OrderBy(x => x.EmployeeName, Text)),
        new("رقم المستند", "Number", false, r => r.OrderBy(x => x.ReturnNumber, StringComparer.Ordinal))
    ];

    /// <summary>The sales log is read one page at a time, so the database does the ordering and not these entries.</summary>
    public static readonly IReadOnlyList<(SaleHistorySort Sort, SortOption<Sale> Option)> Sales =
    [
        (SaleHistorySort.Newest, new("التاريخ: الأحدث أولاً", "Date", true, s => s)),
        (SaleHistorySort.Oldest, new("التاريخ: الأقدم أولاً", "Date", false, s => s)),
        (SaleHistorySort.CustomerAscending, new("العميل: أ - ي", "Customer", false, s => s)),
        (SaleHistorySort.CustomerDescending, new("العميل: ي - أ", "Customer", true, s => s)),
        (SaleHistorySort.NetHighest, new("الصافي: الأعلى أولاً", "Net", true, s => s)),
        (SaleHistorySort.NetLowest, new("الصافي: الأقل أولاً", "Net", false, s => s)),
        (SaleHistorySort.CashierAscending, new("الصيدلي: أ - ي", "Cashier", false, s => s)),
        (SaleHistorySort.UnpaidFirst, new("غير المدفوعة أولاً", "Pay", true, s => s)),
        (SaleHistorySort.PaidFirst, new("المدفوعة أولاً", "Pay", false, s => s)),
        (SaleHistorySort.InvoiceNumber, new("رقم الفاتورة", "Inv", false, s => s)),
        (SaleHistorySort.VoidedFirst, new("الملغاة أولاً", "Status", true, s => s))
    ];

    private static readonly SortOption<Supplier> NameUp = new("الاسم: أ - ي", "Name", false, s => s.OrderBy(x => x.Name, Text));
    private static readonly SortOption<Supplier> NameDown = new("الاسم: ي - أ", "Name", true, s => s.OrderByDescending(x => x.Name, Text));
    private static readonly SortOption<Supplier> Code = new("الرمز", "Code", false, s => s.OrderBy(x => x.Code, StringComparer.Ordinal));
    private static readonly SortOption<Supplier> BalanceDown =
        new("المستحقات من الأعلى", "Balance", true, s => s.OrderByDescending(x => x.BalanceMinor).ThenBy(x => x.Name, Text));
    private static readonly SortOption<Supplier> BalanceUp =
        new("المستحقات من الأقل", "Balance", false, s => s.OrderBy(x => x.BalanceMinor).ThenBy(x => x.Name, Text));

    public static readonly IReadOnlyList<SortOption<Supplier>> Suppliers =
    [
        NameUp,
        new("عليه مستحقات أولاً", "Status", true, s => s.OrderByDescending(x => x.BalanceMinor > 0).ThenByDescending(x => x.BalanceMinor).ThenBy(x => x.Name, Text)),
        new("مسدد أولاً", "Status", false, s => s.OrderBy(x => x.BalanceMinor > 0).ThenBy(x => x.Name, Text)),
        BalanceDown,
        BalanceUp,
        NameDown,
        new("المشتريات من الأعلى", "Purchases", true, s => s.OrderByDescending(x => x.TotalPurchasesMinor).ThenBy(x => x.Name, Text)),
        new("المشتريات من الأقل", "Purchases", false, s => s.OrderBy(x => x.TotalPurchasesMinor).ThenBy(x => x.Name, Text)),
        new("المدفوع من الأعلى", "Paid", true, s => s.OrderByDescending(x => x.TotalPaidMinor).ThenBy(x => x.Name, Text)),
        new("المدفوع من الأقل", "Paid", false, s => s.OrderBy(x => x.TotalPaidMinor).ThenBy(x => x.Name, Text)),
        Code
    ];
}
