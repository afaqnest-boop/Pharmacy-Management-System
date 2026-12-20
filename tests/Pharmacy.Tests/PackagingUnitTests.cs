using System.Text.Json;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Core.Inventory;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class PackagingUnitTests
{
    [Fact]
    public void PackAndCarton_ConvertToBase_Exactly()
    {
        Assert.Equal(10, PackagingUnitRules.ToBaseQuantity(1, 10));
        Assert.Equal(30, PackagingUnitRules.ToBaseQuantity(3, 10));
        Assert.Equal(100, PackagingUnitRules.ToBaseQuantity(1, 100));
        Assert.Equal(240, PackagingUnitRules.ToBaseQuantity(2, 120));
        Assert.Equal(1500L, PackagingUnitRules.ToBaseUnitPrice(15000, 10));
        Assert.ThrowsAny<ArgumentException>(() => PackagingUnitRules.ToBaseQuantity(1, 0));
    }

    [Fact]
    public void PurchaseReceive_PackQty_AddsBaseToBatch()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var units = new MedicineUnitRepository(fx.Factory, fx.UnitOfWork);

        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء عبوة",
            Barcode = "PACK-PUR-1",
            DefaultPurchasePriceMinor = 100,
            SalePriceMinor = 200,
            ReorderLevel = 5
        });
        units.ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 10), (PackagingUnitNames.Carton, 100)], fx.Admin.Id);

        // Receive 2 باكت @ 1000 minor each → 20 حبة @ 100 minor/base
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد العبوة" });
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "LOT-P1",
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = 2,
                    PackagingUnitNameAr = PackagingUnitNames.Pack,
                    PackagingFactor = 10,
                    UnitCostMinor = 1000,
                    UnitSalePriceMinor = 2000
                }
            ]
        });

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Single(batches);
        Assert.Equal(20, batches[0].QuantityRemaining);
        Assert.Equal(100, batches[0].UnitCostMinor);
        Assert.Equal(200, fx.Medicines.GetById(med.Id)!.SalePriceMinor);
    }

    [Fact]
    public void PosCheckout_PackQty_DeductsBase_Fefo()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var units = new MedicineUnitRepository(fx.Factory, fx.UnitOfWork);

        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "بيع بالباكت",
            Barcode = "PACK-POS-1",
            DefaultPurchasePriceMinor = 50,
            SalePriceMinor = 100,
            ReorderLevel = 5
        });
        units.ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 10)], fx.Admin.Id);

        fx.AdjustBatch(
            med.Id, "LOT-S1", DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
            quantityDelta: 50, unitCostMinor: 50,
            movementType: StockMovementTypes.PurchaseIn, notes: "seed");

        // Sell 2 باكت @ 1000 minor/pack (= 100/حبة) → deduct 20 حبة
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = 2000,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new SaleCheckoutItemRequest
                {
                    MedicineId = med.Id,
                    Quantity = 2,
                    PackagingUnitNameAr = PackagingUnitNames.Pack,
                    PackagingFactor = 10,
                    UnitPriceMinor = 1000
                }
            ]
        });

        Assert.Equal(2000, sale.NetTotalMinor);
        Assert.Equal(20, sale.Items.Sum(i => i.Quantity));
        Assert.Equal(PackagingUnitNames.Pack, sale.Items[0].PackagingUnitNameAr);
        Assert.Equal(30, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void InventoryCount_VarianceUsesBase_AfterPackEntryMath()
    {
        // Counted packs → base via rules; Complete path already tested in InventoryCountTests.
        var countedBase = PackagingUnitRules.CountedToBase(enteredCounted: 3, factorToBase: 10);
        Assert.Equal(30, countedBase);
        Assert.Equal(-5, InventoryShortageCapPolicy.CapShortageAtBook(bookQty: 35, countedQty: countedBase));
    }

    [Fact]
    public void Migration13_SeedsBaseUnit_Idempotent()
    {
        using var fx = new TestDatabaseFixture();
        var units = new MedicineUnitRepository(fx.Factory, fx.UnitOfWork);
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "وحدة أساسية",
            Barcode = "PACK-BASE-1",
            DefaultPurchasePriceMinor = 10,
            SalePriceMinor = 20
        });

        var list = units.ListForMedicine(med.Id);
        Assert.Contains(list, u => u.UnitNameAr == PackagingUnitNames.Base && u.FactorToBase == 1);

        fx.Initializer.Initialize();
        list = units.ListForMedicine(med.Id);
        Assert.Single(list, u => u.UnitNameAr == PackagingUnitNames.Base);
    }

    [Fact]
    public void PackagingPull_AppliesNewerFactor_AndSecondApplyIsIdempotent()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "تعبئة مزامنة",
            SalePriceMinor = 100,
            IsActive = true
        });
        var payload = new MedicinePackagingPayload
        {
            MedicineId = med.Id,
            UpdatedAtUtc = "2099-01-01T00:00:00.000Z",
            Units =
            [
                new MedicineUnit { UnitNameAr = PackagingUnitNames.Base, FactorToBase = 1, SortOrder = 0 },
                new MedicineUnit { UnitNameAr = PackagingUnitNames.Pack, FactorToBase = 12, SortOrder = 1 }
            ]
        };
        var ev = new SyncPullEvent
        {
            EventId = Guid.NewGuid().ToString("D"),
            AggregateType = SyncAggregateTypes.MedicinePackaging,
            AggregateId = med.Id,
            Operation = SyncOperations.Upsert,
            PayloadJson = JsonSerializer.Serialize(payload),
            UpdatedAtUtc = payload.UpdatedAtUtc
        };
        fx.SyncRepo.ApplyPulledEvents([ev], null);
        fx.SyncRepo.ApplyPulledEvents([ev], null);

        var units = new MedicineUnitRepository(fx.Factory, fx.UnitOfWork).ListForMedicine(med.Id);
        Assert.Contains(units, u => u.UnitNameAr == PackagingUnitNames.Pack && u.FactorToBase == 12 && u.IsActive);
        Assert.Single(units, u => u.UnitNameAr == PackagingUnitNames.Pack);
    }
}
