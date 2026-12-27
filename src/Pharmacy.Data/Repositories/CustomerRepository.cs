using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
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
        var filter = "";
        if (!string.IsNullOrWhiteSpace(search))
        {
            var rawTrimmed = search.Trim();
            var norm = HumanIdRules.NormalizeSearchQuery(rawTrimmed);
            var hasCanonical = HumanIdRules.TryCanonicalize(rawTrimmed, out var canonical, HumanIdRules.CustomerPrefix);
            filter = """
                AND (
                    c.Name LIKE @RawQ
                    OR IFNULL(c.Phone, '') LIKE @RawQ
                    OR IFNULL(c.Phone, '') LIKE @NormQ
                    OR c.Code LIKE @NormQ
                    OR (@ExactCode IS NOT NULL AND c.Code = @ExactCode)
                )
                """;
            cmd.Parameters.AddWithValue("@RawQ", $"%{rawTrimmed}%");
            cmd.Parameters.AddWithValue("@NormQ", $"%{norm}%");
            cmd.Parameters.AddWithValue("@ExactCode", hasCanonical ? canonical : DBNull.Value);
        }

        cmd.CommandText = $"""
            SELECT c.Id, c.Name, c.Phone, c.Address, c.Notes, c.BalanceMinor, c.RowVersion,
                   c.CreatedAtUtc, c.UpdatedAtUtc, c.DeletedAtUtc,
                   COALESCE((SELECT SUM(s.NetTotalMinor) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0) AS TotalSales,
                   COALESCE((SELECT SUM(s.PaidAmountMinor) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0) AS TotalPaid,
                   COALESCE((SELECT COUNT(*) FROM Sales s
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0) AS SalesCount,
                   c.CreditLimitMinor,
                   c.Code
            FROM Customers c
            WHERE c.DeletedAtUtc IS NULL
            {filter}
            ORDER BY c.Name ASC;
            """;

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
                             WHERE s.CustomerId = c.Id AND s.Status = 'Completed'), 0),
                   c.CreditLimitMinor,
                   c.Code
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
        if (customer.OpeningDebtMinor < 0)
            throw new ArgumentException("الدين الافتتاحي لا يمكن أن يكون سالباً.");
        if (customer.CreditLimitMinor < 0)
            throw new ArgumentException("حد الائتمان لا يمكن أن يكون سالباً. اتركه صفراً لإلغاء الحد.");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CustomerWrite);
            var clientRequestId = string.IsNullOrWhiteSpace(customer.ClientRequestId)
                ? null
                : customer.ClientRequestId.Trim();
            if (clientRequestId is not null)
            {
                var existingCustomerId = FindCustomerIdByRegistrationRequest(conn, tx, clientRequestId);
                if (existingCustomerId is not null)
                    return LoadForSave(conn, tx, existingCustomerId);
            }

            var now = UtcClock.NowIso();
            if (string.IsNullOrWhiteSpace(customer.Id))
                customer.Id = Guid.NewGuid().ToString("D");

            using var existsCmd = conn.CreateCommand();
            existsCmd.Transaction = tx;
            existsCmd.CommandText = "SELECT RowVersion, Code FROM Customers WHERE Id = @Id;";
            existsCmd.Parameters.AddWithValue("@Id", customer.Id);
            long? existingVer = null;
            string? existingCode = null;
            using (var er = existsCmd.ExecuteReader())
            {
                if (er.Read())
                {
                    existingVer = er.GetInt64(0);
                    existingCode = er.IsDBNull(1) ? null : er.GetString(1);
                }
            }

            if (existingVer is null)
            {
                customer.Code = EntityCodeAllocator.NextCustomer(conn, tx);
                customer.RowVersion = 1;
                customer.CreatedAtUtc = now;
                customer.UpdatedAtUtc = now;
                customer.BalanceMinor = customer.OpeningDebtMinor;

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Customers (Id, Code, Name, Phone, Address, Notes, BalanceMinor, CreditLimitMinor, ClientRequestId, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @Code, @Name, @Phone, @Address, @Notes, @Balance, @CreditLimit, @ClientRequestId, 1, @Now, @Now);
                    """;
                Bind(ins, customer, now);
                ins.Parameters.AddWithValue("@Code", customer.Code);
                ins.Parameters.AddWithValue("@Balance", customer.OpeningDebtMinor);
                ins.Parameters.AddWithValue("@ClientRequestId", (object?)clientRequestId ?? DBNull.Value);
                ins.ExecuteNonQuery();
                customer.ClientRequestId = clientRequestId;
                var added = new ActivityChanges().Add("عميل جديد");
                if (customer.CreditLimitMinor > 0)
                    added.Add($"حد الائتمان: {ActivityChanges.Amount(customer.CreditLimitMinor, LedgerWriter.CurrencySymbol(conn, tx))}");
                UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CustomerCreated,
                    added.Describe(HumanIdRules.FormatNameWithCode(customer.Name, customer.Code)));

                if (customer.OpeningDebtMinor > 0)
                {
                    if (string.IsNullOrWhiteSpace(actingUserId))
                        throw new InvalidOperationException("المستخدم غير محدد.");
                    RecordOpeningDebt(conn, tx, customer, actingUserId, clientRequestId, now);
                }
            }
            else
            {
                var before = LoadForSave(conn, tx, customer.Id);
                customer.Code = existingCode ?? customer.Code;
                customer.RowVersion = existingVer.Value + 1;
                customer.UpdatedAtUtc = now;

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE Customers
                    SET Name = @Name,
                        Phone = @Phone,
                        Address = @Address,
                        Notes = @Notes,
                        CreditLimitMinor = @CreditLimit,
                        RowVersion = @RowVersion,
                        UpdatedAtUtc = @Now
                    WHERE Id = @Id AND DeletedAtUtc IS NULL;
                    """;
                Bind(upd, customer, now);
                upd.Parameters.AddWithValue("@RowVersion", customer.RowVersion);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("تعذر تحديث بيانات العميل.");
                UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CustomerUpdated,
                    new ActivityChanges()
                        .Text("الاسم", before.Name, customer.Name)
                        .Price("حد الائتمان", before.CreditLimitMinor, customer.CreditLimitMinor, LedgerWriter.CurrencySymbol(conn, tx))
                        .Text("الهاتف", before.Phone, customer.Phone)
                        .Touched("العنوان", before.Address, customer.Address)
                        .Touched("الملاحظات", before.Notes, customer.Notes)
                        .Describe(HumanIdRules.FormatNameWithCode(customer.Name, customer.Code)));

                var existingOpening = LoadOpeningDebtAmount(conn, tx, customer.Id);
                if (existingOpening is null && customer.OpeningDebtMinor > 0)
                {
                    if (string.IsNullOrWhiteSpace(actingUserId))
                        throw new InvalidOperationException("المستخدم غير محدد.");
                    RecordOpeningDebt(conn, tx, customer, actingUserId, clientRequestId, now);
                    using var balAdd = conn.CreateCommand();
                    balAdd.Transaction = tx;
                    balAdd.CommandText = """
                        UPDATE Customers
                        SET BalanceMinor = BalanceMinor + @Amount,
                            UpdatedAtUtc = @Now
                        WHERE Id = @Id AND DeletedAtUtc IS NULL;
                        """;
                    balAdd.Parameters.AddWithValue("@Amount", customer.OpeningDebtMinor);
                    balAdd.Parameters.AddWithValue("@Now", now);
                    balAdd.Parameters.AddWithValue("@Id", customer.Id);
                    if (balAdd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("تعذر تحديث رصيد العميل.");
                }

                using var bal = conn.CreateCommand();
                bal.Transaction = tx;
                bal.CommandText = "SELECT BalanceMinor FROM Customers WHERE Id = @Id;";
                bal.Parameters.AddWithValue("@Id", customer.Id);
                customer.BalanceMinor = Convert.ToInt64(bal.ExecuteScalar());
                customer.OpeningDebtMinor = existingOpening ?? (customer.OpeningDebtMinor > 0 ? customer.OpeningDebtMinor : 0);
            }

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Customer, customer.Id, SyncOperations.Upsert, customer);
            return customer;
        });
    }

    private static string? FindCustomerIdByRegistrationRequest(SqliteConnection conn, SqliteTransaction tx, string clientRequestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id FROM Customers WHERE ClientRequestId = @Id
            UNION
            SELECT CustomerId FROM CustomerOpeningDebts WHERE ClientRequestId = @Id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static Customer LoadForSave(SqliteConnection conn, SqliteTransaction tx, string customerId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc, CreditLimitMinor, Code
            FROM Customers WHERE Id = @Id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", customerId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            throw new InvalidOperationException("العميل غير موجود.");
        return new Customer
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
            CreditLimitMinor = r.GetInt64(10),
            Code = r.FieldCount > 11 && !r.IsDBNull(11) ? r.GetString(11) : string.Empty
        };
    }

    private static long? LoadOpeningDebtAmount(SqliteConnection conn, SqliteTransaction tx, string customerId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT AmountMinor FROM CustomerOpeningDebts WHERE CustomerId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", customerId);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private static void RecordOpeningDebt(
        SqliteConnection conn,
        SqliteTransaction tx,
        Customer customer,
        string actingUserId,
        string? clientRequestId,
        string now)
    {
        var debt = InsertOpeningDebt(conn, tx, customer, actingUserId, clientRequestId, now);
        AccountingPoster.PostCustomerOpeningDebt(conn, tx, debt, actingUserId);
        UserActivityRepository.Insert(conn, tx, actingUserId, UserActivityActions.CustomerOpeningDebtRecorded,
            $"{customer.Name}: {Money.FormatPlain(customer.OpeningDebtMinor, LedgerWriter.CurrencySymbol(conn, tx))}");
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.CustomerOpeningDebt, debt.Id, SyncOperations.Append, debt);
    }

    private static CustomerOpeningDebt InsertOpeningDebt(
        SqliteConnection conn,
        SqliteTransaction tx,
        Customer customer,
        string actingUserId,
        string? clientRequestId,
        string now)
    {
        var debt = new CustomerOpeningDebt
        {
            Id = Guid.NewGuid().ToString("D"),
            CustomerId = customer.Id,
            AmountMinor = customer.OpeningDebtMinor,
            PaidAmountMinor = 0,
            ClientRequestId = clientRequestId,
            RecordedByUserId = actingUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO CustomerOpeningDebts (
                Id, CustomerId, AmountMinor, PaidAmountMinor, ClientRequestId,
                RecordedByUserId, CreatedAtUtc, UpdatedAtUtc)
            VALUES (
                @Id, @CustomerId, @Amount, 0, @ClientRequestId,
                @UserId, @Now, @Now);
            """;
        ins.Parameters.AddWithValue("@Id", debt.Id);
        ins.Parameters.AddWithValue("@CustomerId", debt.CustomerId);
        ins.Parameters.AddWithValue("@Amount", debt.AmountMinor);
        ins.Parameters.AddWithValue("@ClientRequestId", (object?)clientRequestId ?? DBNull.Value);
        ins.Parameters.AddWithValue("@UserId", actingUserId);
        ins.Parameters.AddWithValue("@Now", now);
        ins.ExecuteNonQuery();
        return debt;
    }

    public void SoftDelete(string customerId, string? actingUserId = null)
    {
        _uow.ExecuteImmediate((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.CustomerWrite);
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT BalanceMinor, Code, Name FROM Customers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
            check.Parameters.AddWithValue("@Id", customerId);
            long? bal = null;
            string? code = null;
            string? name = null;
            using (var r = check.ExecuteReader())
            {
                if (r.Read())
                {
                    bal = r.GetInt64(0);
                    code = r.IsDBNull(1) ? null : r.GetString(1);
                    name = r.GetString(2);
                }
            }
            if (bal is null)
                throw new InvalidOperationException("العميل غير موجود.");
            if (bal.Value > 0)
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

            SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.Customer, customerId, SyncOperations.Delete, new { Id = customerId, Code = code, DeletedAtUtc = now });
            UserActivityRepository.Insert(conn, tx, actor.Id, UserActivityActions.CustomerDeleted,
                HumanIdRules.FormatNameWithCode(name, code));
        });
    }

    private static void Bind(SqliteCommand cmd, Customer c, string now)
    {
        cmd.Parameters.AddWithValue("@Id", c.Id);
        cmd.Parameters.AddWithValue("@Name", c.Name.Trim());
        cmd.Parameters.AddWithValue("@Phone", (object?)c.Phone?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Address", (object?)c.Address?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Notes", (object?)c.Notes?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@CreditLimit", Math.Max(0, c.CreditLimitMinor));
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
        SalesCount = r.FieldCount > 12 ? Convert.ToInt32(r.GetInt64(12)) : 0,
        CreditLimitMinor = r.FieldCount > 13 ? r.GetInt64(13) : 0,
        Code = r.FieldCount > 14 && !r.IsDBNull(14) ? r.GetString(14) : string.Empty
    };
}
