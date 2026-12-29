using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;
using Xunit;

namespace Pharmacy.Tests;

public sealed class SaleShortageTests
{
    private const long Cost = 400;
    private const long Price = 1000;
    private static readonly string Expiry = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd");

    [Fact]
    public void Sale_BeyondStock_GoesThrough_AndSettlesFromALaterBatch_AtItsRealCost()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx, 2);
        var sale = Sell(fx, med, 5, fx.Admin, onCredit: true);

        Assert.Equal(5 * Price, sale.NetTotalMinor);
        Assert.Equal(5 * Price, sale.Items.Sum(i => i.LineTotalMinor));
        Assert.Equal(0, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        var shortage = Assert.Single(fx.Sales.GetOpenShortages(fx.Admin.Id));
        Assert.Equal(3, shortage.OpenQuantity);
        Assert.Equal(Cost, shortage.EstimatedUnitCostMinor);
        AssertBooksMatch(fx);

        // The missing purchase arrives at another cost; settle one unit first, then the rest.
        fx.AdjustBatch(med.Id, "NEW", Expiry, 10, 500, StockMovementTypes.PurchaseIn);
        AssertBooksMatch(fx);
        Settle(fx, shortage, "NEW", 1);
        AssertBooksMatch(fx);
        Settle(fx, shortage, "NEW", 2);

        Assert.Empty(fx.Sales.GetOpenShortages(fx.Admin.Id));
        Assert.Equal(7, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        var settled = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(5 * Price, settled.Items.Sum(i => i.LineTotalMinor));
        Assert.Equal(2 * Cost + 3 * 500, settled.Items.Sum(i => i.Quantity * i.UnitCostMinor));
        AssertBooksMatch(fx);

        fx.Sales.VoidSale(sale.Id, "فاتورة خاطئة", fx.Admin.Id);
        Assert.Equal(12, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        AssertBooksMatch(fx);
    }

    [Fact]
    public void Correction_NeedsConsentAndReason_AndNeverGoesNegative()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx, 2);
        Sell(fx, med, 5, fx.Admin);
        var shortage = fx.Sales.GetOpenShortages(fx.Admin.Id).Single();

        Assert.Throws<InvalidOperationException>(() => Settle(fx, shortage, "LOT", 3));
        Assert.Throws<ArgumentException>(() => Settle(fx, shortage, "LOT", 3, correction: 3));
        Settle(fx, shortage, "LOT", 3, correction: 3, reason: "خطأ في الجرد");

        Assert.Equal(0, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Empty(fx.Sales.GetOpenShortages(fx.Admin.Id));
        AssertBooksMatch(fx);
    }

    [Fact]
    public void ReturnedItemResoldBeforeItsReturnWasRecorded_SettlesFromTheReturn_WithoutCorrection()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx, 1);
        var first = Sell(fx, med, 1, fx.Admin);
        // The customer brought it back, nobody recorded it, and it was sold again.
        Sell(fx, med, 1, fx.Admin);
        var shortage = fx.Sales.GetOpenShortages(fx.Admin.Id).Single();

        Return(fx, first, resellable: 1);
        Settle(fx, shortage, "LOT", 1);

        Assert.Equal(0, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Empty(fx.Sales.GetOpenShortages(fx.Admin.Id));
        AssertBooksMatch(fx);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturnBeforeSettlement_ShrinksTheShortage_AndTheRestSettlesWhole(bool quick)
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx, 0);
        var sale = Sell(fx, med, 4, fx.Admin);
        if (quick)
            fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
            {
                ActingUserId = fx.Admin.Id,
                ClientRequestId = Guid.NewGuid().ToString(),
                Reason = "إرجاع",
                RefundMethod = PaymentMethods.Cash,
                Lines = [new QuickSaleReturnMedicineRequest { MedicineId = med.Id, ResellableQuantity = 1 }]
            });
        else
            Return(fx, sale, resellable: 1);

        var shortage = fx.Sales.GetOpenShortages(fx.Admin.Id).Single();
        Assert.Equal(3, shortage.OpenQuantity);
        Assert.Equal(0, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        AssertBooksMatch(fx);

        fx.AdjustBatch(med.Id, "NEW", Expiry, 10, 500, StockMovementTypes.PurchaseIn);
        Assert.Throws<InvalidOperationException>(() => Settle(fx, shortage, "NEW", 1));
        Settle(fx, shortage, "NEW", 3);
        Assert.Equal(7, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        AssertBooksMatch(fx);
    }

    [Fact]
    public void VoidingAnUnsettledSale_ClosesTheShortage()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx, 2);
        var sale = Sell(fx, med, 5, fx.Admin, onCredit: true);
        fx.Sales.VoidSale(sale.Id, "فاتورة خاطئة", fx.Admin.Id);

        Assert.Equal(2, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Empty(fx.Sales.GetOpenShortages(fx.Admin.Id));
        AssertBooksMatch(fx);
    }

    [Fact]
    public void Limit_CountsTheMedicineAcrossLines_AndExpiredStockStillBlocks()
    {
        using var fx = new TestDatabaseFixture();
        var med = Stock(fx, 0);
        Assert.Throws<InvalidOperationException>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 120 * Price,
            Items =
            [
                new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 60, UnitPriceMinor = Price },
                new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 60, UnitPriceMinor = Price }
            ]
        }));

        fx.AdjustBatch(med.Id, "OLD", DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"), 5, Cost, StockMovementTypes.PurchaseIn);
        Assert.Throws<InvalidOperationException>(() => Sell(fx, med, 1, fx.Admin));
        Assert.Empty(fx.Sales.GetOpenShortages(fx.Admin.Id));
    }

    [Fact]
    public void OnlyTheManagerAndThoseGranted_SeeAndSettle_ButNotTheirOwnSale()
    {
        foreach (var role in new[] { UserRoles.Cashier, UserRoles.Warehouse, UserRoles.Purchasing, UserRoles.DebtCollector, UserRoles.AssistantManager })
            Assert.DoesNotContain(AppNavKeys.SaleShortages, AppNavKeys.Parse(AppNavKeys.DefaultsCsvForRole(role)));

        using var fx = new TestDatabaseFixture();
        var tabs = string.Join(',', AppNavKeys.Pos, AppNavKeys.Inventory, AppNavKeys.InventoryCount, AppNavKeys.Notifications);
        var plain = fx.Users.Create("plain", "1234", "بائع", UserRoles.Cashier, allowedTabs: tabs, actingUserId: fx.Admin.Id);
        var granted = fx.Users.Create("granted", "1234", "أمين", UserRoles.Cashier,
            allowedTabs: tabs + "," + AppNavKeys.SaleShortages, actingUserId: fx.Admin.Id);
        var med = Stock(fx, 0);
        fx.AdjustBatch(med.Id, "NEW", Expiry, 1, Cost, StockMovementTypes.PurchaseIn);
        Sell(fx, med, 2, plain);
        Sell(fx, med, 1, granted);
        fx.AdjustBatch(med.Id, "NEW", Expiry, 10, Cost, StockMovementTypes.PurchaseIn);

        var notifications = new NotificationService(fx.Factory);
        notifications.Refresh(force: true);
        int Alerts(User user) => notifications.List(user.Id, new NotificationQuery(NotificationStates.Active), 1000).Count(n => n.Type == NotificationTypes.SaleShortage);
        Assert.Equal(0, Alerts(plain));
        Assert.Equal(2, Alerts(granted));
        Assert.Equal(2, Alerts(fx.Admin));

        Assert.ThrowsAny<Exception>(() => fx.Sales.GetOpenShortages(plain.Id));
        var open = fx.Sales.GetOpenShortages(granted.Id);
        var own = open.Single(s => s.CashierUserId == granted.Id);
        var other = open.Single(s => s.CashierUserId == plain.Id);
        Assert.Equal(SaleShortageRules.OwnSaleMessage,
            Assert.Throws<InvalidOperationException>(() => Settle(fx, own, "NEW", 1, user: granted)).Message);
        Assert.ThrowsAny<Exception>(() => Settle(fx, other, "NEW", 1, user: plain));
        Settle(fx, other, "NEW", 1, user: granted);
        Settle(fx, own, "NEW", 1);

        notifications.Refresh(force: true);
        Assert.Equal(0, Alerts(fx.Admin));
    }

    [Fact]
    public void Migration40_GrantsThePermissionToTheManagerOnly()
    {
        using var fx = new TestDatabaseFixture();
        var user = fx.Users.Create("c1", "1234", "بائع", UserRoles.Cashier, allowedTabs: "pos,inventory", actingUserId: fx.Admin.Id);
        using (var conn = fx.Factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Users SET AllowedTabs = 'pos,users' WHERE Role = 'Admin'; DELETE FROM SchemaMigrations WHERE Version >= 40;";
            cmd.ExecuteNonQuery();
        }
        fx.Initializer.Initialize();
        Assert.Contains(AppNavKeys.SaleShortages, fx.Users.GetById(fx.Admin.Id)!.AllowedTabs);
        Assert.DoesNotContain(AppNavKeys.SaleShortages, fx.Users.GetById(user.Id)!.AllowedTabs);
    }

    private static Medicine Stock(TestDatabaseFixture fx, int quantity)
    {
        // The books are compared with the batches only once the cashbox is open.
        new CashboxRepository(fx.Factory, fx.UnitOfWork).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 0, ActingUserId = fx.Admin.Id, ClientRequestId = Guid.NewGuid().ToString()
        });
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء", SalePriceMinor = Price, DefaultPurchasePriceMinor = Cost, IsActive = true, Unit = "علبة"
        });
        if (quantity > 0)
            fx.AdjustBatch(med.Id, "LOT", Expiry, quantity, Cost, StockMovementTypes.PurchaseIn);
        return med;
    }

    private static Sale Sell(TestDatabaseFixture fx, Medicine med, int quantity, User cashier, bool onCredit = false) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = cashier.Id,
            // Only an unpaid sale can be voided.
            CustomerId = onCredit ? fx.SaveCustomer(new Customer { Name = "عميل" }).Id : null,
            PaidAmountMinor = onCredit ? 0 : quantity * Price,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = quantity, UnitPriceMinor = Price }]
        });

    private static void Return(TestDatabaseFixture fx, Sale sale, int resellable) =>
        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString(),
            Reason = "إرجاع",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items.Single().Id, ResellableQuantity = resellable }]
        });

    private static void Settle(TestDatabaseFixture fx, SaleShortage shortage, string batchNumber, int quantity,
        int correction = 0, string? reason = null, User? user = null) =>
        fx.Sales.SettleShortage(new SaleShortageSettleRequest
        {
            ShortageId = shortage.Id,
            BatchId = fx.Medicines.GetBatchesForMedicine(shortage.MedicineId, includeEmpty: true).Single(b => b.BatchNumber == batchNumber).Id,
            Quantity = quantity,
            CorrectionQuantity = correction,
            Reason = reason,
            ActingUserId = (user ?? fx.Admin).Id
        });

    /// <summary>Inventory account equals the batches, less what was sold and still has no batch.</summary>
    private static void AssertBooksMatch(TestDatabaseFixture fx)
    {
        var report = new AccountingReportRepository(fx.Factory).CheckIntegrity();
        Assert.True(report.Findings.All(f => f.Code == "OK"), string.Join(" | ", report.Findings.Select(f => f.Message)));
    }
}
