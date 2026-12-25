using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Phase 4C: outgoing payments and refunds can select a financial account.</summary>
public sealed class FinancialAccountOutgoingSelectionTests
{
    [Fact]
    public void OutgoingPermissions_CanListPaymentAccounts_AndCannotManageAccounts()
    {
        using var fx = new TestDatabaseFixture();
        var service = Accounts(fx);
        var transfers = new FinancialTransferService(new FinancialTransferRepository(fx.Factory, fx.UnitOfWork));

        foreach (var tab in new[] { AppNavKeys.Purchases, AppNavKeys.Suppliers })
        {
            var user = fx.Users.Create("out-" + tab, "1234", "موظف", UserRoles.Cashier, allowedTabs: tab, actingUserId: fx.Admin.Id);
            var cash = service.ListForPayment(user, PaymentMethods.Cash);
            Assert.Single(cash);
            Assert.Equal("fin-1110", cash[0].Id);
            Assert.ThrowsAny<Exception>(() => service.List(user));
            Assert.ThrowsAny<Exception>(() => service.GetHistory(user, "fin-1110"));
            Assert.False(FinancialAccountService.CanManage(user));
            Assert.False(FinancialTransferService.CanTransfer(user));
        }

        var adminReturns = fx.Users.Create("ret-admin", "1234", "مدير مرتجع", UserRoles.Admin, allowedTabs: AppNavKeys.Dashboard, actingUserId: fx.Admin.Id);
        Assert.Single(service.ListForPayment(adminReturns, PaymentMethods.Cash));
        Assert.ThrowsAny<Exception>(() => service.List(adminReturns));

        var inventory = fx.Users.Create("inv-out", "1234", "مخزون", UserRoles.Cashier, allowedTabs: AppNavKeys.Inventory, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => service.ListForPayment(inventory, PaymentMethods.Cash));

        var posCashier = fx.Users.Create("pos-keep", "1234", "كاشير", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        Assert.Single(service.ListForPayment(posCashier, PaymentMethods.Cash));

        var purchasesUser = fx.Users.Create("purch-filter", "1234", "مشتريات", UserRoles.Cashier, allowedTabs: AppNavKeys.Purchases, actingUserId: fx.Admin.Id);
        var extraCash = Create(fx, "درج إضافي صادر", FinancialAccountKinds.Cash, opening: 1_000);
        var wallet = Create(fx, "محفظة صادرة", FinancialAccountKinds.Wallet);
        var purchaseCash = service.ListForPayment(purchasesUser, PaymentMethods.Cash);
        Assert.Equal(["fin-1110"], purchaseCash.Select(a => a.Id));
        Assert.DoesNotContain(purchaseCash, a => a.Id == extraCash.Id);
        var transferAccounts = service.ListForPayment(purchasesUser, PaymentMethods.BankTransfer);
        Assert.Contains(transferAccounts, a => a.Id == "fin-1120" && a.IsDefault);
        Assert.Contains(transferAccounts, a => a.Id == wallet.Id);
        Assert.DoesNotContain(transferAccounts, a => a.Kind is FinancialAccountKinds.Card or FinancialAccountKinds.Cash);

        var bank = Create(fx, "بنك ممنوع", FinancialAccountKinds.Bank);
        Assert.Throws<InvalidOperationException>(() => service.Create(new FinancialAccountCreateRequest
        {
            NameAr = "ممنوع",
            Kind = FinancialAccountKinds.Bank,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = posCashier.Id
        }));
        Assert.Throws<InvalidOperationException>(() => transfers.Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = "fin-1110",
            ToFinancialAccountId = bank.Id,
            AmountMinor = 100,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = posCashier.Id
        }));
    }

    [Fact]
    public void SelectedAccounts_PostForAllSixOutgoingWorkflows_AndDefaultsKeepLegacyCodes()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 20_000);
        var bank = Create(fx, "بنك الصرف", FinancialAccountKinds.Bank, opening: 8_000);
        var accounts = new SupplierAccountService(fx.Suppliers, fx.Purchases);
        var cashbox = Box(fx);

        var (supplier, unpaid) = UnpaidPurchase(fx, 2_000);
        var invoicePay = accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 500, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: bank.Id);
        Assert.Equal(bank.Id, invoicePay.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, invoicePay.RecordedByUserId);
        AssertJournal(fx, JournalSourceTypes.PurchasePayment, invoicePay.Id, bank.AccountCode, debit: false);

        var openingSupplier = fx.SaveSupplier(new Supplier { Name = "مورد افتتاحي", OpeningBalanceMinor = 3_000 });
        var opening = accounts.GetOpeningBalance(openingSupplier.Id)!;
        var openingPay = accounts.CollectPaymentForOpeningBalance(
            openingSupplier.Id, opening.Id, 400, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: bank.Id);
        Assert.Equal(bank.Id, openingPay.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.PurchasePayment, openingPay.Id, bank.AccountCode, debit: false);

        var paidPurchase = PaidPurchase(fx, 1_500, PaymentMethods.BankTransfer, bank.Id);
        using (var conn = fx.Factory.OpenConnection())
        {
            var paymentId = Text(conn, "SELECT PaymentId FROM PurchasePaymentAllocations WHERE PurchaseId = @Id LIMIT 1;", paidPurchase.Id);
            Assert.Equal(bank.Id, Text(conn, "SELECT FinancialAccountId FROM PurchasePayments WHERE Id = @Id;", paymentId));
            Assert.Equal(bank.AccountCode, MoneyCode(conn, JournalSourceTypes.PurchasePayment, paymentId, debit: false));
        }

        var voucher = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 300,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            CategoryId = "cat-rent",
            Description = "إيجار",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal(bank.Id, voucher.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, voucher.ResponsibleUserId);
        AssertJournal(fx, JournalSourceTypes.CashVoucher, voucher.Id, bank.AccountCode, debit: false);

        var defaultVoucher = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 200,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-rent",
            Description = "افتراضي",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal("fin-1110", defaultVoucher.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.CashVoucher, defaultVoucher.Id, AccountCodes.Cash, debit: false);

        var med = Seed(fx);
        var sale = SellPaid(fx, med);
        var saleReturn = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "رد بنك",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(bank.Id, saleReturn.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.SaleReturn, saleReturn.Id, bank.AccountCode, debit: false);

        var quickMed = Seed(fx, "سريع");
        SellPaid(fx, quickMed);
        var quick = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "رد سريع",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = quickMed.Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(bank.Id, quick.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.QuickSaleReturn, quick.Id, bank.AccountCode, debit: false);

        var returnPurchase = PaidPurchase(fx, 800, PaymentMethods.Cash, null);
        var item = Assert.Single(fx.Purchases.GetById(returnPurchase.Id)!.Items);
        var purchaseReturn = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = returnPurchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "استرداد بنك",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = item.Id, Quantity = 1 }]
        });
        Assert.True(purchaseReturn.RefundMinor > 0);
        Assert.Equal(bank.Id, purchaseReturn.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.PurchaseReturn, purchaseReturn.Id, bank.AccountCode, debit: true);

        var zeroPaid = PaidPurchase(fx, 700, PaymentMethods.Cash, null, paid: 0);
        using (var conn = fx.Factory.OpenConnection())
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM PurchasePaymentAllocations WHERE PurchaseId = @Id;", zeroPaid.Id));

        var unpaidSale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = fx.SaveCustomer(new Customer { Name = "دين مرتجع" }).Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var debtReturn = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = unpaidSale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "إلغاء دين",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = unpaidSale.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(0, debtReturn.RefundMinor);
        Assert.True(string.IsNullOrEmpty(debtReturn.FinancialAccountId));
    }

    [Fact]
    public void InactiveIncompatibleAndNegativeAccounts_RollBack_SupplierRefundsStayInbound_AndReplayKeepsAccount()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 5_000);
        var live = Create(fx, "بنك حي", FinancialAccountKinds.Bank, opening: 4_000);
        var other = Create(fx, "بنك آخر", FinancialAccountKinds.Bank, opening: 4_000);
        var empty = Create(fx, "بنك فارغ", FinancialAccountKinds.Bank, opening: 0, allowNegative: false);
        var stopped = Create(fx, "بنك موقوف", FinancialAccountKinds.Bank, opening: 0);
        Accounts(fx).Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = stopped.Id,
            ExpectedRowVersion = stopped.RowVersion,
            ActingUserId = fx.Admin.Id
        });
        var accounts = new SupplierAccountService(fx.Suppliers, fx.Purchases);
        var (supplier, unpaid) = UnpaidPurchase(fx, 2_000);
        var paymentsBefore = Count(fx, "PurchasePayments");
        var journalsBefore = Count(fx, "JournalEntries");

        var inactive = Assert.Throws<InvalidOperationException>(() => accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 200, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: stopped.Id));
        Assert.Equal(FinancialAccountPaymentRules.InactiveMessage, inactive.Message);

        var mismatch = Assert.Throws<InvalidOperationException>(() => accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 200, PaymentMethods.Card, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: live.Id));
        Assert.Equal(FinancialAccountPaymentRules.KindMismatchMessage, mismatch.Message);

        var negative = Assert.Throws<InvalidOperationException>(() => accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 200, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: empty.Id));
        Assert.Contains("لا يسمح برصيد سالب", negative.Message);

        Assert.Equal(paymentsBefore, Count(fx, "PurchasePayments"));
        Assert.Equal(journalsBefore, Count(fx, "JournalEntries"));
        Assert.Equal(2_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);

        var allowed = Create(fx, "بنك سالب", FinancialAccountKinds.Bank, opening: 0, allowNegative: true);
        var paid = accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 200, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: allowed.Id);
        Assert.Equal(allowed.Id, paid.FinancialAccountId);

        var requestId = Guid.NewGuid().ToString("D");
        var first = accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 300, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: requestId, financialAccountId: live.Id);
        var replay = accounts.CollectPaymentForPurchase(
            supplier.Id, unpaid.Id, 300, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: requestId, financialAccountId: other.Id);
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(live.Id, replay.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, replay.RecordedByUserId);

        var receive = PaidPurchase(fx, 900, PaymentMethods.Cash, null, paid: 0);
        var receiveBefore = Count(fx, "Purchases");
        Assert.Throws<InvalidOperationException>(() => fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 900,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = stopped.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = Seed(fx, "رفض استلام").Id,
                    BatchNumber = "RX",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = 900
                }
            ]
        }));
        Assert.Equal(receiveBefore, Count(fx, "Purchases"));
        Assert.Equal(1, BatchQty(fx, receive.Items[0].MedicineId));

        var saleMed = Seed(fx, "مرتجع سالب");
        var sale = SellPaid(fx, saleMed);
        var stockBefore = BatchQty(fx, saleMed.Id);
        Assert.Throws<InvalidOperationException>(() => fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "رصيد غير كاف",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = empty.Id,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        }));
        Assert.Equal(stockBefore, BatchQty(fx, saleMed.Id));
        Assert.Empty(fx.Sales.GetSaleReturnWorkspace(sale.Id)!.Returns);

        var inboundPurchase = PaidPurchase(fx, 600, PaymentMethods.Cash, null);
        var inboundItem = Assert.Single(fx.Purchases.GetById(inboundPurchase.Id)!.Items);
        var inbound = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = inboundPurchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "استرداد وارد",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = empty.Id,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = inboundItem.Id, Quantity = 1 }]
        });
        Assert.Equal(empty.Id, inbound.FinancialAccountId);
        Assert.True(inbound.RefundMinor > 0);
        AssertJournal(fx, JournalSourceTypes.PurchaseReturn, inbound.Id, empty.AccountCode, debit: true);

        var transfer = Box(fx).PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Transfer,
            AmountMinor = 100,
            CashToBank = true,
            Description = "إيداع",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.True(string.IsNullOrEmpty(transfer.FinancialAccountId));
    }

    [Fact]
    public void ZeroRefundsNeedNoAccount_OutgoingFailuresRollBack_AndReplayKeepsOriginalAccount()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 8_000);
        var live = Create(fx, "بنك إعادة", FinancialAccountKinds.Bank, opening: 6_000);
        var other = Create(fx, "بنك بديل", FinancialAccountKinds.Bank, opening: 6_000);
        var stopped = Create(fx, "بنك موقف صرف", FinancialAccountKinds.Bank, opening: 0);
        Accounts(fx).Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = stopped.Id,
            ExpectedRowVersion = stopped.RowVersion,
            ActingUserId = fx.Admin.Id
        });

        var unpaid = UnpaidPurchase(fx, 500);
        var unpaidItem = Assert.Single(fx.Purchases.GetById(unpaid.Purchase.Id)!.Items);
        var debtPurchaseReturn = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = unpaid.Purchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "إلغاء دين مورد",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = unpaidItem.Id, Quantity = 1 }]
        });
        Assert.Equal(0, debtPurchaseReturn.RefundMinor);
        Assert.True(string.IsNullOrEmpty(debtPurchaseReturn.FinancialAccountId));

        var quickMed = Seed(fx, "سريع صفر");
        SellPaid(fx, quickMed);
        var unpaidCustomer = fx.SaveCustomer(new Customer { Name = "دين سريع" });
        var creditMed = Seed(fx, "دين قائم");
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = unpaidCustomer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = creditMed.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var zeroQuick = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "خصم دين سريع",
            ApplyDebtCancellation = true,
            CustomerId = unpaidCustomer.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = quickMed.Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(0, zeroQuick.RefundMinor);
        Assert.True(string.IsNullOrEmpty(zeroQuick.FinancialAccountId));

        var vouchersBefore = Count(fx, "CashVouchers");
        var journalsBefore = Count(fx, "JournalEntries");
        var voucherFail = Assert.Throws<InvalidOperationException>(() => Box(fx).PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 150,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = stopped.Id,
            CategoryId = "cat-rent",
            Description = "موقوف",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
        Assert.Equal(FinancialAccountPaymentRules.InactiveMessage, voucherFail.Message);
        Assert.Equal(vouchersBefore, Count(fx, "CashVouchers"));
        Assert.Equal(journalsBefore, Count(fx, "JournalEntries"));

        var voucherRequestId = Guid.NewGuid().ToString("D");
        var firstVoucher = Box(fx).PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 150,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = live.Id,
            CategoryId = "cat-rent",
            Description = "إعادة سند",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = voucherRequestId
        });
        var replayVoucher = Box(fx).PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 150,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = other.Id,
            CategoryId = "cat-rent",
            Description = "إعادة سند",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = voucherRequestId
        });
        Assert.Equal(firstVoucher.Id, replayVoucher.Id);
        Assert.Equal(live.Id, replayVoucher.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, replayVoucher.ResponsibleUserId);

        var saleMed = Seed(fx, "مرتجع إعادة");
        var sale = SellPaid(fx, saleMed);
        var saleRequestId = Guid.NewGuid().ToString("D");
        var firstReturn = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = saleRequestId,
            Reason = "إعادة مرتجع",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = live.Id,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });
        var replayReturn = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = saleRequestId,
            Reason = "إعادة مرتجع",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = other.Id,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal(firstReturn.Id, replayReturn.Id);
        Assert.Equal(live.Id, replayReturn.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, replayReturn.RecordedByUserId);

        var quickPaid = Seed(fx, "سريع رفض");
        SellPaid(fx, quickPaid);
        var quickStock = BatchQty(fx, quickPaid.Id);
        Assert.Throws<InvalidOperationException>(() => fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "حساب موقوف",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = stopped.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = quickPaid.Id, ResellableQuantity = 1 }]
        }));
        Assert.Equal(quickStock, BatchQty(fx, quickPaid.Id));

        var returnPurchase = PaidPurchase(fx, 400, PaymentMethods.Cash, null);
        var returnItem = Assert.Single(fx.Purchases.GetById(returnPurchase.Id)!.Items);
        var purchaseReturnId = Guid.NewGuid().ToString("D");
        var firstPurchaseReturn = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = returnPurchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = purchaseReturnId,
            Reason = "إعادة استرداد",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = live.Id,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = returnItem.Id, Quantity = 1 }]
        });
        var replayPurchaseReturn = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = returnPurchase.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = purchaseReturnId,
            Reason = "إعادة استرداد",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = other.Id,
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = returnItem.Id, Quantity = 1 }]
        });
        Assert.Equal(firstPurchaseReturn.Id, replayPurchaseReturn.Id);
        Assert.Equal(live.Id, replayPurchaseReturn.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, replayPurchaseReturn.RecordedByUserId);
        AssertJournal(fx, JournalSourceTypes.PurchaseReturn, firstPurchaseReturn.Id, live.AccountCode, debit: true);
    }

    private static FinancialAccountService Accounts(TestDatabaseFixture fx) =>
        new(new FinancialAccountRepository(fx.Factory, fx.UnitOfWork), new AccountingReportRepository(fx.Factory));

    private static CashboxRepository Box(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static void Open(TestDatabaseFixture fx, long counted) =>
        Box(fx).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });

    private static FinancialAccount Create(TestDatabaseFixture fx, string name, string kind, long opening = 0, bool allowNegative = true) =>
        Accounts(fx).Create(new FinancialAccountCreateRequest
        {
            NameAr = name,
            Kind = kind,
            OpeningBalanceMinor = opening,
            AllowNegativeBalance = allowNegative,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = fx.Admin.Id
        });

    private static Medicine Seed(TestDatabaseFixture fx, string name = "صنف صادر")
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = name, SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "OUT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 100, StockMovementTypes.Adjustment);
        return med;
    }

    private static Sale SellPaid(TestDatabaseFixture fx, Medicine med) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.Cash,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });

    private static (Supplier Supplier, Purchase Purchase) UnpaidPurchase(TestDatabaseFixture fx, long cost)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "مشتريات صادرة", SalePriceMinor = cost });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد صادر" });
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 0,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "UP",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = cost
                }
            ]
        });
        return (supplier, purchase);
    }

    private static Purchase PaidPurchase(TestDatabaseFixture fx, long cost, string method, string? accountId, long? paid = null)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "مشتريات مدفوعة " + cost, SalePriceMinor = cost });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد مدفوع " + cost });
        return fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = paid ?? cost,
            PaymentMethod = method,
            FinancialAccountId = accountId,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "PD1",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = cost
                }
            ]
        });
    }

    private static void AssertJournal(TestDatabaseFixture fx, string sourceType, string sourceId, string code, bool debit)
    {
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(code, MoneyCode(conn, sourceType, sourceId, debit));
    }

    private static string MoneyCode(SqliteConnection conn, string sourceType, string sourceId, bool debit)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.Code FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE e.SourceType = @Type AND e.SourceId = @Id
              AND ((@Debit = 1 AND l.DebitMinor > 0 AND a.Type = 'Asset' AND a.Code NOT IN ('1200','1300'))
                OR (@Debit = 0 AND l.CreditMinor > 0 AND a.Type = 'Asset' AND a.Code NOT IN ('1200','1300')))
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Type", sourceType);
        cmd.Parameters.AddWithValue("@Id", sourceId);
        cmd.Parameters.AddWithValue("@Debit", debit ? 1 : 0);
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static int BatchQty(TestDatabaseFixture fx, string medicineId) =>
        fx.Medicines.GetBatchesForMedicine(medicineId, includeEmpty: true).Sum(batch => batch.QuantityRemaining);

    private static long Count(TestDatabaseFixture fx, string table)
    {
        using var conn = fx.Factory.OpenConnection();
        return Scalar(conn, $"SELECT COUNT(*) FROM {table};");
    }

    private static long Scalar(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null) cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string Text(SqliteConnection conn, string sql, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }
}
