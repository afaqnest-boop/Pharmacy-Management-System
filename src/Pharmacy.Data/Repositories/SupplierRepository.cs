using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;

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

    public List<Supplier> GetAll(string? search = null)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        if (string.IsNullOrWhiteSpace(search))
        {
            cmd.CommandText = """
                SELECT Id, Name, Phone, Address, Notes, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc
                FROM Suppliers
                WHERE DeletedAtUtc IS NULL
                ORDER BY Name ASC;
                """;
        }
        else
        {
            cmd.CommandText = """
                SELECT Id, Name, Phone, Address, Notes, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc
                FROM Suppliers
                WHERE DeletedAtUtc IS NULL AND (Name LIKE @Q OR Phone LIKE @Q)
                ORDER BY Name ASC;
                """;
            cmd.Parameters.AddWithValue("@Q", $"%{search.Trim()}%");
        }

        var list = new List<Supplier>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public Supplier Save(Supplier supplier)
    {
        if (string.IsNullOrWhiteSpace(supplier.Name))
            throw new ArgumentException("اسم المورد مطلوب.");

        return _uow.Execute((conn, tx) =>
        {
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

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Suppliers (Id, Name, Phone, Address, Notes, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @Name, @Phone, @Address, @Notes, 1, @Now, @Now);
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
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Supplier, supplier.Id, SyncOperations.Upsert, supplier);
            return supplier;
        });
    }

    public void SoftDelete(string supplierId)
    {
        _uow.Execute((conn, tx) =>
        {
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
        RowVersion = r.GetInt64(5),
        CreatedAtUtc = r.GetString(6),
        UpdatedAtUtc = r.GetString(7),
        DeletedAtUtc = r.IsDBNull(8) ? null : r.GetString(8)
    };
}
