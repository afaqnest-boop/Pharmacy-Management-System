using Pharmacy.Core.Entities;

namespace Pharmacy.Core.Accounting;

public static class AccountCodes
{
    public const string Cash = "1110";
    public const string Bank = "1120";
    public const string CardClearing = "1130";
    public const string OtherClearing = "1140";
    public const string Receivables = "1200";
    /// <summary>Supplier credit: value of returned goods the supplier has not handed back yet.</summary>
    public const string SupplierCredits = "1250";
    public const string Inventory = "1300";
    public const string Payables = "2100";
    public const string OpeningEquity = "3100";
    public const string OwnerDrawings = "3200";
    public const string PriorPeriod = "3900";
    public const string Sales = "4100";
    public const string SalesDiscount = "4110";
    public const string SalesReturns = "4120";
    public const string ServiceIncome = "4200";
    public const string InventoryGain = "4300";
    public const string PurchaseDiscount = "4400";
    public const string OtherIncome = "4900";
    public const string CashOver = "4950";
    public const string ExchangeGain = "4960";
    public const string Cogs = "5100";
    public const string UnsellableLoss = "5150";
    public const string InventoryShortage = "5160";
    public const string Rent = "5210";
    public const string Salaries = "5220";
    public const string Electricity = "5230";
    public const string Water = "5240";
    public const string Internet = "5250";
    public const string Cleaning = "5260";
    public const string Maintenance = "5270";
    public const string Transport = "5280";
    public const string OtherExpense = "5290";
    public const string CashShort = "5900";
    public const string ExchangeLoss = "5910";

    public static string ForPaymentMethod(string? method) => method switch
    {
        PaymentMethods.Cash => Cash,
        PaymentMethods.Card => CardClearing,
        PaymentMethods.BankTransfer => Bank,
        _ => OtherClearing
    };
}

public static class AccountTypes
{
    public const string Asset = "Asset";
    public const string Liability = "Liability";
    public const string Equity = "Equity";
    public const string Revenue = "Revenue";
    public const string ContraRevenue = "ContraRevenue";
    public const string Expense = "Expense";
}

public static class AccountSides
{
    public const string Debit = "Debit";
    public const string Credit = "Credit";
}

public static class JournalSourceTypes
{
    public const string Sale = "Sale";
    public const string SalePayment = "SalePayment";
    public const string SaleVoid = "SaleVoid";
    public const string SaleReturn = "SaleReturn";
    public const string QuickSaleReturn = "QuickSaleReturn";
    public const string Purchase = "Purchase";
    public const string PurchasePayment = "PurchasePayment";
    public const string PurchaseReturn = "PurchaseReturn";
    public const string StockMovement = "StockMovement";
    public const string CashVoucher = "CashVoucher";
    public const string CashReconciliation = "CashReconciliation";
    public const string Opening = "Opening";
    public const string CustomerOpeningDebt = "CustomerOpeningDebt";
    public const string SupplierOpeningBalance = "SupplierOpeningBalance";
    public const string FinancialAccountOpening = "FinancialAccountOpening";
    public const string FinancialTransfer = "FinancialTransfer";
    public const string ShiftHandover = "ShiftHandover";
    public const string SaleShortage = "SaleShortage";
    public const string SupplierCreditReceipt = "SupplierCreditReceipt";
}

public static class JournalPurposes
{
    public const string Post = "Post";
    public const string Reverse = "Reverse";
    public const string Opening = "Opening";
}

public static class AccountingSettingKeys
{
    public const string CutoverUtc = "AccountingCutoverUtc";
    public const string CutoverJournalSeq = "AccountingCutoverJournalSeq";
    public const string ClosedThroughBusinessDate = "ClosedThroughBusinessDate";
    public const string CashboxOpened = "CashboxOpened";
}

public static class CashVoucherTypes
{
    public const string Receipt = "Receipt";
    public const string Payment = "Payment";
    public const string Transfer = "Transfer";
}

public static class VoucherCategoryKinds
{
    public const string Receipt = "Receipt";
    public const string Payment = "Payment";
    public const string Transfer = "Transfer";
}
