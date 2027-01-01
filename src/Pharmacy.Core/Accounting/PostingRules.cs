using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;

namespace Pharmacy.Core.Accounting;

/// <summary>Pure double-entry templates. Money stays in integer minor units.</summary>
public static class PostingRules
{
    public static List<JournalLineDraft> Sale(
        long subtotalMinor,
        long discountMinor,
        long netMinor,
        long cogsMinor,
        string? customerId)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Receivables, netMinor, 0, partyType: customerId is null ? null : "Customer", partyId: customerId, memo: "صافي الفاتورة");
        Add(lines, AccountCodes.SalesDiscount, discountMinor, 0, memo: "خصم مبيعات");
        Add(lines, AccountCodes.Sales, 0, subtotalMinor, memo: "مبيعات أدوية");
        Add(lines, AccountCodes.Cogs, cogsMinor, 0, memo: "تكلفة البضاعة");
        Add(lines, AccountCodes.Inventory, 0, cogsMinor, memo: "صرف مخزون");
        return Compact(lines);
    }

    public static List<JournalLineDraft> SalePayment(long amountMinor, string method, string? customerId, string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, MoneyAccount(method, moneyAccountCode), amountMinor, 0, method, customerId is null ? null : "Customer", customerId, "تحصيل بيع");
        Add(lines, AccountCodes.Receivables, 0, amountMinor, method, customerId is null ? null : "Customer", customerId, "تخفيض ذمم العملاء");
        return Compact(lines);
    }

    /// <summary>
    /// Foreign money received at its base value. What exceeds the applied amount left the base cash drawer as change.
    /// </summary>
    public static List<JournalLineDraft> ForeignSalePayment(
        long amountMinor, long changeMinor, long foreignMinor, string method, string? customerId, string moneyAccountCode, string? changeAccountCode)
    {
        var lines = new List<JournalLineDraft>();
        var party = customerId is null ? null : "Customer";
        Add(lines, moneyAccountCode, checked(amountMinor + changeMinor), 0, method, party, customerId, "تحصيل بيع");
        Add(lines, AccountCodes.Receivables, 0, amountMinor, method, party, customerId, "تخفيض ذمم العملاء");
        Add(lines, changeAccountCode ?? AccountCodes.Cash, 0, changeMinor, PaymentMethods.Cash, memo: "باقٍ للعميل");
        return WithForeign(Compact(lines), moneyAccountCode, foreignMinor);
    }

    public static List<JournalLineDraft> Reverse(IReadOnlyList<JournalLineDraft> original)
    {
        return original.Select(line => new JournalLineDraft
        {
            AccountCode = line.AccountCode,
            DebitMinor = line.CreditMinor,
            CreditMinor = line.DebitMinor,
            PaymentMethod = line.PaymentMethod,
            PartyType = line.PartyType,
            PartyId = line.PartyId,
            Memo = line.Memo,
            CurrencyCode = line.CurrencyCode,
            ForeignMinor = -line.ForeignMinor
        }).ToList();
    }

    public static List<JournalLineDraft> PreCutoverVoid(long netMinor, long cogsMinor, string? customerId)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.PriorPeriod, netMinor, 0, memo: "إلغاء فاتورة سابقة للقطع");
        Add(lines, AccountCodes.Receivables, 0, netMinor, partyType: customerId is null ? null : "Customer", partyId: customerId);
        Add(lines, AccountCodes.Inventory, cogsMinor, 0, memo: "إعادة مخزون");
        Add(lines, AccountCodes.PriorPeriod, 0, cogsMinor, memo: "عكس تكلفة فترة سابقة");
        return Compact(lines);
    }

    public static List<JournalLineDraft> SaleReturn(
        long merchandiseMinor,
        long debtCancelledMinor,
        long refundMinor,
        string? refundMethod,
        long cogsReversedMinor,
        string? customerId,
        string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.SalesReturns, merchandiseMinor, 0, memo: "مردودات مبيعات");
        Add(lines, AccountCodes.Receivables, 0, debtCancelledMinor, partyType: customerId is null ? null : "Customer", partyId: customerId, memo: "إلغاء دين");
        if (refundMinor > 0)
        {
            var method = refundMethod ?? PaymentMethods.Other;
            Add(lines, MoneyAccount(method, moneyAccountCode), 0, refundMinor, method, memo: "رد مبلغ للعميل");
        }

        Add(lines, AccountCodes.Inventory, cogsReversedMinor, 0, memo: "إعادة مخزون قابل للبيع");
        Add(lines, AccountCodes.Cogs, 0, cogsReversedMinor, memo: "عكس تكلفة");
        return Compact(lines);
    }

    public static List<JournalLineDraft> QuickSaleReturn(
        long merchandiseMinor,
        long debtCancelledMinor,
        long refundMinor,
        string? refundMethod,
        long cogsReversedMinor,
        string? customerId,
        string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.SalesReturns, merchandiseMinor, 0, memo: "مردودات مبيعات");
        Add(
            lines,
            AccountCodes.Receivables,
            0,
            debtCancelledMinor,
            partyType: customerId is null ? null : "Customer",
            partyId: customerId,
            memo: "خصم من دين العميل");
        if (refundMinor > 0)
        {
            var method = refundMethod ?? PaymentMethods.Other;
            Add(lines, MoneyAccount(method, moneyAccountCode), 0, refundMinor, method, memo: "رد مبلغ للعميل");
        }

        Add(lines, AccountCodes.Inventory, cogsReversedMinor, 0, memo: "إعادة مخزون قابل للبيع");
        Add(lines, AccountCodes.Cogs, 0, cogsReversedMinor, memo: "عكس تكلفة");
        return Compact(lines);
    }

    /// <param name="netMinor">Invoice value after its discount: the discount lowers the stock cost and is no income of its own.</param>
    /// <param name="costRoundingMinor">
    /// Value that per-حبة batch costs cannot carry (see PurchaseReceivingRules.CostRounding and MergedCost). A tiny invoice
    /// added to a large batch can round away more than its own value; the stock value then drops.
    /// </param>
    public static List<JournalLineDraft> Purchase(long netMinor, string? supplierId, long costRoundingMinor = 0)
    {
        if (costRoundingMinor < 0)
            throw new ArgumentException("فرق تقريب التكلفة غير صالح.", nameof(costRoundingMinor));
        var lines = new List<JournalLineDraft>();
        var stocked = netMinor - costRoundingMinor;
        Add(lines, AccountCodes.Inventory, Math.Max(0, stocked), Math.Max(0, -stocked), memo: "استلام مخزون");
        Add(lines, AccountCodes.Cogs, costRoundingMinor, 0, memo: "فرق تقريب تكلفة الحبة");
        Add(lines, AccountCodes.Payables, 0, netMinor, partyType: supplierId is null ? null : "Supplier", partyId: supplierId, memo: "ذمم موردين");
        return Compact(lines);
    }

    public static List<JournalLineDraft> PurchasePayment(long amountMinor, string method, string? supplierId, string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Payables, amountMinor, 0, method, supplierId is null ? null : "Supplier", supplierId, "سداد مورد");
        Add(lines, MoneyAccount(method, moneyAccountCode), 0, amountMinor, method, memo: "خروج مبلغ للمورد");
        return Compact(lines);
    }

    public static List<JournalLineDraft> PurchaseReturn(
        long merchandiseMinor,
        long debtCancelledMinor,
        long refundMinor,
        string? refundMethod,
        long stockCostMinor,
        string? supplierId,
        string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Payables, debtCancelledMinor, 0, partyType: supplierId is null ? null : "Supplier", partyId: supplierId, memo: "إلغاء دين مورد");
        if (refundMinor > 0 && refundMethod == PaymentMethods.SupplierCredit)
        {
            Add(lines, AccountCodes.SupplierCredits, refundMinor, 0, partyType: supplierId is null ? null : "Supplier", partyId: supplierId, memo: "رصيد لي عند المورد");
        }
        else if (refundMinor > 0)
        {
            var method = refundMethod ?? PaymentMethods.Other;
            Add(lines, MoneyAccount(method, moneyAccountCode), refundMinor, 0, method, memo: "استرداد من المورد");
        }

        Add(lines, AccountCodes.Inventory, 0, stockCostMinor, memo: "إخراج مخزون مرتجع");
        var settled = JournalValidator.Add(debtCancelledMinor, refundMinor);
        var difference = stockCostMinor - settled;
        if (difference > 0)
            Add(lines, AccountCodes.PurchaseDiscount, difference, 0, memo: "فرق خصم مرتجع مشتريات");
        else if (difference < 0)
            Add(lines, AccountCodes.PurchaseDiscount, 0, -difference, memo: "فرق خصم مرتجع مشتريات");

        _ = merchandiseMinor;
        return Compact(lines);
    }

    public static List<JournalLineDraft> StockChange(int quantityDelta, long unitCostMinor, string movementType)
    {
        var value = JournalValidator.Multiply(unitCostMinor, Math.Abs(quantityDelta));
        var lines = new List<JournalLineDraft>();
        if (value == 0 || quantityDelta == 0)
            return lines;

        if (quantityDelta > 0)
        {
            Add(lines, AccountCodes.Inventory, value, 0, memo: "زيادة مخزون");
            Add(lines, AccountCodes.InventoryGain, 0, value, memo: "أرباح فروقات المخزون");
        }
        else
        {
            var expense = StockWriteOffRules.IsWriteOff(movementType)
                ? AccountCodes.UnsellableLoss
                : AccountCodes.InventoryShortage;
            Add(lines, expense, value, 0, memo: "نقص مخزون");
            Add(lines, AccountCodes.Inventory, 0, value, memo: "صرف مخزون");
        }

        return Compact(lines);
    }

    /// <summary>Real cost minus the estimate the sale was posted with; negative when the real cost is lower.</summary>
    public static List<JournalLineDraft> ShortageCostDifference(long differenceMinor)
    {
        var value = Math.Abs(differenceMinor);
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Cogs, differenceMinor > 0 ? value : 0, differenceMinor > 0 ? 0 : value, memo: "فرق تكلفة بضاعة مباعة");
        Add(lines, AccountCodes.Inventory, differenceMinor > 0 ? 0 : value, differenceMinor > 0 ? value : 0, memo: "فرق تكلفة مخزون");
        return Compact(lines);
    }

    public static List<JournalLineDraft> ReceiptVoucher(long amountMinor, string method, string incomeAccountCode, string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, MoneyAccount(method, moneyAccountCode), amountMinor, 0, method, memo: "سند قبض");
        Add(lines, incomeAccountCode, 0, amountMinor, method, memo: "إيراد سند قبض");
        return Compact(lines);
    }

    public static List<JournalLineDraft> PaymentVoucher(long amountMinor, string method, string expenseAccountCode, string? moneyAccountCode = null)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, expenseAccountCode, amountMinor, 0, method, memo: "سند صرف");
        Add(lines, MoneyAccount(method, moneyAccountCode), 0, amountMinor, method, memo: "خروج من وسيلة الدفع");
        return Compact(lines);
    }

    public static List<JournalLineDraft> Transfer(long amountMinor, bool cashToBank)
    {
        var lines = new List<JournalLineDraft>();
        if (cashToBank)
        {
            Add(lines, AccountCodes.Bank, amountMinor, 0, PaymentMethods.BankTransfer, memo: "إيداع بنكي");
            Add(lines, AccountCodes.Cash, 0, amountMinor, PaymentMethods.Cash, memo: "خروج من الصندوق");
        }
        else
        {
            Add(lines, AccountCodes.Cash, amountMinor, 0, PaymentMethods.Cash, memo: "سحب إلى الصندوق");
            Add(lines, AccountCodes.Bank, 0, amountMinor, PaymentMethods.BankTransfer, memo: "خروج من البنك");
        }

        return Compact(lines);
    }

    public static List<JournalLineDraft> Reconciliation(long differenceMinor)
    {
        var lines = new List<JournalLineDraft>();
        if (differenceMinor < 0)
        {
            var shortage = -differenceMinor;
            Add(lines, AccountCodes.CashShort, shortage, 0, PaymentMethods.Cash, memo: "عجز الصندوق");
            Add(lines, AccountCodes.Cash, 0, shortage, PaymentMethods.Cash, memo: "تسوية عجز");
        }
        else if (differenceMinor > 0)
        {
            Add(lines, AccountCodes.Cash, differenceMinor, 0, PaymentMethods.Cash, memo: "تسوية زيادة");
            Add(lines, AccountCodes.CashOver, 0, differenceMinor, PaymentMethods.Cash, memo: "زيادة الصندوق");
        }

        return Compact(lines);
    }

    public static List<JournalLineDraft> CustomerOpeningDebt(long amountMinor, string customerId)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Receivables, amountMinor, 0, partyType: "Customer", partyId: customerId, memo: "دين افتتاحي للعميل");
        Add(lines, AccountCodes.OpeningEquity, 0, amountMinor, memo: "دين افتتاحي للعميل");
        return Compact(lines);
    }

    public static List<JournalLineDraft> SupplierOpeningBalance(long amountMinor, string supplierId)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.OpeningEquity, amountMinor, 0, memo: "رصيد افتتاحي للمورد");
        Add(lines, AccountCodes.Payables, 0, amountMinor, partyType: "Supplier", partyId: supplierId, memo: "رصيد افتتاحي للمورد");
        return Compact(lines);
    }

    /// <summary>Positive: debit the account / credit opening equity. Negative: the reverse. Zero: no lines.</summary>
    public static List<JournalLineDraft> FinancialAccountOpening(string accountCode, long openingMinor)
    {
        var lines = new List<JournalLineDraft>();
        if (openingMinor > 0)
        {
            Add(lines, accountCode, openingMinor, 0, memo: "رصيد افتتاحي");
            Add(lines, AccountCodes.OpeningEquity, 0, openingMinor, memo: "رصيد افتتاحي");
        }
        else if (openingMinor < 0)
        {
            Add(lines, AccountCodes.OpeningEquity, -openingMinor, 0, memo: "رصيد افتتاحي");
            Add(lines, accountCode, 0, -openingMinor, memo: "رصيد افتتاحي");
        }

        return Compact(lines);
    }

    /// <summary>
    /// Transfer where at least one side is foreign. <paramref name="baseMinor"/> is what enters the destination;
    /// posting takes the source out at its own cost and books the difference.
    /// </summary>
    public static List<JournalLineDraft> CurrencyTransfer(
        string fromCode, string fromMethod, long? foreignOut,
        string toCode, string toMethod, long? foreignIn,
        long baseMinor)
    {
        var lines = FinancialTransfer(fromCode, fromMethod, toCode, toMethod, baseMinor);
        if (foreignOut is { } sent)
            WithForeign(lines, fromCode, sent);
        if (foreignIn is { } received)
            WithForeign(lines, toCode, received);
        return lines;
    }

    /// <summary>
    /// Clears a supplier debt carried at <paramref name="releasedMinor"/> with a different base amount: paying less than
    /// the debt was recorded at is a gain, paying more is a loss.
    /// </summary>
    public static List<JournalLineDraft> SettleForeignDebt(
        long releasedMinor, long paidBaseMinor, string method, string? supplierId, string moneyAccountCode)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Payables, releasedMinor, 0, partyType: supplierId is null ? null : "Supplier", partyId: supplierId, memo: "سداد مورد");
        Add(lines, moneyAccountCode, 0, paidBaseMinor, method, memo: "سداد مورد");
        if (releasedMinor != paidBaseMinor)
            lines.Add(ExchangeDifference(releasedMinor - paidBaseMinor));
        return Compact(lines);
    }

    /// <summary>
    /// Pays a supplier debt out of what the supplier holds for the pharmacy. The two may have been recorded at different rates;
    /// no money account moves.
    /// </summary>
    public static List<JournalLineDraft> SupplierCreditPayment(long releasedDebtMinor, long releasedCreditMinor, string supplierId)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, AccountCodes.Payables, releasedDebtMinor, 0, partyType: "Supplier", partyId: supplierId, memo: "سداد مورد");
        Add(lines, AccountCodes.SupplierCredits, 0, releasedCreditMinor, partyType: "Supplier", partyId: supplierId, memo: "خصم من رصيد عند المورد");
        if (releasedDebtMinor != releasedCreditMinor)
            lines.Add(ExchangeDifference(releasedDebtMinor - releasedCreditMinor));
        return Compact(lines);
    }

    /// <summary>The supplier hands over credit carried at <paramref name="releasedMinor"/>; receiving more is a gain.</summary>
    public static List<JournalLineDraft> SupplierCreditReceipt(
        long releasedMinor, long receivedBaseMinor, string method, string supplierId, string moneyAccountCode)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, moneyAccountCode, receivedBaseMinor, 0, method, memo: "استلام رصيد من مورد");
        Add(lines, AccountCodes.SupplierCredits, 0, releasedMinor, partyType: "Supplier", partyId: supplierId, memo: "استلام رصيد من مورد");
        if (releasedMinor != receivedBaseMinor)
            lines.Add(ExchangeDifference(receivedBaseMinor - releasedMinor));
        return Compact(lines);
    }

    /// <summary>One line on the exchange gain (positive) or loss (negative) account.</summary>
    public static JournalLineDraft ExchangeDifference(long gainMinor) => gainMinor > 0
        ? new JournalLineDraft { AccountCode = AccountCodes.ExchangeGain, CreditMinor = gainMinor, Memo = "ربح فرق صرف" }
        : new JournalLineDraft { AccountCode = AccountCodes.ExchangeLoss, DebitMinor = -gainMinor, Memo = "خسارة فرق صرف" };

    /// <summary>Marks the lines of one account with their foreign amount, signed by side.</summary>
    public static List<JournalLineDraft> WithForeign(List<JournalLineDraft> lines, string accountCode, long foreignMinor)
    {
        foreach (var line in lines.Where(l => l.AccountCode == accountCode))
            line.ForeignMinor = line.DebitMinor > 0 ? foreignMinor : -foreignMinor;
        return lines;
    }

    /// <summary>Shortage or surplus of a foreign cash account, already valued in the base currency.</summary>
    public static List<JournalLineDraft> ForeignReconciliation(string accountCode, long foreignDifference, long baseMinor)
    {
        var lines = new List<JournalLineDraft>();
        if (foreignDifference < 0)
        {
            Add(lines, AccountCodes.CashShort, baseMinor, 0, PaymentMethods.Cash, memo: "عجز الصندوق");
            Add(lines, accountCode, 0, baseMinor, PaymentMethods.Cash, memo: "تسوية عجز");
        }
        else
        {
            Add(lines, accountCode, baseMinor, 0, PaymentMethods.Cash, memo: "تسوية زيادة");
            Add(lines, AccountCodes.CashOver, 0, baseMinor, PaymentMethods.Cash, memo: "زيادة الصندوق");
        }
        return WithForeign(Compact(lines), accountCode, Math.Abs(foreignDifference));
    }

    /// <summary>
    /// Approved shift handover in one currency. Values are in the base currency; the foreign amounts travel beside them.
    /// </summary>
    public static List<JournalLineDraft> ShiftHandover(
        string boxCode, string mainCode, long bookMinor, long receivedMinor, long? foreignBook, long? foreignReceived)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, mainCode, receivedMinor, 0, PaymentMethods.Cash, memo: "استلام من وردية كاشير");
        Add(lines, boxCode, 0, bookMinor, PaymentMethods.Cash, memo: "تسليم وردية كاشير");
        Add(lines, AccountCodes.CashShort, Math.Max(0, bookMinor - receivedMinor), 0, PaymentMethods.Cash, memo: "عجز وردية كاشير");
        Add(lines, AccountCodes.CashOver, 0, Math.Max(0, receivedMinor - bookMinor), PaymentMethods.Cash, memo: "زيادة وردية كاشير");
        if (foreignReceived is { } received)
            WithForeign(lines, mainCode, received);
        if (foreignBook is { } book)
            WithForeign(lines, boxCode, book);
        return Compact(lines);
    }

    /// <summary>Asset-to-asset move: debit destination, credit source. Never touches income or expense.</summary>
    public static List<JournalLineDraft> FinancialTransfer(
        string fromAccountCode,
        string fromMethod,
        string toAccountCode,
        string toMethod,
        long amountMinor)
    {
        var lines = new List<JournalLineDraft>();
        Add(lines, toAccountCode, amountMinor, 0, toMethod, memo: "تحويل وارد");
        Add(lines, fromAccountCode, 0, amountMinor, fromMethod, memo: "تحويل صادر");
        return Compact(lines);
    }

    public static List<JournalLineDraft> Opening(
        long cashMinor,
        long receivablesMinor,
        long inventoryMinor,
        long payablesMinor)
    {
        var lines = new List<JournalLineDraft>();
        AddSignedAsset(lines, AccountCodes.Cash, cashMinor, PaymentMethods.Cash);
        AddSignedAsset(lines, AccountCodes.Receivables, receivablesMinor, null);
        AddSignedAsset(lines, AccountCodes.Inventory, inventoryMinor, null);
        if (payablesMinor > 0)
            Add(lines, AccountCodes.Payables, 0, payablesMinor, memo: "ذمم موردين افتتاحية");
        else if (payablesMinor < 0)
            Add(lines, AccountCodes.Payables, -payablesMinor, 0, memo: "ذمم موردين افتتاحية");

        long debit = lines.Sum(l => l.DebitMinor);
        long credit = lines.Sum(l => l.CreditMinor);
        var plug = debit - credit;
        if (plug > 0)
            Add(lines, AccountCodes.OpeningEquity, 0, plug, memo: "رصيد افتتاحي");
        else if (plug < 0)
            Add(lines, AccountCodes.OpeningEquity, -plug, 0, memo: "رصيد افتتاحي");

        return Compact(lines);
    }

    private static string MoneyAccount(string method, string? moneyAccountCode) =>
        string.IsNullOrWhiteSpace(moneyAccountCode)
            ? AccountCodes.ForPaymentMethod(method)
            : moneyAccountCode.Trim();

    private static void AddSignedAsset(List<JournalLineDraft> lines, string account, long amount, string? method)
    {
        if (amount > 0)
            Add(lines, account, amount, 0, method, memo: "رصيد افتتاحي");
        else if (amount < 0)
            Add(lines, account, 0, -amount, method, memo: "رصيد افتتاحي");
    }

    private static void Add(
        List<JournalLineDraft> lines,
        string account,
        long debit,
        long credit,
        string? method = null,
        string? partyType = null,
        string? partyId = null,
        string? memo = null)
    {
        if (debit == 0 && credit == 0)
            return;
        lines.Add(new JournalLineDraft
        {
            AccountCode = account,
            DebitMinor = debit,
            CreditMinor = credit,
            PaymentMethod = method,
            PartyType = partyType,
            PartyId = partyId,
            Memo = memo
        });
    }

    private static List<JournalLineDraft> Compact(List<JournalLineDraft> lines) =>
        lines.Where(l => l.DebitMinor > 0 || l.CreditMinor > 0).ToList();
}
