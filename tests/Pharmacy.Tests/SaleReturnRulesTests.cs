using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Tests;

public sealed class SaleReturnRulesTests
{
    [Fact]
    public void FullReturn_OfOneLine_CreditsTheWholeLineNet()
    {
        var result = Calculate(
            Invoice(net: 10_000, paid: 10_000, Line("a", sold: 2, lineTotal: 10_000, cost: 3_000)),
            [Qty("a", resellable: 2)],
            PaymentMethods.Cash);

        Assert.Equal(10_000, result.MerchandiseValueMinor);
        Assert.Equal(0, result.DebtReliefMinor);
        Assert.Equal(10_000, result.RefundMinor);
        Assert.Equal(PaymentMethods.Cash, result.RefundMethod);
        Assert.Equal(6_000, result.CogsReversedMinor);
        Assert.Equal(0, result.UnsellableLossMinor);
    }

    [Fact]
    public void PartialReturns_UseProportionalValue_AndFinalReturnTakesTheRemainder()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 3, lineTotal: 100, cost: 10));

        var first = Calculate(invoice, [Qty("a", resellable: 1)], PaymentMethods.Cash);
        Assert.Equal(33, first.MerchandiseValueMinor);
        Assert.Equal(10, first.CogsReversedMinor);

        var second = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: 33, refunded: 33),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);
        Assert.Equal(33, second.MerchandiseValueMinor);

        var last = Calculate(
            WithPrior(invoice, returnedQty: 2, returnedValue: 66, refunded: 66),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);
        Assert.Equal(34, last.MerchandiseValueMinor);
        Assert.Equal(100, first.MerchandiseValueMinor + second.MerchandiseValueMinor + last.MerchandiseValueMinor);
    }

    [Fact]
    public void FinalMinorUnit_LandsOnTheLastSaleLine()
    {
        var result = Calculate(
            Invoice(net: 9_001, paid: 9_001,
                Line("a", sold: 1, lineTotal: 5_000, cost: 1_000),
                Line("b", sold: 1, lineTotal: 5_000, cost: 1_000)),
            [Qty("a", resellable: 1), Qty("b", resellable: 1)],
            PaymentMethods.Card);

        Assert.Equal(4_500, Portion(result, "a").ValueMinor);
        Assert.Equal(4_501, Portion(result, "b").ValueMinor);
        Assert.Equal(9_001, result.MerchandiseValueMinor);
    }

    [Fact]
    public void MultipleLines_ShareTheDiscountedNet_ByLineTotal()
    {
        var result = Calculate(
            Invoice(net: 9_000, paid: 9_000,
                Line("a", sold: 2, lineTotal: 6_000, cost: 1_000),
                Line("b", sold: 1, lineTotal: 4_000, cost: 500)),
            [Qty("a", resellable: 2), Qty("b", resellable: 1)],
            PaymentMethods.Cash);

        Assert.Equal(5_400, Portion(result, "a").ValueMinor);
        Assert.Equal(3_600, Portion(result, "b").ValueMinor);
        Assert.Equal(9_000, result.MerchandiseValueMinor);
        Assert.Equal(2_500, result.CogsReversedMinor);
    }

    [Fact]
    public void FullyDiscountedInvoice_ReturnsStockWithoutMoney()
    {
        var result = Calculate(
            Invoice(net: 0, paid: 0, Line("a", sold: 2, lineTotal: 5_000, cost: 800)),
            [Qty("a", resellable: 2)]);

        Assert.Equal(0, result.MerchandiseValueMinor);
        Assert.Equal(0, result.DebtReliefMinor);
        Assert.Equal(0, result.RefundMinor);
        Assert.Null(result.RefundMethod);
        Assert.Equal(1_600, result.CogsReversedMinor);
    }

    [Fact]
    public void UnpaidCredit_CancelsDebt_AndDoesNotRefund()
    {
        var result = Calculate(
            Invoice(net: 10_000, paid: 0, Line("a", sold: 1, lineTotal: 10_000, cost: 4_000)),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);

        Assert.Equal(10_000, result.DebtReliefMinor);
        Assert.Equal(0, result.RefundMinor);
        Assert.Null(result.RefundMethod);
        Assert.Equal(0, result.RemainingDebtAfterMinor);
    }

    [Fact]
    public void FullyPaidCash_RefundsTheCreditedValue()
    {
        var result = Calculate(
            Invoice(net: 10_000, paid: 10_000, Line("a", sold: 1, lineTotal: 10_000, cost: 4_000)),
            [Qty("a", writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)],
            PaymentMethods.BankTransfer);

        Assert.Equal(0, result.DebtReliefMinor);
        Assert.Equal(10_000, result.RefundMinor);
        Assert.Equal(PaymentMethods.BankTransfer, result.RefundMethod);
        Assert.Equal(0, result.CogsReversedMinor);
        Assert.Equal(4_000, result.UnsellableLossMinor);
        Assert.Equal(0, result.RemainingCollectedAfterMinor);
    }

    [Fact]
    public void PartialPayment_CancelsDebtBeforeAnyRefund()
    {
        var lines = new[] { Line("a", sold: 10, lineTotal: 10_000, cost: 100) };
        var debtOnly = Calculate(
            Invoice(net: 10_000, paid: 4_000, lines),
            [Qty("a", resellable: 3)]);
        Assert.Equal(3_000, debtOnly.MerchandiseValueMinor);
        Assert.Equal(3_000, debtOnly.DebtReliefMinor);
        Assert.Equal(0, debtOnly.RefundMinor);
        Assert.Null(debtOnly.RefundMethod);

        var both = Calculate(
            Invoice(net: 10_000, paid: 4_000, lines),
            [Qty("a", resellable: 8)],
            PaymentMethods.Cash);
        Assert.Equal(8_000, both.MerchandiseValueMinor);
        Assert.Equal(6_000, both.DebtReliefMinor);
        Assert.Equal(2_000, both.RefundMinor);
        Assert.Equal(0, both.RemainingDebtAfterMinor);
        Assert.Equal(2_000, both.RemainingCollectedAfterMinor);
    }

    [Fact]
    public void PreviousReturns_ReduceDebtAndCollectedBeforeTheNextSplit()
    {
        var invoice = WithPrior(
            Invoice(net: 10_000, paid: 4_000, Line("a", sold: 10, lineTotal: 10_000, cost: 100)),
            returnedQty: 3,
            returnedValue: 3_000,
            debtRelief: 3_000,
            refunded: 0);

        var result = Calculate(invoice, [Qty("a", resellable: 5)], PaymentMethods.Other);

        Assert.Equal(5_000, result.MerchandiseValueMinor);
        Assert.Equal(3_000, result.DebtReliefMinor);
        Assert.Equal(2_000, result.RefundMinor);
        Assert.Equal(PaymentMethods.Other, result.RefundMethod);
    }

    [Fact]
    public void MixedDisposition_OnOneLine_SplitsValue_AndReversesOnlyResellableCost()
    {
        var result = Calculate(
            Invoice(net: 9_001, paid: 9_001, Line("a", sold: 2, lineTotal: 9_001, cost: 3_000)),
            [Qty("a", resellable: 1, writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)],
            PaymentMethods.Cash);

        var resellable = result.Portions.Single(p => p.Disposition == SaleReturnDispositions.Resellable);
        var writtenOff = result.Portions.Single(p => p.Disposition == SaleReturnDispositions.WriteOff);
        Assert.Equal(4_500, resellable.ValueMinor);
        Assert.Equal(4_501, writtenOff.ValueMinor);
        Assert.Equal(3_000, resellable.CogsReversedMinor);
        Assert.Equal(0, writtenOff.CogsReversedMinor);
        Assert.Equal(3_000, writtenOff.UnsellableLossMinor);
        Assert.Equal(9_001, result.MerchandiseValueMinor);
        Assert.Equal(3_000, result.CogsReversedMinor);
        Assert.Equal(3_000, result.UnsellableLossMinor);
        Assert.Equal(3_000 - 9_001, result.GrossProfitImpactMinor);
    }

    [Fact]
    public void OverReturn_AcrossPreviousDocumentsAndBothDispositions_IsRejected()
    {
        var invoice = WithPrior(
            Invoice(net: 100, paid: 100, Line("a", sold: 2, lineTotal: 100, cost: 10)),
            returnedQty: 1,
            returnedValue: 50,
            refunded: 50);

        var ex = Assert.Throws<ArgumentException>(() =>
            Calculate(invoice, [Qty("a", resellable: 1, writeOff: 1, reason: SaleReturnWriteOffReasons.Unfit)], PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.ExceedsSoldMessage, ex.Message);
    }

    [Fact]
    public void NegativeQuantity_IsRejected()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 2, lineTotal: 100, cost: 10));
        var ex = Assert.Throws<ArgumentException>(() => Calculate(invoice, [Qty("a", resellable: -1)]));
        Assert.Equal(SaleReturnRules.NegativeQuantityMessage, ex.Message);
        ex = Assert.Throws<ArgumentException>(() => Calculate(invoice, [Qty("a", writeOff: -1)]));
        Assert.Equal(SaleReturnRules.NegativeQuantityMessage, ex.Message);
    }

    [Fact]
    public void EmptyReturn_IsRejected()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 1, lineTotal: 100, cost: 10));
        var ex = Assert.Throws<ArgumentException>(() => Calculate(invoice, [Qty("a")]));
        Assert.Equal(SaleReturnRules.QuantityRequiredMessage, ex.Message);
    }

    [Fact]
    public void RefundAboveMoneyStillHeld_IsRejected()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 1, lineTotal: 100, cost: 10));
        invoice = WithPrior(invoice, returnedQty: 0, returnedValue: 0, refunded: 90);
        var ex = Assert.Throws<ArgumentException>(() =>
            Calculate(invoice, [Qty("a", resellable: 1)], PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, ex.Message);
    }

    [Fact]
    public void MissingRefundMethod_IsRejectedOnlyWhenMoneyIsRefunded()
    {
        var paid = Invoice(net: 100, paid: 100, Line("a", sold: 1, lineTotal: 100, cost: 10));
        var ex = Assert.Throws<ArgumentException>(() => Calculate(paid, [Qty("a", resellable: 1)]));
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage, ex.Message);

        var credit = Calculate(
            Invoice(net: 100, paid: 0, Line("a", sold: 1, lineTotal: 100, cost: 10)),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);
        Assert.Equal(0, credit.RefundMinor);
        Assert.Null(credit.RefundMethod);
    }

    [Fact]
    public void ZeroValueReturn_StillReversesSnapshotCost()
    {
        var result = Calculate(
            Invoice(net: 0, paid: 0, Line("a", sold: 1, lineTotal: 5_000, cost: 500)),
            [Qty("a", resellable: 1)]);

        Assert.Equal(0, result.MerchandiseValueMinor);
        Assert.Equal(500, result.CogsReversedMinor);
        Assert.Equal(0, result.UnsellableLossMinor);
    }

    [Fact]
    public void OriginalSnapshotCost_IsUsedInsteadOfALaterBatchCost()
    {
        var result = Calculate(
            Invoice(net: 8_000, paid: 8_000, Line("a", sold: 2, lineTotal: 8_000, cost: 2_500)),
            [Qty("a", resellable: 2)],
            PaymentMethods.Cash);

        Assert.Equal(5_000, result.CogsReversedMinor);
        Assert.Equal(2_500, result.Portions[0].UnitCostMinor);
    }

    [Fact]
    public void ExpiredBatch_CannotBeReturnedAsResellable()
    {
        var invoice = Invoice(net: 100, paid: 0, Line("a", sold: 1, lineTotal: 100, cost: 40, expired: true));
        var ex = Assert.Throws<ArgumentException>(() => Calculate(invoice, [Qty("a", resellable: 1)]));
        Assert.Equal(SaleReturnRules.ExpiredResellableMessage, ex.Message);

        var writtenOff = Calculate(invoice, [Qty("a", writeOff: 1, reason: SaleReturnWriteOffReasons.Expired)]);
        Assert.Equal(0, writtenOff.CogsReversedMinor);
        Assert.Equal(40, writtenOff.UnsellableLossMinor);
        Assert.Equal(100, writtenOff.DebtReliefMinor);
    }

    [Fact]
    public void UnequalLines_ThreeLines_AndReversedOrder_KeepTheRemainderOnTheLastLine()
    {
        var three = Calculate(
            Invoice(net: 100, paid: 100,
                Line("a", sold: 1, lineTotal: 100, cost: 1),
                Line("b", sold: 1, lineTotal: 200, cost: 1),
                Line("c", sold: 1, lineTotal: 300, cost: 1)),
            [Qty("a", resellable: 1), Qty("b", resellable: 1), Qty("c", resellable: 1)],
            PaymentMethods.Cash);
        Assert.Equal(16, Portion(three, "a").ValueMinor);
        Assert.Equal(33, Portion(three, "b").ValueMinor);
        Assert.Equal(51, Portion(three, "c").ValueMinor);
        Assert.Equal(100, three.MerchandiseValueMinor);

        var forward = Calculate(
            Invoice(net: 10, paid: 10,
                Line("small", sold: 1, lineTotal: 100, cost: 1),
                Line("large", sold: 1, lineTotal: 200, cost: 1)),
            [Qty("small", resellable: 1), Qty("large", resellable: 1)],
            PaymentMethods.Cash);
        Assert.Equal(3, Portion(forward, "small").ValueMinor);
        Assert.Equal(7, Portion(forward, "large").ValueMinor);

        var reversed = Calculate(
            Invoice(net: 10, paid: 10,
                Line("large", sold: 1, lineTotal: 200, cost: 1),
                Line("small", sold: 1, lineTotal: 100, cost: 1)),
            [Qty("large", resellable: 1), Qty("small", resellable: 1)],
            PaymentMethods.Cash);
        Assert.Equal(6, Portion(reversed, "large").ValueMinor);
        Assert.Equal(4, Portion(reversed, "small").ValueMinor);
    }

    [Fact]
    public void FinishingReturn_OfSeveralUnits_TakesTheExactRemainder()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 3, lineTotal: 100, cost: 1));
        var first = Calculate(invoice, [Qty("a", resellable: 1)], PaymentMethods.Cash);
        Assert.Equal(33, first.MerchandiseValueMinor);

        var rest = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: 33, refunded: 33),
            [Qty("a", resellable: 2)],
            PaymentMethods.Cash);
        Assert.Equal(67, rest.MerchandiseValueMinor);
        Assert.Equal(100, first.MerchandiseValueMinor + rest.MerchandiseValueMinor);
    }

    [Fact]
    public void VerySmallLineNet_CreditsZeroUntilTheFinalUnit()
    {
        var invoice = Invoice(net: 2, paid: 2, Line("a", sold: 3, lineTotal: 2, cost: 7));
        var first = Calculate(invoice, [Qty("a", resellable: 1)], PaymentMethods.Cash);
        var second = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: 0, refunded: 0),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);
        var last = Calculate(
            WithPrior(invoice, returnedQty: 2, returnedValue: 0, refunded: 0),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);

        Assert.Equal(0, first.MerchandiseValueMinor);
        Assert.Equal(0, second.MerchandiseValueMinor);
        Assert.Equal(2, last.MerchandiseValueMinor);
        Assert.Equal(7, first.CogsReversedMinor);
    }

    [Fact]
    public void ReturnOrder_ChangesWhichStepReceivesTheRemainder_AndPreservesTheTotal()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 3, lineTotal: 100, cost: 4));

        var oneThenTwo = Calculate(invoice, [Qty("a", resellable: 1)], PaymentMethods.Cash).MerchandiseValueMinor;
        var twoAfter = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: oneThenTwo, refunded: oneThenTwo),
            [Qty("a", resellable: 2)],
            PaymentMethods.Cash).MerchandiseValueMinor;

        var twoThenOne = Calculate(invoice, [Qty("a", resellable: 2)], PaymentMethods.Cash).MerchandiseValueMinor;
        var oneAfter = Calculate(
            WithPrior(invoice, returnedQty: 2, returnedValue: twoThenOne, refunded: twoThenOne),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash).MerchandiseValueMinor;

        Assert.Equal(33, oneThenTwo);
        Assert.Equal(67, twoAfter);
        Assert.Equal(66, twoThenOne);
        Assert.Equal(34, oneAfter);
        Assert.Equal(100, oneThenTwo + twoAfter);
        Assert.Equal(100, twoThenOne + oneAfter);
    }

    [Fact]
    public void MixedUnequalQuantities_PutTheOddMinorUnitOnTheWriteOffPortion()
    {
        var finished = Calculate(
            Invoice(net: 10, paid: 10, Line("a", sold: 3, lineTotal: 10, cost: 5)),
            [Qty("a", resellable: 2, writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)],
            PaymentMethods.Cash);
        Assert.Equal(6, finished.Portions.Single(p => p.Disposition == SaleReturnDispositions.Resellable).ValueMinor);
        Assert.Equal(4, finished.Portions.Single(p => p.Disposition == SaleReturnDispositions.WriteOff).ValueMinor);
        Assert.Equal(10, finished.CogsReversedMinor);
        Assert.Equal(5, finished.UnsellableLossMinor);

        var partial = Calculate(
            Invoice(net: 10, paid: 10, Line("a", sold: 6, lineTotal: 10, cost: 5)),
            [Qty("a", resellable: 2, writeOff: 1, reason: SaleReturnWriteOffReasons.Unfit)],
            PaymentMethods.Cash);
        Assert.Equal(5, partial.MerchandiseValueMinor);
        Assert.Equal(3, partial.Portions.Single(p => p.Disposition == SaleReturnDispositions.Resellable).ValueMinor);
        Assert.Equal(2, partial.Portions.Single(p => p.Disposition == SaleReturnDispositions.WriteOff).ValueMinor);
    }

    [Fact]
    public void SeparateDispositionOrders_GiveTheOddUnitToTheReturnThatFinishesTheLine()
    {
        var invoice = Invoice(net: 9_001, paid: 9_001, Line("a", sold: 2, lineTotal: 9_001, cost: 3_000));

        var resellableFirst = Calculate(invoice, [Qty("a", resellable: 1)], PaymentMethods.Cash);
        var writeOffLast = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: 4_500, refunded: 4_500),
            [Qty("a", writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)],
            PaymentMethods.Cash);

        var writeOffFirst = Calculate(
            invoice,
            [Qty("a", writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)],
            PaymentMethods.Cash);
        var resellableLast = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: 4_500, refunded: 4_500),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash);

        Assert.Equal(4_500, resellableFirst.MerchandiseValueMinor);
        Assert.Equal(4_501, writeOffLast.MerchandiseValueMinor);
        Assert.Equal(3_000, writeOffLast.UnsellableLossMinor);
        Assert.Equal(0, writeOffLast.CogsReversedMinor);

        Assert.Equal(4_500, writeOffFirst.MerchandiseValueMinor);
        Assert.Equal(3_000, writeOffFirst.UnsellableLossMinor);
        Assert.Equal(4_501, resellableLast.MerchandiseValueMinor);
        Assert.Equal(3_000, resellableLast.CogsReversedMinor);
        Assert.Equal(9_001, resellableFirst.MerchandiseValueMinor + writeOffLast.MerchandiseValueMinor);
        Assert.Equal(9_001, writeOffFirst.MerchandiseValueMinor + resellableLast.MerchandiseValueMinor);
    }

    [Fact]
    public void PreviousRefund_LowersWhatCanStillBeRefunded()
    {
        var invoice = Invoice(net: 100, paid: 100, Line("a", sold: 2, lineTotal: 100, cost: 1));
        var second = Calculate(
            WithPrior(invoice, returnedQty: 1, returnedValue: 50, refunded: 50),
            [Qty("a", resellable: 1)],
            PaymentMethods.Card);
        Assert.Equal(50, second.RefundMinor);
        Assert.Equal(0, second.DebtReliefMinor);
        Assert.Equal(0, second.RemainingCollectedAfterMinor);

        var blocked = WithPrior(invoice, returnedQty: 1, returnedValue: 50, refunded: 90);
        var ex = Assert.Throws<ArgumentException>(() =>
            Calculate(blocked, [Qty("a", resellable: 1)], PaymentMethods.Cash));
        Assert.Equal(SaleReturnRules.RefundExceedsCollectedMessage, ex.Message);
    }

    [Fact]
    public void InvalidPriorMoney_AndPaidAboveNet_AreRejected()
    {
        var line = Line("a", sold: 1, lineTotal: 100, cost: 1);
        var paidAboveNet = Assert.Throws<ArgumentException>(() =>
            Calculate(Invoice(net: 100, paid: 101, line), [Qty("a", resellable: 1)]));
        Assert.Equal("مبالغ الفاتورة غير صالحة.", paidAboveNet.Message);

        var debtAbove = Assert.Throws<ArgumentException>(() =>
            Calculate(new SaleReturnInvoiceState
            {
                NetTotalMinor = 100,
                PaidAmountMinor = 80,
                PreviouslyCancelledDebtMinor = 21,
                Lines = [line]
            }, [Qty("a", resellable: 1)]));
        Assert.Equal("بيانات المرتجعات السابقة تتجاوز أصل الفاتورة.", debtAbove.Message);

        var refundAbove = Assert.Throws<ArgumentException>(() =>
            Calculate(new SaleReturnInvoiceState
            {
                NetTotalMinor = 100,
                PaidAmountMinor = 40,
                PreviouslyRefundedMinor = 41,
                Lines = [line]
            }, [Qty("a", resellable: 1)], PaymentMethods.Cash));
        Assert.Equal("بيانات المرتجعات السابقة تتجاوز أصل الفاتورة.", refundAbove.Message);
    }

    [Fact]
    public void NegativeMoneyCostAndLineTotal_AreRejected()
    {
        var line = Line("a", sold: 1, lineTotal: 100, cost: 1);
        Assert.Equal("مبالغ الفاتورة غير صالحة.",
            Assert.Throws<ArgumentException>(() => Calculate(Invoice(net: -1, paid: 0, line), [Qty("a", resellable: 1)])).Message);
        Assert.Equal("مبالغ الفاتورة غير صالحة.",
            Assert.Throws<ArgumentException>(() => Calculate(Invoice(net: 100, paid: -1, line), [Qty("a", resellable: 1)])).Message);
        Assert.Equal("بيانات المرتجعات السابقة غير صالحة.",
            Assert.Throws<ArgumentException>(() => Calculate(new SaleReturnInvoiceState
            {
                NetTotalMinor = 100,
                PaidAmountMinor = 0,
                PreviouslyCancelledDebtMinor = -1,
                Lines = [line]
            }, [Qty("a", resellable: 1)])).Message);
        Assert.Equal("بيانات المرتجعات السابقة غير صالحة.",
            Assert.Throws<ArgumentException>(() => Calculate(new SaleReturnInvoiceState
            {
                NetTotalMinor = 100,
                PaidAmountMinor = 100,
                PreviouslyRefundedMinor = -1,
                Lines = [line]
            }, [Qty("a", resellable: 1)], PaymentMethods.Cash)).Message);

        Assert.Equal("قيمة البند أو تكلفته غير صالحة.",
            Assert.Throws<ArgumentException>(() => Calculate(
                Invoice(net: 10, paid: 0, Line("bad", sold: 1, lineTotal: -5, cost: 1), Line("ok", sold: 1, lineTotal: 20, cost: 1)),
                [Qty("ok", resellable: 1)])).Message);
        Assert.Equal("قيمة البند أو تكلفته غير صالحة.",
            Assert.Throws<ArgumentException>(() => Calculate(
                Invoice(net: 10, paid: 10, Line("a", sold: 1, lineTotal: 10, cost: -1)),
                [Qty("a", resellable: 1)],
                PaymentMethods.Cash)).Message);
    }

    [Fact]
    public void UnknownOrBlankRefundMethod_AndInvalidWriteOffReason_AreRejected()
    {
        var paid = Invoice(net: 100, paid: 100, Line("a", sold: 1, lineTotal: 100, cost: 1));
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage,
            Assert.Throws<ArgumentException>(() => Calculate(paid, [Qty("a", resellable: 1)], " ")).Message);
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage,
            Assert.Throws<ArgumentException>(() => Calculate(paid, [Qty("a", resellable: 1)], "Cash ")).Message);
        Assert.Equal(SaleReturnRules.RefundMethodRequiredMessage,
            Assert.Throws<ArgumentException>(() => Calculate(paid, [Qty("a", resellable: 1)], "Bitcoin")).Message);

        var writeOff = Invoice(net: 100, paid: 0, Line("a", sold: 1, lineTotal: 100, cost: 1));
        Assert.Equal(SaleReturnRules.WriteOffReasonRequiredMessage,
            Assert.Throws<ArgumentException>(() => Calculate(writeOff, [Qty("a", writeOff: 1)])).Message);
        Assert.Equal(SaleReturnRules.WriteOffReasonRequiredMessage,
            Assert.Throws<ArgumentException>(() => Calculate(writeOff, [Qty("a", writeOff: 1, reason: "   ")])).Message);
        Assert.Equal(SaleReturnRules.WriteOffReasonRequiredMessage,
            Assert.Throws<ArgumentException>(() => Calculate(writeOff, [Qty("a", writeOff: 1, reason: "Stolen")])).Message);
    }

    [Fact]
    public void DuplicateSaleLine_AndDuplicateRequest_AreRejected()
    {
        var duplicateLine = Assert.Throws<ArgumentException>(() => Calculate(
            Invoice(net: 100, paid: 100,
                Line("a", sold: 1, lineTotal: 40, cost: 1),
                Line("a", sold: 1, lineTotal: 60, cost: 1)),
            [Qty("a", resellable: 1)],
            PaymentMethods.Cash));
        Assert.Equal("بند الفاتورة مكرر.", duplicateLine.Message);

        var duplicateRequest = Assert.Throws<ArgumentException>(() => Calculate(
            Invoice(net: 100, paid: 100, Line("a", sold: 2, lineTotal: 100, cost: 1)),
            [Qty("a", resellable: 1), Qty("a", writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)],
            PaymentMethods.Cash));
        Assert.Equal("بند الفاتورة مكرر في المرتجع.", duplicateRequest.Message);
    }

    [Fact]
    public void ArithmeticOverflow_IsAValidationFailure()
    {
        const long huge = 3_000_000_000_000_000_000L;
        var allocation = Assert.Throws<ArgumentException>(() => Calculate(
            Invoice(net: huge, paid: 0,
                Line("a", sold: 1, lineTotal: huge, cost: 1),
                Line("b", sold: 1, lineTotal: huge, cost: 1)),
            [Qty("a", resellable: 1)]));
        Assert.Equal(SaleReturnRules.OverflowMessage, allocation.Message);

        var subtotal = Assert.Throws<ArgumentException>(() => Calculate(
            Invoice(net: 0, paid: 0,
                Line("a", sold: 1, lineTotal: long.MaxValue, cost: 0),
                Line("b", sold: 1, lineTotal: long.MaxValue, cost: 0)),
            [Qty("a", resellable: 1)]));
        Assert.Equal(SaleReturnRules.OverflowMessage, subtotal.Message);

        var cost = Assert.Throws<ArgumentException>(() => Calculate(
            Invoice(net: 1, paid: 0, Line("a", sold: 2, lineTotal: 1, cost: long.MaxValue)),
            [Qty("a", resellable: 2)]));
        Assert.Equal(SaleReturnRules.OverflowMessage, cost.Message);

        var quantity = Assert.Throws<ArgumentException>(() => Calculate(
            Invoice(net: 1, paid: 0, Line("a", sold: 1, lineTotal: 1, cost: 1)),
            [Qty("a", resellable: int.MaxValue, writeOff: int.MaxValue)]));
        Assert.Equal(SaleReturnRules.OverflowMessage, quantity.Message);
    }

    [Fact]
    public void MixedReturn_OnAnExpiredBatch_RejectsTheEntireRequest()
    {
        var invoice = Invoice(net: 100, paid: 0, Line("a", sold: 2, lineTotal: 100, cost: 40, expired: true));
        var ex = Assert.Throws<ArgumentException>(() =>
            Calculate(invoice, [Qty("a", resellable: 1, writeOff: 1, reason: SaleReturnWriteOffReasons.Damaged)]));
        Assert.Equal(SaleReturnRules.ExpiredResellableMessage, ex.Message);
    }

    private static SaleReturnCalculation Calculate(
        SaleReturnInvoiceState invoice,
        IReadOnlyList<SaleReturnQuantityRequest> requests,
        string? refundMethod = null) =>
        SaleReturnRules.Calculate(invoice, requests, refundMethod);

    private static SaleReturnPortion Portion(SaleReturnCalculation result, string saleItemId) =>
        result.Portions.Single(p => p.SaleItemId == saleItemId);

    private static SaleReturnInvoiceState Invoice(long net, long paid, params SaleReturnLineState[] lines) =>
        new()
        {
            NetTotalMinor = net,
            PaidAmountMinor = paid,
            Lines = lines
        };

    private static SaleReturnInvoiceState WithPrior(
        SaleReturnInvoiceState invoice,
        int returnedQty,
        long returnedValue,
        long debtRelief = 0,
        long refunded = 0)
    {
        var line = invoice.Lines[0];
        return new SaleReturnInvoiceState
        {
            NetTotalMinor = invoice.NetTotalMinor,
            PaidAmountMinor = invoice.PaidAmountMinor,
            PreviouslyCancelledDebtMinor = debtRelief,
            PreviouslyRefundedMinor = refunded,
            Lines =
            [
                new SaleReturnLineState
                {
                    SaleItemId = line.SaleItemId,
                    SoldQuantity = line.SoldQuantity,
                    LineTotalMinor = line.LineTotalMinor,
                    UnitCostMinor = line.UnitCostMinor,
                    PreviouslyReturnedQuantity = returnedQty,
                    PreviouslyReturnedValueMinor = returnedValue,
                    BatchExpired = line.BatchExpired
                }
            ]
        };
    }

    private static SaleReturnLineState Line(string id, int sold, long lineTotal, long cost, bool expired = false) =>
        new()
        {
            SaleItemId = id,
            SoldQuantity = sold,
            LineTotalMinor = lineTotal,
            UnitCostMinor = cost,
            BatchExpired = expired
        };

    private static SaleReturnQuantityRequest Qty(string id, int resellable = 0, int writeOff = 0, string? reason = null) =>
        new()
        {
            SaleItemId = id,
            ResellableQuantity = resellable,
            WriteOffQuantity = writeOff,
            WriteOffReason = reason
        };
}
