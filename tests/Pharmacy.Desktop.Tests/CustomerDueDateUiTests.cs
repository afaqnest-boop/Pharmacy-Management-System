using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>The optional payment day of a credit sale, and the last payment in the debt ages.</summary>
public sealed class CustomerDueDateUiTests
{
    [Fact]
    public void Checkout_OffersTheDayOnlyForADebt_AndLeavesItOptional() => Run(services =>
    {
        var customer = services.Customers.Save(new Customer { Name = "أحمد" }, services.RequireUserId());
        using var dialog = new CheckoutDialog(services, 30_000, 0, 30_000, "ر.ي");
        AppTheme.PolishText(dialog);
        dialog.Show();
        Assert.False(dialog.OffersDueDateForTests);
        dialog.SearchCustomersForTests("أحمد");
        dialog.SelectCustomerMatchForTests(0);
        Assert.False(dialog.OffersDueDateForTests);
        dialog.SetPaidForTests(100);
        Application.DoEvents();
        Assert.True(dialog.OffersDueDateForTests);
        Assert.Null(dialog.DueDate);
        // The cashier sees it without scrolling.
        var row = All(dialog).OfType<KryptonCheckBox>().Single(c => c.Text.Contains("موعد السداد")).Parent!;
        Assert.True(row.Visible && row.Top >= 0 && row.Bottom <= row.Parent!.ClientSize.Height);
        Snap(dialog, "due-optional");
        var day = DateTime.Today.AddDays(15);
        dialog.SetDueDateForTests(day);
        Application.DoEvents();
        Assert.Equal(day, dialog.DueDate);
        Snap(dialog, "due-set");
        string? asked = null;
        dialog.SaleConfirmHandlerForTests = text => { asked = text; return DialogResult.No; };
        dialog.ConfirmForTests();
        Assert.Contains("موعد السداد", asked);
        dialog.SetPaidForTests(300);
        Assert.Null(dialog.DueDate);
        Assert.Equal(customer.Id, dialog.CustomerId);
    });

    [Fact]
    public void DueDay_AndLastPayment_AreShown_AndTheAlertOpensTheCustomer() => Run(services =>
    {
        var admin = services.RequireUserId();
        var medicine = services.Medicines.Save(new Medicine { ArabicName = "بنادول", SalePriceMinor = 1_000 }, admin);
        services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = services.Suppliers.Save(new Supplier { Name = "مورد" }, admin).Id, RecordedByUserId = admin,
            Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = "B-1", ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), Quantity = 90, UnitCostMinor = 500 }]
        });
        Customer Owing(string name, DateTime? due)
        {
            var customer = services.Customers.Save(new Customer { Name = name, Phone = "777000111" }, admin);
            services.Sales.CompleteSale(new SaleCheckoutRequest
            {
                CustomerId = customer.Id, CashierUserId = admin, DueDate = due, SaleDateUtcOverride = DateTime.UtcNow.AddDays(-20),
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 5, UnitPriceMinor = 1_000 }]
            });
            return customer;
        }
        var ahmed = Owing("أحمد علي", DateTime.Today);
        Owing("سالم محمد", null);
        services.CustomerAccounts.CollectOutstandingDebt(ahmed.Id, 1_000, PaymentMethods.Cash, admin, notes: null, clientRequestId: "c-1");
        var sale = services.Sales.GetSalesForCustomer(ahmed.Id).Single();
        var shownDay = DateTime.Today.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture);

        using (var account = new CustomerAccountForm(services, ahmed.Id))
        {
            account.Show();
            var grid = Grids(account).Single(g => g.Columns.Contains("Due"));
            Assert.Equal(shownDay, grid.Rows[0].Cells["Due"].Value);
            account.Close();
        }
        using (var invoice = new InvoiceDetailForm(services, sale.Id))
        {
            invoice.Show();
            Application.DoEvents();
            Assert.Contains("موعد السداد: " + shownDay, invoice.HeaderText);
            Snap(invoice, "due-invoice");
            invoice.Close();
        }
        using (var reports = new CustomerDebtReportsForm(services))
        {
            reports.Show();
            Application.DoEvents();
            var grid = Grids(reports).Single(g => g.Columns.Contains("LastPayment"));
            string Last(string name) => grid.Rows.Cast<DataGridViewRow>().Single(r => (string)r.Cells["Name"].Value! == name).Cells["LastPayment"].Value!.ToString()!;
            Assert.Contains(shownDay, Last("أحمد علي"));
            Assert.Equal("لم يسدد", Last("سالم محمد"));
            Snap(reports, "due-aging");
            reports.Close();
        }

        using var main = new MainForm(services) { Size = new Size(1300, 760) };
        main.Show();
        main.OpenNotificationForTests(new Notification { Id = "test", Type = NotificationTypes.CustomerDue, EntityId = sale.Id, IsRead = true });
        Application.DoEvents();
        Assert.IsType<CustomerDebtCollectionControl>(main.ScreenForTests);
        Assert.NotNull(AttentionFlash.LastForTests);
        Snap(main, "due-alert");
        main.Close();
    });

    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));
    private static IEnumerable<KryptonDataGridView> Grids(Control root) => All(root).OfType<KryptonDataGridView>();

    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static void Run(Action<AppServices> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pharmacy_due_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(path);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex) { failure = ex; }
            finally { services?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)));
        Assert.True(failure is null, failure?.ToString());
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(path + suffix); }
            catch (IOException) { }
        }
    }
}
