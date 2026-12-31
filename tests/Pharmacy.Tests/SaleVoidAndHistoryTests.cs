using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class SaleVoidAndHistoryTests
{
    [Fact]
    public void Void_UnpaidCredit_RestoresEachBatch_ReversesOnlyThatDebt_AndKeepsNoPayment()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون آجل" });
        var other = fx.SaveMedicine(new Medicine { ArabicName = "دواء يبقى", SalePriceMinor = 500, IsActive = true });
        fx.AdjustBatch(other.Id, "KEEP", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 5, 100, StockMovementTypes.PurchaseIn);
        var early = fx.AdjustBatch(med.Id, "EARLY", DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd"), 4, 100, StockMovementTypes.PurchaseIn);
        var later = fx.AdjustBatch(med.Id, "LATER", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"), 10, 100, StockMovementTypes.PurchaseIn);

        var kept = Unpaid(fx, admin, other, customer, 2, 500);
        var sale = Unpaid(fx, admin, med, customer, 6, 500);
        Assert.Equal(2, sale.Items.Count);
        Assert.Equal(4000, fx.Customers.GetById(customer.Id)!.BalanceMinor);

        fx.Sales.VoidSale(sale.Id, "  لم تُسلّم البضاعة  ", admin.Id);

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).ToDictionary(b => b.BatchNumber);
        Assert.Equal(4, batches[early.BatchNumber].QuantityRemaining);
        Assert.Equal(10, batches[later.BatchNumber].QuantityRemaining);
        Assert.Equal(1000, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(0, PaymentCount(fx, sale.Id));

        var reloaded = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(SaleStatuses.Voided, reloaded.Status);
        Assert.Equal(0, reloaded.PaidAmountMinor);
        Assert.Equal(admin.Id, reloaded.VoidedByUserId);
        Assert.Equal("لم تُسلّم البضاعة", reloaded.VoidReason);
        Assert.False(string.IsNullOrWhiteSpace(reloaded.VoidedAtUtc));
        Assert.Equal(SaleStatuses.Completed, fx.Sales.GetById(kept.Id)!.Status);

        var activity = new UserActivityRepository(fx.Factory).GetRecentForUser(admin.Id, 20);
        Assert.Contains(activity, row =>
            row.Action == UserActivityActions.SaleVoided
            && row.Details != null
            && row.Details.Contains(sale.InvoiceNumber, StringComparison.Ordinal)
            && row.Details.Contains("لم تُسلّم البضاعة", StringComparison.Ordinal));

        var again = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "مرة ثانية", admin.Id));
        Assert.Equal(SaleVoidRules.AlreadyVoidedMessage, again.Message);
        var afterSecond = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true).ToDictionary(b => b.BatchNumber);
        Assert.Equal(4, afterSecond[early.BatchNumber].QuantityRemaining);
        Assert.Equal(10, afterSecond[later.BatchNumber].QuantityRemaining);
    }

    [Fact]
    public void Void_RejectsCollectedInvoices_WithoutChangingStockBalanceOrPayments()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون مدفوع" });

        var cash = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = 1000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        Assert.True(cash.PaidAmountMinor > 0);
        var cashQty = fx.Medicines.GetById(med.Id)!.TotalQuantity;
        var cashEx = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(cash.Id, "إلغاء نقدي", admin.Id));
        Assert.Equal(SaleVoidRules.CollectedMoneyMessage, cashEx.Message);
        Assert.Equal(SaleStatuses.Completed, fx.Sales.GetById(cash.Id)!.Status);
        Assert.Equal(cashQty, fx.Medicines.GetById(med.Id)!.TotalQuantity);

        var partial = Unpaid(fx, admin, med, customer, 1, 1000);
        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 400,
            RecordedByUserId = admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = partial.Id, AmountMinor = 400 }]
        });
        var balance = fx.Customers.GetById(customer.Id)!.BalanceMinor;
        var partialQty = fx.Medicines.GetById(med.Id)!.TotalQuantity;
        var partialPayments = PaymentCount(fx, partial.Id);
        var partialEx = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(partial.Id, "إلغاء جزئي", admin.Id));
        Assert.Equal(SaleVoidRules.PartiallyPaidMessage, partialEx.Message);
        var partialReloaded = fx.Sales.GetById(partial.Id)!;
        Assert.Equal(SaleStatuses.Completed, partialReloaded.Status);
        Assert.Equal(400, partialReloaded.PaidAmountMinor);
        Assert.Equal(balance, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(partialQty, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(partialPayments, PaymentCount(fx, partial.Id));

        var paid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 1000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        Assert.Equal(1000, paid.PaidAmountMinor);
        var paidBalance = fx.Customers.GetById(customer.Id)!.BalanceMinor;
        var paidEx = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(paid.Id, "إلغاء مدفوع", admin.Id));
        Assert.Equal(SaleVoidRules.CollectedMoneyMessage, paidEx.Message);
        Assert.Equal(SaleStatuses.Completed, fx.Sales.GetById(paid.Id)!.Status);
        Assert.Equal(paidBalance, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.True(PaymentCount(fx, paid.Id) > 0);
    }

    [Fact]
    public void Void_RejectsBlankReason_AndUnauthorizedUsers_WithoutWriting()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون صلاحية" });
        var sale = Unpaid(fx, admin, med, customer, 1, 800);
        var qty = fx.Medicines.GetById(med.Id)!.TotalQuantity;

        var blank = Assert.Throws<ArgumentException>(() => fx.Sales.VoidSale(sale.Id, "   ", admin.Id));
        Assert.Equal(SaleVoidRules.ReasonRequiredMessage, blank.Message);

        var cashier = fx.Users.Create("cashier-void", "كاشير البيع", "1234", UserRoles.Cashier, actingUserId: admin.Id);
        var denied = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "سبب", cashier.Id));
        Assert.Contains("صلاحية", denied.Message);

        var missing = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "سبب", " "));
        Assert.Contains("غير محدد", missing.Message);
        var unknown = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "سبب", Guid.NewGuid().ToString("D")));
        Assert.Contains("غير موجود", unknown.Message);

        fx.Users.Update(cashier.Id, cashier.FullName, UserRoles.Cashier, false, actingUserId: admin.Id);
        var inactive = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "سبب", cashier.Id));
        Assert.Contains("غير نشط", inactive.Message);

        var stored = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(SaleStatuses.Completed, stored.Status);
        Assert.Null(stored.VoidReason);
        Assert.Equal(qty, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(800, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void Void_MissingBatch_RollsBackStatusBalanceAndActivity()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون تشغيلة" });
        var sale = Unpaid(fx, admin, med, customer, 2, 700);
        var batchId = sale.Items[0].BatchId!;
        var activityBefore = new UserActivityRepository(fx.Factory).CountForUser(admin.Id);

        using (var conn = fx.Factory.OpenConnection())
        {
            using (var fk = conn.CreateCommand())
            {
                fk.CommandText = "PRAGMA foreign_keys = OFF;";
                fk.ExecuteNonQuery();
            }

            using var del = conn.CreateCommand();
            del.CommandText = "DELETE FROM MedicineBatches WHERE Id = @Id;";
            del.Parameters.AddWithValue("@Id", batchId);
            Assert.Equal(1, del.ExecuteNonQuery());
        }

        var ex = Assert.Throws<InvalidOperationException>(() => fx.Sales.VoidSale(sale.Id, "تشغيلة مفقودة", admin.Id));
        Assert.Equal(SaleVoidRules.MissingBatchMessage, ex.Message);
        var stored = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(SaleStatuses.Completed, stored.Status);
        Assert.Null(stored.VoidedAtUtc);
        Assert.Equal(1400, fx.Customers.GetById(customer.Id)!.BalanceMinor);
        Assert.Equal(activityBefore, new UserActivityRepository(fx.Factory).CountForUser(admin.Id));
        Assert.Equal(0, CountVoidMovements(fx, sale.Id));
    }

    [Fact]
    public void Search_FiltersByDateTextAndStatus_AndIsBounded()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "زبون البحث الخاص" });
        var yesterday = DateTime.Today.AddDays(-1);
        var older = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            SaleDateUtcOverride = yesterday.AddHours(11).ToUniversalTime(),
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 300 }]
        });
        var todaySale = Unpaid(fx, admin, med, customer, 1, 300);
        fx.Sales.VoidSale(todaySale.Id, "إلغاء بحث", admin.Id);

        var todayOnly = fx.Sales.Search(new SaleHistoryQuery
        {
            LocalFrom = DateTime.Today,
            LocalTo = DateTime.Today
        });
        Assert.Contains(todayOnly, s => s.Id == todaySale.Id);
        Assert.DoesNotContain(todayOnly, s => s.Id == older.Id);

        var byName = fx.Sales.Search(new SaleHistoryQuery
        {
            LocalFrom = yesterday,
            LocalTo = DateTime.Today,
            Text = "البحث الخاص",
            Status = SaleStatuses.Voided
        });
        Assert.Single(byName);
        Assert.Equal(todaySale.Id, byName[0].Id);

        var byInvoice = fx.Sales.Search(new SaleHistoryQuery
        {
            LocalFrom = yesterday,
            LocalTo = DateTime.Today,
            Text = older.InvoiceNumber
        });
        Assert.Single(byInvoice);
        Assert.Equal(older.Id, byInvoice[0].Id);

        var one = fx.Sales.Search(new SaleHistoryQuery
        {
            LocalFrom = yesterday,
            LocalTo = DateTime.Today,
            Limit = 1
        });
        Assert.Single(one);

        List<string> Sorted(SaleHistorySort sort, int offset = 0) => fx.Sales.Search(new SaleHistoryQuery
        {
            LocalFrom = yesterday, LocalTo = DateTime.Today, Sort = sort, Limit = 1, Offset = offset
        }).Select(s => s.Id).ToList();
        Assert.Equal([older.Id], Sorted(SaleHistorySort.Oldest));
        Assert.Equal([todaySale.Id], Sorted(SaleHistorySort.VoidedFirst));
        // Every order reads all invoices across its pages, none twice.
        foreach (var sort in Enum.GetValues<SaleHistorySort>())
            Assert.Equal(new[] { older.Id, todaySale.Id }.Order(), Sorted(sort).Concat(Sorted(sort, 1)).Order());

        Assert.Throws<ArgumentException>(() => fx.Sales.Search(new SaleHistoryQuery
        {
            LocalFrom = yesterday,
            LocalTo = DateTime.Today,
            Status = "Returned"
        }));
    }

    [Fact]
    public void Migration15_AddsVoidColumns()
    {
        using var fx = new TestDatabaseFixture();
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 15 AND Name = 'SaleVoidDetails';";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        cmd.CommandText = "PRAGMA table_info(Sales);";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(1));
        Assert.Contains("VoidedAtUtc", columns);
        Assert.Contains("VoidedByUserId", columns);
        Assert.Contains("VoidReason", columns);
    }

    [Fact]
    public async Task PaymentLockCommitsFirst_VoidIsRejected()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "سباق الدفع" });
        var sale = Unpaid(fx, admin, med, customer, 1, 900);
        var qty = fx.Medicines.GetById(med.Id)!.TotalQuantity;
        var balance = fx.Customers.GetById(customer.Id)!.BalanceMinor;

        var holding = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        Exception? writerError = null;
        var writer = OwnThread.Run(() =>
        {
            try
            {
                using var conn = fx.Factory.OpenConnection();
                using var tx = conn.BeginTransaction(deferred: false);
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE Sales
                    SET PaidAmountMinor = 100, PaymentStatus = 'Partial'
                    WHERE Id = @Id AND Status = 'Completed' AND PaidAmountMinor = 0;
                    """;
                upd.Parameters.AddWithValue("@Id", sale.Id);
                Assert.Equal(1, upd.ExecuteNonQuery());
                holding.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(8)));
                tx.Commit();
            }
            catch (Exception ex)
            {
                writerError = ex;
                holding.Set();
            }
        });

        Assert.True(holding.Wait(TimeSpan.FromSeconds(4)));
        var voidAttempt = OwnThread.Run(() => fx.Sales.VoidSale(sale.Id, "أثناء الدفع", admin.Id));
        // Not awaited: in a full run the continuation can queue behind other tests for longer than the 5 second lock timeout.
        Thread.Sleep(300);
        release.Set();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () => await voidAttempt);
        await writer.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Null(writerError);
        Assert.Equal(SaleVoidRules.PartiallyPaidMessage, ex.Message);
        var stored = fx.Sales.GetById(sale.Id)!;
        Assert.Equal(SaleStatuses.Completed, stored.Status);
        Assert.Equal(100, stored.PaidAmountMinor);
        Assert.Equal(qty, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(balance, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public async Task TwoVoids_OnlyOneRestoresStock()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx, 20);
        var customer = fx.SaveCustomer(new Customer { Name = "سباق الإلغاء" });
        var sale = Unpaid(fx, admin, med, customer, 3, 400);

        Exception? firstError = null;
        Exception? secondError = null;
        var first = OwnThread.Run(() =>
        {
            try { fx.Sales.VoidSale(sale.Id, "الأول", admin.Id); }
            catch (Exception ex) { firstError = ex; }
        });
        var second = OwnThread.Run(() =>
        {
            try { fx.Sales.VoidSale(sale.Id, "الثاني", admin.Id); }
            catch (Exception ex) { secondError = ex; }
        });
        await Task.WhenAll(first, second);

        var failures = new[] { firstError, secondError }.Count(e => e is not null);
        Assert.Equal(1, failures);
        var failure = firstError ?? secondError;
        Assert.Equal(SaleVoidRules.AlreadyVoidedMessage, failure!.Message);
        Assert.Equal(SaleStatuses.Voided, fx.Sales.GetById(sale.Id)!.Status);
        Assert.Equal(20, fx.Medicines.GetById(med.Id)!.TotalQuantity);
        Assert.Equal(0, fx.Customers.GetById(customer.Id)!.BalanceMinor);
    }

    [Fact]
    public void VoidFirst_LaterPaymentIsRejectedAndPaidStaysZero()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "بعد الإلغاء" });
        var sale = Unpaid(fx, admin, med, customer, 1, 650);
        fx.Sales.VoidSale(sale.Id, "قبل التحصيل", admin.Id);

        var ex = Assert.Throws<InvalidOperationException>(() => fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 650,
            RecordedByUserId = admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 650 }]
        }));
        Assert.Contains("ملغاة", ex.Message);
        Assert.Equal(0, fx.Sales.GetById(sale.Id)!.PaidAmountMinor);
        Assert.Equal(0, PaymentCount(fx, sale.Id));
    }

    private static Medicine Seed(TestDatabaseFixture fx, int qty = 30)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء إلغاء", SalePriceMinor = 1000, IsActive = true });
        fx.AdjustBatch(med.Id, "BASE", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), qty, 200, StockMovementTypes.PurchaseIn);
        return med;
    }

    private static Sale Unpaid(TestDatabaseFixture fx, User admin, Medicine med, Customer customer, int qty, long price) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = qty, UnitPriceMinor = price }]
        });

    private static int PaymentCount(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SalePaymentAllocations WHERE SaleId = @Id;";
        cmd.Parameters.AddWithValue("@Id", saleId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static int CountVoidMovements(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM StockMovements
            WHERE ReferenceId = @Id AND MovementType = @Type;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);
        cmd.Parameters.AddWithValue("@Type", StockMovementTypes.SaleVoidIn);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
