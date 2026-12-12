using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class PurchaseRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public PurchaseRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public Purchase CreatePurchase(PurchaseCreateRequest request)
    {
        if (request.Items.Count == 0)
            throw new ArgumentException("يجب إضافة صنف واحد على الأقل لفاتورة المشتريات.");
        if (string.IsNullOrWhiteSpace(request.RecordedByUserId))
            throw new ArgumentException("المستخدم المسجل للفاتورة غير محدد.");

        foreach (var item in request.Items)
        {
            if (string.IsNullOrWhiteSpace(item.MedicineId))
                throw new ArgumentException("معرف الدواء مطلوب لكل صنف.");
            if (item.Quantity <= 0)
                throw new ArgumentException("كمية الشراء يجب أن تكون أكبر من صفر.");
            if (item.UnitCostMinor < 0)
                throw new ArgumentException("تكلفة الوحدة يجب أن تكون موجبة.");
            if (string.IsNullOrWhiteSpace(item.ExpiryDate))
                throw new ArgumentException("تاريخ الصلاحية مطلوب لكل صنف.");
        }

        return _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            var purchaseDateUtc = request.PurchaseDateUtcOverride.HasValue
                ? UtcClock.ToIso(request.PurchaseDateUtcOverride.Value)
                : now;

            var (pharmacyId, deviceId, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(purchaseDateUtc).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"PurchaseInvoice_{year}");
            var invoiceNumber = $"PUR-{deviceCode}-{year}-{seq:D6}";

            var purchase = new Purchase
            {
                Id = Guid.NewGuid().ToString("D"),
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                InvoiceNumber = invoiceNumber,
                SupplierId = string.IsNullOrWhiteSpace(request.SupplierId) ? null : request.SupplierId,
                SupplierInvoiceRef = string.IsNullOrWhiteSpace(request.SupplierInvoiceRef) ? null : request.SupplierInvoiceRef.Trim(),
                PurchaseDateUtc = purchaseDateUtc,
                TotalCostMinor = request.Items.Sum(i => i.UnitCostMinor * i.Quantity),
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                RecordedByUserId = request.RecordedByUserId,
                CreatedAtUtc = now,
                Items = []
            };

            using (var insPurchase = conn.CreateCommand())
            {
                insPurchase.Transaction = tx;
                insPurchase.CommandText = """
                    INSERT INTO Purchases (
                        Id, PharmacyId, DeviceId, InvoiceNumber, SupplierId, SupplierInvoiceRef,
                        PurchaseDateUtc, TotalCostMinor, Notes, RecordedByUserId, CreatedAtUtc
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @InvoiceNumber, @SupplierId, @SupplierInvoiceRef,
                        @PurchaseDateUtc, @TotalCostMinor, @Notes, @RecordedByUserId, @Now
                    );
                    """;
                insPurchase.Parameters.AddWithValue("@Id", purchase.Id);
                insPurchase.Parameters.AddWithValue("@PharmacyId", purchase.PharmacyId);
                insPurchase.Parameters.AddWithValue("@DeviceId", purchase.DeviceId);
                insPurchase.Parameters.AddWithValue("@InvoiceNumber", purchase.InvoiceNumber);
                insPurchase.Parameters.AddWithValue("@SupplierId", (object?)purchase.SupplierId ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@SupplierInvoiceRef", (object?)purchase.SupplierInvoiceRef ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@PurchaseDateUtc", purchase.PurchaseDateUtc);
                insPurchase.Parameters.AddWithValue("@TotalCostMinor", purchase.TotalCostMinor);
                insPurchase.Parameters.AddWithValue("@Notes", (object?)purchase.Notes ?? DBNull.Value);
                insPurchase.Parameters.AddWithValue("@RecordedByUserId", purchase.RecordedByUserId);
                insPurchase.Parameters.AddWithValue("@Now", now);
                insPurchase.ExecuteNonQuery();
            }

            var movements = new List<StockMovement>();
            var touchedBatches = new List<MedicineBatch>();

            foreach (var reqItem in request.Items)
            {
                var batchNumber = string.IsNullOrWhiteSpace(reqItem.BatchNumber)
                    ? $"B-{DateTime.UtcNow:yyyyMMdd}"
                    : reqItem.BatchNumber.Trim();

                var batch = UpsertBatch(conn, tx, reqItem.MedicineId, batchNumber, reqItem.ExpiryDate.Trim(), reqItem.Quantity, reqItem.UnitCostMinor, now);
                touchedBatches.Add(batch);

                var lineTotal = reqItem.UnitCostMinor * reqItem.Quantity;
                var purchaseItem = new PurchaseItem
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PurchaseId = purchase.Id,
                    MedicineId = reqItem.MedicineId,
                    BatchId = batch.Id,
                    BatchNumber = batch.BatchNumber,
                    ExpiryDate = batch.ExpiryDate,
                    Quantity = reqItem.Quantity,
                    UnitCostMinor = reqItem.UnitCostMinor,
                    LineTotalMinor = lineTotal
                };
                purchase.Items.Add(purchaseItem);

                using (var insItem = conn.CreateCommand())
                {
                    insItem.Transaction = tx;
                    insItem.CommandText = """
                        INSERT INTO PurchaseItems (
                            Id, PurchaseId, MedicineId, BatchId, BatchNumber,
                            ExpiryDate, Quantity, UnitCostMinor, LineTotalMinor
                        ) VALUES (
                            @Id, @PurchaseId, @MedicineId, @BatchId, @BatchNumber,
                            @ExpiryDate, @Quantity, @UnitCostMinor, @LineTotalMinor
                        );
                        """;
                    insItem.Parameters.AddWithValue("@Id", purchaseItem.Id);
                    insItem.Parameters.AddWithValue("@PurchaseId", purchaseItem.PurchaseId);
                    insItem.Parameters.AddWithValue("@MedicineId", purchaseItem.MedicineId);
                    insItem.Parameters.AddWithValue("@BatchId", purchaseItem.BatchId);
                    insItem.Parameters.AddWithValue("@BatchNumber", purchaseItem.BatchNumber);
                    insItem.Parameters.AddWithValue("@ExpiryDate", purchaseItem.ExpiryDate);
                    insItem.Parameters.AddWithValue("@Quantity", purchaseItem.Quantity);
                    insItem.Parameters.AddWithValue("@UnitCostMinor", purchaseItem.UnitCostMinor);
                    insItem.Parameters.AddWithValue("@LineTotalMinor", purchaseItem.LineTotalMinor);
                    insItem.ExecuteNonQuery();
                }

                // Keep Medicine default purchase price updated to latest cost
                using (var updMed = conn.CreateCommand())
                {
                    updMed.Transaction = tx;
                    updMed.CommandText = """
                        UPDATE Medicines
                        SET DefaultPurchasePriceMinor = @Cost, UpdatedAtUtc = @Now, RowVersion = RowVersion + 1
                        WHERE Id = @MedicineId;
                        """;
                    updMed.Parameters.AddWithValue("@Cost", reqItem.UnitCostMinor);
                    updMed.Parameters.AddWithValue("@Now", now);
                    updMed.Parameters.AddWithValue("@MedicineId", reqItem.MedicineId);
                    updMed.ExecuteNonQuery();
                }

                var movement = new StockMovement
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PharmacyId = pharmacyId,
                    DeviceId = deviceId,
                    MedicineId = reqItem.MedicineId,
                    BatchId = batch.Id,
                    MovementType = StockMovementTypes.PurchaseIn,
                    QuantityDelta = reqItem.Quantity,
                    UnitCostMinor = reqItem.UnitCostMinor,
                    ReferenceType = "Purchase",
                    ReferenceId = purchase.Id,
                    Notes = $"فاتورة مشتريات {invoiceNumber}",
                    OccurredAtUtc = purchaseDateUtc
                };
                movements.Add(movement);

                using var insMov = conn.CreateCommand();
                insMov.Transaction = tx;
                insMov.CommandText = """
                    INSERT INTO StockMovements (
                        Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                        QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, Notes, OccurredAtUtc
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @MedicineId, @BatchId, @MovementType,
                        @Delta, @Cost, 'Purchase', @RefId, @Notes, @OccurredAtUtc
                    );
                    """;
                insMov.Parameters.AddWithValue("@Id", movement.Id);
                insMov.Parameters.AddWithValue("@PharmacyId", movement.PharmacyId);
                insMov.Parameters.AddWithValue("@DeviceId", movement.DeviceId);
                insMov.Parameters.AddWithValue("@MedicineId", movement.MedicineId);
                insMov.Parameters.AddWithValue("@BatchId", movement.BatchId);
                insMov.Parameters.AddWithValue("@MovementType", movement.MovementType);
                insMov.Parameters.AddWithValue("@Delta", movement.QuantityDelta);
                insMov.Parameters.AddWithValue("@Cost", movement.UnitCostMinor);
                insMov.Parameters.AddWithValue("@RefId", movement.ReferenceId);
                insMov.Parameters.AddWithValue("@Notes", movement.Notes);
                insMov.Parameters.AddWithValue("@OccurredAtUtc", movement.OccurredAtUtc);
                insMov.ExecuteNonQuery();
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Purchase, purchase.Id, SyncOperations.Append, new
            {
                Purchase = purchase,
                Batches = touchedBatches,
                StockMovements = movements
            });

            return purchase;
        });
    }

    public List<Purchase> GetRecent(int limit = 50)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, p.PharmacyId, p.DeviceId, p.InvoiceNumber, p.SupplierId,
                   COALESCE(s.Name, 'مورد غير محدد'), p.SupplierInvoiceRef,
                   p.PurchaseDateUtc, p.TotalCostMinor, p.Notes, p.RecordedByUserId,
                   u.FullName, p.CreatedAtUtc
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            INNER JOIN Users u ON u.Id = p.RecordedByUserId
            ORDER BY p.PurchaseDateUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);

        var list = new List<Purchase>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new Purchase
            {
                Id = r.GetString(0),
                PharmacyId = r.GetString(1),
                DeviceId = r.GetString(2),
                InvoiceNumber = r.GetString(3),
                SupplierId = r.IsDBNull(4) ? null : r.GetString(4),
                SupplierName = r.GetString(5),
                SupplierInvoiceRef = r.IsDBNull(6) ? null : r.GetString(6),
                PurchaseDateUtc = r.GetString(7),
                TotalCostMinor = r.GetInt64(8),
                Notes = r.IsDBNull(9) ? null : r.GetString(9),
                RecordedByUserId = r.GetString(10),
                RecordedByFullName = r.GetString(11),
                CreatedAtUtc = r.GetString(12)
            });
        }
        return list;
    }

    private static MedicineBatch UpsertBatch(
        SqliteConnection conn,
        SqliteTransaction tx,
        string medicineId,
        string batchNumber,
        string expiryDate,
        int quantityToAdd,
        long unitCostMinor,
        string now)
    {
        using var upsert = conn.CreateCommand();
        upsert.Transaction = tx;
        upsert.CommandText = """
            INSERT INTO MedicineBatches (
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc
            ) VALUES (
                @Id, @MedicineId, @BatchNumber, @ExpiryDate, @Qty,
                @Cost, 1, @Now, @Now
            )
            ON CONFLICT(MedicineId, BatchNumber, ExpiryDate) DO UPDATE SET
                QuantityRemaining = MedicineBatches.QuantityRemaining + excluded.QuantityRemaining,
                UnitCostMinor = CASE
                    WHEN MedicineBatches.QuantityRemaining > 0 THEN MedicineBatches.UnitCostMinor
                    ELSE excluded.UnitCostMinor
                END,
                RowVersion = MedicineBatches.RowVersion + 1,
                UpdatedAtUtc = excluded.UpdatedAtUtc
            RETURNING
                Id, MedicineId, BatchNumber, ExpiryDate, QuantityRemaining,
                UnitCostMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc;
            """;
        upsert.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString("D"));
        upsert.Parameters.AddWithValue("@MedicineId", medicineId);
        upsert.Parameters.AddWithValue("@BatchNumber", batchNumber);
        upsert.Parameters.AddWithValue("@ExpiryDate", expiryDate);
        upsert.Parameters.AddWithValue("@Qty", quantityToAdd);
        upsert.Parameters.AddWithValue("@Cost", unitCostMinor);
        upsert.Parameters.AddWithValue("@Now", now);

        using var r = upsert.ExecuteReader();
        if (!r.Read())
            throw new InvalidOperationException("تعذر حفظ تشغيلة المشتريات.");

        return new MedicineBatch
        {
            Id = r.GetString(0),
            MedicineId = r.GetString(1),
            BatchNumber = r.GetString(2),
            ExpiryDate = r.GetString(3),
            QuantityRemaining = r.GetInt32(4),
            UnitCostMinor = r.GetInt64(5),
            RowVersion = r.GetInt64(6),
            CreatedAtUtc = r.GetString(7),
            UpdatedAtUtc = r.GetString(8)
        };
    }
}
