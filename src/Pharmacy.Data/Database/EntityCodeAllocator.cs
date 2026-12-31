using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

/// <summary>
/// Transaction-bound allocator for permanent human-readable IDs (M-00001, C-00001, etc.).
/// Must always be called inside the write transaction that creates the target record, after any idempotency check.
/// </summary>
public static class EntityCodeAllocator
{
    public static string NextMedicine(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "Medicines", "Code", HumanIdRules.MedicinePrefix, HumanIdRules.MedicineSequence);

    public static string NextCustomer(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "Customers", "Code", HumanIdRules.CustomerPrefix, HumanIdRules.CustomerSequence);

    public static string NextSupplier(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "Suppliers", "Code", HumanIdRules.SupplierPrefix, HumanIdRules.SupplierSequence);

    public static string NextEmployee(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "Users", "Code", HumanIdRules.EmployeePrefix, HumanIdRules.EmployeeSequence);

    public static string NextFinancialAccount(SqliteConnection conn, SqliteTransaction tx, bool isSystem = false) =>
        Allocate(
            conn,
            tx,
            "FinancialAccounts",
            "Code",
            HumanIdRules.FinancialAccountPrefix,
            HumanIdRules.FinancialAccountSequence,
            forcePrimaryDevice: isSystem);

    public static string NextCustomerPayment(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "SalePayments", "PaymentNumber", HumanIdRules.CustomerPaymentPrefix, HumanIdRules.CustomerPaymentSequence);

    public static string NextSupplierPayment(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "PurchasePayments", "PaymentNumber", HumanIdRules.SupplierPaymentPrefix, HumanIdRules.SupplierPaymentSequence);

    public static string NextInventoryCount(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "InventoryCountSessions", "SessionNumber", HumanIdRules.InventoryCountPrefix, HumanIdRules.InventoryCountSequence);

    public static string NextCashReconciliation(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "CashReconciliations", "ReconciliationNumber", HumanIdRules.CashReconciliationPrefix, HumanIdRules.CashReconciliationSequence);

    public static string NextManualStockAdjustment(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "StockMovements", "AdjustmentNumber", HumanIdRules.ManualStockAdjustmentPrefix, HumanIdRules.ManualStockAdjustmentSequence);

    public static string NextSupplierCreditReceipt(SqliteConnection conn, SqliteTransaction tx) =>
        Allocate(conn, tx, "SupplierCreditMovements", "ReceiptNumber", HumanIdRules.SupplierCreditReceiptPrefix, HumanIdRules.SupplierCreditReceiptSequence);

    public static string Allocate(
        SqliteConnection conn,
        SqliteTransaction tx,
        string table,
        string column,
        string prefix,
        string sequenceName,
        bool forcePrimaryDevice = false)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tx);

        var deviceCode = forcePrimaryDevice
            ? HumanIdRules.PrimaryDeviceCode
            : ReadDeviceCode(conn, tx);

        while (true)
        {
            var seq = SqliteUnitOfWork.NextSequence(conn, tx, sequenceName);
            var candidate = HumanIdRules.Format(prefix, seq, deviceCode);
            if (!Exists(conn, tx, table, column, candidate))
                return candidate;
        }
    }

    internal static string ReadDeviceCode(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT DeviceCode FROM SyncState WHERE Id = 1 LIMIT 1;";
        var raw = cmd.ExecuteScalar()?.ToString();
        return string.IsNullOrWhiteSpace(raw) ? HumanIdRules.PrimaryDeviceCode : raw.Trim();
    }

    private static bool Exists(
        SqliteConnection conn,
        SqliteTransaction tx,
        string table,
        string column,
        string code)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT 1 FROM {table} WHERE {column} = @Code LIMIT 1;";
        cmd.Parameters.AddWithValue("@Code", code);
        return cmd.ExecuteScalar() is not null;
    }
}
