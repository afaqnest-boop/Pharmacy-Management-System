using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;

namespace Pharmacy.Data.Accounting;

/// <summary>
/// Loads Arabic financial-account names with the document query (JOIN) or a single lookup after posting.
/// Does not invent an account for historical rows whose FinancialAccountId is null.
/// </summary>
internal static class FinancialAccountLabelLookup
{
    public static (string? NameAr, bool IsActive, string? Code) Load(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string? financialAccountId)
    {
        if (string.IsNullOrWhiteSpace(financialAccountId))
            return (null, true, null);

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT NameAr, IsActive, Code FROM FinancialAccounts WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", financialAccountId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return (null, true, null);
        return (
            reader.GetString(0),
            reader.GetInt64(1) != 0,
            reader.FieldCount > 2 && !reader.IsDBNull(2) ? reader.GetString(2) : null);
    }

    public static void Apply(SqliteConnection conn, SqliteTransaction? tx, SalePayment payment)
    {
        var (name, active, code) = Load(conn, tx, payment.FinancialAccountId);
        payment.FinancialAccountNameAr = name;
        payment.FinancialAccountIsActive = active;
        payment.FinancialAccountCode = code;
    }

    public static void Apply(SqliteConnection conn, SqliteTransaction? tx, PurchasePayment payment)
    {
        var (name, active, code) = Load(conn, tx, payment.FinancialAccountId);
        payment.FinancialAccountNameAr = name;
        payment.FinancialAccountIsActive = active;
        payment.FinancialAccountCode = code;
    }

    public static void Apply(SqliteConnection conn, SqliteTransaction? tx, SaleReturnRecord record)
    {
        var (name, active, code) = Load(conn, tx, record.FinancialAccountId);
        record.FinancialAccountNameAr = name;
        record.FinancialAccountIsActive = active;
        record.FinancialAccountCode = code;
    }

    public static void Apply(SqliteConnection conn, SqliteTransaction? tx, QuickSaleReturnRecord record)
    {
        var (name, active, code) = Load(conn, tx, record.FinancialAccountId);
        record.FinancialAccountNameAr = name;
        record.FinancialAccountIsActive = active;
        record.FinancialAccountCode = code;
    }

    public static void Apply(SqliteConnection conn, SqliteTransaction? tx, PurchaseReturnRecord record)
    {
        var (name, active, code) = Load(conn, tx, record.FinancialAccountId);
        record.FinancialAccountNameAr = name;
        record.FinancialAccountIsActive = active;
        record.FinancialAccountCode = code;
    }

    public static void Apply(SqliteConnection conn, SqliteTransaction? tx, CashVoucher voucher)
    {
        var (name, active, code) = Load(conn, tx, voucher.FinancialAccountId);
        voucher.FinancialAccountNameAr = name;
        voucher.FinancialAccountIsActive = active;
        voucher.FinancialAccountCode = code;
    }

    public static void AttachToSale(SqliteConnection conn, SqliteTransaction? tx, Sale sale)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT p.PaymentMethod, p.FinancialAccountId, fa.NameAr, fa.IsActive, fa.Code,
                   p.CurrencyCode, p.ForeignMinor, p.ExchangeRate
            FROM SalePaymentAllocations a
            INNER JOIN SalePayments p ON p.Id = a.PaymentId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE a.SaleId = @SaleId
            ORDER BY p.PaidAtUtc, p.Id;
            """;
        cmd.Parameters.AddWithValue("@SaleId", sale.Id);
        ApplyJoinedPayments(cmd, sale.PaidAmountMinor, (method, id, name, active, code) =>
        {
            if (!string.IsNullOrWhiteSpace(method))
                sale.PaymentMethod = method;
            sale.FinancialAccountId = id;
            sale.FinancialAccountNameAr = name;
            sale.FinancialAccountIsActive = active;
            sale.FinancialAccountCode = code;
        });
        sale.ForeignPaidText = ReadForeignPaid(cmd);
    }

    private static string? ReadForeignPaid(SqliteCommand cmd)
    {
        var received = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(5) && !reader.IsDBNull(6))
                received.Add($"{Money.FormatPlain(reader.GetInt64(6), reader.GetString(5))} (سعر الصرف {reader.GetString(7)})");
        }
        return received.Count == 0 ? null : string.Join("، ", received);
    }

    public static void AttachToPurchase(SqliteConnection conn, SqliteTransaction? tx, Purchase purchase)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT p.PaymentMethod, p.FinancialAccountId, fa.NameAr, fa.IsActive, fa.Code
            FROM PurchasePaymentAllocations a
            INNER JOIN PurchasePayments p ON p.Id = a.PaymentId
            LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
            WHERE a.PurchaseId = @PurchaseId
            ORDER BY p.PaidAtUtc, p.Id;
            """;
        cmd.Parameters.AddWithValue("@PurchaseId", purchase.Id);
        ApplyJoinedPayments(cmd, purchase.PaidAmountMinor, (method, id, name, active, code) =>
        {
            purchase.PaymentMethod = method;
            purchase.FinancialAccountId = id;
            purchase.FinancialAccountNameAr = name;
            purchase.FinancialAccountIsActive = active;
            purchase.FinancialAccountCode = code;
        });
    }

    public static string? ReadName(SqliteDataReader reader, int index) =>
        reader.FieldCount > index && !reader.IsDBNull(index) ? reader.GetString(index) : null;

    public static bool ReadIsActive(SqliteDataReader reader, int index) =>
        reader.FieldCount <= index || reader.IsDBNull(index) || reader.GetInt64(index) != 0;

    public static string? ReadCode(SqliteDataReader reader, int index) =>
        reader.FieldCount > index && !reader.IsDBNull(index) ? reader.GetString(index) : null;

    private static void ApplyJoinedPayments(
        SqliteCommand cmd,
        long paidMinor,
        Action<string?, string?, string?, bool, string?> assign)
    {
        if (paidMinor <= 0)
        {
            assign(null, null, null, true, null);
            return;
        }

        string? method = null;
        string? accountId = null;
        var names = new List<string>();
        var codes = new List<string>();
        var allActive = true;
        var anyStored = false;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            method ??= reader.IsDBNull(0) ? null : reader.GetString(0);
            if (!reader.IsDBNull(0) && reader.GetString(0) == PaymentMethods.SupplierCredit)
            {
                if (!names.Contains(SupplierCreditRules.AccountLabel, StringComparer.Ordinal))
                    names.Add(SupplierCreditRules.AccountLabel);
                continue;
            }
            var id = reader.IsDBNull(1) ? null : reader.GetString(1);
            var name = reader.IsDBNull(2) ? null : reader.GetString(2);
            var active = reader.IsDBNull(3) || reader.GetInt64(3) != 0;
            var code = reader.FieldCount > 4 && !reader.IsDBNull(4) ? reader.GetString(4) : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                continue;
            anyStored = true;
            accountId ??= id;
            var label = active ? name.Trim() : name.Trim() + FinancialAccountDisplay.InactiveSuffixAr;
            if (!names.Contains(label, StringComparer.Ordinal))
                names.Add(label);
            if (!string.IsNullOrWhiteSpace(code) && !codes.Contains(code.Trim(), StringComparer.OrdinalIgnoreCase))
                codes.Add(code.Trim());
            if (!active)
                allActive = false;
        }

        assign(
            method,
            anyStored ? accountId : null,
            names.Count == 0 ? null : string.Join("، ", names),
            allActive,
            codes.Count == 0 ? null : string.Join("، ", codes));
    }
}
