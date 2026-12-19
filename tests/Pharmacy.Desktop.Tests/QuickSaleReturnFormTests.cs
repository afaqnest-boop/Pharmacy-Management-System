using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class QuickSaleReturnFormTests
{
    [Fact]
    public void Administrator_SearchesByBarcode_PostsCalculatedRefund_AndKeepsPriceReadOnly()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء سريع",
                Barcode = "998877",
                SalePriceMinor = 500,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 2, UnitPriceMinor = 500 }]
            });

            using var pos = new PosControl(services);
            Assert.DoesNotContain(pos.Controls.OfType<Control>().SelectMany(Flatten), control => control.Text == "مرتجع سريع للعميل");
            Assert.Contains(pos.Controls.OfType<Control>().SelectMany(Flatten), control => control.Text == "سجل المبيعات");

            using var main = new MainForm(services)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                WindowState = FormWindowState.Normal,
                Size = new Size(1280, 800)
            };
            main.Show();
            Application.DoEvents();
            main.ToggleNavSectionForTests("التشغيل اليومي");
            Application.DoEvents();
            var posNav = NavItem(main, "nav_pos");
            var returnNav = NavItem(main, "nav_quick-return");
            Assert.True(returnNav.Visible);
            Assert.Equal("مرتجع سريع", returnNav.Label);
            Assert.True(returnNav.Top > posNav.Top);
            main.NavigateTo(AppNavKeys.QuickReturn);
            Application.DoEvents();
            var form = main.Controls.OfType<Control>().SelectMany(Flatten).OfType<QuickSaleReturnControl>().Single();
            Assert.True(form.Visible);
            Assert.True(form.PriceColumnReadOnly);
            Assert.Contains("قيمة المرتجع", form.PreviewText);
            Assert.Contains("المبلغ المخصوم من الدين", form.PreviewText);
            Assert.Contains("المبلغ النقدي المسترد", form.PreviewText);
            Assert.Contains("الدين المتبقي", form.PreviewText);
            Assert.Contains(form.Controls.OfType<Control>().SelectMany(Flatten), control => control.Text.Contains("خصم قيمة المرتجع من ديون العميل"));
            Assert.False(form.ApplyDebtCancellation);
            Assert.DoesNotContain("إلغاء الدين", form.PreviewText);
            Assert.True(form.PreviewLabelHeight >= form.PreviewPreferredHeight);
            Assert.True(form.LinesGridHeight >= 140);
            var debtCaption = form.Controls.OfType<Control>().SelectMany(Flatten)
                .OfType<Label>()
                .First(label => label.Text.Contains("خصم قيمة المرتجع من ديون العميل"));
            Assert.True(debtCaption.Width >= TextRenderer.MeasureText(
                debtCaption.Text.Replace("\u200F", "", StringComparison.Ordinal), debtCaption.Font).Width);
            form.Search("998877");
            Assert.Equal(1, form.LineCount);
            Assert.Equal(2, form.Remaining(medicine.Id));
            form.SetQuantities(medicine.Id, 2, 0);
            form.SelectRefundMethod(PaymentMethods.Cash);
            Assert.Equal(1000, form.PreviewMerchandiseMinor);
            Assert.Equal(0, form.PreviewDebtMinor);
            Assert.Equal(1000, form.PreviewRefundMinor);
            Assert.Equal(0, form.PreviewRemainingDebtMinor);
            form.ReturnReason = "إرجاع بدون فاتورة";
            form.ConfirmForTests = _ => true;
            form.RequestPost();

            Assert.StartsWith("QRET-", form.PostedReturnNumber);
            Assert.NotNull(form.PostedReceipt);
            var lines = ReturnReceiptLayout.Lines(form.PostedReceipt!, thermal: true, "ر.ي");
            Assert.Contains("سند مرتجع سريع", lines);
            Assert.Contains(lines, line => line.Contains("بدون فاتورة"));
            Assert.Contains(lines, line => line.Contains("المبلغ النقدي المسترد:"));
            Assert.DoesNotContain(lines, line => line.Contains("إلغاء الدين"));
        });
    }

    [Fact]
    public void Administrator_SearchesCustomersByName_InsteadOfBrowsingTheFullList()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var match = services.Customers.Save(new Customer { Name = "أحمد الزبون", Phone = "777111" }, admin.Id);
            services.Customers.Save(new Customer { Name = "عميل آخر", Phone = "777222" }, admin.Id);

            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            form.ApplyDebtCancellation = true;
            form.SearchCustomers("");
            Assert.Equal(0, form.CustomerMatchCount);
            form.SearchCustomers("أحمد");
            Assert.Equal(1, form.CustomerMatchCount);
            Assert.True(form.LinesGridHeight >= 140);
            form.SelectCustomer(match.Id);
            Assert.Equal(match.Id, form.SelectedCustomerId);
            Assert.Equal("أحمد الزبون", form.SelectedCustomerName);
            Assert.Equal(0, form.CustomerMatchCount);
            form.SearchCustomers("777222");
            Assert.Equal(1, form.CustomerMatchCount);
            Assert.Null(form.SelectedCustomerId);
        });
    }

    [Fact]
    public void Cashier_CanPreview_ButCannotPost()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var cashier = services.Users.Create("cashier-quick-ui", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            var medicine = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء العرض",
                Barcode = "112233",
                SalePriceMinor = 700,
                IsActive = true
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                5, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 700,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 700 }]
            });

            services.CurrentUser = cashier;
            using var form = new QuickSaleReturnControl(services);
            using var host = Show(form);
            Assert.False(form.CanPost);
            Assert.False(form.PostButtonEnabled);
            form.Search("دواء العرض");
            Assert.True(form.ResultCount >= 1);
            form.ConfirmForTests = _ => true;
            form.RequestPost();
            Assert.Null(form.PostedReturnNumber);
            Assert.Contains("صلاحية", form.StatusMessage);
        });
    }

    private static Form Show(Control content)
    {
        var host = new Form
        {
            Size = new Size(1200, 860),
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-2000, -2000)
        };
        content.Dock = DockStyle.Fill;
        host.Controls.Add(content);
        host.Show();
        Application.DoEvents();
        return host;
    }

    private static SidebarNavItem NavItem(Control root, string name) =>
        root.Controls.OfType<Control>().SelectMany(Flatten).OfType<SidebarNavItem>().First(item => item.Name == name);

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_quick_return_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار المرتجع السريع.");
        Assert.True(failure is null, failure?.ToString());
        TryDelete(dbPath);
    }

    private static void TryDelete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var file = path + suffix;
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch
            {
            }
        }
    }
}
