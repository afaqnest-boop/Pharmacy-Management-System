using System.Globalization;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;

namespace Pharmacy.Core.Reports;

/// <summary>A medicine as every inventory report describes it. Also covers deleted ones, which can still have history.</summary>
public sealed class StockItem
{
    public string MedicineId { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? ScientificName { get; init; }
    public string? Barcode { get; init; }
    public string? Category { get; init; }
    public int MinimumLevel { get; init; }
    public long SalePriceMinor { get; init; }
    /// <summary>Still sold: active and not deleted. Only these can be short of stock.</summary>
    public bool IsListed { get; init; }
    /// <summary>Who supplied it last.</summary>
    public string? SupplierId { get; set; }
    public string? SupplierName { get; set; }
}

/// <summary>Units of one batch on the shelf, at the cost the batch carries.</summary>
public sealed class StockBatch
{
    public StockItem Item { get; init; } = new();
    public string BatchId { get; init; } = string.Empty;
    public string BatchNumber { get; init; } = string.Empty;
    public string ExpiryDate { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public long UnitCostMinor { get; init; }
    public string? SupplierId { get; init; }
    public string? SupplierName { get; init; }
    public bool IsExpired { get; init; }

    public int SellableQuantity => IsExpired ? 0 : Quantity;
    public int ExpiredQuantity => IsExpired ? Quantity : 0;
    public long ValueMinor => (long)Quantity * UnitCostMinor;
    public long SellableValueMinor => (long)SellableQuantity * UnitCostMinor;
    public long ExpiredValueMinor => (long)ExpiredQuantity * UnitCostMinor;
    /// <summary>What selling it all at today's price would bring. Never part of the stock value.</summary>
    public long ExpectedRevenueMinor => (long)SellableQuantity * Item.SalePriceMinor;
}

public enum StockLevel { Available, Low, Out }

/// <summary>All batches of one medicine, or of one category, added up.</summary>
public class StockTotals
{
    public StockTotals(IReadOnlyCollection<StockBatch> batches)
    {
        BatchCount = batches.Count;
        SellableQuantity = batches.Sum(b => b.SellableQuantity);
        ExpiredQuantity = batches.Sum(b => b.ExpiredQuantity);
        SellableValueMinor = batches.Sum(b => b.SellableValueMinor);
        ExpiredValueMinor = batches.Sum(b => b.ExpiredValueMinor);
        ExpectedRevenueMinor = batches.Sum(b => b.ExpectedRevenueMinor);
        NearestExpiry = batches.Where(b => !b.IsExpired).Select(b => b.ExpiryDate).Min(StringComparer.Ordinal);
    }

    public int BatchCount { get; }
    public int SellableQuantity { get; }
    public int ExpiredQuantity { get; }
    public int Quantity => SellableQuantity + ExpiredQuantity;
    public long SellableValueMinor { get; }
    public long ExpiredValueMinor { get; }
    public long ValueMinor => SellableValueMinor + ExpiredValueMinor;
    public long ExpectedRevenueMinor { get; }
    /// <summary>Average over the batches at their own costs.</summary>
    public long UnitCostMinor => Quantity == 0 ? 0 : (long)Math.Round((decimal)ValueMinor / Quantity, MidpointRounding.AwayFromZero);
    public string? NearestExpiry { get; }
}

public sealed class MedicineStock(StockItem item, IReadOnlyCollection<StockBatch> batches) : StockTotals(batches)
{
    public StockItem Item { get; } = item;
    public StockLevel Level => SellableQuantity <= 0 ? StockLevel.Out : SellableQuantity <= Item.MinimumLevel ? StockLevel.Low : StockLevel.Available;
    /// <summary>At or below the minimum, counting only what can still be sold.</summary>
    public bool NeedsStock => Item.IsListed && SellableQuantity <= Item.MinimumLevel;
}

/// <summary>What is in the pharmacy now. Every report about quantities or values starts from here.</summary>
public sealed class StockSnapshot(IReadOnlyDictionary<string, StockItem> items, IReadOnlyList<StockBatch> batches)
{
    public IReadOnlyDictionary<string, StockItem> Items { get; } = items;
    public IReadOnlyList<StockBatch> Batches { get; } = batches;

    /// <summary>Every medicine on sale, and any other that still has units.</summary>
    public IReadOnlyList<MedicineStock> Medicines { get; } = Build(items, batches);

    private static List<MedicineStock> Build(IReadOnlyDictionary<string, StockItem> items, IReadOnlyList<StockBatch> batches)
    {
        var byMedicine = batches.ToLookup(b => b.Item.MedicineId, StringComparer.Ordinal);
        return items.Values.Where(i => i.IsListed || byMedicine.Contains(i.MedicineId))
            .Select(i => new MedicineStock(i, byMedicine[i.MedicineId].ToList()))
            .OrderBy(m => m.Item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>One line of the stock history with the balance on either side of it.</summary>
public sealed class StockMovementRow
{
    public string MovementId { get; init; } = string.Empty;
    public string OccurredAtUtc { get; init; } = string.Empty;
    public string MedicineId { get; init; } = string.Empty;
    public string? BatchId { get; init; }
    public string BatchNumber { get; init; } = string.Empty;
    public string ExpiryDate { get; init; } = string.Empty;
    public string MovementType { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public long UnitCostMinor { get; init; }
    public string ReferenceType { get; init; } = string.Empty;
    public string? ReferenceId { get; init; }
    public string DocumentNumber { get; init; } = string.Empty;
    public string? EmployeeId { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public string? Notes { get; init; }
    /// <summary>
    /// Of the batch, or of the whole medicine in its statement. Worked back from the quantity on the shelf now, so the last
    /// line always ends at the real balance.
    /// </summary>
    public int? BalanceAfter { get; init; }
    public int? BalanceBefore => BalanceAfter - Quantity;
    public int QuantityIn => Math.Max(0, Quantity);
    public int QuantityOut => Math.Max(0, -Quantity);
    public long ValueMinor => (long)Quantity * UnitCostMinor;
}

/// <summary>Sales of one medicine over the days looked at, net of returns.</summary>
public sealed class MedicineDemand
{
    public MedicineStock Stock { get; init; } = null!;
    public int SoldQuantity { get; init; }
    public long RevenueMinor { get; init; }
    public string? LastSaleUtc { get; init; }
    public string? FirstMovementUtc { get; init; }
    /// <summary>Days the medicine was known within the period; a new one is not judged by days it did not exist.</summary>
    public int KnownDays { get; init; }
    /// <summary>Units a day, or null when the medicine is too new to tell.</summary>
    public decimal? DailyUse { get; init; }
    /// <summary>How long the sellable stock lasts at this pace.</summary>
    public int? DaysLeft => DailyUse is > 0 ? (int)Math.Min(9999, Math.Floor(Stock.SellableQuantity / DailyUse.Value)) : null;
}

/// <summary>A counted line of a stock count.</summary>
public sealed class StockCountRow
{
    public string SessionId { get; init; } = string.Empty;
    public string SessionNumber { get; init; } = string.Empty;
    public string SessionName { get; init; } = string.Empty;
    public string SessionStatus { get; init; } = string.Empty;
    public string CountedAtUtc { get; init; } = string.Empty;
    public string MedicineId { get; init; } = string.Empty;
    public string? BatchId { get; init; }
    public string BatchNumber { get; init; } = string.Empty;
    public string ExpiryDate { get; init; } = string.Empty;
    public int SystemQuantity { get; init; }
    public int CountedQuantity { get; init; }
    public int Difference => CountedQuantity - SystemQuantity;
    public long UnitCostMinor { get; init; }
    public long DifferenceValueMinor => (long)Difference * UnitCostMinor;
    /// <summary>Who opened the count. The line itself keeps no name.</summary>
    public string? EmployeeId { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public string? Notes { get; init; }
}

/// <summary>Everything the inventory reports decide, in one place.</summary>
public static class InventoryReportRules
{
    public const int DefaultAnalysisDays = 90;
    public const int DefaultCoverDays = 30;
    /// <summary>With less history than this, sales say nothing about daily use.</summary>
    public const int MinimumHistoryDays = 14;
    /// <summary>The medicines that together make this share of the units sold are the fast ones.</summary>
    public const decimal FastShare = 0.8m;

    public static readonly IReadOnlyList<int> ExpiryPeriods = [30, 60, 90, 180];

    /// <summary>Movement types that change stock without a purchase, a sale or a return.</summary>
    public static readonly IReadOnlyList<string> AdjustmentTypes = [StockMovementTypes.Adjustment, .. StockWriteOffRules.MovementTypes];

    public static readonly IReadOnlyList<string> MovementTypes =
    [
        StockMovementTypes.PurchaseIn, StockMovementTypes.PurchaseBonusIn, StockMovementTypes.SaleOut, StockMovementTypes.SaleVoidIn,
        StockMovementTypes.SaleReturnIn, StockMovementTypes.SaleReturnWriteOff, StockMovementTypes.PurchaseReturnOut,
        StockMovementTypes.PurchaseBonusReturnOut, .. AdjustmentTypes
    ];

    public static string MovementLabel(string type) => type switch
    {
        StockMovementTypes.PurchaseIn => "استلام مشتريات",
        StockMovementTypes.PurchaseBonusIn => "بضاعة مجانية من المورد",
        StockMovementTypes.SaleOut => "بيع",
        StockMovementTypes.SaleVoidIn => "إلغاء فاتورة بيع",
        StockMovementTypes.SaleReturnIn => "مرتجع من عميل",
        StockMovementTypes.SaleReturnWriteOff => "إتلاف مرتجع عميل",
        StockMovementTypes.PurchaseReturnOut => "مرتجع إلى المورد",
        StockMovementTypes.PurchaseBonusReturnOut => "إرجاع بضاعة مجانية",
        StockMovementTypes.Adjustment => "تسوية مخزون",
        StockMovementTypes.ExpiredWriteOff => "إتلاف: منتهي الصلاحية",
        StockMovementTypes.DamagedWriteOff => "إتلاف: تالف",
        StockMovementTypes.UnfitWriteOff => "إتلاف: غير صالح للبيع",
        _ => type
    };

    public static string LevelLabel(StockLevel level) => level switch
    {
        StockLevel.Out => "نفد",
        StockLevel.Low => "ناقص",
        _ => "متوفر"
    };

    /// <summary>Negative once it has expired; 0 on its last day of sale.</summary>
    public static int DaysToExpiry(string expiryDate, DateTime today) =>
        DateTime.TryParseExact(expiryDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry)
            ? (expiry - today.Date).Days : int.MaxValue;

    public static string ExpiryLabel(int daysLeft)
    {
        if (daysLeft < 0)
            return "منتهي الصلاحية";
        foreach (var period in ExpiryPeriods)
        {
            if (daysLeft <= period)
                return $"خلال {period} يوماً";
        }
        return "أكثر من 180 يوماً";
    }

    public static decimal? DailyUse(int soldQuantity, int knownDays) =>
        knownDays < MinimumHistoryDays ? null : Math.Max(0, soldQuantity) / (decimal)knownDays;

    /// <summary>
    /// Units that bring the medicine back to its minimum plus what it sells over <paramref name="coverDays"/>. While its sales
    /// are not known yet, twice the minimum. A suggestion only; nothing is ever ordered from it.
    /// </summary>
    public static int SuggestedOrder(int sellable, int minimum, decimal? dailyUse, int coverDays)
    {
        var target = dailyUse is { } daily ? minimum + (int)Math.Ceiling(daily * coverDays) : 2 * minimum;
        return Math.Max(0, target - Math.Max(0, sellable));
    }

    /// <summary>At its minimum, or gone before <paramref name="coverDays"/> are over.</summary>
    public static bool IsOrderDue(MedicineDemand demand, int coverDays) =>
        demand.Stock.Item.IsListed
        && (demand.Stock.NeedsStock || demand.DaysLeft < coverDays)
        && SuggestedOrder(demand.Stock.SellableQuantity, demand.Stock.Item.MinimumLevel, demand.DailyUse, coverDays) > 0;

    /// <summary>
    /// The best sellers that together make <see cref="FastShare"/> of all units sold. Equal sellers are never split.
    /// </summary>
    public static IReadOnlyList<MedicineDemand> Fast(IEnumerable<MedicineDemand> demand)
    {
        var sold = Sellers(demand);
        var limit = sold.Sum(d => (long)d.SoldQuantity) * FastShare;
        var fast = new List<MedicineDemand>();
        long reached = 0;
        foreach (var row in sold)
        {
            if (reached >= limit && fast[^1].SoldQuantity != row.SoldQuantity)
                break;
            fast.Add(row);
            reached += row.SoldQuantity;
        }
        return fast;
    }

    /// <summary>Sold in the period, but not among the fast ones, and still in stock. Slowest first.</summary>
    public static IReadOnlyList<MedicineDemand> Slow(IReadOnlyCollection<MedicineDemand> demand)
    {
        var fast = Fast(demand).ToHashSet();
        return Sellers(demand).Where(d => !fast.Contains(d) && d.Stock.Quantity > 0).Reverse().ToList();
    }

    /// <summary>In stock with no sale in the whole period. One that arrived during the period has not had its chance yet.</summary>
    public static IReadOnlyList<MedicineDemand> Stagnant(IEnumerable<MedicineDemand> demand, int days) =>
        demand.Where(d => d.Stock.Quantity > 0 && d.SoldQuantity <= 0 && d.KnownDays >= days)
            .OrderByDescending(d => d.Stock.ValueMinor).ThenBy(d => d.Stock.Item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static List<MedicineDemand> Sellers(IEnumerable<MedicineDemand> demand) =>
        demand.Where(d => d.SoldQuantity > 0).OrderByDescending(d => d.SoldQuantity).ThenByDescending(d => d.RevenueMinor)
            .ThenBy(d => d.Stock.Item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}
