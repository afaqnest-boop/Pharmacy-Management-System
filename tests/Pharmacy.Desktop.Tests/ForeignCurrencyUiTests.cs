using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Xunit;

namespace Pharmacy.Desktop.Tests;

public sealed class ForeignCurrencyUiTests
{
    private const string Sar = "ر.س";

    private static void SetSaleRate(AppServices services, decimal rate)
    {
        using var form = new SaleRatesForm(services);
        form.SetRateForTests(Sar, rate);
        form.Save();
        Assert.Equal(DialogResult.OK, form.DialogResult);
    }

    [Fact]
    public void Checkout_TakesRiyals_ShowsTheChange_AndSendsTheForeignAmount() => Run(services =>
    {
        var box = Box(services, 0, 400);
        using (var unset = new CheckoutDialog(services, 3_800_000, 0, 3_800_000, "ر.ي"))
        {
            unset.SetAccountForTests(box.Id);
            Assert.Contains("لم يحدد المدير", unset.BalanceTextForTests);
        }
        SetSaleRate(services, 400);
        using var dialog = new CheckoutDialog(services, 3_800_000, 0, 3_800_000, "ر.ي");
        dialog.SetAccountForTests(box.Id);
        Assert.Equal((400m, false), dialog.RateForTests);
        Assert.Equal(95m, dialog.PaidValueForTests);
        dialog.SetPaidForTests(100);
        Assert.Contains("الباقي للعميل", dialog.BalanceTextForTests);
        Assert.Equal((10_000L, 400m, box.Id), (dialog.ForeignTenderedMinor, dialog.ExchangeRate, dialog.FinancialAccountId));

        // Back to the base cashbox: an ordinary sale again.
        dialog.SetAccountForTests(FinancialAccountPaymentRules.SharedCashboxAccountId);
        Assert.Null(dialog.ForeignTenderedMinor);
        Assert.Equal(38_000m, dialog.PaidValueForTests);
    });

    [Fact]
    public void CustomerDebt_IsCollectedInRiyals_FromBothScreens() => Run(services =>
    {
        var box = Box(services, 0, 400);
        SetSaleRate(services, 400);
        var customer = services.CustomerAccounts.RegisterOrUpdate(new Customer { Name = "عميل آجل", OpeningDebtMinor = 6_000_000 }, services.RequireUserId());

        using var screen = new CustomerDebtCollectionControl(services);
        screen.SearchForTests("عميل آجل");
        screen.SelectMatchForTests(0);
        screen.SetAccountForTests(box.Id);
        screen.SetAmountForTests(100);
        screen.CollectForTests();
        Assert.Equal(2_000_000, screen.OutstandingMinor);
        Assert.Contains(Sar, screen.LastConfirmation);
        Assert.Equal(10_000, Reload(services, box).ForeignBalanceMinor);
        Assert.Equal(2_000_000, services.CustomerAccounts.GetAccount(customer.Id).OpeningDebt!.RemainingMinor);
    });

    [Fact]
    public void SupplierEditor_ZeroForeignAmount_SavesWithoutAForeignBalance() => Run(services =>
    {
        using var editor = new SupplierEditorForm(services);
        editor.FillForTests("مورد بلا رصيد أجنبي", 500);
        editor.FillForeignForTests(Sar, 0, 0);
        Assert.Contains("لن يُسجَّل", editor.ForeignSummaryForTests);
        editor.SaveForTests();
        var opening = Assert.Single(services.SupplierAccounts.GetAccount(editor.SavedSupplier!.Id).OpeningBalances);
        Assert.Null(opening.CurrencyCode);
    });

    [Fact]
    public void SupplierEditor_ShowsBaseValueAndTotalOfAForeignBalance() => Run(services =>
    {
        using var editor = new SupplierEditorForm(services);
        editor.FillForTests("مورد جديد", 50_000);
        editor.FillForeignForTests(Sar, 100, 500);
        Assert.Contains("50,000", editor.ForeignSummaryForTests);
        Assert.Contains("100,000", editor.ForeignSummaryForTests);
    });

    [Fact]
    public void SupplierDebt_InRiyals_IsPaidFromTheBaseCashbox_WithTheLossShown() => Run(services =>
    {
        using var editor = new SupplierEditorForm(services);
        editor.FillForTests("مورد سعودي", 0);
        editor.FillForeignForTests(Sar, 1_000, 400);
        editor.SaveForTests();
        var supplier = editor.SavedSupplier!;
        var opening = Assert.Single(services.SupplierAccounts.GetAccount(supplier.Id).OpeningBalances);

        using (var dialog = new SupplierPaymentDialog(services, supplier, opening))
        {
            dialog.SetAccountForTests(FinancialAccountPaymentRules.SharedCashboxAccountId);
            dialog.SetAmountForTests(500);
            dialog.SetRateForTests(410);
            Assert.Equal(20_500_000, dialog.PaidMinorForTests);
            Assert.Contains("خسارة فرق الصرف", dialog.ResultTextForTests);
            Assert.Contains("5,000", dialog.ResultTextForTests);
            dialog.SaveForTests();
        }

        using var account = new SupplierAccountForm(services, supplier.Id);
        Assert.Equal(1, account.OutstandingRowCount);
        Assert.Contains("500.00\u00A0" + Sar, account.SummaryText);

        using var statement = new PartyStatementPanel(services, supplier: true, supplier.Id);
        statement.SelectCurrencyForTests(Sar);
        Assert.Equal((Sar, 50_000L), (statement.Statement.CurrencyCode, statement.Statement.ClosingBalanceMinor));
    });

    [Fact]
    public void SupplierDebt_InRiyals_SuggestsTheRiyalBoxFirst() => Run(services =>
    {
        var box = Box(services, 2_000, 400);
        var supplier = services.SupplierAccounts.RegisterOrUpdate(new Supplier
        {
            Name = "مورد", ForeignOpenings = [new SupplierForeignOpening { CurrencyCode = Sar, AmountMinor = 100_000, ExchangeRate = 400 }]
        }, services.RequireUserId());
        var opening = services.SupplierAccounts.GetAccount(supplier.Id).OpeningBalances[0];
        using var dialog = new SupplierPaymentDialog(services, supplier, opening);
        Assert.Equal(box.Id, dialog.FinancialAccountId);
        Assert.Null(dialog.PaidMinorForTests);
        dialog.SaveForTests();
        Assert.Equal(100_000, Reload(services, box).ForeignBalanceMinor);
    });

    [Fact]
    public void Transfer_BetweenCurrencies_PostsBothAmounts() => Run(services =>
    {
        var box = Box(services, 1_000, 400);
        var user = services.CurrentUser!;
        using var form = new FinancialTransferForm(
            services.FinancialAccounts.List(user, includeInactive: false), box.Id, services.FinancialTransfers.GetDateBounds(), true, "ر.ي",
            user.Id, services.FinancialTransfers.Create, services.FinancialAccounts.LastRate);
        form.SelectedDestinationId = FinancialAccountPaymentRules.SharedCashboxAccountId;
        form.AmountMinor = 100_000;
        form.SetReceivedForTests(410_000);
        Assert.True(form.Submit(askConfirmation: false), form.ErrorText);
        Assert.Equal((100_000L, (long?)41_000_000L), (form.Result!.AmountMinor, form.Result.ReceivedMinor));
        Assert.Equal(0, Reload(services, box).ForeignBalanceMinor);
    });

    [Fact]
    public void ForeignBankAccount_KeepsItsKind_AndIsOfferedForBankTransfers() => Run(services =>
    {
        using var editor = FinancialAccountEditorForm.ForCreate(
            services.FinancialAccounts.List(services.CurrentUser!), "ر.ي", services.RequireUserId(), services.FinancialAccounts.Create,
            [new("دولار أمريكي", "$")], services.FinancialAccounts.LastRate);
        editor.CurrencyCode = "$";
        Assert.Equal(FinancialAccountKinds.Bank, editor.SelectedKind);

        var bank = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "بنك الدولار", Kind = FinancialAccountKinds.Bank, CurrencyCode = "$", OpeningBalanceMinor = 50_000, ExchangeRate = 1_530,
            ClientRequestId = Guid.NewGuid().ToString("D"), ActingUserId = services.RequireUserId()
        });
        var supplier = services.SupplierAccounts.RegisterOrUpdate(new Supplier
        {
            Name = "مورد", ForeignOpenings = [new SupplierForeignOpening { CurrencyCode = "$", AmountMinor = 20_000, ExchangeRate = 1_530 }]
        }, services.RequireUserId());
        using var dialog = new SupplierPaymentDialog(services, supplier, services.SupplierAccounts.GetAccount(supplier.Id).OpeningBalances[0]);
        Assert.DoesNotContain("بنك الدولار", dialog.AccountNamesForTests);
        dialog.SetMethodForTests(PaymentMethods.BankTransfer);
        dialog.SetAccountForTests(bank.Id);
        dialog.SaveForTests();
        Assert.Equal(30_000, Reload(services, bank).ForeignBalanceMinor);
    });

    [Fact]
    public void AccountsPage_ActivatesAStoppedAccount_WithTheSameButton() => Run(services =>
    {
        var user = services.RequireUserId();
        var account = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "محفظة موقوفة", Kind = FinancialAccountKinds.Wallet, ClientRequestId = Guid.NewGuid().ToString("D"), ActingUserId = user
        });
        services.FinancialAccounts.Deactivate(new FinancialAccountDeactivateRequest { Id = account.Id, ExpectedRowVersion = account.RowVersion, ActingUserId = user });
        using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-6000, 0), Size = new Size(1587, 760), ShowInTaskbar = false };
        var panel = new FinancialAccountsPanel(services) { Dock = DockStyle.Fill };
        form.Controls.Add(panel);
        form.Show();
        Assert.True(panel.ShowAccount(account.Id));
        Application.DoEvents();
        Assert.Equal(("تفعيل", true), (panel.ToggleButtonForTests.Text, panel.ToggleButtonForTests.Enabled));
        if (Environment.GetEnvironmentVariable("PHARMACY_UI_SNAPSHOTS") is { Length: > 0 } folder)
        {
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(folder, "account-stopped.png"));
        }

        panel.ToggleButtonForTests.PerformClick();
        Assert.True(services.FinancialAccounts.List(services.CurrentUser!).Single(a => a.Id == account.Id).IsActive);
        Assert.Equal(account.Id, panel.SelectedAccountIdForTests);
        Assert.Equal(("إيقاف", true), (panel.ToggleButtonForTests.Text, panel.ToggleButtonForTests.Enabled));
    });

    [Theory]
    [InlineData(560)]
    [InlineData(640)]
    [InlineData(760)]
    public void AccountsPage_SettlesAfterTheFirstForeignAccountIsAdded(int height) => Run(services =>
    {
        using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-6000, 0), Size = new Size(1587, height), ShowInTaskbar = false };
        var panel = new FinancialAccountsPanel(services) { Dock = DockStyle.Fill };
        form.Controls.Add(panel);
        form.Show();
        panel.RefreshData();
        Application.DoEvents();

        var host = panel.Controls.OfType<GridPageScrollHost>().Single();
        services.FinancialAccounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "بنك الدولار", Kind = FinancialAccountKinds.Bank, CurrencyCode = "$", OpeningBalanceMinor = 50_000, ExchangeRate = 1_530,
            ClientRequestId = Guid.NewGuid().ToString("D"), ActingUserId = services.RequireUserId()
        });
        panel.RefreshData();

        var resizes = 0;
        host.Content.SizeChanged += (_, _) =>
        {
            // Closing the window ends an endless layout, so the test fails instead of hanging.
            if (++resizes == 200)
                form.BeginInvoke(form.Close);
        };
        Application.DoEvents();

        Assert.InRange(resizes, 0, 199);
        Assert.False(host.HorizontalScroll.Visible);
    });

    [Fact]
    public void Vouchers_AreEnteredInRiyals_AndListedInTheRiyalBoxStatement() => Run(services =>
    {
        var box = Box(services, 100, 400);
        SetSaleRate(services, 405);
        using (var receipt = new CashVoucherForm(services, CashVoucherTypes.Receipt, box.Id) { SuppressDialogsForTests = true })
        {
            Assert.Equal(box.Id, receipt.FinancialAccountId);
            Assert.Equal((400m, true), receipt.RateForTests);
            receipt.SetRateForTests(410);
            receipt.SetAmountForTests(50);
            Assert.Contains("20,500", receipt.BaseValueTextForTests);
            receipt.SetDescriptionForTests("قبض بالريال");
            receipt.SaveForTests();
            Assert.True(receipt.PostedVoucher is not null, receipt.StatusMessage);
            var printed = PrintedLines.Of(Pharmacy.Desktop.Printing.CashVoucherReceiptDocument.From(receipt.PostedVoucher!), true, "ر.ي");
            Assert.Contains(printed, l => l.Contains("50.00") && l.Contains(Sar));
            Assert.Contains(printed, l => l.Contains("410"));
        }
        using (var payment = new CashVoucherForm(services, CashVoucherTypes.Payment) { SuppressDialogsForTests = true })
        {
            Assert.Equal(FinancialAccountPaymentRules.SharedCashboxAccountId, payment.FinancialAccountId);
            payment.SetAccountForTests(box.Id);
            payment.SetAmountForTests(30);
            payment.SetDescriptionForTests("صرف بالريال");
            payment.SaveForTests();
            Assert.True(payment.PostedVoucher is not null, payment.StatusMessage);
        }
        Assert.Equal(12_000, Reload(services, box).ForeignBalanceMinor);

        using var screen = new CashboxControl(services);
        screen.RefreshData();
        Assert.Null(screen.StatementCurrencyForTests);
        screen.SelectBoxForTests(box.Id);
        Assert.Equal(Sar, screen.StatementCurrencyForTests);
        Assert.Contains("120.00", screen.StatementSummaryForTests);
        screen.RefreshData();
        Assert.Equal(Sar, screen.StatementCurrencyForTests);

        services.CurrentUser = services.Users.Create("fx-ui-cashier", "1234", "كاشير", UserRoles.Cashier, actingUserId: services.RequireUserId());
        using var locked = new CashVoucherForm(services, CashVoucherTypes.Receipt, box.Id);
        Assert.Equal((405m, false), locked.RateForTests);
    });

    [Fact]
    public void VoucherForm_TakesATypedCategory_AndKeepsItsButtonOnScreen() => Run(services =>
    {
        var box = Box(services, 100, 400);
        using (var form = new CashVoucherForm(services, CashVoucherTypes.Payment, box.Id) { SuppressDialogsForTests = true })
        {
            form.Show();
            Application.DoEvents();
            var area = Screen.FromControl(form).WorkingArea;
            Assert.True(area.Contains(form.Bounds), $"{form.Bounds} / {area}");
            form.TypeCategoryForTests("ضيافة");
            form.SetAmountForTests(5);
            form.SaveForTests();
            Assert.Equal("ضيافة", form.PostedVoucher?.CategoryNameAr);
        }
        using var again = new CashVoucherForm(services, CashVoucherTypes.Payment);
        Assert.Contains("ضيافة", again.CategoryNamesForTests);
    });

    [Fact]
    public void Count_CanTargetTheRiyalBox() => Run(services =>
    {
        var box = Box(services, 1_000, 400);
        using var form = new CashCountForm(services, dayClose: false);
        form.SelectBoxForTests(box.Id);
        Assert.Contains("1,000.00", form.ExpectedTextForTests);
        Assert.Contains(Sar, form.ExpectedTextForTests);
    });

    [Fact]
    public void PurchaseInvoice_InRiyals_LabelsItsAmounts_AndConvertsThePayment() => Run(services =>
    {
        using var screen = new PurchasesControl(services);
        screen.RefreshData();
        screen.SetCurrencyForTests(Sar, 400);
        Assert.Contains(Sar, screen.UnitCostCaptionForTests);
        Assert.Contains("(ر.ي)", screen.SalePriceCaptionForTests);
        screen.SetPaidForTests(100);
        screen.SetAccountForTests(FinancialAccountPaymentRules.SharedCashboxAccountId);
        Assert.Equal(4_000_000, screen.PaidFromAccountForTests);
        screen.SetCurrencyForTests("ر.ي", 0);
        Assert.Null(screen.PaidFromAccountForTests);
        Assert.DoesNotContain("(", screen.SalePriceCaptionForTests);
    });

    [Fact]
    public void PurchaseInvoice_InRiyals_ShowsTheUnitCostInTheSaleCurrency() => Run(services =>
    {
        var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء", SalePriceMinor = 7500, DefaultPurchasePriceMinor = 5000 }, services.RequireUserId());
        using var screen = new PurchasesControl(services);
        screen.RefreshData();
        screen.SelectMedicineForTests(medicine.Id);
        screen.SetCurrencyForTests(Sar, 400);
        screen.SetUnitCostForTests(1.11m);
        Assert.Contains("444.00", screen.EntryStatusForTests);
        screen.SetCurrencyForTests(Sar, 200);
        Assert.Contains("222.00", screen.EntryStatusForTests);
    });

    private static FinancialAccount Box(AppServices services, decimal opening, decimal rate) =>
        services.FinancialAccounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "صندوق ر.س", Kind = FinancialAccountKinds.Cash, CurrencyCode = Sar, OpeningBalanceMinor = (long)(opening * 100), ExchangeRate = rate,
            ClientRequestId = Guid.NewGuid().ToString("D"), ActingUserId = services.RequireUserId()
        });

    private static FinancialAccount Reload(AppServices services, FinancialAccount account) =>
        services.FinancialAccounts.List(services.CurrentUser!).Single(a => a.Id == account.Id);

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_fxui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
                {
                    CountedCashMinor = 100_000_000, ActingUserId = services.RequireUserId(), ClientRequestId = "open"
                });
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); }
            catch (IOException) { }
        }
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
