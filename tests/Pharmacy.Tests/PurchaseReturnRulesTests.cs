using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;

namespace Pharmacy.Tests;

public sealed class PurchaseReturnRulesTests
{
    [Fact]
    public void CreditCancelsDebtBeforeAnyRefund_AndRequiresAnExplicitMethod()
    {
        var invoice = Invoice(net: 1_000, paid: 400, lines: [Line("a", qty: 10, total: 1_000)]);
        var request = new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 7 };

        var missing = Assert.Throws<ArgumentException>(() => PurchaseReturnRules.Calculate(invoice, [request], null));
        Assert.Equal(PurchaseReturnRules.RefundMethodRequiredMessage, missing.Message);
        var padded = Assert.Throws<ArgumentException>(() => PurchaseReturnRules.Calculate(invoice, [request], " Cash"));
        Assert.Equal(PurchaseReturnRules.RefundMethodRequiredMessage, padded.Message);

        var result = PurchaseReturnRules.Calculate(invoice, [request], PaymentMethods.BankTransfer);
        Assert.Equal(700, result.MerchandiseValueMinor);
        Assert.Equal(600, result.DebtReliefMinor);
        Assert.Equal(100, result.RefundMinor);
        Assert.Equal(PaymentMethods.BankTransfer, result.RefundMethod);
        Assert.Equal(0, result.RemainingDebtAfterMinor);
        Assert.Equal(300, result.RemainingPaidAfterMinor);
    }

    [Fact]
    public void ZeroRefund_DiscardsASuppliedMethod()
    {
        var invoice = Invoice(net: 1_000, paid: 0, lines: [Line("a", qty: 10, total: 1_000)]);
        var result = PurchaseReturnRules.Calculate(
            invoice,
            [new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 4 }],
            PaymentMethods.Cash);

        Assert.Equal(400, result.DebtReliefMinor);
        Assert.Equal(0, result.RefundMinor);
        Assert.Null(result.RefundMethod);
    }

    [Fact]
    public void FinishingReturn_TakesTheLeftoverMinorUnits()
    {
        var invoice = Invoice(net: 100, paid: 100, lines: [Line("a", qty: 3, total: 100, returnedQty: 1, returnedValue: 33)]);
        var result = PurchaseReturnRules.Calculate(
            invoice,
            [new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 2 }],
            PaymentMethods.Cash);

        Assert.Equal(67, Assert.Single(result.Portions).ValueMinor);
        Assert.Equal(67, result.RefundMinor);
    }

    [Fact]
    public void LastLine_AbsorbsTheInvoiceRemainder()
    {
        var invoice = Invoice(net: 99, paid: 0, lines:
        [
            Line("a", qty: 1, total: 50),
            Line("b", qty: 1, total: 50)
        ]);
        var result = PurchaseReturnRules.Calculate(invoice,
        [
            new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 1 },
            new PurchaseReturnQuantityRequest { PurchaseItemId = "b", Quantity = 1 }
        ], null);

        Assert.Equal(49, result.Portions[0].ValueMinor);
        Assert.Equal(50, result.Portions[1].ValueMinor);
        Assert.Equal(99, result.MerchandiseValueMinor);
    }

    [Fact]
    public void UnprovenBatch_IsRejectedEvenWhenQuantityRemains()
    {
        var line = Line("a", qty: 10, total: 1_000, provenance: false, batchRemaining: 10);
        var error = Assert.Throws<ArgumentException>(() => PurchaseReturnRules.Calculate(
            Invoice(1_000, 0, [line]),
            [new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 1 }],
            null));
        Assert.Equal(PurchaseReturnRules.ProvenanceBlockedMessage, error.Message);
    }

    [Fact]
    public void QuantityAboveTheBatchOrTheLine_IsRejected()
    {
        var line = Line("a", qty: 10, total: 1_000, batchRemaining: 4);
        var error = Assert.Throws<ArgumentException>(() => PurchaseReturnRules.Calculate(
            Invoice(1_000, 0, [line]),
            [new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 5 }],
            null));
        Assert.Equal(PurchaseReturnRules.ExceedsReturnableMessage, error.Message);
    }

    [Fact]
    public void ArithmeticOverflow_IsRejected()
    {
        var half = long.MaxValue / 2;
        var invoice = Invoice(half * 2, 0,
        [
            Line("a", 1, half),
            Line("b", 1, half)
        ]);
        var error = Assert.Throws<ArgumentException>(() => PurchaseReturnRules.Calculate(
            invoice,
            [new PurchaseReturnQuantityRequest { PurchaseItemId = "a", Quantity = 1 }],
            null));
        Assert.Equal(PurchaseReturnRules.OverflowMessage, error.Message);
    }

    private static PurchaseReturnInvoiceState Invoice(long net, long paid, IReadOnlyList<PurchaseReturnLineState> lines) => new()
    {
        NetTotalMinor = net,
        PaidAmountMinor = paid,
        Lines = lines
    };

    private static PurchaseReturnLineState Line(
        string id,
        int qty,
        long total,
        int returnedQty = 0,
        long returnedValue = 0,
        bool provenance = true,
        int? batchRemaining = null) => new()
    {
        PurchaseItemId = id,
        PurchasedQuantity = qty,
        LineTotalMinor = total,
        UnitCostMinor = qty == 0 ? 0 : total / qty,
        PreviouslyReturnedQuantity = returnedQty,
        PreviouslyReturnedValueMinor = returnedValue,
        ProvenanceEstablished = provenance,
        BatchQuantityRemaining = batchRemaining ?? qty - returnedQty
    };
}
