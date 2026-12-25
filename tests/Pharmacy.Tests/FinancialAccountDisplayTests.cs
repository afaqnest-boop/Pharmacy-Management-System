using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>Phase 4D: Arabic account names on documents, historical null fallback, and report consistency.</summary>
public sealed class FinancialAccountDisplayTests
{
    [Fact]
    public void DisplayHelper_UsesStoredName_AndNeverInventsAHistoricalAccount()
    {
        Assert.Equal("بنك الأهلي", FinancialAccountDisplay.AccountColumn("fin-bank", "بنك الأهلي", true));
        Assert.Equal("بنك الأهلي (موقوف)", FinancialAccountDisplay.AccountColumn("fin-bank", "بنك الأهلي", false));
        Assert.Equal(FinancialAccountDisplay.UnspecifiedAr, FinancialAccountDisplay.AccountColumn(null, null, true));
        Assert.Equal("تحويل بنكي", FinancialAccountDisplay.Describe(null, null, true, PaymentMethods.BankTransfer));
        Assert.Null(FinancialAccountDisplay.ReceiptAccountName(null, "بنك الأهلي", true));
        Assert.Equal("بنك الأهلي", FinancialAccountDisplay.ReceiptAccountName("fin-bank", "بنك الأهلي", true));
        Assert.DoesNotContain("fin-", FinancialAccountDisplay.AccountColumn("fin-bank", "بنك الأهلي", true));
    }

    [Fact]
    public void NewTransactions_DisplayTheSelectedArabicAccountName()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك العرض", FinancialAccountKinds.Bank, opening: 20_000);
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل العرض" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });

        Assert.Equal(bank.Id, sale.FinancialAccountId);
        Assert.Equal("بنك العرض", sale.FinancialAccountNameAr);
        Assert.Equal("بنك العرض", fx.Sales.GetById(sale.Id)!.FinancialAccountNameAr);

        var payment = fx.Sales.GetPaymentsForCustomer(customer.Id).Single();
        Assert.Equal(bank.Id, payment.FinancialAccountId);
        Assert.Equal("بنك العرض", payment.FinancialAccountNameAr);
        Assert.True(payment.FinancialAccountIsActive);

        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد العرض" });
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 500,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "D1",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = 500
                }
            ]
        });
        Assert.Equal("بنك العرض", purchase.FinancialAccountNameAr);
        Assert.Equal("بنك العرض", fx.Purchases.GetById(purchase.Id)!.FinancialAccountNameAr);
        Assert.Equal("بنك العرض", fx.Purchases.GetPaymentsForSupplier(supplier.Id).Single().FinancialAccountNameAr);

        Open(fx, 10_000);
        var voucher = Box(fx).PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 700,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            CategoryId = Box(fx).ListCategories(CashVoucherTypes.Receipt).First().Id,
            Description = "قبض عرض",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal("بنك العرض", voucher.FinancialAccountNameAr);
        Assert.Equal("بنك العرض", Box(fx).ListVouchers().Single(v => v.Id == voucher.Id).FinancialAccountNameAr);

        var report = fx.Reports.GetSalesReport(DateTime.Today.AddDays(-1), DateTime.Today);
        Assert.Equal("بنك العرض", report.Rows.Single(r => r.SaleId == sale.Id).FinancialAccountNameAr);
    }

    [Fact]
    public void HistoricalNullAccountIds_KeepThePaymentMethod_AndDoNotInventAnAccount()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل تاريخي" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var journals = JournalChecksum(fx);
        var paymentId = fx.Sales.GetPaymentsForCustomer(customer.Id).Single().Id;

        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, "UPDATE SalePayments SET FinancialAccountId = NULL;");
            Exec(conn, "UPDATE Sales SET PaymentMethod = 'BankTransfer';");
        }

        var loaded = fx.Sales.GetById(sale.Id)!;
        Assert.Null(loaded.FinancialAccountId);
        Assert.Null(loaded.FinancialAccountNameAr);
        Assert.Equal(PaymentMethods.BankTransfer, loaded.PaymentMethod);
        Assert.Equal(
            FinancialAccountDisplay.UnspecifiedAr,
            FinancialAccountDisplay.AccountColumn(loaded.FinancialAccountId, loaded.FinancialAccountNameAr, loaded.FinancialAccountIsActive));
        Assert.Equal(
            "تحويل بنكي",
            FinancialAccountDisplay.Describe(loaded.FinancialAccountId, loaded.FinancialAccountNameAr, loaded.FinancialAccountIsActive, loaded.PaymentMethod));

        var payment = fx.Sales.GetPaymentsForCustomer(customer.Id).Single(p => p.Id == paymentId);
        Assert.Null(payment.FinancialAccountId);
        Assert.Null(payment.FinancialAccountNameAr);
        Assert.Equal(journals, JournalChecksum(fx));

        var report = fx.Reports.GetSalesReport(DateTime.Today.AddDays(-1), DateTime.Today).Rows.Single(r => r.SaleId == sale.Id);
        Assert.Null(report.FinancialAccountId);
        Assert.Equal(PaymentMethods.BankTransfer, report.PaymentMethod);
    }

    [Fact]
    public void InactiveAccounts_RemainIdentifiableInHistory()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك موقوف لاحقاً", FinancialAccountKinds.Bank, opening: 0);
        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل موقوف" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });

        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد تصفير" });
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = med.Id,
                    BatchNumber = "Z1",
                    ExpiryDate = DateTime.Today.AddMonths(6).ToString("yyyy-MM-dd"),
                    Quantity = 1,
                    UnitCostMinor = 1000
                }
            ]
        });

        var accounts = Accounts(fx);
        var current = accounts.GetById(bank.Id)!;
        accounts.Deactivate(new FinancialAccountDeactivateRequest
        {
            Id = bank.Id,
            ExpectedRowVersion = current.RowVersion,
            ActingUserId = fx.Admin.Id
        });

        var payment = fx.Sales.GetPaymentsForCustomer(customer.Id).Single();
        Assert.Equal(bank.Id, payment.FinancialAccountId);
        Assert.Equal("بنك موقوف لاحقاً", payment.FinancialAccountNameAr);
        Assert.False(payment.FinancialAccountIsActive);
        Assert.Equal(
            "بنك موقوف لاحقاً (موقوف)",
            FinancialAccountDisplay.AccountColumn(payment.FinancialAccountId, payment.FinancialAccountNameAr, payment.FinancialAccountIsActive));

        var loaded = fx.Sales.GetById(sale.Id)!;
        Assert.False(loaded.FinancialAccountIsActive);
        Assert.Contains("موقوف", loaded.FinancialAccountNameAr);

        var history = new FinancialAccountService(accounts, new AccountingReportRepository(fx.Factory))
            .GetHistory(fx.Admin, bank.Id);
        Assert.NotEmpty(history);
        Assert.Contains(history, line => line.DebitMinor == 1000 || line.CreditMinor == 1000);
    }

    [Fact]
    public void ReturnsAndRefunds_LoadTheStoredAccountName()
    {
        using var fx = new TestDatabaseFixture();
        Open(fx, 20_000);
        var bank = CreateAccount(fx, "بنك المرتجع", FinancialAccountKinds.Bank, opening: 5_000);
        var med = Seed(fx, quantity: 20);
        var customer = fx.SaveCustomer(new Customer { Name = "عميل مرتجع" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 2000,
            PaymentMethod = PaymentMethods.Cash,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 1000 }]
        });

        var posted = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع عرض",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = sale.Items[0].Id, ResellableQuantity = 1 }]
        });
        Assert.Equal("بنك المرتجع", posted.FinancialAccountNameAr);
        Assert.Equal("بنك المرتجع", fx.Sales.GetSaleReturnWorkspace(sale.Id)!.Returns.Single().FinancialAccountNameAr);

        var quick = fx.Sales.PostQuickSaleReturn(new QuickSaleReturnRequest
        {
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "سريع عرض",
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Lines = [new QuickSaleReturnMedicineRequest { MedicineId = med.Id, ResellableQuantity = 1 }]
        });
        Assert.Equal("بنك المرتجع", quick.FinancialAccountNameAr);
        Assert.Equal("بنك المرتجع", fx.Sales.GetQuickSaleReturn(quick.Id)!.FinancialAccountNameAr);
    }

    [Fact]
    public void AccountLedgerAndChannelReports_StayConsistent_WithoutRewritingJournals()
    {
        using var fx = new TestDatabaseFixture();
        var bank = CreateAccount(fx, "بنك التقرير", FinancialAccountKinds.Bank, opening: 0);
        var med = Seed(fx);
        var journalsBeforeSale = JournalChecksum(fx);
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = bank.Id,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        Assert.NotEqual(journalsBeforeSale, JournalChecksum(fx));
        var journalsAfter = JournalChecksum(fx);

        var reports = new AccountingReportRepository(fx.Factory);
        var channels = reports.GetNonCashSummary(DateTime.Today, DateTime.Today);
        Assert.Contains(channels, r => r.AccountCode == bank.AccountCode && r.AccountNameAr == "بنك التقرير" && r.InMinor == 1000);
        Assert.Contains(channels, r => r.AccountCode == AccountCodes.Bank);
        Assert.Contains(channels, r => r.AccountCode == AccountCodes.CardClearing);
        Assert.DoesNotContain(channels, r => r.AccountCode == AccountCodes.Cash);

        var history = new FinancialAccountService(Accounts(fx), reports).GetHistory(fx.Admin, bank.Id);
        Assert.Contains(history, line => line.DebitMinor == 1000);

        var trial = reports.GetTrialBalance();
        Assert.Contains(trial, r => r.AccountCode == bank.AccountCode && r.DebitMinor >= 1000);

        var cashbox = Box(fx);
        var cashStatement = cashbox.GetStatement(DateTime.Today, DateTime.Today);
        Assert.DoesNotContain(cashStatement.Rows, r => r.SourceId == sale.Id);

        _ = fx.Sales.GetById(sale.Id);
        _ = fx.Reports.GetSalesReport(DateTime.Today.AddDays(-1), DateTime.Today);
        Assert.Equal(journalsAfter, JournalChecksum(fx));
        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1000, LedgerWriter.AccountBalance(conn, null, bank.AccountCode));
        Assert.Equal(0, LedgerWriter.AccountBalance(conn, null, AccountCodes.Bank));
    }

    [Fact]
    public void HistoricalMethodFallback_StillReconcilesOnTheOriginalLedgerAccounts()
    {
        using var fx = new TestDatabaseFixture();
        var med = Seed(fx);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.Card,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        using (var conn = fx.Factory.OpenConnection())
            Exec(conn, "UPDATE SalePayments SET FinancialAccountId = NULL;");

        var reports = new AccountingReportRepository(fx.Factory);
        var card = reports.GetNonCashSummary(DateTime.Today, DateTime.Today).Single(r => r.AccountCode == AccountCodes.CardClearing);
        Assert.Equal(1000, card.InMinor);
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(1000, LedgerWriter.AccountBalance(after, null, AccountCodes.CardClearing));
    }

    private static FinancialAccount CreateAccount(
        TestDatabaseFixture fx,
        string name,
        string kind,
        long opening) =>
        Accounts(fx).Create(new FinancialAccountCreateRequest
        {
            NameAr = name,
            Kind = kind,
            OpeningBalanceMinor = opening,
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
        var med = fx.SaveMedicine(new Medicine { ArabicName = "صنف عرض", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "FD", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), quantity, 100, StockMovementTypes.Adjustment);
        return med;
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

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
