using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Services;
using Xunit;

namespace Pharmacy.Tests;

public sealed class PurchaseReceivingTests
{
    private static (TestDatabaseFixture Fx, User Admin, Supplier Supplier, Medicine Medicine, PurchaseReceivingService Service) Arrange()
    {
        var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.Suppliers.Save(new Supplier { Name = "مورد الاختبار" });
        var medicine = fx.Medicines.Save(new Medicine
        {
            ArabicName = "باراسيتامول اختبار",
            Unit = "علبة",
            DefaultPurchasePriceMinor = 1000,
            SalePriceMinor = 1500,
            ReorderLevel = 5,
            IsActive = true
        });
        var service = new PurchaseReceivingService(fx.Purchases);
        return (fx, admin, supplier, medicine, service);
    }

    private static PurchaseCreateRequest BaseRequest(User admin, Supplier supplier, Medicine medicine, Action<PurchaseCreateRequest>? configure = null)
    {
        var request = new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicine.Id,
                    BatchNumber = "BATCH-A",
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = 10,
                    UnitCostMinor = 1000,
                    UnitSalePriceMinor = 1800
                }
            ]
        };
        configure?.Invoke(request);
        return request;
    }

    [Fact]
    public void Receive_NewBatch_IncreasesStock_AndRecordsMovement()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var purchase = service.Receive(BaseRequest(admin, supplier, medicine));

            Assert.Equal(PurchasePaymentStatuses.Unpaid, purchase.PaymentStatus);
            Assert.Equal(10_000, purchase.TotalCostMinor);
            Assert.Equal(10_000, purchase.RemainingMinor);

            var batches = fx.Medicines.GetBatchesForMedicine(medicine.Id);
            Assert.Single(batches);
            Assert.Equal(10, batches[0].QuantityRemaining);
            Assert.Equal(1000, batches[0].UnitCostMinor);

            var updatedMed = fx.Medicines.GetById(medicine.Id)!;
            Assert.Equal(1000, updatedMed.DefaultPurchasePriceMinor);
            Assert.Equal(1800, updatedMed.SalePriceMinor);

            var supplierAfter = fx.Suppliers.GetById(supplier.Id)!;
            Assert.Equal(10_000, supplierAfter.BalanceMinor);
        }
    }

    [Fact]
    public void Receive_ExistingBatch_AddsQuantity_PreservesUnitCostWhileStockRemains()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.Items[0].UnitCostMinor = 1000;
                r.PaidAmountMinor = 10_000;
                r.ClientRequestId = Guid.NewGuid().ToString("D");
            }));

            service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.Items[0].Quantity = 5;
                r.Items[0].UnitCostMinor = 1300;
                r.PaidAmountMinor = 6500;
                r.ClientRequestId = Guid.NewGuid().ToString("D");
            }));

            var batches = fx.Medicines.GetBatchesForMedicine(medicine.Id);
            Assert.Single(batches);
            Assert.Equal(15, batches[0].QuantityRemaining);
            Assert.Equal(1000, batches[0].UnitCostMinor);
        }
    }

    [Fact]
    public void Receive_SameBatchAfterDepletion_AdoptsNewCost()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.Items[0].Quantity = 2;
                r.Items[0].UnitCostMinor = 1000;
                r.PaidAmountMinor = 2000;
                r.ClientRequestId = Guid.NewGuid().ToString("D");
            }));

            fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 3000,
                Items =
                [
                    new SaleCheckoutItemRequest
                    {
                        MedicineId = medicine.Id,
                        Quantity = 2,
                        UnitPriceMinor = 1500
                    }
                ]
            });

            service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.Items[0].Quantity = 4;
                r.Items[0].UnitCostMinor = 1400;
                r.PaidAmountMinor = 5600;
                r.ClientRequestId = Guid.NewGuid().ToString("D");
            }));

            var batches = fx.Medicines.GetBatchesForMedicine(medicine.Id);
            Assert.Single(batches);
            Assert.Equal(4, batches[0].QuantityRemaining);
            Assert.Equal(1400, batches[0].UnitCostMinor);
        }
    }

    [Fact]
    public void Receive_PartialPayment_UpdatesSupplierBalanceByRemaining()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var purchase = service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.DiscountMinor = 1000;
                r.PaidAmountMinor = 4000;
            }));

            Assert.Equal(PurchasePaymentStatuses.Partial, purchase.PaymentStatus);
            Assert.Equal(9000, purchase.TotalCostMinor);
            Assert.Equal(4000, purchase.PaidAmountMinor);
            Assert.Equal(5000, purchase.RemainingMinor);
            Assert.Equal(5000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        }
    }

    [Fact]
    public void Receive_FullyUnpaid_AddsFullNetToSupplierBalance()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var purchase = service.Receive(BaseRequest(admin, supplier, medicine, r => r.PaidAmountMinor = 0));
            Assert.Equal(PurchasePaymentStatuses.Unpaid, purchase.PaymentStatus);
            Assert.Equal(10_000, purchase.RemainingMinor);
            Assert.Equal(10_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        }
    }

    [Fact]
    public void Receive_FullyPaid_DoesNotIncreaseSupplierBalance()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var purchase = service.Receive(BaseRequest(admin, supplier, medicine, r => r.PaidAmountMinor = 10_000));
            Assert.Equal(PurchasePaymentStatuses.Paid, purchase.PaymentStatus);
            Assert.Equal(0, purchase.RemainingMinor);
            Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        }
    }

    [Fact]
    public void Receive_InvalidQuantityOrPrice_Throws()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            Assert.Throws<ArgumentException>(() => service.Receive(BaseRequest(admin, supplier, medicine, r => r.Items[0].Quantity = 0)));
            Assert.Throws<ArgumentException>(() => service.Receive(BaseRequest(admin, supplier, medicine, r => r.Items[0].UnitCostMinor = -1)));
            Assert.Throws<ArgumentException>(() => service.Receive(BaseRequest(admin, supplier, medicine, r => r.Items[0].UnitSalePriceMinor = -5)));
            Assert.Throws<ArgumentException>(() => service.Receive(BaseRequest(admin, supplier, medicine, r => r.DiscountMinor = 50_000)));
            Assert.Throws<ArgumentException>(() => service.Receive(BaseRequest(admin, supplier, medicine, r => r.PaidAmountMinor = 50_000)));
            Assert.Empty(fx.Medicines.GetBatchesForMedicine(medicine.Id));
            Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        }
    }

    [Fact]
    public void Receive_ExpiredBatch_IncreasesStock_ButIsNotSellable()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var expired = DateTime.Today.AddDays(-3).ToString("yyyy-MM-dd");
            service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.Items[0].ExpiryDate = expired;
                r.Items[0].BatchNumber = "EXPIRED-1";
                r.PaidAmountMinor = 10_000;
            }));

            var batches = fx.Medicines.GetBatchesForMedicine(medicine.Id);
            Assert.Single(batches);
            Assert.Equal(10, batches[0].QuantityRemaining);

            var found = fx.Medicines.Search("باراسيتامول", activeOnly: true);
            var row = Assert.Single(found);
            Assert.Equal(0, row.TotalQuantity);

            Assert.ThrowsAny<Exception>(() => fx.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1500,
                Items =
                [
                    new SaleCheckoutItemRequest
                    {
                        MedicineId = medicine.Id,
                        Quantity = 1,
                        UnitPriceMinor = 1500
                    }
                ]
            }));
        }
    }

    [Fact]
    public void Receive_TransactionRollback_OnMissingMedicine_LeavesNoPartialStock()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var bad = BaseRequest(admin, supplier, medicine, r =>
            {
                r.Items.Add(new PurchaseCreateItemRequest
                {
                    MedicineId = Guid.NewGuid().ToString("D"),
                    BatchNumber = "BAD",
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = 3,
                    UnitCostMinor = 500
                });
                r.PaidAmountMinor = 0;
            });

            Assert.ThrowsAny<Exception>(() => service.Receive(bad));
            Assert.Empty(fx.Medicines.GetBatchesForMedicine(medicine.Id));
            Assert.Empty(fx.Purchases.GetRecent(50));
            Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        }
    }

    [Fact]
    public void Receive_DuplicateClientRequestId_DoesNotDoubleStock()
    {
        var (fx, admin, supplier, medicine, service) = Arrange();
        using (fx)
        {
            var requestId = Guid.NewGuid().ToString("D");
            var first = service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.ClientRequestId = requestId;
                r.PaidAmountMinor = 0;
            }));
            var second = service.Receive(BaseRequest(admin, supplier, medicine, r =>
            {
                r.ClientRequestId = requestId;
                r.PaidAmountMinor = 0;
            }));

            Assert.Equal(first.Id, second.Id);
            Assert.Equal(first.InvoiceNumber, second.InvoiceNumber);
            Assert.Equal(10, fx.Medicines.GetBatchesForMedicine(medicine.Id)[0].QuantityRemaining);
            Assert.Equal(10_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
            Assert.Single(service.GetRecent(20));
        }
    }

    [Fact]
    public void Migration5_IsApplied_AndIdempotent()
    {
        using var fx = new TestDatabaseFixture();
        fx.Initializer.Initialize();

        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MAX(Version) FROM SchemaMigrations;";
        Assert.True(Convert.ToInt32(cmd.ExecuteScalar()) >= 5);

        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Purchases') WHERE name = 'PaidAmountMinor';";
        Assert.Equal(1, Convert.ToInt32(cmd.ExecuteScalar()));
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Suppliers') WHERE name = 'BalanceMinor';";
        Assert.Equal(1, Convert.ToInt32(cmd.ExecuteScalar()));
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PurchaseItems') WHERE name = 'UnitSalePriceMinor';";
        Assert.Equal(1, Convert.ToInt32(cmd.ExecuteScalar()));
    }
}
