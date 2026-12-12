using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Services;
using Xunit;

namespace Pharmacy.Tests;

/// <summary>
/// Service-layer regression for the POS F9 checkout scenario that previously crashed
/// in CheckoutDialog before CompleteSale ran (so stock must stay unchanged until a real sale).
/// </summary>
public sealed class PosCheckoutRegressionTests
{
    [Fact]
    public void PanadolCart_WalkInFullPayment_CompletesWithoutCustomer()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var checkout = new SalesCheckoutService(fx.Sales);

        var med = fx.Medicines.Save(new Medicine
        {
            ArabicName = "Panadol",
            Strength = "500mg",
            Unit = "Tablets",
            SalePriceMinor = Money.FromDecimal(3.00m),
            IsActive = true
        });
        fx.Medicines.AddOrAdjustBatch(
            med.Id, "PAN-UI", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            50, Money.FromDecimal(2.00m), StockMovementTypes.PurchaseIn, null);

        var sale = checkout.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(6.00m),
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new SaleCheckoutItemRequest
                {
                    MedicineId = med.Id,
                    Quantity = 2,
                    UnitPriceMinor = Money.FromDecimal(3.00m)
                }
            ]
        });

        Assert.Equal(Money.FromDecimal(6.00m), sale.NetTotalMinor);
        Assert.Equal(SalePaymentStatuses.Paid, sale.PaymentStatus);
        Assert.Null(sale.CustomerId);
        Assert.Equal(48, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void FailedUnderpaymentWithoutCustomer_DoesNotCreateSaleOrTouchStock()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var checkout = new SalesCheckoutService(fx.Sales);

        var med = fx.Medicines.Save(new Medicine
        {
            ArabicName = "Panadol",
            SalePriceMinor = Money.FromDecimal(3.00m),
            IsActive = true,
            Unit = "Tablets"
        });
        fx.Medicines.AddOrAdjustBatch(
            med.Id, "PAN-FAIL", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            50, Money.FromDecimal(2.00m), StockMovementTypes.PurchaseIn, null);

        Assert.Throws<ArgumentException>(() => checkout.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = Money.FromDecimal(1.00m), // underpay, no customer
            Items =
            [
                new SaleCheckoutItemRequest
                {
                    MedicineId = med.Id,
                    Quantity = 2,
                    UnitPriceMinor = Money.FromDecimal(3.00m)
                }
            ]
        }));

        Assert.Empty(fx.Sales.GetRecent(10));
        Assert.Equal(50, fx.Medicines.GetById(med.Id)!.TotalQuantity);
    }

    [Fact]
    public void ComputeCheckoutPayment_WalkInDefaultsFullPay_MatchesDialogDefaults()
    {
        var totals = SalePaymentRules.ComputeCheckoutPayment(
            netTotalMinor: Money.FromDecimal(6.00m),
            paidOrTenderedMinor: Money.FromDecimal(6.00m),
            hasCustomer: false);

        Assert.Equal(SalePaymentStatuses.Paid, totals.PaymentStatus);
        Assert.Equal(0, totals.RemainingMinor);
        Assert.Equal(Money.FromDecimal(6.00m), totals.AppliedPaidMinor);
    }
}
