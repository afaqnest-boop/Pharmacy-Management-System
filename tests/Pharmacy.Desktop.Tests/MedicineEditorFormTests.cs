using System.Reflection;
using Krypton.Toolkit;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class MedicineEditorFormTests
{
    [Fact]
    public void NewMedicine_DefaultsToNestedPackAndCarton_AndSavesDirectPillFactors()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            // Defaults keep the old factors (باكت 10، كرتون 100) but read as a chain.
            Assert.Equal([("باكت", 10, "حبة"), ("كرتون", 10, "باكت")], form.UnitRowsForTests);
            Assert.Equal(["10", "100"], form.ComputedFactorsForTests);

            // Any unit name, defined through another unit.
            form.SetUnitRowsForTests([("كرتون", 5, "باكت"), ("باكت", 20, "حبة"), ("شريط", 10, "حبة")]);
            Assert.Equal(["100", "20", "10"], form.ComputedFactorsForTests);
            Assert.Contains("1 كرتون = 5 باكت (100 حبة)", form.UnitsStatusForTests);
            Assert.Equal("1 كرتون = 100 حبة", form.EquivalentCellsForTests[0]);
            Assert.True(form.EquivalentCellsFitForTests);
            Assert.Contains("باكت", form.ContainerChoicesForTests(0));
            Assert.DoesNotContain("كرتون", form.ContainerChoicesForTests(0));

            Field<KryptonTextBox>(form, "_txtArabicName").Text = "دواء الوحدات المتداخلة";
            Field<KryptonNumericUpDown>(form, "_numSalePrice").Value = 5m;
            form.SaveForTests();

            Assert.Null(form.LastErrorForTests);
            Assert.NotNull(form.SavedMedicine);
            var stored = services.MedicineUnits.ListForMedicine(form.SavedMedicine!.Id)
                .ToDictionary(u => u.UnitNameAr, u => u.FactorToBase);
            Assert.Equal(1, stored["حبة"]);
            Assert.Equal(100, stored["كرتون"]);
            Assert.Equal(20, stored["باكت"]);
            Assert.Equal(10, stored["شريط"]);
            Assert.Equal(4, stored.Count);
        });
    }

    [Fact]
    public void InvalidNestedDefinition_IsShownAndSavesNothing_AndEditingReloadsTheChain()
    {
        RunWithServices(services =>
        {
            using (var form = new MedicineEditorForm(services))
            {
                form.Show();
                Application.DoEvents();
                form.SetUnitRowsForTests([("أ", 2, "ب"), ("ب", 3, "أ")]);
                Assert.Contains("دائري", form.UnitsStatusForTests);
                Assert.Equal(["", ""], form.ComputedFactorsForTests);

                Field<KryptonTextBox>(form, "_txtArabicName").Text = "دواء تعريف خاطئ";
                Field<KryptonNumericUpDown>(form, "_numSalePrice").Value = 5m;
                form.SaveForTests();
                Assert.NotNull(form.LastErrorForTests);
                Assert.Null(form.SavedMedicine);
                Assert.DoesNotContain(services.Medicines.Search(activeOnly: false), m => m.ArabicName == "دواء تعريف خاطئ");

                form.SetUnitRowsForTests([("علبة", 3, "شريط"), ("شريط", 10, "حبة")]);
                form.SaveForTests();
                Assert.Null(form.LastErrorForTests);
            }

            var saved = services.Medicines.Search(activeOnly: false).Single(m => m.ArabicName == "دواء تعريف خاطئ");
            using var edit = new MedicineEditorForm(services, saved);
            edit.Show();
            Application.DoEvents();
            // Stored as direct factors (علبة 30، شريط 10); the editor shows them as a chain again.
            Assert.Equal([("علبة", 3, "شريط"), ("شريط", 10, "حبة")], edit.UnitRowsForTests);
            Assert.Equal(["30", "10"], edit.ComputedFactorsForTests);

            // Removing every extra unit leaves only حبة.
            edit.SetUnitRowsForTests([]);
            edit.SaveForTests();
            Assert.Null(edit.LastErrorForTests);
            var units = services.MedicineUnits.ListForMedicine(saved.Id);
            Assert.Single(units);
            Assert.Equal("حبة", units[0].UnitNameAr);
        });
    }

    [Fact]
    public void NoExtraUnits_StatusSentenceIsRtl_AndNotClipped()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            form.SetUnitRowsForTests([]);
            Application.DoEvents();
            Assert.Equal("لا توجد وحدات أكبر من حبة.", form.UnitsStatusForTests.Trim('\u200F'));
            Assert.True(form.UnitSentencesAreRtl);
            Assert.True(form.UnitsStatusFits);

            // A long chain wraps without clipping either.
            form.SetUnitRowsForTests([("كرتون", 5, "باكت"), ("باكت", 20, "حبة"), ("شريط", 10, "حبة"), ("علبة", 3, "شريط")]);
            Application.DoEvents();
            Assert.True(form.UnitSentencesAreRtl);
            Assert.True(form.UnitsStatusFits);
        });
    }

    [Fact]
    public void PackOnlyMedicine_UsesPackAsBase_WithoutForcingPill()
    {
        RunWithServices(services =>
        {
            string id;
            using (var form = new MedicineEditorForm(services))
            {
                form.Show();
                Application.DoEvents();

                Assert.Equal(["حبة", "باكت", "علبة", "أمبولة", "شريط", "قارورة"], form.BaseUnitChoicesForTests);
                Assert.Equal("حبة", form.BaseUnitForTests);
                form.SetBaseUnitForTests("باكت");
                // Default rows referencing باكت as a unit are replaced by a pack-based chain.
                form.SetUnitRowsForTests([("كرتون", 10, "باكت")]);
                Application.DoEvents();
                Assert.Equal("المعادل بالباكت", form.FactorHeaderForTests);
                Assert.Equal(["10"], form.ComputedFactorsForTests);
                Assert.Contains("كرتون = 10 باكت", form.UnitsStatusForTests);
                Assert.Contains("باكت", form.ContainerChoicesForTests(0));
                Assert.DoesNotContain("حبة", form.ContainerChoicesForTests(0));
                Assert.True(form.UnitSentencesAreRtl);
                Assert.True(form.UnitsStatusFits);

                Field<KryptonTextBox>(form, "_txtArabicName").Text = "دواء بالباكت فقط";
                Field<KryptonNumericUpDown>(form, "_numSalePrice").Value = 5m;
                form.SaveForTests();
                Assert.Null(form.LastErrorForTests);
                id = form.SavedMedicine!.Id;
            }

            var stored = services.MedicineUnits.ListForMedicine(id).ToDictionary(u => u.UnitNameAr, u => u.FactorToBase);
            Assert.Equal(1, stored["حبة"]);
            Assert.Equal(1, stored["باكت"]);
            Assert.Equal(10, stored["كرتون"]);
            Assert.Equal(3, stored.Count);

            var saved = services.Medicines.GetById(id)!;
            using var edit = new MedicineEditorForm(services, saved);
            edit.Show();
            Application.DoEvents();
            Assert.Equal("باكت", edit.BaseUnitForTests);
            Assert.Equal([("كرتون", 10, "باكت")], edit.UnitRowsForTests);

            // Pack only, no larger unit.
            edit.SetUnitRowsForTests([]);
            Application.DoEvents();
            Assert.Contains("لا توجد وحدات أكبر من باكت.", edit.UnitsStatusForTests);
            edit.SaveForTests();
            Assert.Null(edit.LastErrorForTests);
            var units = services.MedicineUnits.ListForMedicine(id).Select(u => u.UnitNameAr).ToList();
            Assert.Equal(["حبة", "باكت"], units);
        });
    }

    [Fact]
    public void PickingBaseUnit_KeepsScrollPosition_AndUnitNameIsADropDown()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            // Scroll down so the base-unit list is in view but the form is not at the top.
            form.BodyScrollForTests = 200;
            Application.DoEvents();
            var before = form.BodyScrollForTests;
            Assert.True(before > 0);
            Assert.True(form.BaseUnitVisibleForTests);

            form.PickBaseUnitForTests("باكت");
            Application.DoEvents();
            Assert.Equal(before, form.BodyScrollForTests);
            Assert.True(form.BaseUnitVisibleForTests);
            form.PickBaseUnitForTests("حبة");
            Application.DoEvents();
            Assert.Equal(before, form.BodyScrollForTests);

            // Captions and sentences are whole and RTL.
            Assert.True(form.BaseUnitCaptionFits);
            Assert.True(form.BottomHintIsRtlAndFits);
            Assert.True(form.UnitSentencesAreRtl);
            Assert.True(form.UnitsStatusFits);

            // Unit names: ready choices plus any typed name.
            Assert.True(form.UnitNameIsDropDownForTests);
            foreach (var preset in new[] { "باكت", "كرتون", "شريط", "علبة" })
                Assert.Contains(preset, form.NameChoicesForTests(0));
            form.SetUnitRowsForTests([("ظرف", 6, "حبة"), ("كرتون", 4, "ظرف")]);
            Assert.Contains("ظرف", form.NameChoicesForTests(0));
            Assert.Equal(["6", "24"], form.ComputedFactorsForTests);
            Assert.Equal("سيُحفظ: 1 ظرف = 6 حبة · 1 كرتون = 4 ظرف (24 حبة)", form.UnitsStatusForTests);
        });
    }

    [Fact]
    public void ChangingBaseUnit_RemovesConflictingRows_AndAdjustsSuggestions()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            // Untouched suggestions follow the base: كرتون = 10 باكت, no باكت row and no loop.
            form.PickBaseUnitForTests("باكت");
            Application.DoEvents();
            Assert.Equal([("كرتون", 10, "باكت")], form.UnitRowsForTests);
            Assert.Equal(["10"], form.ComputedFactorsForTests);
            Assert.Equal("وحدة الأساس: باكت. سيُحفظ: 1 كرتون = 10 باكت", form.UnitsStatusForTests);
            Assert.DoesNotContain("باكت", form.NameChoicesForTests(0));
            Assert.DoesNotContain("حبة", form.NameChoicesForTests(0));

            form.PickBaseUnitForTests("حبة");
            Application.DoEvents();
            Assert.Equal([("باكت", 10, "حبة"), ("كرتون", 10, "باكت")], form.UnitRowsForTests);

            // Edited rows: the row redefining the new base goes, and what it contained-in now sits on the base.
            form.SetUnitRowsForTests([("باكت", 12, "حبة"), ("كرتون", 5, "باكت"), ("شريط", 10, "حبة")]);
            form.PickBaseUnitForTests("باكت");
            Application.DoEvents();
            Assert.Equal([("كرتون", 5, "باكت"), ("شريط", 10, "باكت")], form.UnitRowsForTests);
            Assert.Equal(["5", "10"], form.ComputedFactorsForTests);
            Assert.DoesNotContain("دائري", form.UnitsStatusForTests);
            Assert.True(form.BottomHintIsRtlAndFits);
        });
    }

    [Fact]
    public void SavedPreview_FollowsTyping_AndPackOfOnePillIsExplained()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            // باكت = 1 حبة would make كرتون = 10 حبة and turn باكت into a second base; it is explained, not saved.
            form.SetUnitRowsForTests([("باكت", 1, "حبة"), ("كرتون", 10, "باكت")]);
            Assert.Contains("«باكت» تساوي حبة واحدة", form.UnitsStatusForTests);

            // Typing 10 updates the preview before the cell is left.
            form.TypeCountForTests(0, "10");
            Assert.Equal(["10", "100"], form.ComputedFactorsForTests);
            Assert.Equal("سيُحفظ: 1 باكت = 10 حبة · 1 كرتون = 10 باكت (100 حبة)", form.UnitsStatusForTests);
            form.TypeCountForTests(1, "12");
            Assert.Equal("سيُحفظ: 1 باكت = 10 حبة · 1 كرتون = 12 باكت (120 حبة)", form.UnitsStatusForTests);
        });
    }

    [Fact]
    public void DeletingRows_KeepsDependentFactors_AndRefreshesPreview()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();
            Assert.True(form.HasDeleteColumnForTests);

            // Removing باكت re-points كرتون to حبة with the same 100 حبة.
            form.DeleteUnitRowForTests(0);
            Assert.Equal([("كرتون", 100, "حبة")], form.UnitRowsForTests);
            Assert.Equal("سيُحفظ: 1 كرتون = 100 حبة", form.UnitsStatusForTests);

            // Delete key on a non-typing cell, and Ctrl+Delete anywhere.
            Assert.True(form.PressDeleteForTests(0, "Factor"));
            Assert.Empty(form.UnitRowsForTests);
            Assert.Equal("لا توجد وحدات أكبر من حبة.", form.UnitsStatusForTests);

            form.SetUnitRowsForTests([("شريط", 10, "حبة"), ("علبة", 3, "شريط")]);
            Assert.True(form.PressDeleteForTests(1, "Name", control: true));
            Assert.Equal([("شريط", 10, "حبة")], form.UnitRowsForTests);
            Assert.Equal("سيُحفظ: 1 شريط = 10 حبة", form.UnitsStatusForTests);
        });
    }

    [Fact]
    public void AnyBaseUnit_DrivesHeaderAndContainers_AndNestedChainsResolve()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            // Preset base with a three-level chain.
            form.PickBaseUnitForTests("أمبولة");
            form.SetUnitRowsForTests([("شريط", 5, "أمبولة"), ("علبة", 2, "شريط"), ("كرتون", 10, "علبة")]);
            Application.DoEvents();
            Assert.Equal("المعادل بالأمبولة", form.FactorHeaderForTests);
            Assert.Equal(["1 شريط = 5 أمبولة", "1 علبة = 10 أمبولة", "1 كرتون = 100 أمبولة"], form.EquivalentCellsForTests);
            Assert.True(form.EquivalentCellsFitForTests);
            Assert.Equal(["5", "10", "100"], form.ComputedFactorsForTests);
            Assert.Equal("وحدة الأساس: أمبولة. سيُحفظ: 1 شريط = 5 أمبولة · 1 علبة = 2 شريط (10 أمبولة) · 1 كرتون = 10 علبة (100 أمبولة)",
                form.UnitsStatusForTests);
            var choices = form.ContainerChoicesForTests(2);
            Assert.Equal("أمبولة", choices[0]);
            Assert.Contains("شريط", choices);
            Assert.Contains("علبة", choices);
            Assert.DoesNotContain("حبة", choices);
            Assert.DoesNotContain("كرتون", choices);
            Assert.DoesNotContain("أمبولة", form.NameChoicesForTests(0));

            // Deleting the middle of the chain keeps كرتون at 100 أمبولة.
            Assert.True(form.HasDeleteColumnForTests);
            form.DeleteUnitRowForTests(1);
            Assert.Equal([("شريط", 5, "أمبولة"), ("كرتون", 20, "شريط")], form.UnitRowsForTests);
            Assert.Equal(["5", "100"], form.ComputedFactorsForTests);

            // The base cannot be defined again as a row.
            form.SetUnitRowsForTests([("أمبولة", 3, "أمبولة")]);
            Assert.Contains("هي أصغر وحدة بيع", form.UnitsStatusForTests);

            // A custom typed base.
            form.SetUnitRowsForTests([("كرتون", 12, "أمبولة")]);
            form.TypeBaseUnitForTests("كيس");
            Application.DoEvents();
            Assert.Equal("كيس", form.BaseUnitForTests);
            Assert.Equal("المعادل بالكيس", form.FactorHeaderForTests);
            Assert.Equal([("كرتون", 12, "كيس")], form.UnitRowsForTests);
            Assert.Equal("وحدة الأساس: كيس. سيُحفظ: 1 كرتون = 12 كيس", form.UnitsStatusForTests);
            Assert.Contains("كيس", form.BaseUnitChoicesForTests);
        });
    }

    [Fact]
    public void RenamingAUnit_KeepsTheChain_WhileTypingAndAfter()
    {
        RunWithServices(services =>
        {
            using var form = new MedicineEditorForm(services);
            form.Show();
            Application.DoEvents();

            form.TypeNameForTests(0, "شريط", commit: false);
            Assert.Equal("سيُحفظ: 1 شريط = 10 حبة · 1 كرتون = 10 شريط (100 حبة)", form.UnitsStatusForTests);
            form.TypeNameForTests(0, "شريط", commit: true);
            Assert.Equal([("شريط", 10, "حبة"), ("كرتون", 10, "شريط")], form.UnitRowsForTests);
            Assert.Equal(["10", "100"], form.ComputedFactorsForTests);
        });
    }

    private static T Field<T>(MedicineEditorForm form, string name) =>
        (T)typeof(MedicineEditorForm).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;

    private static void RunWithServices(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_medicine_units_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار نموذج الدواء.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void BarcodeEnter_DoesNotSaveNewMedicine()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_medicine_barcode_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            MedicineEditorForm? form = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                form = new MedicineEditorForm(services);
                form.Show();
                Application.DoEvents();

                Assert.Null(form.AcceptButton);
                var barcode = (KryptonTextBox)typeof(MedicineEditorForm)
                    .GetField("_txtBarcode", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                barcode.Text = "628100000001";
                barcode.Focus();

                var process = typeof(Form).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
                process.Invoke(form, [Keys.Enter]);
                typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(barcode, [new KeyEventArgs(Keys.Enter)]);
                Application.DoEvents();

                Assert.True(form.Visible);
                Assert.NotEqual(DialogResult.OK, form.DialogResult);
                Assert.Null(form.SavedMedicine);
                Assert.DoesNotContain(services.Medicines.Search(activeOnly: false), m => m.Barcode == "628100000001");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                form?.Dispose();
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار نموذج الدواء.");
        Assert.True(failure is null, failure?.ToString());
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
