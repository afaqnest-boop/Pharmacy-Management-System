using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class FinancialAccountSelectionUiTests
{
    [Fact]
    public void InboundScreens_ShowCompatibleAccounts_AndPassTheSelectedId()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var bank = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
            {
                NameAr = "بنك الشاشة",
                Kind = FinancialAccountKinds.Bank,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                ActingUserId = admin.Id
            });
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء الشاشة", SalePriceMinor = 1000, IsActive = true }, admin.Id);
            services.Medicines.AddOrAdjustBatch(med.Id, "UI", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 100, StockMovementTypes.PurchaseIn, null, admin.Id);

            using var checkout = new CheckoutDialog(services, 1000, 0, 1000, "ر.ي");
            Assert.True(checkout.AccountSelectorEnabled);
            Assert.Equal("fin-1110", checkout.FinancialAccountId);
            checkout.SetPaymentMethodForTests(PaymentMethods.BankTransfer);
            Assert.Contains(checkout.AccountNamesForTests, name => name.Contains("بنك") || name == bank.NameAr);
            Assert.DoesNotContain(checkout.AccountNamesForTests, name => name == "درج");
            checkout.SetAccountForTests(bank.Id);
            Assert.Equal(bank.Id, checkout.FinancialAccountId);
            Assert.Equal(PaymentMethods.BankTransfer, checkout.PaymentMethod);
            Assert.Equal(1000, checkout.PaidAmountMinor);
            checkout.SetPaidForTests(0);
            Assert.False(checkout.AccountSelectorEnabled);
            Assert.Null(checkout.FinancialAccountId);

            var customer = services.Customers.Save(new Customer { Name = "زبون الشاشة", OpeningDebtMinor = 800 }, admin.Id);
            var unpaid = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = customer.Id,
                PaidAmountMinor = 0,
                Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });
            using var invoice = new CustomerPaymentDialog(services, customer, unpaid);
            invoice.SetMethodForTests(PaymentMethods.BankTransfer);
            invoice.SetAccountForTests(bank.Id);
            invoice.SaveForTests();
            var invoicePayment = services.Sales.GetPaymentsForCustomer(customer.Id).Single(p => p.AmountMinor == 1000);
            Assert.Equal(bank.Id, invoicePayment.FinancialAccountId);
            Assert.Equal(admin.Id, invoicePayment.RecordedByUserId);

            var opening = services.CustomerAccounts.GetAccount(customer.Id).OpeningDebt!;
            using var openingDialog = new CustomerPaymentDialog(services, customer, opening);
            openingDialog.SetMethodForTests(PaymentMethods.BankTransfer);
            openingDialog.SetAccountForTests(bank.Id);
            openingDialog.SaveForTests();
            var openingPayment = services.Sales.GetPaymentsForCustomer(customer.Id).Single(p => p.AmountMinor == 800);
            Assert.Equal(bank.Id, openingPayment.FinancialAccountId);

            using var collect = new CustomerDebtCollectionControl(services);
            collect.SearchForTests("لا يوجد");
            Assert.Equal("fin-1110", collect.FinancialAccountId);
            collect.SetMethodForTests(PaymentMethods.BankTransfer);
            Assert.Contains(bank.NameAr, collect.AccountNames);
            collect.SetAccountForTests(bank.Id);
            Assert.Equal(bank.Id, collect.FinancialAccountId);

            services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
            {
                CountedCashMinor = 2_000,
                ActingUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D")
            });
            using var receipt = new CashVoucherForm(services, CashVoucherTypes.Receipt) { SuppressDialogsForTests = true };
            Assert.True(receipt.AccountSelectorVisible);
            receipt.SetMethodForTests(PaymentMethods.BankTransfer);
            receipt.SetAccountForTests(bank.Id);
            receipt.SetCategoryForTests("قياس ضغط");
            receipt.SetAmountForTests(5);
            receipt.SetDescriptionForTests("ضغط");
            receipt.SaveForTests();
            Assert.Equal(bank.Id, receipt.PostedVoucher!.FinancialAccountId);

            using var payment = new CashVoucherForm(services, CashVoucherTypes.Payment) { SuppressDialogsForTests = true };
            Assert.True(payment.AccountSelectorVisible);
            payment.SetMethodForTests(PaymentMethods.BankTransfer);
            payment.SetAccountForTests(bank.Id);
            payment.SetCategoryForTests("إيجار");
            payment.SetAmountForTests(3);
            payment.SetDescriptionForTests("صرف بنك");
            payment.SaveForTests();
            Assert.Equal(bank.Id, payment.PostedVoucher!.FinancialAccountId);
            using var transfer = new CashVoucherForm(services, CashVoucherTypes.Transfer);
            Assert.False(transfer.AccountSelectorVisible);
        });
    }

    [Fact]
    public void OutgoingScreens_ShowCompatibleAccounts_AndPassTheSelectedId()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var bank = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
            {
                NameAr = "بنك الصادر",
                Kind = FinancialAccountKinds.Bank,
                OpeningBalanceMinor = 20_000,
                AllowNegativeBalance = true,
                ClientRequestId = Guid.NewGuid().ToString("D"),
                ActingUserId = admin.Id
            });
            services.Cashbox.ConfirmOpening(new OpeningConfirmRequest
            {
                CountedCashMinor = 10_000,
                ActingUserId = admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D")
            });

            var supplier = services.Suppliers.Save(new Supplier { Name = "مورد الشاشة", OpeningBalanceMinor = 2_000 }, admin.Id);
            var opening = services.SupplierAccounts.GetOpeningBalance(supplier.Id)!;
            using (var openingDialog = new SupplierPaymentDialog(services, supplier, opening))
            {
                Assert.True(openingDialog.AccountSelectorEnabled);
                Assert.Equal("fin-1110", openingDialog.FinancialAccountId);
                openingDialog.SetMethodForTests(PaymentMethods.BankTransfer);
                Assert.Contains(bank.NameAr, openingDialog.AccountNamesForTests);
                openingDialog.SetAccountForTests(bank.Id);
                Assert.Equal(bank.Id, openingDialog.FinancialAccountId);
                openingDialog.SetAmountForTests(5);
                openingDialog.SaveForTests();
            }
            Assert.Equal(bank.Id, services.Purchases.GetSupplierAccount(supplier.Id).Payments.First().FinancialAccountId);

            var invoiceMedicine = services.Medicines.Save(new Medicine { ArabicName = "دواء فاتورة مورد", SalePriceMinor = 800, IsActive = true }, admin.Id);
            var unpaidInvoice = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id,
                RecordedByUserId = admin.Id,
                PaidAmountMinor = 0,
                Items =
                [
                    new PurchaseCreateItemRequest
                    {
                        MedicineId = invoiceMedicine.Id,
                        BatchNumber = "INV",
                        ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                        Quantity = 1,
                        UnitCostMinor = 800
                    }
                ]
            });
            using (var invoiceDialog = new SupplierPaymentDialog(services, supplier, unpaidInvoice))
            {
                invoiceDialog.SetMethodForTests(PaymentMethods.BankTransfer);
                invoiceDialog.SetAccountForTests(bank.Id);
                invoiceDialog.SetAmountForTests(4);
                invoiceDialog.SaveForTests();
            }
            Assert.Equal(bank.Id, services.Purchases.GetSupplierAccount(supplier.Id).Payments.First(p => p.AmountMinor == 400).FinancialAccountId);

            using var purchases = new PurchasesControl(services);
            purchases.RefreshData();
            Assert.False(purchases.AccountSelectorEnabled);
            Assert.Null(purchases.FinancialAccountId);
            purchases.SetPaidForTests(10);
            Assert.True(purchases.AccountSelectorEnabled);
            Assert.Equal("fin-1110", purchases.FinancialAccountId);
            purchases.SetPaymentMethodForTests(PaymentMethods.BankTransfer);
            Assert.Contains(bank.NameAr, purchases.AccountNamesForTests);
            purchases.SetAccountForTests(bank.Id);
            Assert.Equal(bank.Id, purchases.FinancialAccountId);
            purchases.SetPaidForTests(0);
            Assert.False(purchases.AccountSelectorEnabled);
            Assert.Null(purchases.FinancialAccountId);

            var medicine = services.Medicines.Save(new Medicine { ArabicName = "دواء صادر", Barcode = "445566", SalePriceMinor = 1000, IsActive = true }, admin.Id);
            services.Medicines.AddOrAdjustBatch(medicine.Id, "OUT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 8, 100, StockMovementTypes.PurchaseIn, null, admin.Id);
            var paidSale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });
            using (var saleReturn = new SaleReturnForm(services, paidSale.Id))
            {
                saleReturn.SetQuantities(paidSale.Items[0].Id, 1, 0);
                Assert.True(saleReturn.AccountSelectorEnabled);
                saleReturn.SelectRefundMethod(PaymentMethods.BankTransfer);
                Assert.True(saleReturn.AccountSelectorEnabled);
                Assert.Contains(bank.NameAr, saleReturn.AccountNamesForTests);
                saleReturn.SetAccountForTests(bank.Id);
                Assert.Equal(bank.Id, saleReturn.FinancialAccountId);
                saleReturn.ReturnReason = "رد بنك";
                saleReturn.ConfirmForTests = _ => true;
                saleReturn.RequestPost();
                Assert.StartsWith("RET-", saleReturn.PostedReturnNumber);
            }
            Assert.Equal(bank.Id, services.SalesCheckout.GetSaleReturnWorkspace(paidSale.Id)!.Returns.Single().FinancialAccountId);

            var unpaidCustomer = services.Customers.Save(new Customer { Name = "دين الشاشة" }, admin.Id);
            var unpaidSale = services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                CustomerId = unpaidCustomer.Id,
                PaidAmountMinor = 0,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });
            using (var debtReturn = new SaleReturnForm(services, unpaidSale.Id))
            {
                debtReturn.SetQuantities(unpaidSale.Items[0].Id, 1, 0);
                Assert.Equal(0, debtReturn.PreviewRefundMinor);
                Assert.False(debtReturn.AccountSelectorEnabled);
                Assert.Null(debtReturn.FinancialAccountId);
            }

            services.SalesCheckout.CompleteSale(new SaleCheckoutRequest
            {
                CashierUserId = admin.Id,
                PaidAmountMinor = 1000,
                Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
            });
            using (var quick = new QuickSaleReturnControl(services))
            {
                Assert.False(quick.AccountSelectorEnabled);
                quick.Search("445566");
                quick.SetQuantities(medicine.Id, 1, 0);
                quick.SelectRefundMethod(PaymentMethods.BankTransfer);
                Assert.True(quick.AccountSelectorEnabled);
                Assert.Contains(bank.NameAr, quick.AccountNamesForTests);
                quick.SetAccountForTests(bank.Id);
                Assert.Equal(bank.Id, quick.FinancialAccountId);
            }

            var purchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id,
                RecordedByUserId = admin.Id,
                PaidAmountMinor = 400,
                PaymentMethod = PaymentMethods.Cash,
                Items =
                [
                    new PurchaseCreateItemRequest
                    {
                        MedicineId = medicine.Id,
                        BatchNumber = "PR",
                        ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                        Quantity = 2,
                        UnitCostMinor = 200
                    }
                ]
            });
            using var purchaseReturn = new PurchaseReturnForm(services, purchase.Id);
            purchaseReturn.SetReturnQuantity(0, 1);
            purchaseReturn.SelectRefundMethod(PaymentMethods.BankTransfer);
            Assert.True(purchaseReturn.AccountSelectorEnabled);
            Assert.Contains(bank.NameAr, purchaseReturn.AccountNamesForTests);
            purchaseReturn.SetAccountForTests(bank.Id);
            Assert.Equal(bank.Id, purchaseReturn.FinancialAccountId);

            var unpaidReturnPurchase = services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id,
                RecordedByUserId = admin.Id,
                PaidAmountMinor = 0,
                Items =
                [
                    new PurchaseCreateItemRequest
                    {
                        MedicineId = medicine.Id,
                        BatchNumber = "PR0",
                        ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                        Quantity = 1,
                        UnitCostMinor = 200
                    }
                ]
            });
            using var zeroPurchaseReturn = new PurchaseReturnForm(services, unpaidReturnPurchase.Id);
            zeroPurchaseReturn.SetReturnQuantity(0, 1);
            Assert.False(zeroPurchaseReturn.AccountSelectorEnabled);
            Assert.Null(zeroPurchaseReturn.FinancialAccountId);
        });
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_fa_ui_{Guid.NewGuid():N}.db");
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
        thread.Join();
        Assert.Null(failure);
        try { File.Delete(dbPath); } catch { }
    }
}
