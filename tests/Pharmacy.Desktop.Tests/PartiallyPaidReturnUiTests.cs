using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class PartiallyPaidReturnUiTests
{
    [Fact]
    public void InvoiceDetails_OfferTheInvoiceReturn_OnlyForPartiallyPaidInvoices_AndOnlyToAdmins()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء المسار", "PP-ROUTE");
            var customer = services.Customers.Save(new Customer { Name = "زبون المسار" }, admin.Id);
            var partial = Sell(services, admin, med, customer, 2, paid: 4_000);
            var paid = Sell(services, admin, med, customer, 2, paid: 10_000);
            var unpaid = Sell(services, admin, med, customer, 2, paid: 0);

            using (var detail = new InvoiceDetailForm(services, partial.Id))
            {
                Assert.True(detail.ReturnActionVisible);
                Assert.Contains("«مرتجع الفاتورة»", detail.StatusNoticeText);
                Assert.Contains("لا يمكن إلغاء فاتورة مدفوعة جزئياً", detail.StatusNoticeText);
            }
            using (var detail = new InvoiceDetailForm(services, paid.Id))
                Assert.False(detail.ReturnActionVisible);
            using (var detail = new InvoiceDetailForm(services, unpaid.Id))
                Assert.False(detail.ReturnActionVisible);

            services.CurrentUser = services.Users.Create("cashier_pp", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            using (var detail = new InvoiceDetailForm(services, partial.Id))
                Assert.False(detail.ReturnActionVisible);
        });
    }

    [Fact]
    public void InvoiceReturn_OfPartOfAPartiallyPaidInvoice_CoversPartOfTheDebt_WithoutRefund()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء جزء الدين", "PP-PART");
            var customer = services.Customers.Save(new Customer { Name = "زبون جزء الدين" }, admin.Id);
            var sale = Sell(services, admin, med, customer, 2, paid: 4_000);
            var cur = services.CurrentSettings.CurrencySymbol;

            using var detail = new InvoiceDetailForm(services, sale.Id);
            string? header = null;
            detail.ReturnFormHandlerForTests = form =>
            {
                header = form.HeaderText;
                form.ConfirmForTests = _ => true;
                form.ReturnReason = "إرجاع حبة";
                form.SetQuantities(sale.Items[0].Id, 1, 0);
                Assert.Equal(5_000, form.PreviewDebtMinor);
                Assert.Equal(0, form.PreviewRefundMinor);
                Assert.False(form.RefundMethodRequired);
                form.RequestPost();
                return form.DialogResult;
            };
            detail.OpenInvoiceReturn();

            Assert.Contains($"الدين المتبقي: {Money.Format(6_000, cur)}", header);
            Assert.Contains($"أقصى مبلغ قابل للرد: {Money.Format(4_000, cur)}", header);
            Assert.True(detail.Changed);
            Assert.Equal(1, detail.PostedReturnCount);
            Assert.Equal(5_000, detail.PostedReturn(0)!.DebtCancelledMinor);
            Assert.Equal(0, detail.PostedReturn(0)!.RefundMinor);
            Assert.Contains($"المتبقي: {Money.Format(1_000, cur)}", detail.HeaderText);
            Assert.Contains("مدفوعة جزئياً", detail.HeaderText);
            Assert.Equal(1_000, services.Customers.GetById(customer.Id)!.BalanceMinor);
            Assert.True(detail.ReturnActionVisible);
        });
    }

    [Fact]
    public void InvoiceReturn_OfTheWholeInvoice_ClearsTheDebt_AndRefundsTheExcessOnlyWithAMethod()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء كامل الدين", "PP-FULL");
            var customer = services.Customers.Save(new Customer { Name = "زبون كامل الدين" }, admin.Id);
            var sale = Sell(services, admin, med, customer, 2, paid: 4_000);

            using var form = Open(services, sale.Id);
            form.SetQuantities(sale.Items[0].Id, 2, 0);
            Assert.Equal(10_000, form.PreviewMerchandiseMinor);
            Assert.Equal(6_000, form.PreviewDebtMinor);
            Assert.Equal(4_000, form.PreviewRefundMinor);
            Assert.True(form.RefundMethodRequired);

            form.RequestPost();
            Assert.Null(form.PostedReturnNumber);
            Assert.Contains(SaleReturnRules.RefundMethodRequiredMessage, form.StatusMessage);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);

            form.SelectRefundMethod(PaymentMethods.Cash);
            form.RequestPost();
            Assert.StartsWith("RET-", form.PostedReturnNumber);
            var saved = Assert.Single(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
            Assert.Equal(6_000, saved.DebtCancelledMinor);
            Assert.Equal(4_000, saved.RefundMinor);
            Assert.Equal(PaymentMethods.Cash, saved.RefundMethod);
            Assert.Equal(0, services.Customers.GetById(customer.Id)!.BalanceMinor);
            var fresh = services.SalesCheckout.GetById(sale.Id)!;
            Assert.Equal(SalePaymentStatuses.Paid, fresh.PaymentStatus);
            Assert.Equal(0, fresh.CollectibleRemainingMinor);
        });
    }

    [Fact]
    public void InvoiceReturn_RejectsARefundAboveWhatWasCollected()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء حد الرد", "PP-LIMIT");
            var credit = Medicine(services, admin, "دواء خصم الدين", "PP-CREDIT", price: 6_000);
            var customer = services.Customers.Save(new Customer { Name = "زبون حد الرد" }, admin.Id);
            var sale = Sell(services, admin, med, customer, 2, paid: 4_000);
            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 6_000,
                Items = [new SaleCheckoutItemRequest { MedicineId = credit.Id, Quantity = 1, UnitPriceMinor = 6_000 }]
            });
            services.SalesCheckout.PostQuickSaleReturn(new QuickSaleReturnRequest
            {
                ActingUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Reason = "خصم من الدين",
                ApplyDebtCancellation = true,
                CustomerId = customer.Id,
                Lines = [new QuickSaleReturnMedicineRequest { MedicineId = credit.Id, ResellableQuantity = 1 }]
            });
            Assert.Equal(0, services.Customers.GetById(customer.Id)!.BalanceMinor);

            using var form = Open(services, sale.Id);
            form.SelectRefundMethod(PaymentMethods.Cash);
            form.SetQuantities(sale.Items[0].Id, 1, 0);
            Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, form.PreviewError);

            form.RequestPost();
            Assert.Null(form.PostedReturnNumber);
            Assert.Contains(SaleReturnRules.RefundExceedsCollectedMessage, form.StatusMessage);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
            Assert.Equal(0, services.Customers.GetById(customer.Id)!.BalanceMinor);
        });
    }

    [Fact]
    public void QuickReturn_RoutesAPartiallyPaidInvoiceToTheInvoiceReturn()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء التحويل", "PP-SWITCH");
            var customer = services.Customers.Save(new Customer { Name = "زبون التحويل" }, admin.Id);
            var sale = Sell(services, admin, med, customer, 2, paid: 4_000);

            using var control = new QuickSaleReturnControl(services);
            using var host = Show(control);
            control.LoadInvoice(sale.InvoiceNumber);

            Assert.Equal(0, control.LineCount);
            Assert.True(control.InvoiceReturnVisible);
            Assert.False(control.VoidInvoiceVisible);
            Assert.Contains("مدفوعة جزئياً", control.StatusMessage);
            Assert.Contains("«مرتجع الفاتورة»", control.StatusMessage);

            control.InvoiceReturnHandlerForTests = form =>
            {
                form.ConfirmForTests = _ => true;
                form.ReturnReason = "من المرتجع السريع";
                form.SetQuantities(sale.Items[0].Id, 1, 0);
                form.RequestPost();
                return form.DialogResult;
            };
            control.OpenInvoiceReturn();

            Assert.False(control.InvoiceReturnVisible);
            Assert.Contains("تم تسجيل مرتجع الفاتورة RET-", control.StatusMessage);
            Assert.Equal(1_000, services.Customers.GetById(customer.Id)!.BalanceMinor);
        });
    }

    [Fact]
    public void QuickReturn_LoadedByInvoiceNumber_IsBoundToThatInvoice_AndSaysSoOnScreenAndReceipt()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء الربط", "PP-BIND", price: 500);
            var older = Sell(services, admin, med, customer: null, 2, paid: 1_000, price: 500);
            var newer = Sell(services, admin, med, customer: null, 3, paid: 1_500, price: 500);

            using (var control = new QuickSaleReturnControl(services))
            using (Show(control))
            {
                control.LoadInvoice(newer.InvoiceNumber);
                Assert.Equal(1, control.LineCount);
                Assert.Equal(3, control.Remaining(med.Id));
                Assert.Contains($"من الفاتورة المحددة فقط: {newer.InvoiceNumber}", control.AllocationNoticeText);
                Assert.DoesNotContain("تلقائياً", control.AllocationNoticeText);

                control.SetQuantities(med.Id, 4, 0);
                Assert.Equal(QuickSaleReturnRules.ExceedsInvoiceRemainingMessage, control.PreviewError);

                control.SetQuantities(med.Id, 3, 0);
                control.SelectRefundMethod(PaymentMethods.Cash);
                Assert.Equal(1_500, control.PreviewMerchandiseMinor);
                Assert.Null(control.PreviewError);
                control.ReturnReason = "مرتجع فاتورة محددة";
                string? confirmation = null;
                control.ConfirmForTests = text =>
                {
                    confirmation = text;
                    return true;
                };
                control.RequestPost();

                Assert.StartsWith("QRET-", control.PostedReturnNumber);
                Assert.Contains($"من الفاتورة المحددة فقط: {newer.InvoiceNumber}", confirmation);
                var lines = ReturnReceiptLayout.Lines(control.PostedReceipt!, thermal: true, "ر.ي");
                Assert.Contains($"فاتورة أصلية: {newer.InvoiceNumber}", lines);
                Assert.Contains(lines, line => line.Contains($"من الفاتورة المحددة فقط: {newer.InvoiceNumber}"));
                Assert.DoesNotContain(lines, line => line.Contains(older.InvoiceNumber));
            }

            var workspace = services.SalesCheckout.GetSaleReturnWorkspace(newer.Id)!;
            Assert.Equal(0, workspace.Lines.Single().RemainingQuantity);
            Assert.Equal(2, services.SalesCheckout.GetSaleReturnWorkspace(older.Id)!.Lines.Single().RemainingQuantity);

            using (var control = new QuickSaleReturnControl(services))
            using (Show(control))
            {
                control.Search("PP-BIND");
                Assert.Equal(1, control.LineCount);
                Assert.Contains("تُوزَّع تلقائياً على أقدم المبيعات المدفوعة بالكامل", control.AllocationNoticeText);
                control.SetQuantities(med.Id, 1, 0);
                Assert.Contains($"وُزّع تلقائياً على أقدم المبيعات المدفوعة بالكامل: {older.InvoiceNumber}", control.AllocationNoticeText);
            }
        });
    }

    private static SaleReturnForm Open(AppServices services, string saleId) =>
        new(services, saleId)
        {
            ConfirmForTests = _ => true,
            ReturnReason = "مرتجع زبون"
        };

    private static Medicine Medicine(AppServices services, User admin, string name, string barcode, long price = 5_000)
    {
        var medicine = services.MedicineRegistration.RegisterOrUpdate(new Medicine
        {
            ArabicName = name,
            Barcode = barcode,
            SalePriceMinor = price,
            IsActive = true
        }, admin.Id);
        services.Medicines.AddOrAdjustBatch(
            medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
            20, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
        return medicine;
    }

    private static Sale Sell(AppServices services, User admin, Medicine medicine, Customer? customer, int quantity, long paid, long price = 5_000) =>
        services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer?.Id,
            PaidAmountMinor = paid,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = quantity, UnitPriceMinor = price }]
        });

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

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_partial_return_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار واجهة مرتجع الفاتورة المدفوعة جزئياً.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(dbPath + suffix))
                    File.Delete(dbPath + suffix);
            }
            catch
            {
                // The assertions do not depend on deleting the temporary file.
            }
        }
    }
}
