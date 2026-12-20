using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Inventory;

/// <summary>
/// Inventory count completion rules. Each accepted line sets its batch to the counted quantity plus
/// movements committed after the observation; a negative result is rejected. The shortage cap lives
/// separately in <see cref="InventoryShortageCapPolicy"/> and is not applied.
/// </summary>
public static class InventoryCountRules
{
    /// <summary>
    /// Shelf quantity at the arm, plus movements committed after that arm.
    /// </summary>
    public static int ProjectFinalQuantity(int countedQty, int movementsAfterObservation)
    {
        if (countedQty < 0)
            throw new ArgumentException("الكمية الفعلية لا يمكن أن تكون سالبة.");
        try
        {
            return checked(countedQty + movementsAfterObservation);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException("الكمية بعد الجرد تتجاوز الحد المسموح.");
        }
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
