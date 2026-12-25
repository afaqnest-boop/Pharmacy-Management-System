using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Phase 4B: cashiers can list eligible inbound payment accounts without account-management access.</summary>
public sealed class FinancialAccountSelectionTests
{
    [Fact]
    public void Cashier_CanListPaymentAccounts_WithEachInboundPermission_AndCannotManage()
    {
        using var fx = new TestDatabaseFixture();
        var service = Accounts(fx);
        var transfers = new FinancialTransferService(new FinancialTransferRepository(fx.Factory, fx.UnitOfWork));
        foreach (var tab in new[] { AppNavKeys.Pos, AppNavKeys.Customers, AppNavKeys.DebtCollection, AppNavKeys.Cashbox })
        {
            var cashier = fx.Users.Create("c-" + tab, "1234", "كاشير", UserRoles.Cashier, allowedTabs: tab, actingUserId: fx.Admin.Id);
            var cash = service.ListForPayment(cashier, PaymentMethods.Cash);
            Assert.Single(cash);
            Assert.Equal("fin-1110", cash[0].Id);
            Assert.True(cash[0].IsDefault);
            Assert.Equal(AccountCodes.Cash, cash[0].AccountCode);
            Assert.False(string.IsNullOrWhiteSpace(cash[0].NameAr));
            Assert.Equal(FinancialAccountKinds.Cash, cash[0].Kind);
        }

        var posCashier = fx.Users.Create("pos-only", "1234", "كاشير بيع", UserRoles.Cashier, allowedTabs: AppNavKeys.Pos, actingUserId: fx.Admin.Id);
        var inventory = fx.Users.Create("inv-only", "1234", "مخزون", UserRoles.Cashier, allowedTabs: AppNavKeys.Inventory, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => service.ListForPayment(inventory, PaymentMethods.Cash));
        Assert.ThrowsAny<Exception>(() => service.List(posCashier));
        Assert.ThrowsAny<Exception>(() => service.GetHistory(posCashier, "fin-1110"));
        Assert.Throws<InvalidOperationException>(() => service.Create(new FinancialAccountCreateRequest
        {
            NameAr = "ممنوع",
            Kind = FinancialAccountKinds.Bank,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = posCashier.Id
        }));
        var bank = Create(fx, "بنك", FinancialAccountKinds.Bank);
        Assert.Throws<InvalidOperationException>(() => service.Update(new FinancialAccountUpdateRequest
        {
            Id = bank.Id,
            NameAr = "تعديل",
            ExpectedRowVersion = bank.RowVersion,
            ActingUserId = posCashier.Id
        }));
        Assert.Throws<InvalidOperationException>(() => service.Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = bank.Id,
            ExpectedRowVersion = bank.RowVersion,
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
        Assert.False(FinancialAccountService.CanManage(posCashier));
        Assert.False(FinancialTransferService.CanTransfer(posCashier));
    }

    [Fact]
    public void ListForPayment_FiltersByMethod_ExcludesInactiveAndExtraCash_AndSelectsDefault()
    {
        using var fx = new TestDatabaseFixture();
        var service = Accounts(fx);
        var bank = Create(fx, "بنك إضافي", FinancialAccountKinds.Bank);
        var wallet = Create(fx, "محفظة", FinancialAccountKinds.Wallet);
        var card = Create(fx, "بطاقة إضافية", FinancialAccountKinds.Card);
        var other = Create(fx, "أخرى إضافية", FinancialAccountKinds.Other);
        var extraCash = Create(fx, "درج إضافي", FinancialAccountKinds.Cash, opening: 1_000);
        var stopped = Create(fx, "بنك موقوف", FinancialAccountKinds.Bank);
        service.Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = stopped.Id,
            ExpectedRowVersion = stopped.RowVersion,
            ActingUserId = fx.Admin.Id
        });

        var cash = service.ListForPayment(fx.Admin, PaymentMethods.Cash);
        Assert.Equal(["fin-1110"], cash.Select(a => a.Id));
        Assert.DoesNotContain(cash, a => a.Id == extraCash.Id);

        var transfer = service.ListForPayment(fx.Admin, PaymentMethods.BankTransfer);
        Assert.Contains(transfer, a => a.Id == "fin-1120" && a.IsDefault);
        Assert.Contains(transfer, a => a.Id == bank.Id);
        Assert.Contains(transfer, a => a.Id == wallet.Id);
        Assert.DoesNotContain(transfer, a => a.Id == stopped.Id);
        Assert.DoesNotContain(transfer, a => a.Kind is FinancialAccountKinds.Card or FinancialAccountKinds.Cash);
        Assert.Equal(0, FinancialAccountPaymentRules.PreferredIndex(transfer));
        Assert.True(transfer[0].IsDefault);

        var cards = service.ListForPayment(fx.Admin, PaymentMethods.Card);
        Assert.Contains(cards, a => a.Id == "fin-1130" && a.IsDefault);
        Assert.Contains(cards, a => a.Id == card.Id);
        Assert.All(cards, a => Assert.Equal(FinancialAccountKinds.Card, a.Kind));

        var others = service.ListForPayment(fx.Admin, PaymentMethods.Other);
        Assert.Contains(others, a => a.Id == "fin-1140" && a.IsDefault);
        Assert.Contains(others, a => a.Id == other.Id);

        Assert.Equal(0, FinancialAccountPaymentRules.PreferredIndex(cash));
        Assert.Equal(-1, FinancialAccountPaymentRules.PreferredIndex(
        [
            new PaymentAccountOption { Id = "a", NameAr = "أ", IsDefault = false },
            new PaymentAccountOption { Id = "b", NameAr = "ب", IsDefault = false }
        ]));
        Assert.Empty(service.ListForPayment(fx.Admin, "MissingMethod"));
    }

    [Fact]
    public void SelectedAccounts_PostToTheirLedger_AndDefaultsKeepLegacyCodes()
    {
        using var fx = new TestDatabaseFixture();
        var bank = Create(fx, "بنك التحصيل", FinancialAccountKinds.Bank);
        var med = Seed(fx);
        var sale = fx.Sales.CompleteSale(Checkout(fx, med, PaymentMethods.BankTransfer, bank.Id, paid: 1000));
        AssertJournal(fx, JournalSourceTypes.SalePayment, PaymentId(fx, sale.Id), bank.AccountCode, debit: true);

        var legacy = fx.Sales.CompleteSale(Checkout(fx, med, PaymentMethods.Cash, financialAccountId: null, paid: 1000));
        AssertJournal(fx, JournalSourceTypes.SalePayment, PaymentId(fx, legacy.Id), AccountCodes.Cash, debit: true);

        var customer = fx.SaveCustomer(new Customer { Name = "فاتورة", OpeningDebtMinor = 2_000 });
        var unpaid = fx.Sales.CompleteSale(Checkout(fx, med, PaymentMethods.Cash, null, paid: 0, customer.Id));
        var invoicePay = Customers(fx).CollectPaymentForSale(
            customer.Id, unpaid.Id, 1000, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: bank.Id);
        Assert.Equal(bank.Id, invoicePay.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, invoicePay.RecordedByUserId);
        AssertJournal(fx, JournalSourceTypes.SalePayment, invoicePay.Id, bank.AccountCode, debit: true);

        var opening = fx.Sales.GetCustomerAccount(customer.Id).OpeningDebt!;
        var openingPay = Customers(fx).CollectPaymentForOpeningDebt(
            customer.Id, opening.Id, 500, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: bank.Id);
        Assert.Equal(bank.Id, openingPay.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.SalePayment, openingPay.Id, bank.AccountCode, debit: true);

        var collector = fx.SaveCustomer(new Customer { Name = "تحصيل", OpeningDebtMinor = 1_000 });
        var olderSale = fx.Sales.CompleteSale(Checkout(fx, med, PaymentMethods.Cash, null, paid: 0, collector.Id));
        var collected = Customers(fx).CollectOutstandingDebt(
            collector.Id, 1_000, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: Guid.NewGuid().ToString("D"), financialAccountId: bank.Id);
        Assert.Equal(bank.Id, collected.FinancialAccountId);
        Assert.Contains(collected.Allocations, a => a.OpeningDebtId is not null);
        Assert.DoesNotContain(collected.Allocations, a => a.SaleId == olderSale.Id);
        AssertJournal(fx, JournalSourceTypes.SalePayment, collected.Id, bank.AccountCode, debit: true);

        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 5_000,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        foreach (var category in new[] { "cat-inj", "cat-bp", "cat-svc" })
        {
            var voucher = cashbox.PostVoucher(new CashVoucherRequest
            {
                VoucherType = CashVoucherTypes.Receipt,
                AmountMinor = 300,
                PaymentMethod = PaymentMethods.BankTransfer,
                FinancialAccountId = bank.Id,
                CategoryId = category,
                Description = category,
                ActingUserId = fx.Admin.Id,
                ClientRequestId = Guid.NewGuid().ToString("D")
            });
            Assert.Equal(bank.Id, voucher.FinancialAccountId);
            Assert.Equal(fx.Admin.Id, voucher.ResponsibleUserId);
            AssertJournal(fx, JournalSourceTypes.CashVoucher, voucher.Id, bank.AccountCode, debit: true);
            using var conn = fx.Factory.OpenConnection();
            Assert.Equal(1L, Scalar(conn, """
                SELECT COUNT(*) FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE e.SourceType = 'CashVoucher' AND e.SourceId = @Id AND a.Code = '4200' AND l.CreditMinor = 300;
                """, voucher.Id));
        }

        var cashReceipt = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 200,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-svc",
            Description = "افتراضي",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal("fin-1110", cashReceipt.FinancialAccountId);
        AssertJournal(fx, JournalSourceTypes.CashVoucher, cashReceipt.Id, AccountCodes.Cash, debit: true);

        var transfer = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Transfer,
            AmountMinor = 100,
            CashToBank = true,
            Description = "إيداع",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.True(string.IsNullOrEmpty(transfer.FinancialAccountId));
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(AccountCodes.Bank, MoneyCode(after, JournalSourceTypes.CashVoucher, transfer.Id, debit: true));
        Assert.Equal(AccountCodes.Cash, MoneyCode(after, JournalSourceTypes.CashVoucher, transfer.Id, debit: false));
    }

    [Fact]
    public void InactiveSelection_RollsBack_ReplayKeepsAccountAndEmployee_AndUnpaidCheckoutNeedsNoAccount()
    {
        using var fx = new TestDatabaseFixture();
        var bank = Create(fx, "بنك لاحق", FinancialAccountKinds.Bank);
        Accounts(fx).Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = bank.Id,
            ExpectedRowVersion = bank.RowVersion,
            ActingUserId = fx.Admin.Id
        });
        var med = Seed(fx);
        Assert.Throws<InvalidOperationException>(() =>
            fx.Sales.CompleteSale(Checkout(fx, med, PaymentMethods.BankTransfer, bank.Id, paid: 1000)));
        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM Sales;"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM SalePayments;"));
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'SalePayment';"));
        }

        var live = Create(fx, "بنك حي", FinancialAccountKinds.Bank);
        var other = Create(fx, "بنك آخر", FinancialAccountKinds.Bank);
        var customer = fx.SaveCustomer(new Customer { Name = "إعادة" });
        var unpaid = fx.Sales.CompleteSale(Checkout(fx, med, PaymentMethods.Cash, null, paid: 0, customer.Id));
        using (var conn = fx.Factory.OpenConnection())
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM SalePayments WHERE Id IN (SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id);", unpaid.Id));

        var requestId = Guid.NewGuid().ToString("D");
        var first = Customers(fx).CollectPaymentForSale(
            customer.Id, unpaid.Id, 400, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: requestId, financialAccountId: live.Id);
        var replay = Customers(fx).CollectPaymentForSale(
            customer.Id, unpaid.Id, 400, PaymentMethods.BankTransfer, fx.Admin.Id,
            clientRequestId: requestId, financialAccountId: other.Id);
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(live.Id, replay.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, replay.RecordedByUserId);
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SalePayments WHERE ClientRequestId = @Id;", requestId));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'SalePayment' AND SourceId = @Id;", first.Id));
    }

    private static FinancialAccountService Accounts(TestDatabaseFixture fx) =>
        new(new FinancialAccountRepository(fx.Factory, fx.UnitOfWork), new AccountingReportRepository(fx.Factory));

    private static CustomerAccountService Customers(TestDatabaseFixture fx) => new(fx.Customers, fx.Sales);

    private static FinancialAccount Create(TestDatabaseFixture fx, string name, string kind, long opening = 0) =>
        Accounts(fx).Create(new FinancialAccountCreateRequest
        {
            NameAr = name,
            Kind = kind,
            OpeningBalanceMinor = opening,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = fx.Admin.Id
        });

    private static Medicine Seed(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "صنف اختيار", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "SEL", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 20, 100, StockMovementTypes.Adjustment);
        return med;
    }

    private static SaleCheckoutRequest Checkout(
        TestDatabaseFixture fx, Medicine med, string method, string? financialAccountId, long paid, string? customerId = null) => new()
    {
        CashierUserId = fx.Admin.Id,
        CustomerId = customerId,
        PaidAmountMinor = paid,
        PaymentMethod = method,
        FinancialAccountId = financialAccountId,
        Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
    };

    private static string PaymentId(TestDatabaseFixture fx, string saleId)
    {
        using var conn = fx.Factory.OpenConnection();
        return Text(conn, "SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id LIMIT 1;", saleId);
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
