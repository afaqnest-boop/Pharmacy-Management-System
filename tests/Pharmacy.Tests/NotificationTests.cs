using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Notifications;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class NotificationTests
{
    private static readonly NotificationQuery Active = new(NotificationStates.Active);

    // ── Creation ────────────────────────────────────────────────────────────

    [Fact]
    public void Inventory_RaisesOneNotificationPerProblem_WithItsSeverity()
    {
        using var fx = new TestDatabaseFixture();
        var expired = Stock(fx, "منتهي", 20, -1);
        var today = Stock(fx, "ينتهي اليوم", 20, 0);
        var near = Stock(fx, "قريب", 20, 30);
        var low = Stock(fx, "منخفض", 3, 400);
        var empty = Stock(fx, "نافد", 5, 400);
        fx.AdjustBatch(empty.Id, "LOT", Date(400), -5, 100, StockMovementTypes.Adjustment);
        var healthy = Stock(fx, "سليم", 50, 400);
        var neverStocked = fx.SaveMedicine(new Medicine { ArabicName = "بلا رصيد سابق", SalePriceMinor = 100, ReorderLevel = 5 });
        var service = Service(fx);

        Assert.True(service.Refresh());

        var items = All(fx, service);
        Assert.Equal(NotificationSeverity.Critical, Assert.Single(items, i => i.Type == NotificationTypes.ExpiredBatch).Severity);
        Assert.Equal(2, items.Count(i => i.Type == NotificationTypes.NearExpiryBatch));
        Assert.Contains(items, i => i.Type == NotificationTypes.NearExpiryBatch && i.Title.Contains(today.ArabicName));
        Assert.Contains(items, i => i.Type == NotificationTypes.NearExpiryBatch && i.Title.Contains(near.ArabicName));
        Assert.Contains(items, i => i.Type == NotificationTypes.ExpiredBatch && i.Title.Contains(expired.ArabicName));
        Assert.Equal(low.Id, Assert.Single(items, i => i.Type == NotificationTypes.LowStock).EntityId);
        // Expired units cannot be sold, so a medicine that has nothing else is out of stock too.
        Assert.Contains(items, i => i.Type == NotificationTypes.OutOfStock && i.EntityId == expired.Id);
        var outOfStock = Assert.Single(items, i => i.Type == NotificationTypes.OutOfStock && i.EntityId != expired.Id);
        Assert.Equal(empty.Id, outOfStock.EntityId);
        Assert.Equal(NotificationSeverity.Critical, outOfStock.Severity);
        Assert.DoesNotContain(items, i => i.EntityId == healthy.Id || i.EntityId == neverStocked.Id);
    }

    [Fact]
    public void CustomerDebts_TotalIsOneNotification_AndOldOrExcessDebtIsNamed()
    {
        using var fx = new TestDatabaseFixture();
        var first = fx.SaveCustomer(new Customer { Name = "الأول", OpeningDebtMinor = 5000 });
        fx.SaveCustomer(new Customer { Name = "الثاني", OpeningDebtMinor = 3000 });
        var service = Service(fx);
        service.Refresh();

        var items = All(fx, service);
        Assert.Contains("80.00", Assert.Single(items, i => i.Type == NotificationTypes.CustomerDebtsTotal).Message);
        Assert.DoesNotContain(items, i => i.Type is NotificationTypes.CustomerDebtOverdue or NotificationTypes.CustomerCreditExceeded);

        Exec(fx, $"UPDATE CustomerOpeningDebts SET CreatedAtUtc = '{UtcClock.ToIso(DateTime.UtcNow.AddDays(-31))}' WHERE CustomerId = '{first.Id}';");
        Exec(fx, $"UPDATE Customers SET CreditLimitMinor = 1000 WHERE Id = '{first.Id}';");
        service.Refresh(force: true);

        items = All(fx, service);
        Assert.Equal(first.Id, Assert.Single(items, i => i.Type == NotificationTypes.CustomerDebtOverdue).EntityId);
        Assert.Equal(first.Id, Assert.Single(items, i => i.Type == NotificationTypes.CustomerCreditExceeded).EntityId);
    }

    [Fact]
    public void OverdueSalesDebt_IsReported_UntilItIsCollected()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "آجل", 50, 400);
        var customer = fx.SaveCustomer(new Customer { Name = "آجل" });
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 400,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var service = Service(fx);

        service.Refresh(DateTime.Now.AddDays(29));
        Assert.DoesNotContain(All(fx, service), i => i.Type == NotificationTypes.CustomerDebtOverdue);
        service.Refresh(DateTime.Now.AddDays(31));
        Assert.Contains("6.00", Assert.Single(All(fx, service), i => i.Type == NotificationTypes.CustomerDebtOverdue).Message);

        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 600,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = sale.Id, AmountMinor = 600 }]
        });
        service.Refresh(DateTime.Now.AddDays(31));
        Assert.DoesNotContain(All(fx, service), i => i.Type is NotificationTypes.CustomerDebtOverdue or NotificationTypes.CustomerDebtsTotal);
    }

    [Fact]
    public void CreditSale_WithAnAgreedDay_IsAnnounced_UntilPaid_AndTheDayIsOptional()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "آجل", 50, 400);
        var customer = fx.SaveCustomer(new Customer { Name = "أحمد" });
        Sale Sell(DateTime? due, long paid) => fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id, CustomerId = customer.Id, PaidAmountMinor = paid, DueDate = due,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var day = DateTime.Today.AddDays(40);
        Assert.Null(fx.Sales.GetById(Sell(day, 1000).Id)!.DueDate);
        var sale = Sell(day, 400);
        Assert.Equal(Date(40), fx.Sales.GetById(sale.Id)!.DueDate);
        var service = Service(fx);
        List<Notification> Items(params string[] types) => All(fx, service).Where(i => types.Contains(i.Type)).ToList();
        List<Notification> Due() => Items(NotificationTypes.CustomerDueTomorrow, NotificationTypes.CustomerDue);

        // Not late while the agreed day is still ahead, even after 30 days.
        service.Refresh(day.AddDays(-2).AddHours(12));
        Assert.Empty(Due());
        Assert.Empty(Items(NotificationTypes.CustomerDebtOverdue));
        service.Refresh(day.AddDays(-1).AddHours(12));
        var before = Assert.Single(Due());
        Assert.Equal((NotificationTypes.CustomerDueTomorrow, sale.Id), (before.Type, before.EntityId));
        Assert.Contains("6.00", before.Message);
        service.Refresh(day.AddHours(12));
        Assert.Equal(NotificationTypes.CustomerDue, Assert.Single(Due()).Type);
        service.Refresh(day.AddDays(3));
        Assert.Equal(NotificationTypes.CustomerDue, Assert.Single(Due()).Type);

        new CustomerAccountService(fx.Customers, fx.Sales).CollectOutstandingDebt(
            customer.Id, 600, PaymentMethods.Cash, fx.Admin.Id, notes: null, clientRequestId: "due-paid");
        service.Refresh(day.AddDays(3).AddHours(1));
        Assert.Empty(Due());

        Assert.Null(fx.Sales.GetById(Sell(null, 0).Id)!.DueDate);
        service.Refresh(day.AddDays(4));
        Assert.Empty(Due());
        Assert.Single(Items(NotificationTypes.CustomerDebtOverdue));
    }

    [Fact]
    public void Purchases_RaiseReceiptAndSupplierNotifications_AndTheReceiptExpires()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var purchase = Purchase(fx, supplier.Id);
        var service = Service(fx);
        service.Refresh();

        var items = All(fx, service);
        var receipt = Assert.Single(items, i => i.Type == NotificationTypes.PurchaseReceived);
        Assert.Equal(NotificationSeverity.Success, receipt.Severity);
        Assert.Equal(purchase.Id, receipt.EntityId);
        Assert.Contains("10.00", Assert.Single(items, i => i.Type == NotificationTypes.SupplierBalancesTotal).Message);
        Assert.DoesNotContain(items, i => i.Type == NotificationTypes.SupplierBalanceOverdue);

        service.Refresh(DateTime.Now.AddDays(31));
        items = All(fx, service);
        Assert.DoesNotContain(items, i => i.Type == NotificationTypes.PurchaseReceived);
        Assert.Equal(supplier.Id, Assert.Single(items, i => i.Type == NotificationTypes.SupplierBalanceOverdue).EntityId);
    }

    [Fact]
    public void CreditPurchase_IsAnnouncedTheDayBefore_AndAgainOnTheDay_UntilPaid()
    {
        using var fx = new TestDatabaseFixture();
        var supplier = fx.SaveSupplier(new Supplier { Name = "المورد" });
        var undated = Purchase(fx, supplier.Id);
        Assert.Null(fx.Purchases.GetById(undated.Id)!.DueDate);
        var due = DateTime.Today.AddDays(10);
        var purchase = Purchase(fx, supplier.Id, due);
        Assert.Equal(Date(10), fx.Purchases.GetById(purchase.Id)!.DueDate);
        var service = Service(fx);
        List<Notification> DueItems() => All(fx, service)
            .Where(i => i.Type is NotificationTypes.PurchaseDueTomorrow or NotificationTypes.PurchaseDue).ToList();

        service.Refresh(due.AddDays(-2).AddHours(12));
        Assert.Empty(DueItems());
        service.Refresh(due.AddDays(-1).AddHours(12));
        var before = Assert.Single(DueItems());
        Assert.Equal((NotificationTypes.PurchaseDueTomorrow, purchase.Id), (before.Type, before.EntityId));
        Assert.Contains("10.00", before.Message);
        service.Refresh(due.AddHours(12));
        Assert.Equal(NotificationTypes.PurchaseDue, Assert.Single(DueItems()).Type);
        service.Refresh(due.AddDays(3));
        Assert.Equal(NotificationTypes.PurchaseDue, Assert.Single(DueItems()).Type);

        fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = supplier.Id,
            AmountMinor = 1000,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = 1000 }]
        });
        service.Refresh(due.AddDays(3));
        Assert.Empty(DueItems());
    }

    [Fact]
    public void Accounts_NegativeBalancesAreReported_AndCashboxOnlyAfterOpening()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "نقد", 50, 400);
        var service = Service(fx);
        service.Refresh();
        Assert.DoesNotContain(All(fx, service), i => i.Type == NotificationTypes.CashboxNotOpened);

        Sell(fx, medicine);
        service.Refresh();
        Assert.Contains(All(fx, service), i => i.Type == NotificationTypes.CashboxNotOpened);

        // A cash refund larger than the drawer, then the opening flag: the ledger rows themselves cannot be edited.
        Post(fx, "1110", 5000);
        Post(fx, "1120", 700);
        service.Refresh(force: true);
        Assert.DoesNotContain(All(fx, service), i => i.Type == NotificationTypes.CashboxNegative);
        Exec(fx, "UPDATE AppSettings SET Value = 'true' WHERE Key = 'CashboxOpened';");
        service.Refresh(force: true);

        var items = All(fx, service);
        Assert.DoesNotContain(items, i => i.Type == NotificationTypes.CashboxNotOpened);
        Assert.Equal(NotificationSeverity.Critical, Assert.Single(items, i => i.Type == NotificationTypes.CashboxNegative).Severity);
        // The bank account is allowed to be negative, so it is a warning.
        Assert.Equal(NotificationSeverity.Warning, Assert.Single(items, i => i.Type == NotificationTypes.AccountNegative).Severity);
    }

    [Fact]
    public void System_ReportsRejectedSyncAndLateBackup()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "مزامنة", 50, 400);
        fx.Settings.UpdateLastAutoBackupDate(Date(0));
        var service = Service(fx);
        service.Refresh();
        Assert.DoesNotContain(All(fx, service), i => i.Type is NotificationTypes.SyncFailed or NotificationTypes.BackupOverdue);

        fx.Settings.UpdateLastAutoBackupDate(Date(-4));
        Exec(fx, "UPDATE SyncOutbox SET Status = 'DeadLetter' WHERE SeqNo = (SELECT MIN(SeqNo) FROM SyncOutbox);");
        Assert.True(service.Refresh());
        Assert.Single(All(fx, service), i => i.Type == NotificationTypes.SyncFailed);
        Assert.Single(All(fx, service), i => i.Type == NotificationTypes.BackupOverdue);
    }

    [Fact]
    public void MoneyOperations_AreReported_ReadForWhoeverDidThem_AndExpire()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        var manager = fx.Users.Create("manager2", "1234", "مدير آخر", UserRoles.Admin, actingUserId: fx.Admin.Id);
        var assistant = fx.Users.Create("assistant", "1234", "مساعد", UserRoles.AssistantManager, actingUserId: fx.Admin.Id);
        var cashbox = new Pharmacy.Data.Repositories.CashboxRepository(fx.Factory, fx.UnitOfWork);
        cashbox.ConfirmOpening(new() { CountedCashMinor = 50_000, ActingUserId = fx.Admin.Id, ClientRequestId = NewId() });
        Pharmacy.Core.Accounting.CashVoucher Voucher(string type, string category, long amount) => cashbox.PostVoucher(new()
        {
            VoucherType = type, AmountMinor = amount, CategoryId = category, Description = "بيان السند",
            ActingUserId = fx.Admin.Id, ClientRequestId = NewId()
        });
        var receipt = Voucher("Receipt", "cat-svc", 1_200);
        var payment = Voucher("Payment", "cat-rent", 3_400);
        var reversal = cashbox.ReverseVoucher(new() { VoucherId = payment.Id, Reason = "خطأ في المبلغ", ActingUserId = fx.Admin.Id, ClientRequestId = NewId() });

        var transfers = new Pharmacy.Data.Repositories.FinancialTransferRepository(fx.Factory, fx.UnitOfWork);
        var transfer = transfers.Create(new()
        {
            FromFinancialAccountId = "fin-1110", ToFinancialAccountId = "fin-1120", AmountMinor = 700, ActingUserId = fx.Admin.Id, ClientRequestId = NewId()
        });

        var customer = fx.SaveCustomer(new Customer { Name = "عميل السداد", OpeningDebtMinor = 5_000 });
        var debt = Text(fx, $"SELECT Id FROM CustomerOpeningDebts WHERE CustomerId = '{customer.Id}';");
        var collected = fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id, AmountMinor = 900, PaymentMethod = PaymentMethods.Cash, RecordedByUserId = fx.Admin.Id,
            Allocations = [new CustomerPaymentAllocationRequest { OpeningDebtId = debt, AmountMinor = 900 }]
        });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد السداد" });
        var purchase = Purchase(fx, supplier.Id);
        var paid = fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = supplier.Id, AmountMinor = 400, PaymentMethod = PaymentMethods.Cash, RecordedByUserId = fx.Admin.Id,
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = 400 }]
        });
        service.Refresh();

        string[] types = [NotificationTypes.CashVoucher, NotificationTypes.FinancialTransfer, NotificationTypes.CustomerPayment, NotificationTypes.SupplierPayment];
        var mine = All(fx, service).Where(i => types.Contains(i.Type)).ToList();
        Assert.Equal(new[] { receipt.Id, payment.Id, reversal.Id, transfer.Id, collected.Id, paid.Id }.Order(), mine.Select(i => i.EntityId).Order());
        Assert.All(mine, i => Assert.True(i.IsRead));
        Assert.All(mine, i => Assert.Equal(i.EntityId == reversal.Id ? NotificationSeverity.Warning : NotificationSeverity.Information, i.Severity));
        Assert.All(mine, i => Assert.Contains(fx.Admin.FullName, i.Message));
        var reversed = mine.Single(i => i.EntityId == reversal.Id);
        Assert.Contains(payment.VoucherNumber, reversed.Title);
        Assert.Contains("خطأ في المبلغ", reversed.Message);
        Assert.Contains("34.00", reversed.Message);
        Assert.Contains("9.00", mine.Single(i => i.EntityId == collected.Id).Message);
        Assert.Contains("4.00", mine.Single(i => i.EntityId == paid.Id).Message);
        Assert.Contains(transfer.TransferNumber, mine.Single(i => i.EntityId == transfer.Id).Message);

        // Others have not read them; transfers follow the accounting screen, which the assistant does not have.
        var others = All(fx, service, user: manager).Where(i => types.Contains(i.Type)).ToList();
        Assert.Equal(6, others.Count);
        Assert.All(others, i => Assert.False(i.IsRead));
        Assert.Equal(5, All(fx, service, user: assistant).Count(i => types.Contains(i.Type)));
        Assert.Empty(All(fx, service, user: Cashier(fx, AppNavKeys.Cashbox, AppNavKeys.Customers, AppNavKeys.Suppliers)).Where(i => types.Contains(i.Type)));
        Assert.Equal(reversal.Id, Assert.Single(service.ClaimForDesktop(manager.Id, NotificationSeverity.Warning), i => types.Contains(i.Type)).EntityId);

        // An unchanged operation is not written again.
        var stamps = Text(fx, "SELECT GROUP_CONCAT(UpdatedAtUtc) FROM Notifications WHERE Type = 'CashVoucher';");
        Thread.Sleep(5);
        service.Refresh(force: true);
        Assert.Equal(stamps, Text(fx, "SELECT GROUP_CONCAT(UpdatedAtUtc) FROM Notifications WHERE Type = 'CashVoucher';"));

        service.Refresh(DateTime.Now.AddDays(3));
        Assert.DoesNotContain(All(fx, service), i => types.Contains(i.Type));
    }

    [Fact]
    public void MoneyPaidWithAnInvoice_IsNotReportedOnItsOwn()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "بيع", 50, 400);
        var customer = fx.SaveCustomer(new Customer { Name = "مشتر" });
        Sell(fx, medicine);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id, CustomerId = customer.Id, PaidAmountMinor = 400,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var supplier = fx.SaveSupplier(new Supplier { Name = "مورد" });
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplier.Id, RecordedByUserId = fx.Admin.Id, PaidAmountMinor = 300, PaymentMethod = PaymentMethods.Cash,
            Items = [new PurchaseCreateItemRequest { MedicineId = medicine.Id, BatchNumber = "P1", ExpiryDate = Date(400), Quantity = 5, UnitCostMinor = 200 }]
        });
        Assert.Equal(2, Scalar(fx, "SELECT COUNT(*) FROM SalePayments;"));
        Assert.Equal(1, Scalar(fx, "SELECT COUNT(*) FROM PurchasePayments;"));
        var service = Service(fx);
        service.Refresh();
        Assert.DoesNotContain(All(fx, service), i => i.Type is NotificationTypes.CustomerPayment or NotificationTypes.SupplierPayment);
    }

    // ── Duplicates and stored state ─────────────────────────────────────────

    [Fact]
    public void RepeatedRefreshAndRestart_KeepTheSameNotification()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "منخفض", 3, 400);
        Service(fx).Refresh();
        var before = Assert.Single(All(fx, Service(fx)), i => i.Type == NotificationTypes.LowStock);

        for (var i = 0; i < 3; i++)
        {
            var restarted = Service(fx);
            fx.Initializer.Initialize();
            restarted.Refresh();
            restarted.Refresh(force: true);
        }

        var after = Assert.Single(All(fx, Service(fx), new NotificationQuery()), i => i.Type == NotificationTypes.LowStock);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.RaisedAtUtc, after.RaisedAtUtc);
    }

    [Fact]
    public void Refresh_SkipsTheScan_UntilSomethingIsSaved()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "بيع", 12, 400);
        var service = Service(fx);

        Assert.True(service.Refresh());
        Assert.False(service.Refresh());
        service.MarkAllRead(fx.Admin.Id);
        Assert.False(service.Refresh());
        Sell(fx, medicine);
        Assert.True(service.Refresh());
        Assert.False(service.Refresh());
        Assert.True(service.Refresh(DateTime.Now.AddMinutes(31)));
    }

    [Fact]
    public void ChangedQuantity_UpdatesTheTextInPlace_AndStaysRead()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "منخفض", 5, 400);
        var service = Service(fx);
        service.Refresh();
        service.MarkAllRead(fx.Admin.Id);
        var before = Assert.Single(All(fx, service), i => i.Type == NotificationTypes.LowStock);

        Sell(fx, medicine);
        service.Refresh();

        var after = Assert.Single(All(fx, service), i => i.Type == NotificationTypes.LowStock);
        Assert.Equal(before.Id, after.Id);
        Assert.NotEqual(before.Message, after.Message);
        Assert.True(after.IsRead);
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    [Fact]
    public void Reading_IsPerUser_AndNeverResolves()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "أ", 3, 400);
        Stock(fx, "ب", 3, 400);
        var cashier = Cashier(fx, AppNavKeys.Inventory);
        var service = Service(fx);
        service.Refresh();
        var stock = new NotificationQuery(NotificationStates.Active, Category: NotificationCategories.Inventory);
        var unread = stock with { UnreadOnly = true };
        var item = service.List(fx.Admin.Id, stock, 10)[0];

        service.MarkRead(fx.Admin.Id, item.Id);
        service.MarkRead(fx.Admin.Id, item.Id);
        service.Refresh(force: true);

        Assert.Equal(1, service.Count(fx.Admin.Id, unread));
        Assert.Equal(2, service.Count(fx.Admin.Id, stock));
        Assert.Equal(2, service.Count(cashier.Id, unread));

        service.MarkAllRead(fx.Admin.Id);
        Assert.Equal(0, service.GetSnapshot(fx.Admin.Id).UnreadCount);
        Assert.Equal(2, service.Count(fx.Admin.Id, stock));
        Assert.Equal(2, service.GetSnapshot(cashier.Id).UnreadCount);
    }

    // ── Resolution and reappearance ─────────────────────────────────────────

    [Fact]
    public void FixedProblem_IsResolved_AndComesBackUnreadAsANewEntry()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "متكرر", 3, 400);
        var service = Service(fx);
        service.Refresh();
        service.MarkAllRead(fx.Admin.Id);
        var first = Assert.Single(All(fx, service), i => i.Type == NotificationTypes.LowStock);

        fx.AdjustBatch(medicine.Id, "LOT", Date(400), 50, 100, StockMovementTypes.Adjustment);
        service.Refresh();
        Assert.DoesNotContain(All(fx, service), i => i.Type == NotificationTypes.LowStock);
        var resolved = Assert.Single(All(fx, service, new NotificationQuery(NotificationStates.Resolved)), i => i.Type == NotificationTypes.LowStock);
        Assert.Equal(first.Id, resolved.Id);
        Assert.NotNull(resolved.ResolvedAtUtc);

        fx.AdjustBatch(medicine.Id, "LOT", Date(400), -50, 100, StockMovementTypes.Adjustment);
        service.Refresh();
        var again = Assert.Single(All(fx, service), i => i.Type == NotificationTypes.LowStock);
        Assert.NotEqual(first.Id, again.Id);
        Assert.False(again.IsRead);
        Assert.Equal(2, All(fx, service, new NotificationQuery()).Count(i => i.Type == NotificationTypes.LowStock));
    }

    [Fact]
    public void FailedSale_IsRecordedOnce_AndResolvedByTheNextSale()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "بيع", 50, 400);
        var service = Service(fx);
        service.ReportFailure(NotificationOperations.Sale, "disk I/O error");
        service.MarkAllRead(fx.Admin.Id);
        service.ReportFailure(NotificationOperations.Sale, "database is locked");
        service.Refresh();

        var failure = Assert.Single(All(fx, service), i => i.Type == NotificationTypes.OperationFailed);
        Assert.Equal("database is locked", failure.Message);
        Assert.Equal(NotificationSeverity.Critical, failure.Severity);
        Assert.False(failure.IsRead);

        Thread.Sleep(5);
        Sell(fx, medicine);
        service.Refresh();
        Assert.DoesNotContain(All(fx, service), i => i.Type == NotificationTypes.OperationFailed);
    }

    [Fact]
    public void OldFailureWithoutLaterSuccess_LeavesTheActiveList()
    {
        using var fx = new TestDatabaseFixture();
        var service = Service(fx);
        service.ReportFailure(NotificationOperations.Application, "خطأ");
        service.Refresh(DateTime.Now.AddDays(6));
        Assert.Contains(All(fx, service), i => i.Type == NotificationTypes.OperationFailed);
        service.Refresh(DateTime.Now.AddDays(8));
        Assert.DoesNotContain(All(fx, service), i => i.Type == NotificationTypes.OperationFailed);
    }

    [Fact]
    public void RejectedInput_IsNotAFailure()
    {
        Assert.False(NotificationRules.IsUnexpectedFailure(new ArgumentException("السلة فارغة")));
        Assert.False(NotificationRules.IsUnexpectedFailure(new InvalidOperationException("غير كافية")));
        Assert.True(NotificationRules.IsUnexpectedFailure(new SqliteException("disk I/O error", 10)));
        Assert.True(NotificationRules.IsUnexpectedFailure(new IOException()));
    }

    // ── Permissions ─────────────────────────────────────────────────────────

    [Fact]
    public void Cashier_SeesOnlyPermittedTypes_AndCannotMarkOthers()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "منخفض", 3, 400);
        fx.SaveCustomer(new Customer { Name = "مدين", OpeningDebtMinor = 5000 });
        fx.SaveSupplier(new Supplier { Name = "دائن", OpeningBalanceMinor = 7000 });
        // The suppliers tab is granted on purpose: supplier totals stay with the administrator all the same.
        var cashier = Cashier(fx, AppNavKeys.Inventory, AppNavKeys.Customers, AppNavKeys.Suppliers, AppNavKeys.Cashbox);
        var posOnly = Cashier(fx, AppNavKeys.Pos);
        var service = Service(fx);
        service.Refresh();

        Assert.Equal([NotificationTypes.LowStock], All(fx, service, Active, cashier).Select(i => i.Type).Distinct());
        Assert.Empty(All(fx, service, Active, posOnly));
        Assert.Equal(0, service.GetSnapshot(posOnly.Id).UnreadCount);

        var restricted = Assert.Single(All(fx, service), i => i.Type == NotificationTypes.SupplierBalancesTotal);
        service.MarkRead(cashier.Id, restricted.Id);
        service.MarkAllRead(cashier.Id);
        Assert.Equal(1L, Scalar(fx, $"SELECT COUNT(*) FROM NotificationReads WHERE UserId = '{cashier.Id}';"));
    }

    [Fact]
    public void WithoutThePermission_NothingIsShown_EvenToAManager()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "منخفض", 3, 400);
        var service = Service(fx);
        service.Refresh();
        foreach (var (role, tabs) in new[] { (UserRoles.Cashier, new[] { AppNavKeys.Inventory }), (UserRoles.Admin, AppNavKeys.All.Select(x => x.Key).ToArray()) })
        {
            var user = fx.Users.Create("n-" + role, "1234", "مستخدم", role, allowedTabs: AppNavKeys.Serialize(tabs), actingUserId: fx.Admin.Id);
            Assert.False(NotificationRules.IsGranted(user));
            Assert.Empty(All(fx, service, Active, user));
            Assert.Equal(0, service.GetSnapshot(user.Id).UnreadCount);
            fx.Users.Update(user.Id, user.FullName, role, isActive: true, allowedTabs: AppNavKeys.Serialize([.. tabs, AppNavKeys.Notifications]), actingUserId: fx.Admin.Id);
            Assert.NotEmpty(All(fx, service, Active, user));
        }
    }

    [Fact]
    public void Migration39_KeepsNotificationsForExistingUsers_Once()
    {
        using var fx = new TestDatabaseFixture();
        var user = Cashier(fx, AppNavKeys.Pos);
        Exec(fx, $"UPDATE Users SET AllowedTabs = 'pos,inventory' WHERE Id = '{user.Id}'; DELETE FROM SchemaMigrations WHERE Version >= 39;");
        fx.Initializer.Initialize();
        Assert.Equal(1L, Scalar(fx, $"SELECT COUNT(*) FROM Users WHERE Id = '{user.Id}' AND AllowedTabs = 'pos,inventory,notifications';"));
        // Taken away by the manager: the next start does not give it back.
        Exec(fx, $"UPDATE Users SET AllowedTabs = 'pos' WHERE Id = '{user.Id}';");
        fx.Initializer.Initialize();
        Assert.Equal(1L, Scalar(fx, $"SELECT COUNT(*) FROM Users WHERE Id = '{user.Id}' AND AllowedTabs = 'pos';"));
    }

    [Fact]
    public void Permission_FollowsTheStoredUser_NotTheSignedInCopy()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "منخفض", 3, 400);
        var cashier = Cashier(fx, AppNavKeys.Inventory);
        var service = Service(fx);
        service.Refresh();
        Assert.NotEmpty(All(fx, service, Active, cashier));

        Exec(fx, $"UPDATE Users SET AllowedTabs = 'pos,notifications' WHERE Id = '{cashier.Id}';");
        Assert.Empty(All(fx, service, Active, cashier));
        Exec(fx, $"UPDATE Users SET AllowedTabs = 'inventory,notifications', IsActive = 0 WHERE Id = '{cashier.Id}';");
        Assert.Empty(All(fx, service, Active, cashier));
    }

    [Fact]
    public void Accountant_SeesFinancialAlerts_AndAGrantedScreenBringsItsOwn()
    {
        static User Of(string role, params string[] tabs) =>
            new() { Role = role, IsActive = true, AllowedTabs = AppNavKeys.Serialize([.. tabs, AppNavKeys.Notifications]) };
        static bool Sees(User user, string type) => NotificationRules.CanSee(user, NotificationRules.Find(type)!);
        var accountant = Of(UserRoles.Accountant, AppNavKeys.AccountantDefaults);
        foreach (var type in new[] { NotificationTypes.SupplierBalancesTotal, NotificationTypes.CashVoucher, NotificationTypes.FinancialTransfer, NotificationTypes.AccountNegative })
            Assert.True(Sees(accountant, type), type);
        Assert.False(Sees(accountant, NotificationTypes.BackupOverdue));
        Assert.False(Sees(accountant, NotificationTypes.HandoverPending));
        Assert.True(Sees(Of(UserRoles.Cashier, AppNavKeys.CashierBoxes), NotificationTypes.HandoverPending));
        Assert.False(Sees(Of(UserRoles.Cashier, AppNavKeys.Cashbox, AppNavKeys.Suppliers), NotificationTypes.CashVoucher));
    }

    [Fact]
    public void EveryType_HasOneRule_AndLeadsToAKnownScreen()
    {
        var declared = typeof(NotificationTypes).GetFields().Select(f => (string)f.GetValue(null)!).Order().ToList();
        Assert.Equal(declared, NotificationRules.All.Select(d => d.Type).Order());
        Assert.All(NotificationRules.All, d => Assert.Contains(AppNavKeys.All, screen => screen.Key == d.Screen));
    }

    // ── Desktop alerts ──────────────────────────────────────────────────────

    [Fact]
    public void DesktopClaim_ReturnsEachNotificationOnce_AlsoAfterRestart()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "منخفض", 3, 400);
        var expired = Stock(fx, "منتهي", 20, -1);
        fx.AdjustBatch(expired.Id, "NEW", Date(400), 50, 100, StockMovementTypes.Adjustment);
        Purchase(fx, fx.SaveSupplier(new Supplier { Name = "المورد" }).Id);
        fx.Settings.UpdateLastAutoBackupDate(Date(0));
        var service = Service(fx);
        service.Refresh();

        Assert.Equal(NotificationTypes.ExpiredBatch, Assert.Single(service.ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Critical)).Type);
        // Success (purchase received) and information stay inside the program.
        var warnings = service.ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Warning);
        Assert.Contains(warnings, n => n.Type == NotificationTypes.LowStock);
        Assert.All(warnings, n => Assert.Equal(NotificationSeverity.Warning, n.Severity));
        fx.Initializer.Initialize();
        Service(fx).Refresh(force: true);
        Assert.Empty(Service(fx).ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Warning));

        fx.AdjustBatch(medicine.Id, "LOT", Date(400), 50, 100, StockMovementTypes.Adjustment);
        service.Refresh();
        fx.AdjustBatch(medicine.Id, "LOT", Date(400), -50, 100, StockMovementTypes.Adjustment);
        service.Refresh();
        Assert.Equal(NotificationTypes.LowStock, Assert.Single(service.ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Warning)).Type);
    }

    [Fact]
    public void DesktopClaim_SkipsReadAndForbidden_AndFindChecksPermission()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "منخفض", 3, 400);
        fx.SaveSupplier(new Supplier { Name = "دائن", OpeningBalanceMinor = 7000 });
        var cashier = Cashier(fx, AppNavKeys.Inventory, AppNavKeys.Suppliers);
        var posOnly = Cashier(fx, AppNavKeys.Pos);
        var service = Service(fx);
        service.Refresh();

        Assert.Empty(service.ClaimForDesktop(posOnly.Id, NotificationSeverity.Success));
        Assert.Equal([NotificationTypes.LowStock], service.ClaimForDesktop(cashier.Id, NotificationSeverity.Success).Select(n => n.Type));
        var total = Assert.Single(All(fx, service), n => n.Type == NotificationTypes.SupplierBalancesTotal);
        Assert.Null(service.Find(cashier.Id, total.Id));
        Assert.Equal(total.Id, service.Find(fx.Admin.Id, total.Id)?.Id);

        service.MarkAllRead(fx.Admin.Id);
        Assert.Empty(service.ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Success));
        // The same failure happening again is worth a new alert.
        service.ReportFailure(NotificationOperations.Sale, "1");
        Assert.Single(service.ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Critical));
        service.ReportFailure(NotificationOperations.Sale, "2");
        Assert.Single(service.ClaimForDesktop(fx.Admin.Id, NotificationSeverity.Critical));
    }

    [Fact]
    public void DesktopRules_SummarizeMany_AndHoldBackWarnings()
    {
        Notification Item(int i, NotificationSeverity s) => new() { Id = "n" + i, Severity = s, Title = "t" + i, Message = "m" };
        var many = Enumerable.Range(0, 5).Select(i => Item(i, i == 3 ? NotificationSeverity.Critical : NotificationSeverity.Warning)).ToList();
        var summary = Assert.Single(DesktopAlertRules.Compose(many));
        Assert.Null(summary.NotificationId);
        Assert.Equal(NotificationSeverity.Critical, summary.Severity);
        Assert.Contains("5", summary.Title);
        Assert.Equal(["n0", "n1", "n2"], DesktopAlertRules.Compose(many.Take(3).ToList()).Select(a => a.NotificationId));

        Assert.Equal(NotificationSeverity.Warning, DesktopAlertRules.Threshold(DesktopAlertLevel.Important, TimeSpan.MaxValue, DesktopAlertRules.WarningInterval));
        Assert.Equal(NotificationSeverity.Critical, DesktopAlertRules.Threshold(DesktopAlertLevel.Important, TimeSpan.FromSeconds(5), DesktopAlertRules.WarningInterval));
        Assert.Equal(NotificationSeverity.Critical, DesktopAlertRules.Threshold(DesktopAlertLevel.CriticalOnly, TimeSpan.MaxValue, DesktopAlertRules.WarningInterval));
        Assert.Null(DesktopAlertRules.Threshold(DesktopAlertLevel.Off, TimeSpan.MaxValue, DesktopAlertRules.WarningInterval));
    }

    // ── Migration ───────────────────────────────────────────────────────────

    [Fact]
    public void Migration36_AddsOnlyItsTables_AndKeepsExistingData()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "قديم", 20, 400);
        Sell(fx, medicine);
        Exec(fx, "DROP TABLE NotificationToasts; DROP TABLE NotificationReads; DROP TABLE Notifications; DELETE FROM SchemaMigrations WHERE Version >= 36;");
        const string schema = "SELECT group_concat(sql, '|') FROM (SELECT sql FROM sqlite_master WHERE tbl_name NOT LIKE 'Notification%' ORDER BY name);";
        const string data = """
            SELECT (SELECT COUNT(*) || ':' || SUM(NetTotalMinor) FROM Sales) || '|' || (SELECT SUM(QuantityRemaining) FROM MedicineBatches)
                || '|' || (SELECT COUNT(*) || ':' || SUM(DebitMinor) FROM JournalLines) || '|' || (SELECT COUNT(*) FROM Users);
            """;
        var (schemaBefore, dataBefore) = (Text(fx, schema), Text(fx, data));

        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        Assert.Equal(1L, Scalar(fx, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 36 AND Name = 'Notifications';"));
        Assert.Equal(schemaBefore, Text(fx, schema));
        Assert.Equal(dataBefore, Text(fx, data));
        Assert.Equal(0L, Scalar(fx, "SELECT COUNT(*) FROM Notifications;"));
        Assert.True(Service(fx).Refresh());
    }

    [Fact]
    public void Database_RejectsASecondActiveNotificationForTheSameProblem()
    {
        using var fx = new TestDatabaseFixture();
        const string insert = """
            INSERT INTO Notifications (Id, NotificationKey, Type, EntityId, Severity, Title, Message, State, RaisedAtUtc, UpdatedAtUtc, ResolvedAtUtc)
            VALUES (hex(randomblob(8)), 'LowStock:x', 'LowStock', 'x', 1, 't', 'm', '{0}', 'now', 'now', {1});
            """;
        Exec(fx, string.Format(insert, "Resolved", "'now'"));
        Exec(fx, string.Format(insert, "Active", "NULL"));
        Exec(fx, string.Format(insert, "Resolved", "'now'"));
        Assert.Throws<SqliteException>(() => Exec(fx, string.Format(insert, "Active", "NULL")));
    }

    // ── Concurrency ─────────────────────────────────────────────────────────

    [Fact]
    public void ParallelServices_NeverCreateDuplicates()
    {
        using var fx = new TestDatabaseFixture();
        for (var i = 0; i < 10; i++)
            Stock(fx, "دواء " + i, 3, 400);

        // Own threads: waiting for the write lock must not hold up pool threads other tests depend on.
        Exception? failure = null;
        var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            try { Service(fx).Refresh(force: true); }
            catch (Exception ex) { failure = ex; }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.Null(failure);

        Assert.Equal(10, All(fx, Service(fx), new NotificationQuery()).Count(i => i.Type == NotificationTypes.LowStock));
    }

    [Fact]
    public async Task Monitor_NeverOverlaps_AndMergesRequestsIntoOneFollowUp()
    {
        using var fx = new TestDatabaseFixture();
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        int running = 0, overlaps = 0, runs = 0;
        using var monitor = new NotificationMonitor(Service(fx), () => null, refresh: () =>
        {
            if (Interlocked.Increment(ref running) > 1)
                Interlocked.Increment(ref overlaps);
            Interlocked.Increment(ref runs);
            entered.Release();
            release.Wait(TimeSpan.FromSeconds(10));
            Interlocked.Decrement(ref running);
        });

        var first = monitor.RefreshAsync();
        Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(10)));
        var others = Enumerable.Range(0, 20).Select(_ => monitor.RefreshAsync()).ToArray();
        Assert.False(first.IsCompleted);
        release.Release(2);
        await Task.WhenAll(others.Append(first)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, runs);
        Assert.Equal(0, overlaps);
    }

    [Fact]
    public async Task Monitor_SurvivesAFailedRefresh_AndPauseHoldsWork()
    {
        using var fx = new TestDatabaseFixture();
        var runs = 0;
        using var monitor = new NotificationMonitor(Service(fx), () => fx.Admin.Id, refresh: () =>
        {
            if (Interlocked.Increment(ref runs) == 1)
                throw new SqliteException("database is locked", 5);
        });
        var published = 0;
        monitor.Changed += _ => Interlocked.Increment(ref published);
        await monitor.RefreshAsync();
        Assert.Equal(0, published);

        Task waiting;
        using (monitor.Pause())
        {
            waiting = monitor.RefreshAsync();
            await Task.Delay(100);
            Assert.Equal(1, runs);
        }
        await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, runs);
        Assert.Equal(1, published);
    }

    [Fact]
    public async Task Monitor_RefreshesAfterAChange_AndStopsAfterDispose()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "منخفض", 12, 400);
        fx.Settings.UpdateLastAutoBackupDate(Date(0));
        var monitor = new NotificationMonitor(Service(fx), () => fx.Admin.Id,
            period: TimeSpan.FromHours(1), debounce: TimeSpan.FromMilliseconds(20));
        var seen = new TaskCompletionSource<NotificationSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += s => { if (s.Recent.Any(i => i.Type == NotificationTypes.LowStock)) seen.TrySetResult(s); };
        await monitor.Start();
        Assert.False(seen.Task.IsCompleted);

        for (var i = 0; i < 3; i++)
            Sell(fx, medicine);
        monitor.RequestRefresh();
        Assert.True((await seen.Task.WaitAsync(TimeSpan.FromSeconds(10))).UnreadCount > 0);

        monitor.Dispose();
        await monitor.RefreshAsync();
        Assert.Equal(0, await monitor.RunAsync(_ => 7));
    }

    [Fact]
    public void Refresh_DoesNotWaitForOrBlockAnOpenSaleTransaction()
    {
        using var fx = new TestDatabaseFixture();
        Stock(fx, "سليم", 50, 400);
        fx.Settings.UpdateLastAutoBackupDate(Date(0));
        var service = Service(fx);
        service.Refresh();

        fx.UnitOfWork.ExecuteImmediate((conn, tx) =>
        {
            // The sale has already written: a shared-cache reader would now wait for its table locks.
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE Medicines SET ArabicName = ArabicName; UPDATE MedicineBatches SET QuantityRemaining = QuantityRemaining;";
                cmd.ExecuteNonQuery();
            }
            // Nothing new to store, so the refresh only reads and must finish while the write lock is held.
            Assert.True(Task.Run(() => service.Refresh(force: true)).Wait(TimeSpan.FromSeconds(4)));
        });
    }

    [Fact]
    public void Committed_IsRaisedAfterTheCommit_AndNeverForARollback()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "بيع", 2, 400);
        var salesSeen = new List<long>();
        // Another connection: it sees the sale only if the commit is already done.
        fx.UnitOfWork.Committed += () => salesSeen.Add(Scalar(fx, "SELECT COUNT(*) FROM Sales;"));

        Sell(fx, medicine);
        Assert.Equal(1, salesSeen[^1]);

        var before = salesSeen.Count;
        Assert.ThrowsAny<Exception>(() => fx.UnitOfWork.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE MedicineBatches SET QuantityRemaining = 0;";
            cmd.ExecuteNonQuery();
            throw new InvalidOperationException("rolled back");
        }));
        Assert.Throws<InvalidOperationException>(() => fx.UnitOfWork.ExecuteImmediate<int>((_, _) => throw new InvalidOperationException()));
        Assert.Equal(before, salesSeen.Count);
        var service = Service(fx);
        service.Refresh();
        Assert.DoesNotContain(All(fx, service), n => n.Type == NotificationTypes.OutOfStock);
    }

    [Fact]
    public void FailingCommitListener_DoesNotFailTheSale()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "بيع", 5, 400);
        fx.UnitOfWork.Committed += () => throw new InvalidOperationException("listener");
        Sell(fx, medicine);
        Assert.Equal(1L, Scalar(fx, "SELECT COUNT(*) FROM Sales;"));
    }

    [Fact]
    public async Task Monitor_ContinuousChanges_DoNotPostponeTheRefresh()
    {
        using var fx = new TestDatabaseFixture();
        var runs = 0;
        using var monitor = new NotificationMonitor(Service(fx), () => null, TimeSpan.FromHours(1),
            TimeSpan.FromMilliseconds(200), () => Interlocked.Increment(ref runs));
        await monitor.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // The requests never pause. A loaded computer may need longer for the background runs, so it gets the time.
        while (clock.ElapsedMilliseconds < 1500 || (Volatile.Read(ref runs) < 3 && clock.ElapsedMilliseconds < 20_000))
        {
            monitor.RequestRefresh();
            Thread.Sleep(10);
        }
        // One at the start, then about one per 200 ms; far fewer than the ~100 requests.
        Assert.InRange(Volatile.Read(ref runs), 3, 3 + clock.ElapsedMilliseconds / 200);
    }

    [Fact]
    public void Sale_IsNotHeldUp_WhileNotificationsAreReading()
    {
        using var fx = new TestDatabaseFixture();
        var medicine = Stock(fx, "بيع", 50, 400);
        using var reader = fx.Factory.WithPrivateCache().OpenConnection();
        using var tx = reader.BeginTransaction(deferred: true);
        using var cmd = reader.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM Sales) + (SELECT COUNT(*) FROM MedicineBatches) + (SELECT COUNT(*) FROM JournalLines);";
        cmd.ExecuteScalar();

        // Fails after the 5 second lock timeout if the open read blocks it.
        Sell(fx, medicine);
        Assert.Equal(1L, Scalar(fx, "SELECT COUNT(*) FROM Sales;"));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string NewId() => Guid.NewGuid().ToString("D");

    private static NotificationService Service(TestDatabaseFixture fx) => new(fx.Factory);

    private static IReadOnlyList<Notification> All(
        TestDatabaseFixture fx, NotificationService service, NotificationQuery? query = null, User? user = null) =>
        service.List((user ?? fx.Admin).Id, query ?? Active, 1000);

    private static string Date(int days) => DateTime.Today.AddDays(days).ToString("yyyy-MM-dd");

    private static Medicine Stock(TestDatabaseFixture fx, string name, int quantity, int expiresInDays)
    {
        var medicine = fx.SaveMedicine(new Medicine { ArabicName = name, SalePriceMinor = 1000, ReorderLevel = 10 });
        fx.AdjustBatch(medicine.Id, "LOT", Date(expiresInDays), quantity, 100, StockMovementTypes.Adjustment);
        return medicine;
    }

    private static void Sell(TestDatabaseFixture fx, Medicine medicine) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicine.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });

    private static Purchase Purchase(TestDatabaseFixture fx, string supplierId, DateTime? dueDate = null)
    {
        var medicine = fx.SaveMedicine(new Medicine { ArabicName = "شراء", SalePriceMinor = 1000, ReorderLevel = 1 });
        return fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supplierId,
            DueDate = dueDate,
            RecordedByUserId = fx.Admin.Id,
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medicine.Id, BatchNumber = "P1", ExpiryDate = Date(400), Quantity = 5, UnitCostMinor = 200
                }
            ]
        });
    }

    private static User Cashier(TestDatabaseFixture fx, params string[] tabs) =>
        fx.Users.Create("c" + Guid.NewGuid().ToString("N")[..8], "1234", "كاشير", UserRoles.Cashier,
            allowedTabs: AppNavKeys.Serialize([.. tabs, AppNavKeys.Notifications]), actingUserId: fx.Admin.Id);

    /// <summary>Takes money out of an account through the ledger, against expenses.</summary>
    private static void Post(TestDatabaseFixture fx, string accountCode, long amount) =>
        fx.UnitOfWork.Execute((conn, tx) => Pharmacy.Data.Accounting.LedgerWriter.Post(conn, tx, new Pharmacy.Core.Accounting.JournalEntryDraft
        {
            SourceType = "CashVoucher",
            SourceId = Guid.NewGuid().ToString("D"),
            Description = "test",
            ResponsibleUserId = fx.Admin.Id,
            Lines =
            [
                new() { AccountCode = "5260", DebitMinor = amount },
                new() { AccountCode = accountCode, CreditMinor = amount }
            ]
        }));

    private static void Exec(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Text(TestDatabaseFixture fx, string sql)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static long Scalar(TestDatabaseFixture fx, string sql) => long.Parse(Text(fx, sql));
}
