using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Services;
using Xunit;

namespace Pharmacy.Tests;

public sealed class SalesCustomersAndPaymentsTests
{
    private static (TestDatabaseFixture Fx, User Admin, Medicine Medicine, Customer Customer) ArrangeStock(int qty = 100)
    {
        var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var medicine = fx.Medicines.Save(new Medicine
        {
            ArabicName = "Amoxicillin",
            Unit = "علبة",
            SalePriceMinor = 1000,
            DefaultPurchasePriceMinor = 600,
            IsActive = true
        });
        fx.Medicines.AddOrAdjustBatch(
            medicine.Id, "BATCH-S1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            qty, 600, StockMovementTypes.PurchaseIn, "test stock");
        var customer = fx.Customers.Save(new Customer { Name = "محمد أحمد", Phone = "0911111111" });
        return (fx, admin, medicine, customer);
    }

    private static SaleCheckoutRequest SaleReq(User admin, Medicine med, int qty, long unitPrice, long paid, string? customerId = null, string? clientRequestId = null) =>
        new()
        {
            CustomerId = customerId,
            CashierUserId = admin.Id,
            PaidAmountMinor = paid,
            ClientRequestId = clientRequestId,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = unitPrice }]
        };

    [Fact]
    public void Sale_OneAndMultipleMedicines_TotalsAndFefo()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var m1 = fx.Medicines.Save(new Medicine { ArabicName = "Med A", SalePriceMinor = 500, IsActive = true, Unit = "علبة" });
        var m2 = fx.Medicines.Save(new Medicine { ArabicName = "Med B", SalePriceMinor = 800, IsActive = true, Unit = "علبة" });
        fx.Medicines.AddOrAdjustBatch(m1.Id, "A1", DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"), 10, 200, StockMovementTypes.PurchaseIn, null);
        fx.Medicines.AddOrAdjustBatch(m1.Id, "A2", DateTime.Today.AddMonths(12).ToString("yyyy-MM-dd"), 10, 250, StockMovementTypes.PurchaseIn, null);
        fx.Medicines.AddOrAdjustBatch(m2.Id, "B1", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"), 10, 400, StockMovementTypes.PurchaseIn, null);

        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = 0, // walk-in full pay
            Items =
            [
                new SaleCheckoutItemRequest { MedicineId = m1.Id, Quantity = 3, UnitPriceMinor = 500 },
                new SaleCheckoutItemRequest { MedicineId = m2.Id, Quantity = 2, UnitPriceMinor = 800 }
            ]
        });

        Assert.Equal(3100, sale.NetTotalMinor);
        Assert.Equal(SalePaymentStatuses.Paid, sale.PaymentStatus);
        Assert.Equal(0, sale.RemainingMinor);
        Assert.Equal(17, fx.Medicines.GetById(m1.Id)!.TotalQuantity); // 20 - 3
        Assert.Equal(8, fx.Medicines.GetById(m2.Id)!.TotalQuantity);  // 10 - 2
        var early = fx.Medicines.GetBatchesForMedicine(m1.Id).OrderBy(b => b.ExpiryDate).First();
        Assert.Equal("A1", early.BatchNumber);
        Assert.Equal(7, early.QuantityRemaining); // FEFO took 3 from earliest (10->7)
    }

    [Fact]
    public void Lookup_ByNameAndBarcode()
    {
        using var fx = new TestDatabaseFixture();
        fx.Medicines.Save(new Medicine { ArabicName = "Panadol Extra", Barcode = "628100000001", SalePriceMinor = 300, IsActive = true, Unit = "أقراص" });
        Assert.Contains(fx.Medicines.Search("Panadol"), m => m.ArabicName.Contains("Panadol"));
        Assert.Contains(fx.Medicines.Search("628100000001"), m => m.Barcode == "628100000001");
    }

    [Fact]
    public void InsufficientAndExpired_Rejected_NoNegativeStock()
    {
        var (fx, admin, medicine, _) = ArrangeStock(2);
        using (fx)
        {
            Assert.ThrowsAny<Exception>(() => fx.Sales.CompleteSale(SaleReq(admin, medicine, 5, 1000, 5000)));
            Assert.Equal(2, fx.Medicines.GetById(medicine.Id)!.TotalQuantity);

            var expired = fx.Medicines.Save(new Medicine { ArabicName = "Expired Only", SalePriceMinor = 100, IsActive = true, Unit = "علبة" });
            fx.Medicines.AddOrAdjustBatch(expired.Id, "E1", DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"), 5, 50, StockMovementTypes.PurchaseIn, null);
            Assert.ThrowsAny<Exception>(() => fx.Sales.CompleteSale(SaleReq(admin, expired, 1, 100, 100)));
        }
    }

    [Fact]
    public void Customer_Register_Validate_Search_NoDebt()
    {
        using var fx = new TestDatabaseFixture();
        var svc = new CustomerAccountService(fx.Customers, fx.Sales);
        Assert.Throws<ArgumentException>(() => svc.RegisterOrUpdate(new Customer { Name = "  " }));

        var c = svc.RegisterOrUpdate(new Customer { Name = "سارة", Phone = null });
        Assert.Equal(0, c.BalanceMinor);
        Assert.Contains(svc.Search("سارة"), x => x.Id == c.Id);
        Assert.Equal(0, svc.GetOverview().TotalOutstandingMinor);
    }

    [Fact]
    public void FullyPaid_Partial_Unpaid_Rules()
    {
        var (fx, admin, medicine, customer) = ArrangeStock();
        using (fx)
        {
            var paid = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 1000));
            Assert.Equal(SalePaymentStatuses.Paid, paid.PaymentStatus);
            Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);

            Assert.Throws<ArgumentException>(() =>
                fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 600))); // no customer

            var partial = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 600, customer.Id));
            Assert.Equal(SalePaymentStatuses.Partial, partial.PaymentStatus);
            Assert.Equal(400, partial.RemainingMinor);
            Assert.Equal(400, fx.Customers.GetById(customer.Id)!.BalanceMinor);

            var unpaid = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 0, customer.Id));
            Assert.Equal(SalePaymentStatuses.Unpaid, unpaid.PaymentStatus);
            Assert.Equal(1000, unpaid.RemainingMinor);
            Assert.Equal(1400, fx.Customers.GetById(customer.Id)!.BalanceMinor);

            Assert.Throws<ArgumentException>(() =>
                SalePaymentRules.ComputeCheckoutPayment(1000, -1, true));

            // Tender above net with customer = fully paid + change (existing POS behaviour), not advance credit.
            var over = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 5000, customer.Id));
            Assert.Equal(SalePaymentStatuses.Paid, over.PaymentStatus);
            Assert.Equal(1000, over.PaidAmountMinor);
            Assert.Equal(4000, over.ChangeAmountMinor);
        }
    }

    [Fact]
    public void SubsequentPayments_History_AndBalance()
    {
        var (fx, admin, medicine, customer) = ArrangeStock();
        using (fx)
        {
            var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
            var sale = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 10_000, 6000, customer.Id));
            Assert.Equal(4000, sale.RemainingMinor);

            accounts.CollectPaymentForSale(customer.Id, sale.Id, 2000, PaymentMethods.Cash, admin.Id, "دفعة 1", Guid.NewGuid().ToString("D"));
            var mid = fx.Sales.GetById(sale.Id)!;
            Assert.Equal(8000, mid.PaidAmountMinor);
            Assert.Equal(2000, mid.RemainingMinor);
            Assert.Equal(SalePaymentStatuses.Partial, mid.PaymentStatus);
            Assert.Equal(2000, fx.Customers.GetById(customer.Id)!.BalanceMinor);

            accounts.CollectPaymentForSale(customer.Id, sale.Id, 2000, PaymentMethods.BankTransfer, admin.Id, "دفعة 2", Guid.NewGuid().ToString("D"));
            var done = fx.Sales.GetById(sale.Id)!;
            Assert.Equal(0, done.RemainingMinor);
            Assert.Equal(SalePaymentStatuses.Paid, done.PaymentStatus);
            Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);

            var account = accounts.GetAccount(customer.Id);
            Assert.Equal(3, account.Payments.Count); // initial + 2 subsequent
            Assert.Empty(account.OutstandingSales);
        }
    }

    [Fact]
    public void MultiInvoice_ExplicitAllocation()
    {
        var (fx, admin, medicine, customer) = ArrangeStock();
        using (fx)
        {
            var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
            var s1 = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 0, customer.Id));
            var s2 = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 0, customer.Id));
            Assert.Equal(2000, fx.Customers.GetById(customer.Id)!.BalanceMinor);

            var payment = accounts.CollectPayment(new CustomerPaymentRequest
            {
                CustomerId = customer.Id,
                AmountMinor = 1500,
                PaymentMethod = PaymentMethods.Cash,
                RecordedByUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Allocations =
                [
                    new CustomerPaymentAllocationRequest { SaleId = s1.Id, AmountMinor = 1000 },
                    new CustomerPaymentAllocationRequest { SaleId = s2.Id, AmountMinor = 500 }
                ]
            });

            Assert.Equal(2, payment.Allocations.Count);
            Assert.Equal(0, fx.Sales.GetById(s1.Id)!.RemainingMinor);
            Assert.Equal(500, fx.Sales.GetById(s2.Id)!.RemainingMinor);
            Assert.Equal(500, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        }
    }

    [Fact]
    public void InvalidPayment_AndDuplicateProtection()
    {
        var (fx, admin, medicine, customer) = ArrangeStock();
        using (fx)
        {
            var accounts = new CustomerAccountService(fx.Customers, fx.Sales);
            var sale = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 0, customer.Id));

            Assert.Throws<ArgumentException>(() =>
                accounts.CollectPaymentForSale(customer.Id, sale.Id, 0, PaymentMethods.Cash, admin.Id));
            Assert.Throws<ArgumentException>(() =>
                accounts.CollectPaymentForSale(customer.Id, sale.Id, 2000, PaymentMethods.Cash, admin.Id));

            var reqId = Guid.NewGuid().ToString("D");
            var first = accounts.CollectPaymentForSale(customer.Id, sale.Id, 400, PaymentMethods.Cash, admin.Id, null, reqId);
            var second = accounts.CollectPaymentForSale(customer.Id, sale.Id, 400, PaymentMethods.Cash, admin.Id, null, reqId);
            Assert.Equal(first.Id, second.Id);
            Assert.Equal(600, fx.Sales.GetById(sale.Id)!.RemainingMinor);

            var saleReq = Guid.NewGuid().ToString("D");
            var a = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 1000, null, saleReq));
            var b = fx.Sales.CompleteSale(SaleReq(admin, medicine, 1, 1000, 1000, null, saleReq));
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(98, fx.Medicines.GetById(medicine.Id)!.TotalQuantity); // only one deduction (100-1 unpaid -1 paid)
        }
    }

    [Fact]
    public void CreditSale_DeductsStock_AndPersists()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy-ar-{Guid.NewGuid():N}.db");
        try
        {
            string customerId;
            string saleId;
            using (var fx = new TestDatabaseFixture(dbPath, deleteOnDispose: false))
            {
                var admin = fx.Users.Authenticate("admin", "1234")!;
                var med = fx.Medicines.Save(new Medicine { ArabicName = "TestMed", SalePriceMinor = 500, IsActive = true, Unit = "علبة" });
                fx.Medicines.AddOrAdjustBatch(med.Id, "B1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 200, StockMovementTypes.PurchaseIn, null);
                var customer = fx.Customers.Save(new Customer { Name = "زبون آجل" });
                customerId = customer.Id;
                var sale = fx.Sales.CompleteSale(SaleReq(admin, med, 5, 500, 0, customer.Id));
                saleId = sale.Id;
                Assert.Equal(15, fx.Medicines.GetById(med.Id)!.TotalQuantity);
                Assert.Equal(2500, fx.Customers.GetById(customer.Id)!.BalanceMinor);
            }

            using (var fx = new TestDatabaseFixture(dbPath, deleteOnDispose: true))
            {
                var sale = fx.Sales.GetById(saleId)!;
                Assert.Equal(SalePaymentStatuses.Unpaid, sale.PaymentStatus);
                Assert.Equal(2500, sale.RemainingMinor);
                Assert.Equal(2500, fx.Customers.GetById(customerId)!.BalanceMinor);
                Assert.Equal(15, fx.Medicines.Search().First(m => m.ArabicName == "TestMed").TotalQuantity);
            }
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void Migration7_CreatesCustomerAndPaymentTables()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 7;";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Customers';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='SalePayments';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Sales') WHERE name='PaymentStatus';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
    }
}
