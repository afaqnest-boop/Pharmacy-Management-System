using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class SalesRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public SalesRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    /// <summary>
    /// Completes a POS sale atomically: deducts batches using FEFO (First-Expired-First-Out),
    /// snapshots UnitCostMinor per dispensed batch, writes immutable StockMovements, and enqueues
    /// a single self-contained Sale aggregate event into SyncOutbox.
    /// </summary>
    public Sale CompleteSale(SaleCheckoutRequest request)
    {
        if (request.Items.Count == 0)
            throw new ArgumentException("السلة فارغة. يرجى إضافة دواء واحد على الأقل.");
        if (string.IsNullOrWhiteSpace(request.CashierUserId))
            throw new ArgumentException("المستخدم غير محدد.");
        if (request.DiscountMinor < 0)
            throw new ArgumentException("الخصم لا يمكن أن يكون سالباً.");
        var discountReason = string.IsNullOrWhiteSpace(request.DiscountReason)
            ? null
            : request.DiscountReason.Trim();
        if (request.DiscountMinor > 0 && string.IsNullOrWhiteSpace(discountReason))
            throw new ArgumentException("أدخل سبب الخصم");

        return _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            var saleDateUtc = request.SaleDateUtcOverride.HasValue
                ? UtcClock.ToIso(request.SaleDateUtcOverride.Value)
                : now;

            var (pharmacyId, deviceId, deviceCode) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);
            var year = UtcClock.ParseUtc(saleDateUtc).Year;
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, $"SaleInvoice_{year}");
            var invoiceNumber = $"INV-{deviceCode}-{year}-{seq:D6}";

            var saleId = Guid.NewGuid().ToString("D");
            var saleItems = new List<SaleItem>();
            var movements = new List<StockMovement>();
            long subtotalMinor = 0;

            foreach (var reqItem in request.Items)
            {
                if (reqItem.Quantity <= 0)
                    throw new ArgumentException("الكمية يجب أن تكون أكبر من صفر.");
                if (reqItem.UnitPriceMinor < 0)
                    throw new ArgumentException("سعر البيع يجب أن يكون موجباً.");

                // Lookup medicine name
                string medicineName;
                using (var medCmd = conn.CreateCommand())
                {
                    medCmd.Transaction = tx;
                    medCmd.CommandText = "SELECT ArabicName FROM Medicines WHERE Id = @Id AND DeletedAtUtc IS NULL;";
                    medCmd.Parameters.AddWithValue("@Id", reqItem.MedicineId);
                    var obj = medCmd.ExecuteScalar();
                    if (obj is null)
                        throw new InvalidOperationException("الدواء غير موجود في قاعدة البيانات.");
                    medicineName = obj.ToString()!;
                }

                // FEFO among sellable batches only. ExpiryDate is inclusive of today.
                var batches = new List<(string BatchId, int QtyRemaining, long UnitCostMinor)>();
                using (var batchCmd = conn.CreateCommand())
                {
                    batchCmd.Transaction = tx;
                    batchCmd.CommandText = """
                        SELECT Id, QuantityRemaining, UnitCostMinor
                        FROM MedicineBatches
                        WHERE MedicineId = @MedicineId
                          AND QuantityRemaining > 0
                          AND ExpiryDate >= @Today
                        ORDER BY ExpiryDate ASC, CreatedAtUtc ASC;
                        """;
                    batchCmd.Parameters.AddWithValue("@MedicineId", reqItem.MedicineId);
                    batchCmd.Parameters.AddWithValue("@Today", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    using var r = batchCmd.ExecuteReader();
                    while (r.Read())
                        batches.Add((r.GetString(0), r.GetInt32(1), r.GetInt64(2)));
                }

                var totalAvailable = batches.Sum(b => b.QtyRemaining);
                if (totalAvailable < reqItem.Quantity)
                {
                    throw new InvalidOperationException(
                        $"الكمية القابلة للبيع من '{medicineName}' غير كافية. المتاح (غير منتهي الصلاحية): {totalAvailable}، المطلوب: {reqItem.Quantity}.");
                }

                var remainingToDispense = reqItem.Quantity;
                foreach (var (batchId, qtyRemaining, unitCostMinor) in batches)
                {
                    if (remainingToDispense <= 0) break;
                    var take = Math.Min(remainingToDispense, qtyRemaining);
                    remainingToDispense -= take;

                    using (var updBatch = conn.CreateCommand())
                    {
                        updBatch.Transaction = tx;
                        updBatch.CommandText = """
                            UPDATE MedicineBatches
                            SET QuantityRemaining = QuantityRemaining - @Take,
                                RowVersion = RowVersion + 1,
                                UpdatedAtUtc = @Now
                            WHERE Id = @BatchId
                              AND QuantityRemaining >= @Take;
                            """;
                        updBatch.Parameters.AddWithValue("@Take", take);
                        updBatch.Parameters.AddWithValue("@Now", now);
                        updBatch.Parameters.AddWithValue("@BatchId", batchId);
                        if (updBatch.ExecuteNonQuery() != 1)
                        {
                            throw new InvalidOperationException(
                                $"تعذر خصم الكمية من '{medicineName}' لأن رصيد التشغيلة لم يعد كافياً. لم يتم حفظ الفاتورة.");
                        }
                    }

                    var lineTotal = reqItem.UnitPriceMinor * take;
                    subtotalMinor += lineTotal;

                    saleItems.Add(new SaleItem
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        SaleId = saleId,
                        MedicineId = reqItem.MedicineId,
                        MedicineArabicName = medicineName,
                        BatchId = batchId,
                        Quantity = take,
                        UnitPriceMinor = reqItem.UnitPriceMinor,
                        UnitCostMinor = unitCostMinor,
                        LineTotalMinor = lineTotal
                    });

                    movements.Add(new StockMovement
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        PharmacyId = pharmacyId,
                        DeviceId = deviceId,
                        MedicineId = reqItem.MedicineId,
                        BatchId = batchId,
                        MovementType = StockMovementTypes.SaleOut,
                        QuantityDelta = -take,
                        UnitCostMinor = unitCostMinor,
                        ReferenceType = "Sale",
                        ReferenceId = saleId,
                        Notes = $"فاتورة بيع {invoiceNumber}",
                        OccurredAtUtc = saleDateUtc
                    });
                }
            }

            if (request.DiscountMinor > subtotalMinor)
                throw new ArgumentException("قيمة الخصم أكبر من إجمالي الفاتورة.");

            var netTotalMinor = subtotalMinor - request.DiscountMinor;
            var paidMinor = request.PaidAmountMinor <= 0 ? netTotalMinor : request.PaidAmountMinor;
            if (paidMinor < netTotalMinor)
                throw new ArgumentException("المبلغ المدفوع أقل من صافي الفاتورة.");

            var changeMinor = paidMinor - netTotalMinor;

            string? cashierName = null;
            using (var uCmd = conn.CreateCommand())
            {
                uCmd.Transaction = tx;
                uCmd.CommandText = "SELECT FullName FROM Users WHERE Id = @Id;";
                uCmd.Parameters.AddWithValue("@Id", request.CashierUserId);
                cashierName = uCmd.ExecuteScalar()?.ToString();
            }

            var sale = new Sale
            {
                Id = saleId,
                PharmacyId = pharmacyId,
                DeviceId = deviceId,
                InvoiceNumber = invoiceNumber,
                SaleDateUtc = saleDateUtc,
                CustomerName = string.IsNullOrWhiteSpace(request.CustomerName) ? null : request.CustomerName.Trim(),
                SubtotalMinor = subtotalMinor,
                DiscountMinor = request.DiscountMinor,
                DiscountReason = discountReason,
                NetTotalMinor = netTotalMinor,
                PaidAmountMinor = paidMinor,
                ChangeAmountMinor = changeMinor,
                PaymentMethod = string.IsNullOrWhiteSpace(request.PaymentMethod) ? PaymentMethods.Cash : request.PaymentMethod,
                Status = SaleStatuses.Completed,
                CashierUserId = request.CashierUserId,
                CashierFullName = cashierName,
                CreatedAtUtc = now,
                Items = saleItems
            };

            using (var insSale = conn.CreateCommand())
            {
                insSale.Transaction = tx;
                insSale.CommandText = """
                    INSERT INTO Sales (
                        Id, PharmacyId, DeviceId, InvoiceNumber, SaleDateUtc, CustomerName,
                        SubtotalMinor, DiscountMinor, DiscountReason, NetTotalMinor, PaidAmountMinor, ChangeAmountMinor,
                        PaymentMethod, Status, CashierUserId, CreatedAtUtc
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @InvoiceNumber, @SaleDateUtc, @CustomerName,
                        @SubtotalMinor, @DiscountMinor, @DiscountReason, @NetTotalMinor, @PaidAmountMinor, @ChangeAmountMinor,
                        @PaymentMethod, @Status, @CashierUserId, @Now
                    );
                    """;
                insSale.Parameters.AddWithValue("@Id", sale.Id);
                insSale.Parameters.AddWithValue("@PharmacyId", sale.PharmacyId);
                insSale.Parameters.AddWithValue("@DeviceId", sale.DeviceId);
                insSale.Parameters.AddWithValue("@InvoiceNumber", sale.InvoiceNumber);
                insSale.Parameters.AddWithValue("@SaleDateUtc", sale.SaleDateUtc);
                insSale.Parameters.AddWithValue("@CustomerName", (object?)sale.CustomerName ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@SubtotalMinor", sale.SubtotalMinor);
                insSale.Parameters.AddWithValue("@DiscountMinor", sale.DiscountMinor);
                insSale.Parameters.AddWithValue("@DiscountReason", (object?)sale.DiscountReason ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@NetTotalMinor", sale.NetTotalMinor);
                insSale.Parameters.AddWithValue("@PaidAmountMinor", sale.PaidAmountMinor);
                insSale.Parameters.AddWithValue("@ChangeAmountMinor", sale.ChangeAmountMinor);
                insSale.Parameters.AddWithValue("@PaymentMethod", sale.PaymentMethod);
                insSale.Parameters.AddWithValue("@Status", sale.Status);
                insSale.Parameters.AddWithValue("@CashierUserId", sale.CashierUserId);
                insSale.Parameters.AddWithValue("@Now", now);
                insSale.ExecuteNonQuery();
            }

            foreach (var item in saleItems)
            {
                using var insItem = conn.CreateCommand();
                insItem.Transaction = tx;
                insItem.CommandText = """
                    INSERT INTO SaleItems (
                        Id, SaleId, MedicineId, BatchId, Quantity,
                        UnitPriceMinor, UnitCostMinor, LineTotalMinor
                    ) VALUES (
                        @Id, @SaleId, @MedicineId, @BatchId, @Quantity,
                        @UnitPriceMinor, @UnitCostMinor, @LineTotalMinor
                    );
                    """;
                insItem.Parameters.AddWithValue("@Id", item.Id);
                insItem.Parameters.AddWithValue("@SaleId", item.SaleId);
                insItem.Parameters.AddWithValue("@MedicineId", item.MedicineId);
                insItem.Parameters.AddWithValue("@BatchId", (object?)item.BatchId ?? DBNull.Value);
                insItem.Parameters.AddWithValue("@Quantity", item.Quantity);
                insItem.Parameters.AddWithValue("@UnitPriceMinor", item.UnitPriceMinor);
                insItem.Parameters.AddWithValue("@UnitCostMinor", item.UnitCostMinor);
                insItem.Parameters.AddWithValue("@LineTotalMinor", item.LineTotalMinor);
                insItem.ExecuteNonQuery();
            }

            foreach (var movement in movements)
            {
                using var insMov = conn.CreateCommand();
                insMov.Transaction = tx;
                insMov.CommandText = """
                    INSERT INTO StockMovements (
                        Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                        QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, Notes, OccurredAtUtc
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @MedicineId, @BatchId, @MovementType,
                        @Delta, @Cost, 'Sale', @RefId, @Notes, @OccurredAtUtc
                    );
                    """;
                insMov.Parameters.AddWithValue("@Id", movement.Id);
                insMov.Parameters.AddWithValue("@PharmacyId", movement.PharmacyId);
                insMov.Parameters.AddWithValue("@DeviceId", movement.DeviceId);
                insMov.Parameters.AddWithValue("@MedicineId", movement.MedicineId);
                insMov.Parameters.AddWithValue("@BatchId", (object?)movement.BatchId ?? DBNull.Value);
                insMov.Parameters.AddWithValue("@MovementType", movement.MovementType);
                insMov.Parameters.AddWithValue("@Delta", movement.QuantityDelta);
                insMov.Parameters.AddWithValue("@Cost", movement.UnitCostMinor);
                insMov.Parameters.AddWithValue("@RefId", movement.ReferenceId);
                insMov.Parameters.AddWithValue("@Notes", (object?)movement.Notes ?? DBNull.Value);
                insMov.Parameters.AddWithValue("@OccurredAtUtc", movement.OccurredAtUtc);
                insMov.ExecuteNonQuery();
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Sale, sale.Id, SyncOperations.Append, new
            {
                Sale = sale,
                StockMovements = movements
            });

            return sale;
        });
    }

    public void VoidSale(string saleId, string reason)
    {
        _uow.Execute((conn, tx) =>
        {
            var now = UtcClock.NowIso();
            var (pharmacyId, deviceId, _) = SqliteUnitOfWork.GetSyncIdentity(conn, tx);

            using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT Status, InvoiceNumber FROM Sales WHERE Id = @Id;";
                check.Parameters.AddWithValue("@Id", saleId);
                using var r = check.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("الفاتورة غير موجودة.");
                if (r.GetString(0) == SaleStatuses.Voided)
                    throw new InvalidOperationException("هذه الفاتورة ملغاة مسبقاً.");
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE Sales SET Status = @Status WHERE Id = @Id;";
                upd.Parameters.AddWithValue("@Status", SaleStatuses.Voided);
                upd.Parameters.AddWithValue("@Id", saleId);
                upd.ExecuteNonQuery();
            }

            var items = new List<(string MedicineId, string? BatchId, int Qty, long Cost)>();
            using (var getItems = conn.CreateCommand())
            {
                getItems.Transaction = tx;
                getItems.CommandText = "SELECT MedicineId, BatchId, Quantity, UnitCostMinor FROM SaleItems WHERE SaleId = @SaleId;";
                getItems.Parameters.AddWithValue("@SaleId", saleId);
                using var r = getItems.ExecuteReader();
                while (r.Read())
                {
                    items.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2), r.GetInt64(3)));
                }
            }

            var movements = new List<StockMovement>();
            foreach (var (medicineId, batchId, qty, cost) in items)
            {
                if (!string.IsNullOrEmpty(batchId))
                {
                    using var restore = conn.CreateCommand();
                    restore.Transaction = tx;
                    restore.CommandText = """
                        UPDATE MedicineBatches
                        SET QuantityRemaining = QuantityRemaining + @Qty,
                            RowVersion = RowVersion + 1,
                            UpdatedAtUtc = @Now
                        WHERE Id = @BatchId;
                        """;
                    restore.Parameters.AddWithValue("@Qty", qty);
                    restore.Parameters.AddWithValue("@Now", now);
                    restore.Parameters.AddWithValue("@BatchId", batchId);
                    restore.ExecuteNonQuery();
                }

                var mov = new StockMovement
                {
                    Id = Guid.NewGuid().ToString("D"),
                    PharmacyId = pharmacyId,
                    DeviceId = deviceId,
                    MedicineId = medicineId,
                    BatchId = batchId,
                    MovementType = StockMovementTypes.SaleVoidIn,
                    QuantityDelta = qty,
                    UnitCostMinor = cost,
                    ReferenceType = "SaleVoid",
                    ReferenceId = saleId,
                    Notes = reason,
                    OccurredAtUtc = now
                };
                movements.Add(mov);

                using var insMov = conn.CreateCommand();
                insMov.Transaction = tx;
                insMov.CommandText = """
                    INSERT INTO StockMovements (
                        Id, PharmacyId, DeviceId, MedicineId, BatchId, MovementType,
                        QuantityDelta, UnitCostMinor, ReferenceType, ReferenceId, Notes, OccurredAtUtc
                    ) VALUES (
                        @Id, @PharmacyId, @DeviceId, @MedicineId, @BatchId, @MovementType,
                        @Delta, @Cost, 'SaleVoid', @RefId, @Notes, @Now
                    );
                    """;
                insMov.Parameters.AddWithValue("@Id", mov.Id);
                insMov.Parameters.AddWithValue("@PharmacyId", mov.PharmacyId);
                insMov.Parameters.AddWithValue("@DeviceId", mov.DeviceId);
                insMov.Parameters.AddWithValue("@MedicineId", mov.MedicineId);
                insMov.Parameters.AddWithValue("@BatchId", (object?)mov.BatchId ?? DBNull.Value);
                insMov.Parameters.AddWithValue("@MovementType", mov.MovementType);
                insMov.Parameters.AddWithValue("@Delta", mov.QuantityDelta);
                insMov.Parameters.AddWithValue("@Cost", mov.UnitCostMinor);
                insMov.Parameters.AddWithValue("@RefId", mov.ReferenceId);
                insMov.Parameters.AddWithValue("@Notes", (object?)mov.Notes ?? DBNull.Value);
                insMov.Parameters.AddWithValue("@Now", now);
                insMov.ExecuteNonQuery();
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Sale, saleId, SyncOperations.Upsert, new
            {
                SaleId = saleId,
                Status = SaleStatuses.Voided,
                VoidedAtUtc = now,
                Reason = reason,
                StockMovements = movements
            });
        });
    }

    public Sale? GetById(string saleId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.PharmacyId, s.DeviceId, s.InvoiceNumber, s.SaleDateUtc, s.CustomerName,
                   s.SubtotalMinor, s.DiscountMinor, s.DiscountReason, s.NetTotalMinor, s.PaidAmountMinor, s.ChangeAmountMinor,
                   s.PaymentMethod, s.Status, s.CashierUserId, u.FullName, s.CreatedAtUtc
            FROM Sales s
            INNER JOIN Users u ON u.Id = s.CashierUserId
            WHERE s.Id = @Id;
            """;
        cmd.Parameters.AddWithValue("@Id", saleId);

        Sale? sale = null;
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                sale = new Sale
                {
                    Id = r.GetString(0),
                    PharmacyId = r.GetString(1),
                    DeviceId = r.GetString(2),
                    InvoiceNumber = r.GetString(3),
                    SaleDateUtc = r.GetString(4),
                    CustomerName = r.IsDBNull(5) ? null : r.GetString(5),
                    SubtotalMinor = r.GetInt64(6),
                    DiscountMinor = r.GetInt64(7),
                    DiscountReason = r.IsDBNull(8) ? null : r.GetString(8),
                    NetTotalMinor = r.GetInt64(9),
                    PaidAmountMinor = r.GetInt64(10),
                    ChangeAmountMinor = r.GetInt64(11),
                    PaymentMethod = r.GetString(12),
                    Status = r.GetString(13),
                    CashierUserId = r.GetString(14),
                    CashierFullName = r.GetString(15),
                    CreatedAtUtc = r.GetString(16)
                };
            }
        }

        if (sale is null) return null;

        using var itemCmd = conn.CreateCommand();
        itemCmd.CommandText = """
            SELECT si.Id, si.SaleId, si.MedicineId, m.ArabicName, si.BatchId,
                   si.Quantity, si.UnitPriceMinor, si.UnitCostMinor, si.LineTotalMinor
            FROM SaleItems si
            INNER JOIN Medicines m ON m.Id = si.MedicineId
            WHERE si.SaleId = @SaleId;
            """;
        itemCmd.Parameters.AddWithValue("@SaleId", saleId);
        using var ir = itemCmd.ExecuteReader();
        while (ir.Read())
        {
            sale.Items.Add(new SaleItem
            {
                Id = ir.GetString(0),
                SaleId = ir.GetString(1),
                MedicineId = ir.GetString(2),
                MedicineArabicName = ir.GetString(3),
                BatchId = ir.IsDBNull(4) ? null : ir.GetString(4),
                Quantity = ir.GetInt32(5),
                UnitPriceMinor = ir.GetInt64(6),
                UnitCostMinor = ir.GetInt64(7),
                LineTotalMinor = ir.GetInt64(8)
            });
        }

        return sale;
    }

    public List<Sale> GetRecent(int limit = 25)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.PharmacyId, s.DeviceId, s.InvoiceNumber, s.SaleDateUtc, s.CustomerName,
                   s.SubtotalMinor, s.DiscountMinor, s.DiscountReason, s.NetTotalMinor, s.PaidAmountMinor, s.ChangeAmountMinor,
                   s.PaymentMethod, s.Status, s.CashierUserId, u.FullName, s.CreatedAtUtc
            FROM Sales s
            INNER JOIN Users u ON u.Id = s.CashierUserId
            ORDER BY s.SaleDateUtc DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);

        var list = new List<Sale>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new Sale
            {
                Id = r.GetString(0),
                PharmacyId = r.GetString(1),
                DeviceId = r.GetString(2),
                InvoiceNumber = r.GetString(3),
                SaleDateUtc = r.GetString(4),
                CustomerName = r.IsDBNull(5) ? null : r.GetString(5),
                SubtotalMinor = r.GetInt64(6),
                DiscountMinor = r.GetInt64(7),
                DiscountReason = r.IsDBNull(8) ? null : r.GetString(8),
                NetTotalMinor = r.GetInt64(9),
                PaidAmountMinor = r.GetInt64(10),
                ChangeAmountMinor = r.GetInt64(11),
                PaymentMethod = r.GetString(12),
                Status = r.GetString(13),
                CashierUserId = r.GetString(14),
                CashierFullName = r.GetString(15),
                CreatedAtUtc = r.GetString(16)
            });
        }
        return list;
    }
}
