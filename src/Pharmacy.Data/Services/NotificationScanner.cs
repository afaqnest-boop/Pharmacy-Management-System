using System.Globalization;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Notifications;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;

namespace Pharmacy.Data.Services;

/// <summary>
/// Reads every condition that deserves a notification right now. Read-only: it never writes and never takes the
/// write lock, so it cannot hold up a sale or a purchase.
/// </summary>
internal static class NotificationScanner
{
    private const string TotalEntity = "all";

    /// <summary>
    /// Changes whenever something that can affect <see cref="Scan"/> was saved. Business writes add an outbox or an
    /// activity row, so comparing the last ids (primary key lookups) avoids re-reading stock and debts for nothing.
    /// </summary>
    public static string Fingerprint(SqliteConnection conn, DateTime today)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT IFNULL((SELECT MAX(SeqNo) FROM SyncOutbox), 0) || '|' ||
                   IFNULL((SELECT MAX(Id) FROM UserActivityLogs), 0) || '|' ||
                   (SELECT COUNT(*) FROM SyncOutbox WHERE Status = 'DeadLetter') || '|' ||
                   IFNULL((SELECT Value FROM AppSettings WHERE Key = 'LastAutoBackupDate'), '');
            """;
        return Day(today) + "|" + cmd.ExecuteScalar();
    }

    public static List<NotificationCandidate> Scan(SqliteConnection conn, SqliteTransaction tx, DateTime now)
    {
        var found = new List<NotificationCandidate>();
        var currency = LedgerWriter.CurrencySymbol(conn, tx);
        string Amount(long minor) => Money.FormatPlain(minor, currency);

        AddExpiry(conn, tx, now.Date, found);
        AddStock(conn, tx, now.Date, found);
        AddSaleShortages(conn, tx, found);
        AddCustomerDebts(conn, tx, now, found, Amount);
        AddSaleDueDates(conn, tx, now.Date, found, Amount);
        AddSupplierBalances(conn, tx, now, found, Amount);
        AddSupplierCredits(conn, tx, now, found, currency);
        AddAccounts(conn, tx, found, Amount);
        AddHandovers(conn, tx, found);
        AddMoneyEvents(conn, tx, now, found, currency);
        AddPurchaseEvents(conn, tx, now, found, Amount);
        AddPurchaseDueDates(conn, tx, now.Date, found, currency);
        AddSystem(conn, tx, now.Date, found);
        return found;
    }

    private static void AddExpiry(SqliteConnection conn, SqliteTransaction tx, DateTime today, List<NotificationCandidate> found)
    {
        var alertDays = SaleAlertRules.ParseExpiryAlertDays(LedgerWriter.ReadSetting(conn, tx, "ExpiryAlertDays"));
        Read(conn, tx, """
            SELECT b.Id, m.ArabicName, b.BatchNumber, b.ExpiryDate, b.QuantityRemaining, b.ExpiryDate < @Today
            FROM MedicineBatches b
            INNER JOIN Medicines m ON m.Id = b.MedicineId
            WHERE b.ExpiryDate <= @Cutoff AND b.QuantityRemaining > 0
              AND m.DeletedAtUtc IS NULL AND m.IsActive = 1;
            """,
            r =>
            {
                var expired = r.GetInt32(5) == 1;
                // The date rather than "days left": the text must not change, and be rewritten, every day.
                found.Add(new NotificationCandidate(
                    expired ? NotificationTypes.ExpiredBatch : NotificationTypes.NearExpiryBatch,
                    r.GetString(0),
                    expired ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    (expired ? "دواء منتهي الصلاحية: " : "صلاحية قاربت على الانتهاء: ") + r.GetString(1),
                    $"التشغيلة {r.GetString(2)}، تاريخ الانتهاء {r.GetString(3).Replace('-', '/')}، الكمية المتبقية {r.GetInt64(4)} حبة."));
            },
            ("@Today", Day(today)), ("@Cutoff", Day(today.AddDays(alertDays))));
    }

    /// <summary>Same quantity rule as the low-stock report. A medicine that never had a batch was never stocked, so it is not "out".</summary>
    private static void AddStock(SqliteConnection conn, SqliteTransaction tx, DateTime today, List<NotificationCandidate> found) =>
        Read(conn, tx, """
            SELECT m.Id, m.ArabicName, m.ReorderLevel, SUM(CASE WHEN b.ExpiryDate >= @Today THEN MAX(b.QuantityRemaining, 0) ELSE 0 END) AS Qty
            FROM Medicines m
            INNER JOIN MedicineBatches b ON b.MedicineId = m.Id
            WHERE m.DeletedAtUtc IS NULL AND m.IsActive = 1
            GROUP BY m.Id
            HAVING Qty = 0 OR Qty <= m.ReorderLevel;
            """,
            r =>
            {
                var quantity = r.GetInt64(3);
                found.Add(quantity == 0
                    ? new NotificationCandidate(NotificationTypes.OutOfStock, r.GetString(0), NotificationSeverity.Critical,
                        "نفد من المخزون: " + r.GetString(1), $"لا توجد كمية صالحة للبيع. حد إعادة الطلب {r.GetInt64(2)} حبة.")
                    : new NotificationCandidate(NotificationTypes.LowStock, r.GetString(0), NotificationSeverity.Warning,
                        "مخزون منخفض: " + r.GetString(1), $"المتبقي {quantity} حبة، وحد إعادة الطلب {r.GetInt64(2)} حبة."));
            },
            ("@Today", Day(today)));

    /// <summary>Seen only by those who may settle it, see <see cref="NotificationRules.CanSee"/>.</summary>
    private static void AddSaleShortages(SqliteConnection conn, SqliteTransaction tx, List<NotificationCandidate> found) =>
        Read(conn, tx, """
            SELECT sh.Id, m.ArabicName, sh.OpenQuantity, s.InvoiceNumber, COALESCE(u.FullName, '')
            FROM SaleShortages sh
            INNER JOIN Sales s ON s.Id = sh.SaleId
            INNER JOIN Medicines m ON m.Id = sh.MedicineId
            LEFT JOIN Users u ON u.Id = s.CashierUserId
            WHERE sh.OpenQuantity > 0;
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.SaleShortage, r.GetString(0), NotificationSeverity.Warning,
                "بيع يحتاج تسوية: " + r.GetString(1),
                $"الكمية الناقصة {r.GetInt64(2)} حبة، الفاتورة {r.GetString(3)}، البائع: {r.GetString(4)}.")));

    private static void AddCustomerDebts(
        SqliteConnection conn, SqliteTransaction tx, DateTime now, List<NotificationCandidate> found, Func<long, string> amount)
    {
        AddTotal(conn, tx, "Customers", NotificationTypes.CustomerDebtsTotal, "ديون العملاء المستحقة", "عدد العملاء المدينين", found, amount);

        Read(conn, tx, """
            SELECT Id, Name, BalanceMinor, CreditLimitMinor
            FROM Customers
            WHERE DeletedAtUtc IS NULL AND CreditLimitMinor > 0 AND BalanceMinor > CreditLimitMinor;
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.CustomerCreditExceeded, r.GetString(0), NotificationSeverity.Warning,
                "تجاوز حد الائتمان: " + r.GetString(1),
                $"رصيد العميل {amount(r.GetInt64(2))}، وحده الائتماني {amount(r.GetInt64(3))}.")));

        // Starts from customers who still owe something, so paid invoices of other customers are never read.
        Read(conn, tx, """
            SELECT c.Id, c.Name, SUM(d.Remaining), MIN(d.Since)
            FROM (
                SELECT s.CustomerId AS CustomerId, s.SaleDateUtc AS Since,
                       s.NetTotalMinor - s.PaidAmountMinor
                       - COALESCE((SELECT SUM(r.DebtCancelledMinor) FROM SaleReturns r WHERE r.SaleId = s.Id), 0)
                       - COALESCE((SELECT SUM(q.DebtCancelledMinor) FROM QuickSaleReturnSales q WHERE q.SaleId = s.Id), 0) AS Remaining
                FROM Customers owing
                INNER JOIN Sales s ON s.CustomerId = owing.Id
                WHERE owing.BalanceMinor > 0 AND owing.DeletedAtUtc IS NULL
                  AND s.Status = 'Completed' AND s.NetTotalMinor > s.PaidAmountMinor AND s.SaleDateUtc < @Before
                  AND (s.DueDate IS NULL OR s.DueDate <= @Today)
                UNION ALL
                SELECT o.CustomerId, o.CreatedAtUtc, o.AmountMinor - o.PaidAmountMinor
                FROM CustomerOpeningDebts o
                WHERE o.CreatedAtUtc < @Before
            ) d
            INNER JOIN Customers c ON c.Id = d.CustomerId
            WHERE d.Remaining > 0 AND c.DeletedAtUtc IS NULL
            GROUP BY c.Id;
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.CustomerDebtOverdue, r.GetString(0), NotificationSeverity.Warning,
                "دين متأخر على العميل: " + r.GetString(1),
                $"مبلغ {amount(r.GetInt64(2))} مضى عليه أكثر من {NotificationRules.OverdueDebtDays} يوماً، وأقدمه بتاريخ {UtcClock.FormatLocalDate(r.GetString(3))}.")),
            ("@Before", Before(now, NotificationRules.OverdueDebtDays)), ("@Today", Day(now.Date)));
    }

    /// <summary>Two types, for the same reason as <see cref="AddPurchaseDueDates"/>.</summary>
    private static void AddSaleDueDates(
        SqliteConnection conn, SqliteTransaction tx, DateTime today, List<NotificationCandidate> found, Func<long, string> amount) =>
        Read(conn, tx, """
            SELECT s.Id, s.InvoiceNumber, c.Name, s.DueDate,
                   s.NetTotalMinor - s.PaidAmountMinor
                   - COALESCE((SELECT SUM(r.DebtCancelledMinor) FROM SaleReturns r WHERE r.SaleId = s.Id), 0)
                   - COALESCE((SELECT SUM(q.DebtCancelledMinor) FROM QuickSaleReturnSales q WHERE q.SaleId = s.Id), 0) AS Remaining
            FROM Customers c
            INNER JOIN Sales s ON s.CustomerId = c.Id
            WHERE c.BalanceMinor > 0 AND c.DeletedAtUtc IS NULL
              AND s.DueDate <= @Tomorrow AND s.Status = 'Completed' AND s.NetTotalMinor > s.PaidAmountMinor;
            """,
            r =>
            {
                if (r.GetInt64(4) <= 0)
                    return;
                var due = string.CompareOrdinal(r.GetString(3), Day(today)) <= 0;
                found.Add(new NotificationCandidate(
                    due ? NotificationTypes.CustomerDue : NotificationTypes.CustomerDueTomorrow,
                    r.GetString(0),
                    due ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    (due ? "حان موعد سداد العميل: " : "غداً موعد سداد العميل: ") + r.GetString(2),
                    $"الفاتورة {r.GetString(1)}، المتبقي {amount(r.GetInt64(4))}، الموعد {r.GetString(3).Replace('-', '/')}."));
            },
            ("@Tomorrow", Day(today.AddDays(1))));

    private static void AddSupplierBalances(
        SqliteConnection conn, SqliteTransaction tx, DateTime now, List<NotificationCandidate> found, Func<long, string> amount)
    {
        AddTotal(conn, tx, "Suppliers", NotificationTypes.SupplierBalancesTotal, "مستحقات الموردين", "عدد الموردين الدائنين", found, amount);

        Read(conn, tx, """
            SELECT s.Id, s.Name, SUM(d.Remaining), MIN(d.Since)
            FROM (
                SELECT p.SupplierId AS SupplierId, p.PurchaseDateUtc AS Since,
                       p.TotalCostMinor - p.PaidAmountMinor
                       - COALESCE((SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0) AS Remaining
                FROM Purchases p
                WHERE p.SupplierId IS NOT NULL AND p.TotalCostMinor > p.PaidAmountMinor AND p.PurchaseDateUtc < @Before
                UNION ALL
                SELECT o.SupplierId, o.CreatedAtUtc, o.AmountMinor - o.PaidAmountMinor
                FROM SupplierOpeningBalances o
                WHERE o.CreatedAtUtc < @Before
            ) d
            INNER JOIN Suppliers s ON s.Id = d.SupplierId
            WHERE d.Remaining > 0 AND s.DeletedAtUtc IS NULL
            GROUP BY s.Id;
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.SupplierBalanceOverdue, r.GetString(0), NotificationSeverity.Warning,
                "مستحق متأخر للمورد: " + r.GetString(1),
                $"مبلغ {amount(r.GetInt64(2))} مضى عليه أكثر من {NotificationRules.OverdueDebtDays} يوماً، وأقدمه بتاريخ {UtcClock.FormatLocalDate(r.GetString(3))}.")),
            ("@Before", Before(now, NotificationRules.OverdueDebtDays)));
    }

    /// <summary>Pharmacy money a supplier has been holding for long. The oldest part counts, whatever was used since.</summary>
    private static void AddSupplierCredits(
        SqliteConnection conn, SqliteTransaction tx, DateTime now, List<NotificationCandidate> found, string currency)
    {
        var balances = SupplierCreditLedger.Load(conn, tx);
        if (balances.Count == 0)
            return;
        var before = Before(now, NotificationRules.OverdueDebtDays);
        foreach (var supplier in SupplierCreditLedger.Movements(conn, tx).GroupBy(m => m.SupplierId))
        {
            var since = supplier.GroupBy(m => m.CurrencyCode ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(SupplierCreditRules.OpenSince).OfType<string>().Min(StringComparer.Ordinal);
            if (since is null || string.CompareOrdinal(since, before) >= 0 || !balances.TryGetValue(supplier.Key, out var held))
                continue;
            Read(conn, tx, "SELECT Name FROM Suppliers WHERE Id = @Id AND DeletedAtUtc IS NULL;",
                r => found.Add(new NotificationCandidate(NotificationTypes.SupplierCreditOld, supplier.Key, NotificationSeverity.Warning,
                    "لك رصيد عند المورد: " + r.GetString(0),
                    $"{SupplierCreditRules.Describe(held, currency)} منذ أكثر من {NotificationRules.OverdueDebtDays} يوماً، وأقدمه بتاريخ {UtcClock.FormatLocalDate(since)}. استلمه أو اخصمه من فاتورة.")),
                ("@Id", supplier.Key));
        }
    }

    /// <summary>One line for all parties: a new debt is routine and must not raise a notification of its own.</summary>
    private static void AddTotal(
        SqliteConnection conn, SqliteTransaction tx, string table, string type, string title, string countLabel,
        List<NotificationCandidate> found, Func<long, string> amount) =>
        Read(conn, tx, $"SELECT COUNT(*), COALESCE(SUM(BalanceMinor), 0) FROM {table} WHERE DeletedAtUtc IS NULL AND BalanceMinor > 0;",
            r =>
            {
                if (r.GetInt64(0) > 0)
                    found.Add(new NotificationCandidate(type, TotalEntity, NotificationSeverity.Information, title,
                        $"الإجمالي {amount(r.GetInt64(1))}، {countLabel}: {r.GetInt64(0)}."));
            });

    private static void AddAccounts(
        SqliteConnection conn, SqliteTransaction tx, List<NotificationCandidate> found, Func<long, string> amount)
    {
        // Before the opening count the ledger only knows movements, so a negative cashbox means nothing yet.
        var opened = LedgerWriter.CashboxOpened(conn, tx);
        Read(conn, tx, """
            SELECT f.Id, f.NameAr, f.AllowNegativeBalance, a.Code, SUM(l.DebitMinor) - SUM(l.CreditMinor) AS Balance
            FROM FinancialAccounts f
            INNER JOIN Accounts a ON a.Id = f.AccountId
            INNER JOIN JournalLines l ON l.AccountId = a.Id
            WHERE f.IsActive = 1
            GROUP BY f.Id
            HAVING Balance < 0 OR a.Code = @Cash;
            """,
            r =>
            {
                var balance = r.GetInt64(4);
                if (r.GetString(3) == AccountCodes.Cash)
                {
                    if (!opened)
                        found.Add(new NotificationCandidate(NotificationTypes.CashboxNotOpened, r.GetString(0), NotificationSeverity.Warning,
                            "الصندوق غير مفتتح", "سُجلت حركات نقدية قبل إدخال الرصيد الافتتاحي. رصيد الصندوق لا يُعتمد عليه حتى الافتتاح."));
                    else if (balance < 0)
                        found.Add(new NotificationCandidate(NotificationTypes.CashboxNegative, r.GetString(0), NotificationSeverity.Critical,
                            "رصيد الصندوق سالب", $"الرصيد الدفتري {amount(balance)}. راجع المقبوضات الناقصة أو أعد العد."));
                    return;
                }

                var allowed = r.GetInt32(2) == 1;
                found.Add(new NotificationCandidate(NotificationTypes.AccountNegative, r.GetString(0),
                    allowed ? NotificationSeverity.Warning : NotificationSeverity.Critical,
                    "رصيد سالب في الحساب: " + r.GetString(1), $"الرصيد الدفتري {amount(balance)}."));
            },
            ("@Cash", AccountCodes.Cash));
    }

    private static void AddHandovers(SqliteConnection conn, SqliteTransaction tx, List<NotificationCandidate> found) =>
        Read(conn, tx, """
            SELECT h.Id, h.VoucherNumber, u.FullName, s.ShiftNumber
            FROM ShiftHandovers h INNER JOIN Users u ON u.Id = h.CashierUserId INNER JOIN CashierShifts s ON s.Id = h.ShiftId
            WHERE h.Status = 'Pending';
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.HandoverPending, r.GetString(0), NotificationSeverity.Information,
                "سند تسليم بانتظار الاعتماد: " + r.GetString(1), $"الكاشير {r.GetString(2)}، الوردية {r.GetString(3)}.")));

    /// <summary>
    /// Vouchers, transfers, collections and supplier payments. Money taken or paid with an invoice itself is left out:
    /// cashier sales would bury everything else, and a purchase has its own notification.
    /// </summary>
    private static void AddMoneyEvents(
        SqliteConnection conn, SqliteTransaction tx, DateTime now, List<NotificationCandidate> found, string currency)
    {
        // By the time of recording: a transfer may carry an earlier date.
        var since = ("@Since", (object)Before(now, NotificationRules.MoneyEventDays));
        string Amount(SqliteDataReader r, int minor, int code) => Money.FormatPlain(r.GetInt64(minor), r.IsDBNull(code) ? currency : r.GetString(code));
        static string Optional(SqliteDataReader r, int column, string label) =>
            r.IsDBNull(column) || string.IsNullOrWhiteSpace(r.GetString(column)) ? "" : $"، {label}: {r.GetString(column).Trim()}";
        void Add(string type, SqliteDataReader r, bool reversal, string title, string message) =>
            found.Add(new NotificationCandidate(type, r.GetString(0), reversal ? NotificationSeverity.Warning : NotificationSeverity.Information,
                title, message + ".", r.GetString(1)));

        Read(conn, tx, """
            SELECT v.Id, v.ResponsibleUserId, COALESCE(u.FullName, ''), v.VoucherNumber, v.VoucherType, COALESCE(v.ForeignMinor, v.AmountMinor), v.CurrencyCode,
                   COALESCE(NULLIF(TRIM(v.PartyName), ''), c.NameAr), v.Description, o.VoucherNumber, v.ReversalReason
            FROM CashVouchers v
            INNER JOIN VoucherCategories c ON c.Id = v.CategoryId
            LEFT JOIN Users u ON u.Id = v.ResponsibleUserId
            LEFT JOIN CashVouchers o ON o.Id = v.ReversesVoucherId
            WHERE v.CreatedAtUtc >= @Since;
            """,
            r =>
            {
                var kind = r.GetString(4) switch
                {
                    CashVoucherTypes.Receipt => "سند قبض",
                    CashVoucherTypes.Payment => "سند صرف",
                    _ => "سند تحويل"
                };
                var reversal = !r.IsDBNull(9);
                Add(NotificationTypes.CashVoucher, r, reversal,
                    reversal ? $"عكس {kind}: {r.GetString(9)}" : $"{kind}: {r.GetString(7)}",
                    $"المبلغ {Amount(r, 5, 6)}، السند {r.GetString(3)}"
                    + (reversal ? Optional(r, 10, "السبب") : Optional(r, 8, "البيان")) + Optional(r, 2, "الموظف"));
            },
            since);

        Read(conn, tx, """
            SELECT t.Id, t.ResponsibleUserId, COALESCE(u.FullName, ''), t.TransferNumber, f.NameAr, d.NameAr, t.AmountMinor, f.CurrencyCode,
                   o.TransferNumber, t.ReversalReason, t.ReceivedMinor, d.CurrencyCode
            FROM FinancialTransfers t
            INNER JOIN FinancialAccounts f ON f.Id = t.FromFinancialAccountId
            INNER JOIN FinancialAccounts d ON d.Id = t.ToFinancialAccountId
            LEFT JOIN Users u ON u.Id = t.ResponsibleUserId
            LEFT JOIN FinancialTransfers o ON o.Id = t.ReversesTransferId
            WHERE t.CreatedAtUtc >= @Since;
            """,
            r =>
            {
                var reversal = !r.IsDBNull(8);
                var exchanged = !r.IsDBNull(10) && (r.IsDBNull(7) ? currency : r.GetString(7)) != (r.IsDBNull(11) ? currency : r.GetString(11));
                Add(NotificationTypes.FinancialTransfer, r, reversal,
                    reversal ? $"عكس تحويل: {r.GetString(8)}" : $"تحويل من {r.GetString(4)} إلى {r.GetString(5)}",
                    $"المبلغ {Amount(r, 6, 7)}" + (exchanged ? $"، المستلم {Amount(r, 10, 11)}" : "") + $"، التحويل {r.GetString(3)}"
                    + (reversal ? Optional(r, 9, "السبب") : "") + Optional(r, 2, "الموظف"));
            },
            since);

        // A payment made with the invoice carries the very time of that invoice.
        Read(conn, tx, """
            SELECT p.Id, p.RecordedByUserId, COALESCE(u.FullName, ''), p.PaymentNumber, c.Name, p.AmountMinor
            FROM SalePayments p
            INNER JOIN Customers c ON c.Id = p.CustomerId
            LEFT JOIN Users u ON u.Id = p.RecordedByUserId
            WHERE p.CreatedAtUtc >= @Since
              AND NOT EXISTS (SELECT 1 FROM SalePaymentAllocations a INNER JOIN Sales s ON s.Id = a.SaleId
                              WHERE a.PaymentId = p.Id AND s.SaleDateUtc = p.PaidAtUtc);
            """,
            r => Add(NotificationTypes.CustomerPayment, r, false, "تحصيل من العميل: " + r.GetString(4),
                $"المبلغ {Money.FormatPlain(r.GetInt64(5), currency)}" + Optional(r, 3, "السند") + Optional(r, 2, "الموظف")),
            since);

        Read(conn, tx, """
            SELECT p.Id, p.RecordedByUserId, COALESCE(u.FullName, ''), p.PaymentNumber, s.Name, COALESCE(p.DebtForeignMinor, p.AmountMinor), p.DebtCurrencyCode
            FROM PurchasePayments p
            INNER JOIN Suppliers s ON s.Id = p.SupplierId
            LEFT JOIN Users u ON u.Id = p.RecordedByUserId
            WHERE p.CreatedAtUtc >= @Since
              AND NOT EXISTS (SELECT 1 FROM PurchasePaymentAllocations a INNER JOIN Purchases i ON i.Id = a.PurchaseId
                              WHERE a.PaymentId = p.Id AND i.PurchaseDateUtc = p.PaidAtUtc);
            """,
            r => Add(NotificationTypes.SupplierPayment, r, false, "سداد للمورد: " + r.GetString(4),
                $"المبلغ {Amount(r, 5, 6)}" + Optional(r, 3, "السند") + Optional(r, 2, "الموظف")),
            since);
    }

    private static void AddPurchaseEvents(
        SqliteConnection conn, SqliteTransaction tx, DateTime now, List<NotificationCandidate> found, Func<long, string> amount)
    {
        var since = ("@Since", (object)Before(now, NotificationRules.PurchaseEventDays));
        Read(conn, tx, """
            SELECT p.Id, p.InvoiceNumber, s.Name, p.TotalCostMinor
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            WHERE p.PurchaseDateUtc >= @Since;
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.PurchaseReceived, r.GetString(0), NotificationSeverity.Success,
                "تم استلام مشتريات: " + r.GetString(1),
                $"المورد: {(r.IsDBNull(2) ? "غير محدد" : r.GetString(2))}، القيمة {amount(r.GetInt64(3))}.")),
            since);
        Read(conn, tx, """
            SELECT r.Id, r.ReturnNumber, p.InvoiceNumber, r.MerchandiseValueMinor
            FROM PurchaseReturns r
            INNER JOIN Purchases p ON p.Id = r.PurchaseId
            WHERE r.ReturnDateUtc >= @Since;
            """,
            r => found.Add(new NotificationCandidate(NotificationTypes.PurchaseReturned, r.GetString(0), NotificationSeverity.Information,
                "مرتجع إلى المورد: " + r.GetString(1),
                $"من فاتورة الشراء {r.GetString(2)}، القيمة {amount(r.GetInt64(3))}.")),
            since);
        Read(conn, tx, """
            SELECT p.Id, p.InvoiceNumber,
                   p.TotalCostMinor - p.PaidAmountMinor
                   - COALESCE((SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0) AS Remaining
            FROM Purchases p
            WHERE p.SupplierId IS NULL AND p.TotalCostMinor > p.PaidAmountMinor;
            """,
            r =>
            {
                if (r.GetInt64(2) > 0)
                    found.Add(new NotificationCandidate(NotificationTypes.PurchaseWithoutSupplier, r.GetString(0), NotificationSeverity.Warning,
                        "مشتريات غير مسددة بلا مورد: " + r.GetString(1), $"المتبقي {amount(r.GetInt64(2))} غير محسوب على أي مورد."));
            });
    }

    /// <summary>Two types, so the payment day raises a new notification even when the one of the day before was read.</summary>
    private static void AddPurchaseDueDates(
        SqliteConnection conn, SqliteTransaction tx, DateTime today, List<NotificationCandidate> found, string currency) =>
        Read(conn, tx, """
            SELECT p.Id, p.InvoiceNumber, COALESCE(s.Name, 'غير محدد'), p.DueDate, p.CurrencyCode,
                   CASE WHEN p.CurrencyCode IS NULL
                        THEN p.TotalCostMinor - p.PaidAmountMinor
                             - COALESCE((SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0)
                        ELSE COALESCE(p.ForeignTotalMinor, 0) - p.ForeignPaidMinor
                             - COALESCE((SELECT SUM(r.ForeignDebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0)
                   END AS Remaining
            FROM Purchases p
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            WHERE p.DueDate <= @Tomorrow AND p.TotalCostMinor > p.PaidAmountMinor;
            """,
            r =>
            {
                if (r.GetInt64(5) <= 0)
                    return;
                var due = string.CompareOrdinal(r.GetString(3), Day(today)) <= 0;
                found.Add(new NotificationCandidate(
                    due ? NotificationTypes.PurchaseDue : NotificationTypes.PurchaseDueTomorrow,
                    r.GetString(0),
                    due ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    (due ? "حان موعد السداد للمورد: " : "غداً موعد السداد للمورد: ") + r.GetString(2),
                    $"الفاتورة {r.GetString(1)}، المتبقي {Money.FormatPlain(r.GetInt64(5), r.IsDBNull(4) ? currency : r.GetString(4))}، الموعد {r.GetString(3).Replace('-', '/')}."));
            },
            ("@Tomorrow", Day(today.AddDays(1))));

    private static void AddSystem(SqliteConnection conn, SqliteTransaction tx, DateTime today, List<NotificationCandidate> found)
    {
        Read(conn, tx, "SELECT COUNT(*) FROM SyncOutbox WHERE Status = 'DeadLetter';", r =>
        {
            if (r.GetInt64(0) > 0)
                found.Add(new NotificationCandidate(NotificationTypes.SyncFailed, TotalEntity, NotificationSeverity.Warning,
                    "عمليات مزامنة مرفوضة", $"عدد العمليات التي تعذر رفعها: {r.GetInt64(0)}. أعد المحاولة من تبويب المزامنة."));
        });

        var last = LedgerWriter.ReadSetting(conn, tx, "LastAutoBackupDate");
        var hasDate = DateTime.TryParseExact(last, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastDate);
        if (!hasDate || (today - lastDate).Days > NotificationRules.BackupOverdueDays)
            found.Add(new NotificationCandidate(NotificationTypes.BackupOverdue, TotalEntity, NotificationSeverity.Warning,
                "النسخ الاحتياطي التلقائي متأخر",
                (hasDate ? $"آخر نسخة تلقائية بتاريخ {last!.Replace('-', '/')}." : "لا توجد نسخة تلقائية مسجلة.")
                + " أعد تشغيل البرنامج أو أنشئ نسخة يدوية من الإعدادات."));
    }

    private static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Before(DateTime now, int days) => UtcClock.ToIso(now.AddDays(-days));

    private static void Read(
        SqliteConnection conn, SqliteTransaction tx, string sql, Action<SqliteDataReader> row, params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            row(reader);
    }
}
