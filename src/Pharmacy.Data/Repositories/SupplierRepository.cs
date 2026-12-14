using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed class SupplierRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public SupplierRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public SupplierOverview GetOverview()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM Suppliers WHERE DeletedAtUtc IS NULL),
                (SELECT COUNT(*) FROM Suppliers WHERE DeletedAtUtc IS NULL AND BalanceMinor > 0),
                (SELECT COALESCE(SUM(BalanceMinor), 0) FROM Suppliers WHERE DeletedAtUtc IS NULL);
            """;
        using var r = cmd.ExecuteReader();
        r.Read();
        return new SupplierOverview
        {
            TotalSuppliers = r.GetInt32(0),
            SuppliersWithDebt = r.GetInt32(1),
            TotalOutstandingMinor = r.GetInt64(2)
        };
    }

    public List<Supplier> GetAll(string? search = null)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var filter = string.IsNullOrWhiteSpace(search)
            ? ""
            : "AND (s.Name LIKE @Q OR IFNULL(s.Phone, '') LIKE @Q)";
        cmd.CommandText = $"""
            SELECT s.Id, s.Name, s.Phone, s.Address, s.Notes, s.BalanceMinor, s.RowVersion,
                   s.CreatedAtUtc, s.UpdatedAtUtc, s.DeletedAtUtc,
                   COALESCE((SELECT SUM(p.TotalCostMinor) FROM Purchases p WHERE p.SupplierId = s.Id), 0),
                   COALESCE((SELECT SUM(p.PaidAmountMinor) FROM Purchases p WHERE p.SupplierId = s.Id), 0),
                   COALESCE((SELECT COUNT(*) FROM Purchases p WHERE p.SupplierId = s.Id), 0)
            FROM Suppliers s
            WHERE s.DeletedAtUtc IS NULL
            {filter}
            ORDER BY s.Name ASC;
            """;
        if (!string.IsNullOrWhiteSpace(search))
            cmd.Parameters.AddWithValue("@Q", $"%{search.Trim()}%");

        var list = new List<Supplier>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public Supplier? GetById(string supplierId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc
            FROM Suppliers
            WHERE Id = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    public Supplier Save(Supplier supplier, string? actingUserId = null)
    {
        if (string.IsNullOrWhiteSpace(supplier.Name))
            throw new ArgumentException("اسم المورد مطلوب.");

        return _uow.Execute((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SupplierWrite);
            var now = UtcClock.NowIso();
            if (string.IsNullOrWhiteSpace(supplier.Id))
                supplier.Id = Guid.NewGuid().ToString("D");

            using var existsCmd = conn.CreateCommand();
            existsCmd.Transaction = tx;
            existsCmd.CommandText = "SELECT RowVersion FROM Suppliers WHERE Id = @Id;";
            existsCmd.Parameters.AddWithValue("@Id", supplier.Id);
            var existingVer = existsCmd.ExecuteScalar();

            if (existingVer is null)
            {
                supplier.RowVersion = 1;
                supplier.CreatedAtUtc = now;
                supplier.UpdatedAtUtc = now;
                supplier.BalanceMinor = 0;

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Suppliers (Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @Name, @Phone, @Address, @Notes, 0, 1, @Now, @Now);
                    """;
                ins.Parameters.AddWithValue("@Id", supplier.Id);
                ins.Parameters.AddWithValue("@Name", supplier.Name.Trim());
                ins.Parameters.AddWithValue("@Phone", (object?)supplier.Phone?.Trim() ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Address", (object?)supplier.Address?.Trim() ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Notes", (object?)supplier.Notes?.Trim() ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();
            }
            else
            {
                supplier.RowVersion = Convert.ToInt64(existingVer) + 1;
                supplier.UpdatedAtUtc = now;

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE Suppliers
                    SET Name = @Name, Phone = @Phone, Address = @Address, Notes = @Notes,
                        RowVersion = @RowVersion, UpdatedAtUtc = @Now
                    WHERE Id = @Id;
                    """;
                upd.Parameters.AddWithValue("@Id", supplier.Id);
                upd.Parameters.AddWithValue("@Name", supplier.Name.Trim());
                upd.Parameters.AddWithValue("@Phone", (object?)supplier.Phone?.Trim() ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Address", (object?)supplier.Address?.Trim() ?? DBNull.Value);
                upd.Parameters.AddWithValue("@Notes", (object?)supplier.Notes?.Trim() ?? DBNull.Value);
                upd.Parameters.AddWithValue("@RowVersion", supplier.RowVersion);
                upd.Parameters.AddWithValue("@Now", now);
                upd.ExecuteNonQuery();

                // Preserve BalanceMinor from DB (not overwritten by profile edits).
                using var balCmd = conn.CreateCommand();
                balCmd.Transaction = tx;
                balCmd.CommandText = "SELECT BalanceMinor FROM Suppliers WHERE Id = @Id;";
                balCmd.Parameters.AddWithValue("@Id", supplier.Id);
                supplier.BalanceMinor = Convert.ToInt64(balCmd.ExecuteScalar() ?? 0L);
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Supplier, supplier.Id, SyncOperations.Upsert, supplier);
            return supplier;
        });
    }

    public void SoftDelete(string supplierId, string? actingUserId = null)
    {
        _uow.Execute((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SupplierWrite);
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT BalanceMinor FROM Suppliers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
            check.Parameters.AddWithValue("@Id", supplierId);
            var bal = check.ExecuteScalar();
            if (bal is null)
                throw new InvalidOperationException("المورد غير موجود.");
            if (Convert.ToInt64(bal) > 0)
                throw new InvalidOperationException("لا يمكن حذف مورد عليه رصيد مستحق.");

            var now = UtcClock.NowIso();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE Suppliers
                SET DeletedAtUtc = @Now, UpdatedAtUtc = @Now, RowVersion = RowVersion + 1
                WHERE Id = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", supplierId);
            cmd.Parameters.AddWithValue("@Now", now);
            cmd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Supplier, supplierId, SyncOperations.Delete, new
            {
                Id = supplierId,
                DeletedAtUtc = now,
                UpdatedAtUtc = now
            });
        });
    }

    private static Supplier Map(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Phone = r.IsDBNull(2) ? null : r.GetString(2),
        Address = r.IsDBNull(3) ? null : r.GetString(3),
        Notes = r.IsDBNull(4) ? null : r.GetString(4),
        BalanceMinor = r.GetInt64(5),
        RowVersion = r.GetInt64(6),
        CreatedAtUtc = r.GetString(7),
        UpdatedAtUtc = r.GetString(8),
        DeletedAtUtc = r.IsDBNull(9) ? null : r.GetString(9),
        TotalPurchasesMinor = r.FieldCount > 10 ? r.GetInt64(10) : 0,
        TotalPaidMinor = r.FieldCount > 11 ? r.GetInt64(11) : 0,
        PurchasesCount = r.FieldCount > 12 ? Convert.ToInt32(r.GetInt64(12)) : 0
    };
}
