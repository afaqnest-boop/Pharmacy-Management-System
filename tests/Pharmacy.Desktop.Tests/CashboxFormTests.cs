using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class CashboxFormTests
{
    [Fact]
    public void VoucherReceiptLayout_UsesArabicTitles()
    {
        var document = new CashVoucherReceiptDocument
        {
            VoucherNumber = "RCV-1",
            VoucherType = CashVoucherTypes.Receipt,
            VoucherDateUtc = "2026-12-18T12:00:00Z",
            AmountMinor = 1500,
            PaymentMethod = PaymentMethods.Cash,
            CategoryNameAr = "حقن",
            Description = "خدمة",
            ResponsibleName = "مدير"
        };
        var lines = CashVoucherReceiptLayout.Lines(document, true, "ر.ي");
        Assert.Contains("سند قبض", lines);
        Assert.Contains(lines, l => l.Contains("RCV-1"));
        Assert.Contains(lines, l => l.Contains("حقن"));
    }

    [Fact]
    public void ReceiptForm_SavesForCashier_PaymentForm_DeniesCashier()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
            {
                CountedCashMinor = 5_000,
                ActingUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D")
            });

            using var receipt = new CashVoucherForm(services, CashVoucherTypes.Receipt);
            Assert.Equal(RightToLeft.Yes, receipt.RightToLeft);
            receipt.SetAmountForTests(10m);
            receipt.SetDescriptionForTests("حقن تجريبي");
            receipt.SaveForTests();
            Assert.NotNull(receipt.PostedVoucher);

            var cashier = services.Users.Create("cashier-ui-cash", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            services.CurrentUser = cashier;
            using var payment = new CashVoucherForm(services, CashVoucherTypes.Payment) { SuppressDialogsForTests = true };
            payment.SetAmountForTests(5);
            payment.SetDescriptionForTests("محاولة صرف");
            payment.SaveForTests();
            Assert.Null(payment.PostedVoucher);
            Assert.Contains("ليست لديك صلاحية", payment.StatusMessage);

            using var count = new CashCountForm(services, dayClose: false);
            count.SetCountedForTests(51);
            count.SaveForTests();
            Assert.NotNull(count.LastCount);
            Assert.Equal(6_000, count.LastCount!.ExpectedMinor);

            using var cashbox = new CashboxControl(services);
            cashbox.RefreshData();
            using var wizard = new CashboxOpeningWizard(services);
            Assert.Equal("تهيئة الصندوق", wizard.Text);
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_cashbox_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار الصندوق.");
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
