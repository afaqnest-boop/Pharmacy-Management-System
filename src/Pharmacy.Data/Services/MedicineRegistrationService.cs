using Pharmacy.Core.Entities;
using Pharmacy.Core.Medicines;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Services;

/// <summary>
/// Application service for medicine catalog registration.
/// Does not create purchase invoices, supplier debt, or stock movements.
/// </summary>
public sealed class MedicineRegistrationService
{
    private readonly MedicineRepository _medicines;

    public MedicineRegistrationService(MedicineRepository medicines)
    {
        _medicines = medicines;
    }

    /// <summary>
    /// Registers or updates a medicine catalog row. Initial stock remains zero
    /// unless stock is later received via Purchase Receiving or manual adjustment.
    /// </summary>
    public Medicine RegisterOrUpdate(Medicine medicine, string? actingUserId = null)
    {
        MedicineRegistrationRules.ValidateForRegistration(
            medicine.ArabicName,
            medicine.SalePriceMinor,
            medicine.DefaultPurchasePriceMinor,
            medicine.ReorderLevel,
            medicine.Barcode);

        if (string.IsNullOrWhiteSpace(medicine.Unit))
            medicine.Unit = "أقراص";

        medicine.IsActive = true;
        return _medicines.Save(medicine, actingUserId);
    }

    public IReadOnlyList<Medicine> GetActiveCatalog(string? search = null) =>
        _medicines.Search(search, activeOnly: true);

    public Medicine? GetById(string medicineId) => _medicines.GetById(medicineId);
}
