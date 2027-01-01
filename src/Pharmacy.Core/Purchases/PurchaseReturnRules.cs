using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Purchases;

/// <summary>
/// One original purchase line and the stock that can still be traced to it.
/// ProvenanceEstablished is false when the batch also holds units from another purchase
/// or from a positive adjustment. Aggregate batch quantity is not treated as proof.
/// </summary>
public sealed class PurchaseReturnLineState
{
    public string PurchaseItemId { get; init; } = string.Empty;
    /// <summary>Units paid for. The line's value belongs to these alone.</summary>
    public int PurchasedQuantity { get; init; }
    /// <summary>Units received free on the same line. They leave the stock on return but are worth nothing to the supplier.</summary>
    public int FreeQuantity { get; init; }
    public long LineTotalMinor { get; init; }
    public long UnitCostMinor { get; init; }
    public int PreviouslyReturnedQuantity { get; init; }
    public int PreviouslyReturnedFreeQuantity { get; init; }
    public long PreviouslyReturnedValueMinor { get; init; }
    public bool ProvenanceEstablished { get; init; }
    /// <summary>Physical quantity still on the batch. Used only when provenance is established.</summary>
    public int BatchQuantityRemaining { get; init; }
}

public sealed class PurchaseReturnQuantityRequest
{
    public string PurchaseItemId { get; init; } = string.Empty;
    /// <summary>Purchased units given back; the supplier credits them at the invoice price.</summary>
    public int Quantity { get; init; }
    /// <summary>Free units given back on top of <see cref="Quantity"/>; they change no money.</summary>
    public int FreeQuantity { get; init; }
}

public sealed class PurchaseReturnInvoiceState
{
    public long NetTotalMinor { get; init; }
    public long PaidAmountMinor { get; init; }
    public long PreviouslyCancelledDebtMinor { get; init; }
    public long PreviouslyRefundedMinor { get; init; }
    public IReadOnlyList<PurchaseReturnLineState> Lines { get; init; } = [];
}

public sealed class PurchaseReturnPortion
{
    public string PurchaseItemId { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public int FreeQuantity { get; init; }
    public long ValueMinor { get; init; }
    public long UnitCostMinor { get; init; }
}

public sealed class PurchaseReturnCalculation
{
    public long MerchandiseValueMinor { get; init; }
    public long DebtReliefMinor { get; init; }
    public long RefundMinor { get; init; }
    public string? RefundMethod { get; init; }
    public long RemainingDebtAfterMinor { get; init; }
    public long RemainingPaidAfterMinor { get; init; }
    public IReadOnlyList<PurchaseReturnPortion> Portions { get; init; } = [];
}

/// <summary>
/// Pure supplier-return math. Separate from customer sale returns. Integer minor units only.
/// </summary>
public static class PurchaseReturnRules
{
    public const string NegativeQuantityMessage = "الكمية المرتجعة لا يمكن أن تكون سالبة.";
    public const string QuantityRequiredMessage = "أدخل كمية مرتجعة أكبر من صفر.";
    public const string FreeExceedsReturnableMessage = "الكمية المجانية المرتجعة تتجاوز الكمية المجانية المتبقية من هذا البند.";
    public const string ExceedsReturnableMessage = "الكمية المرتجعة تتجاوز الكمية التي يمكن إرجاعها من هذا البند.";
    public const string ProvenanceBlockedMessage =
        "لا يمكن إرجاع هذه التشغيلة للمورد لأن المخزون لا يُنسب إلى بند المشتريات هذا وحده.";
    public const string RefundMethodRequiredMessage = "اختر طريقة رد المبلغ.";
    public const string RefundExceedsPaidMessage = "المبلغ المرتجع يتجاوز ما دفعته الصيدلية على فاتورة المشتريات.";
    public const string OverflowMessage = "المبالغ تتجاوز الحد المسموح.";

    public static PurchaseReturnCalculation Calculate(
        PurchaseReturnInvoiceState invoice,
        IReadOnlyList<PurchaseReturnQuantityRequest> requests,
        string? refundMethod)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(requests);
        var lines = IndexLines(invoice.Lines);
        ValidatePriorMoney(invoice.NetTotalMinor, invoice.PaidAmountMinor, invoice.PreviouslyCancelledDebtMinor, invoice.PreviouslyRefundedMinor);

        if (requests.Count == 0)
            throw new ArgumentException(QuantityRequiredMessage);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var portions = new List<PurchaseReturnPortion>();
        var nets = AllocateLineNets(invoice.NetTotalMinor, invoice.Lines);

        foreach (var request in requests)
        {
            if (string.IsNullOrWhiteSpace(request.PurchaseItemId))
                throw new ArgumentException("بند فاتورة المشتريات مطلوب.");
            if (!seen.Add(request.PurchaseItemId))
                throw new ArgumentException("بند فاتورة المشتريات مكرر في الطلب نفسه.");
            if (!lines.TryGetValue(request.PurchaseItemId, out var line))
                throw new ArgumentException("بند فاتورة المشتريات غير موجود.");
            if (request.Quantity < 0 || request.FreeQuantity < 0)
                throw new ArgumentException(NegativeQuantityMessage);
            if (request.Quantity == 0 && request.FreeQuantity == 0)
                continue;
            if (!line.ProvenanceEstablished)
                throw new ArgumentException(ProvenanceBlockedMessage);

            var remainingOnLine = line.PurchasedQuantity - line.PreviouslyReturnedQuantity;
            if (request.FreeQuantity > line.FreeQuantity - line.PreviouslyReturnedFreeQuantity)
                throw new ArgumentException(FreeExceedsReturnableMessage);
            if (request.Quantity > remainingOnLine || (long)request.Quantity + request.FreeQuantity > line.BatchQuantityRemaining)
                throw new ArgumentException(ExceedsReturnableMessage);

            var value = request.Quantity == 0 ? 0 : ValueForQuantity(line, nets[line.PurchaseItemId], request.Quantity);
            portions.Add(new PurchaseReturnPortion
            {
                PurchaseItemId = line.PurchaseItemId,
                Quantity = request.Quantity,
                FreeQuantity = request.FreeQuantity,
                ValueMinor = value,
                UnitCostMinor = line.UnitCostMinor
            });
        }

        if (portions.Count == 0)
            throw new ArgumentException(QuantityRequiredMessage);

        long merchandise = 0;
        foreach (var portion in portions)
            merchandise = Add(merchandise, portion.ValueMinor);

        var money = AllocateMoney(
            merchandise,
            invoice.NetTotalMinor,
            invoice.PaidAmountMinor,
            invoice.PreviouslyCancelledDebtMinor,
            invoice.PreviouslyRefundedMinor,
            refundMethod);

        return new PurchaseReturnCalculation
        {
            MerchandiseValueMinor = merchandise,
            DebtReliefMinor = money.DebtReliefMinor,
            RefundMinor = money.RefundMinor,
            RefundMethod = money.RefundMethod,
            RemainingDebtAfterMinor = money.RemainingDebtAfterMinor,
            RemainingPaidAfterMinor = money.RemainingPaidAfterMinor,
            Portions = portions
        };
    }

    public static PurchaseReturnMoneySplit AllocateMoney(
        long returnValueMinor,
        long netTotalMinor,
        long paidAmountMinor,
        long previouslyCancelledDebtMinor,
        long previouslyRefundedMinor,
        string? refundMethod)
    {
        if (returnValueMinor < 0)
            throw new ArgumentException("قيمة المرتجع لا يمكن أن تكون سالبة.");
        var originalDebt = ValidatePriorMoney(netTotalMinor, paidAmountMinor, previouslyCancelledDebtMinor, previouslyRefundedMinor);
        var currentDebt = originalDebt - previouslyCancelledDebtMinor;
        var paidHeld = paidAmountMinor - previouslyRefundedMinor;
        var debtRelief = returnValueMinor < currentDebt ? returnValueMinor : currentDebt;
        var refund = returnValueMinor - debtRelief;
        if (refund > paidHeld)
            throw new ArgumentException(RefundExceedsPaidMessage);

        string? method = null;
        if (refund > 0)
        {
            if (refundMethod is not (PaymentMethods.Cash or PaymentMethods.Card or PaymentMethods.BankTransfer or PaymentMethods.Other
                or PaymentMethods.SupplierCredit))
                throw new ArgumentException(RefundMethodRequiredMessage);
            method = refundMethod.Trim();
        }

        return new PurchaseReturnMoneySplit(debtRelief, refund, method, currentDebt - debtRelief, paidHeld - refund);
    }

    public readonly record struct PurchaseReturnMoneySplit(
        long DebtReliefMinor,
        long RefundMinor,
        string? RefundMethod,
        long RemainingDebtAfterMinor,
        long RemainingPaidAfterMinor);

    private static Dictionary<string, long> AllocateLineNets(long netTotalMinor, IReadOnlyList<PurchaseReturnLineState> lines)
    {
        if (lines.Count == 0)
            throw new ArgumentException("فاتورة المشتريات بلا بنود.");

        long subtotal = 0;
        foreach (var line in lines)
            subtotal = Add(subtotal, line.LineTotalMinor);
        if (netTotalMinor > subtotal)
            throw new ArgumentException("صافي الفاتورة أكبر من مجموع البنود.");

        var nets = new Dictionary<string, long>(StringComparer.Ordinal);
        if (subtotal == 0)
        {
            foreach (var line in lines)
                nets[line.PurchaseItemId] = 0;
            return nets;
        }

        // The rounding remainder goes to the last line that has a value; free goods alone could never give it back.
        var last = lines.Last(line => line.PurchasedQuantity > 0);
        long allocated = 0;
        foreach (var line in lines)
        {
            if (ReferenceEquals(line, last))
                continue;
            var share = MultiplyThenDivide(netTotalMinor, line.LineTotalMinor, subtotal);
            allocated = Add(allocated, share);
            nets[line.PurchaseItemId] = share;
        }

        nets[last.PurchaseItemId] = Subtract(netTotalMinor, allocated);
        return nets;
    }

    private static long ValueForQuantity(PurchaseReturnLineState line, long lineNet, int quantity)
    {
        var remaining = line.PurchasedQuantity - line.PreviouslyReturnedQuantity;
        var leftover = Subtract(lineNet, line.PreviouslyReturnedValueMinor);
        var value = quantity == remaining
            ? leftover
            : MultiplyThenDivide(lineNet, quantity, line.PurchasedQuantity);
        if (value < 0 || value > leftover)
            throw new ArgumentException("قيمة المرتجع لا تطابق المتبقي من قيمة البند.");
        return value;
    }

    private static Dictionary<string, PurchaseReturnLineState> IndexLines(IReadOnlyList<PurchaseReturnLineState> lines)
    {
        var map = new Dictionary<string, PurchaseReturnLineState>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.PurchaseItemId))
                throw new ArgumentException("بند فاتورة المشتريات مطلوب.");
            if (!map.TryAdd(line.PurchaseItemId, line))
                throw new ArgumentException("بند فاتورة المشتريات مكرر.");
            if (line.PurchasedQuantity < 0 || line.FreeQuantity < 0 || line.PurchasedQuantity + line.FreeQuantity <= 0)
                throw new ArgumentException("كمية البند الأصلي يجب أن تكون أكبر من صفر.");
            if (line.LineTotalMinor < 0 || line.UnitCostMinor < 0 || line.PurchasedQuantity == 0 && line.LineTotalMinor > 0)
                throw new ArgumentException("قيمة البند أو تكلفته غير صالحة.");
            if (line.PreviouslyReturnedQuantity < 0 || line.PreviouslyReturnedValueMinor < 0
                || line.PreviouslyReturnedQuantity > line.PurchasedQuantity
                || line.PreviouslyReturnedFreeQuantity < 0 || line.PreviouslyReturnedFreeQuantity > line.FreeQuantity
                || line.BatchQuantityRemaining < 0)
                throw new ArgumentException("بيانات المرتجعات السابقة غير صالحة.");
        }

        return map;
    }

    private static long ValidatePriorMoney(long netTotalMinor, long paidAmountMinor, long previouslyCancelledDebtMinor, long previouslyRefundedMinor)
    {
        if (netTotalMinor < 0 || paidAmountMinor < 0 || paidAmountMinor > netTotalMinor)
            throw new ArgumentException("مبالغ الفاتورة غير صالحة.");
        if (previouslyCancelledDebtMinor < 0 || previouslyRefundedMinor < 0)
            throw new ArgumentException("بيانات المرتجعات السابقة غير صالحة.");
        var originalDebt = netTotalMinor - paidAmountMinor;
        if (previouslyCancelledDebtMinor > originalDebt || previouslyRefundedMinor > paidAmountMinor)
            throw new ArgumentException("بيانات المرتجعات السابقة تتجاوز أصل الفاتورة.");
        return originalDebt;
    }

    private static long Subtract(long left, long right)
    {
        try { return checked(left - right); }
        catch (OverflowException) { throw new ArgumentException(OverflowMessage); }
    }

    private static long Add(long left, long right)
    {
        try { return checked(left + right); }
        catch (OverflowException) { throw new ArgumentException(OverflowMessage); }
    }

    private static long MultiplyThenDivide(long left, long factor, long divisor)
    {
        if (divisor == 0)
            throw new ArgumentException(OverflowMessage);
        try { return checked(left * factor) / divisor; }
        catch (OverflowException) { throw new ArgumentException(OverflowMessage); }
    }
}
