namespace Pharmacy.Core.Inventory;

/// <summary>
/// Optional policy: cap a count shortage at the batch's book quantity (surplus passes through).
/// NOT ACTIVE. Count completion sets each batch to the counted quantity through
/// <see cref="InventoryCountRules.ProjectFinalQuantity"/> and rejects a negative result; it never calls this policy.
/// Enabling it would need an explicit setting and a change to the completion path. Existing counts,
/// stock movements and ledger entries stay as recorded either way.
/// </summary>
public static class InventoryShortageCapPolicy
{
    public const bool Enabled = false;

    public static int CapShortageAtBook(int bookQty, int countedQty)
    {
        var variance = countedQty - bookQty;
        if (variance == 0)
            return 0;
        if (variance > 0)
            return variance;
        return Math.Max(variance, -Math.Max(0, bookQty));
    }
}
