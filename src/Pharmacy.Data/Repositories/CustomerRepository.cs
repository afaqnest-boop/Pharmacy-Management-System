using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed class CustomerRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public CustomerRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public CustomerOverview GetOverview()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM Customers WHERE DeletedAtUtc IS NULL),
                (SELECT COUNT(*) FROM Customers WHERE DeletedAtUtc IS NULL AND BalanceMinor > 0),
                (SELECT COALESCE(SUM(BalanceMinor), 0) FROM Customers WHERE DeletedAtUtc IS NULL);
            """;
        using var r = cmd.ExecuteReader();
        r.Read();
        return new CustomerOverview
        {
            TotalCustomers = r.GetInt32(0),
            CustomersWithDebt = r.GetInt32(1),
            TotalOutstandingMinor = r.GetInt64(2)
        };
    }

    public List<Customer> Search(string? search = null)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        var filter = string.IsNullOrWhiteSpace(search)
            ? ""
            : "AND (c.Name LIKE @Q OR IFNULL(c.Phone, '') LIKE @Q)";
        cmd.CommandText = $"""
            SELECT c.Id, c.Name, c.Phone, c.Address, c.Notes, c.BalanceMinor, c.RowVersion,
                   c.CreatedAtUtc, c.UpdatedAtUtc, c.DeletedAtUtc,
                   COALESCE((SELECT SUM(s.NetTotalMinor) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0) AS TotalSales,
                   COALESCE((SELECT SUM(s.PaidAmountMinor) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0) AS TotalPaid,
                   COALESCE((SELECT COUNT(*) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0) AS SalesCount
            FROM Customers c
            WHERE c.DeletedAtUtc IS NULL
            {filter}
            ORDER BY c.Name ASC;
            """;
        if (!string.IsNullOrWhiteSpace(search))
            cmd.Parameters.AddWithValue("@Q", $"%{search.Trim()}%");

        var list = new List<Customer>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public Customer? GetById(string customerId)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.Id, c.Name, c.Phone, c.Address, c.Notes, c.BalanceMinor, c.RowVersion,
                   c.CreatedAtUtc, c.UpdatedAtUtc, c.DeletedAtUtc,
                   COALESCE((SELECT SUM(s.NetTotalMinor) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0),
                   COALESCE((SELECT SUM(s.PaidAmountMinor) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0),
                   COALESCE((SELECT COUNT(*) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0)
            FROM Customers c
            WHERE c.Id = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Map(r) : null;
    }

    public Customer Save(Customer customer, string? actingUserId = null)
    {
        if (string.IsNullOrWhiteSpace(customer.Name))
            throw new ArgumentException("اسم العميل مطلوب.");

        return _uow.Execute((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CustomerWrite);
            var now = UtcClock.NowIso();
            if (string.IsNullOrWhiteSpace(customer.Id))
                customer.Id = Guid.NewGuid().ToString("D");

            using var existsCmd = conn.CreateCommand();
            existsCmd.Transaction = tx;
            existsCmd.CommandText = "SELECT RowVersion FROM Customers WHERE Id = @Id;";
            existsCmd.Parameters.AddWithValue("@Id", customer.Id);
            var existingVer = existsCmd.ExecuteScalar();

            if (existingVer is null)
            {
                customer.RowVersion = 1;
                customer.CreatedAtUtc = now;
                customer.UpdatedAtUtc = now;
                customer.BalanceMinor = 0;

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Customers (Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @Name, @Phone, @Address, @Notes, 0, 1, @Now, @Now);
                    """;
                Bind(ins, customer, now);
                ins.ExecuteNonQuery();
            }
            else
            {
                customer.RowVersion = Convert.ToInt64(existingVer) + 1;
                customer.UpdatedAtUtc = now;

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE Customers
                    SET Name = @Name,
                        Phone = @Phone,
                        Address = @Address,
                        Notes = @Notes,
                        RowVersion = @RowVersion,
                        UpdatedAtUtc = @Now
                    WHERE Id = @Id AND DeletedAtUtc IS NULL;
                    """;
                Bind(upd, customer, now);
                upd.Parameters.AddWithValue("@RowVersion", customer.RowVersion);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("تعذر تحديث بيانات العميل.");
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Customer, customer.Id, SyncOperations.Upsert, customer);
            return customer;
        });
    }

    public void SoftDelete(string customerId, string? actingUserId = null)
    {
        _uow.Execute((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CustomerWrite);
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT BalanceMinor FROM Customers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
            check.Parameters.AddWithValue("@Id", customerId);
            var bal = check.ExecuteScalar();
            if (bal is null)
                throw new InvalidOperationException("العميل غير موجود.");
            if (Convert.ToInt64(bal) > 0)
                throw new InvalidOperationException("لا يمكن حذف عميل عليه رصيد مستحق.");

            var now = UtcClock.NowIso();
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE Customers
                SET DeletedAtUtc = @Now, RowVersion = RowVersion + 1, UpdatedAtUtc = @Now
                WHERE Id = @Id;
                """;
            upd.Parameters.AddWithValue("@Now", now);
            upd.Parameters.AddWithValue("@Id", customerId);
            upd.ExecuteNonQuery();

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Customer, customerId, SyncOperations.Delete, new { Id = customerId, DeletedAtUtc = now });
        });
    }

    private static void Bind(SqliteCommand cmd, Customer c, string now)
    {
        cmd.Parameters.AddWithValue("@Id", c.Id);
        cmd.Parameters.AddWithValue("@Name", c.Name.Trim());
        cmd.Parameters.AddWithValue("@Phone", (object?)c.Phone?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Address", (object?)c.Address?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Notes", (object?)c.Notes?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Now", now);
    }

    private static Customer Map(SqliteDataReader r) => new()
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
        TotalSalesMinor = r.FieldCount > 10 ? r.GetInt64(10) : 0,
        TotalPaidMinor = r.FieldCount > 11 ? r.GetInt64(11) : 0,
        SalesCount = r.FieldCount > 12 ? Convert.ToInt32(r.GetInt64(12)) : 0
    };
}
