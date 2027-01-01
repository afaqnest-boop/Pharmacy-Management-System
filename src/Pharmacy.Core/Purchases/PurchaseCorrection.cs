using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;

namespace Pharmacy.Core.Purchases;

/// <summary>Current catalog data a copied line needs: the name of the base unit and the sale price per base unit.</summary>
public sealed record PurchaseCorrectionMedicine(string BaseUnitName, long SalePriceMinor);

public sealed record PurchaseCorrectionLine(
    string MedicineName,
    PurchaseCreateItemRequest Item,
    string PriceUnitName,
    IReadOnlyList<PackagingBreakdownPart>? Breakdown);

/// <summary>
/// Editable copy of a saved invoice. Nothing is posted until the copy is saved; saving returns <see cref="ReturnLines"/>
/// from the original and receives the copy in one transaction.
/// </summary>
public sealed class PurchaseCorrectionDraft
{
    public string PurchaseId { get; init; } = string.Empty;
    public string InvoiceNumber { get; init; } = string.Empty;
    public string? SupplierId { get; init; }
    public string? SupplierInvoiceRef { get; init; }
    public string Notes { get; init; } = string.Empty;
    public string? DueDate { get; init; }
    public string? CurrencyCode { get; init; }
    public decimal ExchangeRate { get; init; }
    /// <summary>Discount and paid amount of the copy, in the invoice currency.</summary>
    public long DiscountMinor { get; init; }
    public long PaidMinor { get; init; }
    /// <summary>Part of the original paid from supplier credit; it returns to the credit and is offered again on the copy.</summary>
    public long SupplierCreditMinor { get; init; }
    public string? PaymentMethod { get; init; }
    public string? FinancialAccountId { get; init; }
    public IReadOnlyList<PurchaseCorrectionLine> Lines { get; init; } = [];
    public IReadOnlyList<PurchaseReturnQuantityRequest> ReturnLines { get; init; } = [];
    /// <summary>Medicines of which some quantity stays on the original invoice, because it was sold or cannot be traced.</summary>
    public IReadOnlyList<string> KeptMedicines { get; init; } = [];
}

/// <summary>Pure rules for correcting or cancelling a saved invoice. Both are supplier returns; the invoice is never rewritten.</summary>
public static class PurchaseCorrectionRules
{
    public const string NothingToCorrectMessage =
        "لا توجد في هذه الفاتورة كمية يمكن تصحيحها: إما بيعت أو أُرجعت، أو اختلطت تشغيلتها بمخزون آخر.";
    public const string AlreadyCancelledMessage = "الفاتورة ملغاة بالفعل.";
    public const string CannotCancelMessage =
        "لا يمكن إلغاء الفاتورة لأن كمياتها لم تعد كلها في المخزون أو لا تُنسب إليها وحدها. استخدم «تصحيح الفاتورة» أو «إرجاع للمورد».";
    public const string SeveralAccountsMessage =
        "دُفعت هذه الفاتورة من أكثر من حساب، فلا يمكن تحديد حساب واحد يعود إليه المبلغ. استخدم «إرجاع للمورد» واختر الحساب.";
    public const string InactiveAccountMessage =
        "الحساب المالي الذي دُفعت منه الفاتورة موقوف. استخدم «إرجاع للمورد» واختر حساباً آخر.";
    public const string OtherCurrencyMessage =
        "دُفعت هذه الفاتورة من حساب بعملة تختلف عن عملتها. استخدم «إرجاع للمورد» وأدخل المبلغ العائد.";

    private const string CancellationPrefix = "purchase-cancel:";

    /// <summary>Client request id of the return that cancels an invoice. It marks the invoice as cancelled and can exist only once.</summary>
    public static string CancellationRequestId(string purchaseId) => CancellationPrefix + purchaseId;

    public static string CorrectionReason(string invoiceNumber) => $"تصحيح الفاتورة {invoiceNumber}";

    /// <summary>Every line in full, or an exception when any unit of the invoice is no longer there to give back.</summary>
    public static List<PurchaseReturnQuantityRequest> CancellationLines(PurchaseReturnWorkspace workspace)
    {
        if (workspace.Purchase.IsCancelled)
            throw new InvalidOperationException(AlreadyCancelledMessage);
        if (workspace.Lines.Count == 0 || workspace.Lines.Any(l => l.ReturnableQuantity != l.ReceivedQuantity))
            throw new InvalidOperationException(CannotCancelMessage);
        return ReturnLines(workspace);
    }

    public static PurchaseCorrectionDraft BuildDraft(
        PurchaseReturnWorkspace workspace, Func<string, PurchaseCorrectionMedicine> medicineOf)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(medicineOf);
        var purchase = workspace.Purchase;
        if (purchase.IsCancelled)
            throw new InvalidOperationException(AlreadyCancelledMessage);
        var returnLines = ReturnLines(workspace);
        if (returnLines.Count == 0)
            throw new InvalidOperationException(NothingToCorrectMessage);

        var lines = new List<PurchaseCorrectionLine>();
        foreach (var option in workspace.Lines.Where(l => l.ReturnableQuantity > 0))
        {
            var item = purchase.Items.Single(i => i.Id == option.PurchaseItemId);
            lines.Add(CopyLine(item, option, medicineOf(item.MedicineId)));
        }

        var subtotal = purchase.Items.Sum(GrossOf);
        var discount = Math.Max(0, subtotal - purchase.NativeTotalMinor);
        var copied = PurchaseReceivingRules.ComputeSubtotal(lines.Select(l => l.Item));
        var whole = workspace.Lines.All(l => l.ReturnableQuantity == l.ReceivedQuantity);
        var copiedDiscount = Math.Min(copied, whole || subtotal == 0
            ? discount
            : (long)Math.Round((decimal)discount * copied / subtotal, MidpointRounding.AwayFromZero));

        var nativeRefund = NativeRefund(purchase, Calculate(workspace, returnLines).RefundMinor);
        var credit = CreditPart(workspace, nativeRefund);
        var copiedNet = copied - copiedDiscount;
        var paid = Math.Min(nativeRefund - credit, copiedNet);
        var note = CorrectionReason(purchase.InvoiceNumber);
        return new PurchaseCorrectionDraft
        {
            PurchaseId = purchase.Id,
            InvoiceNumber = purchase.InvoiceNumber,
            SupplierId = purchase.SupplierId,
            SupplierInvoiceRef = purchase.SupplierInvoiceRef,
            Notes = string.IsNullOrWhiteSpace(purchase.Notes) ? note : $"{purchase.Notes.Trim()} - {note}",
            DueDate = purchase.DueDate,
            CurrencyCode = purchase.CurrencyCode,
            ExchangeRate = purchase.ExchangeRate ?? 0,
            DiscountMinor = copiedDiscount,
            PaidMinor = paid,
            SupplierCreditMinor = Math.Min(credit, copiedNet - paid),
            PaymentMethod = purchase.PaymentMethod == PaymentMethods.SupplierCredit ? PaymentMethods.Cash : purchase.PaymentMethod,
            FinancialAccountId = purchase.FinancialAccountId,
            Lines = lines,
            ReturnLines = returnLines,
            KeptMedicines = workspace.Lines
                .Where(l => l.ReturnableQuantity < l.ReceivedQuantity - l.PreviouslyReturnedQuantity - l.PreviouslyReturnedFreeQuantity)
                .Select(l => l.MedicineArabicName).Distinct().ToList()
        };
    }

    /// <summary>A refund of the invoice in its own currency.</summary>
    public static long NativeRefund(Purchase purchase, long refundMinor) => purchase.IsForeign
        ? ExchangeRules.ForeignShare(purchase.PaidAmountMinor, purchase.ForeignPaidMinor, refundMinor)
        : refundMinor;

    /// <summary>Part of a refund that was paid from supplier credit, so it goes back to the credit. In the invoice currency.</summary>
    public static long CreditPart(PurchaseReturnWorkspace workspace, long nativeRefundMinor) =>
        Math.Min(workspace.CreditPaidMinor, nativeRefundMinor);

    /// <summary>What returning these lines cancels from the debt and gives back.</summary>
    public static PurchaseReturnCalculation Calculate(
        PurchaseReturnWorkspace workspace, IReadOnlyList<PurchaseReturnQuantityRequest> lines) =>
        PurchaseReturnRules.Calculate(
            new PurchaseReturnInvoiceState
            {
                NetTotalMinor = workspace.Purchase.TotalCostMinor,
                PaidAmountMinor = workspace.Purchase.PaidAmountMinor,
                PreviouslyCancelledDebtMinor = workspace.Purchase.ReturnDebtCancelledMinor,
                PreviouslyRefundedMinor = workspace.Returns.Sum(r => r.RefundMinor),
                Lines = workspace.Lines.Select(line => new PurchaseReturnLineState
                {
                    PurchaseItemId = line.PurchaseItemId,
                    PurchasedQuantity = line.PurchasedQuantity,
                    FreeQuantity = line.FreeQuantity,
                    LineTotalMinor = line.LineTotalMinor,
                    UnitCostMinor = line.UnitCostMinor,
                    PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
                    PreviouslyReturnedFreeQuantity = line.PreviouslyReturnedFreeQuantity,
                    PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor,
                    ProvenanceEstablished = line.ProvenanceEstablished,
                    BatchQuantityRemaining = line.ReturnableQuantity
                }).ToList()
            },
            lines,
            PaymentMethods.Cash);

    private static List<PurchaseReturnQuantityRequest> ReturnLines(PurchaseReturnWorkspace workspace) =>
        workspace.Lines.Where(l => l.ReturnableQuantity > 0)
            .Select(l =>
            {
                var free = FreePartOf(l, PriceFactorOf(workspace.Purchase.Items.Single(i => i.Id == l.PurchaseItemId)));
                return new PurchaseReturnQuantityRequest
                {
                    PurchaseItemId = l.PurchaseItemId,
                    Quantity = l.ReturnableQuantity - free,
                    FreeQuantity = free
                };
            })
            .ToList();

    /// <summary>
    /// Free units among those still in stock. Sold units are not marked as purchased or free, so what is left is split in the
    /// proportion the line was received in, which keeps its cost per unit; in whole packs where that is possible.
    /// </summary>
    private static int FreePartOf(PurchaseReturnLineOption line, int factor)
    {
        var free = line.FreeQuantity - line.PreviouslyReturnedFreeQuantity;
        var purchased = line.PurchasedQuantity - line.PreviouslyReturnedQuantity;
        if (free == 0 || line.ReturnableQuantity == free + purchased)
            return free;
        int Nearest(int step) => (int)Math.Round(
            (decimal)line.ReturnableQuantity * free / (free + purchased) / step, MidpointRounding.AwayFromZero) * step;
        var least = Math.Max(0, line.ReturnableQuantity - purchased);
        var most = Math.Min(free, line.ReturnableQuantity);
        var packs = Nearest(factor);
        return packs >= least && packs <= most ? packs : Math.Clamp(Nearest(1), least, most);
    }

    /// <summary>
    /// Factor of the unit the line was priced in. For a mixed line it is not stored; its largest unit gives the same line total.
    /// </summary>
    private static int PriceFactorOf(PurchaseItem item) => Math.Max(1,
        (string.IsNullOrWhiteSpace(item.PackagingBreakdown)
            ? null
            : PackagingUnitRules.BreakdownFromJson(item.PackagingBreakdown).MaxBy(p => p.FactorToBase))?.FactorToBase ?? item.PackagingFactor);

    private static long GrossOf(PurchaseItem item) => item.ForeignLineTotalMinor ?? item.LineTotalMinor;

    private static PurchaseCorrectionLine CopyLine(PurchaseItem item, PurchaseReturnLineOption option, PurchaseCorrectionMedicine medicine)
    {
        var free = FreePartOf(option, PriceFactorOf(item));
        var quantity = option.ReturnableQuantity - free;
        var whole = quantity == item.PurchasedQuantity;
        var mixed = string.IsNullOrWhiteSpace(item.PackagingBreakdown)
            ? null
            : PackagingUnitRules.BreakdownFromJson(item.PackagingBreakdown);

        var largest = mixed?.MaxBy(p => p.FactorToBase);
        var factor = PriceFactorOf(item);
        var unitName = largest?.UnitNameAr ?? item.PackagingUnitNameAr ?? medicine.BaseUnitName;
        if (mixed is null && item.PackagingQty is null)
            (factor, unitName) = (1, medicine.BaseUnitName);

        var cost = item.PurchasedQuantity == 0
            ? 0
            : (long)Math.Round((decimal)GrossOf(item) * factor / item.PurchasedQuantity, MidpointRounding.AwayFromZero);
        var request = new PurchaseCreateItemRequest
        {
            MedicineId = item.MedicineId,
            BatchNumber = item.BatchNumber,
            ExpiryDate = item.ExpiryDate,
            FreeQuantity = free % factor == 0 ? free / factor : free,
            FreeUnitFactor = free % factor == 0 ? factor : 1,
            UnitCostMinor = cost,
            // The price sold at today, so a price changed after the invoice is not put back.
            UnitSalePriceMinor = checked(medicine.SalePriceMinor * factor)
        };

        IReadOnlyList<PackagingBreakdownPart>? parts = null;
        if (whole && mixed is not null)
            parts = mixed;
        else if (quantity % factor != 0)
            parts = new[]
            {
                new PackagingBreakdownPart(unitName, factor, quantity / factor),
                new PackagingBreakdownPart(medicine.BaseUnitName, 1, quantity % factor)
            }.Where(p => p.Quantity > 0).ToList();

        if (parts is null)
        {
            request.Quantity = quantity / factor;
            request.PackagingUnitNameAr = unitName;
            request.PackagingFactor = factor;
        }
        else
        {
            request.Quantity = quantity;
            request.PackagingUnitNameAr = medicine.BaseUnitName;
            request.PackagingFactor = 1;
            request.PriceUnitFactor = factor;
            request.PackagingBreakdown = PackagingUnitRules.BreakdownToJson(parts);
        }

        return new PurchaseCorrectionLine(option.MedicineArabicName, request, unitName, parts);
    }
}
