using Pharmacy.Core.Entities;

namespace Pharmacy.Desktop.Printing;

public enum PrintPaper { Thermal80, A5, A4, A4Landscape }

/// <summary>Whose name is on the paper and who printed it.</summary>
public sealed record PrintContext(PharmacySettings Settings, string? PrintedBy = null);

/// <summary>What a printed document says, without any drawing. <see cref="PrintLayout"/> decides how it looks on each paper.</summary>
public sealed record PrintSheet(string Title, PrintPaper Paper, PrintContext Context)
{
    public string? Number { get; init; }
    /// <summary>A boxed warning under the title, such as a voided invoice.</summary>
    public string? Banner { get; init; }
    public string? BannerDetail { get; init; }
    public string? ClosingMessage { get; init; }
    public IReadOnlyList<PrintBlock> Blocks { get; init; } = [];
    /// <summary>Reports have no emblem, and their lines are thinner.</summary>
    public bool IsReport { get; init; }

    public bool IsThermal => Paper == PrintPaper.Thermal80;
    public string DocumentName => string.IsNullOrWhiteSpace(Number) ? Title : $"{Title} {Number}";

    /// <summary>Every line of the document as plain text.</summary>
    public IReadOnlyList<string> TextLines()
    {
        var lines = new List<string> { Title };
        if (!string.IsNullOrWhiteSpace(Number)) lines.Add(Number);
        if (!string.IsNullOrWhiteSpace(Banner)) lines.Add(Banner);
        if (!string.IsNullOrWhiteSpace(BannerDetail)) lines.Add(BannerDetail);
        foreach (var block in Blocks)
            lines.AddRange(block.TextLines());
        if (!string.IsNullOrWhiteSpace(ClosingMessage)) lines.Add(ClosingMessage);
        return lines;
    }
}

public abstract record PrintBlock
{
    public abstract IEnumerable<string> TextLines();
}

/// <summary>A label and its value. Fields without a value are not printed.</summary>
public sealed record PrintField(string Label, string? Value, bool Strong = false)
{
    public bool HasValue => !string.IsNullOrWhiteSpace(Value);
    public string Text => $"{Label}: {Value}";
}

public sealed record PrintFields(IReadOnlyList<PrintField> Items) : PrintBlock
{
    public override IEnumerable<string> TextLines() => Items.Where(f => f.HasValue).Select(f => f.Text);
}

/// <summary>The amounts under a table; the grand total is the one that must be seen first.</summary>
public sealed record PrintTotals(IReadOnlyList<PrintField> Items, PrintField? Grand, IReadOnlyList<PrintField> After) : PrintBlock
{
    public override IEnumerable<string> TextLines() =>
        Items.Append(Grand).Concat(After).Where(f => f is { HasValue: true }).Select(f => f!.Text);
}

/// <summary>Details on the right and totals on the left; one under the other on a narrow roll.</summary>
public sealed record PrintSplit(PrintFields Details, PrintTotals Totals) : PrintBlock
{
    public override IEnumerable<string> TextLines() => Totals.TextLines().Concat(Details.TextLines());
}


public sealed record PrintNote(string Text, string? Heading = null) : PrintBlock
{
    public override IEnumerable<string> TextLines() => [string.IsNullOrEmpty(Heading) ? Text : $"{Heading}: {Text}"];
}

public sealed record PrintSignatures(IReadOnlyList<string> Labels) : PrintBlock
{
    public override IEnumerable<string> TextLines() => Labels;
}

/// <param name="Weight">Share of the width for a column with nothing in it, such as one to fill in by hand.</param>
/// <param name="WideOnly">Printed on A4 only; a smaller paper has no room for it.</param>
public sealed record PrintColumn(string Header, float Weight = 1f, bool Strong = false, bool WideOnly = false);

/// <summary>On a narrow roll the first column gets a line of its own and the others go under it.</summary>
public sealed record PrintTable(
    IReadOnlyList<PrintColumn> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<string>? Totals = null,
    float MinRowHeight = 0) : PrintBlock
{
    /// <summary>The table without the columns that need a wide paper.</summary>
    public PrintTable Narrow()
    {
        if (!Columns.Any(c => c.WideOnly))
            return this;
        IReadOnlyList<T> Keep<T>(IReadOnlyList<T> cells) => cells.Where((_, i) => !Columns[i].WideOnly).ToList();
        return this with { Columns = Keep(Columns), Rows = Rows.Select(Keep).ToList(), Totals = Totals is null ? null : Keep(Totals) };
    }

    public override IEnumerable<string> TextLines() =>
        Rows.Append(Totals ?? []).Where(r => r.Count > 0).Select(r => string.Join(" | ", r));
}
