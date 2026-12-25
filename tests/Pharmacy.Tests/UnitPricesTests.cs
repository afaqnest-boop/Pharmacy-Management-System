using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

/// <summary>Migration 32 (optional per-unit purchase / sale prices) and the price picked for a packaging unit.</summary>
public sealed class UnitPricesTests
{
    // ── Migration 32 ─────────────────────────────────────────────────────────

    [Fact]
    public void Migration32_AddsTwoNullableIntegerColumns_AndIsIdempotent()
    {
        using var fx = new TestDatabaseFixture();
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(34L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 32 AND Name = 'MedicineUnitPrices';"));
        foreach (var column in new[] { "PurchasePriceMinor", "SalePriceMinor" })
        {
            Assert.Equal(1L, Scalar(conn, $"SELECT COUNT(*) FROM pragma_table_info('MedicineUnits') WHERE name = '{column}';"));
            Assert.Equal(0L, Scalar(conn, $"SELECT \"notnull\" FROM pragma_table_info('MedicineUnits') WHERE name = '{column}';"));
            Assert.Equal("INTEGER", ScalarText(conn, $"SELECT type FROM pragma_table_info('MedicineUnits') WHERE name = '{column}';"));
        }
    }

    [Fact]
    public void Migration32_OnAVersion31Database_KeepsUnitsAndLeavesTheirPricesNull()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء قديم", SalePriceMinor = 20, DefaultPurchasePriceMinor = 10 });
        Units(fx).ReplaceForMedicine(med.Id, [(PackagingUnitNames.Pack, 10), (PackagingUnitNames.Carton, 100)], fx.Admin.Id);

        // Back to the version-31 shape: no price columns.
        long unitsBefore;
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, "ALTER TABLE MedicineUnits DROP COLUMN PurchasePriceMinor;");
            Exec(conn, "ALTER TABLE MedicineUnits DROP COLUMN SalePriceMinor;");
            Exec(conn, "DELETE FROM SchemaMigrations WHERE Version >= 32;");
            Assert.Equal(31L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            unitsBefore = Scalar(conn, "SELECT COUNT(*) FROM MedicineUnits;");
        }

        fx.Initializer.Initialize();

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(34L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(unitsBefore, Scalar(after, "SELECT COUNT(*) FROM MedicineUnits;"));
        Assert.Equal(0L, Scalar(after,
            "SELECT COUNT(*) FROM MedicineUnits WHERE PurchasePriceMinor IS NOT NULL OR SalePriceMinor IS NOT NULL;"));

        // Old rows still price as base × factor.
        var carton = Units(fx).ListForMedicine(med.Id).Single(u => u.UnitNameAr == PackagingUnitNames.Carton);
        Assert.Null(carton.SalePriceMinor);
        Assert.Equal(2000, PackagingUnitRules.UnitPrice(med.SalePriceMinor, carton.FactorToBase, carton.SalePriceMinor));
    }

    // ── Repository ──────────────────────────────────────────────────────────

    [Fact]
    public void ReplaceForMedicine_StoresPositivePrices_AndNullForBlankOrZero()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء مسعّر", SalePriceMinor = 20, DefaultPurchasePriceMinor = 10 });

        Units(fx).ReplaceForMedicine(med.Id,
            [(PackagingUnitNames.Pack, 10, (long?)null, (long?)0), (PackagingUnitNames.Carton, 100, (long?)900, (long?)1800)],
            fx.Admin.Id);

        var units = Units(fx).ListForMedicine(med.Id).ToDictionary(u => u.UnitNameAr);
        Assert.Null(units[PackagingUnitNames.Base].PurchasePriceMinor);
        Assert.Null(units[PackagingUnitNames.Pack].PurchasePriceMinor);
        Assert.Null(units[PackagingUnitNames.Pack].SalePriceMinor);
        Assert.Equal(900, units[PackagingUnitNames.Carton].PurchasePriceMinor);
        Assert.Equal(1800, units[PackagingUnitNames.Carton].SalePriceMinor);
        // Stock factors are untouched by prices.
        Assert.Equal(100, units[PackagingUnitNames.Carton].FactorToBase);
    }

    [Fact]
    public void ReplaceForMedicine_WithoutPrices_KeepsTheStoredUnitPrices()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "دواء", SalePriceMinor = 20 });
        Units(fx).ReplaceForMedicine(med.Id, [(PackagingUnitNames.Carton, 100, (long?)900, (long?)1800)], fx.Admin.Id);

        Units(fx).ReplaceForMedicine(med.Id, [(PackagingUnitNames.Carton, 100)], fx.Admin.Id);

        var carton = Units(fx).ListForMedicine(med.Id).Single(u => u.UnitNameAr == PackagingUnitNames.Carton);
        Assert.Equal(900, carton.PurchasePriceMinor);
        Assert.Equal(1800, carton.SalePriceMinor);
    }

    // ── Rule ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(20L, 100, null, 2000L)]   // no custom price: base × factor
    [InlineData(20L, 100, 0L, 2000L)]     // 0 = automatic
    [InlineData(20L, 100, -5L, 2000L)]    // never a negative price
    [InlineData(20L, 100, 1800L, 1800L)]  // custom price wins (e.g. a carton discount)
    [InlineData(20L, 1, 25L, 25L)]
    public void UnitPrice_UsesThePositiveCustomPrice_ElseBaseTimesFactor(long basePrice, int factor, long? custom, long expected) =>
        Assert.Equal(expected, PackagingUnitRules.UnitPrice(basePrice, factor, custom));

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static MedicineUnitRepository Units(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string? ScalarText(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }
}
