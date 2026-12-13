using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Inventory;

/// <summary>
/// Variance → stock adjustment rules for inventory count completion.
/// Per-batch lines: surplus adds to the same batch; shortage reduces that batch
/// but never below zero (excess shortage is capped — no negative batches).
/// </summary>
public static class InventoryCountRules
{
    public static int ComputeAppliedDelta(int bookQty, int countedQty)
    {
        var variance = countedQty - bookQty;
        if (variance == 0)
            return 0;
        if (variance > 0)
            return variance;
        // Shortage: cannot remove more than book on this batch.
        return Math.Max(variance, -Math.Max(0, bookQty));
    }

    public static bool CanEdit(InventoryCountSession session) =>
        string.Equals(session.Status, InventoryCountStatuses.Open, StringComparison.OrdinalIgnoreCase);

    public static string DescribeStatus(string status) => status switch
    {
        InventoryCountStatuses.Open => "مفتوحة",
        InventoryCountStatuses.Completed => "مكتملة",
        InventoryCountStatuses.Cancelled => "ملغاة",
        _ => status
    };
}
