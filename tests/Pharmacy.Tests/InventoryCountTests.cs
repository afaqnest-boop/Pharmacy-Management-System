using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class InventoryCountTests
{
    [Fact]
    public void ShortageCapPolicy_CapsShortageAtBook_AndPassesSurplus_ButIsNotActive()
    {
        Assert.False(InventoryShortageCapPolicy.Enabled);
        Assert.Equal(0, InventoryShortageCapPolicy.CapShortageAtBook(10, 10));
        Assert.Equal(3, InventoryShortageCapPolicy.CapShortageAtBook(10, 13));
        Assert.Equal(-4, InventoryShortageCapPolicy.CapShortageAtBook(10, 6));
        Assert.Equal(-10, InventoryShortageCapPolicy.CapShortageAtBook(10, 0));
        Assert.Equal(-10, InventoryShortageCapPolicy.CapShortageAtBook(10, -5)); // counted clamped by caller; delta still capped
        Assert.Equal(0, InventoryShortageCapPolicy.CapShortageAtBook(0, 0));
        Assert.Equal(2, InventoryShortageCapPolicy.CapShortageAtBook(0, 2));
        Assert.Null(typeof(InventoryCountRules).GetMethod("ComputeAppliedDelta"));
    }

    [Fact]
    public void Complete_AppliesBatchSafeAdjustments_WithoutNegativeQty()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);

        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء جرد",
            Barcode = "CNT-001",
            DefaultPurchasePriceMinor = 1000,
            SalePriceMinor = 2000,
            ReorderLevel = 2
        });

        fx.AdjustBatch(
            med.Id, "LOT-A", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
            quantityDelta: 10, unitCostMinor: 1000,
            movementType: StockMovementTypes.Adjustment, notes: "seed");

        var session = counts.Start(new InventoryCountStartRequest
        {
            Name = "جلسة اختبار",
            CreatedByUserId = admin.Id
        });
        Assert.Equal(InventoryCountStatuses.Open, session.Status);
        Assert.Single(session.Lines);
        Assert.Equal(10, session.Lines[0].BookQty);

        Accept(counts, session, session.Lines[0], 7, admin.Id);

        var done = counts.Complete(session.Id, admin.Id);
        Assert.Equal(InventoryCountStatuses.Completed, done.Status);

        var batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Single(batches);
        Assert.Equal(7, batches[0].QuantityRemaining);

        var session2 = counts.Start(new InventoryCountStartRequest
        {
            Name = "جلسة زيادة",
            CreatedByUserId = admin.Id
        });
        Accept(counts, session2, session2.Lines[0], 12, admin.Id);
        counts.Complete(session2.Id, admin.Id);

        batches = fx.Medicines.GetBatchesForMedicine(med.Id, includeEmpty: true);
        Assert.Equal(12, batches[0].QuantityRemaining);
    }

    [Fact]
    public void SaleAfterPhysicalCount_BeforeAccept_DoesNotRestoreSoldUnits()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 10);
        var session = counts.Start(new InventoryCountStartRequest { Name = "بعد العد", CreatedByUserId = admin.Id });
        var line = session.Lines[0];

        counts.ArmLine(session.Id, line.Id, admin.Id);
        Sell(fx, admin, med.Id, 2, 2000);
        var rejected = counts.AcceptLineEdit(session.Id, line.Id, 10, null, admin.Id);
        Assert.False(rejected.Accepted);
        Assert.Equal(8, rejected.ExpectedQty);
        Assert.Equal(8, Qty(fx, med.Id));

        var accepted = counts.AcceptLineEdit(session.Id, line.Id, 8, null, admin.Id);
        Assert.True(accepted.Accepted);
        counts.Complete(session.Id, admin.Id);
        Assert.Equal(8, Qty(fx, med.Id));
        Assert.Equal(0, CountAdjustments(fx, session.Id));
    }

    [Fact]
    public void SaleBeforePhysicalCount_StaysDeducted()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 10);
        var session = counts.Start(new InventoryCountStartRequest { Name = "قبل العد", CreatedByUserId = admin.Id });
        Sell(fx, admin, med.Id, 2, 2000);

        var armed = counts.ArmLine(session.Id, session.Lines[0].Id, admin.Id);
        Assert.Equal(8, armed.ExpectedQty);
        Accept(counts, session, session.Lines[0], 8, admin.Id);
        counts.Complete(session.Id, admin.Id);
        Assert.Equal(8, Qty(fx, med.Id));
    }

    [Fact]
    public void PurchaseAfterAcceptedCount_BeforeComplete_IsKept()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 10);
        var session = counts.Start(new InventoryCountStartRequest { Name = "شراء", CreatedByUserId = admin.Id });
        Accept(counts, session, session.Lines[0], 10, admin.Id);

        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد الجرد" });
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
                    BatchNumber = "LOT-A",
                    ExpiryDate = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
                    Quantity = 5,
                    UnitCostMinor = 1000
                }
            ]
        });

        counts.Complete(session.Id, admin.Id);
        Assert.Equal(15, Qty(fx, med.Id));
        Assert.Equal(0, CountAdjustments(fx, session.Id));
    }

    [Fact]
    public void Complete_RollsBackWhenProjectedQuantityWouldBeNegative()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 10);
        var session = counts.Start(new InventoryCountStartRequest { Name = "سالب", CreatedByUserId = admin.Id });
        Accept(counts, session, session.Lines[0], 2, admin.Id);
        Sell(fx, admin, med.Id, 9, 2000);

        Assert.Throws<InvalidOperationException>(() => counts.Complete(session.Id, admin.Id));
        Assert.Equal(1, Qty(fx, med.Id));
        Assert.Equal(InventoryCountStatuses.Open, counts.GetById(session.Id)!.Status);
    }

    [Fact]
    public void Cashier_CanDraft_ButCannotComplete()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Users.Authenticate("admin", "1234")!;
        var cashier = fx.Users.Create("cashier1", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 4);
        var session = counts.Start(new InventoryCountStartRequest { Name = "صلاحية", CreatedByUserId = admin.Id });
        Accept(counts, session, session.Lines[0], 4, cashier.Id);
        Assert.Throws<InvalidOperationException>(() => counts.Complete(session.Id, cashier.Id));
        Assert.Equal(4, Qty(fx, med.Id));
    }

    [Fact]
    public async Task MovementLockCommitsFirst_ArmSeesPostMovementQuantity()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 10);
        var session = counts.Start(new InventoryCountStartRequest { Name = "قفل الحركة", CreatedByUserId = admin.Id });
        var line = session.Lines[0];
        var batchId = line.BatchId!;

        var holding = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        Exception? writerError = null;

        var writer = OwnThread.Run(() =>
        {
            try
            {
                using var conn = fx.Factory.OpenConnection();
                using var tx = conn.BeginTransaction(deferred: false);
                using (var upd = conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE MedicineBatches
                        SET QuantityRemaining = QuantityRemaining - 2, RowVersion = RowVersion + 1
                        WHERE Id = @Id;
                        """;
                    upd.Parameters.AddWithValue("@Id", batchId);
                    upd.ExecuteNonQuery();
                }

                var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
                StockLedger.Insert(conn, tx, new StockMovement
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PharmacyId = pharmacyId,
                    DeviceId = deviceId,
                    MedicineId = med.Id,
                    BatchId = batchId,
                    MovementType = StockMovementTypes.Adjustment,
                    QuantityDelta = -2,
                    UnitCostMinor = 1000,
                    ReferenceType = "Adjustment",
                    ReferenceId = "race-sale",
                    OccurredAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
                });
                holding.Set();
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                    throw new TimeoutException("الجرد لم يبدأ أثناء قفل الحركة.");
                tx.Commit();
            }
            catch (Exception ex)
            {
                writerError = ex;
                holding.Set();
            }
        });

        Assert.True(holding.Wait(TimeSpan.FromSeconds(4)));
        var arm = OwnThread.Run(() => counts.ArmLine(session.Id, line.Id, admin.Id));
        Thread.Sleep(300);
        release.Set();
        var armed = await arm;
        await writer.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Null(writerError);
        Assert.Equal(8, armed.ExpectedQty);

        var accepted = counts.AcceptLineEdit(session.Id, line.Id, 8, null, admin.Id);
        Assert.True(accepted.Accepted);
        counts.Complete(session.Id, admin.Id);
        Assert.Equal(8, Qty(fx, med.Id));
    }

    [Fact]
    public async Task CountLockCommitsFirst_LaterMovementIsKept()
    {
        using var fx = new TestDatabaseFixture();
        var admin = fx.Admin;
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = SeedMedicine(fx, 10);
        var session = counts.Start(new InventoryCountStartRequest { Name = "قفل الجرد", CreatedByUserId = admin.Id });
        var line = session.Lines[0];
        var batchId = line.BatchId!;

        var movementStarted = new ManualResetEventSlim(false);
        Exception? movementError = null;
        using var countConn = fx.Factory.OpenConnection();
        using var countTx = countConn.BeginTransaction(deferred: false);
        var seq = StockLedger.MaxSeqForBatch(countConn, countTx, batchId);
        var qty = StockLedger.ReadQuantity(countConn, countTx, batchId);
        Assert.Equal(10, qty);
        using (var upd = countConn.CreateCommand())
        {
            upd.Transaction = countTx;
            upd.CommandText = """
                UPDATE InventoryCountLines
                SET ObservedThroughMovementSeq = @Seq,
                    ExpectedQtyAtObservation = @Qty,
                    ObservationAccepted = 1,
                    CountedQty = @Qty,
                    CountedAtUtc = @Now
                WHERE Id = @Id;
                """;
            upd.Parameters.AddWithValue("@Seq", seq);
            upd.Parameters.AddWithValue("@Qty", qty);
            upd.Parameters.AddWithValue("@Now", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
            upd.Parameters.AddWithValue("@Id", line.Id);
            upd.ExecuteNonQuery();
        }

        var movement = OwnThread.Run(() =>
        {
            try
            {
                movementStarted.Set();
                fx.AdjustBatch(med.Id, "LOT-A", line.ExpiryDate, -2, 1000, StockMovementTypes.Adjustment, "after look");
            }
            catch (Exception ex)
            {
                movementError = ex;
            }
        });

        Assert.True(movementStarted.Wait(TimeSpan.FromSeconds(2)));
        Thread.Sleep(400);
        countTx.Commit();
        await movement.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Null(movementError);

        counts.Complete(session.Id, admin.Id);
        Assert.Equal(8, Qty(fx, med.Id));
    }

    private static void Accept(InventoryCountRepository counts, InventoryCountSession session, InventoryCountLine line, int qty, string userId)
    {
        counts.ArmLine(session.Id, line.Id, userId);
        var result = counts.AcceptLineEdit(session.Id, line.Id, qty, null, userId);
        Assert.True(result.Accepted);
    }

    private static Medicine SeedMedicine(TestDatabaseFixture fx, int qty)
    {
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "دواء جرد",
            Barcode = "CNT-" + Guid.NewGuid().ToString("N")[..8],
            DefaultPurchasePriceMinor = 1000,
            SalePriceMinor = 2000,
            ReorderLevel = 1
        });
        fx.AdjustBatch(
            med.Id, "LOT-A", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
            qty, 1000, StockMovementTypes.Adjustment, "seed");
        return med;
    }

    private static void Sell(TestDatabaseFixture fx, User admin, string medicineId, int qty, long price)
    {
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            PaidAmountMinor = price * qty,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = qty, UnitPriceMinor = price }]
        });
    }

    private static int Qty(TestDatabaseFixture fx, string medicineId) =>
        fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true).Sum(b => b.QuantityRemaining);

    private static int CountAdjustments(TestDatabaseFixture fx, string sessionId)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM StockMovements WHERE ReferenceType = 'InventoryCount' AND ReferenceId = @Id AND QuantityDelta <> 0;";
        cmd.Parameters.AddWithValue("@Id", sessionId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
