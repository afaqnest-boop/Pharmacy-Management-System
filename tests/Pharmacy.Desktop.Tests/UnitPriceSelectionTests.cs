using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

/// <summary>Optional per-unit prices: picked when set, else base price × factor; stock stays in the base unit.</summary>
public sealed class UnitPriceSelectionTests
{
    [Fact]
    public void Purchases_UsesTheUnitsOwnPrices_AndFallsBackToBaseTimesFactor()
    {
        RunWithServices(services =>
        {
            var med = SeedMedicine(services, stock: 0);

            using var host = new Form { Width = 1400, Height = 900 };
            var control = new PurchasesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();
            control.SelectMedicineForTests(med.Id);

            // كرتون has its own prices (9.00 / 18.00 instead of 10.00 / 20.00).
            control.SelectPackUnitForTests(PackagingUnitNames.Carton);
            Assert.Equal(9m, control.UnitCostForTests);
            Assert.Equal(18m, control.SalePriceForTests);

            // باكت has none: 0.10 / 0.20 per حبة × 10.
            control.SelectPackUnitForTests(PackagingUnitNames.Pack);
            Assert.Equal(1m, control.UnitCostForTests);
            Assert.Equal(2m, control.SalePriceForTests);

            // The line keeps the existing rules: quantity in كرتون, cost per كرتون, total = cost × quantity.
            control.SelectPackUnitForTests(PackagingUnitNames.Carton);
            control.AddDraftItemForTests();
            var line = Assert.Single(control.DraftRequestsForTests);
            Assert.Equal(100, line.PackagingFactor);
            Assert.Equal(900, line.UnitCostMinor);
            Assert.Equal(1800, line.UnitSalePriceMinor);
            Assert.Equal(line.Quantity * 900L, control.DraftSubtotalForTests);
        });
    }

    [Fact]
    public void Pos_SellsAPackAtItsOwnPrice_AndTheSavedSaleMatchesTheCart()
    {
        RunWithServices(services =>
        {
            var med = SeedMedicine(services, stock: 500);

            using var host = new Form { Width = 1400, Height = 900 };
            var pos = new PosControl(services) { Dock = DockStyle.Fill };
            host.Controls.Add(pos);
            host.Show();
            pos.RefreshData();
            Application.DoEvents();

            Assert.True(pos.AddToCartForTests(med.Id));
            Assert.Equal((20L, 20L), pos.LastLinePriceForTests);

            // باكت: custom 1.55 (not 10 × 0.20 = 2.00); 3 packs = 4.65, kept exactly although 155 ÷ 10 is not whole.
            pos.SetLastLineUnitForTests(PackagingUnitNames.Pack);
            pos.SetLastLineQuantityForTests(3);
            Assert.Equal((155L, 465L), pos.LastLinePriceForTests);

            // كرتون without its own sale price: 100 × 0.20.
            pos.SetLastLineUnitForTests(PackagingUnitNames.Carton);
            Assert.Equal((2000L, 6000L), pos.LastLinePriceForTests);
            pos.SetLastLineUnitForTests(PackagingUnitNames.Pack);

            var items = pos.CheckoutItemsForTests;
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = services.RequireUserId(),
                PaidAmountMinor = 465,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Items = [.. items]
            });
            Assert.Equal(465, sale.SubtotalMinor);
            Assert.Equal(500 - 30, services.Medicines.GetById(med.Id)!.TotalQuantity);
        });
    }

    [Fact]
    public void MedicineEditor_SavesAndReloadsOptionalUnitPrices()
    {
        RunWithServices(services =>
        {
            var med = SeedMedicine(services, stock: 0);

            using (var form = new MedicineEditorForm(services, med))
            {
                form.Show();
                Application.DoEvents();
                Assert.Equal([("", ""), ("9.00", "18.00")], form.UnitPricesForTests);
                Assert.Contains("فارغ = تلقائي: 0.20 ر.ي لكل حبة × 10 = 2.00 ر.ي لكل باكت", form.SalePriceTipForTests(0));

                form.SetUnitPriceForTests(0, null, 1.75m);
                form.SetUnitPriceForTests(1, null, null);
                form.SaveForTests();
                Assert.Null(form.LastErrorForTests);
            }

            var units = services.MedicineUnits.ListForMedicine(med.Id).ToDictionary(u => u.UnitNameAr);
            Assert.Null(units[PackagingUnitNames.Pack].PurchasePriceMinor);
            Assert.Equal(175, units[PackagingUnitNames.Pack].SalePriceMinor);
            Assert.Null(units[PackagingUnitNames.Carton].PurchasePriceMinor);
            Assert.Null(units[PackagingUnitNames.Carton].SalePriceMinor);
            Assert.Equal(100, units[PackagingUnitNames.Carton].FactorToBase);
        });
    }

    [Fact]
    public void MedicineEditor_UnitsGridColumns_ShowWholeAtTheDefaultWidth()
    {
        RunWithServices(services =>
        {
            var med = SeedMedicine(services, stock: 0);

            using var form = new MedicineEditorForm(services, med);
            form.Show();
            Application.DoEvents();
            Assert.True(form.Width >= 760, $"عرض النافذة {form.Width}");

            var headers = form.UnitColumnHeadersForTests;
            Assert.Equal(["الوحدة", "العدد", "تحتوي على", "المعادل بالحبة", "شراء خاص", "بيع خاص", ""], headers.Select(h => h.Header));
            Assert.All(headers, h => Assert.DoesNotContain("...", h.Header));
            Assert.All(headers, h => Assert.DoesNotContain("…", h.Header));
            Assert.Equal("سعر الشراء الخاص لهذه الوحدة (اتركه فارغاً للحساب التلقائي)", headers[4].ToolTip);
            Assert.Equal("سعر البيع الخاص لهذه الوحدة (اتركه فارغاً للحساب التلقائي)", headers[5].ToolTip);

            Assert.True(form.UnitColumnsFitForTests);
            Assert.True(form.UnitColumnsFitWithoutScrollForTests);

            // A long typed unit name widens its column instead of being cut to «با…».
            form.SetUnitPriceForTests(0, 12345.5m, 23456.75m);
            form.TypeNameForTests(1, "علبة كرتون كبيرة", commit: true);
            Application.DoEvents();
            Assert.True(form.UnitColumnsFitForTests);
        });
    }

    /// <summary>حبة 0.10 / 0.20; باكت = 10 حبة (custom sale 1.55 only in the POS case), كرتون = 100 حبة at 9.00 / 18.00.</summary>
    private static Medicine SeedMedicine(AppServices services, int stock)
    {
        var userId = services.RequireUserId();
        var med = services.Medicines.Save(new Medicine
        {
            ArabicName = "دواء بأسعار وحدات",
            SalePriceMinor = 20,
            DefaultPurchasePriceMinor = 10,
            IsActive = true
        }, userId);
        services.MedicineUnits.ReplaceForMedicine(med.Id,
        [
            (PackagingUnitNames.Pack, 10, (long?)null, stock > 0 ? 155L : (long?)null),
            (PackagingUnitNames.Carton, 100, (long?)900, stock > 0 ? (long?)null : 1800L)
        ], userId);
        if (stock > 0)
            services.Medicines.AddOrAdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                stock, 10, StockMovementTypes.PurchaseIn, null, userId);
        return services.Medicines.GetById(med.Id)!;
    }

    private static void RunWithServices(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_unit_prices_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix); }
            catch { }
        }
        Assert.True(failure is null, failure?.ToString());
    }
}
