using System.Reflection;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class PosQuantityEntryTests
{
    [Fact]
    public void Enter_AppliesTypedQuantity_AndDoesNotCompleteTheSale()
    {
        Run((services, pos) =>
        {
            var med = Seed(services, stock: 8);
            AddLine(pos, med, PackagingUnitNames.Base, 1);

            pos.HandleShortcut(Keys.F4);
            UiFocus.Settle(pos);
            Assert.True(pos.QuantityInputFocused);
            Assert.Equal(pos.QuantityText.Length, pos.QuantitySelectionLength);

            pos.QuantityText = "4";
            Assert.True(pos.HandleShortcut(Keys.Enter));

            // After Enter the caret returns to the blank entry row; reselect the line to read it.
            Assert.True(pos.EntryInputFocused);
            var cart = Flatten(pos).OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Qty"));
            cart.EndEdit();
            cart.Rows[0].Selected = true;
            Assert.Equal(4, pos.SelectedLineQuantity);
            Assert.Equal(4, pos.SelectedLineBaseQuantity);
            Assert.False(pos.QuantityInputFocused);
            Assert.Empty(services.Sales.GetRecent(10));
        });
    }

    [Fact]
    public void AnotherWindowTakingOver_LeavesTheQuantityOpen_AndFocusComesBackWithTheScreen()
    {
        Run((services, pos) =>
        {
            AddLine(pos, Seed(services, stock: 8), PackagingUnitNames.Base, 1);
            FocusQuantity(pos);

            // What another program does by coming to the front between F4 and typing.
            using var other = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), Size = new Size(200, 100) };
            other.Show();
            other.Activate();
            Application.DoEvents();
            Assert.False(pos.QuantityInputFocused);

            UiFocus.Settle(pos);
            Assert.True(pos.QuantityInputFocused);
            pos.QuantityText = "4";
            Assert.True(pos.HandleShortcut(Keys.Enter));
            Reselect(pos);
            Assert.Equal(4, pos.SelectedLineQuantity);
        });
    }

    [Fact]
    public void InvalidAndOversoldQuantities_StayOnTheLine()
    {
        Run((services, pos) =>
        {
            var med = Seed(services, stock: 5);
            AddLine(pos, med, PackagingUnitNames.Base, 1);
            FocusQuantity(pos);

            pos.QuantityText = "0";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(1, pos.SelectedLineQuantity);
            Assert.Contains("حذف", pos.StatusText);

            pos.QuantityText = "900";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(1, pos.SelectedLineQuantity);
            Assert.Contains("راجع المدير", pos.StatusText);

            pos.QuantityText = "abc";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(1, pos.SelectedLineQuantity);
            Assert.Contains("كمية صحيحة", pos.StatusText);
            Assert.Empty(services.Sales.GetRecent(10));
        });
    }

    [Fact]
    public void PackagingFactor_LimitsQuantityByBaseStock_AndPlusOneStillWorks()
    {
        Run((services, pos) =>
        {
            ForbidShortages(services);
            var med = Seed(services, stock: 20);
            AddLine(pos, med, PackagingUnitNames.Pack, 12);
            Assert.Equal(12, pos.SelectedLineBaseQuantity);

            FocusQuantity(pos);
            pos.QuantityText = "2";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(1, pos.SelectedLineQuantity);
            Assert.Contains("20", pos.StatusText);

            Invoke(pos, "AdjustSelectedCartQty", 1);
            Assert.Equal(1, pos.SelectedLineQuantity);

            pos.QuantityText = "1";
            Invoke(pos, "AdjustSelectedCartQty", 1);
            Assert.Equal(1, pos.SelectedLineQuantity);
        });
    }

    [Fact]
    public void F9_DoesNotCheckout_WhenTheTypedQuantityIsInvalid()
    {
        Run((services, pos) =>
        {
            ForbidShortages(services);
            var med = Seed(services, stock: 3);
            AddLine(pos, med, PackagingUnitNames.Base, 1);
            FocusQuantity(pos);
            pos.QuantityText = "8";

            Assert.True(pos.HandleShortcut(Keys.F9));
            Assert.Equal(1, pos.SelectedLineQuantity);
            Assert.Empty(services.Sales.GetRecent(10));
        });
    }

    [Fact]
    public void GridCashier_SearchDropdownAndBarcode_AddRows_WithSixVisibleColumns()
    {
        Run((services, pos) =>
        {
            var admin = services.CurrentUser!;
            var first = Seed(services, stock: 10);
            var second = services.MedicineRegistration.RegisterOrUpdate(new Medicine
            {
                ArabicName = "بانادول",
                Barcode = "7001",
                SalePriceMinor = 300,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                second.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            pos.RefreshData();
            UiFocus.Settle(pos);

            var all = Flatten(pos).ToList();
            Assert.DoesNotContain(all.OfType<TableLayoutPanel>(), t => t.ColumnCount == 2 && t.RowCount == 1);
            var quick = all.OfType<KryptonTextBox>().First(t => t.CueHint.CueHintText == "باركود أو اسم الدواء");
            var cart = all.OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Qty"));
            Assert.False(pos.SuggestionsVisible);

            // Empty cart: headers visible, one blank entry row holding the caret.
            Assert.True(cart.Visible);
            Assert.True(cart.ColumnHeadersVisible);
            Assert.Equal(1, cart.Rows.Count);
            Assert.True(pos.EntryInputFocused);

            quick.Text = "تجري";
            UiFocus.Settle(pos);
            Assert.True(pos.SuggestionsVisible);
            Assert.Equal(1, pos.SuggestionCount);
            Invoke(pos, "HandleQuickEnter");
            Assert.Equal("", quick.Text);
            Assert.False(pos.SuggestionsVisible);
            Assert.Equal(2, cart.Rows.Count);
            Assert.True(pos.EntryInputFocused);

            // Barcode typed into the entry row fills it; a new blank entry row follows.
            pos.EntryText = "7001";
            Assert.True(pos.HandleShortcut(Keys.Enter));
            Assert.Equal(3, cart.Rows.Count);
            Assert.Equal("بانادول", cart.Rows[1].Cells["Name"].Value);
            Assert.Null(cart.Rows[2].Cells["Name"].Value);
            Assert.Equal([1, 2, null], cart.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[AppTheme.RowNumberColumn].Value));
            Assert.True(pos.EntryInputFocused);
            Assert.Equal("", pos.EntryText);

            // Unknown text in the entry row does not add anything and keeps the caret there.
            pos.EntryText = "zzz-none";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(3, cart.Rows.Count);
            Assert.True(pos.EntryInputFocused);

            quick.Text = "7001";
            Invoke(pos, "HandleQuickEnter");
            Assert.Equal("", quick.Text);
            Assert.Equal(3, cart.Rows.Count);

            pos.HandleShortcut(Keys.F4);
            UiFocus.Settle(pos);
            Assert.True(pos.QuantityInputFocused);
            Assert.Equal(2, pos.SelectedLineQuantity);
            pos.QuantityText = "1";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(
                ["#", "الرمز", "الصنف", "العبوة", "الكمية", "السعر", "الإجمالي"],
                cart.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).OrderBy(c => c.DisplayIndex).Select(c => c.HeaderText));
            var checkout = all.OfType<KryptonButton>().Single(c => c.Text == "حفظ [F9]");
            UiFocus.Settle(pos);
            Assert.True(checkout.Enabled);
            var labelW = TextRenderer.MeasureText(checkout.Text, checkout.StateCommon.Content.ShortText.Font!).Width;
            Assert.True(checkout.Width >= labelW + 60, $"{checkout.Width} < {labelW + 60}");
            Assert.True(checkout.Left >= 0 && checkout.Right <= checkout.Parent!.ClientSize.Width);
            Assert.True(checkout.Bottom <= checkout.Parent!.ClientSize.Height);
            Assert.Equal(4, cart.Rows[^1].Cells["Name"].Style.Padding.Left);
            Assert.Contains(all.OfType<Label>(), l => l.Text.Contains("المجموع الفرعي"));
            Assert.Contains(all.OfType<Label>(), l => l.Text.Contains("الصافي"));
            Assert.Empty(services.Sales.GetRecent(10));
            _ = first;
        });
    }

    [Fact]
    public void CodeColumn_ShowsTheMedicineId_EnterAddsIt_AndSearchClickRestoresTheLastList()
    {
        Run((services, pos) =>
        {
            var med = Seed(services, stock: 10);
            Assert.False(string.IsNullOrWhiteSpace(med.Code));
            pos.RefreshData();
            UiFocus.Settle(pos);

            var cart = Flatten(pos).OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Qty"));
            var quick = Flatten(pos).OfType<KryptonTextBox>().Single(t => t.CueHint.CueHintText == "باركود أو اسم الدواء");

            pos.EnterCodeForTests(med.Code);
            UiFocus.Settle(pos);
            Assert.Equal(2, cart.Rows.Count);
            Assert.Equal(med.Code, cart.Rows[0].Cells["Code"].Value);
            Assert.Equal(med.ArabicName, cart.Rows[0].Cells["Name"].Value);
            Assert.True(pos.EntryInputFocused);

            quick.Text = "تجري";
            UiFocus.Settle(pos);
            Assert.True(pos.SuggestionsVisible);
            Assert.Equal(1, pos.SuggestionCount);
            Assert.Equal("تجري", pos.LastSearchQueryForTests);

            quick.Text = "";
            UiFocus.Settle(pos);
            Assert.False(pos.SuggestionsVisible);

            quick.Focus();
            UiFocus.Settle(pos);
            Assert.Equal("تجري", quick.Text);
            Assert.True(pos.SuggestionsVisible);
            Assert.Equal(1, pos.SuggestionCount);
        });
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
            foreach (var nested in Flatten(child))
                yield return nested;
    }

    private static void FocusQuantity(PosControl pos)
    {
        pos.HandleShortcut(Keys.F4);
        UiFocus.Settle(pos);
        Assert.True(pos.QuantityInputFocused);
    }

    [Fact]
    public void Cashier_DoesNotSeeAvailableStock_ButAdminDoes()
    {
        Run((services, pos) =>
        {
            var med = Seed(services, stock: 7);
            pos.RefreshData();
            var all = Flatten(pos).ToList();
            var quick = all.OfType<KryptonTextBox>().First(t => t.CueHint.CueHintText == "باركود أو اسم الدواء");
            var catalog = all.OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Stock"));

            quick.Text = "تجري";
            Assert.True(catalog.Columns["Stock"]!.Visible);
            Assert.Equal("7", Convert.ToString(catalog.Rows[0].Cells["Stock"].Value));
            Assert.Equal(AppTheme.Warning, catalog.Rows[0].DefaultCellStyle.ForeColor);

            services.CurrentUser = new User { Id = services.CurrentUser!.Id, Role = UserRoles.Cashier, IsActive = true };
            quick.Text = "تجريب";
            Assert.Equal(1, pos.SuggestionCount);
            Assert.False(catalog.Columns["Stock"]!.Visible);
            Assert.True(string.IsNullOrEmpty(Convert.ToString(catalog.Rows[0].Cells["Stock"].Value)));
            Assert.Equal(Color.Empty, catalog.Rows[0].DefaultCellStyle.ForeColor);

            AddLine(pos, med, PackagingUnitNames.Base, 1);
            FocusQuantity(pos);
            pos.QuantityText = "9";
            pos.HandleShortcut(Keys.Enter);
            Reselect(pos);
            Assert.Equal(9, pos.SelectedLineQuantity);
            Assert.DoesNotContain("الرصيد", pos.StatusText);
            Assert.DoesNotContain("النقص", pos.StatusText);
        });
    }

    private static void Reselect(PosControl pos)
    {
        var cart = Flatten(pos).OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Qty"));
        cart.EndEdit();
        cart.Rows[0].Selected = true;
    }

    private static void ForbidShortages(AppServices services)
    {
        var settings = services.Settings.GetSettings();
        settings.MaxSaleShortageQuantity = 0;
        services.Settings.SaveSettings(settings, actingUserId: services.CurrentUser!.Id);
    }

    [Fact]
    public void RowNumbers_ContinueOnTheSecondCartPage_AndSkipTheEntryRow()
    {
        Run((services, pos) =>
        {
            for (var i = 0; i < 12; i++)
                AddLine(pos, Seed(services, stock: 5), PackagingUnitNames.Base, 1);

            var cart = Flatten(pos).OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Qty"));
            Assert.Equal([11, 12, null], cart.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[AppTheme.RowNumberColumn].Value));
        });
    }

    [Fact]
    public void EntryRow_StartsInTheCodeCell_AndTakesTheShortNumberOrABarcode()
    {
        Run((services, pos) =>
        {
            var meds = Enumerable.Range(0, 11).Select(_ => Seed(services, stock: 9)).ToList();
            var target = meds[^1];
            var number = target.Code!.Split('-')[^1].TrimStart('0');
            pos.RefreshData();
            pos.FocusBarcodeInput();
            var cart = Flatten(pos).OfType<KryptonDataGridView>().Single(g => g.Columns.Contains("Qty"));
            Assert.Equal("Code", cart.CurrentCell!.OwningColumn!.Name);

            pos.EntryText = number;
            Assert.True(pos.HandleShortcut(Keys.Enter));
            Assert.Equal(target.Code, cart.Rows[0].Cells["Code"].Value);
            Assert.Equal("Code", cart.CurrentCell!.OwningColumn!.Name);
            Assert.True(pos.EntryInputFocused);

            // A scanned barcode goes through the same cell.
            var scanned = meds[0];
            scanned.Barcode = "6281000000017";
            services.MedicineRegistration.RegisterOrUpdate(scanned, services.CurrentUser!.Id);
            pos.RefreshData();
            pos.FocusBarcodeInput();
            pos.EntryText = "6281000000017";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(scanned.Code, cart.Rows[1].Cells["Code"].Value);

            // Part of several codes, but no medicine has this number: nothing is added.
            pos.EntryText = "000";
            pos.HandleShortcut(Keys.Enter);
            Assert.Equal(3, cart.Rows.Count);
        });
    }

    private static Medicine Seed(AppServices services, int stock)
    {
        var admin = services.CurrentUser!;
        var med = services.MedicineRegistration.RegisterOrUpdate(new Medicine
        {
            ArabicName = "تجريبي",
            SalePriceMinor = 800,
            IsActive = true
        }, admin.Id);
        services.Medicines.AddOrAdjustBatch(
            med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            stock, 400, StockMovementTypes.PurchaseIn, null, admin.Id);
        return services.Medicines.GetById(med.Id)!;
    }

    private static void AddLine(PosControl pos, Medicine med, string unit, int factor)
    {
        var added = (bool)Invoke(pos, "AddMedicineToCart", med, unit, factor)!;
        Assert.True(added);
    }

    private static object? Invoke(PosControl pos, string name, params object?[] args)
    {
        var method = typeof(PosControl).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return method!.Invoke(pos, args);
    }

    private static void Run(Action<AppServices, PosControl> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_pos_qty_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            Form? form = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                var pos = new PosControl(services) { Dock = DockStyle.Fill };
                form = new Form { Size = new Size(1200, 800), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) };
                form.Controls.Add(pos);
                form.Show();
                body(services, pos);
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار كمية نقطة البيع.");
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
                // Temporary test database only.
            }
        }
    }
}
