using System.Reflection;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class SalesControlsUiTests
{
    [Fact]
    public void Pos_WarnsWhenANearExpiryItemIsAdded_AndHighlightsTheLine()
    {
        RunPos((services, pos) =>
        {
            var fresh = Seed(services, "دواء سليم", DateTime.Today.AddYears(1));
            var near = Seed(services, "دواء قريب", DateTime.Today.AddDays(20));

            AddLine(pos, fresh);
            Assert.False(pos.StatusIsWarning);
            Assert.Equal(0, pos.NearExpiryLineCount);

            AddLine(pos, near);
            Assert.True(pos.StatusIsWarning);
            Assert.Contains("تنبيه صلاحية", pos.StatusText);
            Assert.Contains("«دواء قريب»", pos.StatusText);
            Assert.Equal(1, pos.NearExpiryLineCount);
        });
    }

    [Fact]
    public void Pos_NearExpiryWindow_FollowsTheSetting()
    {
        RunPos((services, pos) =>
        {
            var settings = services.Settings.GetSettings();
            settings.ExpiryAlertDays = 10;
            services.Settings.SaveSettings(settings, enqueueSync: false, actingUserId: services.RequireUserId());
            services.RefreshSettings();

            AddLine(pos, Seed(services, "دواء بعد شهر", DateTime.Today.AddDays(20)));
            Assert.False(pos.StatusIsWarning);
            Assert.Equal(0, pos.NearExpiryLineCount);
        });
    }

    [Fact]
    public void DiscountApproval_AcceptsOnlyAManagersPassword()
    {
        RunPos((services, _) =>
        {
            var admin = services.CurrentUser!;
            services.Users.Create("till", "Password123", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            services.Users.Create("assistant", "Password123", "مساعد", UserRoles.AssistantManager, actingUserId: admin.Id);
            using var form = new DiscountApprovalForm(services, "الحد 15%", "الخصم 20%");

            form.FillForTests("assistant", "wrong");
            Assert.False(form.Submit(ask: false));
            Assert.Contains("غير صحيحة", form.ErrorText);
            form.FillForTests("till", "Password123");
            Assert.False(form.Submit(ask: false));
            Assert.Null(form.ApproverId);

            form.FillForTests("assistant", "Password123");
            Assert.True(form.Submit(ask: false));
            Assert.NotNull(form.ApproverId);
            Assert.Equal(admin.Id, services.CurrentUser!.Id);
        });
    }

    [Fact]
    public void Pos_FlagsDiscountAboveTheThreshold_AndKeepsTheReasonRequired()
    {
        RunPos((services, pos) =>
        {
            AddLine(pos, Seed(services, "دواء خصم", DateTime.Today.AddYears(1), price: 10_000));

            pos.SetDiscountForTests(10m);
            Assert.Equal("الخصم 10%", pos.DiscountCaptionText);
            Assert.False(pos.DiscountAlertActive);
            Assert.True(pos.DiscountReasonVisible);

            pos.SetDiscountForTests(20m);
            Assert.Equal("الخصم 20% فوق الحد", pos.DiscountCaptionText);
            Assert.True(pos.DiscountAlertActive);
            Assert.True(pos.StatusIsWarning);
            Assert.Contains("15%", pos.StatusText);
            Assert.Contains("سبب الخصم إلزامي", pos.StatusText);
            Assert.True(pos.DiscountReasonVisible);

            pos.SetDiscountForTests(50m);
            Assert.Contains("50%", pos.StatusText);

            pos.SetDiscountForTests(0m);
            Assert.Equal("الخصم", pos.DiscountCaptionText);
            Assert.False(pos.DiscountAlertActive);
            Assert.False(pos.DiscountReasonVisible);
        });
    }

    [Fact]
    public void Checkout_AsksYesOrNo_BeforeCompletingTheSale()
    {
        Run(services =>
        {
            using var dialog = ShowCheckout(services, 5_000);
            dialog.SetPaidForTests(60m);

            string? asked = null;
            dialog.SaleConfirmHandlerForTests = question => { asked = question; return DialogResult.No; };
            dialog.ConfirmForTests();
            Assert.Contains("هل تريد إتمام البيع", asked);
            Assert.Contains("الباقي للعميل", asked);
            Assert.NotEqual(DialogResult.OK, dialog.DialogResult);
            Assert.True(dialog.Visible);
            Assert.Equal(60m, dialog.PaidValueForTests);

            dialog.SaleConfirmHandlerForTests = _ => DialogResult.Yes;
            dialog.ConfirmForTests();
            Assert.Equal(DialogResult.OK, dialog.DialogResult);
        });
    }

    [Fact]
    public void Checkout_WarnMode_ShowsTheCreditWarning_AndAsksBeforeCompleting()
    {
        Run(services =>
        {
            services.Customers.Save(new Customer { Name = "عميل محدود", Phone = "777900", CreditLimitMinor = 3_000 }, services.RequireUserId());
            using var dialog = ShowCheckout(services, 5_000);
            SelectCustomer(dialog, "عميل محدود");

            dialog.SetPaidForTests(40m);
            Assert.False(dialog.CreditWarningVisible);

            dialog.SetPaidForTests(10m);
            Assert.True(dialog.CreditWarningVisible);
            Assert.Contains("تنبيه حد الائتمان", dialog.CreditWarningText);

            string? asked = null;
            dialog.CreditConfirmHandlerForTests = question => { asked = question; return DialogResult.No; };
            dialog.ConfirmForTests();
            Assert.NotNull(asked);
            Assert.NotEqual(DialogResult.OK, dialog.DialogResult);

            dialog.CreditConfirmHandlerForTests = _ => DialogResult.Yes;
            dialog.ConfirmForTests();
            Assert.Equal(DialogResult.OK, dialog.DialogResult);
        });
    }

    [Fact]
    public void Checkout_BlockMode_RefusesCreditAboveTheLimit()
    {
        Run(services =>
        {
            var settings = services.Settings.GetSettings();
            settings.CreditLimitMode = CustomerCreditRules.ModeBlock;
            services.Settings.SaveSettings(settings, enqueueSync: false, actingUserId: services.RequireUserId());
            services.RefreshSettings();
            services.Customers.Save(new Customer { Name = "عميل ممنوع", Phone = "777901", CreditLimitMinor = 3_000 }, services.RequireUserId());

            using var dialog = ShowCheckout(services, 5_000);
            SelectCustomer(dialog, "عميل ممنوع");
            dialog.SetPaidForTests(0m);
            Assert.True(dialog.CreditWarningVisible);
            Assert.Contains("تمنع", dialog.CreditWarningText);

            string? shown = null;
            dialog.CreditConfirmHandlerForTests = message => { shown = message; return DialogResult.Yes; };
            dialog.ConfirmForTests();
            Assert.Contains("تمنع", shown);
            Assert.NotEqual(DialogResult.OK, dialog.DialogResult);
        });
    }

    [Fact]
    public void SalesLog_GuidesEachInvoiceToItsPath_PerRole()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Seed(services, "دواء السجل", DateTime.Today.AddYears(1), price: 1_000);
            var customer = services.Customers.Save(new Customer { Name = "زبون السجل" }, admin.Id);
            Sell(services, med, null, 1_000);       // fully paid
            Sell(services, med, customer, 0);       // unpaid
            Sell(services, med, customer, 400);     // partially paid (newest)

            using var host = new Form { Size = new Size(1280, 760), StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400) };
            var log = new SalesHistoryPanel(services) { Dock = DockStyle.Fill };
            host.Controls.Add(log);
            host.Show();
            log.RefreshData();
            Application.DoEvents();

            Assert.Null(log.GuidanceRoute);
            Assert.Contains("اختر فاتورة", log.GuidanceText);

            log.SelectRow(0);
            Assert.Equal(SaleActionRoute.InvoiceReturn, log.GuidanceRoute);
            Assert.Contains("مرتجع الفاتورة", log.GuidanceText);
            log.SelectRow(1);
            Assert.Equal(SaleActionRoute.Void, log.GuidanceRoute);
            log.SelectRow(2);
            Assert.Equal(SaleActionRoute.QuickReturn, log.GuidanceRoute);

            services.CurrentUser = services.Users.Create("cashier-guide", "1234", "كاشير", UserRoles.Cashier, actingUserId: admin.Id);
            log.SelectRow(0);
            log.SelectRow(1);
            Assert.Equal(SaleActionRoute.AdminRequired, log.GuidanceRoute);
            Assert.Contains("المدير", log.GuidanceText);
        });
    }

    [Fact]
    public void SalesLog_GuideCard_SeparatesTheInvoiceNumber_AndColoursByRoute()
    {
        Run(services =>
        {
            var med = Seed(services, "دواء البطاقة", DateTime.Today.AddYears(1), price: 1_000);
            var customer = services.Customers.Save(new Customer { Name = "زبون البطاقة" }, services.RequireUserId());
            var paid = Sell(services, med, null, 1_000);
            var partial = Sell(services, med, customer, 400);

            using var host = new Form { Size = new Size(1280, 760), StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400) };
            var log = new SalesHistoryPanel(services) { Dock = DockStyle.Fill };
            host.Controls.Add(log);
            host.Show();
            log.RefreshData();
            Application.DoEvents();

            Assert.Null(log.GuidanceInvoiceNumber);
            log.SelectRow(0);
            Assert.Equal(partial.InvoiceNumber, log.GuidanceInvoiceNumber);
            var partialAccent = log.GuidanceAccent;
            log.SelectRow(1);
            Assert.Equal(paid.InvoiceNumber, log.GuidanceInvoiceNumber);
            Assert.NotEqual(partialAccent, log.GuidanceAccent);
            Assert.StartsWith($"فاتورة {paid.InvoiceNumber}: ", log.GuidanceText);

            var (details, print, contentRight) = log.ActionBounds;
            Assert.True(details.Right <= contentRight, $"{details} past {contentRight}");
            Assert.True(print.Right <= details.Left, $"{print} overlaps {details}");
            var font = AppTheme.FontBold(10.5f);
            Assert.True(print.Width >= TextRenderer.MeasureText("إعادة طباعة", font).Width + 48);

            Assert.True(log.GuidanceNumberFullyVisible);
            host.Width = 560;
            Application.DoEvents();
            Assert.True(log.GuidanceNumberFullyVisible);
            Assert.StartsWith($"فاتورة {paid.InvoiceNumber}: ", log.GuidanceText);
            host.Width = 1280;
            Application.DoEvents();

            Assert.NotEqual(AppTheme.PrimaryLight, log.SelectionBackColor);
            var dateW = TextRenderer.MeasureText("2026/12/31 23:59", AppTheme.FontRegular(10.5f)).Width;
            Assert.True(log.DateColumnMinimumWidth > dateW, $"{log.DateColumnMinimumWidth} <= {dateW}");
        });
    }

    [Fact]
    public void InvoiceDetail_FooterGroupsButtonsOnTheRight_AndReturnsTitleAlignsWithTheGrid()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Seed(services, "دواء التفاصيل", DateTime.Today.AddYears(1), price: 1_000);
            var customer = services.Customers.Save(new Customer { Name = "زبون التفاصيل" }, admin.Id);
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 500,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 3, UnitPriceMinor = 1_000 }]
            });
            services.SalesCheckout.PostSaleReturn(new SaleReturnRequest
            {
                SaleId = sale.Id,
                ActingUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                Reason = "مرتجع",
                Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
            });

            using var form = new InvoiceDetailForm(services, sale.Id);
            ShowOffscreen(form);

            var buttons = form.FooterButtonBounds.OrderByDescending(b => b.Right).ToList();
            Assert.Equal(3, buttons.Count);
            Assert.True(form.FooterWidth == buttons[0].Right, $"footer {form.FooterWidth}: {string.Join(" | ", buttons)}");
            var (contentTop, contentBottom) = form.FooterContentRange;
            for (var i = 0; i < buttons.Count; i++)
            {
                Assert.Equal(buttons[0].Top, buttons[i].Top);
                // Gaps are clear (never touching) and the full button height sits inside the padded footer box.
                if (i > 0)
                    Assert.InRange(buttons[i - 1].Left - buttons[i].Right, 10, 16);
                Assert.True(buttons[i].Height >= 40, $"button {i} height {buttons[i].Height}");
                Assert.True(buttons[i].Top >= contentTop && buttons[i].Bottom <= contentBottom,
                    $"button {i} {buttons[i]} outside {contentTop}..{contentBottom}");
            }
            Assert.True(contentBottom - contentTop >= buttons.Max(b => b.Height), "footer content box shorter than its buttons");

            // Each role has its own look in the app's teal theme: solid action, outlined print, quiet close.
            var fills = form.FooterButtonFills;
            Assert.NotNull(fills.Return);
            Assert.Equal(AppTheme.PrimaryDark, fills.Return!.Value);
            Assert.NotEqual(fills.Return.Value, fills.Print);
            Assert.Equal(Color.White, fills.Print);
            Assert.Equal(Color.White, fills.Close);

            Assert.Equal(1, form.PostedReturnCount);
            Assert.Equal(form.ReturnsGridRight, form.ReturnsCaptionRight);

            var clearance = form.FooterButtonClearance;
            Assert.True(clearance.Right >= 24 && clearance.Bottom >= 16, $"right {clearance.Right}, bottom {clearance.Bottom}");

            // Without the invoice-return permission/state only print and close remain, still separated.
            using var paidInFull = new InvoiceDetailForm(services, services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1_000,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1_000 }]
            }).Id);
            ShowOffscreen(paidInFull);
            var two = paidInFull.FooterButtonBounds.OrderByDescending(b => b.Right).ToList();
            Assert.Equal(2, two.Count);
            Assert.InRange(two[0].Left - two[1].Right, 10, 16);
            Assert.Null(paidInFull.FooterButtonFills.Return);
        });
    }

    [Fact]
    public void CustomerEditor_SavesAnOptionalCreditLimit()
    {
        Run(services =>
        {
            using var form = new CustomerEditorForm(services);
            ShowOffscreen(form);
            Assert.True(form.CreditLimitVisible);
            Assert.Equal(0, form.CreditLimitMinor);
            form.FillForTests("عميل بحد ائتمان", 0m);
            form.SetCreditLimitForTests(250m);
            form.SaveForTests();
            Assert.Equal(25_000, services.Customers.GetById(form.SavedCustomer!.Id)!.CreditLimitMinor);

            using var edit = new CustomerEditorForm(services, services.Customers.GetById(form.SavedCustomer.Id));
            Assert.Equal(25_000, edit.CreditLimitMinor);
        });
    }

    [Fact]
    public void SupplierEditor_RecordsOpeningBalanceOnce_ThenLocksTheField()
    {
        Run(services =>
        {
            using var create = new SupplierEditorForm(services);
            ShowOffscreen(create);
            Assert.True(create.OpeningBalanceVisible);
            Assert.True(create.OpeningBalanceEditable);
            create.FillForTests("مورد برصيد افتتاحي", 120m);
            create.SaveForTests();
            var saved = create.SavedSupplier!;
            Assert.Equal(12_000, services.Suppliers.GetById(saved.Id)!.BalanceMinor);

            using var edit = new SupplierEditorForm(services, services.Suppliers.GetById(saved.Id));
            ShowOffscreen(edit);
            Assert.False(edit.OpeningBalanceEditable);
            Assert.Equal(12_000, edit.OpeningBalanceMinor);
        });
    }

    [Fact]
    public void SupplierAccount_ListsTheOpeningBalance_AndThePaymentDialogPaysIt()
    {
        Run(services =>
        {
            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد الحساب", OpeningBalanceMinor = 9_000 }, services.RequireUserId());
            using (var account = new SupplierAccountForm(services, supplier.Id))
            {
                Assert.Equal(1, account.OutstandingRowCount);
                Assert.Contains("الرصيد الافتتاحي", account.SummaryText);
            }

            var opening = services.SupplierAccounts.GetOpeningBalance(supplier.Id)!;
            using var payment = new SupplierPaymentDialog(services, supplier, opening);
            payment.SetAmountForTests(30m);
            payment.SaveForTests();

            Assert.Equal(3_000, services.SupplierAccounts.GetOpeningBalance(supplier.Id)!.PaidAmountMinor);
            Assert.Equal(6_000, services.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        });
    }

    private static CheckoutDialog ShowCheckout(AppServices services, long net)
    {
        var dialog = new CheckoutDialog(services, net, 0, net, "ر.ي");
        ShowOffscreen(dialog);
        return dialog;
    }

    private static void SelectCustomer(CheckoutDialog dialog, string name)
    {
        dialog.SearchCustomersForTests(name);
        dialog.SelectCustomerMatchForTests(0);
        Assert.Equal(name, dialog.CustomerName);
    }

    private static void ShowOffscreen(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-2400, -2400);
        form.Show();
        Application.DoEvents();
    }

    private static Sale Sell(AppServices services, Medicine med, Customer? customer, long paid) =>
        services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = services.RequireUserId(),
            CustomerId = customer?.Id,
            PaidAmountMinor = paid,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = med.SalePriceMinor }]
        });

    private static Medicine Seed(AppServices services, string name, DateTime expiry, long price = 800)
    {
        var admin = services.CurrentUser!;
        var med = services.MedicineRegistration.RegisterOrUpdate(new Medicine
        {
            ArabicName = name,
            SalePriceMinor = price,
            IsActive = true
        }, admin.Id);
        services.Medicines.AddOrAdjustBatch(
            med.Id, "LOT", expiry.ToString("yyyy-MM-dd"), 10, price / 2, StockMovementTypes.PurchaseIn, null, admin.Id);
        return services.Medicines.GetById(med.Id)!;
    }

    private static void AddLine(PosControl pos, Medicine med)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var added = (bool)typeof(PosControl).GetMethod("AddMedicineToCart", flags)!
            .Invoke(pos, [med, PackagingUnitNames.Base, 1])!;
        Assert.True(added);
        typeof(PosControl).GetMethod("ReportAdded", flags)!.Invoke(pos, [med, $"تمت إضافة: {med.ArabicName}"]);
        Application.DoEvents();
    }

    private static void RunPos(Action<AppServices, PosControl> body) =>
        Run(services =>
        {
            using var form = new Form { Size = new Size(1200, 800), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) };
            var pos = new PosControl(services) { Dock = DockStyle.Fill };
            form.Controls.Add(pos);
            form.Show();
            Application.DoEvents();
            body(services, pos);
        });

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_sales_controls_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار ضوابط المبيعات.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix); }
            catch (IOException) { }
        }
    }
}
