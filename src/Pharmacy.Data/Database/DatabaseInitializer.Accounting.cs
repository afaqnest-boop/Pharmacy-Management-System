using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    /// <summary>
    /// Adds the chart of accounts, immutable journal, shared cashbox, vouchers, and reconciliations.
    /// Does not rewrite sales, purchases, payments, returns, or cached balances.
    /// </summary>
    private static void ApplyMigration18(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            long salesBefore = CountRows(conn, tx, "Sales");
            long purchasesBefore = CountRows(conn, tx, "Purchases");
            long customersBefore = CountRows(conn, tx, "Customers");
            long suppliersBefore = CountRows(conn, tx, "Suppliers");

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS Accounts (
                        Id TEXT PRIMARY KEY,
                        Code TEXT NOT NULL UNIQUE,
                        NameAr TEXT NOT NULL,
                        Type TEXT NOT NULL CHECK (Type IN ('Asset','Liability','Equity','Revenue','ContraRevenue','Expense')),
                        NormalSide TEXT NOT NULL CHECK (NormalSide IN ('Debit','Credit')),
                        ParentId TEXT NULL,
                        IsSystem INTEGER NOT NULL DEFAULT 1,
                        IsPostable INTEGER NOT NULL DEFAULT 1,
                        IsActive INTEGER NOT NULL DEFAULT 1,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS JournalEntries (
                        Id TEXT PRIMARY KEY,
                        EntryNumber TEXT NOT NULL UNIQUE,
                        JournalSeq INTEGER NOT NULL UNIQUE,
                        EntryDateUtc TEXT NOT NULL,
                        BusinessDate TEXT NOT NULL,
                        SourceType TEXT NOT NULL,
                        SourceId TEXT NOT NULL,
                        SourcePurpose TEXT NOT NULL,
                        Description TEXT NOT NULL,
                        ResponsibleUserId TEXT NOT NULL,
                        ReversesEntryId TEXT NULL,
                        ClientRequestId TEXT NULL,
                        IsOpeningBalance INTEGER NOT NULL DEFAULT 0,
                        CreatedAtUtc TEXT NOT NULL,
                        FOREIGN KEY (ResponsibleUserId) REFERENCES Users(Id),
                        FOREIGN KEY (ReversesEntryId) REFERENCES JournalEntries(Id)
                    );

                    CREATE UNIQUE INDEX IF NOT EXISTS UX_JournalEntries_Source
                        ON JournalEntries(SourceType, SourceId, SourcePurpose);
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_JournalEntries_Reverses
                        ON JournalEntries(ReversesEntryId)
                        WHERE ReversesEntryId IS NOT NULL;
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_JournalEntries_ClientRequestId
                        ON JournalEntries(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    CREATE INDEX IF NOT EXISTS IX_JournalEntries_BusinessDate
                        ON JournalEntries(BusinessDate, JournalSeq);

                    CREATE TABLE IF NOT EXISTS JournalLines (
                        Id TEXT PRIMARY KEY,
                        JournalEntryId TEXT NOT NULL,
                        LineNo INTEGER NOT NULL,
                        AccountId TEXT NOT NULL,
                        DebitMinor INTEGER NOT NULL CHECK (DebitMinor >= 0),
                        CreditMinor INTEGER NOT NULL CHECK (CreditMinor >= 0),
                        PaymentMethod TEXT NULL,
                        PartyType TEXT NULL,
                        PartyId TEXT NULL,
                        Memo TEXT NULL,
                        CHECK (
                            (DebitMinor > 0 AND CreditMinor = 0)
                            OR (CreditMinor > 0 AND DebitMinor = 0)
                        ),
                        FOREIGN KEY (JournalEntryId) REFERENCES JournalEntries(Id),
                        FOREIGN KEY (AccountId) REFERENCES Accounts(Id)
                    );

                    CREATE INDEX IF NOT EXISTS IX_JournalLines_Account
                        ON JournalLines(AccountId, JournalEntryId);
                    CREATE INDEX IF NOT EXISTS IX_JournalLines_Entry
                        ON JournalLines(JournalEntryId, LineNo);

                    CREATE TABLE IF NOT EXISTS Cashboxes (
                        Id TEXT PRIMARY KEY,
                        NameAr TEXT NOT NULL,
                        AccountId TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        FOREIGN KEY (AccountId) REFERENCES Accounts(Id)
                    );

                    CREATE TABLE IF NOT EXISTS VoucherCategories (
                        Id TEXT PRIMARY KEY,
                        Kind TEXT NOT NULL CHECK (Kind IN ('Receipt','Payment','Transfer')),
                        NameAr TEXT NOT NULL,
                        AccountId TEXT NOT NULL,
                        IsSystem INTEGER NOT NULL DEFAULT 1,
                        IsActive INTEGER NOT NULL DEFAULT 1,
                        FOREIGN KEY (AccountId) REFERENCES Accounts(Id)
                    );

                    CREATE TABLE IF NOT EXISTS CashVouchers (
                        Id TEXT PRIMARY KEY,
                        VoucherNumber TEXT NOT NULL UNIQUE,
                        VoucherType TEXT NOT NULL CHECK (VoucherType IN ('Receipt','Payment','Transfer')),
                        VoucherDateUtc TEXT NOT NULL,
                        BusinessDate TEXT NOT NULL,
                        AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                        PaymentMethod TEXT NOT NULL,
                        CategoryId TEXT NOT NULL,
                        PartyName TEXT NULL,
                        Description TEXT NOT NULL,
                        ResponsibleUserId TEXT NOT NULL,
                        ClientRequestId TEXT NULL,
                        ReversesVoucherId TEXT NULL,
                        ReversalReason TEXT NULL,
                        JournalEntryId TEXT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        FOREIGN KEY (CategoryId) REFERENCES VoucherCategories(Id),
                        FOREIGN KEY (ResponsibleUserId) REFERENCES Users(Id),
                        FOREIGN KEY (ReversesVoucherId) REFERENCES CashVouchers(Id),
                        FOREIGN KEY (JournalEntryId) REFERENCES JournalEntries(Id)
                    );

                    CREATE UNIQUE INDEX IF NOT EXISTS UX_CashVouchers_ClientRequestId
                        ON CashVouchers(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_CashVouchers_Reverses
                        ON CashVouchers(ReversesVoucherId)
                        WHERE ReversesVoucherId IS NOT NULL;

                    CREATE TABLE IF NOT EXISTS CashReconciliations (
                        Id TEXT PRIMARY KEY,
                        CashboxId TEXT NOT NULL,
                        BusinessDate TEXT NOT NULL,
                        CountedAtUtc TEXT NOT NULL,
                        CountedByUserId TEXT NOT NULL,
                        ThroughJournalSeq INTEGER NOT NULL,
                        ExpectedMinor INTEGER NOT NULL,
                        CountedMinor INTEGER NOT NULL CHECK (CountedMinor >= 0),
                        DifferenceMinor INTEGER NOT NULL,
                        DenominationsJson TEXT NULL,
                        Notes TEXT NULL,
                        IsDayClose INTEGER NOT NULL DEFAULT 0,
                        ApprovedByUserId TEXT NULL,
                        ApprovedAtUtc TEXT NULL,
                        AdjustmentEntryId TEXT NULL,
                        ClientRequestId TEXT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        FOREIGN KEY (CashboxId) REFERENCES Cashboxes(Id),
                        FOREIGN KEY (CountedByUserId) REFERENCES Users(Id),
                        FOREIGN KEY (ApprovedByUserId) REFERENCES Users(Id),
                        FOREIGN KEY (AdjustmentEntryId) REFERENCES JournalEntries(Id)
                    );

                    CREATE UNIQUE INDEX IF NOT EXISTS UX_CashReconciliations_DayClose
                        ON CashReconciliations(CashboxId, BusinessDate)
                        WHERE IsDayClose = 1;
                    CREATE UNIQUE INDEX IF NOT EXISTS UX_CashReconciliations_ClientRequestId
                        ON CashReconciliations(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;
                    """;
                cmd.ExecuteNonQuery();
            }

            CreateImmutabilityTriggers(conn, tx);
            SeedChartOfAccounts(conn, tx);
            SeedCashboxAndCategories(conn, tx);
            SeedCutoverSettings(conn, tx);

            if (CountRows(conn, tx, "Sales") != salesBefore
                || CountRows(conn, tx, "Purchases") != purchasesBefore
                || CountRows(conn, tx, "Customers") != customersBefore
                || CountRows(conn, tx, "Suppliers") != suppliersBefore)
            {
                throw new InvalidOperationException("ترحيل المحاسبة غيّر عدد السجلات الأصلية. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (18, 'AccountingFoundation', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    /// <summary>Grants الصندوق to cashiers with POS and المحاسبة to admins. Does not remove existing tabs.</summary>
    private static void ApplyMigration19(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT Id, AllowedTabs, Role FROM Users
                    WHERE AllowedTabs IS NOT NULL AND TRIM(AllowedTabs) <> '';
                    """;
                using var reader = cmd.ExecuteReader();
                var updates = new List<(string Id, string Tabs)>();
                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var tabs = reader.IsDBNull(1) ? null : reader.GetString(1);
                    var role = reader.IsDBNull(2) ? UserRoles.Cashier : reader.GetString(2);
                    var set = AppNavKeys.Parse(tabs);
                    if (set.Count == 0)
                        continue;
                    var changed = false;
                    if ((role == UserRoles.Admin || set.Contains(AppNavKeys.Pos)) && set.Add(AppNavKeys.Cashbox))
                        changed = true;
                    if (role == UserRoles.Admin && set.Add(AppNavKeys.Accounting))
                        changed = true;
                    if (changed)
                        updates.Add((id, AppNavKeys.Serialize(AppNavKeys.All.Select(x => x.Key).Where(set.Contains))));
                }

                reader.Close();
                foreach (var (id, tabs) in updates)
                {
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE Users SET AllowedTabs = @Tabs WHERE Id = @Id;";
                    upd.Parameters.AddWithValue("@Tabs", tabs);
                    upd.Parameters.AddWithValue("@Id", id);
                    upd.ExecuteNonQuery();
                }
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (19, 'CashboxAndAccountingNavKeys', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static void CreateImmutabilityTriggers(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TRIGGER IF NOT EXISTS TR_JournalEntries_NoUpdate
            BEFORE UPDATE ON JournalEntries
            BEGIN
                SELECT RAISE(ABORT, 'قيود اليومية غير قابلة للتعديل.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_JournalEntries_NoDelete
            BEFORE DELETE ON JournalEntries
            BEGIN
                SELECT RAISE(ABORT, 'قيود اليومية غير قابلة للحذف.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_JournalLines_NoUpdate
            BEFORE UPDATE ON JournalLines
            BEGIN
                SELECT RAISE(ABORT, 'سطور اليومية غير قابلة للتعديل.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_JournalLines_NoDelete
            BEFORE DELETE ON JournalLines
            BEGIN
                SELECT RAISE(ABORT, 'سطور اليومية غير قابلة للحذف.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_CashVouchers_NoUpdate
            BEFORE UPDATE ON CashVouchers
            BEGIN
                SELECT RAISE(ABORT, 'سندات الصندوق غير قابلة للتعديل.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_CashVouchers_NoDelete
            BEFORE DELETE ON CashVouchers
            BEGIN
                SELECT RAISE(ABORT, 'سندات الصندوق غير قابلة للحذف.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_CashReconciliations_NoDelete
            BEFORE DELETE ON CashReconciliations
            BEGIN
                SELECT RAISE(ABORT, 'تسويات الصندوق غير قابلة للحذف.');
            END;
            CREATE TRIGGER IF NOT EXISTS TR_CashReconciliations_ApprovedLock
            BEFORE UPDATE ON CashReconciliations
            WHEN OLD.ApprovedAtUtc IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'التسوية المعتمدة غير قابلة للتعديل.');
            END;
            """;
        cmd.ExecuteNonQuery();
    }

    private static void SeedChartOfAccounts(SqliteConnection conn, SqliteTransaction tx)
    {
        var now = UtcClock.NowIso();
        (string Code, string Name, string Type, string Side)[] accounts =
        [
            (AccountCodes.Cash, "الصندوق", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.Bank, "البنك", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.CardClearing, "مستحقات البطاقات", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.OtherClearing, "طرق دفع أخرى", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.Receivables, "ذمم العملاء", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.SupplierCredits, "أرصدة لنا عند الموردين", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.Inventory, "المخزون", AccountTypes.Asset, AccountSides.Debit),
            (AccountCodes.Payables, "ذمم الموردين", AccountTypes.Liability, AccountSides.Credit),
            (AccountCodes.OpeningEquity, "أرصدة افتتاحية", AccountTypes.Equity, AccountSides.Credit),
            (AccountCodes.OwnerDrawings, "مسحوبات المالك", AccountTypes.Equity, AccountSides.Debit),
            (AccountCodes.PriorPeriod, "تسويات فترات سابقة", AccountTypes.Equity, AccountSides.Credit),
            (AccountCodes.Sales, "مبيعات الأدوية", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.SalesDiscount, "خصم مسموح به", AccountTypes.ContraRevenue, AccountSides.Debit),
            (AccountCodes.SalesReturns, "مردودات المبيعات", AccountTypes.ContraRevenue, AccountSides.Debit),
            (AccountCodes.ServiceIncome, "إيرادات الخدمات", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.InventoryGain, "أرباح فروقات المخزون", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.PurchaseDiscount, "خصم مكتسب", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.OtherIncome, "إيرادات أخرى", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.CashOver, "زيادة الصندوق", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.ExchangeGain, "أرباح فروق الصرف", AccountTypes.Revenue, AccountSides.Credit),
            (AccountCodes.ExchangeLoss, "خسائر فروق الصرف", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Cogs, "تكلفة البضاعة المباعة", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.UnsellableLoss, "أصناف تالفة أو منتهية", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.InventoryShortage, "عجز المخزون", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Rent, "إيجار", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Salaries, "رواتب", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Electricity, "كهرباء", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Water, "مياه", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Internet, "إنترنت", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Cleaning, "نظافة", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Maintenance, "صيانة", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.Transport, "نقل", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.OtherExpense, "مصروفات أخرى", AccountTypes.Expense, AccountSides.Debit),
            (AccountCodes.CashShort, "عجز الصندوق", AccountTypes.Expense, AccountSides.Debit)
        ];

        foreach (var account in accounts)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO Accounts (
                    Id, Code, NameAr, Type, NormalSide, IsSystem, IsPostable, IsActive, CreatedAtUtc, UpdatedAtUtc)
                VALUES (@Id, @Code, @Name, @Type, @Side, 1, 1, 1, @Now, @Now);
                """;
            ins.Parameters.AddWithValue("@Id", "acct-" + account.Code);
            ins.Parameters.AddWithValue("@Code", account.Code);
            ins.Parameters.AddWithValue("@Name", account.Name);
            ins.Parameters.AddWithValue("@Type", account.Type);
            ins.Parameters.AddWithValue("@Side", account.Side);
            ins.Parameters.AddWithValue("@Now", now);
            ins.ExecuteNonQuery();
        }
    }

    private static void SeedCashboxAndCategories(SqliteConnection conn, SqliteTransaction tx)
    {
        var now = UtcClock.NowIso();
        using (var box = conn.CreateCommand())
        {
            box.Transaction = tx;
            box.CommandText = """
                INSERT OR IGNORE INTO Cashboxes (Id, NameAr, AccountId, CreatedAtUtc)
                VALUES ('cashbox-main', 'الصندوق الرئيسي', 'acct-1110', @Now);
                """;
            box.Parameters.AddWithValue("@Now", now);
            box.ExecuteNonQuery();
        }

        (string Id, string Kind, string Name, string Account)[] categories =
        [
            ("cat-inj", VoucherCategoryKinds.Receipt, "حقن", AccountCodes.ServiceIncome),
            ("cat-bp", VoucherCategoryKinds.Receipt, "قياس ضغط", AccountCodes.ServiceIncome),
            ("cat-svc", VoucherCategoryKinds.Receipt, "خدمات أخرى", AccountCodes.ServiceIncome),
            ("cat-oi", VoucherCategoryKinds.Receipt, "إيرادات أخرى", AccountCodes.OtherIncome),
            ("cat-rent", VoucherCategoryKinds.Payment, "إيجار", AccountCodes.Rent),
            ("cat-sal", VoucherCategoryKinds.Payment, "رواتب", AccountCodes.Salaries),
            ("cat-elec", VoucherCategoryKinds.Payment, "كهرباء", AccountCodes.Electricity),
            ("cat-water", VoucherCategoryKinds.Payment, "مياه", AccountCodes.Water),
            ("cat-net", VoucherCategoryKinds.Payment, "إنترنت", AccountCodes.Internet),
            ("cat-clean", VoucherCategoryKinds.Payment, "نظافة", AccountCodes.Cleaning),
            ("cat-maint", VoucherCategoryKinds.Payment, "صيانة", AccountCodes.Maintenance),
            ("cat-trans", VoucherCategoryKinds.Payment, "نقل", AccountCodes.Transport),
            ("cat-draw", VoucherCategoryKinds.Payment, "مسحوبات المالك", AccountCodes.OwnerDrawings),
            ("cat-ox", VoucherCategoryKinds.Payment, "مصروفات أخرى", AccountCodes.OtherExpense),
            ("cat-xfer", VoucherCategoryKinds.Transfer, "تحويل صندوق/بنك", AccountCodes.Bank)
        ];

        foreach (var category in categories)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO VoucherCategories (Id, Kind, NameAr, AccountId, IsSystem, IsActive)
                VALUES (@Id, @Kind, @Name, @Account, 1, 1);
                """;
            ins.Parameters.AddWithValue("@Id", category.Id);
            ins.Parameters.AddWithValue("@Kind", category.Kind);
            ins.Parameters.AddWithValue("@Name", category.Name);
            ins.Parameters.AddWithValue("@Account", "acct-" + category.Account);
            ins.ExecuteNonQuery();
        }
    }

    private static void SeedCutoverSettings(SqliteConnection conn, SqliteTransaction tx)
    {
        var now = UtcClock.NowIso();
        UpsertSettingTx(conn, tx, AccountingSettingKeys.CutoverUtc, now, now);
        UpsertSettingTx(conn, tx, AccountingSettingKeys.CutoverJournalSeq, "0", now);
        UpsertSettingTx(conn, tx, AccountingSettingKeys.ClosedThroughBusinessDate, "", now);
        UpsertSettingTx(conn, tx, AccountingSettingKeys.CashboxOpened, "false", now);
    }

    private static void UpsertSettingTx(SqliteConnection conn, SqliteTransaction tx, string key, string value, string now)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES (@Key, @Value, 0, @Now);
            """;
        cmd.Parameters.AddWithValue("@Key", key);
        cmd.Parameters.AddWithValue("@Value", value);
        cmd.Parameters.AddWithValue("@Now", now);
        cmd.ExecuteNonQuery();
    }

    private static long CountRows(SqliteConnection conn, SqliteTransaction tx, string table)
    {
        if (!TableExists(conn, tx, table))
            return 0;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
