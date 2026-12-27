using Pharmacy.Core.Common;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;
using Xunit;

namespace Pharmacy.Desktop.Tests;

public sealed class CurrencyPickerTests
{
    [Fact]
    public void Picker_AddsSelectsRefusesDuplicates_AndDeletesOnlyInactiveCustoms() => Run(services =>
    {
        using var picker = new CurrencyPicker(canManage: true);
        picker.Load([], "ر.ي");
        Assert.Equal(["ر.ي", "$", "ر.س"], picker.SymbolsForTests);
        Assert.False(picker.CanDeleteForTests);

        Assert.True(picker.TryAdd("درهم إماراتي", "د.إ", out var error), error);
        Assert.Equal("د.إ", picker.SelectedSymbol);
        Assert.True(picker.CanDeleteForTests);
        Assert.False(picker.TryAdd("درهم", "د.إ", out _));
        Assert.True(picker.TryDeleteSelected(out error), error);
        Assert.Equal("ر.ي", picker.SelectedSymbol);
        Assert.Empty(picker.CustomCurrencies);

        picker.Load([new("درهم إماراتي", "د.إ")], "د.إ");
        Assert.False(picker.CanDeleteForTests);
        Assert.False(picker.TryDeleteSelected(out _));
    });

    [Fact]
    public void Picker_KeepsAnOldTypedSymbolSelected() => Run(services =>
    {
        using var picker = new CurrencyPicker(canManage: true);
        picker.Load([], "ج.م");
        Assert.Equal("ج.م", picker.SelectedSymbol);
        Assert.Contains("ج.م", picker.SymbolsForTests);
        Assert.False(picker.TryAdd("جنيه", "ج.م", out _));
    });

    [Fact]
    public void Settings_CurrencyChangesCountAsUnsaved() => Run(services =>
    {
        using var screen = new SettingsControl(services, () => { });
        screen.RefreshData();
        Assert.False(screen.HasUnsavedChanges);

        Assert.True(screen.CurrencyForTests.TryAdd("درهم إماراتي", "د.إ", out var error), error);
        screen.CurrencyForTests.SelectSymbol("ر.ي");
        Assert.True(screen.HasUnsavedChanges);
        screen.CurrencyForTests.SelectSymbol("د.إ");
        Assert.True(screen.CurrencyForTests.TryDeleteSelected(out error), error);
        Assert.False(screen.HasUnsavedChanges);
    });

    [Fact]
    public void FirstRun_SavesTheAddedCurrency() => Run(services =>
    {
        using var form = new FirstRunWelcomeForm(services);
        Assert.True(form.CurrencyForTests.TryAdd("درهم إماراتي", "د.إ", out var error), error);
        form.SaveForTests();
        var saved = services.Settings.GetSettings();
        Assert.Equal("د.إ", saved.CurrencySymbol);
        Assert.Equal("درهم إماراتي", Assert.Single(saved.CustomCurrencies).Name);
    });

    [Fact]
    public void PrintedAmounts_HaveNoDirectionMarks_ExceptBeforeAMinus()
    {
        Assert.Equal("30.00\u00A0$", ReportExportHelper.PrintText(Money.Format(3_000, "$")));
        Assert.Equal("\u200E-30.00\u00A0ر.ي", ReportExportHelper.PrintText(Money.Format(-3_000, "ر.ي")));
        Assert.Equal("M-00011", ReportExportHelper.PrintText("M-00011"));
    }

    [Fact]
    public void ChartTicks_ShowTheCurrency()
    {
        Assert.Equal("500 $", SalesChartPanel.TickText(50_000, "$"));
        Assert.Equal("1.5 ألف ر.ي", SalesChartPanel.TickText(150_000, "ر.ي"));
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_currency_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); }
            catch (IOException) { }
        }
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
