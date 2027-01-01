using System.Globalization;
using System.Text.RegularExpressions;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

/// <summary>What each document says. Amounts are printed as stored; nothing is recalculated here.</summary>
public static partial class PrintDocuments
{
    // ── Invoices ────────────────────────────────────────────────────────────

    public static PrintSheet Sale(Sale sale, PrintContext context)
    {
        var cur = context.Settings.CurrencySymbol;
        var voided = sale.Status == SaleStatuses.Voided;
        return Receipt("فاتورة بيع", "رقم الفاتورة", sale.InvoiceNumber, context) with
        {
            Banner = voided ? "فاتورة ملغاة" : null,
            BannerDetail = voided
                ? string.Join("\n", new[] { sale.VoidReason, Date("تاريخ الإلغاء: ", sale.VoidedAtUtc) }.Where(t => !string.IsNullOrWhiteSpace(t)))
                : null,
            ClosingMessage = context.Settings.ReceiptFooter,
            Blocks =
            [
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(sale.SaleDateUtc)),
                    new("العميل", string.IsNullOrWhiteSpace(sale.CustomerName) ? "عميل نقدي" : HumanIdRules.FormatNameWithCode(sale.CustomerName, sale.CustomerCode)),
                    new("الصيدلي", Person(sale.CashierFullName, sale.CashierCode))
                ]),
                ItemTable(sale.Items
                    .GroupBy(i => new { i.MedicineId, i.MedicineArabicName, i.UnitPriceMinor, i.PackagingUnitNameAr, i.PackagingFactor })
                    .Select(g => ItemRow(g.Key.MedicineArabicName, g.Sum(i => i.Quantity), g.Sum(i => i.PackagingQty ?? 0),
                        g.Key.PackagingFactor, g.Key.PackagingUnitNameAr, g.Key.UnitPriceMinor, g.Sum(i => i.LineTotalMinor)))),
                new PrintSplit(
                    new PrintFields(
                    [
                        .. SaleReceiptPaymentLines.Lines(sale).Select(l => new PrintField(l.Label.TrimEnd(':'), l.Value)),
                        new("حالة الدفع", SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus), Strong: true)
                    ]),
                    new PrintTotals(
                        [
                            new("المجموع الفرعي", Money.Format(sale.SubtotalMinor, cur)),
                            new("الخصم", Positive(sale.DiscountMinor, cur))
                        ],
                        new("الإجمالي الصافي", Money.Format(sale.NetTotalMinor, cur)),
                        [
                            new("المدفوع", Money.Format(sale.PaidAmountMinor, cur)),
                            new("الباقي للعميل", Positive(sale.ChangeAmountMinor, cur)),
                            new("أُلغي بالمرتجعات", Positive(Math.Min(sale.RemainingMinor, sale.ReturnDebtCancelledMinor), cur)),
                            new("المستحق على العميل", Positive(sale.CollectibleRemainingMinor, cur), Strong: true)
                        ]))
            ]
        };
    }

    public static PrintSheet Purchase(Purchase purchase, PrintContext context)
    {
        var cur = purchase.CurrencyCode ?? context.Settings.CurrencySymbol;
        var lines = purchase.Items.Select(i => (Item: i, Total: purchase.IsForeign ? i.ForeignLineTotalMinor ?? 0 : i.LineTotalMinor)).ToList();
        var hasFree = purchase.Items.Any(i => i.FreeQuantity > 0);
        // A cost is shown only where it explains the line total: free goods and foreign invoices store another figure.
        bool Explains(PurchaseItem i) => !purchase.IsForeign && i.PurchasedQuantity > 0
            && Math.Abs(Price(i) * i.PurchasedQuantity - i.LineTotalMinor) <= i.PurchasedQuantity;
        // The stored cost is after the invoice discount; the paper shows the discount on its own line, so it prints the invoice price.
        long Price(PurchaseItem i) => purchase.DiscountMinor > 0 && i.FreeQuantity == 0 ? i.LineTotalMinor / i.PurchasedQuantity : i.UnitCostMinor;
        var hasCost = purchase.Items.Any(Explains);
        return OfficePaper("فاتورة مشتريات", "رقم الفاتورة", purchase.InvoiceNumber, context) with
        {
            Blocks =
            [
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(purchase.PurchaseDateUtc)),
                    new("المورد", Person(purchase.SupplierName, purchase.SupplierCode) ?? "—"),
                    new("فاتورة المورد", purchase.SupplierInvoiceRef),
                    new("سجّلها", Person(purchase.RecordedByFullName, purchase.RecordedByCode)),
                    new("سعر الصرف", purchase.IsForeign ? ExchangeRules.RateText(purchase.ExchangeRate ?? 0) : null)
                ]),
                new PrintTable(
                    [
                        new("الصنف", 3), new("التشغيلة", 1.1f), new("الصلاحية", 1.2f), new(hasFree ? "المشترى" : "الكمية", 1),
                        .. hasFree ? [new("المجاني", 1)] : Array.Empty<PrintColumn>(),
                        .. hasCost ? [new("السعر", 1, WideOnly: true)] : Array.Empty<PrintColumn>(),
                        new("الإجمالي", 1.2f, Strong: true)
                    ],
                    lines.Select(l => (IReadOnlyList<string>)
                    [
                        l.Item.MedicineArabicName, Text(l.Item.BatchNumber), Text(l.Item.ExpiryDate),
                        l.Item.PurchasedQuantity == 0 ? "—"
                            : Quantity(l.Item.PurchasedQuantity, l.Item.PackagingQty ?? 0, l.Item.PackagingFactor, l.Item.PackagingUnitNameAr).Text,
                        .. hasFree ? [FreeQuantity(l.Item)] : Array.Empty<string>(),
                        .. hasCost ? [Explains(l.Item) ? Money.FormatPlain(Price(l.Item) * Quantity(l.Item.PurchasedQuantity,
                            l.Item.PackagingQty ?? 0, l.Item.PackagingFactor, l.Item.PackagingUnitNameAr).PerUnit, null) : "—"] : Array.Empty<string>(),
                        Money.FormatPlain(l.Total, null)
                    ]).ToList()),
                new PrintSplit(
                    new PrintFields(
                    [
                        .. Payment("طريقة الدفع", purchase.PaidAmountMinor, purchase.PaymentMethod, purchase.FinancialAccountId,
                            purchase.FinancialAccountCode, purchase.FinancialAccountNameAr, purchase.FinancialAccountIsActive),
                        new(purchase.IsCancelled || purchase.IsFullyReturned ? "حالة الفاتورة" : "حالة الدفع", PurchaseReceivingRules.DescribeStatus(purchase), Strong: true)
                    ]),
                    new PrintTotals(
                        [
                            // The stored discount is in the base currency, so it is shown only on invoices in that currency.
                            new("المجموع الفرعي", purchase.IsForeign || purchase.DiscountMinor <= 0 ? null : Money.Format(purchase.TotalCostMinor + purchase.DiscountMinor, cur)),
                            new("الخصم", purchase.IsForeign ? null : Positive(purchase.DiscountMinor, cur))
                        ],
                        new("الإجمالي الصافي", Money.Format(purchase.NativeTotalMinor, cur)),
                        [
                            new("المدفوع", Money.Format(purchase.NativePaidMinor, cur)),
                            new("أُلغي بالمرتجعات", Positive(purchase.NativeDebtCancelledMinor, cur)),
                            new("المتبقي للمورد", Positive(purchase.NativeRemainingMinor, cur), Strong: true)
                        ])),
                .. Notes(purchase.Notes),
                new PrintSignatures(["المستلم", "المحاسب"])
            ]
        };
    }

    private static string FreeQuantity(PurchaseItem item) => item.FreeQuantity == 0 ? "—"
        : Quantity(item.FreeQuantity, item.FreeQuantity / Math.Max(1, item.PackagingFactor), item.PackagingFactor, item.PackagingUnitNameAr).Text;

    // ── Returns ─────────────────────────────────────────────────────────────

    public static PrintSheet SaleReturn(ReturnReceiptDocument document, PrintContext context)
    {
        var cur = context.Settings.CurrencySymbol;
        return Receipt(document.IsQuick ? "سند مرتجع سريع" : "سند مرتجع", "رقم المرتجع", document.ReturnNumber, context) with
        {
            Blocks =
            [
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(document.ReturnDateUtc)),
                    new("فاتورة أصلية", document.InvoiceNumber),
                    new("العميل", HumanIdRules.FormatNameWithCode(document.CustomerName, document.CustomerCode)),
                    new("سجّله", HumanIdRules.FormatNameWithCode(document.RecordedByName, document.RecordedByCode))
                ]),
                .. string.IsNullOrWhiteSpace(document.AllocationNote) ? Array.Empty<PrintBlock>() : [new PrintNote(document.AllocationNote)],
                new PrintTable(
                    [new("الصنف", 3), new("التشغيلة", 1), new("الصلاحية", 1.1f), new("الكمية", 0.9f, Strong: true), new("الحالة", 1.3f), new("السبب", 0.8f)],
                    document.Lines.Select(l => (IReadOnlyList<string>)
                    [
                        l.MedicineName, Text(l.BatchNumber), Text(l.ExpiryDate), $"{l.Quantity} حبة",
                        l.Disposition == SaleReturnDispositions.Resellable ? "قابلة للبيع" : "غير قابلة للبيع",
                        ReasonLabel(l.WriteOffReason)
                    ]).ToList()),
                new PrintSplit(
                    new PrintFields([.. Payment("طريقة الرد", document.RefundMinor, document.RefundMethod, document.FinancialAccountId,
                        document.FinancialAccountCode, document.FinancialAccountNameAr, document.FinancialAccountIsActive)]),
                    document.IsQuick
                        ? new PrintTotals(
                            [
                                new("قيمة المرتجع", Money.Format(document.MerchandiseValueMinor, cur)),
                                new("المبلغ المخصوم من الدين", Money.Format(document.DebtCancelledMinor, cur))
                            ],
                            new("المبلغ النقدي المسترد", Money.Format(document.RefundMinor, cur)),
                            [new("الدين المتبقي", Money.Format(document.RemainingDebtMinor, cur), Strong: true)])
                        : RefundTotals(document.MerchandiseValueMinor, document.DebtCancelledMinor, document.RefundMinor, cur)),
                new PrintSignatures(["المستلم", "الموظف"])
            ]
        };
    }

    public static PrintSheet PurchaseReturn(PurchaseReturnReceiptDocument document, PrintContext context) =>
        OfficePaper("سند مرتجع مشتريات", "رقم المرتجع", document.ReturnNumber, context) with
        {
            Blocks =
            [
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(document.ReturnDateUtc)),
                    new("فاتورة المشتريات", document.PurchaseNumber),
                    new("المورد", HumanIdRules.FormatNameWithCode(document.SupplierName, document.SupplierCode)),
                    new("سجّله", HumanIdRules.FormatNameWithCode(document.RecordedByName, document.RecordedByCode))
                ]),
                new PrintTable(
                    [new("الصنف", 3), new("التشغيلة", 1.2f), new("الصلاحية", 1.2f), new("الكمية", 1, Strong: true)],
                    document.Lines.Select(l => (IReadOnlyList<string>)
                        [l.MedicineName, Text(l.BatchNumber), Text(l.ExpiryDate), l.QuantityText]).ToList()),
                new PrintSplit(
                    new PrintFields(document.KeptCreditMinor > 0
                        ?
                        [
                            new("المستلم الآن", Money.Format(document.ReceivedNowMinor, document.CreditCurrencyCode ?? context.Settings.CurrencySymbol)),
                            new("الباقي لنا عند المورد", Money.Format(document.KeptCreditMinor, document.CreditCurrencyCode ?? context.Settings.CurrencySymbol))
                        ]
                        : [.. Payment("طريقة الرد", document.RefundMinor, document.RefundMethod, document.FinancialAccountId,
                            document.FinancialAccountCode, document.FinancialAccountNameAr, document.FinancialAccountIsActive)]),
                    RefundTotals(document.MerchandiseValueMinor, document.DebtCancelledMinor, document.RefundMinor, context.Settings.CurrencySymbol)),
                new PrintSignatures(["مندوب المورد", "المسؤول"])
            ]
        };

    private static PrintTotals RefundTotals(long value, long debt, long refund, string cur) => new(
        [new("قيمة البضاعة", Money.Format(value, cur)), new("إلغاء الدين", Money.Format(debt, cur))],
        new("المبلغ المرتجع", Money.Format(refund, cur)), []);

    // ── Financial receipts ──────────────────────────────────────────────────

    public static PrintSheet Voucher(CashVoucherReceiptDocument document, PrintContext context)
    {
        var reversed = !string.IsNullOrWhiteSpace(document.ReversalReason);
        var title = reversed ? "سند عكسي" : document.VoucherType switch
        {
            CashVoucherTypes.Payment => "سند صرف",
            CashVoucherTypes.Transfer => "سند تحويل",
            _ => "سند قبض"
        };
        return OfficePaper(title, "رقم السند", document.VoucherNumber, context) with
        {
            Blocks =
            [
                Amount("المبلغ", Money.Format(document.ForeignMinor ?? document.AmountMinor, document.CurrencyCode ?? context.Settings.CurrencySymbol)),
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(document.VoucherDateUtc)),
                    new("التصنيف", document.CategoryNameAr),
                    new("الطرف", Text(document.PartyName)),
                    .. Payment("طريقة الدفع", document.AmountMinor, document.PaymentMethod, document.FinancialAccountId,
                        document.FinancialAccountCode, document.FinancialAccountNameAr, document.FinancialAccountIsActive),
                    new("سعر الصرف", document.ExchangeRate is { } rate ? ExchangeRules.RateText(rate) : null),
                    new("القيمة بالعملة الأساسية", document.ForeignMinor is null ? null : Money.Format(document.AmountMinor, context.Settings.CurrencySymbol)),
                    new("الموظف", Person(document.ResponsibleName, document.ResponsibleCode) ?? "—")
                ]),
                .. string.IsNullOrWhiteSpace(document.Description) ? Array.Empty<PrintBlock>() : [new PrintNote(document.Description, "البيان")],
                .. reversed ? [new PrintNote(document.ReversalReason!, "سبب العكس")] : Array.Empty<PrintBlock>(),
                new PrintSignatures([document.VoucherType == CashVoucherTypes.Payment ? "المستلم" : "الدافع", "أمين الصندوق"])
            ]
        };
    }

    public static PrintSheet CustomerPayment(SalePayment payment, PrintContext context)
    {
        var cur = context.Settings.CurrencySymbol;
        return OfficePaper("سند قبض من عميل", "رقم السند", payment.PaymentNumber, context) with
        {
            ClosingMessage = context.Settings.ReceiptFooter,
            Blocks =
            [
                Amount("المبلغ المقبوض", Money.Format(payment.AmountMinor, cur)),
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(payment.PaidAtUtc)),
                    new("العميل", Person(payment.CustomerName, payment.CustomerCode)),
                    .. Payment("طريقة الدفع", payment.AmountMinor, payment.PaymentMethod, payment.FinancialAccountId,
                        payment.FinancialAccountCode, payment.FinancialAccountNameAr, payment.FinancialAccountIsActive),
                    new("استُلم بعملة أجنبية", payment.ForeignMinor is { } foreign ? Money.Format(foreign, payment.CurrencyCode) : null),
                    new("سعر الصرف", payment.ForeignMinor is null ? null : ExchangeRules.RateText(payment.ExchangeRate ?? 0)),
                    new("الباقي للعميل", Positive(payment.ChangeMinor, cur)),
                    new("الموظف", payment.RecordedByFullName)
                ]),
                .. Allocations(payment.Allocations.Select(a => (a.SaleInvoiceNumber ?? "دين افتتاحي", a.AmountMinor)), cur),
                .. Notes(payment.Notes),
                new PrintSignatures(["الدافع", "المستلم"])
            ]
        };
    }

    public static PrintSheet SupplierPayment(PurchasePayment payment, PrintContext context)
    {
        var cur = context.Settings.CurrencySymbol;
        var fromCredit = payment.PaymentMethod == PaymentMethods.SupplierCredit;
        return OfficePaper(fromCredit ? "سند سداد من رصيدي عند المورد" : "سند صرف لمورد", "رقم السند", payment.PaymentNumber, context) with
        {
            Blocks =
            [
                Amount(fromCredit ? "المبلغ المخصوم من الرصيد" : "المبلغ المدفوع", Money.Format(
                    payment.IsCrossCurrency ? payment.NativePaidMinor : payment.NativeDebtMinor,
                    (payment.IsCrossCurrency ? payment.PaidCurrencyCode : payment.DebtCurrencyCode) ?? cur)),
                new PrintFields(
                [
                    new("التاريخ", UtcClock.FormatLocalDateTime(payment.PaidAtUtc)),
                    new("المورد", Person(payment.SupplierName, payment.SupplierCode)),
                    .. Payment("طريقة الدفع", payment.AmountMinor, payment.PaymentMethod, payment.FinancialAccountId,
                        payment.FinancialAccountCode, payment.FinancialAccountNameAr, payment.FinancialAccountIsActive),
                    new("سُدّد من الدين", payment.IsCrossCurrency ? Money.Format(payment.NativeDebtMinor, payment.DebtCurrencyCode ?? cur) : null),
                    new("الموظف", payment.RecordedByFullName)
                ]),
                .. Allocations(payment.Allocations.Select(a => (a.PurchaseInvoiceNumber ?? SupplierOpeningBalance.DisplayName, a.ForeignMinor ?? a.AmountMinor)), payment.DebtCurrencyCode ?? cur),
                .. Notes(payment.Notes),
                new PrintSignatures(["المستلم", "المحاسب"])
            ]
        };
    }

    public static PrintSheet Transfer(FinancialTransfer transfer, PrintContext context)
    {
        var cur = context.Settings.CurrencySymbol;
        var crossed = !ExchangeRules.SameCurrency(transfer.FromCurrencyCode, transfer.ToCurrencyCode);
        return OfficePaper("سند تحويل مالي", "رقم التحويل", transfer.TransferNumber, context) with
        {
            Banner = transfer.IsReversal ? $"عكس التحويل {transfer.ReversesTransferNumber}"
                : transfer.IsReversed ? $"تحويل معكوس ({transfer.ReversedByTransferNumber})" : null,
            BannerDetail = transfer.ReversalReason,
            Blocks =
            [
                Amount("المبلغ المحوّل", Money.Format(transfer.AmountMinor, transfer.FromCurrencyCode ?? cur)),
                new PrintFields(
                [
                    new("من حساب", HumanIdRules.FormatNameWithCode(transfer.FromAccountName, transfer.FromAccountCode), Strong: true),
                    new("إلى حساب", HumanIdRules.FormatNameWithCode(transfer.ToAccountName, transfer.ToAccountCode), Strong: true),
                    new("المبلغ الواصل", crossed ? Money.Format(transfer.ReceivedMinor, transfer.ToCurrencyCode ?? cur) : null),
                    new("سعر الصرف", crossed && transfer.ExchangeRate is { } rate ? ExchangeRules.RateText(rate) : null),
                    new("التاريخ", transfer.BusinessDate),
                    new("المرجع", transfer.Reference),
                    new("الموظف", transfer.ResponsibleFullName)
                ]),
                .. Notes(transfer.Notes),
                new PrintSignatures(["أعدّه", "اعتمده"])
            ]
        };
    }

    // ── Reports ─────────────────────────────────────────────────────────────

    public static PrintSheet Report(ReportTable table, PrintContext context)
    {
        var name = context.Settings.PharmacyName;
        // The pharmacy already heads the page.
        var subtitle = Clean(table.Subtitle).Replace($" - {name}", "").Replace($"{name} · ", "");
        var notes = new List<string>();
        var fields = new List<PrintField>();
        foreach (var part in table.HeaderLines.SelectMany(l => Columns().Split(Clean(l))).Where(p => p.Length > 0))
        {
            if (part.Split(": ", 2) is [var label, var value]) fields.Add(new(label, value));
            else notes.Add(part);
        }
        var signatures = new List<string>();
        foreach (var part in table.FooterLines.SelectMany(l => Columns().Split(Clean(l))).Where(p => p.Length > 0))
        {
            if (part.Split(": ", 2) is [var label, var value] && value.All(c => c == '_')) signatures.Add(label);
            else if (part != subtitle) notes.Add(part);
        }

        var (rows, totals, currency) = Amounts(table);
        if (currency is not null)
            notes.Add($"المبالغ بعملة: {currency}");

        var blocks = new List<PrintBlock>();
        if (subtitle.Length > 0) blocks.Add(new PrintNote(subtitle, ""));
        if (fields.Count > 0) blocks.Add(new PrintFields(fields));

        if (notes.Count > 0) blocks.Add(new PrintNote(string.Join("  ·  ", notes.Distinct())));
        blocks.Add(new PrintTable(
            table.Columns.Select(c => new PrintColumn(Clean(c.Header), c.WidthWeight, IsBalance(c.Header))).ToList(),
            rows, totals, table.RowHeight > ReportTable.DefaultRowHeight ? table.RowHeight : 0));
        if (signatures.Count > 0) blocks.Add(new PrintSignatures(signatures));
        return new PrintSheet(Clean(table.Title), table.Landscape || table.Columns.Count > 6 ? PrintPaper.A4Landscape : PrintPaper.A4, context) { Blocks = blocks, IsReport = true };
    }

    /// <summary>A currency shared by every amount is said once above the table instead of in every cell.</summary>
    private static (List<IReadOnlyList<string>> Rows, IReadOnlyList<string>? Totals, string? Currency) Amounts(ReportTable table)
    {
        var width = table.Columns.Count;
        List<string> Cells(IReadOnlyList<string> row) =>
            Enumerable.Range(0, width).Select(i => i < row.Count ? InternalId().Replace(Clean(row[i] ?? ""), "").TrimEnd() : "").ToList();
        var rows = table.Rows.Select(Cells).ToList();
        var totals = table.TotalsRow is { Count: > 0 } given ? Cells(given) : null;
        var all = totals is null ? rows : [.. rows, totals];
        var symbols = all.SelectMany(r => r).Select(c => MoneyCell().Match(c)).Where(m => m.Success).Select(m => m.Groups[2].Value).Distinct().ToList();
        var currency = symbols.Count == 1 ? symbols[0] : null;
        foreach (var row in all)
        {
            for (var i = 0; i < width; i++)
            {
                if (MoneyCell().Match(row[i]) is not { Success: true } money)
                    continue;
                if (currency is not null)
                    row[i] = money.Groups[1].Value;
                // An empty side reads faster than a column of zeros.
                if (money.Groups[1].Value == "0.00" && Clean(table.Columns[i].Header) is "مدين" or "دائن")
                    row[i] = "—";
            }
        }
        return (rows.ConvertAll(r => (IReadOnlyList<string>)r), totals, currency);
    }


    private static bool IsBalance(string header) => Clean(header) is "الرصيد" or "الرصيد الجاري" or "ختامي" or "الإجمالي" or "الصافي";

    private static string Clean(string text) => PopupStyle.Plain(text).Replace('\u00A0', ' ').Trim();

    // Some stored descriptions end with the record's internal id, which means nothing on paper.
    [GeneratedRegex(@"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b")]
    private static partial Regex InternalId();

    [GeneratedRegex(@"\s{3,}|\n")]
    private static partial Regex Columns();
    [GeneratedRegex(@"^(-?[\d,]+\.\d{2}) (\S.{0,9})$")]
    private static partial Regex MoneyCell();

    // ── Shared pieces ───────────────────────────────────────────────────────

    /// <summary>Invoices and vouchers that are filed or handed to a supplier. Only what the cashier hands out follows the receipt paper.</summary>
    private static PrintSheet OfficePaper(string title, string numberLabel, string number, PrintContext context) =>
        Receipt(title, numberLabel, number, context) with { Paper = PrintPaper.A4 };

    private static PrintSheet Receipt(string title, string numberLabel, string number, PrintContext context) =>
        new(title, ReceiptPrinter.ReceiptPaper(context.Settings), context)
        {
            Number = string.IsNullOrWhiteSpace(number) ? null : $"{numberLabel}: {number}"
        };

    private static PrintTotals Amount(string label, string value) => new([], new(label, value), []);

    private static PrintTable ItemTable(IEnumerable<IReadOnlyList<string>> rows) =>
        new([new("الصنف", 3), new("الكمية", 1), new("السعر", 1), new("الإجمالي", 1.1f, Strong: true)], rows.ToList());

    private static IReadOnlyList<string> ItemRow(string name, int quantity, int packs, int factor, string? unit, long unitPrice, long total)
    {
        var (text, perUnit) = Quantity(quantity, packs, factor, unit);
        return [name, text, Money.FormatPlain(unitPrice * perUnit, null), Money.FormatPlain(total, null)];
    }

    /// <summary>The quantity as it was sold. Packs are named only when they account for every piece; the price then is per pack.</summary>
    private static (string Text, int PerUnit) Quantity(int quantity, int packs, int factor, string? unit) =>
        factor > 1 && packs > 0 && packs * factor == quantity && !string.IsNullOrWhiteSpace(unit)
            ? ($"{packs} {unit}", factor)
            : ($"{quantity} حبة", 1);

    private static IEnumerable<PrintField> Payment(string label, long amount, string? method, string? accountId, string? accountCode, string? accountName, bool isActive)
    {
        if (amount <= 0)
            yield break;
        yield return new(label, SalePaymentRules.DescribePaymentMethod(method ?? ""));
        if (FinancialAccountDisplay.ReceiptAccountName(accountId, accountName, isActive) is not { Length: > 0 } account)
            yield break;
        if (account == SupplierCreditRules.AccountLabel)
            yield break;
        yield return new("الحساب المالي", account);
        yield return new("رمز الحساب", accountCode);
    }

    private static IReadOnlyList<PrintBlock> Allocations(IEnumerable<(string Document, long Amount)> allocations, string cur)
    {
        var items = allocations.Select(a => $"{a.Document} بمبلغ {Money.Format(a.Amount, cur)}").ToList();
        return items.Count == 0 ? [] : [new PrintNote(string.Join("\n", items), "سداد عن")];
    }

    private static IReadOnlyList<PrintBlock> Notes(string? notes) =>
        string.IsNullOrWhiteSpace(notes) ? [] : [new PrintNote(notes, "ملاحظات")];

    private static string? Positive(long minor, string cur) => minor > 0 ? Money.Format(minor, cur) : null;
    private static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    private static string? Person(string? name, string? code) => string.IsNullOrWhiteSpace(name) ? null : HumanIdRules.FormatNameWithCode(name, code);
    private static string? Date(string label, string? utc) => string.IsNullOrWhiteSpace(utc) ? null : label + UtcClock.FormatLocalDateTime(utc);

    private static string ReasonLabel(string? reason) => reason switch
    {
        SaleReturnWriteOffReasons.Expired => "منتهي",
        SaleReturnWriteOffReasons.Damaged => "تالف",
        SaleReturnWriteOffReasons.Unfit => "غير صالح",
        _ => "—"
    };
}
