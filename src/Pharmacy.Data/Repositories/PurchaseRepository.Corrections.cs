using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Security;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

public sealed partial class PurchaseRepository
{
    public const string CorrectionRequestRequiredMessage = "معرف طلب التصحيح مطلوب.";

    /// <summary>
    /// Returns <paramref name="returnLines"/> from the original invoice and receives the corrected copy. Both are posted or neither is.
    /// </summary>
    public Purchase CorrectPurchase(
        string purchaseId, IReadOnlyList<PurchaseReturnQuantityRequest> returnLines, PurchaseCreateRequest corrected)
    {
        ArgumentNullException.ThrowIfNull(corrected);
        if (string.IsNullOrWhiteSpace(corrected.ClientRequestId))
            throw new ArgumentException(CorrectionRequestRequiredMessage);
        var receive = PrepareReceive(corrected);

        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, corrected.RecordedByUserId, PharmacyOperation.PurchaseReceive);
            UserAccess.Require(conn, tx, corrected.RecordedByUserId, PharmacyOperation.PurchaseReturn);
            if (TryGetByClientRequestId(conn, tx, corrected.ClientRequestId.Trim()) is { } existing)
                return existing;

            var workspace = LoadReturnWorkspace(conn, tx, purchaseId)
                ?? throw new InvalidOperationException(ReturnPurchaseNotFoundMessage);
            if (workspace.Purchase.IsCancelled)
                throw new InvalidOperationException(PurchaseCorrectionRules.AlreadyCancelledMessage);
            ReverseLines(conn, tx, workspace, returnLines, corrected.RecordedByUserId,
                PurchaseCorrectionRules.CorrectionReason(workspace.Purchase.InvoiceNumber),
                $"purchase-correct:{corrected.ClientRequestId.Trim()}");
            return receive(conn, tx);
        });
    }

    /// <summary>Reverses the whole invoice with one supplier return. The invoice itself stays in the log, marked as cancelled.</summary>
    public PurchaseReturnRecord CancelPurchase(string purchaseId, string reason, string actingUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException(ReturnReasonRequiredMessage);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, actingUserId, PharmacyOperation.PurchaseReturn);
            var workspace = LoadReturnWorkspace(conn, tx, purchaseId)
                ?? throw new InvalidOperationException(ReturnPurchaseNotFoundMessage);
            return ReverseLines(conn, tx, workspace, PurchaseCorrectionRules.CancellationLines(workspace), actingUserId,
                "إلغاء الفاتورة: " + reason.Trim(), PurchaseCorrectionRules.CancellationRequestId(workspace.Purchase.Id));
        });
    }

    /// <summary>Throws when the paid part cannot go back to the account it came from, before the user edits anything.</summary>
    public void EnsureReversible(PurchaseReturnWorkspace workspace, IReadOnlyList<PurchaseReturnQuantityRequest> lines)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        RefundTarget(conn, tx, workspace, lines);
        tx.Commit();
    }

    private PurchaseReturnRecord ReverseLines(
        SqliteConnection conn,
        SqliteTransaction tx,
        PurchaseReturnWorkspace workspace,
        IReadOnlyList<PurchaseReturnQuantityRequest> lines,
        string actingUserId,
        string reason,
        string clientRequestId)
    {
        var refund = RefundTarget(conn, tx, workspace, lines);
        return PrepareReturn(new PurchaseReturnRequest
        {
            PurchaseId = workspace.Purchase.Id,
            ActingUserId = actingUserId,
            ClientRequestId = clientRequestId,
            Reason = reason,
            RefundMethod = refund.Method,
            FinancialAccountId = refund.AccountId,
            RefundForeignMinor = refund.ForeignMinor,
            Lines = [.. lines]
        })(conn, tx);
    }

    /// <summary>The money goes back to the account that paid the invoice.</summary>
    private static (string? Method, string? AccountId, long? ForeignMinor) RefundTarget(
        SqliteConnection conn, SqliteTransaction tx, PurchaseReturnWorkspace workspace, IReadOnlyList<PurchaseReturnQuantityRequest> lines)
    {
        var purchase = workspace.Purchase;
        if (string.IsNullOrWhiteSpace(purchase.SupplierId))
            throw new InvalidOperationException(ReturnNoSupplierMessage);
        var refund = PurchaseCorrectionRules.Calculate(workspace, lines).RefundMinor;
        if (refund <= 0)
            return (null, null, null);

        var sources = new List<(string Method, string? AccountId, bool IsActive, string? Currency)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT DISTINCT p.PaymentMethod, p.FinancialAccountId, COALESCE(fa.IsActive, 1), fa.CurrencyCode
                FROM PurchasePaymentAllocations a
                INNER JOIN PurchasePayments p ON p.Id = a.PaymentId
                LEFT JOIN FinancialAccounts fa ON fa.Id = p.FinancialAccountId
                WHERE a.PurchaseId = @PurchaseId;
                """;
            cmd.Parameters.AddWithValue("@PurchaseId", purchase.Id);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                sources.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt64(2) != 0, r.IsDBNull(3) ? null : r.GetString(3)));
        }

        if (sources.Select(s => s.AccountId).Distinct().Count() > 1)
            throw new InvalidOperationException(PurchaseCorrectionRules.SeveralAccountsMessage);
        if (sources.Count == 0)
            return (PaymentMethods.Cash, null, null);
        var source = sources[0];
        if (!source.IsActive)
            throw new InvalidOperationException(PurchaseCorrectionRules.InactiveAccountMessage);
        if (!ExchangeRules.SameCurrency(source.Currency, purchase.CurrencyCode))
            throw new InvalidOperationException(PurchaseCorrectionRules.OtherCurrencyMessage);
        return (source.Method, source.AccountId,
            purchase.IsForeign ? ExchangeRules.ForeignShare(purchase.PaidAmountMinor, purchase.ForeignPaidMinor, refund) : null);
    }

    /// <summary>Every invoice dated within the local days given, newest first.</summary>
    public List<Purchase> GetForPeriod(DateTime localFrom, DateTime localTo, string? search = null)
    {
        var from = DateTime.SpecifyKind(localFrom.Date, DateTimeKind.Local);
        var to = DateTime.SpecifyKind(localTo.Date, DateTimeKind.Local);
        if (to < from)
            (from, to) = (to, from);
        return List(-1, search, (UtcClock.ToIso(from.ToUniversalTime()), UtcClock.ToIso(to.AddDays(1).ToUniversalTime())));
    }
}
