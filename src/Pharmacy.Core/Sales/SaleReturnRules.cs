using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Sales;

public static class SaleReturnDispositions
{
    public const string Resellable = "Resellable";
    public const string WriteOff = "WriteOff";
}

public static class SaleReturnWriteOffReasons
{
    public const string Expired = "Expired";
    public const string Damaged = "Damaged";
    public const string Unfit = "Unfit";
}

/// <summary>
/// Which return screen serves an invoice. Fully paid invoices use «مرتجع سريع»; partially paid ones use
/// «مرتجع الفاتورة», which credits the remaining debt first and refunds only what was collected.
/// </summary>
public static class SaleReturnRoutes
{
    public const string InvoiceReturnTitle = "مرتجع الفاتورة";

    public static bool UsesInvoiceReturn(string? status, long netTotalMinor, long paidAmountMinor) =>
        status == SaleStatuses.Completed && paidAmountMinor > 0 && paidAmountMinor < netTotalMinor;
}

/// <summary>One original sale line and what has already been returned against it.</summary>
public sealed class SaleReturnLineState
{
    public string SaleItemId { get; init; } = string.Empty;
    public int SoldQuantity { get; init; }
    public long LineTotalMinor { get; init; }
    /// <summary>Cost snapshot from the sale line. Later batch-cost changes are not used.</summary>
    public long UnitCostMinor { get; init; }
    /// <summary>Units already returned, both dispositions, every previous return document.</summary>
    public int PreviouslyReturnedQuantity { get; init; }
    public long PreviouslyReturnedValueMinor { get; init; }
    public bool BatchExpired { get; init; }
}

/// <summary>Quantities the administrator is posting now for one sale line.</summary>
public sealed class SaleReturnQuantityRequest
{
    public string SaleItemId { get; init; } = string.Empty;
    public int ResellableQuantity { get; init; }
    public int WriteOffQuantity { get; init; }
    public string? WriteOffReason { get; init; }
}

public sealed class SaleReturnInvoiceState
{
    public long NetTotalMinor { get; init; }
    public long PaidAmountMinor { get; init; }
    public long PreviouslyCancelledDebtMinor { get; init; }
    public long PreviouslyRefundedMinor { get; init; }
    public IReadOnlyList<SaleReturnLineState> Lines { get; init; } = [];
}

public sealed class SaleReturnPortion
{
    public string SaleItemId { get; init; } = string.Empty;
    public string Disposition { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public long ValueMinor { get; init; }
    public long UnitCostMinor { get; init; }
    public long CogsReversedMinor { get; init; }
    public long UnsellableLossMinor { get; init; }
    public string? WriteOffReason { get; init; }
}

public sealed class SaleReturnCalculation
{
    public long MerchandiseValueMinor { get; init; }
    public long DebtReliefMinor { get; init; }
    public long RefundMinor { get; init; }
    public string? RefundMethod { get; init; }
    public long CogsReversedMinor { get; init; }
    public long UnsellableLossMinor { get; init; }
    /// <summary>Profit change for this return: cost put back, minus credited selling value.</summary>
    public long GrossProfitImpactMinor => CogsReversedMinor - MerchandiseValueMinor;
    public long RemainingDebtAfterMinor { get; init; }
    public long RemainingCollectedAfterMinor { get; init; }
    public IReadOnlyList<SaleReturnPortion> Portions { get; init; } = [];
}

/// <summary>
/// Pure return math. Does not read the database. Money is integer minor units.
/// </summary>
public static class SaleReturnRules
{
    public const string NegativeQuantityMessage = "الكمية المرتجعة لا يمكن أن تكون سالبة.";
    public const string QuantityRequiredMessage = "أدخل كمية مرتجعة أكبر من صفر.";
    public const string ExceedsSoldMessage = "الكمية المرتجعة تتجاوز الكمية المتبقية من هذا الصنف.";
    public const string WriteOffReasonRequiredMessage = "سبب الإسقاط مطلوب للكمية غير القابلة للبيع.";
    public const string ExpiredResellableMessage = "لا يمكن إرجاع صنف منتهٍ الصلاحية إلى المخزون القابل للبيع.";
    public const string RefundMethodRequiredMessage = "اختر طريقة رد المبلغ.";
    public const string RefundExceedsCollectedMessage = "المبلغ المرتجع يتجاوز ما تحصّلته الصيدلية من هذه الفاتورة.";
    public const string OverflowMessage = "المبالغ تتجاوز الحد المسموح.";

    public static SaleReturnCalculation Calculate(
        SaleReturnInvoiceState invoice,
        IReadOnlyList<SaleReturnQuantityRequest> requests,
        string? refundMethod)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(requests);
        ValidateInvoiceMoney(invoice);

        var lineNets = AllocateLineNets(invoice.NetTotalMinor, invoice.Lines);
        var linesById = IndexLines(invoice.Lines);
        var portions = new List<SaleReturnPortion>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var request in requests)
        {
            if (string.IsNullOrWhiteSpace(request.SaleItemId))
                throw new ArgumentException("بند الفاتورة مطلوب.");
            if (!seen.Add(request.SaleItemId))
                throw new ArgumentException("بند الفاتورة مكرر في المرتجع.");
            if (!linesById.TryGetValue(request.SaleItemId, out var line))
                throw new ArgumentException("بند الفاتورة غير موجود في الفاتورة الأصلية.");

            var resellable = request.ResellableQuantity;
            var writeOff = request.WriteOffQuantity;
            if (resellable < 0 || writeOff < 0)
                throw new ArgumentException(NegativeQuantityMessage);
            var quantity = AddQty(resellable, writeOff);
            if (quantity == 0)
                continue;

            var remaining = line.SoldQuantity - line.PreviouslyReturnedQuantity;
            if (quantity > remaining)
                throw new ArgumentException(ExceedsSoldMessage);
            if (resellable > 0 && line.BatchExpired)
                throw new ArgumentException(ExpiredResellableMessage);
            if (writeOff > 0 && !IsWriteOffReason(request.WriteOffReason))
                throw new ArgumentException(WriteOffReasonRequiredMessage);

            var lineNet = lineNets[line.SaleItemId];
            var value = ValueForQuantity(line, lineNet, quantity);
            SplitValue(resellable, writeOff, value, out var resellableValue, out var writeOffValue);

            if (resellable > 0)
            {
                var reversed = Multiply(line.UnitCostMinor, resellable);
                portions.Add(new SaleReturnPortion
                {
                    SaleItemId = line.SaleItemId,
                    Disposition = SaleReturnDispositions.Resellable,
                    Quantity = resellable,
                    ValueMinor = resellableValue,
                    UnitCostMinor = line.UnitCostMinor,
                    CogsReversedMinor = reversed,
                    UnsellableLossMinor = 0
                });
            }

            if (writeOff > 0)
            {
                var loss = Multiply(line.UnitCostMinor, writeOff);
                portions.Add(new SaleReturnPortion
                {
                    SaleItemId = line.SaleItemId,
                    Disposition = SaleReturnDispositions.WriteOff,
                    Quantity = writeOff,
                    ValueMinor = writeOffValue,
                    UnitCostMinor = line.UnitCostMinor,
                    CogsReversedMinor = 0,
                    UnsellableLossMinor = loss,
                    WriteOffReason = request.WriteOffReason!.Trim()
                });
            }
        }

        if (portions.Count == 0)
            throw new ArgumentException(QuantityRequiredMessage);

        long merchandise = 0;
        long cogsReversed = 0;
        long unsellableLoss = 0;
        foreach (var portion in portions)
        {
            merchandise = Add(merchandise, portion.ValueMinor);
            cogsReversed = Add(cogsReversed, portion.CogsReversedMinor);
            unsellableLoss = Add(unsellableLoss, portion.UnsellableLossMinor);
        }

        var money = AllocateMoney(
            merchandise,
            invoice.NetTotalMinor,
            invoice.PaidAmountMinor,
            invoice.PreviouslyCancelledDebtMinor,
            invoice.PreviouslyRefundedMinor,
            refundMethod);

        return new SaleReturnCalculation
        {
            MerchandiseValueMinor = merchandise,
            DebtReliefMinor = money.DebtReliefMinor,
            RefundMinor = money.RefundMinor,
            RefundMethod = money.RefundMethod,
            CogsReversedMinor = cogsReversed,
            UnsellableLossMinor = unsellableLoss,
            RemainingDebtAfterMinor = money.RemainingDebtAfterMinor,
            RemainingCollectedAfterMinor = money.RemainingCollectedAfterMinor,
            Portions = portions
        };
    }

    /// <summary>
    /// Credits debt first. Refunds only the excess, and only up to money still held.
    /// A method is required only when the refund is greater than zero; it is never inferred.
    /// </summary>
    public static SaleReturnMoneySplit AllocateMoney(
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
        var collectedHeld = paidAmountMinor - previouslyRefundedMinor;

        var debtRelief = returnValueMinor < currentDebt ? returnValueMinor : currentDebt;
        var refund = returnValueMinor - debtRelief;
        if (refund > collectedHeld)
            throw new ArgumentException(RefundExceedsCollectedMessage);

        string? method = null;
        if (refund > 0)
        {
            if (!IsRefundMethod(refundMethod))
                throw new ArgumentException(RefundMethodRequiredMessage);
            method = refundMethod!.Trim();
        }

        return new SaleReturnMoneySplit(
            debtRelief,
            refund,
            method,
            currentDebt - debtRelief,
            collectedHeld - refund);
    }

    public readonly record struct SaleReturnMoneySplit(
        long DebtReliefMinor,
        long RefundMinor,
        string? RefundMethod,
        long RemainingDebtAfterMinor,
        long RemainingCollectedAfterMinor);

    /// <summary>Allocates the invoice net across its lines. Used by invoice returns and quick returns.</summary>
    public static Dictionary<string, long> AllocateInvoiceLineNets(long netTotalMinor, IReadOnlyList<SaleReturnLineState> lines) =>
        AllocateLineNets(netTotalMinor, lines);

    /// <summary>Values a returned quantity from the original line net, including the leftover on the last units.</summary>
    public static long ReturnedValueForQuantity(SaleReturnLineState line, long lineNet, int quantity) =>
        ValueForQuantity(line, lineNet, quantity);

    private static Dictionary<string, long> AllocateLineNets(long netTotalMinor, IReadOnlyList<SaleReturnLineState> lines)
    {
        if (lines.Count == 0)
            throw new ArgumentException("فاتورة البيع بلا بنود.");

        long subtotal = 0;
        foreach (var line in lines)
            subtotal = Add(subtotal, line.LineTotalMinor);

        if (netTotalMinor > subtotal)
            throw new ArgumentException("صافي الفاتورة أكبر من مجموع البنود.");

        var nets = new Dictionary<string, long>(StringComparer.Ordinal);
        if (subtotal == 0)
        {
            if (netTotalMinor != 0)
                throw new ArgumentException("لا يمكن توزيع صافي فاتورة على بنود بلا قيمة.");
            foreach (var line in lines)
                nets[line.SaleItemId] = 0;
            return nets;
        }

        long allocated = 0;
        for (var i = 0; i < lines.Count - 1; i++)
        {
            var share = MultiplyThenDivide(netTotalMinor, lines[i].LineTotalMinor, subtotal);
            allocated = Add(allocated, share);
            nets[lines[i].SaleItemId] = share;
        }

        nets[lines[^1].SaleItemId] = Subtract(netTotalMinor, allocated);
        return nets;
    }

    private static long ValueForQuantity(SaleReturnLineState line, long lineNet, int quantity)
    {
        var remaining = line.SoldQuantity - line.PreviouslyReturnedQuantity;
        var leftover = Subtract(lineNet, line.PreviouslyReturnedValueMinor);
        long value = quantity == remaining
            ? leftover
            : MultiplyThenDivide(lineNet, quantity, line.SoldQuantity);
        if (value < 0 || value > leftover)
            throw new ArgumentException("قيمة المرتجع لا تطابق المتبقي من قيمة البند.");
        return value;
    }

    private static void SplitValue(int resellable, int writeOff, long value, out long resellableValue, out long writeOffValue)
    {
        var quantity = AddQty(resellable, writeOff);
        if (resellable > 0 && writeOff > 0)
        {
            resellableValue = MultiplyThenDivide(value, resellable, quantity);
            writeOffValue = Subtract(value, resellableValue);
            return;
        }

        resellableValue = resellable > 0 ? value : 0;
        writeOffValue = writeOff > 0 ? value : 0;
    }

    private static Dictionary<string, SaleReturnLineState> IndexLines(IReadOnlyList<SaleReturnLineState> lines)
    {
        var map = new Dictionary<string, SaleReturnLineState>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.SaleItemId))
                throw new ArgumentException("بند الفاتورة مطلوب.");
            if (!map.TryAdd(line.SaleItemId, line))
                throw new ArgumentException("بند الفاتورة مكرر.");
            if (line.SoldQuantity <= 0)
                throw new ArgumentException("كمية البند الأصلي يجب أن تكون أكبر من صفر.");
            if (line.LineTotalMinor < 0 || line.UnitCostMinor < 0)
                throw new ArgumentException("قيمة البند أو تكلفته غير صالحة.");
            if (line.PreviouslyReturnedQuantity < 0 || line.PreviouslyReturnedValueMinor < 0)
                throw new ArgumentException("بيانات المرتجعات السابقة غير صالحة.");
            if (line.PreviouslyReturnedQuantity > line.SoldQuantity)
                throw new ArgumentException(ExceedsSoldMessage);
        }

        return map;
    }

    private static void ValidateInvoiceMoney(SaleReturnInvoiceState invoice)
    {
        ValidatePriorMoney(
            invoice.NetTotalMinor,
            invoice.PaidAmountMinor,
            invoice.PreviouslyCancelledDebtMinor,
            invoice.PreviouslyRefundedMinor);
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
        try
        {
            return checked(left - right);
        }
        catch (OverflowException)
        {
            throw new ArgumentException(OverflowMessage);
        }
    }

    private static long Add(long left, long right)
    {
        try
        {
            return checked(left + right);
        }
        catch (OverflowException)
        {
            throw new ArgumentException(OverflowMessage);
        }
    }

    private static int AddQty(int left, int right)
    {
        try
        {
            return checked(left + right);
        }
        catch (OverflowException)
        {
            throw new ArgumentException(OverflowMessage);
        }
    }

    private static long Multiply(long left, int right)
    {
        try
        {
            return checked(left * right);
        }
        catch (OverflowException)
        {
            throw new ArgumentException(OverflowMessage);
        }
    }

    private static long MultiplyThenDivide(long amount, long numerator, long denominator)
    {
        try
        {
            return checked(amount * numerator / denominator);
        }
        catch (OverflowException)
        {
            throw new ArgumentException(OverflowMessage);
        }
    }

    private static bool IsRefundMethod(string? method) =>
        method is PaymentMethods.Cash or PaymentMethods.Card or PaymentMethods.BankTransfer or PaymentMethods.Other;

    private static bool IsWriteOffReason(string? reason)
    {
        var trimmed = reason?.Trim();
        return trimmed is SaleReturnWriteOffReasons.Expired
            or SaleReturnWriteOffReasons.Damaged
            or SaleReturnWriteOffReasons.Unfit;
    }
}
