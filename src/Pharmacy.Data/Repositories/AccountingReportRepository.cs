using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;

namespace Pharmacy.Data.Repositories;

public sealed class AccountingReportRepository
{
    private readonly SqliteConnectionFactory _factory;

    public AccountingReportRepository(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    public List<TrialBalanceRow> GetTrialBalance()
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.Code, a.NameAr, a.Type, a.NormalSide,
                   COALESCE(SUM(l.DebitMinor), 0), COALESCE(SUM(l.CreditMinor), 0)
            FROM Accounts a
            LEFT JOIN JournalLines l ON l.AccountId = a.Id
            WHERE a.IsActive = 1
            GROUP BY a.Id, a.Code, a.NameAr, a.Type, a.NormalSide
            ORDER BY a.Code;
            """;
        var rows = new List<TrialBalanceRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var debit = reader.GetInt64(4);
            var credit = reader.GetInt64(5);
            var normal = reader.GetString(3);
            rows.Add(new TrialBalanceRow
            {
                AccountCode = reader.GetString(0),
                AccountNameAr = reader.GetString(1),
                AccountType = reader.GetString(2),
                DebitMinor = debit,
                CreditMinor = credit,
                BalanceMinor = normal == AccountSides.Debit ? debit - credit : credit - debit
            });
        }

        return rows;
    }

    public IncomeStatement GetIncomeStatement(DateTime localFrom, DateTime localTo) => GetIncomeStatement(ReportPeriod.Days(localFrom, localTo));

    public IncomeStatement GetIncomeStatement(ReportPeriod period)
    {
        using var conn = _factory.OpenConnection();
        long Net(string code, bool creditNormal)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT COALESCE(SUM(l.DebitMinor), 0), COALESCE(SUM(l.CreditMinor), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND {period.In("e.BusinessDate", "e.EntryDateUtc")}
                  AND e.IsOpeningBalance = 0;
                """;
            cmd.Parameters.AddWithValue("@Code", code);
            period.Bind(cmd);
            using var reader = cmd.ExecuteReader();
            reader.Read();
            var debit = reader.GetInt64(0);
            var credit = reader.GetInt64(1);
            return creditNormal ? credit - debit : debit - credit;
        }

        var statement = new IncomeStatement
        {
            SalesMinor = Net(AccountCodes.Sales, true),
            SalesDiscountMinor = Net(AccountCodes.SalesDiscount, false),
            SalesReturnsMinor = Net(AccountCodes.SalesReturns, false),
            CogsMinor = Net(AccountCodes.Cogs, false),
            ServiceIncomeMinor = Net(AccountCodes.ServiceIncome, true),
            OtherIncomeMinor = Net(AccountCodes.OtherIncome, true) + Net(AccountCodes.InventoryGain, true) + Net(AccountCodes.PurchaseDiscount, true) + Net(AccountCodes.CashOver, true) + Net(AccountCodes.ExchangeGain, true)
        };
        statement.NetSalesMinor = statement.SalesMinor - statement.SalesDiscountMinor - statement.SalesReturnsMinor;
        statement.GrossProfitMinor = statement.NetSalesMinor - statement.CogsMinor;

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT a.Code, a.NameAr, a.Type,
                       COALESCE(SUM(l.DebitMinor), 0), COALESCE(SUM(l.CreditMinor), 0)
                FROM Accounts a
                INNER JOIN JournalLines l ON l.AccountId = a.Id
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Type = 'Expense' AND {period.In("e.BusinessDate", "e.EntryDateUtc")}
                  AND e.IsOpeningBalance = 0
                GROUP BY a.Id, a.Code, a.NameAr, a.Type
                ORDER BY a.Code;
                """;
            period.Bind(cmd);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var debit = reader.GetInt64(3);
                var credit = reader.GetInt64(4);
                var row = new TrialBalanceRow
                {
                    AccountCode = reader.GetString(0),
                    AccountNameAr = reader.GetString(1),
                    AccountType = reader.GetString(2),
                    DebitMinor = debit,
                    CreditMinor = credit,
                    BalanceMinor = debit - credit
                };
                statement.ExpenseRows.Add(row);
                statement.ExpensesMinor += row.BalanceMinor;
            }
        }

        statement.ExpensesMinor -= statement.CogsMinor;
        statement.NetProfitMinor = statement.GrossProfitMinor + statement.ServiceIncomeMinor + statement.OtherIncomeMinor - statement.ExpensesMinor;
        return statement;
    }

    /// <summary>Ledger lines in the period. Running balance starts from the journal total before it.</summary>
    public List<LedgerLineRow> GetAccountLedger(string accountCode, DateTime localFrom, DateTime localTo) =>
        GetAccountLedger(accountCode, ReportPeriod.Days(localFrom, localTo));

    public List<LedgerLineRow> GetAccountLedger(string accountCode, ReportPeriod period)
    {
        using var conn = _factory.OpenConnection();
        var opening = AccountOpeningMinor(conn, accountCode, period);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT e.EntryDateUtc, e.EntryNumber, e.Description, l.DebitMinor, l.CreditMinor, COALESCE(u.FullName, ''),
                   l.CurrencyCode, COALESCE(l.ForeignMinor, 0)
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE a.Code = @Code AND {period.In("e.BusinessDate", "e.EntryDateUtc")}
            ORDER BY e.JournalSeq, l.LineNo;
            """;
        cmd.Parameters.AddWithValue("@Code", accountCode);
        period.Bind(cmd);
        var rows = new List<LedgerLineRow>();
        long running = opening;
        var foreignRunning = AccountOpeningMinor(conn, accountCode, period, foreign: true);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var debit = reader.GetInt64(3);
            var credit = reader.GetInt64(4);
            running += debit - credit;
            foreignRunning += reader.GetInt64(7);
            rows.Add(new LedgerLineRow
            {
                EntryDateUtc = reader.GetString(0),
                EntryNumber = reader.GetString(1),
                Description = reader.GetString(2),
                DebitMinor = debit,
                CreditMinor = credit,
                RunningBalanceMinor = running,
                ResponsibleName = reader.GetString(5),
                CurrencyCode = reader.IsDBNull(6) ? null : reader.GetString(6),
                ForeignMinor = reader.GetInt64(7),
                ForeignRunningMinor = foreignRunning
            });
        }

        return rows;
    }

    public long GetAccountOpeningMinor(string accountCode, DateTime localFrom) =>
        GetAccountOpeningMinor(accountCode, ReportPeriod.Days(localFrom, localFrom));

    /// <summary>Balance just before the period starts.</summary>
    public long GetAccountOpeningMinor(string accountCode, ReportPeriod period)
    {
        using var conn = _factory.OpenConnection();
        return AccountOpeningMinor(conn, accountCode, period);
    }

    private static long AccountOpeningMinor(Microsoft.Data.Sqlite.SqliteConnection conn, string accountCode, ReportPeriod period, bool foreign = false)
    {
        using var open = conn.CreateCommand();
        open.CommandText = $"""
            SELECT {(foreign ? "COALESCE(SUM(l.ForeignMinor), 0)" : "COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0)")}
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE a.Code = @Code AND {period.Before("e.BusinessDate", "e.EntryDateUtc")};
            """;
        open.Parameters.AddWithValue("@Code", accountCode);
        period.Bind(open);
        return Convert.ToInt64(open.ExecuteScalar());
    }

    public long CashInToday()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.DebitMinor), 0)
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE a.Code = @Code AND e.BusinessDate = @Today;
            """;
        cmd.Parameters.AddWithValue("@Code", AccountCodes.Cash);
        cmd.Parameters.AddWithValue("@Today", today);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public long ExpensesToday()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0)
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            WHERE a.Type = 'Expense' AND a.Code <> @Cogs AND e.BusinessDate = @Today;
            """;
        cmd.Parameters.AddWithValue("@Cogs", AccountCodes.Cogs);
        cmd.Parameters.AddWithValue("@Today", today);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public IntegrityReport CheckIntegrity()
    {
        var report = new IntegrityReport();
        using var conn = _factory.OpenConnection();

        using (var unbalanced = conn.CreateCommand())
        {
            unbalanced.CommandText = """
                SELECT COUNT(*) FROM (
                    SELECT JournalEntryId
                    FROM JournalLines
                    GROUP BY JournalEntryId
                    HAVING SUM(DebitMinor) <> SUM(CreditMinor) OR COUNT(*) < 2
                );
                """;
            var count = Convert.ToInt64(unbalanced.ExecuteScalar());
            if (count > 0)
                report.Findings.Add(new IntegrityFinding { Code = "UNBALANCED", Message = $"قيود غير متوازنة: {count}", IsError = true });
        }

        using (var dup = conn.CreateCommand())
        {
            dup.CommandText = """
                SELECT COUNT(*) FROM (
                    SELECT SourceType, SourceId, SourcePurpose
                    FROM JournalEntries
                    GROUP BY SourceType, SourceId, SourcePurpose
                    HAVING COUNT(*) > 1
                );
                """;
            var count = Convert.ToInt64(dup.ExecuteScalar());
            if (count > 0)
                report.Findings.Add(new IntegrityFinding { Code = "DUPLICATE", Message = $"مصادر مكررة: {count}", IsError = true });
        }

        var cash = LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash);
        if (LedgerWriter.CashboxOpened(conn, null) && cash < 0)
            report.Findings.Add(new IntegrityFinding { Code = "NEG_CASH", Message = "رصيد الصندوق سالب.", IsError = true });

        CheckMissing(conn, report, "Sales", "Sale", "SELECT Id FROM Sales WHERE Status = 'Completed' AND SaleDateUtc >= @Cutover");
        CheckMissing(conn, report, "SalePayments", "SalePayment", "SELECT Id FROM SalePayments WHERE PaidAtUtc >= @Cutover");
        CheckMissing(conn, report, "SaleReturns", "SaleReturn", "SELECT Id FROM SaleReturns WHERE ReturnDateUtc >= @Cutover");
        CheckMissing(conn, report, "QuickSaleReturns", "QuickSaleReturn", "SELECT Id FROM QuickSaleReturns WHERE ReturnDateUtc >= @Cutover");
        CheckMissing(conn, report, "CustomerOpeningDebts", "CustomerOpeningDebt", "SELECT Id FROM CustomerOpeningDebts WHERE CreatedAtUtc >= @Cutover");
        CheckMissing(conn, report, "SupplierOpeningBalances", "SupplierOpeningBalance", "SELECT Id FROM SupplierOpeningBalances WHERE CreatedAtUtc >= @Cutover");
        // An invoice of free goods alone moves no money, so it has no entry to look for; nor does its return.
        CheckMissing(conn, report, "Purchases", "Purchase",
            "SELECT Id FROM Purchases WHERE PurchaseDateUtc >= @Cutover AND TotalCostMinor + COALESCE(DiscountMinor, 0) <> 0");
        CheckMissing(conn, report, "PurchasePayments", "PurchasePayment", "SELECT Id FROM PurchasePayments WHERE PaidAtUtc >= @Cutover");
        CheckMissing(conn, report, "PurchaseReturns", "PurchaseReturn", """
            SELECT r.Id FROM PurchaseReturns r WHERE r.ReturnDateUtc >= @Cutover AND (r.MerchandiseValueMinor <> 0
                OR EXISTS (SELECT 1 FROM PurchaseReturnItems i WHERE i.PurchaseReturnId = r.Id AND i.UnitCostMinor <> 0))
            """);
        CheckMissing(conn, report, "SupplierCreditMovements", JournalSourceTypes.SupplierCreditReceipt,
            "SELECT Id FROM SupplierCreditMovements WHERE Kind = 'Receipt' AND OccurredAtUtc >= @Cutover");
        CheckMissingAnyPurpose(conn, report, "Sales", "SaleVoid", "SELECT Id FROM Sales WHERE Status = 'Voided' AND VoidedAtUtc >= @Cutover");
        CheckMissingAnyPurpose(conn, report, "CashVouchers", "CashVoucher", "SELECT Id FROM CashVouchers");
        CheckMissingAnyPurpose(conn, report, "FinancialTransfers", JournalSourceTypes.FinancialTransfer, "SELECT Id FROM FinancialTransfers");
        CheckMissingAnyPurpose(conn, report, "ShiftHandovers", JournalSourceTypes.ShiftHandover, """
            SELECT h.Id FROM ShiftHandovers h WHERE h.Status = 'Approved'
              AND EXISTS (SELECT 1 FROM ShiftHandoverLines l WHERE l.HandoverId = h.Id AND (l.BookMinor <> 0 OR l.ReceivedMinor <> 0))
            """);
        CheckCashierBoxes(conn, report);
        CheckMissing(conn, report, "StockMovements", "StockMovement",
            "SELECT Id FROM StockMovements WHERE OccurredAtUtc >= @Cutover AND QuantityDelta <> 0 AND UnitCostMinor <> 0 AND ReferenceType IN ('Manual','InventoryCount','ShortageCorrection')");

        var receivables = LedgerWriter.AccountBalance(conn, null, AccountCodes.Receivables);
        var derivedAr = Scalar(conn, "SELECT " + ReceivablesSql.Derived + ";");
        if (LedgerWriter.CashboxOpened(conn, null) && receivables != derivedAr)
            report.Findings.Add(new IntegrityFinding { Code = "AR", Message = $"ذمم العملاء في الدفتر {receivables} والمستندات {derivedAr}.", IsError = false });

        var payablesCredit = -LedgerWriter.AccountBalance(conn, null, AccountCodes.Payables);
        var derivedAp = Scalar(conn, """
            SELECT (SELECT COALESCE(SUM(
                CASE WHEN p.TotalCostMinor - p.PaidAmountMinor - COALESCE((
                    SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0) > 0
                THEN p.TotalCostMinor - p.PaidAmountMinor - COALESCE((
                    SELECT SUM(r.DebtCancelledMinor) FROM PurchaseReturns r WHERE r.PurchaseId = p.Id), 0)
                ELSE 0 END), 0)
            FROM Purchases p)
            + (SELECT COALESCE(SUM(AmountMinor - PaidAmountMinor), 0) FROM SupplierOpeningBalances);
            """);
        if (LedgerWriter.CashboxOpened(conn, null) && payablesCredit != derivedAp)
            report.Findings.Add(new IntegrityFinding { Code = "AP", Message = $"ذمم الموردين في الدفتر {payablesCredit} والمستندات {derivedAp}.", IsError = false });

        var creditsLedger = LedgerWriter.AccountBalance(conn, null, AccountCodes.SupplierCredits);
        var creditsDerived = Scalar(conn, "SELECT COALESCE(SUM(AmountMinor), 0) FROM SupplierCreditMovements;");
        if (creditsLedger != creditsDerived)
            report.Findings.Add(new IntegrityFinding { Code = "SC", Message = $"الأرصدة عند الموردين في الدفتر {creditsLedger} والمستندات {creditsDerived}.", IsError = false });

        var inventory = LedgerWriter.AccountBalance(conn, null, AccountCodes.Inventory);
        // Units sold beyond the book stock left the ledger at an estimated cost, but no batch yet.
        var batches = Scalar(conn, """
            SELECT (SELECT COALESCE(SUM(QuantityRemaining * UnitCostMinor), 0) FROM MedicineBatches WHERE QuantityRemaining > 0)
                 - (SELECT COALESCE(SUM(OpenQuantity * EstimatedUnitCostMinor), 0) FROM SaleShortages);
            """);
        if (LedgerWriter.CashboxOpened(conn, null) && inventory != batches)
            report.Findings.Add(new IntegrityFinding { Code = "INV", Message = $"المخزون الدفتري {inventory} وتقييم التشغيلات {batches}. الفرق معروض دون تصحيح تلقائي.", IsError = false });

        if (report.Findings.Count == 0)
            report.Findings.Add(new IntegrityFinding { Code = "OK", Message = "لا توجد مخالفات.", IsError = false });
        return report;
    }

    public List<FinancialHealthFinding> GetFinancialHealth()
    {
        using var conn = _factory.OpenConnection();
        var findings = new List<FinancialHealthFinding>();
        var orphanPurchases = Scalar(conn, """
            SELECT COUNT(*) FROM Purchases
            WHERE SupplierId IS NULL AND TotalCostMinor > PaidAmountMinor;
            """);
        if (orphanPurchases > 0)
            findings.Add(new FinancialHealthFinding { Code = "AP_NO_SUPPLIER", Message = $"مشتريات بلا مورد وعليها متبقٍ: {orphanPurchases}" });

        var paidNoLedger = Scalar(conn, """
            SELECT COUNT(*) FROM Purchases p
            WHERE p.PaidAmountMinor > 0
              AND NOT EXISTS (
                  SELECT 1 FROM PurchasePaymentAllocations a WHERE a.PurchaseId = p.Id);
            """);
        if (paidNoLedger > 0)
            findings.Add(new FinancialHealthFinding { Code = "PAY_NO_LEDGER", Message = $"مشتريات مدفوعة بلا سجل دفعة: {paidNoLedger}" });

        var cachedAr = Scalar(conn, "SELECT COALESCE(SUM(BalanceMinor), 0) FROM Customers WHERE DeletedAtUtc IS NULL;");
        var derivedAr = Scalar(conn, "SELECT " + ReceivablesSql.Derived + ";");
        if (cachedAr != derivedAr)
            findings.Add(new FinancialHealthFinding { Code = "AR_CACHE", Message = $"رصيد العملاء المخزّن {cachedAr} والمشتق {derivedAr}." });

        if (findings.Count == 0)
            findings.Add(new FinancialHealthFinding { Code = "OK", Message = "لا توجد فروقات ظاهرة في الفحص الأولي." });
        return findings;
    }

    public DailyCashSummary GetDailyCashSummary(DateTime localDate) => GetDailyCashSummary(ReportPeriod.Days(localDate, localDate));

    /// <summary>The last day of the period; with times, only the part of that day inside them.</summary>
    public DailyCashSummary GetDailyCashSummary(ReportPeriod period)
    {
        period = period.LastDay();
        var day = period.To.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        var summary = new DailyCashSummary { BusinessDate = day };
        using (var open = conn.CreateCommand())
        {
            open.CommandText = $"""
                SELECT COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND {period.Before("e.BusinessDate", "e.EntryDateUtc")};
                """;
            open.Parameters.AddWithValue("@Code", AccountCodes.Cash);
            period.Bind(open);
            summary.OpeningMinor = Convert.ToInt64(open.ExecuteScalar());
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT e.SourceType,
                       COALESCE(SUM(l.DebitMinor), 0),
                       COALESCE(SUM(l.CreditMinor), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND {period.In("e.BusinessDate", "e.EntryDateUtc")}
                GROUP BY e.SourceType
                ORDER BY e.SourceType;
                """;
            cmd.Parameters.AddWithValue("@Code", AccountCodes.Cash);
            period.Bind(cmd);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var source = reader.GetString(0);
                var debit = reader.GetInt64(1);
                var credit = reader.GetInt64(2);
                summary.CashInMinor += debit;
                summary.CashOutMinor += credit;
                if (debit > 0)
                    summary.InBySource.Add(new TrialBalanceRow { AccountCode = source, AccountNameAr = source, DebitMinor = debit, BalanceMinor = debit });
                if (credit > 0)
                    summary.OutBySource.Add(new TrialBalanceRow { AccountCode = source, AccountNameAr = source, CreditMinor = credit, BalanceMinor = credit });
            }
        }

        summary.ExpectedMinor = summary.OpeningMinor + summary.CashInMinor - summary.CashOutMinor;
        using (var count = conn.CreateCommand())
        {
            count.CommandText = $"""
                SELECT CountedMinor, DifferenceMinor
                FROM CashReconciliations
                WHERE {period.In("BusinessDate", "CountedAtUtc")} AND FinancialAccountId IS NULL
                ORDER BY CountedAtUtc DESC
                LIMIT 1;
                """;
            period.Bind(count);
            using var reader = count.ExecuteReader();
            if (reader.Read())
            {
                summary.CountedMinor = reader.GetInt64(0);
                summary.DifferenceMinor = reader.GetInt64(1);
            }
        }

        return summary;
    }

    public List<ChannelTotalRow> GetNonCashSummary(DateTime localFrom, DateTime localTo) => GetNonCashSummary(ReportPeriod.Days(localFrom, localTo));

    public List<ChannelTotalRow> GetNonCashSummary(ReportPeriod period)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT a.Code, COALESCE(f.NameAr, a.NameAr),
                   COALESCE(SUM(x.DebitMinor), 0),
                   COALESCE(SUM(x.CreditMinor), 0),
                   f.Code
            FROM FinancialAccounts f
            INNER JOIN Accounts a ON a.Id = f.AccountId
            LEFT JOIN (
                SELECT l.AccountId, l.DebitMinor, l.CreditMinor
                FROM JournalLines l
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE {period.In("e.BusinessDate", "e.EntryDateUtc")}
            ) x ON x.AccountId = a.Id
            WHERE f.Kind <> @Cash
            GROUP BY a.Id, a.Code, f.NameAr, a.NameAr, f.Code
            ORDER BY a.Code;
            """;
        period.Bind(cmd);
        cmd.Parameters.AddWithValue("@Cash", FinancialAccountKinds.Cash);
        var rows = new List<ChannelTotalRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var incoming = reader.GetInt64(2);
            var outgoing = reader.GetInt64(3);
            rows.Add(new ChannelTotalRow
            {
                AccountCode = reader.GetString(0),
                AccountNameAr = reader.GetString(1),
                InMinor = incoming,
                OutMinor = outgoing,
                NetMinor = incoming - outgoing,
                FinancialAccountCode = reader.FieldCount > 4 && !reader.IsDBNull(4) ? reader.GetString(4) : string.Empty
            });
        }

        return rows;
    }

    public List<EmployeeCashRow> GetEmployeeCashAccountability(DateTime localFrom, DateTime localTo) =>
        GetEmployeeCashAccountability(ReportPeriod.Days(localFrom, localTo));

    public List<EmployeeCashRow> GetEmployeeCashAccountability(ReportPeriod period)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT e.ResponsibleUserId, COALESCE(u.FullName, ''),
                   COALESCE(SUM(l.DebitMinor), 0),
                   COALESCE(SUM(l.CreditMinor), 0),
                   COUNT(*),
                   u.Code
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE a.Code = @Code AND {period.In("e.BusinessDate", "e.EntryDateUtc")}
            GROUP BY e.ResponsibleUserId, u.FullName, u.Code
            ORDER BY u.FullName;
            """;
        cmd.Parameters.AddWithValue("@Code", AccountCodes.Cash);
        period.Bind(cmd);
        var rows = new List<EmployeeCashRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new EmployeeCashRow
            {
                UserId = reader.GetString(0),
                FullName = reader.GetString(1),
                CashInMinor = reader.GetInt64(2),
                CashOutMinor = reader.GetInt64(3),
                MovementCount = reader.GetInt32(4),
                EmployeeCode = reader.FieldCount > 5 && !reader.IsDBNull(5) ? reader.GetString(5) : string.Empty
            });
        }

        using var diffs = conn.CreateCommand();
        diffs.CommandText = $"""
            SELECT r.CountedByUserId, COALESCE(SUM(r.DifferenceMinor), 0), COALESCE(u.FullName, ''), u.Code
            FROM CashReconciliations r
            LEFT JOIN Users u ON u.Id = r.CountedByUserId
            WHERE {period.In("r.BusinessDate", "r.CountedAtUtc")} AND r.FinancialAccountId IS NULL
            GROUP BY r.CountedByUserId, u.FullName, u.Code;
            """;
        period.Bind(diffs);
        using var diffReader = diffs.ExecuteReader();
        var map = rows.ToDictionary(r => r.UserId, StringComparer.Ordinal);
        while (diffReader.Read())
        {
            var userId = diffReader.GetString(0);
            if (!map.TryGetValue(userId, out var row))
            {
                row = new EmployeeCashRow
                {
                    UserId = userId,
                    FullName = diffReader.GetString(2),
                    EmployeeCode = diffReader.FieldCount > 3 && !diffReader.IsDBNull(3) ? diffReader.GetString(3) : string.Empty
                };
                rows.Add(row);
                map[userId] = row;
            }

            row.CountDifferenceMinor = diffReader.GetInt64(1);
        }

        return rows;
    }

    /// <summary>Every closed shift must equal its opening plus its own movements, and no box may owe more than it holds.</summary>
    private static void CheckCashierBoxes(Microsoft.Data.Sqlite.SqliteConnection conn, IntegrityReport report)
    {
        var broken = Scalar(conn, $"""
            SELECT COUNT(*) FROM CashierShiftBoxes sb
            INNER JOIN CashierShifts s ON s.Id = sb.ShiftId
            INNER JOIN CashierBoxes b ON b.Id = sb.BoxId
            INNER JOIN FinancialAccounts f ON f.Id = b.FinancialAccountId
            WHERE s.Status = 'Closed' AND sb.ExpectedMinor <> sb.OpeningMinor + COALESCE((
                SELECT SUM({CashierCustody.NativeLine}) FROM CashierShiftEntries k
                INNER JOIN JournalLines l ON l.JournalEntryId = k.JournalEntryId AND l.AccountId = f.AccountId
                WHERE k.ShiftId = s.Id), 0);
            """);
        if (broken > 0)
            report.Findings.Add(new IntegrityFinding { Code = "SHIFT", Message = $"ورديات مغلقة لا تطابق حركاتها: {broken}", IsError = true });
        var negative = Scalar(conn, $"SELECT COUNT(*) FROM CashierBoxes b WHERE {CashierCustody.AvailableSql} < 0;");
        if (negative > 0)
            report.Findings.Add(new IntegrityFinding { Code = "CASHIER_BOX", Message = $"صناديق كاشير رصيدها أقل من المطلوب تسليمه: {negative}", IsError = true });
    }

    private static void CheckMissing(Microsoft.Data.Sqlite.SqliteConnection conn, IntegrityReport report, string table, string sourceType, string sql)
    {
        var cutover = LedgerWriter.ReadSetting(conn, null, AccountingSettingKeys.CutoverUtc);
        if (string.IsNullOrWhiteSpace(cutover))
            return;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(*) FROM ({sql}) src
            WHERE NOT EXISTS (
                SELECT 1 FROM JournalEntries e
                WHERE e.SourceType = @Type AND e.SourceId = src.Id AND e.SourcePurpose = 'Post');
            """;
        cmd.Parameters.AddWithValue("@Cutover", cutover);
        cmd.Parameters.AddWithValue("@Type", sourceType);
        var missing = Convert.ToInt64(cmd.ExecuteScalar());
        if (missing > 0)
            report.Findings.Add(new IntegrityFinding { Code = "MISSING_" + sourceType, Message = $"{table}: مستندات بلا قيد: {missing}", IsError = true });
    }

    private static void CheckMissingAnyPurpose(Microsoft.Data.Sqlite.SqliteConnection conn, IntegrityReport report, string table, string sourceType, string sql)
    {
        var cutover = LedgerWriter.ReadSetting(conn, null, AccountingSettingKeys.CutoverUtc);
        if (string.IsNullOrWhiteSpace(cutover) && sql.Contains("@Cutover", StringComparison.Ordinal))
            return;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(*) FROM ({sql}) src
            WHERE NOT EXISTS (
                SELECT 1 FROM JournalEntries e
                WHERE e.SourceType = @Type AND e.SourceId = src.Id);
            """;
        if (sql.Contains("@Cutover", StringComparison.Ordinal))
            cmd.Parameters.AddWithValue("@Cutover", cutover);
        cmd.Parameters.AddWithValue("@Type", sourceType);
        var missing = Convert.ToInt64(cmd.ExecuteScalar());
        if (missing > 0)
            report.Findings.Add(new IntegrityFinding { Code = "MISSING_" + sourceType, Message = $"{table}: مستندات بلا قيد: {missing}", IsError = true });
    }

    private static long Scalar(Microsoft.Data.Sqlite.SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>
    /// Money-account journal lines for the period. Each journal line appears once; a transfer is not
    /// unioned with <c>FinancialTransfers</c>. Running balance starts from the opening before From.
    /// </summary>
    public UnifiedLedgerResult GetUnifiedLedger(UnifiedLedgerQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var period = query.Period ?? ReportPeriod.Days(query.From, query.To);
        var accountId = NormalizeAccountFilter(query.FinancialAccountId);

        using var conn = _factory.OpenConnection();
        var accounts = LoadFinancialAccountRefs(conn, accountId);
        var openings = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var account in accounts)
            openings[account.AccountCode] = AccountOpeningMinor(conn, account.AccountCode, period);

        var periodLines = LoadUnifiedLines(conn, period, accountId);
        var running = new Dictionary<string, long>(openings, StringComparer.Ordinal);
        foreach (var line in periodLines)
        {
            running[line.AccountCode] = running.GetValueOrDefault(line.AccountCode) + line.DebitMinor - line.CreditMinor;
            line.RunningBalanceMinor = running[line.AccountCode];
        }

        var result = new UnifiedLedgerResult
        {
            OpeningMinor = openings.Values.Sum(),
            PeriodRows = BuildPeriodRows(accounts, openings, periodLines)
        };
        foreach (var row in result.PeriodRows)
        {
            result.InMinor += row.InMinor;
            result.OutMinor += row.OutMinor;
            result.TransferInMinor += row.TransferInMinor;
            result.TransferOutMinor += row.TransferOutMinor;
            result.ClosingMinor += row.ClosingMinor;
        }

        result.InternalTransferTotalMinor = InternalTransferTotal(periodLines, accountId);
        result.Rows = FilterUnifiedRows(periodLines, query.SourceType, query.Search);
        return result;
    }

    private static string? NormalizeAccountFilter(string? financialAccountId)
    {
        var value = financialAccountId?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value == "*")
            return null;
        if (string.Equals(value, AccountCodes.Cash, StringComparison.Ordinal))
            return "fin-" + AccountCodes.Cash;
        return value;
    }

    private static List<FinancialAccountRef> LoadFinancialAccountRefs(Microsoft.Data.Sqlite.SqliteConnection conn, string? accountId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT f.Id, COALESCE(f.Code, ''), a.Code, f.NameAr
            FROM FinancialAccounts f
            INNER JOIN Accounts a ON a.Id = f.AccountId
            WHERE (@AccountId IS NULL OR f.Id = @AccountId)
            ORDER BY f.SortOrder, a.Code;
            """;
        cmd.Parameters.AddWithValue("@AccountId", (object?)accountId ?? DBNull.Value);
        var list = new List<FinancialAccountRef>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new FinancialAccountRef(
                reader.GetString(0),
                reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3)));
        }

        return list;
    }

    private static List<UnifiedLedgerRow> LoadUnifiedLines(
        Microsoft.Data.Sqlite.SqliteConnection conn,
        ReportPeriod period,
        string? accountId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT l.Id, e.EntryDateUtc, e.BusinessDate, e.JournalSeq,
                   f.Id, COALESCE(f.Code, ''), a.Code, f.NameAr,
                   l.DebitMinor, l.CreditMinor, e.Description, e.SourceType, e.SourceId,
                   COALESCE(u.FullName, ''),
                   CASE e.SourceType
                       WHEN 'Sale' THEN (SELECT InvoiceNumber FROM Sales WHERE Id = e.SourceId)
                       WHEN 'SaleVoid' THEN (SELECT InvoiceNumber FROM Sales WHERE Id = e.SourceId)
                       WHEN 'SalePayment' THEN (SELECT PaymentNumber FROM SalePayments WHERE Id = e.SourceId)
                       WHEN 'SaleReturn' THEN (SELECT ReturnNumber FROM SaleReturns WHERE Id = e.SourceId)
                       WHEN 'QuickSaleReturn' THEN (SELECT ReturnNumber FROM QuickSaleReturns WHERE Id = e.SourceId)
                       WHEN 'Purchase' THEN (SELECT InvoiceNumber FROM Purchases WHERE Id = e.SourceId)
                       WHEN 'PurchasePayment' THEN (SELECT PaymentNumber FROM PurchasePayments WHERE Id = e.SourceId)
                       WHEN 'PurchaseReturn' THEN (SELECT ReturnNumber FROM PurchaseReturns WHERE Id = e.SourceId)
                       WHEN 'SupplierCreditReceipt' THEN (SELECT ReceiptNumber FROM SupplierCreditMovements WHERE Id = e.SourceId)
                       WHEN 'CashVoucher' THEN (SELECT VoucherNumber FROM CashVouchers WHERE Id = e.SourceId)
                       WHEN 'FinancialTransfer' THEN (SELECT TransferNumber FROM FinancialTransfers WHERE Id = e.SourceId)
                       WHEN 'ShiftHandover' THEN (SELECT VoucherNumber FROM ShiftHandovers WHERE Id = e.SourceId)
                       WHEN 'CashReconciliation' THEN (SELECT ReconciliationNumber FROM CashReconciliations WHERE Id = e.SourceId)
                       WHEN 'StockMovement' THEN (SELECT AdjustmentNumber FROM StockMovements WHERE Id = e.SourceId)
                       WHEN 'SaleShortage' THEN (SELECT s.InvoiceNumber FROM SaleShortageSettlements t
                           INNER JOIN SaleShortages sh ON sh.Id = t.ShortageId INNER JOIN Sales s ON s.Id = sh.SaleId WHERE t.Id = e.SourceId)
                       WHEN 'FinancialAccountOpening' THEN (SELECT Code FROM FinancialAccounts WHERE Id = e.SourceId)
                       ELSE e.EntryNumber
                   END AS RefNumber,
                   CASE
                       WHEN e.SourceType IN ('FinancialTransfer', 'ShiftHandover') THEN 1
                       WHEN e.SourceType = 'CashVoucher' AND EXISTS (
                           SELECT 1 FROM CashVouchers v WHERE v.Id = e.SourceId AND v.VoucherType = 'Transfer') THEN 1
                       ELSE 0
                   END AS IsInternalTransfer
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN FinancialAccounts f ON f.AccountId = a.Id
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE {period.In("e.BusinessDate", "e.EntryDateUtc")}
              AND (@AccountId IS NULL OR f.Id = @AccountId)
            ORDER BY e.JournalSeq, l.LineNo;
            """;
        period.Bind(cmd);
        cmd.Parameters.AddWithValue("@AccountId", (object?)accountId ?? DBNull.Value);
        var rows = new List<UnifiedLedgerRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new UnifiedLedgerRow
            {
                JournalLineId = reader.GetString(0),
                EntryDateUtc = reader.GetString(1),
                BusinessDate = reader.GetString(2),
                JournalSeq = reader.GetInt64(3),
                FinancialAccountId = reader.GetString(4),
                FinancialAccountCode = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                AccountCode = reader.GetString(6),
                AccountNameAr = reader.GetString(7),
                DebitMinor = reader.GetInt64(8),
                CreditMinor = reader.GetInt64(9),
                Description = reader.GetString(10),
                SourceType = reader.GetString(11),
                SourceId = reader.GetString(12),
                ResponsibleName = reader.GetString(13),
                ReferenceNumber = reader.IsDBNull(14) ? string.Empty : reader.GetString(14),
                IsInternalTransfer = reader.GetInt32(15) == 1
            });
        }

        return rows;
    }

    private static List<PeriodStatementRow> BuildPeriodRows(
        IReadOnlyList<FinancialAccountRef> accounts,
        IReadOnlyDictionary<string, long> openings,
        IReadOnlyList<UnifiedLedgerRow> lines)
    {
        var rows = new List<PeriodStatementRow>();
        foreach (var account in accounts)
        {
            var opening = openings.GetValueOrDefault(account.AccountCode);
            var accountLines = lines.Where(l => l.AccountCode == account.AccountCode).ToList();
            var transferIn = accountLines.Where(l => l.IsInternalTransfer).Sum(l => l.DebitMinor);
            var transferOut = accountLines.Where(l => l.IsInternalTransfer).Sum(l => l.CreditMinor);
            var incoming = accountLines.Where(l => !l.IsInternalTransfer).Sum(l => l.DebitMinor);
            var outgoing = accountLines.Where(l => !l.IsInternalTransfer).Sum(l => l.CreditMinor);
            rows.Add(new PeriodStatementRow
            {
                FinancialAccountId = account.Id,
                FinancialAccountCode = account.Code,
                AccountCode = account.AccountCode,
                AccountNameAr = account.NameAr,
                OpeningMinor = opening,
                InMinor = incoming,
                OutMinor = outgoing,
                TransferInMinor = transferIn,
                TransferOutMinor = transferOut,
                ClosingMinor = opening + incoming - outgoing + transferIn - transferOut
            });
        }

        return rows;
    }

    private static long InternalTransferTotal(IReadOnlyList<UnifiedLedgerRow> lines, string? accountId)
    {
        var transfers = lines.Where(l => l.IsInternalTransfer).ToList();
        if (accountId is null)
        {
            return transfers
                .GroupBy(l => l.SourceType + ":" + l.SourceId, StringComparer.Ordinal)
                .Sum(g => Math.Max(g.Sum(l => l.DebitMinor), g.Sum(l => l.CreditMinor)));
        }

        return transfers.Sum(l => Math.Max(l.DebitMinor, l.CreditMinor));
    }

    private static List<UnifiedLedgerRow> FilterUnifiedRows(IReadOnlyList<UnifiedLedgerRow> lines, string? sourceType, string? search)
    {
        IEnumerable<UnifiedLedgerRow> filtered = lines;
        if (!string.IsNullOrWhiteSpace(sourceType))
            filtered = filtered.Where(l => string.Equals(l.SourceType, sourceType.Trim(), StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filtered = filtered.Where(l =>
                Contains(l.Description, term)
                || Contains(l.ReferenceNumber, term)
                || Contains(l.AccountNameAr, term)
                || Contains(l.AccountCode, term)
                || Contains(l.SourceType, term)
                || Contains(JournalSourceLabels.DisplayName(l.SourceType), term));
        }

        return filtered.ToList();
    }

    private static bool Contains(string? value, string term) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains(term, StringComparison.OrdinalIgnoreCase);

    private sealed record FinancialAccountRef(string Id, string Code, string AccountCode, string NameAr);
}
