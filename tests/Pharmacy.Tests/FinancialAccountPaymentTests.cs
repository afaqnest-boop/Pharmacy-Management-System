using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Phase 4A: nullable FinancialAccountId on operational money documents, and in-transaction resolution.</summary>
public sealed class FinancialAccountPaymentTests
{
    [Fact]
    public void Migration33_AddsNullableColumns_FromSchema32_AndKeepsHistoricalRowsNull()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx);
        var sale = Sell(fx, med, PaymentMethods.Cash);
        var journalsBefore = JournalChecksum(fx);

        RevertToVersion32(fx);

        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(32L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            foreach (var table in DatabaseInitializer.FinancialAccountPaymentTables)
                Assert.Equal(0L, Scalar(conn, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'FinancialAccountId';"));
        }

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(34L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 33 AND Name = 'FinancialAccountPayments';"));
        foreach (var table in DatabaseInitializer.FinancialAccountPaymentTables)
        {
            Assert.Equal(1L, Scalar(after, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'FinancialAccountId';"));
            Assert.Equal(0L, Scalar(after, $"SELECT \"notnull\" FROM pragma_table_info('{table}') WHERE name = 'FinancialAccountId';"));
            Assert.Equal(0L, Scalar(after, $"SELECT COUNT(*) FROM {table} WHERE FinancialAccountId IS NOT NULL;"));
        }

        Assert.Equal(journalsBefore, JournalChecksum(fx));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SalePayments WHERE Id IN (SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id);", sale.Id));
        Assert.True(string.IsNullOrEmpty(Text(after, "SELECT FinancialAccountId FROM SalePayments LIMIT 1;")));
    }

    [Fact]
    public void Migration33_FailureRollsBack_ThenRetrySucceeds()
    {
        using var fx = new TestDatabaseFixture();
        Seed(fx);
        RevertToVersion32(fx);
        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, """
                CREATE TRIGGER TR_Test_Block33 BEFORE INSERT ON SchemaMigrations
                WHEN NEW.Version = 33 BEGIN SELECT RAISE(ABORT, 'forced'); END;
                """);
        }

        Assert.ThrowsAny<Exception>(() => fx.Initializer.Initialize());

        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(32L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            foreach (var table in DatabaseInitializer.FinancialAccountPaymentTables)
                Assert.Equal(0L, Scalar(conn, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'FinancialAccountId';"));
            Exec(conn, "DROP TRIGGER TR_Test_Block33;");
        }

        fx.Initializer.Initialize();
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(34L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM pragma_table_info('SalePayments') WHERE name = 'FinancialAccountId';"));
    }

    [Fact]
    public void LegacyNullSelection_PostsToTheSeededMethodAccounts()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx, quantity: 20);
        foreach (var (method, code, defaultId) in new[]
                 {
                     (PaymentMethods.Cash, AccountCodes.Cash, "fin-1110"),
                     (PaymentMethods.BankTransfer, AccountCodes.Bank, "fin-1120"),
                     (PaymentMethods.Card, AccountCodes.CardClearing, "fin-1130"),
                     (PaymentMethods.Other, AccountCodes.OtherClearing, "fin-1140")
                 })
        {
            var sale = Sell(fx, med, method);
            using var conn = fx.Factory.OpenConnection();
            var paymentId = Text(conn, "SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id;", sale.Id);
            Assert.Equal(defaultId, Text(conn, "SELECT FinancialAccountId FROM SalePayments WHERE Id = @Id;", paymentId));
            Assert.Equal(PaymentMethods.Cash == method ? PaymentMethods.Cash : method,
                Text(conn, "SELECT PaymentMethod FROM SalePayments WHERE Id = @Id;", paymentId));
            Assert.Equal(code, MoneyCode(conn, JournalSourceTypes.SalePayment, paymentId, debit: true));
        }
    }

    [Fact]
    public void SelectedAccount_PostsToItsOwnLedgerCode()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك التحصيل", FinancialAccountKinds.Bank, opening: 0);
        var med = Seed(fx);
        var sale = Sell(fx, med, PaymentMethods.BankTransfer, bank.Id);

        using var conn = fx.Factory.OpenConnection();
        var paymentId = Text(conn, "SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id;", sale.Id);
        Assert.Equal(bank.Id, Text(conn, "SELECT FinancialAccountId FROM SalePayments WHERE Id = @Id;", paymentId));
        Assert.Equal(PaymentMethods.BankTransfer, Text(conn, "SELECT PaymentMethod FROM SalePayments WHERE Id = @Id;", paymentId));
        Assert.Equal(bank.AccountCode, MoneyCode(conn, JournalSourceTypes.SalePayment, paymentId, debit: true));
        Assert.NotEqual(AccountCodes.Bank, bank.AccountCode);
        Assert.Equal(0L, Scalar(conn, """
            SELECT COUNT(*) FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE e.SourceType = 'SalePayment' AND e.SourceId = @Id AND a.Code = '1120';
            """, paymentId));
    }

    [Fact]
    public void InactiveAccount_IsRejected_EvenIfPreviouslyLoaded()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك موقوف", FinancialAccountKinds.Bank, opening: 0);
        Accounts(fx).Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = bank.Id,
            ExpectedRowVersion = bank.RowVersion,
            ActingUserId = fx.Admin.Id
        });

        var med = Seed(fx);
        var error = Assert.Throws<InvalidOperationException>(() => Sell(fx, med, PaymentMethods.BankTransfer, bank.Id));
        Assert.Equal(FinancialAccountPaymentRules.InactiveMessage, error.Message);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM Sales;"));
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'SalePayment';"));
    }

    [Fact]
    public void InvalidKindAndMethod_AreRejected()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك البطاقة", FinancialAccountKinds.Bank, opening: 0);
        var med = Seed(fx);
        var error = Assert.Throws<InvalidOperationException>(() => Sell(fx, med, PaymentMethods.Card, bank.Id));
        Assert.Equal(FinancialAccountPaymentRules.KindMismatchMessage, error.Message);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM Sales;"));
    }

    [Fact]
    public void ExtraCashAccount_CannotBeUsedAsAPosDrawer()
    {
        using var fx = new TestDatabaseFixture();
        var extraCash = CreateAccount(fx, "درج إضافي", FinancialAccountKinds.Cash, opening: 5_000);
        var med = Seed(fx);
        var error = Assert.Throws<InvalidOperationException>(() => Sell(fx, med, PaymentMethods.Cash, extraCash.Id));
        Assert.Equal(FinancialAccountPaymentRules.CashboxOnlyMessage, error.Message);

        var sale = Sell(fx, med, PaymentMethods.Cash);
        using var conn = fx.Factory.OpenConnection();
        var paymentId = Text(conn, "SELECT PaymentId FROM SalePaymentAllocations WHERE SaleId = @Id;", sale.Id);
        Assert.Equal("fin-1110", Text(conn, "SELECT FinancialAccountId FROM SalePayments WHERE Id = @Id;", paymentId));
        Assert.Equal(AccountCodes.Cash, MoneyCode(conn, JournalSourceTypes.SalePayment, paymentId, debit: true));
    }

    [Fact]
    public void NoNegativeAccount_RejectsOutgoingPayment_AndRollsBackTheWholeOperation()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 0);
        var bank = CreateAccount(fx, "بنك بلا سحب", FinancialAccountKinds.Bank, opening: 0, allowNegative: false);
        var (supplier, purchase) = UnpaidPurchase(fx, 2_000);
        var paymentsBefore = Count(fx, "PurchasePayments");
        var journalsBefore = Count(fx, "JournalEntries");

        var error = Assert.Throws<InvalidOperationException>(() => fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = supplier.Id,
            AmountMinor = 500,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = 500 }]
        }));
        Assert.Contains("لا يسمح برصيد سالب", error.Message);

        Assert.Equal(paymentsBefore, Count(fx, "PurchasePayments"));
        Assert.Equal(journalsBefore, Count(fx, "JournalEntries"));
        Assert.Equal(2_000, fx.Suppliers.GetById(supplier.Id)!.BalanceMinor);
        Assert.Equal(0, Ledger(fx, bank.AccountCode));
    }

    [Fact]
    public void AllowNegativeAccount_CanPayMoreThanItsBalance()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك يسمح بالسالب", FinancialAccountKinds.Bank, opening: 0, allowNegative: true);
        var (supplier, purchase) = UnpaidPurchase(fx, 2_000);

        var payment = fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = supplier.Id,
            AmountMinor = 500,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = 500 }]
        });

        Assert.Equal(bank.Id, payment.FinancialAccountId);
        Assert.Equal(-500, Ledger(fx, bank.AccountCode));
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(bank.AccountCode, MoneyCode(conn, JournalSourceTypes.PurchasePayment, payment.Id, debit: false));
    }

    [Fact]
    public void SharedCashboxProtection_StillBlocksNegativeCashAfterOpening()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 300);
        var cashbox = Box(fx);
        var error = Assert.Throws<InvalidOperationException>(() => cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 400,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-rent",
            Description = "إيجار أكبر من الصندوق",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
        Assert.Equal(LedgerWriter.NegativeCashMessage, error.Message);
        Assert.Equal(300, cashbox.GetSnapshot().CurrentBalanceMinor);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM CashVouchers;"));
    }

    [Fact]
    public void IdempotentReplay_ReturnsTheOriginalPaymentAndAccount()
    {
        using var fx = new TestDatabaseFixture();
        var firstBank = CreateAccount(fx, "بنك أول", FinancialAccountKinds.Bank, opening: 0);
        var secondBank = CreateAccount(fx, "بنك ثان", FinancialAccountKinds.Bank, opening: 0);
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "تحصيل" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var requestId = Guid.NewGuid().ToString("D");
        var first = fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = firstBank.Id,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = requestId,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 1000 }]
        });
        var replay = fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = secondBank.Id,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = requestId,
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 1000 }]
        });

        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(firstBank.Id, replay.FinancialAccountId);
        Assert.Equal(fx.Admin.Id, replay.RecordedByUserId);
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM SalePayments WHERE ClientRequestId = @Id;", requestId));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'SalePayment' AND SourceId = @Id;", first.Id));
        Assert.Equal(firstBank.AccountCode, MoneyCode(conn, JournalSourceTypes.SalePayment, first.Id, debit: true));
    }

    [Fact]
    public void HistoricalVoucherAndTransferBehavior_RemainsUnchanged()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 10_000);
        var cashbox = Box(fx);
        var receipt = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 500,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-svc",
            Description = "خدمة",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "RCV-HIST"
        });
        Assert.Equal("fin-1110", receipt.FinancialAccountId);

        RevertToVersion32(fx);
        fx.Initializer.Initialize();
        using (var historical = fx.Factory.OpenConnection())
            Assert.True(string.IsNullOrEmpty(Text(historical, "SELECT FinancialAccountId FROM CashVouchers WHERE Id = @Id;", receipt.Id)));

        var reversed = cashbox.ReverseVoucher(new CashVoucherReverseRequest
        {
            VoucherId = receipt.Id,
            Reason = "عكس تاريخي",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "REV-HIST"
        });
        Assert.True(string.IsNullOrEmpty(reversed.FinancialAccountId));
        Assert.Equal(10_000, cashbox.GetSnapshot().CurrentBalanceMinor);

        var transfer = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Transfer,
            AmountMinor = 1_000,
            CashToBank = true,
            Description = "إيداع",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "TRF-1"
        });
        Assert.True(string.IsNullOrEmpty(transfer.FinancialAccountId));
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(AccountCodes.Bank, MoneyCode(after, JournalSourceTypes.CashVoucher, transfer.Id, debit: true));
        Assert.Equal(AccountCodes.Cash, MoneyCode(after, JournalSourceTypes.CashVoucher, transfer.Id, debit: false));

        var banks = (
            CreateAccount(fx, "من بنك", FinancialAccountKinds.Bank, opening: 8_000),
            CreateAccount(fx, "إلى بنك", FinancialAccountKinds.Bank, opening: 1_000));
        var moved = new FinancialTransferRepository(fx.Factory, fx.UnitOfWork).Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = banks.Item1.Id,
            ToFinancialAccountId = banks.Item2.Id,
            AmountMinor = 1_500,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = fx.Admin.Id
        });
        Assert.Equal(6_500, Ledger(fx, banks.Item1.AccountCode));
        Assert.Equal(2_500, Ledger(fx, banks.Item2.AccountCode));
        Assert.False(string.IsNullOrWhiteSpace(moved.JournalEntryId));
    }

    [Fact]
    public void PostingRules_UseResolvedCode_AndKeepMethodFallback()
    {
        var fallback = PostingRules.SalePayment(100, PaymentMethods.Card, null);
        Assert.Contains(fallback, l => l.AccountCode == AccountCodes.CardClearing && l.DebitMinor == 100);
        var selected = PostingRules.SalePayment(100, PaymentMethods.Card, null, "1153-0001");
        Assert.Contains(selected, l => l.AccountCode == "1153-0001" && l.DebitMinor == 100);
        Assert.DoesNotContain(selected, l => l.AccountCode == AccountCodes.CardClearing);
        Assert.Equal(fallback.Sum(l => l.DebitMinor), selected.Sum(l => l.DebitMinor));
        Assert.Equal(fallback.Sum(l => l.CreditMinor), selected.Sum(l => l.CreditMinor));
    }

    [Fact]
    public void Rules_MapKindsAndRejectCashOutsideTheSharedCashbox()
    {
        Assert.Equal(PaymentMethods.Cash, FinancialAccountPaymentRules.MethodForKind(FinancialAccountKinds.Cash));
        Assert.Equal(PaymentMethods.BankTransfer, FinancialAccountPaymentRules.MethodForKind(FinancialAccountKinds.Bank));
        Assert.Equal(PaymentMethods.BankTransfer, FinancialAccountPaymentRules.MethodForKind(FinancialAccountKinds.Wallet));
        Assert.Equal(PaymentMethods.Card, FinancialAccountPaymentRules.MethodForKind(FinancialAccountKinds.Card));
        Assert.Equal(PaymentMethods.Other, FinancialAccountPaymentRules.MethodForKind(FinancialAccountKinds.Other));

        var cashbox = new FinancialAccount
        {
            Id = "fin-1110",
            AccountCode = AccountCodes.Cash,
            Kind = FinancialAccountKinds.Cash,
            IsActive = true,
            IsLinkedToCashbox = true,
            NameAr = "الصندوق"
        };
        FinancialAccountPaymentRules.Validate(cashbox, true, true, AccountTypes.Asset, PaymentMethods.Cash, 100, outgoing: false);

        var extra = new FinancialAccount
        {
            Id = "fin-extra",
            AccountCode = "1151-0001",
            Kind = FinancialAccountKinds.Cash,
            IsActive = true,
            NameAr = "درج"
        };
        Assert.Equal(FinancialAccountPaymentRules.CashboxOnlyMessage,
            Assert.Throws<InvalidOperationException>(() =>
                FinancialAccountPaymentRules.Validate(extra, true, true, AccountTypes.Asset, PaymentMethods.Cash, 100, false)).Message);
    }

    private static void RevertToVersion32(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        foreach (var table in DatabaseInitializer.FinancialAccountPaymentTables)
        {
            if (Scalar(conn, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'FinancialAccountId';") == 1)
                Exec(conn, $"ALTER TABLE {table} DROP COLUMN FinancialAccountId;");
        }

        Exec(conn, "DELETE FROM SchemaMigrations WHERE Version >= 33;");
    }

    private static FinancialAccount CreateAccount(
        TestDatabaseFixture fx,
        string name,
        string kind,
        long opening,
        bool allowNegative = false) =>
        Accounts(fx).Create(new FinancialAccountCreateRequest
        {
            NameAr = name,
            Kind = kind,
            OpeningBalanceMinor = opening,
            AllowNegativeBalance = allowNegative,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = fx.Admin.Id
        });

    private static FinancialAccountRepository Accounts(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);
    private static CashboxRepository Box(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static void Open(TestDatabaseFixture fx, long counted) =>
        Box(fx).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });

    private static Medicine Seed(TestDatabaseFixture fx, int quantity = 10)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "صنف حساب", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "FA", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), quantity, 100, StockMovementTypes.Adjustment);
        return med;
    }

    private static Sale Sell(TestDatabaseFixture fx, Medicine med, string method, string? financialAccountId = null) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = method,
            FinancialAccountId = financialAccountId,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });

    private static (Supplier Supplier, Purchase Purchase) UnpaidPurchase(TestDatabaseFixture fx, long cost)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "مشتريات حساب", SalePriceMinor = cost });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد حساب" });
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
                    BatchNumber = "P1",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = cost
                }
            ]
        });
        return (supplier, purchase);
    }

    private static string MoneyCode(SqliteConnection conn, string sourceType, string sourceId, bool debit)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.Code FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE e.SourceType = @Type AND e.SourceId = @Id
              AND ((@Debit = 1 AND l.DebitMinor > 0 AND a.Type = 'Asset' AND a.Code <> '1200' AND a.Code <> '1300')
                OR (@Debit = 0 AND l.CreditMinor > 0 AND a.Type = 'Asset' AND a.Code <> '1200' AND a.Code <> '1300'))
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Type", sourceType);
        cmd.Parameters.AddWithValue("@Id", sourceId);
        cmd.Parameters.AddWithValue("@Debit", debit ? 1 : 0);
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static string JournalChecksum(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        return string.Join("|",
            Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"),
            Scalar(conn, "SELECT COUNT(*) FROM JournalLines;"),
            Scalar(conn, "SELECT COALESCE(SUM(DebitMinor),0) FROM JournalLines;"),
            Scalar(conn, "SELECT COALESCE(SUM(CreditMinor),0) FROM JournalLines;"));
    }

    private static long Ledger(TestDatabaseFixture fx, string code)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, code);
    }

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

    private static string Text(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null) cmd.Parameters.AddWithValue("@Id", id);
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
