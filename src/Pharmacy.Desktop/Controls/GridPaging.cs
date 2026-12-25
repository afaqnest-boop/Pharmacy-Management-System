namespace Pharmacy.Desktop.Controls;

/// <summary>Shared page size and slice helpers for every table in the desktop app.</summary>
public static class GridPaging
{
    public const int PageSize = 10;

    public static int LastPageIndex(int total) =>
        total <= 0 ? 0 : (total - 1) / PageSize;

    public static int ClampPage(int page, int total) =>
        Math.Clamp(page, 0, LastPageIndex(total));

    public static int Offset(int page) => Math.Max(0, page) * PageSize;

    public static IEnumerable<T> Slice<T>(IReadOnlyList<T> items, int page) =>
        items.Skip(Offset(page)).Take(PageSize);

    public static int PageOfIndex(int absoluteIndex) =>
        absoluteIndex <= 0 ? 0 : absoluteIndex / PageSize;
}
