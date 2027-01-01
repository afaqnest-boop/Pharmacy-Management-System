using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Inventory;

/// <summary>What a count found, batch by batch. Values use the same unit cost as the printed count report.</summary>
public sealed record InventoryCountSummary(
    int Counted, int Matching, int ShortBatches, long ShortQuantity, long ShortValueMinor,
    int ExtraBatches, long ExtraQuantity, long ExtraValueMinor, int NotCounted)
{
    public bool HasDifferences => ShortBatches + ExtraBatches > 0;
    /// <summary>Negative is a loss.</summary>
    public long NetMinor => ExtraValueMinor - ShortValueMinor;

    public static InventoryCountSummary From(IReadOnlyCollection<InventoryCountLine> lines)
    {
        var counted = lines.Where(l => l.ObservationAccepted && l.CountedQty.HasValue).ToList();
        var shortLines = counted.Where(l => l.Variance < 0).ToList();
        var extraLines = counted.Where(l => l.Variance > 0).ToList();
        return new InventoryCountSummary(
            counted.Count, counted.Count - shortLines.Count - extraLines.Count,
            shortLines.Count, shortLines.Sum(l => -(long)l.Variance), shortLines.Sum(l => -(long)l.Variance * l.UnitCostMinor),
            extraLines.Count, extraLines.Sum(l => (long)l.Variance), extraLines.Sum(l => (long)l.Variance * l.UnitCostMinor),
            lines.Count - counted.Count);
    }
}
