namespace Pharmacy.Desktop.Printing;

/// <summary>One printable / exportable column. <see cref="WidthWeight"/> is relative; 0 or less is treated as 1.</summary>
public sealed class ReportTableColumn
{
    public ReportTableColumn(string header, float widthWeight = 1f)
    {
        Header = header;
        WidthWeight = widthWeight <= 0 ? 1f : widthWeight;
    }

    public string Header { get; }
    public float WidthWeight { get; }
}

/// <summary>
/// Custom report grid used by <see cref="ReportExportHelper"/> for inventory lists and count sheets.
/// Existing <c>PrintGridPreview</c> / <c>ExportGridToCsv</c> keep converting a <see cref="DataGridView"/> into this shape.
/// </summary>
public sealed record ReportTable
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string SummaryLine { get; init; } = "";
    public IReadOnlyList<string> HeaderLines { get; init; } = [];
    public IReadOnlyList<string> FooterLines { get; init; } = [];
    public IReadOnlyList<ReportTableColumn> Columns { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
    public IReadOnlyList<string>? TotalsRow { get; init; }
    public bool Landscape { get; init; }
    public const float DefaultRowHeight = 24f;
    /// <summary>A taller row leaves room to write by hand.</summary>
    public float RowHeight { get; init; } = DefaultRowHeight;
}
