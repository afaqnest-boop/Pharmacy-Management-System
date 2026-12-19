using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Tests;

public sealed class AccountingRulesTests
{
    [Fact]
    public void EveryPostingTemplate_Balances()
    {
        AssertBalanced(PostingRules.Sale(10_000, 1_000, 9_000, 4_000, "c1"));
        AssertBalanced(PostingRules.SalePayment(9_000, PaymentMethods.Cash, "c1"));
        AssertBalanced(PostingRules.SalePayment(9_000, PaymentMethods.Card, null));
        AssertBalanced(PostingRules.Reverse(PostingRules.Sale(10_000, 1_000, 9_000, 4_000, "c1")));
        AssertBalanced(PostingRules.PreCutoverVoid(9_000, 4_000, "c1"));
        AssertBalanced(PostingRules.SaleReturn(5_000, 2_000, 3_000, PaymentMethods.Cash, 1_500, "c1"));
        AssertBalanced(PostingRules.SaleReturn(5_000, 5_000, 0, null, 0, "c1"));
        AssertBalanced(PostingRules.Purchase(8_000, 500, 7_500, "s1"));
        AssertBalanced(PostingRules.PurchasePayment(2_000, PaymentMethods.BankTransfer, "s1"));
        AssertBalanced(PostingRules.PurchaseReturn(1_200, 400, 800, PaymentMethods.Cash, 1_000, "s1"));
        AssertBalanced(PostingRules.StockChange(3, 250, StockMovementTypes.Adjustment));
        AssertBalanced(PostingRules.StockChange(-2, 250, StockMovementTypes.ExpiredWriteOff));
        AssertBalanced(PostingRules.ReceiptVoucher(1_500, PaymentMethods.Cash, AccountCodes.ServiceIncome));
        AssertBalanced(PostingRules.PaymentVoucher(1_500, PaymentMethods.Cash, AccountCodes.Rent));
        AssertBalanced(PostingRules.Transfer(2_000, cashToBank: true));
        AssertBalanced(PostingRules.Transfer(2_000, cashToBank: false));
        AssertBalanced(PostingRules.Reconciliation(-300));
        AssertBalanced(PostingRules.Reconciliation(200));
        AssertBalanced(PostingRules.Opening(5_000, 1_000, 8_000, 2_000));
    }

    [Fact]
    public void SaleTemplate_SplitsDiscount_AndKeepsCardOffCash()
    {
        var sale = PostingRules.Sale(10_000, 1_000, 9_000, 4_000, "c1");
        Assert.Equal(1_000, sale.Single(l => l.AccountCode == AccountCodes.SalesDiscount).DebitMinor);
        Assert.Equal(10_000, sale.Single(l => l.AccountCode == AccountCodes.Sales).CreditMinor);
        var card = PostingRules.SalePayment(9_000, PaymentMethods.Card, null);
        Assert.Equal(AccountCodes.CardClearing, card[0].AccountCode);
        Assert.DoesNotContain(card, l => l.AccountCode == AccountCodes.Cash);
        var other = PostingRules.SalePayment(100, PaymentMethods.Other, null);
        Assert.Equal(AccountCodes.OtherClearing, other[0].AccountCode);
    }

    [Fact]
    public void DebtCancellation_DoesNotTouchCash()
    {
        var lines = PostingRules.SaleReturn(5_000, 5_000, 0, null, 1_000, "c1");
        Assert.DoesNotContain(lines, l => l.AccountCode == AccountCodes.Cash);
        Assert.Equal(5_000, lines.Single(l => l.AccountCode == AccountCodes.Receivables).CreditMinor);
    }

    [Fact]
    public void PurchaseReturn_PostsDifferenceToPurchaseDiscount()
    {
        var lines = PostingRules.PurchaseReturn(1_200, 400, 800, PaymentMethods.Cash, 1_000, "s1");
        Assert.Equal(200, lines.Single(l => l.AccountCode == AccountCodes.PurchaseDiscount).CreditMinor);
        AssertBalanced(lines);
    }

    [Fact]
    public void Validator_RejectsUnbalanced_BothSides_Zero_AndSingleLine()
    {
        Assert.Throws<InvalidOperationException>(() => JournalValidator.Validate(
        [
            new JournalLineDraft { AccountCode = "1110", DebitMinor = 100 },
            new JournalLineDraft { AccountCode = "4100", CreditMinor = 90 }
        ]));
        Assert.Throws<InvalidOperationException>(() => JournalValidator.Validate(
        [
            new JournalLineDraft { AccountCode = "1110", DebitMinor = 100, CreditMinor = 100 },
            new JournalLineDraft { AccountCode = "4100", CreditMinor = 100 }
        ]));
        Assert.Throws<InvalidOperationException>(() => JournalValidator.Validate(
        [
            new JournalLineDraft { AccountCode = "1110", DebitMinor = 0, CreditMinor = 0 },
            new JournalLineDraft { AccountCode = "4100", CreditMinor = 100 }
        ]));
        Assert.Throws<InvalidOperationException>(() => JournalValidator.Validate(
        [
            new JournalLineDraft { AccountCode = "1110", DebitMinor = 100 }
        ]));
        Assert.Throws<InvalidOperationException>(() => JournalValidator.Add(long.MaxValue, 1));
        Assert.Throws<InvalidOperationException>(() => JournalValidator.Multiply(long.MaxValue, 2));
    }

    [Fact]
    public void NonCashTender_CannotExceedNet()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            SalePaymentRules.ComputeCheckoutPayment(1_000, 1_200, false, PaymentMethods.Card));
        Assert.Equal(SalePaymentRules.NonCashOverTenderMessage, ex.Message);
        var cash = SalePaymentRules.ComputeCheckoutPayment(1_000, 1_200, false, PaymentMethods.Cash);
        Assert.Equal(200, cash.ChangeMinor);
    }

    [Fact]
    public void SupplierRequired_WhenPurchaseLeavesABalance()
    {
        Assert.Throws<ArgumentException>(() =>
            Pharmacy.Core.Purchases.PurchaseReceivingRules.ValidateSupplierForBalance(null, 100));
        Pharmacy.Core.Purchases.PurchaseReceivingRules.ValidateSupplierForBalance(null, 0);
    }

    private static void AssertBalanced(IReadOnlyList<JournalLineDraft> lines)
    {
        JournalValidator.Validate(lines);
        Assert.Equal(lines.Sum(l => l.DebitMinor), lines.Sum(l => l.CreditMinor));
        Assert.True(lines.Count >= 2);
    }
}
