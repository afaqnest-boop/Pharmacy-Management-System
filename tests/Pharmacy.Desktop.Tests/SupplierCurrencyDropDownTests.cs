using System.Runtime.InteropServices;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class SupplierCurrencyDropDownTests
{
    [Fact]
    public void PickingACurrencyFromTheOpenList_DoesNotCrash_AndShowsItsFields()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_supplier_currency_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                var settings = services.Settings.GetSettings();
                settings.CustomCurrencies = [new CurrencyOption("ريال سعودي", "ر.س")];
                services.Settings.SaveSettings(settings, enqueueSync: false, actingUserId: services.CurrentUser!.Id);
                using var form = new SupplierEditorForm(services) { StartPosition = FormStartPosition.Manual, Location = new Point(-2400, 0) };
                form.Show();
                Application.DoEvents();
                var combo = Flatten(form).OfType<ComboBox>().First(c => c.Items.Count > 1 && c.Items[0]?.ToString() == "بدون");
                for (var pass = 0; pass < 6; pass++)
                {
                    var index = pass % 2 == 0 ? 1 : 0;
                    combo.DroppedDown = true;
                    Application.DoEvents();
                    var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
                    Assert.True(GetComboBoxInfo(combo.Handle, ref info));
                    var point = (IntPtr)(((combo.ItemHeight * index + 6) << 16) | 20);
                    SendMessage(info.List, 0x0200, IntPtr.Zero, point);
                    SendMessage(info.List, 0x0201, (IntPtr)1, point);
                    SendMessage(info.List, 0x0202, IntPtr.Zero, point);
                    Application.DoEvents();
                    Assert.Equal(index, combo.SelectedIndex);
                    Assert.Equal(index == 1, Flatten(form).OfType<Krypton.Toolkit.KryptonNumericUpDown>().Count(n => n.Visible) == 3);
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)));
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); } catch { /* best-effort */ }
        }
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
            foreach (var nested in Flatten(child))
                yield return nested;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    {
        public int Size;
        public int ItemLeft, ItemTop, ItemRight, ItemBottom, ButtonLeft, ButtonTop, ButtonRight, ButtonBottom, ButtonState;
        public IntPtr Combo, Item, List;
    }

    [DllImport("user32.dll")]
    private static extern bool GetComboBoxInfo(IntPtr combo, ref ComboInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
