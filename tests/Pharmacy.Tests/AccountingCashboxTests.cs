using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Security;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class AccountingCashboxTests
{
    [Fact]
    public void OpeningPreview_ShowsDerivedFiguresAndDiscrepancies_WithoutInventingHistory()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"));
        }

        var preview = cashbox.PreviewOpening(12_000);
        Assert.Equal(12_000, preview.CountedCashMinor);
        Assert.Equal(0, preview.LedgerCashSinceCutoverMinor);
        Assert.Equal(12_000, preview.OpeningCashMinor);
        Assert.Contains(preview.Discrepancies, d => d.Contains("تاريخية"));
        Assert.False(preview.AlreadyOpened);

        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 12_000,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "OPEN-1"
        });
        Assert.True(cashbox.GetSnapshot().IsOpened);
        Assert.Equal(12_000, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Throws<InvalidOperationException>(() => cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 12_000,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "OPEN-2"
        }));
    }

    [Fact]
    public void Opening_RejectsNegativeOpeningCash()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        var med = Seed(fx);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 2000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 1000 }]
        });
        var preview = cashbox.PreviewOpening(100);
        Assert.True(preview.OpeningCashMinor < 0);
        Assert.Throws<InvalidOperationException>(() => cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 100,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
        Assert.False(cashbox.GetSnapshot().IsOpened);
    }

    [Fact]
    public void PreCutoverCollectionReturnAndVoid_PostAgainstOpeningBalances()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        var originalCutover = ReadSetting(fx, AccountingSettingKeys.CutoverUtc);
        WriteSetting(fx, AccountingSettingKeys.CutoverUtc, "");

        var med = Seed(fx);
        var customer = fx.SaveCustomer(new Customer { Name = "قبل القطع" });
        var unpaid = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1500 }]
        });
        var voidable = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = customer.Id,
            PaidAmountMinor = 0,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 800 }]
        });
        WriteSetting(fx, AccountingSettingKeys.CutoverUtc, originalCutover);
        using (var conn = fx.Factory.OpenConnection())
            Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'Sale';"));

        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 0,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal(2300, Account(fx, AccountCodes.Receivables));

        fx.Sales.RecordCustomerPayment(new CustomerPaymentRequest
        {
            CustomerId = customer.Id,
            AmountMinor = 1500,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = unpaid.Id, AmountMinor = 1500 }]
        });
        Assert.Equal(1500, cashbox.GetSnapshot().CurrentBalanceMinor);

        fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = unpaid.Id,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D"),
            Reason = "مرتجع بعد التحصيل",
            RefundMethod = PaymentMethods.Cash,
            Lines = [new SaleReturnQuantityRequest { SaleItemId = unpaid.Items[0].Id, ResellableQuantity = 1 }]
        });
        fx.Sales.VoidSale(voidable.Id, "فاتورة قبل القطع", fx.Admin.Id);
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM JournalEntries WHERE SourceType = 'SaleVoid' AND SourceId = @Id;", voidable.Id));
        Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM JournalLines l INNER JOIN Accounts a ON a.Id = l.AccountId INNER JOIN JournalEntries e ON e.Id = l.JournalEntryId WHERE e.SourceType = 'SaleReturn' AND a.Code = '1110' AND l.CreditMinor = 0;"));
    }

    [Fact]
    public void Voucher_IsIdempotent_ReversibleOnce_AndCategoryMustMatch()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 10_000);
        var request = new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 500,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-svc",
            Description = "قياس ضغط",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "RCV-1"
        };
        var first = cashbox.PostVoucher(request);
        var replay = cashbox.PostVoucher(request);
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(10_500, cashbox.GetSnapshot().CurrentBalanceMinor);

        Assert.Throws<ArgumentException>(() => cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 100,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-rent",
            Description = "تصنيف خاطئ",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "BAD-CAT"
        }));

        var reversed = cashbox.ReverseVoucher(new CashVoucherReverseRequest
        {
            VoucherId = first.Id,
            Reason = "إلغاء الخدمة",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "REV-1"
        });
        Assert.Equal(10_000, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Throws<InvalidOperationException>(() => cashbox.ReverseVoucher(new CashVoucherReverseRequest
        {
            VoucherId = first.Id,
            Reason = "مرة ثانية",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "REV-2"
        }));
        Assert.Throws<InvalidOperationException>(() => cashbox.ReverseVoucher(new CashVoucherReverseRequest
        {
            VoucherId = reversed.Id,
            Reason = "عكس العكس",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "REV-3"
        }));
    }

    [Fact]
    public void NegativeCash_IsBlockedAfterOpening_AndCashierCannotPay()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 300);
        Assert.Throws<InvalidOperationException>(() => cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 400,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-rent",
            Description = "إيجار أكبر من الصندوق",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
        Assert.Equal(300, cashbox.GetSnapshot().CurrentBalanceMinor);

        var cashier = fx.Users.Create("cashier-cash", "1234", "كاشير صندوق", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Payment,
            AmountMinor = 50,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-ox",
            Description = "محاولة كاشير",
            ActingUserId = cashier.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
        var receipt = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 50,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-svc",
            Description = "قبض كاشير",
            ActingUserId = cashier.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Equal(350, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Equal(cashier.Id, receipt.ResponsibleUserId);
    }

    [Fact]
    public void Reconciliation_FreezesExpected_PostsDifferenceOnce_AndDayCloseLocksPeriod()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Open(fx, cashbox, 5_000);
        var count = cashbox.RecordCount(new CashCountRequest
        {
            CountedMinor = 4_800,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "CNT-1",
            IsDayClose = true
        });
        Assert.Equal(5_000, count.ExpectedMinor);
        Assert.Equal(-200, count.DifferenceMinor);

        var med = Seed(fx);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        });
        var frozen = cashbox.ListReconciliations().Single(r => r.Id == count.Id);
        Assert.Equal(5_000, frozen.ExpectedMinor);

        var approved = cashbox.Approve(count.Id, fx.Admin.Id);
        Assert.False(string.IsNullOrWhiteSpace(approved.ApprovedAtUtc));
        Assert.Equal(5_800, cashbox.GetSnapshot().CurrentBalanceMinor);
        Assert.Throws<InvalidOperationException>(() => cashbox.Approve(count.Id, fx.Admin.Id));

        Assert.Throws<InvalidOperationException>(() => cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 10,
            PaymentMethod = PaymentMethods.Cash,
            CategoryId = "cat-svc",
            Description = "بعد الإقفال",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
    }

    [Fact]
    public void MissingUser_CannotOpenCashboxOrPostVoucher()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        Assert.Throws<InvalidOperationException>(() => cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 0,
            ActingUserId = "",
            ClientRequestId = "X"
        }));
        Assert.Throws<InvalidOperationException>(() => cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            AmountMinor = 10,
            CategoryId = "cat-svc",
            Description = "بدون مستخدم",
            ActingUserId = " ",
            ClientRequestId = "Y"
        }));
        Assert.False(cashbox.GetSnapshot().IsOpened);
    }

    [Fact]
    public void CashierCannotApproveReconciliation_OrOpenCashbox()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = Box(fx);
        var cashier = fx.Users.Create("cashier-open", "1234", "كاشير", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        Assert.Throws<InvalidOperationException>(() => cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 0,
            ActingUserId = cashier.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        }));
        Open(fx, cashbox, 100);
        var count = cashbox.RecordCount(new CashCountRequest
        {
            CountedMinor = 100,
            ActingUserId = cashier.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });
        Assert.Throws<InvalidOperationException>(() => cashbox.Approve(count.Id, cashier.Id));
        OperationAuthorization.Require(fx.Admin, PharmacyOperation.AccountingReports);
        Assert.Throws<InvalidOperationException>(() => OperationAuthorization.Require(cashier, PharmacyOperation.AccountingReports));
    }

    private static CashboxRepository Box(TestDatabaseFixture fx) => new(fx.Factory, fx.UnitOfWork);

    private static void Open(TestDatabaseFixture fx, CashboxRepository cashbox, long counted) =>
        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = Guid.NewGuid().ToString("D")
        });

    private static Medicine Seed(TestDatabaseFixture fx)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "صنف صندوق", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "LOT", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 200, StockMovementTypes.Adjustment);
        return med;
    }

    private static long Account(TestDatabaseFixture fx, string code)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.AccountBalance(conn, null, code);
    }

    private static string ReadSetting(TestDatabaseFixture fx, string key)
    {
        using var conn = fx.Factory.OpenConnection();
        return LedgerWriter.ReadSetting(conn, null, key) ?? "";
    }

    private static void WriteSetting(TestDatabaseFixture fx, string key, string value)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE AppSettings SET Value = @Value WHERE Key = @Key;";
        cmd.Parameters.AddWithValue("@Value", value);
        cmd.Parameters.AddWithValue("@Key", key);
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
