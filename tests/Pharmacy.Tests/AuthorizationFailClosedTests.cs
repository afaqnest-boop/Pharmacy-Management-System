using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class AuthorizationFailClosedTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingUser_IsRejected_AndDoesNotWrite(string? userId)
    {
        using var fx = new TestDatabaseFixture();
        Assert.Throws<InvalidOperationException>(() => SaveBlocked(fx, userId));
        Assert.Null(fx.Medicines.FindByBarcode("AUTH-MISSING"));

        var med = fx.SaveMedicine(new Medicine { ArabicName = "مسموح", SalePriceMinor = 100, Barcode = "AUTH-OK" });
        fx.AdjustBatch(med.Id, "B", DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"), 4, 10, StockMovementTypes.Adjustment, null);
        Assert.Throws<ArgumentException>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = userId ?? "",
            PaidAmountMinor = 100,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 100 }]
        }));
        Assert.Equal(4, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void UnknownUser_IsRejected_AndDoesNotWrite()
    {
        using var fx = new TestDatabaseFixture();
        var unknown = Guid.NewGuid().ToString("D");
        Assert.Throws<InvalidOperationException>(() => SaveBlocked(fx, unknown));
        Assert.Null(fx.Medicines.FindByBarcode("AUTH-UNKNOWN"));

        var med = fx.SaveMedicine(new Medicine { ArabicName = "مخزون", SalePriceMinor = 100, Barcode = "AUTH-STOCK" });
        fx.AdjustBatch(med.Id, "B", DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"), 4, 10, StockMovementTypes.Adjustment, null);
        Assert.Throws<InvalidOperationException>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = unknown,
            PaidAmountMinor = 100,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 100 }]
        }));
        Assert.Equal(4, fx.Medicines.GetById(med.Id)!.TotalQuantity);

        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        Assert.Throws<InvalidOperationException>(() => counts.Start(new InventoryCountStartRequest
        {
            Name = "مجهول",
            CreatedByUserId = unknown
        }));
    }

    [Fact]
    public void InactiveUser_IsRejected_AndDoesNotWrite()
    {
        using var fx = new TestDatabaseFixture();
        var cashier = fx.Users.Create("inactive1", "1234", "كاشير متوقف", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        fx.Users.Update(cashier.Id, cashier.FullName, cashier.Role, isActive: false, actingUserId: fx.Admin.Id);

        Assert.Throws<InvalidOperationException>(() => SaveBlocked(fx, cashier.Id, "AUTH-INACTIVE"));
        Assert.Null(fx.Medicines.FindByBarcode("AUTH-INACTIVE"));

        var med = fx.SaveMedicine(new Medicine { ArabicName = "للبيع", SalePriceMinor = 100, Barcode = "AUTH-SALE" });
        fx.AdjustBatch(med.Id, "B", DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd"), 4, 10, StockMovementTypes.Adjustment, null);
        Assert.Throws<InvalidOperationException>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = cashier.Id,
            PaidAmountMinor = 100,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 100 }]
        }));
        Assert.Equal(4, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void Cashier_IsNotTreatedAsAdmin_ForInventoryWrite()
    {
        using var fx = new TestDatabaseFixture();
        var cashier = fx.Users.Create("cashier-auth", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => SaveBlocked(fx, cashier.Id, "AUTH-CASHIER"));
        Assert.Null(fx.Medicines.FindByBarcode("AUTH-CASHIER"));
    }

    private static void SaveBlocked(TestDatabaseFixture fx, string? userId, string barcode = "AUTH-MISSING")
    {
        fx.Medicines.Save(new Medicine
        {
            ArabicName = "عملية مرفوضة",
            SalePriceMinor = 100,
            Barcode = barcode
        }, userId);
    }
}
