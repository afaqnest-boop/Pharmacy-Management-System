namespace Pharmacy.Core.Entities;

public sealed class Purchase
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PharmacyId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string? SupplierId { get; set; }
    public string? SupplierName { get; set; }
    public string? SupplierInvoiceRef { get; set; }
    public string PurchaseDateUtc { get; set; } = string.Empty;
    public long TotalCostMinor { get; set; }
    public string? Notes { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public string? RecordedByFullName { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public List<PurchaseItem> Items { get; set; } = [];
}

public sealed class PurchaseItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string PurchaseId { get; set; } = string.Empty;
    public string MedicineId { get; set; } = string.Empty;
    public string MedicineArabicName { get; set; } = string.Empty;
    public string BatchId { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty; // yyyy-MM-dd
    public int Quantity { get; set; }
    public long UnitCostMinor { get; set; }
    public long LineTotalMinor { get; set; }
}

public sealed class PurchaseCreateRequest
{
    public string? SupplierId { get; set; }
    public string? SupplierInvoiceRef { get; set; }
    public string? Notes { get; set; }
    public string RecordedByUserId { get; set; } = string.Empty;
    public DateTime? PurchaseDateUtcOverride { get; set; }
    public List<PurchaseCreateItemRequest> Items { get; set; } = [];
}

public sealed class PurchaseCreateItemRequest
{
    public string MedicineId { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public string ExpiryDate { get; set; } = string.Empty; // yyyy-MM-dd
    public int Quantity { get; set; }
    public long UnitCostMinor { get; set; }
}
