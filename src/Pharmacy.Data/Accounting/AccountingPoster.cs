using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;

namespace Pharmacy.Data.Accounting;

/// <summary>Builds and posts journal entries for operational documents inside the same transaction.</summary>
public static class AccountingPoster
{
    /// <summary>Reference of the stock added to a batch while settling a sale shortage.</summary>
    public const string ShortageCorrectionReference = "ShortageCorrection";

    public static string? FaultForTests
    {
        get => PostingFault.Value;
        set => PostingFault.Value = value;
    }

    // Scoped to the calling flow, like the return faults, so one test cannot break the sales of tests running beside it.
    private static readonly AsyncLocal<string?> PostingFault = new();

    public static void PostSale(SqliteConnection conn, SqliteTransaction tx, Sale sale)
    {
        ThrowIfFault("sale");
        long cogs = 0;
        foreach (var item in sale.Items)
            cogs = JournalValidator.Add(cogs, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.Sale,
            SourceId = sale.Id,
            Description = "فاتورة بيع " + sale.InvoiceNumber,
            ResponsibleUserId = sale.CashierUserId,
            EntryDateUtc = sale.SaleDateUtc,
            Lines = PostingRules.Sale(sale.SubtotalMinor, sale.DiscountMinor, sale.NetTotalMinor, cogs, sale.CustomerId)
        });
    }

    public static void PostCustomerOpeningDebt(
        SqliteConnection conn,
        SqliteTransaction tx,
        CustomerOpeningDebt debt,
        string responsibleUserId)
    {
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.CustomerOpeningDebt,
            SourceId = debt.Id,
            SourcePurpose = JournalPurposes.Post,
            Description = "دين افتتاحي للعميل",
            ResponsibleUserId = responsibleUserId,
            ClientRequestId = string.IsNullOrWhiteSpace(debt.ClientRequestId) ? null : "opening-debt:" + debt.ClientRequestId.Trim(),
            Lines = PostingRules.CustomerOpeningDebt(debt.AmountMinor, debt.CustomerId)
        });
    }

    public static void PostSupplierOpeningBalance(
        SqliteConnection conn,
        SqliteTransaction tx,
        SupplierOpeningBalance opening,
        string responsibleUserId)
    {
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SupplierOpeningBalance,
            SourceId = opening.Id,
            SourcePurpose = JournalPurposes.Post,
            Description = "رصيد افتتاحي للمورد",
            ResponsibleUserId = responsibleUserId,
            Lines = PostingRules.SupplierOpeningBalance(opening.AmountMinor, opening.SupplierId)
        });
    }

    public static void PostSalePayment(SqliteConnection conn, SqliteTransaction tx, SalePayment payment)
    {
        var fallbackLabel = string.IsNullOrWhiteSpace(payment.PaymentNumber) ? payment.Id : payment.PaymentNumber;
        var moneyCode = FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, payment.PaymentMethod, payment.FinancialAccountId, payment.LedgerAccountCode);
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SalePayment,
            SourceId = payment.Id,
            Description = "تحصيل " + (payment.Notes ?? fallbackLabel),
            ResponsibleUserId = payment.RecordedByUserId,
            EntryDateUtc = payment.PaidAtUtc,
            Lines = payment.ForeignMinor is { } foreign
                ? PostingRules.ForeignSalePayment(
                    payment.AmountMinor, payment.ChangeMinor, foreign, payment.PaymentMethod, payment.CustomerId, moneyCode, payment.ChangeAccountCode)
                : PostingRules.SalePayment(payment.AmountMinor, payment.PaymentMethod, payment.CustomerId, moneyCode)
        });
    }

    public static void PostSaleVoid(
        SqliteConnection conn,
        SqliteTransaction tx,
        string saleId,
        string invoiceNumber,
        string? customerId,
        long netMinor,
        long cogsMinor,
        string userId,
        string occurredAtUtc,
        long costRoundingMinor = 0)
    {
        var originalId = LedgerWriter.FindEntryId(conn, tx, JournalSourceTypes.Sale, saleId, JournalPurposes.Post);
        List<JournalLineDraft> lines;
        string? reverses = null;
        if (originalId is not null)
        {
            lines = PostingRules.Reverse(LedgerWriter.LoadLines(conn, tx, originalId));
            reverses = originalId;
        }
        else
        {
            lines = PostingRules.PreCutoverVoid(netMinor, cogsMinor, customerId);
        }

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SaleVoid,
            SourceId = saleId,
            SourcePurpose = originalId is null ? JournalPurposes.Post : JournalPurposes.Reverse,
            Description = "إلغاء فاتورة " + invoiceNumber,
            ResponsibleUserId = userId,
            EntryDateUtc = occurredAtUtc,
            ReversesEntryId = reverses,
            Lines = WithCostRounding(lines, costRoundingMinor)
        });
    }

    /// <summary>Restocked units averaged into a batch: what the cost per حبة cannot carry leaves the stock value.</summary>
    private static List<JournalLineDraft> WithCostRounding(List<JournalLineDraft> lines, long costRoundingMinor) =>
        costRoundingMinor == 0 ? lines : [.. lines, .. PostingRules.ShortageCostDifference(costRoundingMinor)];

    public static void PostSaleReturn(
        SqliteConnection conn, SqliteTransaction tx, SaleReturnRecord record, string? customerId, long costRoundingMinor = 0)
    {
        long cogsReversed = 0;
        foreach (var item in record.Items)
        {
            if (item.Disposition == SaleReturnDispositions.Resellable)
                cogsReversed = JournalValidator.Add(cogsReversed, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));
        }

        var moneyCode = record.RefundMinor > 0
            ? FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, record.RefundMethod ?? PaymentMethods.Other, record.FinancialAccountId, record.LedgerAccountCode)
            : null;
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SaleReturn,
            SourceId = record.Id,
            Description = "مرتجع بيع " + record.ReturnNumber,
            ResponsibleUserId = record.RecordedByUserId,
            EntryDateUtc = record.ReturnDateUtc,
            Lines = WithCostRounding(WithRefund(PostingRules.SaleReturn(
                record.MerchandiseValueMinor,
                record.DebtCancelledMinor,
                record.RefundMinor,
                record.RefundMethod,
                cogsReversed,
                customerId,
                moneyCode), moneyCode, record.RefundForeignMinor), costRoundingMinor)
        });
    }

    public static void PostQuickSaleReturn(
        SqliteConnection conn,
        SqliteTransaction tx,
        QuickSaleReturnRecord record,
        long costRoundingMinor = 0)
    {
        long cogsReversed = 0;
        foreach (var item in record.Items)
        {
            if (item.Disposition == SaleReturnDispositions.Resellable)
                cogsReversed = JournalValidator.Add(cogsReversed, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));
        }

        var moneyCode = record.RefundMinor > 0
            ? FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, record.RefundMethod ?? PaymentMethods.Other, record.FinancialAccountId, record.LedgerAccountCode)
            : null;
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.QuickSaleReturn,
            SourceId = record.Id,
            Description = "مرتجع سريع " + record.ReturnNumber,
            ResponsibleUserId = record.RecordedByUserId,
            EntryDateUtc = record.ReturnDateUtc,
            Lines = WithCostRounding(WithRefund(PostingRules.QuickSaleReturn(
                record.MerchandiseValueMinor,
                record.DebtCancelledMinor,
                record.RefundMinor,
                record.RefundMethod,
                cogsReversed,
                record.CustomerId,
                moneyCode), moneyCode, record.RefundForeignMinor), costRoundingMinor)
        });
    }

    public static void PostPurchase(SqliteConnection conn, SqliteTransaction tx, Purchase purchase, long costRoundingMinor = 0)
    {
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.Purchase,
            SourceId = purchase.Id,
            Description = "فاتورة مشتريات " + purchase.InvoiceNumber,
            ResponsibleUserId = purchase.RecordedByUserId,
            EntryDateUtc = purchase.PurchaseDateUtc,
            Lines = PostingRules.Purchase(purchase.TotalCostMinor, purchase.SupplierId, costRoundingMinor)
        });
    }

    public static void PostPurchasePayment(SqliteConnection conn, SqliteTransaction tx, PurchasePayment payment)
    {
        var fallbackLabel = string.IsNullOrWhiteSpace(payment.PaymentNumber) ? payment.Id : payment.PaymentNumber;
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.PurchasePayment,
            SourceId = payment.Id,
            Description = "سداد مورد " + (payment.Notes ?? fallbackLabel),
            ResponsibleUserId = payment.RecordedByUserId,
            EntryDateUtc = payment.PaidAtUtc,
            Lines = PurchasePaymentLines(payment,
                FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, payment.PaymentMethod, payment.FinancialAccountId, payment.LedgerAccountCode))
        });
    }

    /// <summary>Money a supplier hands over from the credit held for the pharmacy.</summary>
    public static void PostSupplierCreditReceipt(
        SqliteConnection conn, SqliteTransaction tx, SupplierCreditMovement receipt, long receivedBaseMinor, string moneyCode)
    {
        var lines = PostingRules.SupplierCreditReceipt(
            -receipt.AmountMinor, receivedBaseMinor, receipt.PaymentMethod ?? PaymentMethods.Cash, receipt.SupplierId, moneyCode);
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SupplierCreditReceipt,
            SourceId = receipt.Id,
            Description = "استلام رصيد من مورد " + receipt.ReceiptNumber,
            ResponsibleUserId = receipt.RecordedByUserId,
            EntryDateUtc = receipt.OccurredAtUtc,
            Lines = receipt.ReceivedCurrencyCode is null ? lines : PostingRules.WithForeign(lines, moneyCode, receipt.ReceivedMinor!.Value)
        });
    }

    private static List<JournalLineDraft> PurchasePaymentLines(PurchasePayment payment, string moneyCode)
    {
        if (payment.PaymentMethod == PaymentMethods.SupplierCredit)
            return PostingRules.SupplierCreditPayment(payment.AmountMinor, payment.PaidBaseMinor ?? payment.AmountMinor, payment.SupplierId!);
        // A foreign account leaves at its own cost, which the ledger works out when it posts the line.
        if (payment.PaidCurrencyCode is not null)
            return PostingRules.WithForeign(
                PostingRules.PurchasePayment(payment.AmountMinor, payment.PaymentMethod, payment.SupplierId, moneyCode), moneyCode, payment.PaidMinor!.Value);
        if (payment.DebtCurrencyCode is null)
            return PostingRules.PurchasePayment(payment.AmountMinor, payment.PaymentMethod, payment.SupplierId, moneyCode);
        return PostingRules.SettleForeignDebt(
            payment.AmountMinor, payment.PaidBaseMinor ?? payment.AmountMinor, payment.PaymentMethod, payment.SupplierId, moneyCode);
    }

    /// <summary>Puts the foreign refund amount on the money line; the ledger books any exchange difference.</summary>
    private static List<JournalLineDraft> WithRefund(List<JournalLineDraft> lines, string? moneyCode, long? foreignMinor) =>
        moneyCode is null || foreignMinor is not { } amount ? lines : PostingRules.WithForeign(lines, moneyCode, amount);

    public static void PostPurchaseReturn(SqliteConnection conn, SqliteTransaction tx, PurchaseReturnRecord record, string? supplierId)
    {
        long stockCost = 0;
        foreach (var item in record.Items)
            stockCost = JournalValidator.Add(stockCost, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));

        var moneyCode = record.RefundMinor > 0 && record.RefundMethod != PaymentMethods.SupplierCredit
            ? FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, record.RefundMethod ?? PaymentMethods.Other, record.FinancialAccountId, record.LedgerAccountCode)
            : null;
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.PurchaseReturn,
            SourceId = record.Id,
            Description = "مرتجع مشتريات " + record.ReturnNumber,
            ResponsibleUserId = record.RecordedByUserId,
            EntryDateUtc = record.ReturnDateUtc,
            Lines = WithRefund(PostingRules.PurchaseReturn(
                record.MerchandiseValueMinor,
                record.DebtCancelledMinor,
                record.RefundMinor,
                record.RefundMethod,
                stockCost,
                supplierId,
                moneyCode), moneyCode, record.RefundForeignMinor)
        });
    }

    public static void PostStockMovement(SqliteConnection conn, SqliteTransaction tx, StockMovement movement, string userId)
    {
        if (movement.ReferenceType is "Sale" or "SaleVoid" or "SaleReturn" or "QuickSaleReturn" or "Purchase" or "PurchaseReturn")
            return;

        var writeOff = StockWriteOffRules.IsWriteOff(movement.MovementType);
        var kind = writeOff ? $"إتلاف مخزون: {StockWriteOffRules.ReasonLabel(movement.MovementType)}" : movement.MovementType;
        var fallbackDesc = string.IsNullOrWhiteSpace(movement.AdjustmentNumber)
            ? kind
            : $"{kind} ({movement.AdjustmentNumber})";
        var description = movement.Notes is null ? fallbackDesc : writeOff ? $"{fallbackDesc} - {movement.Notes}" : movement.Notes;

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.StockMovement,
            SourceId = movement.Id,
            Description = description,
            ResponsibleUserId = userId,
            EntryDateUtc = movement.OccurredAtUtc,
            Lines = PostingRules.StockChange(movement.QuantityDelta, movement.UnitCostMinor, movement.MovementType)
        });
    }

    /// <summary>The sale was posted with an estimated cost; only the difference is posted when the real batch is known.</summary>
    public static void PostShortageSettlement(
        SqliteConnection conn, SqliteTransaction tx, string settlementId, string invoiceNumber, long costDifferenceMinor, string userId, string occurredAtUtc)
    {
        if (costDifferenceMinor == 0)
            return;
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SaleShortage,
            SourceId = settlementId,
            Description = "فرق تكلفة تسوية نقص الفاتورة " + invoiceNumber,
            ResponsibleUserId = userId,
            EntryDateUtc = occurredAtUtc,
            Lines = PostingRules.ShortageCostDifference(costDifferenceMinor)
        });
    }

    public static void ReverseShortageSettlement(
        SqliteConnection conn, SqliteTransaction tx, string settlementId, string invoiceNumber, string userId, string occurredAtUtc)
    {
        var originalId = LedgerWriter.FindEntryId(conn, tx, JournalSourceTypes.SaleShortage, settlementId, JournalPurposes.Post);
        if (originalId is null)
            return;
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SaleShortage,
            SourceId = settlementId,
            SourcePurpose = JournalPurposes.Reverse,
            Description = "إلغاء فرق تكلفة الفاتورة " + invoiceNumber,
            ResponsibleUserId = userId,
            EntryDateUtc = occurredAtUtc,
            ReversesEntryId = originalId,
            Lines = PostingRules.Reverse(LedgerWriter.LoadLines(conn, tx, originalId))
        });
    }

    private static void ThrowIfFault(string point)
    {
        if (string.Equals(FaultForTests, point, StringComparison.Ordinal))
            throw new InvalidOperationException("تعذر ترحيل القيد المحاسبي. تم التراجع عن العملية.");
    }
}
