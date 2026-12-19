using System.Reflection;
using Krypton.Toolkit;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class MedicineEditorFormTests
{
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
