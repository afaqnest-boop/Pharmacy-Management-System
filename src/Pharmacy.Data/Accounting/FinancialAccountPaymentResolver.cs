using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Accounting;

/// <summary>Account chosen inside the payment write transaction.</summary>
public sealed class ResolvedPaymentAccount
{
    public string? FinancialAccountId { get; init; }
    public string AccountCode { get; init; } = string.Empty;
    public string PaymentMethod { get; init; } = PaymentMethods.Cash;
    /// <summary>Currency of a foreign account, or null.</summary>
    public string? CurrencyCode { get; init; }
}

/// <summary>
/// Resolves the financial account for a payment or refund on the same connection and
/// transaction that will insert the operational row and post the journal.
/// </summary>
public static class FinancialAccountPaymentResolver
{
    public static ResolvedPaymentAccount Resolve(
        SqliteConnection conn,
        SqliteTransaction tx,
        string paymentMethod,
        string? financialAccountId,
        long amountMinor,
        bool outgoing,
        bool allowForeign = false,
        string? actingUserId = null,
        bool shiftRefund = false)
    {
        var method = string.IsNullOrWhiteSpace(paymentMethod) ? PaymentMethods.Cash : paymentMethod.Trim();
        if (!TablesReady(conn, tx))
        {
            return new ResolvedPaymentAccount
            {
                AccountCode = AccountCodes.ForPaymentMethod(method),
                PaymentMethod = method
            };
        }

        // A cashier on shifts receives and returns cash through own boxes only.
        if (method == PaymentMethods.Cash && CashierCustody.OwnCashAccount(conn, tx, actingUserId, financialAccountId) is { } own)
            financialAccountId = own;
        else
            CashierCustody.RequireUsableBy(conn, tx, financialAccountId, shiftRefund);

        FinancialAccount account;
        if (string.IsNullOrWhiteSpace(financialAccountId))
        {
            var defaultId = FindDefaultId(conn, tx, method)
                ?? throw new InvalidOperationException(FinancialAccountPaymentRules.DefaultMissingMessage);
            account = FinancialAccountRepository.Load(conn, tx, defaultId)
                ?? throw new InvalidOperationException(FinancialAccountPaymentRules.DefaultMissingMessage);
        }
        else
        {
            account = FinancialAccountRepository.Load(conn, tx, financialAccountId.Trim())
                ?? throw new ArgumentException(FinancialAccountPaymentRules.NotFoundMessage);
        }

        var ledger = LoadLedger(conn, tx, account.AccountId);
        FinancialAccountPaymentRules.Validate(
            account,
            ledger.IsActive,
            ledger.IsPostable,
            ledger.Type,
            method,
            amountMinor,
            outgoing,
            LedgerWriter.CurrencySymbol(conn, tx),
            allowForeign,
            cashierBox: CashierCustody.IsBox(conn, tx, account.Id));
        if (account.IsForeign && !LedgerWriter.IsEnabled(conn, tx))
            throw new InvalidOperationException(ExchangeRules.AccountingDisabledMessage);

        return new ResolvedPaymentAccount
        {
            FinancialAccountId = account.Id,
            AccountCode = account.AccountCode,
            PaymentMethod = method,
            CurrencyCode = account.CurrencyCode
        };
    }

    public const string RefundForeignRequiredMessage = "أدخل مبلغ الرد بعملة الحساب المختار.";

    /// <summary>Refunds with no cash movement do not need a financial account.</summary>
    public static ResolvedPaymentAccount? ResolveRefund(
        SqliteConnection conn,
        SqliteTransaction tx,
        string? refundMethod,
        string? financialAccountId,
        long refundMinor,
        bool outgoing,
        long? refundForeignMinor = null,
        string? actingUserId = null,
        bool shiftRefund = false)
    {
        if (refundMinor <= 0)
            return null;
        var method = string.IsNullOrWhiteSpace(refundMethod) ? PaymentMethods.Other : refundMethod.Trim();
        var resolved = Resolve(conn, tx, method, financialAccountId, refundMinor, outgoing, allowForeign: true, actingUserId, shiftRefund);
        if (resolved.CurrencyCode is null && refundForeignMinor is not null)
            throw new ArgumentException("حساب الرد بالعملة الأساسية، ولا يحتاج مبلغاً أجنبياً.");
        if (resolved.CurrencyCode is not null && refundForeignMinor is not > 0)
            throw new ArgumentException(RefundForeignRequiredMessage);
        return resolved;
    }

    public static string MoneyAccountCode(
        SqliteConnection conn,
        SqliteTransaction tx,
        string paymentMethod,
        string? financialAccountId,
        string? ledgerAccountCode)
    {
        if (!string.IsNullOrWhiteSpace(ledgerAccountCode))
            return ledgerAccountCode.Trim();
        if (!string.IsNullOrWhiteSpace(financialAccountId))
        {
            var account = FinancialAccountRepository.Load(conn, tx, financialAccountId.Trim());
            if (account is not null && !string.IsNullOrWhiteSpace(account.AccountCode))
                return account.AccountCode;
        }

        return AccountCodes.ForPaymentMethod(paymentMethod);
    }

    private static bool TablesReady(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name IN ('FinancialAccounts', 'Accounts');
            """;
        return Convert.ToInt32(cmd.ExecuteScalar()) == 2;
    }

    private static string? FindDefaultId(SqliteConnection conn, SqliteTransaction tx, string paymentMethod)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id FROM FinancialAccounts
            WHERE IsActive = 1 AND DefaultPaymentMethod = @Method
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@Method", paymentMethod);
        return cmd.ExecuteScalar()?.ToString();
    }

    private static (bool IsActive, bool IsPostable, string Type) LoadLedger(
        SqliteConnection conn,
        SqliteTransaction tx,
        string accountId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT IsActive, IsPostable, Type FROM Accounts WHERE Id = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", accountId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException(FinancialAccountPaymentRules.LedgerInvalidMessage);
        return (reader.GetInt32(0) == 1, reader.GetInt32(1) == 1, reader.GetString(2));
    }
}
