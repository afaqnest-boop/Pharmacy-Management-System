using Pharmacy.Core.Entities;
using Pharmacy.Core.Medicines;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Services;
using Xunit;

namespace Pharmacy.Tests;

public sealed class MedicineRegistrationTests
{
    [Fact]
    public void Register_NewMedicine_SavesCatalog_WithZeroStock()
    {
        using var fx = new TestDatabaseFixture();
        var reg = new MedicineRegistrationService(fx.Medicines);

        var saved = reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Panadol",
            Strength = "500mg",
            Unit = "Tablets",
            SalePriceMinor = 300,
            DefaultPurchasePriceMinor = 0,
            ReorderLevel = 10,
            IsActive = true
        });

        Assert.False(string.IsNullOrWhiteSpace(saved.Id));
        var loaded = fx.Medicines.GetById(saved.Id)!;
        Assert.Equal("Panadol", loaded.ArabicName);
        Assert.Equal("500mg", loaded.Strength);
        Assert.Equal("Tablets", loaded.Unit);
        Assert.Equal(300, loaded.SalePriceMinor);
        Assert.Equal(0, loaded.TotalQuantity);
        Assert.Empty(fx.Medicines.GetBatchesForMedicine(saved.Id, includeEmpty: true));
        Assert.Empty(fx.Purchases.GetRecent(10));
    }

    [Fact]
    public void Register_RequiresArabicName()
    {
        using var fx = new TestDatabaseFixture();
        var reg = new MedicineRegistrationService(fx.Medicines);

        var ex = Assert.Throws<ArgumentException>(() => reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "   ",
            SalePriceMinor = 100
        }));
        Assert.Contains("اسم الدواء", ex.Message);
    }

    [Fact]
    public void Register_RejectsNegativeSalePrice()
    {
        Assert.Throws<ArgumentException>(() => MedicineRegistrationRules.ValidateForRegistration(
            "Test", salePriceMinor: -1, purchasePriceMinor: 0, reorderLevel: 0, barcode: null));
    }

    [Fact]
    public void Register_AllowsOptionalBarcode_AndPreventsDuplicates()
    {
        using var fx = new TestDatabaseFixture();
        var reg = new MedicineRegistrationService(fx.Medicines);

        var first = reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Medicine A",
            Barcode = "BC-100",
            SalePriceMinor = 200,
            Unit = "أقراص"
        });
        Assert.Equal("BC-100", first.Barcode);
        Assert.Equal(0, fx.Medicines.GetById(first.Id)!.TotalQuantity);

        var withoutBarcode = reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Medicine B",
            Barcode = null,
            SalePriceMinor = 250,
            Unit = "أقراص"
        });
        Assert.Null(withoutBarcode.Barcode);

        var dup = Assert.Throws<ArgumentException>(() => reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Medicine C",
            Barcode = "BC-100",
            SalePriceMinor = 300,
            Unit = "أقراص"
        }));
        Assert.Contains("الباركود", dup.Message);
    }

    [Fact]
    public void Register_AllowsSimilarNames_WithoutBlocking()
    {
        using var fx = new TestDatabaseFixture();
        var reg = new MedicineRegistrationService(fx.Medicines);

        reg.RegisterOrUpdate(new Medicine { ArabicName = "Panadol", Strength = "500mg", SalePriceMinor = 300, Unit = "Tablets" });
        var second = reg.RegisterOrUpdate(new Medicine { ArabicName = "Panadol Extra", Strength = "650mg", SalePriceMinor = 400, Unit = "Tablets" });

        Assert.Equal(2, reg.GetActiveCatalog().Count);
        Assert.Contains(reg.GetActiveCatalog(), m => m.Id == second.Id);
    }

    [Fact]
    public void RegisteredMedicine_AppearsInPurchaseCatalog_Immediately()
    {
        using var fx = new TestDatabaseFixture();
        var reg = new MedicineRegistrationService(fx.Medicines);

        var panadol = reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Panadol",
            Strength = "500mg",
            Unit = "Tablets",
            SalePriceMinor = 300
        });

        var catalog = reg.GetActiveCatalog();
        Assert.Contains(catalog, m => m.Id == panadol.Id && m.ArabicName == "Panadol");
    }

    [Fact]
    public void Receive_RegisteredMedicine_UpdatesStock_Batch_AndSupplier_WithoutDuplication()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.Suppliers.Save(new Supplier { Name = "مورد الاختبار" });
        var reg = new MedicineRegistrationService(fx.Medicines);
        var receiving = new PurchaseReceivingService(fx.Purchases);

        var panadol = reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Panadol",
            Strength = "500mg",
            Unit = "Tablets",
            SalePriceMinor = 300,
            DefaultPurchasePriceMinor = 200
        });
        Assert.Equal(0, fx.Medicines.GetById(panadol.Id)!.TotalQuantity);

        var purchase = receiving.Receive(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            SupplierInvoiceRef = "TEST-INV-001",
            RecordedByUserId = admin.Id,
            PaidAmountMinor = 0,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = panadol.Id,
                    BatchNumber = "PAN-2026-A",
                    ExpiryDate = "2027-06-30",
                    Quantity = 50,
                    UnitCostMinor = 200,
                    UnitSalePriceMinor = 300
                }
            ]
        });

        Assert.Equal(10_000, purchase.TotalCostMinor);
        Assert.Equal("TEST-INV-001", purchase.SupplierInvoiceRef);

        var after = fx.Medicines.GetById(panadol.Id)!;
        Assert.Equal(50, after.TotalQuantity);
        Assert.Equal(300, after.SalePriceMinor);

        var batches = fx.Medicines.GetBatchesForMedicine(panadol.Id);
        Assert.Single(batches);
        Assert.Equal("PAN-2026-A", batches[0].BatchNumber);
        Assert.Equal("2027-06-30", batches[0].ExpiryDate);
        Assert.Equal(50, batches[0].QuantityRemaining);
        Assert.Equal(200, batches[0].UnitCostMinor);

        var supplierAfter = fx.Suppliers.GetById(supplier.Id)!;
        Assert.Equal(10_000, supplierAfter.BalanceMinor);

        // Second receive of same batch must add qty, not create duplicate batch row
        receiving.Receive(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            SupplierInvoiceRef = "TEST-INV-002",
            RecordedByUserId = admin.Id,
            PaidAmountMinor = 0,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = panadol.Id,
                    BatchNumber = "PAN-2026-A",
                    ExpiryDate = "2027-06-30",
                    Quantity = 10,
                    UnitCostMinor = 200,
                    UnitSalePriceMinor = 300
                }
            ]
        });

        batches = fx.Medicines.GetBatchesForMedicine(panadol.Id);
        Assert.Single(batches);
        Assert.Equal(60, batches[0].QuantityRemaining);
        Assert.Equal(60, fx.Medicines.GetById(panadol.Id)!.TotalQuantity);
    }

    [Fact]
    public void RegisterThenReceive_PersistsAcrossNewConnection()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy-med-persist-{Guid.NewGuid():N}.db");
        try
        {
            string medicineId;
            string purchaseId;
            string supplierId;

            using (var fx = new TestDatabaseFixture(dbPath, deleteOnDispose: false))
            {
                var admin = fx.Users.Authenticate("admin", "1234")!;
                var supplier = fx.Suppliers.Save(new Supplier { Name = "مورد الاختبار" });
                supplierId = supplier.Id;
                var reg = new MedicineRegistrationService(fx.Medicines);
                var receiving = new PurchaseReceivingService(fx.Purchases);

                var panadol = reg.RegisterOrUpdate(new Medicine
                {
                    ArabicName = "Panadol",
                    Strength = "500mg",
                    Unit = "Tablets",
                    SalePriceMinor = 300
                });
                medicineId = panadol.Id;

                var purchase = receiving.Receive(new PurchaseCreateRequest
                {
                    SupplierId = supplier.Id,
                    SupplierInvoiceRef = "TEST-INV-001",
                    RecordedByUserId = admin.Id,
                    PaidAmountMinor = 4000,
                    ClientRequestId = Guid.NewGuid().ToString("D"),
                    Items =
                    [
                        new PurchaseCreateItemRequest
                        {
                            MedicineId = panadol.Id,
                            BatchNumber = "PAN-2026-A",
                            ExpiryDate = "2027-06-30",
                            Quantity = 50,
                            UnitCostMinor = 200,
                            UnitSalePriceMinor = 300
                        }
                    ]
                });
                purchaseId = purchase.Id;
            }

            // Simulate application restart with a new connection to the same file
            using (var fx = new TestDatabaseFixture(dbPath, deleteOnDispose: true))
            {
                var med = fx.Medicines.GetById(medicineId)!;
                Assert.Equal("Panadol", med.ArabicName);
                Assert.Equal(50, med.TotalQuantity);

                var batches = fx.Medicines.GetBatchesForMedicine(medicineId);
                Assert.Single(batches);
                Assert.Equal("PAN-2026-A", batches[0].BatchNumber);
                Assert.Equal("2027-06-30", batches[0].ExpiryDate);

                var purchase = fx.Purchases.GetById(purchaseId)!;
                Assert.Equal("TEST-INV-001", purchase.SupplierInvoiceRef);
                Assert.Equal(10_000, purchase.TotalCostMinor);
                Assert.Equal(4000, purchase.PaidAmountMinor);
                Assert.Equal(6000, purchase.RemainingMinor);

                var supplier = fx.Suppliers.GetById(supplierId)!;
                Assert.Equal(6000, supplier.BalanceMinor);
            }
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Register_DoesNotCreatePurchaseOrSupplierDebt()
    {
        using var fx = new TestDatabaseFixture();
        var supplierBefore = fx.Suppliers.Save(new Supplier { Name = "مورد ثابت", BalanceMinor = 0 });
        var reg = new MedicineRegistrationService(fx.Medicines);

        reg.RegisterOrUpdate(new Medicine
        {
            ArabicName = "Panadol",
            Strength = "500mg",
            Unit = "Tablets",
            SalePriceMinor = 300
        });

        Assert.Empty(fx.Purchases.GetRecent(20));
        Assert.Equal(0, fx.Suppliers.GetById(supplierBefore.Id)!.BalanceMinor);
    }
}
