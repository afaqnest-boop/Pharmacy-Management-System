using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class CurrencyTests
{
    private static readonly CurrencyOption Dirham = new("درهم إماراتي", "د.إ");

    [Fact]
    public void Defaults_AreYemeniRiyalDollarAndSaudiRiyal()
    {
        Assert.Equal(
            [new("ريال يمني", "ر.ي"), new("دولار أمريكي", "$"), new("ريال سعودي", "ر.س")],
            CurrencyCatalog.Defaults);

        using var fx = new TestDatabaseFixture();
        var settings = fx.Settings.GetSettings();
        Assert.Equal("ر.ي", settings.CurrencySymbol);
        Assert.Empty(settings.CustomCurrencies);
    }

    [Fact]
    public void TryCreate_CleansNameAndSymbol()
    {
        Assert.True(CurrencyCatalog.TryCreate([], "  درهم \t إماراتي ", "\u200F د.إ\u202C ", out var added, out var error), error);
        Assert.Equal(Dirham, added);
    }

    [Theory]
    [InlineData("ريال آخر", "ر.ي")]
    [InlineData("ريال آخر", "\u200Eر.ي ")]
    [InlineData("ريال آخر", "ري")]
    [InlineData("دولار أمريكي", "USD")]
    [InlineData("درهم ثان", "د.إ")]
    [InlineData("درهم إماراتي", "AED")]
    [InlineData("", "AED")]
    [InlineData("بلا رمز", "\u200F ")]
    [InlineData("رقم", "12")]
    [InlineData("نقطة", ".")]
    [InlineData("طويل", "ABCDEFGHI")]
    public void TryCreate_RefusesDuplicatesAndInvalidValues(string name, string symbol)
    {
        Assert.False(CurrencyCatalog.TryCreate([Dirham], name, symbol, out var added, out var error));
        Assert.Null(added);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void TryRemove_RefusesDefaultsAndTheActiveCurrency()
    {
        Assert.False(CurrencyCatalog.TryRemove([Dirham], "$", "ر.ي", out _, out _));
        Assert.False(CurrencyCatalog.TryRemove([Dirham], "د.إ", "د.إ", out var kept, out _));
        Assert.Single(kept);
        Assert.True(CurrencyCatalog.TryRemove([Dirham], "د.إ", "ر.ي", out var remaining, out var error), error);
        Assert.Empty(remaining);
    }

    [Fact]
    public void Parse_SurvivesDamagedText_AndDropsDuplicates()
    {
        Assert.Empty(CurrencyCatalog.Parse(null));
        Assert.Empty(CurrencyCatalog.Parse("{oops"));
        Assert.Empty(CurrencyCatalog.Parse("[null,{}]"));
        Assert.Equal([Dirham], CurrencyCatalog.Parse(CurrencyCatalog.Serialize([Dirham, Dirham, new("آخر", "$")])));
    }

    [Fact]
    public void Settings_AddUseSwitchAndDeleteACustomCurrency()
    {
        using var fx = new TestDatabaseFixture();
        Save(fx, s => { s.CustomCurrencies = [Dirham]; s.CurrencySymbol = "د.إ"; });
        var saved = fx.Settings.GetSettings();
        Assert.Equal("د.إ", saved.CurrencySymbol);
        Assert.Equal([Dirham], saved.CustomCurrencies);

        // The active currency survives a save that leaves it out of the list.
        Save(fx, s => s.CustomCurrencies = []);
        Assert.Equal([Dirham], fx.Settings.GetSettings().CustomCurrencies);

        Save(fx, s => s.CurrencySymbol = "$");
        Assert.Equal([Dirham], fx.Settings.GetSettings().CustomCurrencies);
        Save(fx, s => s.CustomCurrencies = []);
        Assert.Empty(fx.Settings.GetSettings().CustomCurrencies);
        Assert.Equal("$", fx.Settings.GetSettings().CurrencySymbol);
    }

    [Theory]
    [InlineData("ج.م")]
    [InlineData("د.إ")]
    [InlineData("$")]
    public void Initialize_KeepsTheChosenCurrency(string symbol)
    {
        using var fx = new TestDatabaseFixture();
        Save(fx, s => { s.CustomCurrencies = [Dirham]; s.CurrencySymbol = symbol; });
        new DatabaseInitializer(fx.Factory).Initialize();
        var after = fx.Settings.GetSettings();
        Assert.Equal(symbol, after.CurrencySymbol);
        Assert.Contains(Dirham, after.CustomCurrencies);
        Assert.Contains(CurrencyCatalog.All(after.CustomCurrencies), c => c.Symbol == symbol);
    }

    [Fact]
    public void Initialize_RepairsABlankCurrency()
    {
        using var fx = new TestDatabaseFixture();
        using (var conn = fx.Factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE AppSettings SET Value = ' ' WHERE Key = 'CurrencySymbol';";
            cmd.ExecuteNonQuery();
        }
        new DatabaseInitializer(fx.Factory).Initialize();
        Assert.Equal("ر.ي", fx.Settings.GetSettings().CurrencySymbol);
    }

    [Fact]
    public void ActivityEntries_UseTheActiveCurrency_NotRawMinor()
    {
        using var fx = new TestDatabaseFixture();
        Save(fx, s => s.CurrencySymbol = "$");
        fx.SaveCustomer(new Customer { Name = "عميل دين", OpeningDebtMinor = 123_456 });
        fx.SaveCustomer(new Customer { Name = "عميل حد", CreditLimitMinor = 50_000 });

        var details = new UserActivityRepository(fx.Factory).Search(new UserActivityQuery(), 50)
            .Where(r => r.Action != UserActivityActions.SettingsUpdated).Select(r => r.Details ?? "").ToList();
        Assert.Contains(details, d => d.Contains("1,234.56 $"));
        Assert.Contains(details, d => d.Contains("حد الائتمان: 500.00 $"));
        Assert.DoesNotContain(details, d => d.Contains("123456") || d.Contains("ر.ي"));
    }

    private static void Save(TestDatabaseFixture fx, Action<PharmacySettings> change)
    {
        var settings = fx.Settings.GetSettings();
        change(settings);
        fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id);
    }
}
