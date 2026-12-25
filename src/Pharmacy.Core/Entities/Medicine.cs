namespace Pharmacy.Core.Entities;

public sealed class Medicine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Code { get; set; } = string.Empty;
    public string? Barcode { get; set; }
    public string ArabicName { get; set; } = string.Empty;
    public string? ScientificName { get; set; }
    public string? Category { get; set; }
    /// <summary>Dosage strength such as 500mg (optional catalog attribute).</summary>
    public string? Strength { get; set; }
    /// <summary>Dosage form / packaging unit such as أقراص، كبسول، شراب.</summary>
    public string Unit { get; set; } = "أقراص";
    public long DefaultPurchasePriceMinor { get; set; }
    public long SalePriceMinor { get; set; }
    public int ReorderLevel { get; set; } = 10;
    public bool IsActive { get; set; } = true;
    public long RowVersion { get; set; } = 1;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
    public string? DeletedAtUtc { get; set; }

    // Computed inventory read-model fields
    public int TotalQuantity { get; set; }
    public string? NearestExpiryDate { get; set; }

    /// <summary>Active packaging units (حبة / باكت / كرتون…). Filled for sync / UI; not a Medicines column.</summary>
    public List<MedicineUnit>? PackagingUnits { get; set; }
}

public sealed class MedicineBatch
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string MedicineId { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty; // yyyy-MM-dd
    public int QuantityRemaining { get; set; }
    public long UnitCostMinor { get; set; }
    public long RowVersion { get; set; } = 1;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;

    // Joined display fields
    public string? MedicineCode { get; set; }
    public string? MedicineArabicName { get; set; }
    public string? MedicineBarcode { get; set; }
}
