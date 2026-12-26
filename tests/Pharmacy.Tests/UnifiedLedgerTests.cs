using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Accounting;
using Pharmacy.Data.Repositories;
using Pharmacy.Data.Services;

namespace Pharmacy.Tests;

public sealed class UnifiedLedgerTests
{
    [Fact]
    public void RunningBalance_StartsFromOpeningBeforeFrom_AndEndsAtClosing()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, 10_000);
        SeedCashSale(fx, 1_500);

        var reports = new AccountingReportRepository(fx.Factory);
        var today = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today,
            To = DateTime.Today,
            FinancialAccountId = AccountCodes.Cash
        });

        Assert.Equal(today.OpeningMinor, reports.GetAccountOpeningMinor(AccountCodes.Cash, DateTime.Today));
        Assert.NotEmpty(today.Rows);
        Assert.Equal(today.OpeningMinor + today.Rows[0].DebitMinor - today.Rows[0].CreditMinor, today.Rows[0].RunningBalanceMinor);
        Assert.Equal(today.ClosingMinor, today.Rows[^1].RunningBalanceMinor);
        Assert.Equal(today.OpeningMinor + today.InMinor - today.OutMinor + today.TransferInMinor - today.TransferOutMinor, today.ClosingMinor);
        using (var conn = fx.Factory.OpenConnection())
            Assert.Equal(LedgerWriter.AccountBalance(conn, null, AccountCodes.Cash), today.ClosingMinor);

        var tomorrow = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today.AddDays(1),
            To = DateTime.Today.AddDays(1),
            FinancialAccountId = AccountCodes.Cash
        });
        Assert.Empty(tomorrow.Rows);
        Assert.Equal(today.ClosingMinor, tomorrow.OpeningMinor);
        Assert.Equal(tomorrow.OpeningMinor, tomorrow.ClosingMinor);
    }

    [Fact]
    public void Filters_LimitAccountSourceAndSearch_WithoutRewritingOpening()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, 8_000);
        SeedCashSale(fx, 1_000);
        var bank = Accounts(fx).Create(Bank(fx, "بنك السجل", opening: 4_000));
        var cash = Accounts(fx).List(fx.Admin).Single(a => a.AccountCode == AccountCodes.Cash);
        var transfer = Transfers(fx).Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = cash.Id,
            ToFinancialAccountId = bank.Id,
            AmountMinor = 700,
            Reference = "REF-LEDGER-7",
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = fx.Admin.Id
        });

        var reports = new AccountingReportRepository(fx.Factory);
        var cashOnly = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today.AddDays(-1),
            To = DateTime.Today,
            FinancialAccountId = "fin-1110"
        });
        Assert.All(cashOnly.Rows, r => Assert.Equal(AccountCodes.Cash, r.AccountCode));
        Assert.Contains(cashOnly.Rows, r => r.ReferenceNumber == transfer.TransferNumber);

        var source = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today.AddDays(-1),
            To = DateTime.Today,
            FinancialAccountId = AccountCodes.Cash,
            SourceType = JournalSourceTypes.FinancialTransfer
        });
        Assert.All(source.Rows, r => Assert.Equal(JournalSourceTypes.FinancialTransfer, r.SourceType));
        Assert.Equal(cashOnly.OpeningMinor, source.OpeningMinor);
        Assert.Equal(cashOnly.ClosingMinor, source.ClosingMinor);

        var search = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today.AddDays(-1),
            To = DateTime.Today,
            Search = "REF-LEDGER-7"
        });
        Assert.NotEmpty(search.Rows);
        Assert.All(search.Rows, r => Assert.Contains("REF-LEDGER-7", r.Description));
        Assert.Equal(2, search.Rows.Count);
    }

    [Fact]
    public void Transfers_AppearOncePerAccount_AndExportDoesNotDuplicateLines()
    {
        using var fx = new TestDatabaseFixture();
        OpenCashbox(fx, 9_000);
        var bank = Accounts(fx).Create(Bank(fx, "بنك التصدير", opening: 3_000));
        var cash = Accounts(fx).List(fx.Admin).Single(a => a.AccountCode == AccountCodes.Cash);
        var transfer = Transfers(fx).Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = cash.Id,
            ToFinancialAccountId = bank.Id,
            AmountMinor = 1_200,
            Reference = "XFER-ONCE",
            ClientRequestId = Guid.NewGuid().ToString("D"),
            ActingUserId = fx.Admin.Id
        });

        var reports = new AccountingReportRepository(fx.Factory);
        var all = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today,
            To = DateTime.Today
        });
        var cashView = reports.GetUnifiedLedger(new UnifiedLedgerQuery
        {
            From = DateTime.Today,
            To = DateTime.Today,
            FinancialAccountId = AccountCodes.Cash
        });

        Assert.Equal(all.Rows.Count, all.Rows.Select(r => r.JournalLineId).Distinct().Count());
        Assert.Equal(2, all.Rows.Count(r => r.SourceId == transfer.Id));
        Assert.Equal(1, cashView.Rows.Count(r => r.SourceId == transfer.Id));
        Assert.Equal(1_200, all.InternalTransferTotalMinor);
        Assert.Equal(all.PeriodRows.Sum(r => r.InMinor), all.InMinor);
        Assert.Equal(all.PeriodRows.Sum(r => r.OutMinor), all.OutMinor);
        Assert.True(all.TransferInMinor >= 1_200);
        Assert.True(all.TransferOutMinor >= 1_200);
        Assert.Equal(1_200, all.PeriodRows.Single(r => r.AccountCode == AccountCodes.Cash).TransferOutMinor);
        Assert.Equal(1_200, all.PeriodRows.Single(r => r.FinancialAccountId == bank.Id).TransferInMinor);
        Assert.DoesNotContain(all.PeriodRows, r => r.InMinor == 1_200 || r.OutMinor == 1_200);

        var csv = UnifiedLedgerExport.ToCsv(all, "ر.ي");
        var periodCsv = UnifiedLedgerExport.PeriodToCsv(all, "ر.ي");
        Assert.Equal(2, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(line => line.Contains(transfer.TransferNumber)));
        Assert.Equal(1, UnifiedLedgerExport.ToCsv(cashView, "ر.ي").Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(line => line.Contains(transfer.TransferNumber)));
        Assert.Contains("افتتاحي", periodCsv);
        Assert.Equal(all.Rows.Count + 1, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(all.PeriodRows.Count + 1, periodCsv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    private static FinancialAccountService Accounts(TestDatabaseFixture fx) =>
        new(new FinancialAccountRepository(fx.Factory, fx.UnitOfWork), new AccountingReportRepository(fx.Factory));

    private static FinancialTransferService Transfers(TestDatabaseFixture fx) =>
        new(new FinancialTransferRepository(fx.Factory, fx.UnitOfWork));

    private static FinancialAccountCreateRequest Bank(TestDatabaseFixture fx, string name, long opening) => new()
    {
        NameAr = name,
        Kind = FinancialAccountKinds.Bank,
        OpeningBalanceMinor = opening,
        AllowNegativeBalance = true,
        ClientRequestId = Guid.NewGuid().ToString("D"),
        ActingUserId = fx.Admin.Id
    };

    private static void OpenCashbox(TestDatabaseFixture fx, long counted) =>
        new CashboxRepository(fx.Factory, fx.UnitOfWork).ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "open-" + Guid.NewGuid().ToString("N")
        });

    private static void SeedCashSale(TestDatabaseFixture fx, long price)
    {
        var med = fx.SaveMedicine(new Medicine { ArabicName = "سجل", SalePriceMinor = price });
        fx.AdjustBatch(med.Id, "UL", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), 10, 100, StockMovementTypes.Adjustment);
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaymentMethod = PaymentMethods.Cash,
            PaidAmountMinor = price,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = price }]
        });
    }

}
