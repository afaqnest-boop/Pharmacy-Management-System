using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Reports;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

/// <summary>What a supplier holds for the pharmacy after a return: kept, used on invoices, or handed over.</summary>
public sealed class SupplierCreditTests
{
    private static readonly string Expiry = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");

    [Fact]
    public void Return_KeptAsCredit_LeavesTheCashboxAlone_AndNeverMixesWithTheDebt()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        var cash = Cash(fx);

        var record = Return(fx, purchase, 3);

        Assert.Equal((3_000L, 0L, PaymentMethods.SupplierCredit), (record.RefundMinor, record.DebtCancelledMinor, record.RefundMethod));
        Assert.Equal(cash, Cash(fx));
        Assert.Equal(3_000, Credit(fx, supplier));
        Assert.Equal(0, fx.Suppliers.GetById(supplier)!.BalanceMinor);
        Assert.Equal(3_000, Assert.Single(fx.Suppliers.GetAll(), s => s.Id == supplier).Credits.Single().NativeMinor);
        Assert.Equal(3_000, Assert.Single(fx.Purchases.GetSupplierAccount(supplier).Credits).NativeMinor);
        // Read back from the database it is still a credit, not an unknown account.
        var stored = Assert.Single(fx.Purchases.GetPurchaseReturnWorkspace(purchase.Id)!.Returns);
        Assert.Equal((PaymentMethods.SupplierCredit, SupplierCreditRules.AccountLabel), (stored.RefundMethod, stored.FinancialAccountNameAr));
        // The same request again adds nothing.
        Return(fx, purchase, 3, "r3");
        Assert.Equal(3_000, Credit(fx, supplier));
        AssertBalanced(fx);
    }

    [Fact]
    public void Return_CancelsTheInvoiceDebtFirst_AndKeepsOnlyTheRest()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = Supplier(fx);
        var purchase = Buy(fx, supplier, 10, paid: 8_000);

        var record = Return(fx, purchase, 5);

        Assert.Equal((2_000L, 3_000L), (record.DebtCancelledMinor, record.RefundMinor));
        Assert.Equal((0L, 3_000L), (fx.Suppliers.GetById(supplier)!.BalanceMinor, Credit(fx, supplier)));
        AssertBalanced(fx);
    }

    [Fact]
    public void Return_ReceivedInPart_PutsThatPartInTheCashbox_AndKeepsTheRest()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        var cash = Cash(fx);

        Return(fx, purchase, 3, received: 1_000);

        Assert.Equal((cash + 1_000, 2_000L), (Cash(fx), Credit(fx, supplier)));
        Return(fx, purchase, 3, "r3", received: 1_000);
        Assert.Equal((cash + 1_000, 2_000L), (Cash(fx), Credit(fx, supplier)));
        Assert.Throws<ArgumentException>(() => Return(fx, purchase, 1, received: 1_001));
        Assert.Equal(2_000, Credit(fx, supplier));
        AssertBalanced(fx);
    }

    [Fact]
    public void NewInvoice_UsesTheCredit_AndOnlyTheRestLeavesTheCashbox()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var cash = Cash(fx);

        // Invoice 70: 30 from the credit, 40 in cash.
        var seventy = Buy(fx, supplier, 7, mode: PurchasePaymentMode.PayFullAmount, credit: 3_000);
        Assert.Equal((7_000L, 0L, PurchasePaymentStatuses.Paid), (seventy.PaidAmountMinor, seventy.RemainingMinor, seventy.PaymentStatus));
        Assert.Equal((cash - 4_000, 0L), (Cash(fx), Credit(fx, supplier)));
        Assert.Equal(7_000, fx.Purchases.GetById(seventy.Id)!.PaidAmountMinor);
        AssertBalanced(fx);
    }

    [Fact]
    public void SmallInvoice_LeavesTheRestOfTheCredit_AndRepeatingTheSaveUsesItOnce()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var cash = Cash(fx);

        var first = Buy(fx, supplier, 1, cost: 2_500, mode: PurchasePaymentMode.PayFullAmount, credit: 2_500, request: "small");
        var again = Buy(fx, supplier, 1, cost: 2_500, mode: PurchasePaymentMode.PayFullAmount, credit: 2_500, request: "small");
        Assert.Equal(first.Id, again.Id);
        Assert.Equal((cash, 500L, 0L), (Cash(fx), Credit(fx, supplier), fx.Suppliers.GetById(supplier)!.BalanceMinor));

        // The rest can be owed instead of paid.
        var owed = Buy(fx, supplier, 7, mode: PurchasePaymentMode.SupplierDebt, credit: 500);
        Assert.Equal((500L, 6_500L), (owed.PaidAmountMinor, owed.RemainingMinor));
        Assert.Equal((cash, 0L, 6_500L), (Cash(fx), Credit(fx, supplier), fx.Suppliers.GetById(supplier)!.BalanceMinor));
        AssertBalanced(fx);
    }

    [Fact]
    public void Credit_IsNeverUsedByItself_NorBeyondWhatIsThere()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var unpaid = Buy(fx, supplier, 7, mode: PurchasePaymentMode.SupplierDebt);
        Assert.Equal((3_000L, 7_000L), (Credit(fx, supplier), fx.Suppliers.GetById(supplier)!.BalanceMinor));

        var invoices = fx.Purchases.GetRecent().Count;
        Assert.Throws<ArgumentException>(() => Buy(fx, supplier, 7, mode: PurchasePaymentMode.PayFullAmount, credit: 3_001));
        Assert.Throws<ArgumentException>(() => Buy(fx, supplier, 1, mode: PurchasePaymentMode.PayFullAmount, credit: 1_001));
        Assert.Throws<ArgumentException>(() => Buy(fx, supplier, 7, paid: 5_000, credit: 3_000));
        Assert.Throws<ArgumentException>(() => Buy(fx, null, 7, mode: PurchasePaymentMode.PayFullAmount, credit: 100));
        Assert.Throws<ArgumentException>(() => Buy(fx, Supplier(fx), 7, mode: PurchasePaymentMode.PayFullAmount, credit: 100));
        Assert.Throws<ArgumentException>(() => Pay(fx, supplier, unpaid.Id, 3_001));
        Assert.Throws<ArgumentException>(() => Receive(fx, supplier, 3_001));
        Assert.Throws<ArgumentException>(() => Receive(fx, supplier, 0));
        Assert.Equal((invoices, 3_000L), (fx.Purchases.GetRecent().Count, Credit(fx, supplier)));
        AssertBalanced(fx);
    }

    [Fact]
    public void OldInvoice_IsPaidFromTheCredit()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        var old = Buy(fx, supplier, 5, mode: PurchasePaymentMode.SupplierDebt);
        Return(fx, purchase, 3);
        var cash = Cash(fx);

        var payment = Pay(fx, supplier, old.Id, 3_000);

        Assert.Equal((null, SupplierCreditRules.AccountLabel), (payment.FinancialAccountId, payment.FinancialAccountNameAr));
        Assert.Equal((cash, 0L, 2_000L), (Cash(fx), Credit(fx, supplier), fx.Suppliers.GetById(supplier)!.BalanceMinor));
        AssertBalanced(fx);
    }

    [Fact]
    public void Receipt_BringsTheMoneyIn_Once_AndNeedsThePermission()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var cash = Cash(fx);
        var cashier = fx.Users.Create("credit-cashier", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => Receive(fx, supplier, 1_000, user: cashier.Id));

        var receipt = Receive(fx, supplier, 2_000, request: "once");
        Assert.Equal(receipt.Id, Receive(fx, supplier, 2_000, request: "once").Id);
        Assert.StartsWith("SR-", receipt.ReceiptNumber);
        Assert.Equal((cash + 2_000, 1_000L), (Cash(fx), Credit(fx, supplier)));
        AssertBalanced(fx);
    }

    [Fact]
    public void Supplier_WithCredit_CannotBeDeleted()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        Assert.Equal(SupplierCreditRules.DeleteBlockedMessage,
            Assert.Throws<InvalidOperationException>(() => fx.Suppliers.SoftDelete(supplier, fx.Admin.Id)).Message);
        Receive(fx, supplier, 3_000);
        fx.Suppliers.SoftDelete(supplier, fx.Admin.Id);
    }

    [Fact]
    public void Cancellation_CanKeepThePaidPartAsCredit()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = Supplier(fx);
        var purchase = Buy(fx, supplier, 10, paid: 4_000);
        var cash = Cash(fx);
        var service = new PurchaseReceivingService(fx.Purchases);

        var preview = service.PreviewCancellationMoney(purchase.Id);
        Assert.Equal((4_000L, 0L, null), (preview.NativeRefundMinor, preview.NativeCreditMinor, preview.AccountProblem));
        service.Cancel(purchase.Id, "خطأ", fx.Admin.Id, keepAsCredit: true);

        Assert.Equal((cash, 4_000L, 0L), (Cash(fx), Credit(fx, supplier), fx.Suppliers.GetById(supplier)!.BalanceMinor));
        AssertBalanced(fx);
    }

    [Fact]
    public void Cancellation_WhenSeveralAccountsPaid_CanOnlyBeKept()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = Supplier(fx);
        var purchase = Buy(fx, supplier, 10, paid: 4_000);
        Pay(fx, supplier, purchase.Id, 1_000, PaymentMethods.Card);
        var service = new PurchaseReceivingService(fx.Purchases);

        Assert.Equal(PurchaseCorrectionRules.SeveralAccountsMessage, service.PreviewCancellationMoney(purchase.Id).AccountProblem);
        Assert.Throws<InvalidOperationException>(() => service.Cancel(purchase.Id, "خطأ", fx.Admin.Id));
        service.Cancel(purchase.Id, "خطأ", fx.Admin.Id, keepAsCredit: true);
        Assert.Equal(5_000, Credit(fx, supplier));
        AssertBalanced(fx);
    }

    [Fact]
    public void Cancellation_OfAnInvoicePaidBothWays_GivesEachPartBackWhereItCameFrom()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var cash = Cash(fx);
        var mixed = Buy(fx, supplier, 7, mode: PurchasePaymentMode.PayFullAmount, credit: 3_000);
        var service = new PurchaseReceivingService(fx.Purchases);

        var preview = service.PreviewCancellationMoney(mixed.Id);
        Assert.Equal((7_000L, 3_000L), (preview.NativeRefundMinor, preview.NativeCreditMinor));
        service.Cancel(mixed.Id, "خطأ", fx.Admin.Id);

        Assert.Equal((cash, 3_000L), (Cash(fx), Credit(fx, supplier)));
        AssertBalanced(fx);
    }

    [Fact]
    public void Correction_OfAnInvoicePaidBothWays_OffersTheSamePartsAgain()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var mixed = Buy(fx, supplier, 7, mode: PurchasePaymentMode.PayFullAmount, credit: 3_000);
        var cash = Cash(fx);
        var service = new PurchaseReceivingService(fx.Purchases);

        var draft = service.PrepareCorrection(mixed.Id, id => new PurchaseCorrectionMedicine("حبة", 2_000));
        Assert.Equal((4_000L, 3_000L, PaymentMethods.Cash), (draft.PaidMinor, draft.SupplierCreditMinor, draft.PaymentMethod));

        // It was 6, not 7.
        draft.Lines[0].Item.Quantity = 6;
        var corrected = service.Correct(draft, new PurchaseCreateRequest
        {
            SupplierId = supplier, RecordedByUserId = fx.Admin.Id, PaymentMode = PurchasePaymentMode.PayFullAmount,
            SupplierCreditMinor = draft.SupplierCreditMinor, ClientRequestId = "fix", Items = draft.Lines.Select(l => l.Item).ToList()
        });

        Assert.Equal((6_000L, 0L), (corrected.PaidAmountMinor, corrected.RemainingMinor));
        Assert.Equal((cash + 1_000, 0L), (Cash(fx), Credit(fx, supplier)));
        AssertBalanced(fx);
    }

    [Fact]
    public void ForeignCredit_StaysInItsCurrency_AndExchangeDifferencesArePosted()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = Supplier(fx);
        var accounts = new FinancialAccountRepository(fx.Factory, fx.UnitOfWork);
        var box = accounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "صندوق ريال", Kind = FinancialAccountKinds.Cash, CurrencyCode = "ر.س",
            OpeningBalanceMinor = 100_000, ExchangeRate = 400, ClientRequestId = "box", ActingUserId = fx.Admin.Id
        });
        Purchase Foreign(int quantity, decimal rate, PurchasePaymentMode mode, long credit = 0) => fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier, RecordedByUserId = fx.Admin.Id, CurrencyCode = "ر.س", ExchangeRate = rate, PaymentMode = mode,
            FinancialAccountId = box.Id, SupplierCreditMinor = credit, Items = Line(Medicine(fx), quantity, 1_000)
        });
        var purchase = Foreign(10, 400, PurchasePaymentMode.PayFullAmount);
        var baseCash = Cash(fx, foreign: false);

        // 30 riyals kept, 10 of them handed over at once into the riyal box.
        Return(fx, purchase, 3, received: 1_000, account: box.Id);
        var credit = Assert.Single(fx.Suppliers.GetById(supplier)!.Credits);
        Assert.Equal(("ر.س", 2_000L, 800_000L), (credit.CurrencyCode, credit.NativeMinor, credit.AmountMinor));
        Assert.Equal(91_000, accounts.GetById(box.Id)!.ForeignBalanceMinor);

        // Not usable on an invoice in the base currency.
        Assert.Throws<ArgumentException>(() => Buy(fx, supplier, 7, mode: PurchasePaymentMode.PayFullAmount, credit: 1_000));

        // Used on a riyal invoice recorded at another rate.
        var next = Foreign(1, 410, PurchasePaymentMode.PayFullAmount, credit: 1_000);
        Assert.Equal((1_000L, 0L), (next.ForeignPaidMinor, next.NativeRemainingMinor));
        Assert.Equal(1_000, Assert.Single(fx.Suppliers.GetById(supplier)!.Credits).NativeMinor);

        // The last 10 riyals come in base money, 4,200 for what was carried at 4,000.
        Assert.Throws<ArgumentException>(() => Receive(fx, supplier, 1_000, currency: "ر.س"));
        Receive(fx, supplier, 1_000, currency: "ر.س", receivedMinor: 420_000);
        Assert.Empty(fx.Suppliers.GetById(supplier)!.Credits);
        Assert.Equal(baseCash + 420_000, Cash(fx, foreign: false));
        Assert.Equal(0, Scalar(fx, "SELECT COALESCE(SUM(AmountMinor), 0) FROM SupplierCreditMovements;"));
        AssertBalanced(fx);
    }

    [Fact]
    public void Statement_ShowsTheCreditApart_AndReportsKeepItOutOfTheCashRefunds()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3, received: 1_000);

        var statement = new PartyStatementRepository(fx.Factory).GetSupplierStatement(supplier, DateTime.Today, DateTime.Today);
        Assert.Equal((0L, 2_000L, 1_000L), (statement.ClosingBalanceMinor, statement.SupplierCreditMinor, statement.PeriodRefundMinor));
        Assert.Contains("30.00", Assert.Single(statement.Lines, l => l.Kind == PartyStatementKinds.CreditKept).Description);
        Assert.Equal(1_000, Assert.Single(statement.Lines, l => l.Kind == PartyStatementKinds.CreditReceipt).RefundMinor);

        var log = new ReturnsLogRepository(fx.Factory).GetLog(new ReturnsLogQuery { LocalFrom = DateTime.Today, LocalTo = DateTime.Today });
        Assert.Equal(SupplierCreditRules.AccountLabel, Assert.Single(log.Rows).FinancialAccountNameAr);
        Assert.Equal(3_000, log.SupplierCreditMinor);
    }

    [Fact]
    public void Notification_Comes_WhenTheCreditStaysMoreThanThirtyDays_AndGoesWithIt()
    {
        using var fx = new TestDatabaseFixture();
        var (supplier, purchase) = PaidInvoice(fx);
        Return(fx, purchase, 3);
        var service = new NotificationService(fx.Factory);
        List<string> Messages() => service.List(fx.Admin.Id, new NotificationQuery(NotificationStates.Active), 1000).Where(i => i.Type == NotificationTypes.SupplierCreditOld).Select(i => i.Message).ToList();

        service.Refresh(DateTime.Now.AddDays(29), force: true);
        Assert.Empty(Messages());
        service.Refresh(DateTime.Now.AddDays(31), force: true);
        Assert.Contains("30.00", Assert.Single(Messages()));
        Receive(fx, supplier, 3_000);
        service.Refresh(DateTime.Now.AddDays(31), force: true);
        Assert.Empty(Messages());
    }

    [Fact]
    public void OldestCredit_IsUsedFirst()
    {
        static SupplierCreditMovement Move(string at, long amount) => new() { OccurredAtUtc = at, AmountMinor = amount };
        Assert.Equal("2", SupplierCreditRules.OpenSince([Move("1", 100), Move("2", 50), Move("3", -100)]));
        Assert.Equal("1", SupplierCreditRules.OpenSince([Move("1", 100), Move("2", 50), Move("3", -99)]));
        Assert.Null(SupplierCreditRules.OpenSince([Move("1", 100), Move("3", -100)]));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string Supplier(TestDatabaseFixture fx) => fx.SaveSupplier(new Supplier { Name = "المورد " + Guid.NewGuid().ToString("N")[..4] }).Id;

    private static string Medicine(TestDatabaseFixture fx) =>
        fx.SaveMedicine(new Medicine { ArabicName = "صنف", SalePriceMinor = 2_000, DefaultPurchasePriceMinor = 1_000 }).Id;

    private static List<PurchaseCreateItemRequest> Line(string medicineId, int quantity, long cost) =>
        [new() { MedicineId = medicineId, BatchNumber = "B1", ExpiryDate = Expiry, Quantity = quantity, UnitCostMinor = cost }];

    /// <summary>Ten units at 10.00, paid in full.</summary>
    private static (string Supplier, Purchase Purchase) PaidInvoice(TestDatabaseFixture fx)
    {
        var supplier = Supplier(fx);
        return (supplier, Buy(fx, supplier, 10, paid: 10_000));
    }

    private static Purchase Buy(
        TestDatabaseFixture fx, string? supplierId, int quantity, long paid = 0, long cost = 1_000,
        PurchasePaymentMode mode = PurchasePaymentMode.ManualAmount, long credit = 0, string? request = null) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId, RecordedByUserId = fx.Admin.Id, PaidAmountMinor = paid, PaymentMode = mode,
            SupplierCreditMinor = credit, ClientRequestId = request, Items = Line(Medicine(fx), quantity, cost)
        });

    private static PurchaseReturnRecord Return(
        TestDatabaseFixture fx, Purchase purchase, int quantity, string? request = null, long received = 0, string? account = null) =>
        fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id, ActingUserId = fx.Admin.Id, ClientRequestId = request ?? $"r{quantity}", Reason = "تالف",
            RefundMethod = PaymentMethods.SupplierCredit,
            ReceivedNow = received == 0 ? null : new SupplierCreditReceiptRequest { AmountMinor = received, FinancialAccountId = account },
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = fx.Purchases.GetById(purchase.Id)!.Items[0].Id, Quantity = quantity }]
        });

    private static SupplierCreditMovement Receive(
        TestDatabaseFixture fx, string supplierId, long amount, string? request = null, string? user = null, string? currency = null, long? receivedMinor = null) =>
        fx.Purchases.ReceiveSupplierCredit(new SupplierCreditReceiptRequest
        {
            SupplierId = supplierId, AmountMinor = amount, ReceivedMinor = receivedMinor, CurrencyCode = currency,
            RecordedByUserId = user ?? fx.Admin.Id, ClientRequestId = request
        });

    private static PurchasePayment Pay(
        TestDatabaseFixture fx, string supplierId, string purchaseId, long amount, string method = PaymentMethods.SupplierCredit) =>
        new SupplierAccountService(fx.Suppliers, fx.Purchases).CollectPaymentForPurchase(
            supplierId, purchaseId, amount, method, fx.Admin.Id, null, Guid.NewGuid().ToString("D"));

    private static long Credit(TestDatabaseFixture fx, string supplierId) =>
        fx.Suppliers.GetById(supplierId)!.Credits.Sum(c => c.NativeMinor);

    private static long Cash(TestDatabaseFixture fx, bool foreign = true) => Scalar(fx, $"""
        SELECT COALESCE(SUM(l.DebitMinor - l.CreditMinor), 0) FROM JournalLines l
        INNER JOIN Accounts a ON a.Id = l.AccountId INNER JOIN FinancialAccounts f ON f.AccountId = a.Id
        {(foreign ? "" : "WHERE f.CurrencyCode IS NULL")};
        """);

    private static void AssertBalanced(TestDatabaseFixture fx)
    {
        var report = new AccountingReportRepository(fx.Factory).CheckIntegrity();
        Assert.True(report.Findings.All(f => !f.IsError && f.Code != "SC"), string.Join("\n", report.Findings.Select(f => f.ToString())));
        Assert.Equal(0, Scalar(fx, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        Assert.Equal(
            Scalar(fx, "SELECT COALESCE(SUM(AmountMinor), 0) FROM SupplierCreditMovements;"),
            Scalar(fx, "SELECT COALESCE(SUM(l.DebitMinor - l.CreditMinor), 0) FROM JournalLines l INNER JOIN Accounts a ON a.Id = l.AccountId WHERE a.Code = '1250';"));
    }

    private static long Scalar(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
