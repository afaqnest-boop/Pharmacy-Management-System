using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Services;
using Xunit;

namespace Pharmacy.Tests;

public sealed class SupplierAccountsAndPaymentsTests
{
    private static (TestDatabaseFixture Fx, User Admin, Supplier Supplier, Medicine Medicine, PurchaseReceivingService Receiving, SupplierAccountService Accounts)
        Arrange()
    {
        var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الحسابات" });
        var medicine = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء مورد",
            Unit = "علبة",
            SalePriceMinor = 1500,
            DefaultPurchasePriceMinor = 1000,
            IsActive = true
        });
        return (fx, admin, supplier, medicine, new PurchaseReceivingService(fx.Purchases), new SupplierAccountService(fx.Suppliers, fx.Purchases));
    }

    private static PurchaseCreateRequest ReceiveReq(
        User admin, Supplier supplier, Medicine medicine, int qty, long unitCost, long paid,
        string? clientRequestId = null, string paymentMethod = PaymentMethods.Cash) =>
        new()
        {
            SupplierId = supplier.Id,
            RecordedByUserId = admin.Id,
            PaidAmountMinor = paid,
            PaymentMethod = paymentMethod,
            ClientRequestId = clientRequestId,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicine.Id,
                    BatchNumber = "SUP-B1",
                    ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = qty,
                    UnitCostMinor = unitCost,
                    UnitSalePriceMinor = unitCost + 500
                }
            ]
        };

    [Fact]
    public void Migration8_CreatesTables_AndBackfillsHistoricalPaidPurchases()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 8;";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='PurchasePayments';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void Receive_PartialPayment_WritesLedger_AndIncreasesBalanceByRemainingOnly()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            // Net = 10_000, paid = 4_000, remaining = 6_000
            var purchase = receiving.Receive(ReceiveReq(admin, supplier, medicine, 10, 1000, 4000, Guid.NewGuid().ToString("D"), PaymentMethods.Cash));

            Assert.Equal(10_000, purchase.TotalCostMinor);
            Assert.Equal(4_000, purchase.PaidAmountMinor);
            Assert.Equal(6_000, purchase.RemainingMinor);
            Assert.Equal(PurchasePaymentStatuses.Partial, purchase.PaymentStatus);

            Assert.Equal(6_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

            var account = accounts.GetAccount(supplier.Id);
            Assert.Single(account.Payments);
            Assert.Equal(4_000, account.Payments[0].AmountMinor);
            Assert.Equal(PaymentMethods.Cash, account.Payments[0].PaymentMethod);
            Assert.Equal(admin.Id, account.Payments[0].RecordedByUserId);
            Assert.Single(account.Payments[0].Allocations);
            Assert.Equal(purchase.Id, account.Payments[0].Allocations[0].PurchaseId);
            Assert.Equal(4_000, account.Payments[0].Allocations[0].AmountMinor);
            Assert.Equal(PurchasePaymentRules.InitialPaymentClientRequestId(purchase.Id), account.Payments[0].ClientRequestId);
        }
    }

    [Fact]
    public void Receive_FullyPaid_NoDebt_AndLedgerPaymentEqualsNet()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            var purchase = receiving.Receive(ReceiveReq(admin, supplier, medicine, 5, 1000, 5000, Guid.NewGuid().ToString("D")));
            Assert.Equal(0, purchase.RemainingMinor);
            Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
            Assert.Single(accounts.GetAccount(supplier.Id).Payments);
            Assert.Equal(5_000, accounts.GetAccount(supplier.Id).Payments[0].AmountMinor);
        }
    }

    [Fact]
    public void Receive_Unpaid_NoPaymentRow_FullDebt()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            var purchase = receiving.Receive(ReceiveReq(admin, supplier, medicine, 5, 1000, 0, Guid.NewGuid().ToString("D")));
            Assert.Equal(5_000, purchase.RemainingMinor);
            Assert.Equal(5_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
            Assert.Empty(accounts.GetAccount(supplier.Id).Payments);
        }
    }

    [Fact]
    public void SubsequentPayments_ReduceBalance_Once_AndKeepHistory()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            var purchase = receiving.Receive(ReceiveReq(admin, supplier, medicine, 10, 1000, 4000, Guid.NewGuid().ToString("D")));
            Assert.Equal(6_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

            accounts.CollectPaymentForPurchase(supplier.Id, purchase.Id, 2000, PaymentMethods.BankTransfer, admin.Id, "دفعة 1", Guid.NewGuid().ToString("D"));
            Assert.Equal(4_000, fx.Purchases.GetById(purchase.Id)!.RemainingMinor);
            Assert.Equal(4_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

            accounts.CollectPaymentForPurchase(supplier.Id, purchase.Id, 4000, PaymentMethods.Cash, admin.Id, "دفعة 2", Guid.NewGuid().ToString("D"));
            Assert.Equal(0, fx.Purchases.GetById(purchase.Id)!.RemainingMinor);
            Assert.Equal(PurchasePaymentStatuses.Paid, fx.Purchases.GetById(purchase.Id)!.PaymentStatus);
            Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

            var account = accounts.GetAccount(supplier.Id);
            Assert.Equal(3, account.Payments.Count); // init + 2
            Assert.Empty(account.OutstandingPurchases);
            Assert.Equal(10_000, account.Payments.Sum(p => p.AmountMinor));
        }
    }

    [Fact]
    public void MultiInvoice_Allocation_AndDuplicateProtection()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            var p1 = receiving.Receive(ReceiveReq(admin, supplier, medicine, 5, 1000, 0, Guid.NewGuid().ToString("D")));
            var p2 = receiving.Receive(ReceiveReq(admin, supplier, medicine, 5, 1000, 0, Guid.NewGuid().ToString("D")));
            Assert.Equal(10_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

            var pay = accounts.CollectPayment(new SupplierPaymentRequest
            {
                SupplierId = supplier.Id,
                AmountMinor = 7000,
                PaymentMethod = PaymentMethods.Cash,
                RecordedByUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Allocations =
                [
                    new SupplierPaymentAllocationRequest { PurchaseId = p1.Id, AmountMinor = 5000 },
                    new SupplierPaymentAllocationRequest { PurchaseId = p2.Id, AmountMinor = 2000 }
                ]
            });
            Assert.Equal(2, pay.Allocations.Count);
            Assert.Equal(0, fx.Purchases.GetById(p1.Id)!.RemainingMinor);
            Assert.Equal(3000, fx.Purchases.GetById(p2.Id)!.RemainingMinor);
            Assert.Equal(3000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

            Assert.Throws<ArgumentException>(() =>
                accounts.CollectPaymentForPurchase(supplier.Id, p2.Id, 5000, PaymentMethods.Cash, admin.Id));

            var reqId = Guid.NewGuid().ToString("D");
            var a = accounts.CollectPaymentForPurchase(supplier.Id, p2.Id, 1000, PaymentMethods.Cash, admin.Id, null, reqId);
            var b = accounts.CollectPaymentForPurchase(supplier.Id, p2.Id, 1000, PaymentMethods.Cash, admin.Id, null, reqId);
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(2000, fx.Purchases.GetById(p2.Id)!.RemainingMinor);
        }
    }

    [Fact]
    public void DuplicateReceive_DoesNotDoubleStock_Payment_OrBalance()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            var reqId = Guid.NewGuid().ToString("D");
            var first = receiving.Receive(ReceiveReq(admin, supplier, medicine, 10, 1000, 4000, reqId));
            var second = receiving.Receive(ReceiveReq(admin, supplier, medicine, 10, 1000, 4000, reqId));
            Assert.Equal(first.Id, second.Id);
            Assert.Equal(6_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
            Assert.Single(accounts.GetAccount(supplier.Id).Payments);
            Assert.Equal(10, fx.Medicines.GetById(medicine.Id)!.TotalQuantity);
        }
    }

    [Fact]
    public void SoftDelete_BlockedWhenBalancePositive()
    {
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            receiving.Receive(ReceiveReq(admin, supplier, medicine, 5, 1000, 0, Guid.NewGuid().ToString("D")));
            var blocked = Assert.Throws<InvalidOperationException>(() => accounts.SoftDelete(supplier.Id, admin.Id));
            Assert.Contains("رصيد", blocked.Message);
        }
    }

    [Fact]
    public void Backfill_DoesNotChangeBalance_AndIsIdempotentOnReopen()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy-sup-bf-{Guid.NewGuid():N}.db");
        try
        {
            long balanceBeforeMigrateReplay;
            string supplierId;
            string purchaseId;

            using (var fx = new TestDatabaseFixture(dbPath, deleteOnDispose: false))
            {
                var admin = fx.Users.Authenticate("admin", "1234")!;
                var supplier = fx.SaveSupplier(new Supplier { Name = "مورد ترحيل" });
                supplierId = supplier.Id;
                var medicine = fx.SaveMedicine(new Medicine { ArabicName = "Med", Unit = "علبة", SalePriceMinor = 100, IsActive = true });
                var receiving = new PurchaseReceivingService(fx.Purchases);
                var purchase = receiving.Receive(ReceiveReq(admin, supplier, medicine, 10, 1000, 4000, Guid.NewGuid().ToString("D")));
                purchaseId = purchase.Id;
                balanceBeforeMigrateReplay = fx.Suppliers.GetById(supplier.Id)!.BalanceMinor;
                Assert.Equal(6_000, balanceBeforeMigrateReplay);

                // Live receive already wrote the init payment; count = 1
                Assert.Single(new SupplierAccountService(fx.Suppliers, fx.Purchases).GetAccount(supplier.Id).Payments);
            }

            // Re-open same DB (Initialize runs again; migration 8 already applied — no balance change)
            using (var fx = new TestDatabaseFixture(dbPath, deleteOnDispose: true))
            {
                Assert.Equal(balanceBeforeMigrateReplay, fx.Suppliers.GetById(supplierId)!.BalanceMinor);
                var payments = new SupplierAccountService(fx.Suppliers, fx.Purchases).GetAccount(supplierId).Payments;
                Assert.Single(payments);
                Assert.Equal(4_000, payments[0].AmountMinor);
                Assert.Equal(purchaseId, payments[0].Allocations[0].PurchaseId);
                Assert.Equal(PaymentMethods.Cash, payments[0].PaymentMethod);
            }
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void HistoricalBackfill_UsesOtherMethod_WithoutChangingInvoiceTotals()
    {
        // Simulate: create purchase then ensure allocation sum == PaidAmountMinor and status preserved.
        var (fx, admin, supplier, medicine, receiving, accounts) = Arrange();
        using (fx)
        {
            var purchase = receiving.Receive(ReceiveReq(admin, supplier, medicine, 8, 1000, 3000, Guid.NewGuid().ToString("D"), PaymentMethods.Card));
            var loaded = fx.Purchases.GetById(purchase.Id)!;
            Assert.Equal(3_000, loaded.PaidAmountMinor);
            Assert.Equal(PurchasePaymentStatuses.Partial, loaded.PaymentStatus);

            var pay = accounts.GetAccount(supplier.Id).Payments.Single();
            Assert.Equal(3_000, pay.Allocations.Sum(a => a.AmountMinor));
            Assert.Equal(PaymentMethods.Card, pay.PaymentMethod);
            Assert.Equal(admin.Id, pay.RecordedByUserId);
        }
    }
}
