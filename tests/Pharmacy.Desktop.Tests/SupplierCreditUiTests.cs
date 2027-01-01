using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>Keeping, using and receiving what a supplier holds for the pharmacy, on the screens.</summary>
public sealed class SupplierCreditUiTests
{
    [Fact]
    public void Return_ReceivedInPart_KeepsTheRest_AndPrintsBoth() => Run(services =>
    {
        var (supplier, purchase) = PaidInvoice(services);
        using var form = new PurchaseReturnForm(services, purchase.Id) { ConfirmForTests = _ => true, ReturnReason = "تالف" };
        form.Show();
        form.SetReturnQuantity(0, 3);
        form.SelectRefundMethod(PaymentMethods.Cash);
        Application.DoEvents();
        Assert.DoesNotContain("يبقى لك", form.PreviewText);
        form.SetReceivedForTests(10m);
        Application.DoEvents();
        Assert.Contains("يبقى لك عند المورد: 20.00", form.PreviewText);
        Assert.True(form.PreviewFits);
        Snap(form, "return-part");

        form.RequestPost();
        Assert.StartsWith("تم تسجيل المرتجع", form.StatusMessage);
        Assert.Equal(2_000, Credit(services, supplier));
        var printed = string.Join("\n", PrintedLines.Of(form.PostedReceipt!, false, "ر.ي"));
        Assert.Contains("المستلم الآن: 10.00", printed);
        Assert.Contains("الباقي لنا عند المورد: 20.00", printed);
        // Printed again later it still tells the two apart.
        var stored = Assert.Single(services.SupplierAccounts.GetReturnWorkspace(purchase.Id)!.Returns);
        Assert.Equal(1_000, stored.ReceivedNowMinor);
    });

    [Fact]
    public void Return_KeptWhole_AsksForNoAccount() => Run(services =>
    {
        var (supplier, purchase) = PaidInvoice(services);
        using var form = new PurchaseReturnForm(services, purchase.Id) { ConfirmForTests = _ => true, ReturnReason = "تالف" };
        form.Show();
        form.SetReturnQuantity(0, 3);
        form.SelectRefundMethod(PaymentMethods.SupplierCredit);
        Application.DoEvents();
        Assert.False(form.AccountSelectorEnabled);
        Assert.Contains("يبقى لك عند المورد: 30.00", form.PreviewText);
        Snap(form, "return-credit");
        form.RequestPost();
        Assert.Equal(3_000, Credit(services, supplier));
    });

    [Fact]
    public void Decision_OffersTheCredit_Unchecked_AndCountsOnlyTheRest() => Run(_ =>
    {
        using (var none = new PurchasePaymentDecisionForm(7_000, 0, 0, "مورد", "نقدي", "ر.ي"))
            Assert.False(none.OffersCredit);

        using var form = new PurchasePaymentDecisionForm(7_000, 0, 1_000, "مورد", "نقدي", "ر.ي", null, 3_000);
        form.Show();
        Application.DoEvents();
        Assert.True(form.OffersCredit);
        Assert.Equal((0L, "دفع كامل المبلغ"), (form.CreditMinor, form.FullButtonText));
        Snap(form, "decision-offer");
        form.SetCreditForTests(30m);
        Application.DoEvents();
        Assert.Equal(3_000, form.CreditMinor);
        Assert.Contains("دفع الباقي (40.00", form.FullButtonText);
        Assert.True(form.CanRecordDebt && form.CanPayPartial);
        Snap(form, "decision-used");

        using var small = new PurchasePaymentDecisionForm(2_500, 0, 0, "مورد", "نقدي", "ر.ي", null, 3_000);
        small.Show();
        small.SetCreditForTests(25m);
        Application.DoEvents();
        Assert.Equal((2_500L, "تأكيد السداد من رصيدي"), (small.CreditMinor, small.FullButtonText));
        Assert.False(small.CanRecordDebt || small.CanPayPartial);
        Snap(small, "decision-covered");

        // A corrected invoice that used the credit suggests it again.
        using var corrected = new PurchasePaymentDecisionForm(7_000, 0, 0, "مورد", "نقدي", "ر.ي", null, 5_000, 3_000);
        Assert.Equal(3_000, corrected.CreditMinor);
    });

    [Fact]
    public void Account_ShowsTheCreditApart_AndPaysOrReceivesIt() => Run(services =>
    {
        var (supplier, purchase) = PaidInvoice(services);
        var debt = Buy(services, supplier, 5, PurchasePaymentMode.SupplierDebt);
        using (var before = new SupplierAccountForm(services, supplier))
            Assert.False(before.CanReceiveCredit || before.SummaryText.Contains("لك عند المورد"));
        Keep(services, purchase, 3);

        using (var form = new SupplierAccountForm(services, supplier))
        {
            form.Show();
            Application.DoEvents();
            Assert.True(form.CanReceiveCredit);
            Assert.Contains("لك عند المورد: 30.00", form.SummaryText);
            Assert.Contains("المستحق: 50.00", form.SummaryText);
            Snap(form, "account");
            Flatten(form).OfType<PharmacyTabHost>().First().SelectPage(3);
            Application.DoEvents();
            Snap(form, "account-statement");
        }

        using (var pay = new SupplierPaymentDialog(services, services.Suppliers.GetById(supplier)!, services.Purchases.GetById(debt.Id)!))
        {
            pay.Show();
            pay.SetMethodForTests(PaymentMethods.SupplierCredit);
            Application.DoEvents();
            Assert.Null(pay.FinancialAccountId);
            Snap(pay, "pay-credit");
            pay.SetAmountForTests(20m);
            pay.SaveForTests();
        }
        Assert.Equal((1_000L, 3_000L), (Credit(services, supplier), services.Suppliers.GetById(supplier)!.BalanceMinor));

        using (var receive = new SupplierCreditReceiptForm(services, services.Suppliers.GetById(supplier)!))
        {
            receive.Show();
            Application.DoEvents();
            Snap(receive, "receive");
            receive.SetForTests(10m);
            receive.SaveForTests();
            Assert.StartsWith("SR-", receive.Saved!.ReceiptNumber);
        }
        Assert.Equal(0, Credit(services, supplier));
    });

    [Fact]
    public void Receive_IntoAnotherCurrency_AsksForTheRate() => Run(services =>
    {
        var (supplier, purchase) = PaidInvoice(services);
        Keep(services, purchase, 3);
        var box = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "صندوق ريال سعودي", Kind = FinancialAccountKinds.Cash, CurrencyCode = "ر.س",
            OpeningBalanceMinor = 10_000, ExchangeRate = 400, ClientRequestId = "box", ActingUserId = services.RequireUserId()
        });
        using var form = new SupplierCreditReceiptForm(services, services.Suppliers.GetById(supplier)!);
        form.Show();
        form.SetForTests(30m, box.Id, 10m);
        Application.DoEvents();
        Snap(form, "receive-foreign");
        form.SaveForTests();
        Assert.Equal(("ر.س", 300L), (form.Saved!.ReceivedCurrencyCode, form.Saved.ReceivedMinor));
        Assert.Equal(0, Credit(services, supplier));
    });

    [Fact]
    public void CancelQuestion_AndSuppliersList_ShowTheCredit() => Run(services =>
    {
        using (var reason = new SaleVoidReasonForm("PUR-1", "أين يذهب المبلغ المدفوع (100.00 ر.ي)؟",
                   "استلمته الآن ويعود إلى «الصندوق الرئيسي»", "يبقى رصيداً لي عند المورد"))
        {
            reason.Show();
            Application.DoEvents();
            Assert.Equal(0, reason.MoneyChoice);
            Snap(reason, "cancel-question");
        }

        var (supplier, purchase) = PaidInvoice(services);
        Keep(services, purchase, 3);
        using var host = new Form { Width = 1400, Height = 800 };
        var control = new SuppliersControl(services) { Dock = DockStyle.Fill };
        host.Controls.Add(control);
        host.Show();
        control.RefreshData();
        Application.DoEvents();
        var grid = Flatten(control).OfType<KryptonDataGridView>().First();
        var row = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells["Id"].Value, supplier));
        Assert.Contains("30.00", row.Cells["Credit"].Value?.ToString());
        Snap(host, "suppliers");
    });

    [Fact]
    public void PurchaseScreen_SavesWithTheCredit() => Run(services =>
    {
        var (supplier, purchase) = PaidInvoice(services);
        Keep(services, purchase, 3);
        var medicine = Medicine(services);
        using var host = new Form { Width = 1400, Height = 950 };
        var control = new PurchasesControl(services);
        host.Controls.Add(control);
        host.Show();
        control.RefreshData();
        control.TypeSupplierForTests(services.Suppliers.GetById(supplier)!.Name);
        Assert.True(control.TryResolveSupplierForTests(out _));
        control.SelectMedicineForTests(medicine);
        control.SetBatchForTests("N1");
        control.SetQuantitiesForTests(7, 0);
        control.SetUnitCostForTests(10m);
        control.AddDraftItemForTests();
        var saved = control.SaveForTests(PurchasePaymentMode.PayFullAmount, creditMinor: 3_000);
        Assert.Equal((7_000L, 0L), (saved.PaidAmountMinor, Credit(services, supplier)));
    });

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string Medicine(AppServices services) => services.Medicines.Save(
        new Medicine { ArabicName = "بنادول " + Guid.NewGuid().ToString("N")[..4], SalePriceMinor = 2_000, DefaultPurchasePriceMinor = 1_000 },
        services.RequireUserId()).Id;

    private static (string Supplier, Purchase Purchase) PaidInvoice(AppServices services)
    {
        var supplier = services.Suppliers.Save(new Supplier { Name = "شركة الندى للأدوية" }, services.RequireUserId()).Id;
        return (supplier, Buy(services, supplier, 10, PurchasePaymentMode.PayFullAmount));
    }

    private static Purchase Buy(AppServices services, string supplier, int quantity, PurchasePaymentMode mode) =>
        services.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier, RecordedByUserId = services.RequireUserId(), PaymentMode = mode,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = Medicine(services), BatchNumber = "B1", ExpiryDate = DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                    Quantity = quantity, UnitCostMinor = 1_000
                }
            ]
        });

    private static void Keep(AppServices services, Purchase purchase, int quantity) =>
        services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id, ActingUserId = services.RequireUserId(), ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "تالف", RefundMethod = PaymentMethods.SupplierCredit,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = services.Purchases.GetById(purchase.Id)!.Items[0].Id, Quantity = quantity }]
        });

    private static long Credit(AppServices services, string supplier) =>
        services.Suppliers.GetById(supplier)!.Credits.Sum(c => c.NativeMinor);

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    /// <summary>Pictures for a person to look at; only when a folder is named.</summary>
    private static void Snap(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is not { Length: > 0 } folder)
            return;
        Application.DoEvents();
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
        bitmap.Save(Path.Combine(folder, name + ".png"));
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_supplier_credit_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار رصيد المورد.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(dbPath + suffix); } catch (IOException) { }
    }
}
