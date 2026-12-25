using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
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
        var filter = "";
        if (!string.IsNullOrWhiteSpace(search))
        {
            var rawTrimmed = search.Trim();
            var norm = HumanIdRules.NormalizeSearchQuery(rawTrimmed);
            var hasCanonical = HumanIdRules.TryCanonicalize(rawTrimmed, out var canonical, HumanIdRules.SupplierPrefix);
            filter = """
                AND (
                    s.Name LIKE @RawQ
                    OR IFNULL(s.Phone, '') LIKE @RawQ
                    OR IFNULL(s.Phone, '') LIKE @NormQ
                    OR s.Code LIKE @NormQ
                    OR (@ExactCode IS NOT NULL AND s.Code = @ExactCode)
                )
                """;
            cmd.Parameters.AddWithValue("@RawQ", $"%{rawTrimmed}%");
            cmd.Parameters.AddWithValue("@NormQ", $"%{norm}%");
            cmd.Parameters.AddWithValue("@ExactCode", hasCanonical ? canonical : DBNull.Value);
        }

        cmd.CommandText = $"""
            SELECT s.Id, s.Name, s.Phone, s.Address, s.Notes, s.BalanceMinor, s.RowVersion,
                   s.CreatedAtUtc, s.UpdatedAtUtc, s.DeletedAtUtc,
                   COALESCE((SELECT SUM(p.TotalCostMinor) FROM Purchases p WHERE p.SupplierId = s.Id), 0),
                   COALESCE((SELECT SUM(p.PaidAmountMinor) FROM Purchases p WHERE p.SupplierId = s.Id), 0),
                   COALESCE((SELECT COUNT(*) FROM Purchases p WHERE p.SupplierId = s.Id), 0),
                   s.Code
            FROM Suppliers s
            WHERE s.DeletedAtUtc IS NULL
            {filter}
            ORDER BY s.Name ASC;
            """;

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
            SELECT Id, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc, DeletedAtUtc,
                   0, 0, 0, Code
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
        if (supplier.OpeningBalanceMinor < 0)
            throw new ArgumentException("الرصيد الافتتاحي للمورد لا يمكن أن يكون سالباً.");

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SupplierWrite);
            var now = UtcClock.NowIso();
            if (string.IsNullOrWhiteSpace(supplier.Id))
                supplier.Id = Guid.NewGuid().ToString("D");

            using var existsCmd = conn.CreateCommand();
            existsCmd.Transaction = tx;
            existsCmd.CommandText = "SELECT RowVersion, Code FROM Suppliers WHERE Id = @Id;";
            existsCmd.Parameters.AddWithValue("@Id", supplier.Id);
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
                supplier.Code = EntityCodeAllocator.NextSupplier(conn, tx);
                supplier.RowVersion = 1;
                supplier.CreatedAtUtc = now;
                supplier.UpdatedAtUtc = now;
                supplier.BalanceMinor = 0;

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO Suppliers (Id, Code, Name, Phone, Address, Notes, BalanceMinor, RowVersion, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@Id, @Code, @Name, @Phone, @Address, @Notes, 0, 1, @Now, @Now);
                    """;
                ins.Parameters.AddWithValue("@Id", supplier.Id);
                ins.Parameters.AddWithValue("@Code", supplier.Code);
                ins.Parameters.AddWithValue("@Name", supplier.Name.Trim());
                ins.Parameters.AddWithValue("@Phone", (object?)supplier.Phone?.Trim() ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Address", (object?)supplier.Address?.Trim() ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Notes", (object?)supplier.Notes?.Trim() ?? DBNull.Value);
                ins.Parameters.AddWithValue("@Now", now);
                ins.ExecuteNonQuery();

                if (supplier.OpeningBalanceMinor > 0)
                {
                    RecordOpeningBalance(conn, tx, supplier, actingUserId, now);
                    supplier.BalanceMinor = supplier.OpeningBalanceMinor;
                }
            }
            else
            {
                supplier.Code = existingCode ?? supplier.Code;
                supplier.RowVersion = existingVer.Value + 1;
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

                var existingOpening = LoadOpeningBalanceAmount(conn, tx, supplier.Id);
                if (existingOpening is null && supplier.OpeningBalanceMinor > 0)
                    RecordOpeningBalance(conn, tx, supplier, actingUserId, now);
                supplier.OpeningBalanceMinor = existingOpening ?? Math.Max(0, supplier.OpeningBalanceMinor);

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

    public SupplierOpeningBalance? GetOpeningBalance(string supplierId)
    {
        using var conn = _factory.OpenConnection();
        return LoadOpeningBalance(conn, null, supplierId);
    }

    internal static SupplierOpeningBalance? LoadOpeningBalance(SqliteConnection conn, SqliteTransaction? tx, string supplierId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, SupplierId, AmountMinor, PaidAmountMinor, RecordedByUserId, CreatedAtUtc, UpdatedAtUtc
            FROM SupplierOpeningBalances WHERE SupplierId = @Id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Id", supplierId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;
        return new SupplierOpeningBalance
        {
            Id = r.GetString(0),
            SupplierId = r.GetString(1),
            AmountMinor = r.GetInt64(2),
            PaidAmountMinor = r.GetInt64(3),
            RecordedByUserId = r.GetString(4),
            CreatedAtUtc = r.GetString(5),
            UpdatedAtUtc = r.GetString(6)
        };
    }

    private static long? LoadOpeningBalanceAmount(SqliteConnection conn, SqliteTransaction tx, string supplierId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT AmountMinor FROM SupplierOpeningBalances WHERE SupplierId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", supplierId);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    /// <summary>Inserts the opening balance, raises the cached balance and posts the journal in the caller's transaction.</summary>
    private static void RecordOpeningBalance(
        SqliteConnection conn, SqliteTransaction tx, Supplier supplier, string? actingUserId, string now)
    {
        if (string.IsNullOrWhiteSpace(actingUserId))
            throw new InvalidOperationException("المستخدم غير محدد.");

        var opening = new SupplierOpeningBalance
        {
            SupplierId = supplier.Id,
            AmountMinor = supplier.OpeningBalanceMinor,
            PaidAmountMinor = 0,
            RecordedByUserId = actingUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO SupplierOpeningBalances (Id, SupplierId, AmountMinor, PaidAmountMinor, RecordedByUserId, CreatedAtUtc, UpdatedAtUtc)
                VALUES (@Id, @SupplierId, @Amount, 0, @UserId, @Now, @Now);
                """;
            ins.Parameters.AddWithValue("@Id", opening.Id);
            ins.Parameters.AddWithValue("@SupplierId", opening.SupplierId);
            ins.Parameters.AddWithValue("@Amount", opening.AmountMinor);
            ins.Parameters.AddWithValue("@UserId", actingUserId);
            ins.Parameters.AddWithValue("@Now", now);
            ins.ExecuteNonQuery();
        }

        using (var bal = conn.CreateCommand())
        {
            bal.Transaction = tx;
            bal.CommandText = """
                UPDATE Suppliers
                SET BalanceMinor = BalanceMinor + @Amount, UpdatedAtUtc = @Now
                WHERE Id = @Id AND DeletedAtUtc IS NULL;
                """;
            bal.Parameters.AddWithValue("@Amount", opening.AmountMinor);
            bal.Parameters.AddWithValue("@Now", now);
            bal.Parameters.AddWithValue("@Id", supplier.Id);
            if (bal.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("تعذر تحديث رصيد المورد.");
        }

        AccountingPoster.PostSupplierOpeningBalance(conn, tx, opening, actingUserId);
        UserActivityRepository.Insert(conn, tx, actingUserId, UserActivityActions.SupplierOpeningBalanceRecorded,
            $"{supplier.Name}: {opening.AmountMinor}");
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.SupplierOpeningBalance, opening.Id, SyncOperations.Append, opening);
    }

    public void SoftDelete(string supplierId, string? actingUserId = null)
    {
        _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.SupplierWrite);
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT BalanceMinor, Code FROM Suppliers WHERE Id = @Id AND DeletedAtUtc IS NULL;";
            check.Parameters.AddWithValue("@Id", supplierId);
            long? bal = null;
            string? code = null;
            using (var r = check.ExecuteReader())
            {
                if (r.Read())
                {
                    bal = r.GetInt64(0);
                    code = r.IsDBNull(1) ? null : r.GetString(1);
                }
            }
            if (bal is null)
                throw new InvalidOperationException("المورد غير موجود.");
            if (bal.Value > 0)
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
                Code = code,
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
        PurchasesCount = r.FieldCount > 12 ? Convert.ToInt32(r.GetInt64(12)) : 0,
        Code = r.FieldCount > 13 && !r.IsDBNull(13) ? r.GetString(13) : string.Empty
    };
}
