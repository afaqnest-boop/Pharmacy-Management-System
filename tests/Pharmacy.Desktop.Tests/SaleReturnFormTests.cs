using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class SaleReturnFormTests
{
    [Fact]
    public void Administrator_PostsReturn_AndInvoiceKeepsItsOriginalState()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء المرتجع");
            var customer = services.Customers.Save(new Customer { Name = "زبون المرتجع" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 2, 5000);
            var cur = services.CurrentSettings.CurrencySymbol;

            using (var before = new InvoiceDetailForm(services, sale.Id))
            {
                Assert.False(before.ReturnActionVisible);
                Assert.False(before.VoidActionAvailable);
                Assert.Equal(med.ArabicName, before.FirstItemName);
                Assert.Contains(sale.InvoiceNumber, before.HeaderText);
                Assert.Contains("غير مدفوعة", before.HeaderText);
                Assert.Contains(Money.Format(sale.RemainingMinor, cur), before.HeaderText);
                Assert.Equal(0, before.PostedReturnCount);
                Assert.StartsWith("حالة الفاتورة: مكتملة", before.StatusNoticeText);
                Assert.Contains("«مرتجع سريع»", before.StatusNoticeText);
                Assert.DoesNotContain("محصّل", before.StatusNoticeText);
            }

            using var form = Open(services, sale.Id);
            Assert.Null(form.SelectedRefundMethodCode);
            form.SelectRefundMethod(PaymentMethods.Cash);
            form.SetQuantities(sale.Items[0].Id, 1, 1, "تالف");
            Assert.Equal(10_000, form.PreviewMerchandiseMinor);
            Assert.Equal(10_000, form.PreviewDebtMinor);
            Assert.Equal(0, form.PreviewRefundMinor);
            Assert.False(form.RefundMethodRequired);
            string? confirmation = null;
            form.ConfirmForTests = text =>
            {
                confirmation = text;
                return true;
            };
            form.RequestPost();

            Assert.StartsWith("RET-", form.PostedReturnNumber);
            Assert.Contains(sale.InvoiceNumber, confirmation);
            Assert.Contains("قابلة للبيع: 1 حبة", confirmation);
            Assert.Contains("غير قابلة للبيع: 1 حبة", confirmation);
            var saved = services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns.Single();
            Assert.Equal(form.PostedReturnNumber, saved.ReturnNumber);
            Assert.Equal(form.ClientRequestId, saved.ClientRequestId);
            Assert.Null(saved.RefundMethod);
            Assert.Equal(2, saved.Items.Count);

            using var detail = new SaleReturnDetailForm(saved, cur);
            Assert.Contains(saved.ReturnNumber, detail.SummaryText);
            Assert.Contains(detail.LineTexts, line => line.Contains("قابلة للبيع"));
            Assert.Contains(detail.LineTexts, line => line.Contains("غير قابلة للبيع") && line.Contains("تالف"));

            var fresh = services.SalesCheckout.GetById(sale.Id)!;
            Assert.Equal(SaleStatuses.Completed, fresh.Status);
            Assert.Equal(SalePaymentStatuses.Paid, fresh.PaymentStatus);
            Assert.Equal(0, fresh.PaidAmountMinor);
            Assert.Equal(sale.RemainingMinor, fresh.RemainingMinor);
            Assert.Equal(0, fresh.CollectibleRemainingMinor);

            using var after = new InvoiceDetailForm(services, sale.Id);
            Assert.False(after.VoidActionAvailable);
            Assert.False(after.ReturnActionVisible);
            Assert.Equal(1, after.PostedReturnCount);
            Assert.Equal(saved.ReturnNumber, after.PostedReturn(0)!.ReturnNumber);
            Assert.Contains("مكتملة", after.HeaderText);
            Assert.Contains("مدفوعة بالكامل", after.HeaderText);
            Assert.DoesNotContain("ملغاة", after.HeaderText);
            Assert.Contains("عليها مرتجعاً مسجلاً", after.StatusNoticeText);
            Assert.Equal(med.ArabicName, after.FirstItemName);

            form.RequestPost();
            Assert.Single(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
        });
    }

    [Fact]
    public void Cashier_CanViewInvoiceAndReturn_ButCannotPost()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء الكاشير");
            var customer = services.Customers.Save(new Customer { Name = "زبون الكاشير" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 1, 5000);
            var cashier = services.Users.Create("cashier1", "1234", "كاشير المرتجع", UserRoles.Cashier, actingUserId: admin.Id);
            services.CurrentUser = cashier;

            using var detail = new InvoiceDetailForm(services, sale.Id);
            Assert.False(detail.ReturnActionVisible);
            Assert.False(detail.VoidActionAvailable);
            Assert.Equal(med.ArabicName, detail.FirstItemName);

            using var form = Open(services, sale.Id);
            Assert.False(form.CanPost);
            Assert.False(form.PostButtonEnabled);
            Assert.Equal(med.ArabicName, Assert.Single(form.MedicineNames));
            form.SetQuantities(sale.Items[0].Id, 1, 0);
            form.RequestPost();

            Assert.Contains("ليست لديك صلاحية", form.StatusMessage);
            Assert.Null(form.PostedReturnNumber);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
        });
    }

    [Fact]
    public void InactiveAdministrator_CannotPost()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء المدير المتوقف");
            var customer = services.Customers.Save(new Customer { Name = "زبون متوقف" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 1, 5000);
            admin.IsActive = false;

            using var form = Open(services, sale.Id);
            Assert.False(form.CanPost);
            form.SetQuantities(sale.Items[0].Id, 1, 0);
            form.RequestPost();

            Assert.Contains("ليست لديك صلاحية", form.StatusMessage);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
        });
    }

    [Fact]
    public void ZeroQuantity_AndQuantityAboveRemaining_AreRejected()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء الكمية");
            var customer = services.Customers.Save(new Customer { Name = "زبون الكمية" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 2, 5000);
            var itemId = sale.Items[0].Id;

            using var form = Open(services, sale.Id);
            form.RequestPost();
            Assert.Equal(SaleReturnRules.QuantityRequiredMessage, form.StatusMessage);
            Assert.Null(form.LastConfirmation);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);

            form.SetQuantities(itemId, 3, 0);
            Assert.Equal(SaleReturnRules.ExceedsSoldMessage, form.PreviewError);
            form.RequestPost();
            Assert.Equal(SaleReturnRules.ExceedsSoldMessage, form.StatusMessage);
            Assert.Equal(3, form.EnteredResellable(itemId));
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);

            form.SetQuantities(itemId, 1, 0);
            form.RequestPost();
            using var again = Open(services, sale.Id);
            Assert.Equal(1, again.Remaining(itemId));
            again.SetQuantities(itemId, 2, 0);
            Assert.Equal(SaleReturnRules.ExceedsSoldMessage, again.PreviewError);
            again.RequestPost();
            Assert.Single(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
        });
    }

    [Fact]
    public void ExpiredBatch_RejectsResellable_AndAllowsWriteOff()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء منته");
            var customer = services.Customers.Save(new Customer { Name = "زبون الصلاحية" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 1, 5000);
            Expire(services, med.Id);

            using var blocked = Open(services, sale.Id);
            blocked.SetQuantities(sale.Items[0].Id, 1, 0);
            Assert.Equal(SaleReturnRules.ExpiredResellableMessage, blocked.PreviewError);
            blocked.RequestPost();
            Assert.Equal(SaleReturnRules.ExpiredResellableMessage, blocked.StatusMessage);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);

            using var allowed = Open(services, sale.Id);
            allowed.SetQuantities(sale.Items[0].Id, 0, 1, "منتهي");
            Assert.Null(allowed.PreviewError);
            Assert.False(allowed.RefundMethodRequired);
            allowed.RequestPost();

            Assert.StartsWith("RET-", allowed.PostedReturnNumber);
            var saved = services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns.Single();
            using var detail = new SaleReturnDetailForm(saved, services.CurrentSettings.CurrencySymbol);
            Assert.Contains(detail.LineTexts, line => line.Contains("غير قابلة للبيع") && line.Contains("منتهي"));
        });
    }

    [Fact]
    public void RefundMethod_IsRequiredOnlyWhenARefundIsDue_AndIsNotCopiedFromTheSale()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء الرد");
            var customer = services.Customers.Save(new Customer { Name = "زبون الرد" }, admin.Id);
            var credit = Unpaid(services, admin, med, customer, 1, 5000);
            var walkIn = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 5000,
                PaymentMethod = PaymentMethods.Card,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 5000 }]
            });

            using (var creditForm = Open(services, credit.Id))
            {
                creditForm.SetQuantities(credit.Items[0].Id, 1, 0);
                Assert.Equal(0, creditForm.PreviewRefundMinor);
                Assert.False(creditForm.RefundMethodRequired);
                Assert.Null(creditForm.PreviewError);
                creditForm.RequestPost();
                Assert.Null(services.SalesCheckout.GetSaleReturnWorkspace(credit.Id)!.Returns.Single().RefundMethod);
            }

            using var refundForm = Open(services, walkIn.Id);
            Assert.Null(refundForm.SelectedRefundMethodCode);
            refundForm.SetQuantities(walkIn.Items[0].Id, 1, 0);
            Assert.Equal(5_000, refundForm.PreviewMerchandiseMinor);
            Assert.Equal(0, refundForm.PreviewDebtMinor);
            Assert.Equal(5_000, refundForm.PreviewRefundMinor);
            Assert.True(refundForm.RefundMethodRequired);
            Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage, refundForm.PreviewError);
            refundForm.RequestPost();
            Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage, refundForm.StatusMessage);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(walkIn.Id)!.Returns);

            string? confirmation = null;
            refundForm.ConfirmForTests = text =>
            {
                confirmation = text;
                return true;
            };
            refundForm.SelectRefundMethod(PaymentMethods.Cash);
            Assert.Null(refundForm.PreviewError);
            Assert.False(refundForm.RefundMethodRequired);
            refundForm.RequestPost();

            Assert.Contains("طريقة الرد: نقدي", confirmation);
            var saved = services.SalesCheckout.GetSaleReturnWorkspace(walkIn.Id)!.Returns.Single();
            Assert.Equal(PaymentMethods.Cash, saved.RefundMethod);
            Assert.Equal(refundForm.PostedReturnNumber, saved.ReturnNumber);
            Assert.Equal(1, refundForm.EnteredResellable(walkIn.Items[0].Id));
        });
    }

    [Fact]
    public void FailedPost_KeepsQuantitiesAndTheSameClientRequest()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء الإعادة");
            var customer = services.Customers.Save(new Customer { Name = "زبون الإعادة" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 1, 5000);
            var itemId = sale.Items[0].Id;
            using var form = Open(services, sale.Id);
            form.SetQuantities(itemId, 1, 0);
            var requestId = form.ClientRequestId;
            var originalUserId = admin.Id;
            admin.Id = Guid.NewGuid().ToString("D");

            form.RequestPost();

            Assert.Contains("المستخدم غير موجود", form.StatusMessage);
            Assert.Null(form.PostedReturnNumber);
            Assert.Equal(1, form.EnteredResellable(itemId));
            Assert.Equal(requestId, form.ClientRequestId);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);

            admin.Id = originalUserId;
            form.RequestPost();

            Assert.Equal(requestId, form.ClientRequestId);
            Assert.StartsWith("RET-", form.PostedReturnNumber);
            var saved = services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns.Single();
            Assert.Equal(requestId, saved.ClientRequestId);
            form.RequestPost();
            Assert.Single(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
        });
    }

    [Fact]
    public void Preview_UsesSaleReturnRules_ForTheFinishingReturn()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء التقريب");
            var customer = services.Customers.Save(new Customer { Name = "زبون التقريب" }, admin.Id);
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                DiscountMinor = 200,
                DiscountReason = "خصم",
                PaidAmountMinor = 0,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 3, UnitPriceMinor = 100 }]
            });
            var itemId = sale.Items[0].Id;

            using (var first = Open(services, sale.Id))
            {
                first.SetQuantities(itemId, 1, 0);
                Assert.Equal(33, first.PreviewMerchandiseMinor);
                Assert.Equal(33, first.PreviewDebtMinor);
                Assert.Equal(0, first.PreviewRefundMinor);
                first.RequestPost();
            }

            using var finishing = Open(services, sale.Id);
            Assert.Equal(2, finishing.Remaining(itemId));
            finishing.SetQuantities(itemId, 2, 0);
            Assert.Equal(67, finishing.PreviewMerchandiseMinor);
            Assert.Equal(67, finishing.PreviewDebtMinor);
            Assert.Equal(0, finishing.PreviewRefundMinor);
        });
    }

    [Fact]
    public void SeparateSaleLines_StaySeparate_WhenTheyShareAMedicine()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء سطرين", stock: false);
            services.Medicines.AddOrAdjustBatch(
                med.Id, "A-1", DateTime.Today.AddMonths(1).ToString("yyyy-MM-dd"),
                1, 80, StockMovementTypes.PurchaseIn, null, admin.Id);
            services.Medicines.AddOrAdjustBatch(
                med.Id, "B-2", DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd"),
                5, 90, StockMovementTypes.PurchaseIn, null, admin.Id);
            var customer = services.Customers.Save(new Customer { Name = "زبون السطرين" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 3, 5000);

            Assert.Equal(2, sale.Items.Count);
            using var form = Open(services, sale.Id);
            Assert.Equal(2, form.LineCount);
            Assert.Equal(sale.Items.Select(item => item.Id).OrderBy(id => id), form.LineIds.OrderBy(id => id));
            Assert.Equal(2, form.MedicineNames.Count(name => name == med.ArabicName));
            Assert.Equal(2, form.BatchNumbers.Distinct().Count());
        });
    }

    [Fact]
    public void InvoiceDetail_ShowsCollectibleOutstanding_WithoutChangingPayment()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء المتبقي");
            var customer = services.Customers.Save(new Customer { Name = "زبون المتبقي" }, admin.Id);
            var open = Unpaid(services, admin, med, customer, 2, 5000);
            var partial = Unpaid(services, admin, med, customer, 2, 5000);
            var cleared = Unpaid(services, admin, med, customer, 2, 5000);
            services.SalesCheckout.PostSaleReturn(ReturnOf(admin, partial, 1));
            services.SalesCheckout.PostSaleReturn(ReturnOf(admin, cleared, 2));
            var cur = services.CurrentSettings.CurrencySymbol;
            var account = services.CustomerAccounts.GetAccount(customer.Id);

            using (var detail = new InvoiceDetailForm(services, open.Id))
            {
                Assert.Contains(OutstandingLabel(open.RemainingMinor, cur), detail.HeaderText);
                Assert.Contains(PaidLabel(0, cur), detail.HeaderText);
                Assert.Contains(NetLabel(open.NetTotalMinor, cur), detail.HeaderText);
                Assert.Contains("غير مدفوعة", detail.HeaderText);
                Assert.True(detail.HeaderTextIsFullyVisible);
            }

            using (var detail = new InvoiceDetailForm(services, partial.Id))
            {
                Assert.Contains(OutstandingLabel(5_000, cur), detail.HeaderText);
                Assert.DoesNotContain(OutstandingLabel(10_000, cur), detail.HeaderText);
                Assert.Contains(NetLabel(10_000, cur), detail.HeaderText);
                Assert.Contains(PaidLabel(0, cur), detail.HeaderText);
                Assert.Contains("غير مدفوعة", detail.HeaderText);
                Assert.True(detail.HeaderTextIsFullyVisible);
            }

            using (var detail = new InvoiceDetailForm(services, cleared.Id))
            {
                Assert.Contains(OutstandingLabel(0, cur), detail.HeaderText);
                Assert.DoesNotContain(OutstandingLabel(10_000, cur), detail.HeaderText);
                Assert.Contains(NetLabel(10_000, cur), detail.HeaderText);
                Assert.Contains(PaidLabel(0, cur), detail.HeaderText);
                Assert.Contains("مدفوعة بالكامل", detail.HeaderText);
                Assert.DoesNotContain("غير مدفوعة", detail.HeaderText);
                Assert.True(detail.HeaderTextIsFullyVisible);
            }

            AssertStoredSale(services, open.Id, 10_000);
            AssertStoredSale(services, partial.Id, 10_000);
            AssertStoredSale(services, cleared.Id, 10_000, SalePaymentStatuses.Paid);
            Assert.Equal(10_000, account.Sales.Single(s => s.Id == open.Id).CollectibleRemainingMinor);
            Assert.Equal(5_000, account.Sales.Single(s => s.Id == partial.Id).CollectibleRemainingMinor);
            Assert.Equal(0, account.Sales.Single(s => s.Id == cleared.Id).CollectibleRemainingMinor);
            Assert.Equal(5_000, services.SalesCheckout.GetSaleReturnWorkspace(partial.Id)!.Sale.CollectibleRemainingMinor);
            Assert.Equal(0, services.SalesCheckout.GetSaleReturnWorkspace(cleared.Id)!.Sale.CollectibleRemainingMinor);
        });
    }

    [Fact]
    public void Preview_ShowsQuantityAndExpiryErrors_WhenARefundWouldAlsoBeDue()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء المعاينة");
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 5000,
                PaymentMethod = PaymentMethods.Card,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 5000 }]
            });
            var itemId = sale.Items[0].Id;

            using (var form = Open(services, sale.Id))
            {
                Assert.Null(form.SelectedRefundMethodCode);
                form.SetQuantities(itemId, -1, 0);
                Assert.Equal(SaleReturnRules.NegativeQuantityMessage, form.PreviewError);
                form.SetQuantities(itemId, 4, 0);
                Assert.Equal(SaleReturnRules.ExceedsSoldMessage, form.PreviewError);
                Assert.Null(form.SelectedRefundMethodCode);
                form.RequestPost();
                Assert.Equal(SaleReturnRules.ExceedsSoldMessage, form.StatusMessage);
                Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
            }

            Expire(services, med.Id);
            using var expired = Open(services, sale.Id);
            expired.SetQuantities(itemId, 1, 0);
            Assert.Equal(SaleReturnRules.ExpiredResellableMessage, expired.PreviewError);
            Assert.Null(expired.SelectedRefundMethodCode);
            expired.SelectRefundMethod(PaymentMethods.Card);
            Assert.Equal(PaymentMethods.Card, expired.SelectedRefundMethodCode);
            Assert.Equal(SaleReturnRules.ExpiredResellableMessage, expired.PreviewError);
            expired.RequestPost();
            Assert.Equal(SaleReturnRules.ExpiredResellableMessage, expired.StatusMessage);
            Assert.Empty(services.SalesCheckout.GetSaleReturnWorkspace(sale.Id)!.Returns);
        });
    }

    private static string OutstandingLabel(long minor, string currency) => $"المتبقي: {Money.Format(minor, currency)}";
    private static string PaidLabel(long minor, string currency) => $"المدفوع: {Money.Format(minor, currency)}";
    private static string NetLabel(long minor, string currency) => $"الصافي: {Money.Format(minor, currency)}";

    private static void AssertStoredSale(AppServices services, string saleId, long originalRemaining, string paymentStatus = SalePaymentStatuses.Unpaid)
    {
        var stored = services.SalesCheckout.GetById(saleId)!;
        Assert.Equal(SaleStatuses.Completed, stored.Status);
        Assert.Equal(paymentStatus, stored.PaymentStatus);
        Assert.Equal(0, stored.PaidAmountMinor);
        Assert.Equal(originalRemaining, stored.RemainingMinor);
        Assert.Equal(originalRemaining, stored.NetTotalMinor);
    }

    private static SaleReturnRequest ReturnOf(User admin, Sale sale, int quantity) =>
        new()
        {
            SaleId = sale.Id,
            ActingUserId = admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = quantity }]
        };

    [Fact]
    public void InvoiceDetails_ShowActualStatus_AndPointToQuickReturn_InsteadOfTheOldCollectedMoneyWarning()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء الحالة");
            var customer = services.Customers.Save(new Customer { Name = "زبون الحالة" }, admin.Id);
            var paid = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 5000,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 5000 }]
            });
            var partial = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 2000,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 5000 }]
            });
            var unpaid = Unpaid(services, admin, med, customer, 1, 5000);
            var voided = Unpaid(services, admin, med, customer, 1, 5000);
            services.SalesCheckout.VoidSale(voided.Id, "خطأ إدخال", admin.Id);

            string Notice(string saleId)
            {
                using var form = new InvoiceDetailForm(services, saleId);
                Assert.DoesNotContain(SaleVoidRules.CollectedMoneyMessage, form.StatusNoticeText);
                Assert.DoesNotContain("محصّل", form.StatusNoticeText);
                return form.StatusNoticeText;
            }

            var paidNotice = Notice(paid.Id);
            Assert.StartsWith("حالة الفاتورة: مكتملة", paidNotice);
            Assert.Contains("مدفوعة", paidNotice);
            Assert.Contains("المرتجع يتم من شاشة «مرتجع سريع»", paidNotice);

            var partialNotice = Notice(partial.Id);
            Assert.StartsWith("حالة الفاتورة: مكتملة", partialNotice);
            Assert.Contains("«مرتجع الفاتورة»", partialNotice);
            Assert.Contains("يُخصم المرتجع أولاً من دينها المتبقي", partialNotice);

            var unpaidNotice = Notice(unpaid.Id);
            Assert.Contains("غير مدفوعة", unpaidNotice);
            Assert.Contains("يمكن للمدير إلغاؤها من شاشة «مرتجع سريع»", unpaidNotice);

            Assert.Equal("حالة الفاتورة: ملغاة. لا يمكن إجراء إلغاء أو مرتجع عليها.", Notice(voided.Id));
        });
    }

    [Fact]
    public void Layout_SummaryIsNotClipped_TotalsReadRtl_ColumnsFitHeaders_AndFooterButtonsDoNotOverlap()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء تخطيط المرتجع");
            var customer = services.Customers.Save(new Customer { Name = "زبون تخطيط المرتجع" }, admin.Id);
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 4_000,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 5_000 }]
            });
            var cur = services.CurrentSettings.CurrencySymbol;

            foreach (var size in new[] { new Size(960, 720), new Size(1120, 760) })
            {
                using var form = Open(services, sale.Id);
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-2400, -2400);
                form.Size = size;
                Pharmacy.Desktop.Theme.AppTheme.PolishText(form);
                form.Show();
                Application.DoEvents();

                Assert.True(form.SummaryFullyVisible, $"summary clipped at {size}");
                Assert.Equal(
                    [Money.Format(10_000, cur), Money.Format(4_000, cur), Money.Format(6_000, cur), Money.Format(4_000, cur)],
                    form.SummaryValues);

                Assert.True(form.PreviewLabelsAreRtl);
                Assert.Equal($"قيمة البضاعة: {Money.Format(0, cur)}", form.PreviewLines[0]);
                form.SetQuantities(sale.Items[0].Id, 1, 0);
                Assert.Equal($"قيمة البضاعة: {Money.Format(5_000, cur)}", form.PreviewLines[0]);
                Assert.Equal($"إلغاء الدين: {Money.Format(5_000, cur)}", form.PreviewLines[1]);

                Assert.Empty(form.ClippedColumnHeaders);
                Assert.True(form.HorizontalScrollAvailable);
                Assert.True(form.EditableColumnsBeforePrices);
                Assert.True(form.GridRowCapacity >= form.GridRowCount, $"grid fits {form.GridRowCapacity} of {form.GridRowCount} rows at {size}");
                Assert.False(form.GridScrollsVertically, $"grid scrolls vertically at {size}");
                Assert.True(form.PostButtonOutsideScrollBody, $"post button scrolls with the body at {size}");
                Assert.True(form.ReasonHostHeight <= form.ReasonFieldHeight + form.AccountRowHeight + 20, $"{form.ReasonHostHeight} vs {form.ReasonFieldHeight}+{form.AccountRowHeight}");
                Assert.True(form.MethodPickerSlack >= 60, form.MethodPickerSlack.ToString());

                var buttons = form.FooterButtonBounds;
                var footer = form.FooterClientSize;
                Assert.False(Rectangle.Inflate(buttons[0], 4, 0).IntersectsWith(buttons[1]), $"{buttons[0]} overlaps {buttons[1]}");
                foreach (var button in buttons)
                {
                    Assert.True(button.Left >= 0 && button.Right <= footer.Width - 16, $"{button} in {footer}");
                    Assert.True(button.Top >= 0 && button.Bottom <= footer.Height - 12, $"{button} in {footer}");
                    Assert.True(button.Height >= 40);
                }
            }
        });
    }

    [Fact]
    public void DefaultSize_GridStartsAtTheRightEdge_PostStaysEnabledAndSized_MethodPickerWorks_AndChipsAreWhole()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء العرض الافتراضي");
            var customer = services.Customers.Save(new Customer { Name = "زبون العرض الافتراضي" }, admin.Id);
            var sale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 4_000,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 5_000 }]
            });

            using var form = Open(services, sale.Id);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-2400, -2400);
            Pharmacy.Desktop.Theme.AppTheme.PolishText(form);
            form.Show();
            Application.DoEvents();

            Assert.Equal("Name", form.FirstDisplayedColumnName);
            Assert.Equal(0, form.GridHorizontalOffset);
            Assert.True(form.SummaryFullyVisible);

            var before = form.PostButtonBounds;
            Assert.True(form.PostButtonEnabled);
            Assert.True(form.PostButtonLabelSlack >= 60, form.PostButtonLabelSlack.ToString());
            Assert.Equal(40, before.Height);

            // Refund is 0 here (the return only cancels debt), yet the picker must still respond.
            Assert.Equal(0, form.PreviewRefundMinor);
            Assert.True(form.RefundMethodPickerEnabled);
            form.SelectRefundMethod(PaymentMethods.BankTransfer);
            Assert.Equal(PaymentMethods.BankTransfer, form.SelectedRefundMethodCode);

            form.SetQuantities(sale.Items[0].Id, 1, 0);
            Application.DoEvents();
            Assert.True(form.PostButtonEnabled);
            Assert.Equal(before, form.PostButtonBounds);
            Assert.True(form.RefundMethodPickerEnabled);
            Assert.True(form.SummaryFullyVisible);
            Assert.Equal("Name", form.FirstDisplayedColumnName);
        });
    }

    private static SaleReturnForm Open(AppServices services, string saleId)
    {
        var form = new SaleReturnForm(services, saleId)
        {
            ConfirmForTests = _ => true,
            ReturnReason = "مرتجع زبون"
        };
        return form;
    }

    [Fact]
    public void InvoiceDetails_TextIsSelectableAndCopyable_WhileStayingReadOnly()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء النسخ");
            var customer = services.Customers.Save(new Customer { Name = "زبون النسخ" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 2, 5000);

            using var form = new InvoiceDetailForm(services, sale.Id)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400)
            };
            form.Show();
            Application.DoEvents();

            static IEnumerable<Control> All(Control root)
            {
                yield return root;
                foreach (Control child in root.Controls)
                    foreach (var nested in All(child))
                        yield return nested;
            }

            var header = All(form).OfType<TextBox>().First(box => box.Text.Contains(sale.InvoiceNumber));
            Assert.True(header.ReadOnly);
            Assert.True(header.Multiline);
            Assert.Contains(customer.Name, header.Text);
            Assert.True(form.HeaderTextIsFullyVisible);

            header.SelectAll();
            Assert.Equal(header.Text.Length, header.SelectionLength);
            header.Copy();
            Assert.Equal(header.Text, Clipboard.GetText());

            var grid = All(form).OfType<Krypton.Toolkit.KryptonDataGridView>().First(g => g.Columns.Contains("Name"));
            Assert.True(grid.ReadOnly);
            Assert.Equal(DataGridViewSelectionMode.CellSelect, grid.SelectionMode);
            grid.SelectAll();
            Assert.Equal(grid.Rows.Count * grid.Columns.Count, grid.SelectedCells.Count);
            var copied = grid.GetClipboardContent()!.GetText();
            Assert.Contains(med.ArabicName, copied);
            Assert.Contains(Money.Format(5000, services.CurrentSettings.CurrencySymbol), copied);
            Assert.True(grid.Rows[0].Cells["Name"].ReadOnly);
        });
    }

    [Fact]
    public void CtrlC_CopiesInvoiceNumber_UnlessTextIsSelected_InSalesLogAndDetails()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء نسخ الرقم");
            var customer = services.Customers.Save(new Customer { Name = "زبون نسخ الرقم" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 1, 5000);
            var ctrlC = new Message();

            static bool Press(Control target, Message msg) =>
                (bool)target.GetType().GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(target, [msg, Keys.Control | Keys.C])!;
            static IEnumerable<Control> All(Control root)
            {
                yield return root;
                foreach (Control child in root.Controls)
                    foreach (var nested in All(child))
                        yield return nested;
            }

            using (var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400), Size = new Size(1100, 700) })
            {
                var log = new Pharmacy.Desktop.Controls.SalesHistoryPanel(services) { Dock = DockStyle.Fill };
                host.Controls.Add(log);
                host.Show();
                log.RefreshData();
                Application.DoEvents();
                Assert.False(Press(log, ctrlC));
                log.SelectRow(0);
                Clipboard.SetText("قبل");
                Assert.True(Press(log, ctrlC));
                Assert.Equal(sale.InvoiceNumber, Clipboard.GetText());
                Assert.Contains("تم نسخ رقم الفاتورة", log.CopyNoticeText);

                var search = All(log).OfType<TextBox>().First();
                search.Text = "نص محدد";
                search.Focus();
                search.SelectAll();
                Application.DoEvents();
                Assert.True(search.ContainsFocus);
                Assert.False(Press(log, ctrlC));
            }

            using var form = new InvoiceDetailForm(services, sale.Id)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400)
            };
            form.Show();
            Application.DoEvents();
            Clipboard.SetText("قبل");
            Assert.True(Press(form, ctrlC));
            Assert.Equal(sale.InvoiceNumber, Clipboard.GetText());
            Assert.Equal("تم نسخ رقم الفاتورة", form.CopyNoticeText);

            var header = All(form).OfType<TextBox>().First(box => box.Text.Contains(sale.InvoiceNumber));
            header.Focus();
            header.Select(0, 5);
            Application.DoEvents();
            Assert.True(header.ContainsFocus);
            Assert.False(Press(form, ctrlC));
            header.Select(0, 0);
            Assert.True(Press(form, ctrlC));
        });
    }

    [Fact]
    public void CopyIcon_CopiesInvoiceNumber_InSalesLogRowAndDetailsHeader()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med = Medicine(services, admin, "دواء أيقونة النسخ");
            var customer = services.Customers.Save(new Customer { Name = "زبون الأيقونة" }, admin.Id);
            var sale = Unpaid(services, admin, med, customer, 1, 5000);
            const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

            static IEnumerable<Control> All(Control root)
            {
                yield return root;
                foreach (Control child in root.Controls)
                    foreach (var nested in All(child))
                        yield return nested;
            }

            using (var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400), Size = new Size(1100, 700) })
            {
                var log = new Pharmacy.Desktop.Controls.SalesHistoryPanel(services) { Dock = DockStyle.Fill };
                host.Controls.Add(log);
                host.Show();
                log.RefreshData();
                Application.DoEvents();
                var grid = All(log).OfType<Krypton.Toolkit.KryptonDataGridView>().First();
                var cell = grid.GetCellDisplayRectangle(0, 0, false);
                var rect = (Rectangle)typeof(Pharmacy.Desktop.Controls.SalesHistoryPanel).GetMethod("CopyIconRect", priv)!
                    .Invoke(log, [new Rectangle(Point.Empty, cell.Size), sale.InvoiceNumber])!;
                Assert.True(rect.Left >= 0 && rect.Right <= cell.Width);

                Clipboard.SetText("قبل");
                var x = rect.Left + rect.Width / 2;
                var y = rect.Top + rect.Height / 2;
                typeof(DataGridView).GetMethod("OnCellMouseClick", priv)!
                    .Invoke(grid, [new DataGridViewCellMouseEventArgs(0, 0, x, y, new MouseEventArgs(MouseButtons.Left, 1, x, y, 0))]);
                Assert.Equal(sale.InvoiceNumber, Clipboard.GetText());
                Assert.Contains("تم نسخ رقم الفاتورة", log.CopyNoticeText);

                Clipboard.SetText("قبل");
                typeof(DataGridView).GetMethod("OnCellMouseClick", priv)!
                    .Invoke(grid, [new DataGridViewCellMouseEventArgs(1, 0, 20, 20, new MouseEventArgs(MouseButtons.Left, 1, 20, 20, 0))]);
                Assert.Equal("قبل", Clipboard.GetText());
            }

            using var form = new InvoiceDetailForm(services, sale.Id)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400)
            };
            form.Show();
            Application.DoEvents();
            var icon = All(form).First(c => c.GetType().Name == "CopyIconButton");
            Assert.True(icon.Visible);
            Assert.True(form.HeaderTextIsFullyVisible);
            var number = All(form).OfType<Label>().First(l => l.Text == sale.InvoiceNumber);
            Assert.True(icon.Left < number.Left || icon.Right > number.Right);
            Clipboard.SetText("قبل");
            typeof(Control).GetMethod("OnClick", priv)!.Invoke(icon, [EventArgs.Empty]);
            Assert.Equal(sale.InvoiceNumber, Clipboard.GetText());
            Assert.Equal("تم نسخ رقم الفاتورة", form.CopyNoticeText);
        });
    }

    private static Medicine Medicine(AppServices services, User admin, string name, bool stock = true)
    {
        var medicine = services.MedicineRegistration.RegisterOrUpdate(new Medicine
        {
            ArabicName = name,
            SalePriceMinor = 5000,
            IsActive = true
        }, admin.Id);
        if (stock)
        {
            services.Medicines.AddOrAdjustBatch(
                medicine.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                20, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
        }

        return medicine;
    }

    private static Sale Unpaid(AppServices services, User admin, Medicine medicine, Customer customer, int quantity, long price) =>
        services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = quantity, UnitPriceMinor = price }]
        });

    private static void Expire(AppServices services, string medicineId)
    {
        var batch = Assert.Single(services.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true));
        using var conn = services.ConnectionFactory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE MedicineBatches SET ExpiryDate = @Expiry WHERE Id = @Id;";
        cmd.Parameters.AddWithValue("@Expiry", DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@Id", batch.Id);
        Assert.Equal(1, cmd.ExecuteNonQuery());
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_return_ui_{Guid.NewGuid():N}.db");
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار واجهة المرتجع.");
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
                // The assertion does not depend on deleting the temporary file.
            }
        }
    }
}
