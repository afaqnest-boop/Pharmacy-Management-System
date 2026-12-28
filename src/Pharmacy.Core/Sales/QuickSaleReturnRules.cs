using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Sales;

public sealed class QuickSaleReturnAllocatableLine
{
    public string SaleItemId { get; init; } = string.Empty;
    public string SaleId { get; init; } = string.Empty;
    public string? CustomerId { get; init; }
    public string MedicineId { get; init; } = string.Empty;
    public string MedicineArabicName { get; init; } = string.Empty;
    public string? BatchId { get; init; }
    public string? BatchNumber { get; init; }
    public string? ExpiryDate { get; init; }
    /// <summary>The batch link is lost. A line sold beyond the book stock has no batch yet, and that is not missing.</summary>
    public bool BatchMissing { get; init; }
    public bool BatchExpired { get; init; }
    public int SoldQuantity { get; init; }
    public long LineNetMinor { get; init; }
    public long UnitCostMinor { get; init; }
    public int PreviouslyReturnedQuantity { get; init; }
    public long PreviouslyReturnedValueMinor { get; init; }
    public long SaleNetTotalMinor { get; init; }
    public long SalePaidAmountMinor { get; init; }
    public long PreviouslyRefundedMinor { get; init; }
    public int RemainingQuantity => Math.Max(0, SoldQuantity - PreviouslyReturnedQuantity);
    public bool SaleFullyPaid => SalePaidAmountMinor >= SaleNetTotalMinor;
}

/// <summary>
/// Allocates a quick return to the oldest remaining fully paid sale lines, or only to the
/// invoice named by <see cref="QuickSaleReturnMedicineRequest.SourceSaleId"/> when one is given.
/// Prices come from those original lines, including invoice discounts.
/// Unpaid and partially paid sales are never used and their debt is never changed.
/// </summary>
public static class QuickSaleReturnRules
{
    public const string MedicineRequiredMessage = "اختر دواءً للمرتجع.";
    public const string DuplicateMedicineMessage = "الدواء مكرر في المرتجع.";
    public const string ExceedsSoldMessage = "الكمية المرتجعة تتجاوز الكمية المتبقية المباعة من هذا الصنف.";
    public const string MissingBatchMessage = "لا يمكن إرجاع هذا الصنف لأن التشغيلية الأصلية لم تعد موجودة.";
    public const string UnpaidOrPartialMessage =
        "لا يمكن إرجاع كمية من فاتورة غير مدفوعة أو مدفوعة جزئياً عبر المرتجع السريع. لن يتم تعديل دين العميل أو الفاتورة. استخدم «مرتجع الفاتورة».";
    public const string ExceedsInvoiceRemainingMessage = "الكمية المرتجعة تتجاوز المتبقي من هذا الصنف في الفاتورة المحددة.";
    public const string SourceInvoiceNotFullyPaidMessage =
        "الفاتورة المحددة غير مدفوعة بالكامل، والمرتجع السريع لا يقبلها. استخدم «مرتجع الفاتورة» من تفاصيل الفاتورة.";
    public const string SourceInvoiceNotFoundMessage = "الصنف غير موجود في الفاتورة المحددة أو أن الفاتورة غير مكتملة.";
    public const string CustomerRequiredMessage = "اختر عميلاً مسجلاً لخصم قيمة المرتجع من ديونه.";
    public const string CustomerNotFoundMessage = "العميل المحدد غير موجود.";
    public const string UnrelatedDebtMessage = "لا يمكن خصم دين فاتورة لا تخص العميل المحدد.";

    public static QuickSaleReturnCalculation Calculate(
        IReadOnlyList<QuickSaleReturnAllocatableLine> lines,
        IReadOnlyList<QuickSaleReturnMedicineRequest> requests,
        string? refundMethod,
        bool requireRefundMethod = true)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            throw new ArgumentException(SaleReturnRules.QuantityRequiredMessage);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var portions = new List<Portion>();
        foreach (var request in requests)
        {
            if (string.IsNullOrWhiteSpace(request.MedicineId))
                throw new ArgumentException(MedicineRequiredMessage);
            var medicineId = request.MedicineId.Trim();
            if (!seen.Add(medicineId))
                throw new ArgumentException(DuplicateMedicineMessage);
            if (request.ResellableQuantity < 0 || request.WriteOffQuantity < 0)
                throw new ArgumentException(SaleReturnRules.NegativeQuantityMessage);

            var quantity = checked(request.ResellableQuantity + request.WriteOffQuantity);
            if (quantity == 0)
                continue;
            if (request.WriteOffQuantity > 0 && !IsWriteOffReason(request.WriteOffReason))
                throw new ArgumentException(SaleReturnRules.WriteOffReasonRequiredMessage);

            portions.AddRange(AllocateMedicine(lines, request, medicineId, quantity));
        }

        if (portions.Count == 0)
            throw new ArgumentException(SaleReturnRules.QuantityRequiredMessage);

        var items = new List<QuickSaleReturnCalculatedItem>();
        var allocations = new List<QuickSaleReturnCalculatedAllocation>();
        var merchandiseBySale = new Dictionary<string, long>(StringComparer.Ordinal);
        var saleMeta = new Dictionary<string, QuickSaleReturnAllocatableLine>(StringComparer.Ordinal);
        long merchandise = 0;
        long cogsReversed = 0;

        foreach (var portion in portions)
        {
            var itemKey = Guid.NewGuid().ToString("N");
            items.Add(new QuickSaleReturnCalculatedItem
            {
                Key = itemKey,
                MedicineId = portion.Line.MedicineId,
                MedicineArabicName = portion.Line.MedicineArabicName,
                BatchId = portion.Line.BatchId,
                BatchNumber = portion.Line.BatchNumber,
                ExpiryDate = portion.Line.ExpiryDate,
                Quantity = portion.Quantity,
                ValueMinor = portion.ValueMinor,
                UnitCostMinor = portion.Line.UnitCostMinor,
                Disposition = portion.Disposition,
                WriteOffReason = portion.WriteOffReason
            });
            allocations.Add(new QuickSaleReturnCalculatedAllocation
            {
                ItemKey = itemKey,
                SaleId = portion.Line.SaleId,
                SaleItemId = portion.Line.SaleItemId,
                Quantity = portion.Quantity,
                ValueMinor = portion.ValueMinor,
                UnitCostMinor = portion.Line.UnitCostMinor
            });

            merchandise = Add(merchandise, portion.ValueMinor);
            merchandiseBySale.TryGetValue(portion.Line.SaleId, out var saleMerchandise);
            merchandiseBySale[portion.Line.SaleId] = Add(saleMerchandise, portion.ValueMinor);
            saleMeta[portion.Line.SaleId] = portion.Line;
            if (portion.Disposition == SaleReturnDispositions.Resellable)
                cogsReversed = Add(cogsReversed, Multiply(portion.Line.UnitCostMinor, portion.Quantity));
        }

        var sales = new List<QuickSaleReturnSaleMoney>();
        long refund = 0;
        foreach (var pair in merchandiseBySale)
        {
            var meta = saleMeta[pair.Key];
            if (!meta.SaleFullyPaid)
                throw new ArgumentException(UnpaidOrPartialMessage);

            var collectedHeld = meta.SalePaidAmountMinor - meta.PreviouslyRefundedMinor;
            if (pair.Value > collectedHeld)
                throw new ArgumentException(SaleReturnRules.RefundExceedsCollectedMessage);

            sales.Add(new QuickSaleReturnSaleMoney
            {
                SaleId = pair.Key,
                CustomerId = meta.CustomerId,
                MerchandiseValueMinor = pair.Value,
                DebtCancelledMinor = 0,
                RefundMinor = pair.Value
            });
            refund = Add(refund, pair.Value);
        }

        string? method = null;
        if (refund > 0 && requireRefundMethod)
        {
            if (!IsRefundMethod(refundMethod))
                throw new ArgumentException(SaleReturnRules.RefundMethodRequiredMessage);
            method = refundMethod!.Trim();
        }
        else if (refund > 0 && IsRefundMethod(refundMethod))
        {
            method = refundMethod!.Trim();
        }

        return new QuickSaleReturnCalculation
        {
            MerchandiseValueMinor = merchandise,
            DebtReliefMinor = 0,
            RefundMinor = refund,
            RemainingDebtMinor = 0,
            RefundMethod = method,
            ApplyDebtCancellation = false,
            CogsReversedMinor = cogsReversed,
            Items = items,
            Allocations = allocations,
            Sales = sales
        };
    }

    /// <summary>
    /// Applies the return value to the selected customer's outstanding invoices, oldest first.
    /// Any remainder is refunded. Other customers are never included.
    /// </summary>
    public static QuickSaleReturnCalculation ApplyDebtCancellation(
        QuickSaleReturnCalculation merchandise,
        string? customerId,
        IReadOnlyList<QuickSaleReturnDebtSale> outstandingSales,
        string? refundMethod)
    {
        ArgumentNullException.ThrowIfNull(merchandise);
        ArgumentNullException.ThrowIfNull(outstandingSales);
        if (string.IsNullOrWhiteSpace(customerId))
            throw new ArgumentException(CustomerRequiredMessage);

        var selectedCustomerId = customerId.Trim();
        foreach (var sale in outstandingSales)
        {
            if (!string.Equals(sale.CustomerId, selectedCustomerId, StringComparison.Ordinal))
                throw new InvalidOperationException(UnrelatedDebtMessage);
            if (sale.CollectibleRemainingMinor < 0)
                throw new ArgumentException("رصيد الفاتورة غير صالح.");
        }

        var outstanding = outstandingSales.Sum(sale => sale.CollectibleRemainingMinor);
        var debtRelief = merchandise.MerchandiseValueMinor < outstanding
            ? merchandise.MerchandiseValueMinor
            : outstanding;
        var refund = merchandise.MerchandiseValueMinor - debtRelief;
        var allocations = new List<QuickSaleReturnDebtAllocation>();
        var left = debtRelief;
        foreach (var sale in outstandingSales)
        {
            if (left == 0)
                break;
            if (sale.CollectibleRemainingMinor == 0)
                continue;
            var take = sale.CollectibleRemainingMinor < left ? sale.CollectibleRemainingMinor : left;
            allocations.Add(new QuickSaleReturnDebtAllocation
            {
                SaleId = sale.SaleId,
                CustomerId = selectedCustomerId,
                DebtCancelledMinor = take
            });
            left -= take;
        }

        if (left != 0)
            throw new InvalidOperationException("تعذر توزيع خصم الدين على فواتير العميل.");

        string? method = null;
        if (refund > 0)
        {
            if (!IsRefundMethod(refundMethod))
                throw new ArgumentException(SaleReturnRules.RefundMethodRequiredMessage);
            method = refundMethod!.Trim();
        }

        return new QuickSaleReturnCalculation
        {
            MerchandiseValueMinor = merchandise.MerchandiseValueMinor,
            DebtReliefMinor = debtRelief,
            RefundMinor = refund,
            RemainingDebtMinor = outstanding - debtRelief,
            RefundMethod = method,
            ApplyDebtCancellation = true,
            CustomerId = selectedCustomerId,
            CogsReversedMinor = merchandise.CogsReversedMinor,
            Items = merchandise.Items,
            Allocations = merchandise.Allocations,
            Sales = merchandise.Sales,
            DebtAllocations = allocations
        };
    }

    private static List<Portion> AllocateMedicine(
        IReadOnlyList<QuickSaleReturnAllocatableLine> lines,
        QuickSaleReturnMedicineRequest request,
        string medicineId,
        int quantity)
    {
        var sourceSaleId = string.IsNullOrWhiteSpace(request.SourceSaleId) ? null : request.SourceSaleId.Trim();
        var ofMedicine = lines.Where(line => line.MedicineId == medicineId);
        if (sourceSaleId is not null)
        {
            var invoiceLines = ofMedicine.Where(line => line.SaleId == sourceSaleId).ToList();
            if (invoiceLines.Count == 0)
                throw new ArgumentException(SourceInvoiceNotFoundMessage);
            if (!invoiceLines[0].SaleFullyPaid)
                throw new ArgumentException(SourceInvoiceNotFullyPaidMessage);
            if (quantity > invoiceLines.Sum(line => line.RemainingQuantity))
                throw new ArgumentException(ExceedsInvoiceRemainingMessage);
            ofMedicine = invoiceLines;
        }

        var remaining = ofMedicine.Where(line => line.RemainingQuantity > 0).ToList();
        var totalAvailable = remaining.Sum(line => line.RemainingQuantity);
        if (quantity > totalAvailable)
            throw new ArgumentException(ExceedsSoldMessage);

        var candidates = remaining.Where(line => line.SaleFullyPaid).ToList();
        var paidAvailable = candidates.Sum(line => line.RemainingQuantity);
        if (quantity > paidAvailable)
            throw new ArgumentException(UnpaidOrPartialMessage);

        var taken = new List<(QuickSaleReturnAllocatableLine Line, int Quantity, long Value)>();
        var left = quantity;
        foreach (var line in candidates)
        {
            if (left == 0)
                break;
            if (line.BatchMissing)
                throw new InvalidOperationException(MissingBatchMessage);

            var take = Math.Min(left, line.RemainingQuantity);
            var state = new SaleReturnLineState
            {
                SaleItemId = line.SaleItemId,
                SoldQuantity = line.SoldQuantity,
                LineTotalMinor = line.LineNetMinor,
                UnitCostMinor = line.UnitCostMinor,
                PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
                PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor,
                BatchExpired = line.BatchExpired
            };
            var value = SaleReturnRules.ReturnedValueForQuantity(state, line.LineNetMinor, take);
            taken.Add((line, take, value));
            left -= take;
        }

        var writeOffLeft = request.WriteOffQuantity;
        var resellableLeft = request.ResellableQuantity;
        var assigned = new List<Portion>();

        foreach (var chunk in taken)
        {
            var chunkLeft = chunk.Quantity;
            var chunkValueLeft = chunk.Value;
            if (chunk.Line.BatchExpired && writeOffLeft > 0 && chunkLeft > 0)
            {
                var writeOff = Math.Min(chunkLeft, writeOffLeft);
                var value = TakeValue(chunk.Quantity, chunk.Value, writeOff, chunkLeft, chunkValueLeft);
                assigned.Add(new Portion(chunk.Line, writeOff, value, SaleReturnDispositions.WriteOff, request.WriteOffReason!.Trim()));
                chunkLeft -= writeOff;
                chunkValueLeft -= value;
                writeOffLeft -= writeOff;
            }

            if (resellableLeft > 0 && chunkLeft > 0)
            {
                if (chunk.Line.BatchExpired)
                    throw new ArgumentException(SaleReturnRules.ExpiredResellableMessage);
                var resellable = Math.Min(chunkLeft, resellableLeft);
                var value = TakeValue(chunk.Quantity, chunk.Value, resellable, chunkLeft, chunkValueLeft);
                assigned.Add(new Portion(chunk.Line, resellable, value, SaleReturnDispositions.Resellable, null));
                chunkLeft -= resellable;
                chunkValueLeft -= value;
                resellableLeft -= resellable;
            }

            if (chunkLeft > 0)
            {
                if (writeOffLeft < chunkLeft)
                    throw new ArgumentException(SaleReturnRules.ExpiredResellableMessage);
                assigned.Add(new Portion(chunk.Line, chunkLeft, chunkValueLeft, SaleReturnDispositions.WriteOff, request.WriteOffReason!.Trim()));
                writeOffLeft -= chunkLeft;
            }
        }

        if (resellableLeft != 0 || writeOffLeft != 0)
            throw new ArgumentException(ExceedsSoldMessage);
        return assigned;
    }

    private static long TakeValue(int chunkQuantity, long chunkValue, int take, int chunkLeft, long chunkValueLeft)
    {
        if (take == chunkLeft)
            return chunkValueLeft;
        return chunkValue * take / chunkQuantity;
    }

    private static long Add(long left, long right)
    {
        try { return checked(left + right); }
        catch (OverflowException) { throw new ArgumentException(SaleReturnRules.OverflowMessage); }
    }

    private static long Multiply(long left, int right)
    {
        try { return checked(left * right); }
        catch (OverflowException) { throw new ArgumentException(SaleReturnRules.OverflowMessage); }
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

    private readonly record struct Portion(
        QuickSaleReturnAllocatableLine Line,
        int Quantity,
        long ValueMinor,
        string Disposition,
        string? WriteOffReason);
}
