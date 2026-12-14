namespace Pharmacy.Core.Entities;

public static class InventoryCountStatuses
{
    public const string Open = "Open";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
}

public sealed class InventoryCountSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Name { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string Status { get; set; } = InventoryCountStatuses.Open;
    public string CountDateUtc { get; set; } = string.Empty;
    public string CreatedByUserId { get; set; } = string.Empty;
    public string? CreatedByFullName { get; set; }
    public string? CompletedAtUtc { get; set; }
    public string? CompletedByUserId { get; set; }
    public string? CancelledAtUtc { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public int LineCount { get; set; }
    public int VarianceLineCount { get; set; }
    public List<InventoryCountLine> Lines { get; set; } = [];
}

public sealed class InventoryCountLine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string SessionId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? MedicineBarcode { get; set; }
    public string? BatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty;
    /// <summary>On-hand book quantity at line capture (batch QuantityRemaining).</summary>
    public int BookQty { get; set; }
    /// <summary>Null = not entered yet (treated as BookQty on complete).</summary>
    public int? CountedQty { get; set; }
    public int EffectiveCountedQty => CountedQty ?? BookQty;
    public int Variance => EffectiveCountedQty - BookQty;
    public string? LineNotes { get; set; }
    public long UnitCostMinor { get; set; }
}

public sealed class InventoryCountStartRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string CreatedByUserId { get; set; } = string.Empty;
    public DateTime? CountDateUtc { get; set; }
}
