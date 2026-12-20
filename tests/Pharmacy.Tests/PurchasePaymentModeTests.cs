using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class PurchasePaymentModeTests
{
    // 2 cartons × 10.00, 3 tablets per carton: per-tablet cost 3.33 does not divide evenly, yet the stored subtotal
    // stays 20.00 (entered cost × entered quantity); only the stock valuation rounds down.
    private const long CartonCost = 1000;
    private const int CartonFactor = 3;
    private const int Cartons = 2;
    private const long StoredSubtotal = Cartons * CartonCost;

    [Fact]
    public void ComputeSubtotal_MatchesStoredPerBaseNormalization()
    {
        Assert.Equal(StoredSubtotal, PurchaseReceivingRules.ComputeSubtotal([(Cartons, CartonCost, CartonFactor)]));
        Assert.Equal(700, PurchaseReceivingRules.ComputeSubtotal([(7, 100L, 0)]));
    }

    [Fact]
    public void ResolvePaidAmount_ByMode()
    {
        Assert.Equal(1500, PurchaseReceivingRules.ResolvePaidAmount(PurchasePaymentMode.PayFullAmount, 2000, 500, 123));
        Assert.Equal(0, PurchaseReceivingRules.ResolvePaidAmount(PurchasePaymentMode.SupplierDebt, 2000, 500, 123));
        Assert.Equal(123, PurchaseReceivingRules.ResolvePaidAmount(PurchasePaymentMode.ManualAmount, 2000, 500, 123));
        Assert.Throws<ArgumentException>(() =>
            PurchaseReceivingRules.ResolvePaidAmount(PurchasePaymentMode.PayFullAmount, 100, 200, 0));
    }

    [Fact]
    public void PayFull_UsesRepositoryNet_WhenPackPriceDoesNotDivideByFactor()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var service = new PurchaseReceivingService(fx.Purchases);

        var purchase = service.Receive(Request(fx, med.Id, supplier.Id, PurchasePaymentMode.PayFullAmount,
            manualPaid: 0));

        Assert.Equal(StoredSubtotal, purchase.TotalCostMinor);
        Assert.Equal(StoredSubtotal, purchase.PaidAmountMinor);
        Assert.Equal(0, purchase.RemainingMinor);
        Assert.Equal(PurchasePaymentStatuses.Paid, purchase.PaymentStatus);
        Assert.Equal(0, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertPayments(fx, purchase.Id, count: 1, allocated: StoredSubtotal);
        Assert.Equal(0, Account(fx, AccountCodes.Payables));
        AssertBalancedJournal(fx);
    }

    [Fact]
    public void PayFull_IgnoresStaleManualAmountAboveNet()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);

        // A stale UI amount (2500) is above the stored net (2000); full mode must not use it.
        var purchase = fx.Purchases.CreatePurchase(Request(fx, med.Id, supplier.Id, PurchasePaymentMode.PayFullAmount,
            manualPaid: Cartons * CartonCost + 500));

        Assert.Equal(StoredSubtotal, purchase.PaidAmountMinor);
        Assert.Equal(PurchasePaymentStatuses.Paid, purchase.PaymentStatus);
    }

    [Fact]
    public void SupplierDebt_RecordsNoPayment_AndRaisesSupplierBalance()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);

        var purchase = fx.Purchases.CreatePurchase(Request(fx, med.Id, supplier.Id, PurchasePaymentMode.SupplierDebt,
            manualPaid: 500));

        Assert.Equal(0, purchase.PaidAmountMinor);
        Assert.Equal(StoredSubtotal, purchase.RemainingMinor);
        Assert.Equal(PurchasePaymentStatuses.Unpaid, purchase.PaymentStatus);
        Assert.Equal(StoredSubtotal, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertPayments(fx, purchase.Id, count: 0, allocated: 0);
        Assert.Equal(-StoredSubtotal, Account(fx, AccountCodes.Payables));
        AssertBalancedJournal(fx);
    }

    [Fact]
    public void SupplierDebt_WithoutSupplier_IsRejected_AndSavesNothing()
    {
        using var fx = new TestDatabaseFixture();
        var (med, _) = Seed(fx);
        var service = new PurchaseReceivingService(fx.Purchases);

        var ex = Assert.Throws<ArgumentException>(() =>
            service.Receive(Request(fx, med.Id, null, PurchasePaymentMode.SupplierDebt, manualPaid: 0)));
        Assert.Equal(PurchaseReceivingRules.SupplierRequiredForBalanceMessage, ex.Message);
        Assert.Throws<ArgumentException>(() =>
            fx.Purchases.CreatePurchase(Request(fx, med.Id, null, PurchasePaymentMode.SupplierDebt, manualPaid: 0)));

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM Purchases;"));
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM PurchasePayments;"));
    }

    [Fact]
    public void PartialPayment_KeepsManualAmount_AndRemainderBecomesDebt()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);

        var purchase = fx.Purchases.CreatePurchase(Request(fx, med.Id, supplier.Id, PurchasePaymentMode.ManualAmount,
            manualPaid: 500));

        Assert.Equal(500, purchase.PaidAmountMinor);
        Assert.Equal(StoredSubtotal - 500, purchase.RemainingMinor);
        Assert.Equal(PurchasePaymentStatuses.Partial, purchase.PaymentStatus);
        Assert.Equal(StoredSubtotal - 500, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertPayments(fx, purchase.Id, count: 1, allocated: 500);
        AssertBalancedJournal(fx);
    }

    [Fact]
    public void Discount_IsAppliedBeforeFullPaymentAndDebt()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);

        var full = fx.Purchases.CreatePurchase(Request(fx, med.Id, supplier.Id, PurchasePaymentMode.PayFullAmount,
            manualPaid: 0, discount: 200, batch: "D1"));
        Assert.Equal(1800, full.TotalCostMinor);
        Assert.Equal(200, full.DiscountMinor);
        Assert.Equal(1800, full.PaidAmountMinor);
        AssertPayments(fx, full.Id, count: 1, allocated: 1800);

        var debt = fx.Purchases.CreatePurchase(Request(fx, med.Id, supplier.Id, PurchasePaymentMode.SupplierDebt,
            manualPaid: 0, discount: 200, batch: "D2"));
        Assert.Equal(1800, debt.RemainingMinor);
        Assert.Equal(1800, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        AssertBalancedJournal(fx);
    }

    [Fact]
    public void DefaultMode_IsManual_AndKeepsExistingValidation()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var request = new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 200,
            PaymentMethod = PaymentMethods.Cash,
            Items = [Item(med.Id, "M1", quantity: 2, unitCost: 300, factor: 1)]
        };
        Assert.Equal(PurchasePaymentMode.ManualAmount, request.PaymentMode);

        var purchase = fx.Purchases.CreatePurchase(request);
        Assert.Equal(200, purchase.PaidAmountMinor);
        Assert.Equal(PurchasePaymentStatuses.Partial, purchase.PaymentStatus);

        Assert.Throws<ArgumentException>(() => fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 700,
            Items = [Item(med.Id, "M2", quantity: 2, unitCost: 300, factor: 1)]
        }));
    }

    [Fact]
    public void ZeroNet_FullPayment_CreatesNoPaymentRecord()
    {
        using var fx = new TestDatabaseFixture();
        var (med, _) = Seed(fx);

        var purchase = fx.Purchases.CreatePurchase(Request(fx, med.Id, null, PurchasePaymentMode.PayFullAmount,
            manualPaid: 0, discount: StoredSubtotal));

        Assert.Equal(0, purchase.TotalCostMinor);
        Assert.Equal(0, purchase.PaidAmountMinor);
        Assert.Equal(PurchasePaymentStatuses.Paid, purchase.PaymentStatus);
        AssertPayments(fx, purchase.Id, count: 0, allocated: 0);
        AssertBalancedJournal(fx);
    }

    [Fact]
    public void PayFull_Replay_WithSameRequestId_DoesNotPayTwice()
    {
        using var fx = new TestDatabaseFixture();
        var (med, supplier) = Seed(fx);
        var request = Request(fx, med.Id, supplier.Id, PurchasePaymentMode.PayFullAmount, manualPaid: 0);
        request.ClientRequestId = Guid.NewGuid().ToString("D");

        var first = fx.Purchases.CreatePurchase(request);
        var replay = fx.Purchases.CreatePurchase(request);

        Assert.Equal(first.Id, replay.Id);
        AssertPayments(fx, first.Id, count: 1, allocated: StoredSubtotal);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM Purchases;"));
    }

    private static (Medicine Med, Supplier Supplier) Seed(TestDatabaseFixture fx) =>
        (fx.SaveMedicine(new Medicine { ArabicName = "دواء كرتون", SalePriceMinor = 500 }),
         fx.SaveSupplier(new Supplier { Name = "مورد السداد" }));

    private static PurchaseCreateRequest Request(
        TestDatabaseFixture fx,
        string medicineId,
        string? supplierId,
        PurchasePaymentMode mode,
        long manualPaid,
        long discount = 0,
        string batch = "C1") => new()
    {
        SupplierId = supplierId,
        RecordedByUserId = fx.Admin.Id,
        DiscountMinor = discount,
        PaidAmountMinor = manualPaid,
        PaymentMode = mode,
        PaymentMethod = PaymentMethods.Cash,
        Items = [Item(medicineId, batch, Cartons, CartonCost, CartonFactor)]
    };

    private static PurchaseCreateItemRequest Item(string medicineId, string batch, int quantity, long unitCost, int factor) => new()
    {
        MedicineId = medicineId,
        BatchNumber = batch,
        ExpiryDate = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
        Quantity = quantity,
        UnitCostMinor = unitCost,
        PackagingUnitNameAr = factor > 1 ? PackagingUnitNames.Carton : PackagingUnitNames.Base,
        PackagingFactor = factor
    };

    private static void AssertPayments(TestDatabaseFixture fx, string purchaseId, long count, long allocated)
    {
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(count, Scalar(conn,
            "SELECT COUNT(*) FROM PurchasePaymentAllocations WHERE PurchaseId = @Id;", purchaseId));
        Assert.Equal(allocated, Scalar(conn,
            "SELECT COALESCE(SUM(AmountMinor), 0) FROM PurchasePaymentAllocations WHERE PurchaseId = @Id;", purchaseId));
    }

    private static void AssertBalancedJournal(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, """
            SELECT COUNT(*) FROM (
                SELECT JournalEntryId FROM JournalLines
                GROUP BY JournalEntryId
                HAVING SUM(DebitMinor) <> SUM(CreditMinor))
            """));
    }

    private static long Account(TestDatabaseFixture fx, string code)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, code);
    }

    private static long Scalar(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
