using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Search;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int SearchMigrationVersion = 37;

    /// <param name="Fields">Indexed expressions over the row, which is called <c>r</c>.</param>
    /// <param name="Columns">Columns whose change can alter the text. Stock quantities and balances are never among them.</param>
    /// <param name="Condition">Rows that can be found; the others are kept out of the index.</param>
    private sealed record SearchSource(string Kind, string Table, string[] Fields, string Columns, string? Condition = null);

    // The running number at the end of "INV-D01-2026-000024", so that typing 24 finds it.
    private static string Tail(string column, int digits) => $"NULLIF(CAST(substr({column}, -{digits}) AS INTEGER), 0)";
    private static string Phone(string column) => $"replace(replace({column}, ' ', ''), '-', '')";

    private static readonly SearchSource[] SearchSources =
    [
        new(SearchKinds.Medicine, "Medicines",
            ["r.ArabicName", "r.ScientificName", "r.Barcode", "r.Code", Tail("r.Code", 5), "r.Strength", "r.Category"],
            "ArabicName, ScientificName, Barcode, Code, Strength, Category, DeletedAtUtc", "r.DeletedAtUtc IS NULL"),
        new(SearchKinds.Batch, "MedicineBatches", ["r.BatchNumber", "r.ExpiryDate"], "BatchNumber, ExpiryDate"),
        new(SearchKinds.Customer, "Customers", ["r.Name", "r.Phone", Phone("r.Phone"), "r.Code", Tail("r.Code", 5)],
            "Name, Phone, Code, DeletedAtUtc", "r.DeletedAtUtc IS NULL"),
        new(SearchKinds.Supplier, "Suppliers", ["r.Name", "r.Phone", Phone("r.Phone"), "r.Code", Tail("r.Code", 5)],
            "Name, Phone, Code, DeletedAtUtc", "r.DeletedAtUtc IS NULL"),
        new(SearchKinds.Sale, "Sales", ["r.InvoiceNumber", Tail("r.InvoiceNumber", 6), "r.CustomerName"], "InvoiceNumber, CustomerName"),
        new(SearchKinds.Purchase, "Purchases", ["r.InvoiceNumber", Tail("r.InvoiceNumber", 6), "r.SupplierInvoiceRef"],
            "InvoiceNumber, SupplierInvoiceRef"),
        new(SearchKinds.Return, "SaleReturns", ["r.ReturnNumber", Tail("r.ReturnNumber", 6)], "ReturnNumber"),
        new(SearchKinds.Return, "QuickSaleReturns", ["r.ReturnNumber", Tail("r.ReturnNumber", 6)], "ReturnNumber"),
        new(SearchKinds.Return, "PurchaseReturns", ["r.ReturnNumber", Tail("r.ReturnNumber", 6)], "ReturnNumber"),
        new(SearchKinds.CustomerPayment, "SalePayments", ["r.PaymentNumber", Tail("r.PaymentNumber", 5)], "PaymentNumber, CustomerId",
            "r.CustomerId IS NOT NULL AND r.PaymentNumber IS NOT NULL"),
        new(SearchKinds.SupplierPayment, "PurchasePayments", ["r.PaymentNumber", Tail("r.PaymentNumber", 5)], "PaymentNumber, SupplierId",
            "r.SupplierId IS NOT NULL AND r.PaymentNumber IS NOT NULL"),
        new(SearchKinds.Voucher, "CashVouchers", ["r.VoucherNumber", Tail("r.VoucherNumber", 6), "r.PartyName", "r.Description"],
            "VoucherNumber, PartyName, Description"),
        new(SearchKinds.Transfer, "FinancialTransfers", ["r.TransferNumber", Tail("r.TransferNumber", 6), "r.Reference", "r.Notes"],
            "TransferNumber, Reference, Notes"),
        new(SearchKinds.FinancialAccount, "FinancialAccounts",
            ["r.NameAr", "r.Code", Tail("r.Code", 5), "r.BankName", "r.AccountNumber", "(SELECT a.Code FROM Accounts a WHERE a.Id = r.AccountId)"],
            "NameAr, Code, BankName, AccountNumber, AccountId"),
        new(SearchKinds.JournalEntry, "JournalEntries", ["r.EntryNumber", Tail("r.EntryNumber", 6), "r.Description"],
            "EntryNumber, Description"),
        new(SearchKinds.InventoryCount, "InventoryCountSessions", ["r.Name", "r.SessionNumber", Tail("r.SessionNumber", 5), "r.Notes"],
            "Name, SessionNumber, Notes"),
        new(SearchKinds.User, "Users", ["r.FullName", "r.Username", "r.Code", Tail("r.Code", 5)],
            "FullName, Username, Code, DeletedAtUtc", "r.DeletedAtUtc IS NULL"),
        new(SearchKinds.Notification, "Notifications", ["r.Title", "r.Message"], "Title, Message, State", "r.State = 'Active'")
    ];

    /// <summary>
    /// Search index only: one new table, its full-text index, triggers that keep them current, and three plain indexes.
    /// No existing column or row changes. Triggers rather than code, because sales, imports and sync all write these
    /// tables and none may be forgotten; the text is stored only when it really changed.
    /// </summary>
    private static void ApplyMigration37(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        Run(conn, tx, """
            CREATE TABLE IF NOT EXISTS SearchDocuments (
                DocId INTEGER PRIMARY KEY,
                Kind TEXT NOT NULL,
                EntityId TEXT NOT NULL,
                Text TEXT NOT NULL,
                UNIQUE (Kind, EntityId)
            );
            CREATE VIRTUAL TABLE IF NOT EXISTS SearchIndex USING fts5(
                Kind, Text, content = 'SearchDocuments', content_rowid = 'DocId', tokenize = 'trigram');

            CREATE TRIGGER IF NOT EXISTS TR_SearchDocuments_Insert AFTER INSERT ON SearchDocuments BEGIN
                INSERT INTO SearchIndex (rowid, Kind, Text) VALUES (NEW.DocId, NEW.Kind, NEW.Text);
            END;
            CREATE TRIGGER IF NOT EXISTS TR_SearchDocuments_Delete AFTER DELETE ON SearchDocuments BEGIN
                INSERT INTO SearchIndex (SearchIndex, rowid, Kind, Text) VALUES ('delete', OLD.DocId, OLD.Kind, OLD.Text);
            END;
            CREATE TRIGGER IF NOT EXISTS TR_SearchDocuments_Update AFTER UPDATE ON SearchDocuments BEGIN
                INSERT INTO SearchIndex (SearchIndex, rowid, Kind, Text) VALUES ('delete', OLD.DocId, OLD.Kind, OLD.Text);
                INSERT INTO SearchIndex (rowid, Kind, Text) VALUES (NEW.DocId, NEW.Kind, NEW.Text);
            END;
            """);

        bool HasColumns(string table, string columns) => columns.Split(", ").All(column => ColumnExists(conn, tx, table, column));

        // Purchases of a supplier, purchases that contain a medicine, and payments of a customer.
        foreach (var (table, columns) in new[] { ("Purchases", "SupplierId, PurchaseDateUtc"), ("PurchaseItems", "MedicineId"), ("SalePayments", "CustomerId") })
            if (HasColumns(table, columns))
                Run(conn, tx, $"CREATE INDEX IF NOT EXISTS IX_{table}_{columns.Split(',')[0]} ON {table}({columns});");

        foreach (var source in SearchSources)
        {
            // A cut-down database must still open; search simply has nothing to find there.
            if (!HasColumns(source.Table, source.Columns))
                continue;
            var text = SearchText.SqlDocument(source.Fields);
            var condition = source.Condition ?? "1";
            string Save(string select) => $"""
                INSERT INTO SearchDocuments (Kind, EntityId, Text) {select}
                ON CONFLICT (Kind, EntityId) DO UPDATE SET Text = excluded.Text WHERE Text <> excluded.Text;
                """;
            string New(string sql) => sql.Replace("r.", "NEW.", StringComparison.Ordinal);
            var save = Save($"SELECT '{source.Kind}', NEW.Id, {New(text)} WHERE {New(condition)}");
            var remove = source.Condition is null
                ? ""
                : $"DELETE FROM SearchDocuments WHERE Kind = '{source.Kind}' AND EntityId = NEW.Id AND NOT ({New(condition)});";

            Run(conn, tx, $"""
                CREATE TRIGGER IF NOT EXISTS TR_Search_{source.Table}_Insert AFTER INSERT ON {source.Table} BEGIN
                    {save}
                END;
                CREATE TRIGGER IF NOT EXISTS TR_Search_{source.Table}_Update AFTER UPDATE OF {source.Columns} ON {source.Table} BEGIN
                    {save}
                    {remove}
                END;
                CREATE TRIGGER IF NOT EXISTS TR_Search_{source.Table}_Delete AFTER DELETE ON {source.Table} BEGIN
                    DELETE FROM SearchDocuments WHERE Kind = '{source.Kind}' AND EntityId = OLD.Id;
                END;
                {Save($"SELECT '{source.Kind}', r.Id, {text} FROM {source.Table} r WHERE {condition} ORDER BY r.rowid")}
                """);
        }

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (37, 'GlobalSearch', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
