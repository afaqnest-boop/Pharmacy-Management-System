using Pharmacy.Data.Accounting;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed class MedicineUnitRepository
{
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteUnitOfWork _uow;

    public MedicineUnitRepository(SqliteConnectionFactory factory, SqliteUnitOfWork uow)
    {
        _factory = factory;
        _uow = uow;
    }

    public IReadOnlyList<MedicineUnit> ListForMedicine(string medicineId, bool activeOnly = true)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = activeOnly
            ? """
                SELECT Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, PurchasePriceMinor, SalePriceMinor
                FROM MedicineUnits
                WHERE MedicineId = @MedicineId AND IsActive = 1
                ORDER BY SortOrder ASC, FactorToBase ASC, UnitNameAr ASC;
                """
            : """
                SELECT Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, PurchasePriceMinor, SalePriceMinor
                FROM MedicineUnits
                WHERE MedicineId = @MedicineId
                ORDER BY SortOrder ASC, FactorToBase ASC, UnitNameAr ASC;
                """;
        cmd.Parameters.AddWithValue("@MedicineId", medicineId);
        var list = new List<MedicineUnit>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(Map(r));
        return list;
    }

    /// <summary>Ensures base unit حبة=1 exists. Idempotent.</summary>
    public MedicineUnit EnsureBaseUnit(string medicineId, string? actingUserId = null)
    {
        return _uow.Execute((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.PackagingBase);
            return EnsureBaseUnitInTx(conn, tx, medicineId);
        });
    }

    internal static MedicineUnit EnsureBaseUnitInTx(SqliteConnection conn, SqliteTransaction tx, string medicineId)
    {
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = """
                SELECT Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, PurchasePriceMinor, SalePriceMinor
                FROM MedicineUnits
                WHERE MedicineId = @MedicineId AND UnitNameAr = @Name
                LIMIT 1;
                """;
            find.Parameters.AddWithValue("@MedicineId", medicineId);
            find.Parameters.AddWithValue("@Name", PackagingUnitNames.Base);
            using var r = find.ExecuteReader();
            if (r.Read())
                return Map(r);
        }

        var unit = new MedicineUnit
        {
            MedicineId = medicineId,
            UnitNameAr = PackagingUnitNames.Base,
            FactorToBase = PackagingUnitRules.BaseFactor,
            SortOrder = 0,
            IsActive = true
        };
        InsertInTx(conn, tx, unit);
        return unit;
    }

    public MedicineUnit Save(MedicineUnit unit, string? actingUserId = null)
    {
        PackagingUnitRules.ValidateUnitName(unit.UnitNameAr);
        PackagingUnitRules.ValidateFactor(unit.FactorToBase);
        unit.UnitNameAr = unit.UnitNameAr.Trim();

        if (string.Equals(unit.UnitNameAr, PackagingUnitNames.Base, StringComparison.Ordinal)
            && unit.FactorToBase != 1)
            throw new ArgumentException("وحدة الحبة يجب أن يكون معاملها 1.");

        return _uow.Execute((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryWrite);
            var before = ListActiveInTx(conn, tx, unit.MedicineId);
            if (string.IsNullOrWhiteSpace(unit.Id))
                unit.Id = Guid.NewGuid().ToString("D");

            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT 1 FROM MedicineUnits WHERE Id = @Id;";
            check.Parameters.AddWithValue("@Id", unit.Id);
            var exists = check.ExecuteScalar() is not null;

            if (!exists)
            {
                InsertInTx(conn, tx, unit);
            }
            else
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE MedicineUnits
                    SET UnitNameAr = @Name, FactorToBase = @Factor, SortOrder = @Sort, IsActive = @Active,
                        PurchasePriceMinor = @Purchase, SalePriceMinor = @Sale
                    WHERE Id = @Id;
                    """;
                upd.Parameters.AddWithValue("@Purchase", PriceParam(unit.PurchasePriceMinor));
                upd.Parameters.AddWithValue("@Sale", PriceParam(unit.SalePriceMinor));
                upd.Parameters.AddWithValue("@Id", unit.Id);
                upd.Parameters.AddWithValue("@Name", unit.UnitNameAr);
                upd.Parameters.AddWithValue("@Factor", unit.FactorToBase);
                upd.Parameters.AddWithValue("@Sort", unit.SortOrder);
                upd.Parameters.AddWithValue("@Active", unit.IsActive ? 1 : 0);
                upd.ExecuteNonQuery();
            }

            EnsureBaseUnitInTx(conn, tx, unit.MedicineId);
            var after = ListActiveInTx(conn, tx, unit.MedicineId);
            EnqueuePackaging(conn, tx, unit.MedicineId, after);
            LogUnitChanges(conn, tx, actor.Id, unit.MedicineId, before, after);
            return unit;
        });
    }

    /// <summary>Replace active packaging set for a medicine (always keeps حبة=1). Stored per-unit prices are kept.</summary>
    public IReadOnlyList<MedicineUnit> ReplaceForMedicine(string medicineId, IEnumerable<(string NameAr, int Factor)> extras, string? actingUserId = null) =>
        Replace(medicineId, extras.Select(e => (e.NameAr, e.Factor, (long?)null, (long?)null)), setPrices: false, actingUserId);

    /// <summary>
    /// Replace active packaging set with optional per-unit prices; a null / non-positive price is stored as NULL
    /// (= base price × factor).
    /// </summary>
    public IReadOnlyList<MedicineUnit> ReplaceForMedicine(
        string medicineId,
        IEnumerable<(string NameAr, int Factor, long? PurchasePriceMinor, long? SalePriceMinor)> extras,
        string? actingUserId = null) =>
        Replace(medicineId, extras, setPrices: true, actingUserId);

    private IReadOnlyList<MedicineUnit> Replace(
        string medicineId,
        IEnumerable<(string NameAr, int Factor, long? PurchasePriceMinor, long? SalePriceMinor)> extras,
        bool setPrices,
        string? actingUserId)
    {
        return _uow.Execute((conn, tx) =>
        {
            var actor = UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.InventoryWrite);
            EnsureBaseUnitInTx(conn, tx, medicineId);
            var before = ListActiveInTx(conn, tx, medicineId);

            using (var soft = conn.CreateCommand())
            {
                soft.Transaction = tx;
                soft.CommandText = """
                    UPDATE MedicineUnits
                    SET IsActive = 0
                    WHERE MedicineId = @MedicineId AND UnitNameAr <> @Base;
                    """;
                soft.Parameters.AddWithValue("@MedicineId", medicineId);
                soft.Parameters.AddWithValue("@Base", PackagingUnitNames.Base);
                soft.ExecuteNonQuery();
            }

            var sort = 1;
            foreach (var (nameAr, factor, purchaseMinor, saleMinor) in extras)
            {
                if (string.IsNullOrWhiteSpace(nameAr))
                    continue;
                var name = nameAr.Trim();
                if (string.Equals(name, PackagingUnitNames.Base, StringComparison.Ordinal))
                    continue;
                PackagingUnitRules.ValidateFactor(factor);

                string? existingId = null;
                using (var find = conn.CreateCommand())
                {
                    find.Transaction = tx;
                    find.CommandText = """
                        SELECT Id FROM MedicineUnits
                        WHERE MedicineId = @MedicineId AND UnitNameAr = @Name LIMIT 1;
                        """;
                    find.Parameters.AddWithValue("@MedicineId", medicineId);
                    find.Parameters.AddWithValue("@Name", name);
                    existingId = find.ExecuteScalar()?.ToString();
                }

                if (existingId is null)
                {
                    InsertInTx(conn, tx, new MedicineUnit
                    {
                        MedicineId = medicineId,
                        UnitNameAr = name,
                        FactorToBase = factor,
                        SortOrder = sort,
                        IsActive = true,
                        PurchasePriceMinor = purchaseMinor,
                        SalePriceMinor = saleMinor
                    });
                }
                else
                {
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = setPrices
                        ? """
                            UPDATE MedicineUnits
                            SET FactorToBase = @Factor, SortOrder = @Sort, IsActive = 1,
                                PurchasePriceMinor = @Purchase, SalePriceMinor = @Sale
                            WHERE Id = @Id;
                            """
                        : """
                            UPDATE MedicineUnits
                            SET FactorToBase = @Factor, SortOrder = @Sort, IsActive = 1
                            WHERE Id = @Id;
                            """;
                    if (setPrices)
                    {
                        upd.Parameters.AddWithValue("@Purchase", PriceParam(purchaseMinor));
                        upd.Parameters.AddWithValue("@Sale", PriceParam(saleMinor));
                    }
                    upd.Parameters.AddWithValue("@Id", existingId);
                    upd.Parameters.AddWithValue("@Factor", factor);
                    upd.Parameters.AddWithValue("@Sort", sort);
                    upd.ExecuteNonQuery();
                }

                sort++;
            }

            var list = new List<MedicineUnit>();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, PurchasePriceMinor, SalePriceMinor
                FROM MedicineUnits
                WHERE MedicineId = @MedicineId AND IsActive = 1
                ORDER BY SortOrder ASC, FactorToBase ASC;
                """;
            cmd.Parameters.AddWithValue("@MedicineId", medicineId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(Map(r));
            EnqueuePackaging(conn, tx, medicineId, list);
            LogUnitChanges(conn, tx, actor.Id, medicineId, before, list);
            return list;
        });
    }

    /// <summary>The medicine editor rewrites the units on every save, so an entry is written only when something really changed.</summary>
    private static void LogUnitChanges(
        SqliteConnection conn, SqliteTransaction tx, string userId, string medicineId,
        IReadOnlyList<MedicineUnit> before, IReadOnlyList<MedicineUnit> after)
    {
        var changes = new ActivityChanges();
        var currency = LedgerWriter.CurrencySymbol(conn, tx);
        foreach (var unit in after)
        {
            var old = before.FirstOrDefault(u => u.Id == unit.Id);
            if (old is null)
            {
                if (unit.UnitNameAr != PackagingUnitNames.Base)
                    changes.Add($"إضافة وحدة {unit.UnitNameAr} × {unit.FactorToBase} (شراء: {UnitPrice(unit.PurchasePriceMinor, currency)}، بيع: {UnitPrice(unit.SalePriceMinor, currency)})");
                continue;
            }

            changes.Text("اسم الوحدة", old.UnitNameAr, unit.UnitNameAr)
                .Text($"معامل {unit.UnitNameAr}", $"{old.FactorToBase}", $"{unit.FactorToBase}")
                .Text($"سعر شراء {unit.UnitNameAr}", UnitPrice(old.PurchasePriceMinor, currency), UnitPrice(unit.PurchasePriceMinor, currency))
                .Text($"سعر بيع {unit.UnitNameAr}", UnitPrice(old.SalePriceMinor, currency), UnitPrice(unit.SalePriceMinor, currency));
        }

        foreach (var old in before.Where(b => after.All(a => a.Id != b.Id)))
            changes.Add($"إزالة وحدة {old.UnitNameAr}");
        if (!changes.Any)
            return;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT ArabicName, Code FROM Medicines WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", medicineId);
        string? name = null, code = null;
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                name = r.GetString(0);
                code = r.IsDBNull(1) ? null : r.GetString(1);
            }
        }

        UserActivityRepository.Insert(conn, tx, userId, UserActivityActions.MedicineUnitsUpdated,
            changes.Describe(HumanIdRules.FormatNameWithCode(name, code)));
    }

    private static string UnitPrice(long? minor, string currency) => minor is { } value ? ActivityChanges.Amount(value, currency) : "تلقائي";

    internal static void EnqueuePackaging(SqliteConnection conn, SqliteTransaction tx, string medicineId, IReadOnlyList<MedicineUnit>? units)
    {
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.MedicinePackaging, medicineId, SyncOperations.Upsert, new
        {
            MedicineId = medicineId,
            UpdatedAtUtc = UtcClock.NowIso(),
            Units = units ?? []
        });
    }

    private static List<MedicineUnit> ListActiveInTx(SqliteConnection conn, SqliteTransaction tx, string medicineId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, PurchasePriceMinor, SalePriceMinor
            FROM MedicineUnits
            WHERE MedicineId = @MedicineId AND IsActive = 1
            ORDER BY SortOrder ASC, FactorToBase ASC;
            """;
        cmd.Parameters.AddWithValue("@MedicineId", medicineId);
        var list = new List<MedicineUnit>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(Map(r));
        return list;
    }

    private static void InsertInTx(SqliteConnection conn, SqliteTransaction tx, MedicineUnit unit)
    {
        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO MedicineUnits (Id, MedicineId, UnitNameAr, FactorToBase, SortOrder, IsActive, PurchasePriceMinor, SalePriceMinor)
            VALUES (@Id, @MedicineId, @Name, @Factor, @Sort, @Active, @Purchase, @Sale);
            """;
        ins.Parameters.AddWithValue("@Purchase", PriceParam(unit.PurchasePriceMinor));
        ins.Parameters.AddWithValue("@Sale", PriceParam(unit.SalePriceMinor));
        ins.Parameters.AddWithValue("@Id", string.IsNullOrWhiteSpace(unit.Id) ? Guid.NewGuid().ToString("D") : unit.Id);
        ins.Parameters.AddWithValue("@MedicineId", unit.MedicineId);
        ins.Parameters.AddWithValue("@Name", unit.UnitNameAr);
        ins.Parameters.AddWithValue("@Factor", unit.FactorToBase);
        ins.Parameters.AddWithValue("@Sort", unit.SortOrder);
        ins.Parameters.AddWithValue("@Active", unit.IsActive ? 1 : 0);
        ins.ExecuteNonQuery();
    }

    private static MedicineUnit Map(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        MedicineId = r.GetString(1),
        UnitNameAr = r.GetString(2),
        FactorToBase = r.GetInt32(3),
        SortOrder = r.GetInt32(4),
        IsActive = r.GetInt32(5) != 0,
        PurchasePriceMinor = r.IsDBNull(6) ? null : r.GetInt64(6),
        SalePriceMinor = r.IsDBNull(7) ? null : r.GetInt64(7)
    };

    /// <summary>Only positive prices are stored; anything else falls back to base price × factor (NULL).</summary>
    private static object PriceParam(long? priceMinor) => priceMinor is > 0 ? priceMinor.Value : DBNull.Value;
}
