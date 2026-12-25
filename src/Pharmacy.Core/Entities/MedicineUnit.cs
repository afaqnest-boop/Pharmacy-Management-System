namespace Pharmacy.Core.Entities;

/// <summary>
/// Packaging unit for a medicine. Stock is ALWAYS stored in base units (حبة).
/// Rule: every <see cref="FactorToBase"/> converts directly to حبة — never nest
/// carton→pack→حبة. Example: باكت=10, كرتون=100 both mean pills.
/// </summary>
public sealed class MedicineUnit
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string MedicineId { get; set; } = string.Empty;
    public string UnitNameAr { get; set; } = string.Empty;
    /// <summary>How many base units (حبة) one of this unit equals. Must be ≥ 1.</summary>
    public int FactorToBase { get; set; } = 1;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Optional purchase price for one of this unit. Null (or ≤ 0) = base price × <see cref="FactorToBase"/>.</summary>
    public long? PurchasePriceMinor { get; set; }
    /// <summary>Optional sale price for one of this unit. Null (or ≤ 0) = base price × <see cref="FactorToBase"/>.</summary>
    public long? SalePriceMinor { get; set; }
}

/// <summary>Well-known Arabic packaging names seeded as suggestions.</summary>
public static class PackagingUnitNames
{
    public const string Base = "حبة";
    public const string Pack = "باكت";
    public const string Carton = "كرتون";

    public static readonly string[] Common = [Base, Pack, Carton];
}
