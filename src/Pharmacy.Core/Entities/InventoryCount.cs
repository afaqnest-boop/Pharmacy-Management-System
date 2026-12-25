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
    public string SessionNumber { get; set; } = string.Empty;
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
    public string? MedicineCode { get; set; }
    public string MedicineArabicName { get; set; } = string.Empty;
    public string? MedicineBarcode { get; set; }
    public string? BatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty;
    /// <summary>On-hand book quantity at line capture (batch QuantityRemaining).</summary>
    public int BookQty { get; set; }
    /// <summary>Null until an edit of this line is accepted.</summary>
    public int? CountedQty { get; set; }
    /// <summary>Last committed movement included in <see cref="ExpectedQtyAtObservation"/>.</summary>
    public long? ObservedThroughMovementSeq { get; set; }
    /// <summary>System quantity at the moment this line was armed.</summary>
    public int? ExpectedQtyAtObservation { get; set; }
    /// <summary>True after فعلي is accepted. An arm alone is not an observation.</summary>
    public bool ObservationAccepted { get; set; }
    public string? CountedAtUtc { get; set; }
    /// <summary>Audit note of a mixed count (e.g. 2 كرتون + 3 باكت) summing to <see cref="CountedQty"/>; null for a plain count.</summary>
    public string? PackagingBreakdown { get; set; }
    public int DisplayBookQty => ExpectedQtyAtObservation ?? BookQty;
    public int Variance => CountedQty.HasValue ? CountedQty.Value - DisplayBookQty : 0;
    public string? LineNotes { get; set; }
    public long UnitCostMinor { get; set; }
}

public sealed class InventoryCountEditResult
{
    public bool Accepted { get; set; }
    public int ExpectedQty { get; set; }
    public long ObservedThroughMovementSeq { get; set; }
    public int? CountedQty { get; set; }
    public bool AlreadyAccepted { get; set; }
}

public sealed class InventoryCountStartRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string CreatedByUserId { get; set; } = string.Empty;
    public DateTime? CountDateUtc { get; set; }
}
