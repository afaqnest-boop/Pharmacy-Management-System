using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;

namespace Pharmacy.Data.Accounting;

/// <summary>Builds and posts journal entries for operational documents inside the same transaction.</summary>
public static class AccountingPoster
{
    public static string? FaultForTests { get; set; }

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
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SalePayment,
            SourceId = payment.Id,
            Description = "تحصيل " + (payment.Notes ?? fallbackLabel),
            ResponsibleUserId = payment.RecordedByUserId,
            EntryDateUtc = payment.PaidAtUtc,
            Lines = PostingRules.SalePayment(
                payment.AmountMinor,
                payment.PaymentMethod,
                payment.CustomerId,
                FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, payment.PaymentMethod, payment.FinancialAccountId, payment.LedgerAccountCode))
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
        string occurredAtUtc)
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
            Lines = lines
        });
    }

    public static void PostSaleReturn(SqliteConnection conn, SqliteTransaction tx, SaleReturnRecord record, string? customerId)
    {
        long cogsReversed = 0;
        foreach (var item in record.Items)
        {
            if (item.Disposition == SaleReturnDispositions.Resellable)
                cogsReversed = JournalValidator.Add(cogsReversed, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));
        }

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.SaleReturn,
            SourceId = record.Id,
            Description = "مرتجع بيع " + record.ReturnNumber,
            ResponsibleUserId = record.RecordedByUserId,
            EntryDateUtc = record.ReturnDateUtc,
            Lines = PostingRules.SaleReturn(
                record.MerchandiseValueMinor,
                record.DebtCancelledMinor,
                record.RefundMinor,
                record.RefundMethod,
                cogsReversed,
                customerId,
                record.RefundMinor > 0
                    ? FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, record.RefundMethod ?? PaymentMethods.Other, record.FinancialAccountId, record.LedgerAccountCode)
                    : null)
        });
    }

    public static void PostQuickSaleReturn(
        SqliteConnection conn,
        SqliteTransaction tx,
        QuickSaleReturnRecord record)
    {
        long cogsReversed = 0;
        foreach (var item in record.Items)
        {
            if (item.Disposition == SaleReturnDispositions.Resellable)
                cogsReversed = JournalValidator.Add(cogsReversed, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));
        }

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.QuickSaleReturn,
            SourceId = record.Id,
            Description = "مرتجع سريع " + record.ReturnNumber,
            ResponsibleUserId = record.RecordedByUserId,
            EntryDateUtc = record.ReturnDateUtc,
            Lines = PostingRules.QuickSaleReturn(
                record.MerchandiseValueMinor,
                record.DebtCancelledMinor,
                record.RefundMinor,
                record.RefundMethod,
                cogsReversed,
                record.CustomerId,
                record.RefundMinor > 0
                    ? FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, record.RefundMethod ?? PaymentMethods.Other, record.FinancialAccountId, record.LedgerAccountCode)
                    : null)
        });
    }

    public static void PostPurchase(SqliteConnection conn, SqliteTransaction tx, Purchase purchase, long subtotalMinor, long costRoundingMinor = 0)
    {
        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.Purchase,
            SourceId = purchase.Id,
            Description = "فاتورة مشتريات " + purchase.InvoiceNumber,
            ResponsibleUserId = purchase.RecordedByUserId,
            EntryDateUtc = purchase.PurchaseDateUtc,
            Lines = PostingRules.Purchase(subtotalMinor, purchase.DiscountMinor, purchase.TotalCostMinor, purchase.SupplierId, costRoundingMinor)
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
            Lines = PostingRules.PurchasePayment(
                payment.AmountMinor,
                payment.PaymentMethod,
                payment.SupplierId,
                FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, payment.PaymentMethod, payment.FinancialAccountId, payment.LedgerAccountCode))
        });
    }

    public static void PostPurchaseReturn(SqliteConnection conn, SqliteTransaction tx, PurchaseReturnRecord record, string? supplierId)
    {
        long stockCost = 0;
        foreach (var item in record.Items)
            stockCost = JournalValidator.Add(stockCost, JournalValidator.Multiply(item.UnitCostMinor, item.Quantity));

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.PurchaseReturn,
            SourceId = record.Id,
            Description = "مرتجع مشتريات " + record.ReturnNumber,
            ResponsibleUserId = record.RecordedByUserId,
            EntryDateUtc = record.ReturnDateUtc,
            Lines = PostingRules.PurchaseReturn(
                record.MerchandiseValueMinor,
                record.DebtCancelledMinor,
                record.RefundMinor,
                record.RefundMethod,
                stockCost,
                supplierId,
                record.RefundMinor > 0
                    ? FinancialAccountPaymentResolver.MoneyAccountCode(conn, tx, record.RefundMethod ?? PaymentMethods.Other, record.FinancialAccountId, record.LedgerAccountCode)
                    : null)
        });
    }

    public static void PostStockMovement(SqliteConnection conn, SqliteTransaction tx, StockMovement movement, string userId)
    {
        if (movement.ReferenceType is "Sale" or "SaleVoid" or "SaleReturn" or "QuickSaleReturn" or "Purchase" or "PurchaseReturn")
            return;

        var fallbackDesc = string.IsNullOrWhiteSpace(movement.AdjustmentNumber)
            ? movement.MovementType
            : $"{movement.MovementType} ({movement.AdjustmentNumber})";

        LedgerWriter.Post(conn, tx, new JournalEntryDraft
        {
            SourceType = JournalSourceTypes.StockMovement,
            SourceId = movement.Id,
            Description = movement.Notes ?? fallbackDesc,
            ResponsibleUserId = userId,
            EntryDateUtc = movement.OccurredAtUtc,
            Lines = PostingRules.StockChange(movement.QuantityDelta, movement.UnitCostMinor, movement.MovementType)
        });
    }

    private static void ThrowIfFault(string point)
    {
        if (string.Equals(FaultForTests, point, StringComparison.Ordinal))
            throw new InvalidOperationException("تعذر ترحيل القيد المحاسبي. تم التراجع عن العملية.");
    }
}
