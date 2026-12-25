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

    public IncomeStatement GetIncomeStatement(DateTime localFrom, DateTime localTo)
    {
        var from = localFrom.Date.ToString("yyyy-MM-dd");
        var to = localTo.Date.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        long Net(string code, bool creditNormal)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COALESCE(SUM(l.DebitMinor), 0), COALESCE(SUM(l.CreditMinor), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND e.BusinessDate >= @From AND e.BusinessDate <= @To
                  AND e.IsOpeningBalance = 0;
                """;
            cmd.Parameters.AddWithValue("@Code", code);
            cmd.Parameters.AddWithValue("@From", from);
            cmd.Parameters.AddWithValue("@To", to);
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
            OtherIncomeMinor = Net(AccountCodes.OtherIncome, true) + Net(AccountCodes.InventoryGain, true) + Net(AccountCodes.PurchaseDiscount, true) + Net(AccountCodes.CashOver, true)
        };
        statement.NetSalesMinor = statement.SalesMinor - statement.SalesDiscountMinor - statement.SalesReturnsMinor;
        statement.GrossProfitMinor = statement.NetSalesMinor - statement.CogsMinor;

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT a.Code, a.NameAr, a.Type,
                       COALESCE(SUM(l.DebitMinor), 0), COALESCE(SUM(l.CreditMinor), 0)
                FROM Accounts a
                INNER JOIN JournalLines l ON l.AccountId = a.Id
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Type = 'Expense' AND e.BusinessDate >= @From AND e.BusinessDate <= @To
                  AND e.IsOpeningBalance = 0
                GROUP BY a.Id, a.Code, a.NameAr, a.Type
                ORDER BY a.Code;
                """;
            cmd.Parameters.AddWithValue("@From", from);
            cmd.Parameters.AddWithValue("@To", to);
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

    public List<LedgerLineRow> GetAccountLedger(string accountCode, DateTime localFrom, DateTime localTo)
    {
        var from = localFrom.Date.ToString("yyyy-MM-dd");
        var to = localTo.Date.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.EntryDateUtc, e.EntryNumber, e.Description, l.DebitMinor, l.CreditMinor, COALESCE(u.FullName, '')
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE a.Code = @Code AND e.BusinessDate >= @From AND e.BusinessDate <= @To
            ORDER BY e.JournalSeq, l.LineNo;
            """;
        cmd.Parameters.AddWithValue("@Code", accountCode);
        cmd.Parameters.AddWithValue("@From", from);
        cmd.Parameters.AddWithValue("@To", to);
        var rows = new List<LedgerLineRow>();
        long running = 0;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var debit = reader.GetInt64(3);
            var credit = reader.GetInt64(4);
            running += debit - credit;
            rows.Add(new LedgerLineRow
            {
                EntryDateUtc = reader.GetString(0),
                EntryNumber = reader.GetString(1),
                Description = reader.GetString(2),
                DebitMinor = debit,
                CreditMinor = credit,
                RunningBalanceMinor = running,
                ResponsibleName = reader.GetString(5)
            });
        }

        return rows;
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
        CheckMissing(conn, report, "Purchases", "Purchase", "SELECT Id FROM Purchases WHERE PurchaseDateUtc >= @Cutover");
        CheckMissing(conn, report, "PurchasePayments", "PurchasePayment", "SELECT Id FROM PurchasePayments WHERE PaidAtUtc >= @Cutover");
        CheckMissing(conn, report, "PurchaseReturns", "PurchaseReturn", "SELECT Id FROM PurchaseReturns WHERE ReturnDateUtc >= @Cutover");
        CheckMissingAnyPurpose(conn, report, "Sales", "SaleVoid", "SELECT Id FROM Sales WHERE Status = 'Voided' AND VoidedAtUtc >= @Cutover");
        CheckMissingAnyPurpose(conn, report, "CashVouchers", "CashVoucher", "SELECT Id FROM CashVouchers");
        CheckMissingAnyPurpose(conn, report, "FinancialTransfers", JournalSourceTypes.FinancialTransfer, "SELECT Id FROM FinancialTransfers");
        CheckMissing(conn, report, "StockMovements", "StockMovement",
            "SELECT Id FROM StockMovements WHERE OccurredAtUtc >= @Cutover AND QuantityDelta <> 0 AND UnitCostMinor <> 0 AND ReferenceType IN ('Manual','InventoryCount')");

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

        var inventory = LedgerWriter.AccountBalance(conn, null, AccountCodes.Inventory);
        var batches = Scalar(conn, "SELECT COALESCE(SUM(QuantityRemaining * UnitCostMinor), 0) FROM MedicineBatches WHERE QuantityRemaining > 0;");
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

    public DailyCashSummary GetDailyCashSummary(DateTime localDate)
    {
        var day = localDate.Date.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        var summary = new DailyCashSummary { BusinessDate = day };
        using (var open = conn.CreateCommand())
        {
            open.CommandText = """
                SELECT COALESCE(SUM(l.DebitMinor), 0) - COALESCE(SUM(l.CreditMinor), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND e.BusinessDate < @Day;
                """;
            open.Parameters.AddWithValue("@Code", AccountCodes.Cash);
            open.Parameters.AddWithValue("@Day", day);
            summary.OpeningMinor = Convert.ToInt64(open.ExecuteScalar());
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT e.SourceType,
                       COALESCE(SUM(l.DebitMinor), 0),
                       COALESCE(SUM(l.CreditMinor), 0)
                FROM JournalLines l
                INNER JOIN Accounts a ON a.Id = l.AccountId
                INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
                WHERE a.Code = @Code AND e.BusinessDate = @Day
                GROUP BY e.SourceType
                ORDER BY e.SourceType;
                """;
            cmd.Parameters.AddWithValue("@Code", AccountCodes.Cash);
            cmd.Parameters.AddWithValue("@Day", day);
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
            count.CommandText = """
                SELECT CountedMinor, DifferenceMinor
                FROM CashReconciliations
                WHERE BusinessDate = @Day
                ORDER BY CountedAtUtc DESC
                LIMIT 1;
                """;
            count.Parameters.AddWithValue("@Day", day);
            using var reader = count.ExecuteReader();
            if (reader.Read())
            {
                summary.CountedMinor = reader.GetInt64(0);
                summary.DifferenceMinor = reader.GetInt64(1);
            }
        }

        return summary;
    }

    public List<ChannelTotalRow> GetNonCashSummary(DateTime localFrom, DateTime localTo)
    {
        var from = localFrom.Date.ToString("yyyy-MM-dd");
        var to = localTo.Date.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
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
                WHERE e.BusinessDate >= @From AND e.BusinessDate <= @To
            ) x ON x.AccountId = a.Id
            WHERE f.Kind <> @Cash
            GROUP BY a.Id, a.Code, f.NameAr, a.NameAr, f.Code
            ORDER BY a.Code;
            """;
        cmd.Parameters.AddWithValue("@From", from);
        cmd.Parameters.AddWithValue("@To", to);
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

    public List<EmployeeCashRow> GetEmployeeCashAccountability(DateTime localFrom, DateTime localTo)
    {
        var from = localFrom.Date.ToString("yyyy-MM-dd");
        var to = localTo.Date.ToString("yyyy-MM-dd");
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.ResponsibleUserId, COALESCE(u.FullName, ''),
                   COALESCE(SUM(l.DebitMinor), 0),
                   COALESCE(SUM(l.CreditMinor), 0),
                   COUNT(*),
                   u.Code
            FROM JournalLines l
            INNER JOIN Accounts a ON a.Id = l.AccountId
            INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId
            LEFT JOIN Users u ON u.Id = e.ResponsibleUserId
            WHERE a.Code = @Code AND e.BusinessDate >= @From AND e.BusinessDate <= @To
            GROUP BY e.ResponsibleUserId, u.FullName, u.Code
            ORDER BY u.FullName;
            """;
        cmd.Parameters.AddWithValue("@Code", AccountCodes.Cash);
        cmd.Parameters.AddWithValue("@From", from);
        cmd.Parameters.AddWithValue("@To", to);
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
        diffs.CommandText = """
            SELECT r.CountedByUserId, COALESCE(SUM(r.DifferenceMinor), 0), COALESCE(u.FullName, ''), u.Code
            FROM CashReconciliations r
            LEFT JOIN Users u ON u.Id = r.CountedByUserId
            WHERE r.BusinessDate >= @From AND BusinessDate <= @To
            GROUP BY r.CountedByUserId, u.FullName, u.Code;
            """;
        diffs.Parameters.AddWithValue("@From", from);
        diffs.Parameters.AddWithValue("@To", to);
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
}
