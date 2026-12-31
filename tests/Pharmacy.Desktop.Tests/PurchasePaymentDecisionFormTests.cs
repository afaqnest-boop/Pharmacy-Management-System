using Pharmacy.Desktop.Forms;

namespace Pharmacy.Desktop.Tests;

public sealed class PurchasePaymentDecisionFormTests
{
    [Fact]
    public void Options_FollowSupplierAndAmounts()
    {
        RunSta(() =>
        {
            using (var withSupplier = new PurchasePaymentDecisionForm(2000, 0, 500, "مورد", "نقدي", "ر.ي"))
            {
                Assert.True(withSupplier.CanPayFull);
                Assert.True(withSupplier.CanRecordDebt);
                Assert.True(withSupplier.CanPayPartial);
                Assert.Null(withSupplier.SelectedMode);
                Assert.Null(withSupplier.DueDate);
                withSupplier.SetDueDateForTests(DateTime.Today.AddDays(7));
                Assert.Equal(DateTime.Today.AddDays(7), withSupplier.DueDate);
            }

            using (var noSupplier = new PurchasePaymentDecisionForm(2000, 0, 500, null, "نقدي", "ر.ي"))
            {
                Assert.True(noSupplier.CanPayFull);
                Assert.False(noSupplier.CanRecordDebt);
                Assert.False(noSupplier.CanPayPartial);
            }

            using (var noManualAmount = new PurchasePaymentDecisionForm(2000, 0, 0, "مورد", "نقدي", "ر.ي"))
                Assert.False(noManualAmount.CanPayPartial);

            using (var zeroNet = new PurchasePaymentDecisionForm(2000, 2000, 0, "مورد", "نقدي", "ر.ي"))
            {
                Assert.True(zeroNet.CanPayFull);
                Assert.False(zeroNet.CanRecordDebt);
                Assert.False(zeroNet.CanPayPartial);
            }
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار نافذة السداد.");
        Assert.True(failure is null, failure?.ToString());
    }
}
