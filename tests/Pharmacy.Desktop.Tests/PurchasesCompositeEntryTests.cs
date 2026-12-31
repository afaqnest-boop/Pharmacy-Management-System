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
            // Catalog prices are per حبة (0.10 / 0.20); a كرتون of 100 fills 10.00 / 20.00.
            Assert.Equal(10m, control.UnitCostForTests);
            Assert.Equal(20m, control.SalePriceForTests);
            Assert.StartsWith("سيُعتمد عند الإضافة: الكمية 10 كرتون = 1000 حبة.", control.EntryStatusForTests);
            control.SetUnitCostForTests(10m);
            Assert.Equal(["حبة", "باكت", "كرتون"], control.PackUnitNamesForTests);

            control.SetCompositeForTests([("كرتون", 2), ("باكت", 3), ("حبة", 5)]);
            Assert.False(control.QuantityFieldEnabledForTests);
            Assert.Equal("2 كرتون + 3 باكت + 5 حبة", control.CompositeButtonTextForTests);
            Assert.StartsWith("سيُعتمد عند الإضافة: الكمية المركّبة 2 كرتون + 3 باكت + 5 حبة = 235 حبة", control.EntryStatusForTests);

            control.AddDraftItemForTests();
            Assert.True(control.QuantityFieldEnabledForTests);
            Assert.Equal("تحديد…", control.CompositeButtonTextForTests);
            Assert.StartsWith("سيُعتمد عند الإضافة: الكمية 10 كرتون", control.EntryStatusForTests);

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
            Assert.Equal("1", control.DraftCellForTests(0, "RowNo"));
            Assert.Equal("2", control.DraftCellForTests(1, "RowNo"));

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

    [Theory]
    [InlineData(1400)]
    [InlineData(1100)]
    public void PurchaseForm_FieldsFitWithoutHorizontalScroll_AndStatusReadsRtl(int hostWidth)
    {
        RunWithServices(services =>
        {
            using var host = new Form { Width = hostWidth, Height = 900 };
            var control = new PurchasesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();

            Assert.True(control.FormFieldsFitWithoutScrollForTests);
            Assert.True(control.SupplierPlaceholderFitsForTests);
            var cur = services.CurrentSettings.CurrencySymbol;
            Assert.Equal($"المتبقي للمورد: 0.00\u00A0{cur} — مدفوعة بالكامل", control.RemainingTextForTests);
        });
    }

    [Fact]
    public void PurchaseDraft_ZeroCostLine_IsAddedWithAWarning()
    {
        RunWithServices(services =>
        {
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء بلا تكلفة", SalePriceMinor = 50, DefaultPurchasePriceMinor = 0 },
                services.RequireUserId());

            using var host = new Form { Width = 1400, Height = 900 };
            var control = new PurchasesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();

            control.SelectMedicineForTests(med.Id);
            Assert.Equal(0m, control.UnitCostForTests);
            Assert.EndsWith("تنبيه: تكلفة الوحدة 0.00.", control.EntryStatusForTests);

            control.AddDraftItemForTests();
            var line = Assert.Single(control.DraftRequestsForTests);
            Assert.Equal(0, line.UnitCostMinor);
            Assert.StartsWith("تنبيه: أُضيف «دواء بلا تكلفة» بتكلفة 0.00.", control.EntryStatusForTests);

            control.SetUnitCostForTests(1.5m);
            Assert.StartsWith("سيُعتمد عند الإضافة:", control.EntryStatusForTests);
            Assert.DoesNotContain("تنبيه", control.EntryStatusForTests);
        });
    }

    [Fact]
    public void MedicineEditor_PriceCaptions_NameTheBaseUnit()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();
            Assert.Equal("سعر الشراء الافتراضي لكل حبة", form.PurchasePriceCaptionForTests);
            Assert.True(form.PriceCaptionsFitForTests);

            form.SetBaseUnitForTests("باكت");
            Application.DoEvents();
            Assert.Equal("سعر الشراء الافتراضي لكل باكت", form.PurchasePriceCaptionForTests);
        });
    }

    [Fact]
    public void SupplierBox_IsSearchable_FiltersByAnyPartOfTheName()
    {
        RunWithServices(services =>
        {
            foreach (var name in new[] { "شركة الندى للأدوية", "مؤسسة الأمل", "الندى الطبية" })
                services.Suppliers.Save(new Supplier { Name = name }, services.RequireUserId());

            using var host = new Form { Width = 1400, Height = 900 };
            var control = new PurchasesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();

            Assert.Equal(["شركة الندى للأدوية", "الندى الطبية"],
                control.TypeSupplierForTests("الندى").OrderByDescending(n => n.Length));
            Assert.Equal(["مؤسسة الأمل"], control.TypeSupplierForTests("الأمل"));

            Assert.Empty(control.TypeSupplierForTests("غير موجود"));
            Assert.False(control.TryResolveSupplierForTests(out _));

            control.TypeSupplierForTests("مؤسسة الأمل");
            Assert.True(control.TryResolveSupplierForTests(out var resolved));
            Assert.Equal("مؤسسة الأمل", resolved);

            control.TypeSupplierForTests("");
            Assert.True(control.TryResolveSupplierForTests(out resolved));
            Assert.Null(resolved);
        });
    }

    [Fact]
    public void MedicineBox_IsSearchable_AndOnlyAResolvedMedicineCanBeAdded()
    {
        RunWithServices(services =>
        {
            var userId = services.RequireUserId();
            Medicine Seed(string name, string? strength, string? scientific, string? barcode) =>
                services.Medicines.Save(new Medicine
                {
                    ArabicName = name, Strength = strength, ScientificName = scientific, Barcode = barcode,
                    SalePriceMinor = 20, DefaultPurchasePriceMinor = 10, IsActive = true
                }, userId);
            var panadol = Seed("بنادول", "500mg", "Paracetamol", "6001");
            var panadolExtra = Seed("بنادول اكسترا", null, "Paracetamol", "6002");
            var augmentin = Seed("أوجمنتين", "1g", "Amoxicillin", "7001");

            using var host = new Form { Width = 1400, Height = 900 };
            var control = new PurchasesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();
            Assert.Equal(3, control.MedicineItemCountForTests);

            // Any part of the name, the scientific name, or the barcode narrows the list.
            Assert.Equal(2, control.TypeMedicineForTests("بنادول").Count);
            Assert.Equal(["أوجمنتين (1g)"], control.TypeMedicineForTests("جمنت"));
            Assert.Equal(2, control.TypeMedicineForTests("paracetamol").Count);
            Assert.Equal(["بنادول اكسترا"], control.TypeMedicineForTests("6002"));
            Assert.Empty(control.TypeMedicineForTests("غير موجود"));

            // Unresolved text: nothing is selected, so nothing can be added.
            Assert.Null(control.CommitMedicineForTests());
            Assert.Equal(3, control.MedicineItemCountForTests);

            // Several matches stay unresolved; an exact name or a single match resolves.
            control.TypeMedicineForTests("بنادول");
            Assert.Null(control.CommitMedicineForTests());
            control.TypeMedicineForTests("بنادول اكسترا");
            Assert.Equal(panadolExtra.Id, control.CommitMedicineForTests());
            control.TypeMedicineForTests("7001");
            Assert.Equal(augmentin.Id, control.CommitMedicineForTests());
            Assert.Equal(3, control.MedicineItemCountForTests);

            // Choosing a medicine still fills the unit prices and allows adding the line.
            control.SelectMedicineForTests(panadol.Id);
            Assert.Equal(0.10m, control.UnitCostForTests);
            control.AddDraftItemForTests();
            Assert.Equal(panadol.Id, Assert.Single(control.DraftRequestsForTests).MedicineId);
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
