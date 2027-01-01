using System.Reflection;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Demo;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>Lists show several rows without scrolling, and Enter and Esc mean the same thing in every window.</summary>
public sealed class ListSpaceAndDialogKeysUiTests
{
    [Fact]
    public void PartyAndCashboxLists_ShowSeveralRowsBeforeScrolling()
    {
        RunWithServices(demo: true, services =>
        {
            using var main = new MainForm(services) { StartPosition = FormStartPosition.Manual, Location = new Point(-2600, 0), Size = new Size(1366, 768) };
            main.Show();
            foreach (var key in new[] { AppNavKeys.Customers, AppNavKeys.Suppliers, AppNavKeys.Cashbox })
            {
                main.NavigateTo(key);
                for (var i = 0; i < 4; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(40);
                }
                var page = Flatten(main.ScreenForTests!).OfType<GridPageScrollHost>().First();
                var grid = page.TrackedGrids[0];
                var bottom = page.RectangleToScreen(page.ClientRectangle).Bottom;
                var shown = Enumerable.Range(0, grid.Rows.Count)
                    .Count(i => grid.RectangleToScreen(grid.GetRowDisplayRectangle(i, false)) is { Height: > 0 } row && row.Bottom <= bottom);
                Assert.True(shown >= 4, $"{key}: {shown}");
                // Nothing is saved by hiding a line of buttons or the dates.
                foreach (var control in Flatten(page).Where(c => c.Visible && c is KryptonButton or WesternDateField or KryptonComboBox))
                    for (var inner = control; inner.Parent is { } parent && inner != page.Content; inner = parent)
                        Assert.True(parent.ClientRectangle.Contains(inner.Bounds), $"{key}: {control.Text} {inner.Bounds} / {parent.ClientRectangle}");
                foreach (var label in Flatten(page).OfType<Label>().Where(l => l.Visible && !l.AutoSize && l.Text.Length > 1 && l.Dock != DockStyle.Top))
                    Assert.True(TextRenderer.MeasureText(label.Text, label.Font).Width <= label.Width, $"{key}: {label.Text}");
            }
        });
    }

    [Fact]
    public void CashWindows_HaveACancelButton_ThatEscPresses()
    {
        RunWithServices(demo: false, services =>
        {
            foreach (var create in new Func<Form>[]
                     {
                         () => new CashVoucherForm(services, CashVoucherTypes.Receipt), () => new CashVoucherForm(services, CashVoucherTypes.Payment),
                         () => new CashVoucherReverseForm(services), () => new CashCountForm(services, dayClose: false),
                         () => new CashCountForm(services, dayClose: true), () => new CashboxOpeningWizard(services)
                     })
            {
                using var form = create();
                ShowOff(form);
                var cancel = Assert.IsType<KryptonButton>(form.CancelButton);
                Assert.Equal("إلغاء", PopupStyle.Plain(cancel.Text));
                var others = cancel.Parent!.Controls.OfType<KryptonButton>().Where(b => b != cancel && b.Visible).ToList();
                Assert.All(others, b => Assert.False(b.Bounds.IntersectsWith(cancel.Bounds), form.Text));
                Assert.True(cancel.Parent.ClientRectangle.Contains(cancel.Bounds), form.Text);
                Press(form, Keys.Escape);
                Assert.Equal(DialogResult.Cancel, form.DialogResult);
            }
        });
    }

    [Fact]
    public void CashCount_EnterSavesOnce_AndNeverClosesTheDay()
    {
        RunWithServices(demo: false, services =>
        {
            services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
            {
                CountedCashMinor = 100_000, ActingUserId = services.RequireUserId(), ClientRequestId = Guid.NewGuid().ToString("D")
            });
            using var count = new CashCountForm(services, dayClose: false);
            ShowOff(count);
            // Typed but not left yet, exactly as when Enter follows the number.
            var notes = (KryptonNumericUpDown)Field(count, "_n1000");
            notes.NumericUpDown.Controls.OfType<TextBox>().Single().Text = "1";
            typeof(UpDownBase).GetProperty("UserEdit", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(notes.NumericUpDown, true);
            Press(count, Keys.Enter);
            Assert.Equal(100_000, count.LastCount!.CountedMinor);
            var first = count.LastCount.Id;
            Press(count, Keys.Enter);
            Assert.Equal(first, count.LastCount.Id);

            using var close = new CashCountForm(services, dayClose: true);
            ShowOff(close);
            Press(close, Keys.Enter);
            Assert.Null(close.LastCount);
        });
    }

    [Fact]
    public void Medicine_EnterSavesFromAPriceField()
    {
        RunWithServices(demo: false, services =>
        {
            using var form = new MedicineEditorForm(services);
            ShowOff(form);
            var name = (KryptonTextBox)Field(form, "_txtArabicName");
            // A code scanned into the name must not become a medicine.
            name.Text = "628100000001";
            form.ActiveControl = name;
            Press(form, Keys.Enter);
            Assert.Null(form.SavedMedicine);

            name.Text = "دواء بالمفتاح";
            var price = (KryptonNumericUpDown)Field(form, "_numSalePrice");
            price.Value = 5;
            form.ActiveControl = price;
            Press(form, Keys.Enter);
            Assert.Equal("دواء بالمفتاح", form.SavedMedicine?.ArabicName);
        });
    }

    [Fact]
    public void Viewers_CloseOnEsc_AndFieldWindowsSaveOnEnter()
    {
        RunWithServices(demo: false, services =>
        {
            using (var log = new StockWriteOffLogForm(services))
            {
                ShowOff(log);
                Press(log, Keys.Escape);
                Assert.False(log.Visible);
            }
            var saved = 0;
            using var fields = new FieldsForm("تجربة", "حفظ", () => saved++);
            fields.AddText("الاسم");
            ShowOff(fields);
            Press(fields, Keys.Enter);
            Assert.Equal(1, saved);
        });
    }

    [Fact]
    public void BoundColumns_ShowSpacesInsteadOfUnderscores()
    {
        RunSta(() =>
        {
            using var host = new Form();
            var grid = new KryptonDataGridView();
            AppTheme.StyleDataGrid(grid);
            host.Controls.Add(grid);
            ShowOff(host);
            grid.DataSource = new[] { new { رمز_الحساب = "1", الرصيد_الحالي = "2" } }.ToList();
            Assert.Equal(["رمز الحساب", "الرصيد الحالي"], grid.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText));
            Assert.NotNull(grid.Columns["رمز_الحساب"]);
        });
    }

    private static object Field(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Press(Form form, Keys key)
    {
        form.GetType().GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [key]);
        Application.DoEvents();
    }

    private static void ShowOff(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-2600, 0);
        form.Show();
        Application.DoEvents();
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Assert.True(failure is null, failure?.ToString());
    }

    private static void RunWithServices(bool demo, Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_dialog_keys_{Guid.NewGuid():N}.db");
        RunSta(() =>
        {
            if (demo)
                DemoSeedService.Run(dbPath);
            using var services = new AppServices(dbPath);
            services.CurrentUser = services.Users.Authenticate("admin", "1234");
            body(services);
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
        if (Directory.Exists(dbPath + ".backups"))
            Directory.Delete(dbPath + ".backups", recursive: true);
    }
}
