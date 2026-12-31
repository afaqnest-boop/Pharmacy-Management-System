using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Security;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Security;

namespace Pharmacy.Data.Repositories;

/// <summary>Credit a supplier holds for the pharmacy: added by returns, used by payments, or handed over as money.</summary>
public sealed partial class PurchaseRepository
{
    /// <summary>The supplier hands over all or part of the credit; the money enters the chosen account.</summary>
    public SupplierCreditMovement ReceiveSupplierCredit(SupplierCreditReceiptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _uow.ExecuteImmediate((conn, tx) =>
        {
            UserAccess.Require(conn, tx, request.RecordedByUserId, PharmacyOperation.SupplierWrite);
            return PostCreditReceipt(conn, tx, request);
        });
    }

    public List<SupplierCreditMovement> GetSupplierCreditMovements(string supplierId)
    {
        using var conn = _factory.OpenConnection();
        return SupplierCreditLedger.Movements(conn, null, supplierId);
    }

    /// <summary>Posts the receipt in the caller's transaction, once per client request.</summary>
    private static SupplierCreditMovement PostCreditReceipt(SqliteConnection conn, SqliteTransaction tx, SupplierCreditReceiptRequest request)
    {
        var clientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId) ? null : request.ClientRequestId.Trim();
        if (clientRequestId is not null && SupplierCreditLedger.FindByRequest(conn, tx, clientRequestId) is { } existing)
            return SupplierCreditLedger.Movements(conn, tx, id: existing).Single();

        var baseSymbol = LedgerWriter.CurrencySymbol(conn, tx);
        var currency = ExchangeRules.ForeignOrNull(request.CurrencyCode, baseSymbol);
        var released = SupplierCreditLedger.Release(conn, tx, request.SupplierId, currency, request.AmountMinor);
        var account = FinancialAccountPaymentResolver.Resolve(
            conn, tx, request.PaymentMethod, request.FinancialAccountId, Math.Max(1, request.ReceivedMinor ?? released),
            outgoing: false, allowForeign: true);

        var sameCurrency = ExchangeRules.SameCurrency(account.CurrencyCode, currency);
        if (sameCurrency ? request.ReceivedMinor is { } same && same != request.AmountMinor : request.ReceivedMinor is not > 0)
            throw new ArgumentException(SupplierCreditRules.ReceivedAmountMessage);
        var received = sameCurrency ? request.AmountMinor : request.ReceivedMinor!.Value;
        // Money in a foreign account takes over the book value of the credit; base money is worth exactly itself.
        var receivedBase = account.CurrencyCode is null ? received : released;
        if (!sameCurrency && account.CurrencyCode is null)
            ForeignLedger.RememberRate(conn, tx, currency!, ExchangeRules.ValidateRate((decimal)received / request.AmountMinor));
        else if (!sameCurrency && currency is null)
            ForeignLedger.RememberRate(conn, tx, account.CurrencyCode!, ExchangeRules.ValidateRate((decimal)released / received));

        var movement = new SupplierCreditMovement
        {
            SupplierId = request.SupplierId,
            Kind = SupplierCreditKinds.Receipt,
            ReceiptNumber = EntityCodeAllocator.NextSupplierCreditReceipt(conn, tx),
            CurrencyCode = currency,
            AmountMinor = -released,
            ForeignMinor = currency is null ? null : -request.AmountMinor,
            PaymentMethod = account.PaymentMethod,
            FinancialAccountId = account.FinancialAccountId,
            ReceivedCurrencyCode = account.CurrencyCode,
            ReceivedMinor = received,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            ClientRequestId = clientRequestId,
            RecordedByUserId = request.RecordedByUserId,
            OccurredAtUtc = UtcClock.NowIso()
        };
        SupplierCreditLedger.Insert(conn, tx, movement);
        AccountingPoster.PostSupplierCreditReceipt(conn, tx, movement, receivedBase, account.AccountCode);
        SqliteUnitOfWork.EnqueueOutbox(conn, tx, SyncAggregateTypes.SupplierCreditReceipt, movement.Id, SyncOperations.Append, movement);
        UserActivityRepository.Insert(conn, tx, request.RecordedByUserId, UserActivityActions.SupplierCreditReceived,
            $"{movement.ReceiptNumber}: {Money.FormatPlain(request.AmountMinor, currency ?? baseSymbol)}");
        return movement;
    }

    private static void AddReturnCredit(SqliteConnection conn, SqliteTransaction tx, PurchaseReturnRecord record, Purchase purchase) =>
        SupplierCreditLedger.Insert(conn, tx, new SupplierCreditMovement
        {
            SupplierId = purchase.SupplierId!,
            Kind = SupplierCreditKinds.Return,
            ReferenceId = record.Id,
            CurrencyCode = purchase.CurrencyCode,
            AmountMinor = record.RefundMinor,
            ForeignMinor = record.RefundForeignMinor,
            Notes = record.ReturnNumber,
            RecordedByUserId = record.RecordedByUserId,
            OccurredAtUtc = record.ReturnDateUtc
        });

    /// <summary>Takes a new invoice's share of the credit as an ordinary payment of that invoice.</summary>
    private static void PayFromCredit(SqliteConnection conn, SqliteTransaction tx, Purchase purchase, long creditMinor)
    {
        PostSupplierPayment(conn, tx, new SupplierPaymentRequest
        {
            SupplierId = purchase.SupplierId!,
            AmountMinor = creditMinor,
            DebtCurrencyCode = purchase.CurrencyCode,
            PaymentMethod = PaymentMethods.SupplierCredit,
            RecordedByUserId = purchase.RecordedByUserId,
            Notes = $"خصم من رصيدي عند المورد — فاتورة {purchase.InvoiceNumber}",
            ClientRequestId = SupplierCreditRules.PaymentRequestId(purchase.Id),
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = purchase.Id, AmountMinor = creditMinor }]
        }, purchase.PurchaseDateUtc);
        var saved = TryLoadPurchaseHeader(conn, tx, purchase.Id)!;
        purchase.PaidAmountMinor = saved.PaidAmountMinor;
        purchase.ForeignPaidMinor = saved.ForeignPaidMinor;
        purchase.PaymentStatus = saved.PaymentStatus;
    }

    /// <summary>What was paid on the invoice from the credit and did not return to it yet, in the invoice currency.</summary>
    private static long LoadCreditPaid(SqliteConnection conn, SqliteTransaction tx, string purchaseId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT (SELECT COALESCE(SUM(COALESCE(a.ForeignMinor, a.AmountMinor)), 0)
                    FROM PurchasePaymentAllocations a INNER JOIN PurchasePayments p ON p.Id = a.PaymentId
                    WHERE a.PurchaseId = @Id AND p.PaymentMethod = '{PaymentMethods.SupplierCredit}')
                 - (SELECT COALESCE(SUM(COALESCE(RefundForeignMinor, RefundMinor)), 0)
                    FROM PurchaseReturns WHERE PurchaseId = @Id AND SupplierCreditMinor > 0);
            """;
        cmd.Parameters.AddWithValue("@Id", purchaseId);
        return Math.Max(0, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    /// <summary>What cancelling would do with the money, including why it may be unable to return to an account.</summary>
    public PurchaseCancellationPreview PreviewCancellation(PurchaseReturnWorkspace workspace)
    {
        var lines = PurchaseCorrectionRules.CancellationLines(workspace);
        var calculation = PurchaseCorrectionRules.Calculate(workspace, lines);
        var native = PurchaseCorrectionRules.NativeRefund(workspace.Purchase, calculation.RefundMinor);
        string? problem = null;
        try
        {
            EnsureReversible(workspace, lines);
        }
        catch (InvalidOperationException ex) when (calculation.RefundMinor > 0 && !string.IsNullOrWhiteSpace(workspace.Purchase.SupplierId))
        {
            problem = ex.Message;
        }
        return new PurchaseCancellationPreview(
            calculation, native, PurchaseCorrectionRules.CreditPart(workspace, native), workspace.Purchase.FinancialAccountNameAr, problem);
    }
}
