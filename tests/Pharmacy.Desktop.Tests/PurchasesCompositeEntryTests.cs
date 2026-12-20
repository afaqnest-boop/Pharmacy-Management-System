using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class PurchasesCompositeEntryTests
{
    [Fact]
    public void CompositeDialog_ListsUnitsLargestFirst_AndSumsToTheBase()
    {
        RunSta(() =>
        {
            using var form = new CompositeQuantityForm([("حبة", 1), ("باكت", 10), ("كرتون", 100)]);
            form.Show();
            Application.DoEvents();

            Assert.Equal(["كرتون", "باكت", "حبة"], form.UnitNamesForTests);
            Assert.False(form.CanAcceptForTests);

            form.SetQuantityForTests("كرتون", 2);
            form.SetQuantityForTests("باكت", 3);
            form.SetQuantityForTests("حبة", 5);
            Assert.Equal(235, form.BaseQuantity);
            Assert.Equal("المجموع: 2 كرتون + 3 باكت + 5 حبة = 235 حبة", form.SummaryForTests);
            Assert.True(form.CanAcceptForTests);
            Assert.True(form.SummaryIsRtlAndFits);
        });
    }

    [Fact]
    public void CompositeDialog_RespectsAPackBase()
    {
        RunSta(() =>
        {
            // Pack-only medicine: باكت is the base (factor 1), no حبة field.
            using var form = new CompositeQuantityForm([("باكت", 1), ("كرتون", 10)]);
            form.Show();
            Application.DoEvents();
            Assert.Equal(["كرتون", "باكت"], form.UnitNamesForTests);
            form.SetQuantityForTests("كرتون", 2);
            form.SetQuantityForTests("باكت", 3);
            Assert.Equal("المجموع: 2 كرتون + 3 باكت = 23 باكت", form.SummaryForTests);
        });
    }

    [Fact]
    public void PurchaseDraft_MixedQuantity_SendsBaseQuantityWithNote_AndKeepsTheTotal()
    {
        RunWithServices(services =>
        {
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء مركب", SalePriceMinor = 20, DefaultPurchasePriceMinor = 10 },
                services.RequireUserId());
            services.MedicineUnits.ReplaceForMedicine(med.Id, [("باكت", 10), ("كرتون", 100)], services.RequireUserId());

            using var host = new Form { Width = 1400, Height = 900 };
            var control = new PurchasesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();

            control.SelectMedicineForTests(med.Id);
            control.SelectPackUnitForTests("كرتون");
            control.SetUnitCostForTests(10m);
            Assert.Equal(["حبة", "باكت", "كرتون"], control.PackUnitNamesForTests);

            control.SetCompositeForTests([("كرتون", 2), ("باكت", 3), ("حبة", 5)]);
            Assert.False(control.QuantityFieldEnabledForTests);
            Assert.Equal("2 كرتون + 3 باكت + 5 حبة", control.CompositeButtonTextForTests);

            control.AddDraftItemForTests();
            Assert.True(control.QuantityFieldEnabledForTests);
            Assert.Equal("تحديد…", control.CompositeButtonTextForTests);

            var item = Assert.Single(control.DraftRequestsForTests);
            Assert.Equal(235, item.Quantity);
            Assert.Equal(1, item.PackagingFactor);
            Assert.Equal(100, item.PriceUnitFactor);
            Assert.Equal(1000, item.UnitCostMinor);
            Assert.Equal(PackagingUnitRules.BreakdownToJson([new("كرتون", 100, 2), new("باكت", 10, 3), new("حبة", 1, 5)]),
                item.PackagingBreakdown);
            Assert.Equal(2350, control.DraftSubtotalForTests);
            Assert.Equal("2 كرتون + 3 باكت + 5 حبة = 235 حبة", control.DraftCellForTests(0, "Qty"));
            Assert.Equal("مركّبة", control.DraftCellForTests(0, "Unit"));

            // A plain line next to it keeps the old behaviour.
            control.AddDraftItemForTests();
            var plain = control.DraftRequestsForTests[1];
            Assert.Null(plain.PackagingBreakdown);
            Assert.Equal(100, plain.PackagingFactor);
            Assert.Equal(2350 + plain.Quantity * 1000, control.DraftSubtotalForTests);

            // Saving uses the same requests; the stored total matches the draft.
            var purchase = services.PurchaseReceiving.Receive(new PurchaseCreateRequest
            {
                RecordedByUserId = services.RequireUserId(),
                PaymentMode = PurchasePaymentMode.PayFullAmount,
                Items = [.. control.DraftRequestsForTests]
            });
            Assert.Equal(control.DraftSubtotalForTests, purchase.TotalCostMinor);
            Assert.Equal(235 + plain.Quantity * 100, services.Medicines.GetById(med.Id)!.TotalQuantity);
            Assert.NotNull(purchase.Items[0].PackagingBreakdown);
        });
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Assert.True(failure is null, failure?.ToString());
    }

    private static void RunWithServices(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_purchase_composite_{Guid.NewGuid():N}.db");
        RunSta(() =>
        {
            using var services = new AppServices(dbPath);
            services.CurrentUser = services.Users.Authenticate("admin", "1234");
            body(services);
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix);
            }
            catch
            {
            }
        }
    }
}
