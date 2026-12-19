using Pharmacy.Core.Accounting;
using Pharmacy.Desktop.Forms;

namespace Pharmacy.Desktop.Tests;

public sealed class FinancialTransferFormTests
{
    private static List<FinancialAccount> Accounts() =>
    [
        new() { Id = "fin-1110", AccountCode = "1110", NameAr = "الصندوق الرئيسي", Kind = FinancialAccountKinds.Cash, IsSystem = true, IsActive = true, BalanceMinor = 5_000 },
        new() { Id = "fin-1120", AccountCode = "1120", NameAr = "البنك", Kind = FinancialAccountKinds.Bank, IsSystem = true, IsActive = true, AllowNegativeBalance = true },
        new() { Id = "fin-a", AccountCode = "1152-X-001", NameAr = "بنك أ", Kind = FinancialAccountKinds.Bank, IsActive = true, BalanceMinor = 10_000 },
        new() { Id = "fin-off", AccountCode = "1152-X-002", NameAr = "موقوف", Kind = FinancialAccountKinds.Bank, IsActive = false }
    ];

    private static FinancialTransferDateBounds Bounds(bool enabled = true) => new()
    {
        MinDate = DateTime.Today.AddDays(-7),
        MaxDate = DateTime.Today,
        AccountingEnabled = enabled
    };

    [Fact]
    public void Lists_ActiveAccountsOnly_AndDestinationExcludesSource()
    {
        RunSta(() =>
        {
            using var form = new FinancialTransferForm(Accounts(), "fin-a", Bounds(), cashboxOpened: true, "ر.ي", "admin", _ => throw new InvalidOperationException());
            Assert.Equal(["fin-1110", "fin-1120", "fin-a"], form.SourceIds);
            Assert.Equal("fin-a", form.SelectedSourceId);
            Assert.Equal(["fin-1110", "fin-1120"], form.DestinationIds);
            Assert.Null(form.SelectedDestinationId);
            Assert.False(form.CanPost);

            form.SelectedSourceId = "fin-1120";
            Assert.Equal(["fin-1110", "fin-a"], form.DestinationIds);
            Assert.Equal(DateTime.Today.AddDays(-7), form.MinDate);
            Assert.Equal(DateTime.Today, form.MaxDate);
            Assert.Equal(DateTime.Today, form.TransferDate);
        });
    }

    [Fact]
    public void Preview_ShowsBalanceBeforeAndAfter_AndBlocksNegativeSource()
    {
        RunSta(() =>
        {
            using var form = new FinancialTransferForm(Accounts(), "fin-a", Bounds(), cashboxOpened: true, "ر.ي", "admin", _ => throw new InvalidOperationException());
            form.SelectedDestinationId = "fin-1120";
            form.AmountMinor = 4_000;
            Assert.True(form.CanPost);
            Assert.Contains("100.00", form.PreviewText);
            Assert.Contains("60.00", form.PreviewText);
            Assert.Contains("مدين: البنك", form.PreviewText);
            Assert.Contains("دائن: بنك أ", form.PreviewText);
            Assert.Equal(string.Empty, form.WarningText);

            form.AmountMinor = 10_001;
            Assert.False(form.CanPost);
            Assert.Contains("لا يسمح برصيد سالب", form.WarningText);

            form.SelectedSourceId = "fin-1120";
            form.SelectedDestinationId = "fin-a";
            Assert.True(form.CanPost);
            Assert.Contains("يسمح بالسالب", form.PreviewText);
        });
    }

    [Fact]
    public void MainCashbox_IsBlockedUntilOpened_AndDisabledAccountingBlocksPosting()
    {
        RunSta(() =>
        {
            using (var form = new FinancialTransferForm(Accounts(), "fin-a", Bounds(), cashboxOpened: false, "ر.ي", "admin", _ => throw new InvalidOperationException()))
            {
                form.SelectedDestinationId = "fin-1110";
                form.AmountMinor = 100;
                Assert.False(form.CanPost);
                Assert.Equal(FinancialTransferRules.CashboxNotOpenedMessage, form.WarningText);
                form.SelectedDestinationId = "fin-1120";
                Assert.True(form.CanPost);
            }

            using var disabled = new FinancialTransferForm(Accounts(), "fin-a", Bounds(enabled: false), cashboxOpened: true, "ر.ي", "admin", _ => throw new InvalidOperationException());
            disabled.SelectedDestinationId = "fin-1120";
            disabled.AmountMinor = 100;
            Assert.False(disabled.CanPost);
            Assert.Equal(FinancialTransferRules.AccountingDisabledMessage, disabled.WarningText);
        });
    }

    [Fact]
    public void Submit_KeepsRequestIdAcrossRetries_AndSendsAllFields()
    {
        RunSta(() =>
        {
            var calls = new List<FinancialTransferRequest>();
            var fail = true;
            using var form = new FinancialTransferForm(Accounts(), "fin-a", Bounds(), cashboxOpened: true, "ر.ي", "admin-1", request =>
            {
                calls.Add(request);
                if (fail)
                    throw new InvalidOperationException("خطأ مؤقت");
                return new FinancialTransfer { Id = "t-1" };
            });

            Assert.False(form.Submit(askConfirmation: false));
            Assert.Empty(calls);

            form.SelectedDestinationId = "fin-1120";
            form.AmountMinor = 2_500;
            form.TransferDate = DateTime.Today.AddDays(-2);
            form.Reference = " إيداع 9 ";
            form.Notes = "ملاحظة";
            Assert.False(form.Submit(askConfirmation: false));
            Assert.Equal("خطأ مؤقت", form.ErrorText);

            fail = false;
            Assert.True(form.Submit(askConfirmation: false));
            Assert.Equal(DialogResult.OK, form.DialogResult);
            Assert.Equal("t-1", form.Result!.Id);
            Assert.Equal(2, calls.Count);
            Assert.All(calls, c => Assert.Equal(form.ClientRequestId, c.ClientRequestId));
            var sent = calls[1];
            Assert.Equal("fin-a", sent.FromFinancialAccountId);
            Assert.Equal("fin-1120", sent.ToFinancialAccountId);
            Assert.Equal(2_500, sent.AmountMinor);
            Assert.Equal(DateTime.Today.AddDays(-2), sent.TransferDate);
            Assert.Equal("إيداع 9", sent.Reference);
            Assert.Equal("ملاحظة", sent.Notes);
            Assert.Equal("admin-1", sent.ActingUserId);
        });
    }

    [Fact]
    public void Cancel_PostsNothing()
    {
        RunSta(() =>
        {
            var called = false;
            using var form = new FinancialTransferForm(Accounts(), "fin-a", Bounds(), cashboxOpened: true, "ر.ي", "admin", _ => { called = true; return new FinancialTransfer(); });
            form.SelectedDestinationId = "fin-1120";
            form.AmountMinor = 100;
            Assert.NotNull(form.CancelButton);
            Assert.Equal(DialogResult.Cancel, form.CancelButton!.DialogResult);
            form.DialogResult = form.CancelButton.DialogResult;
            Assert.False(called);
            Assert.Equal(0, form.SubmitCount);
            Assert.Null(form.Result);
        });
    }

    [Fact]
    public void ReverseForm_RequiresReason_AndKeepsRequestId()
    {
        RunSta(() =>
        {
            var transfer = new FinancialTransfer
            {
                Id = "t-1", TransferNumber = "FTR-D01-2026-000001", FromAccountName = "بنك أ", ToAccountName = "البنك",
                AmountMinor = 2_500, BusinessDate = "2026-12-20"
            };
            var calls = new List<FinancialTransferReverseRequest>();
            using var form = new FinancialTransferReverseForm(transfer, "ر.ي", "admin-1", r => { calls.Add(r); return new FinancialTransfer { Id = "r-1" }; });

            Assert.False(form.CanSubmit);
            Assert.Contains("FTR-D01-2026-000001", form.SummaryText);
            Assert.Contains("مدين: بنك أ", form.SummaryText);
            Assert.False(form.Submit(askConfirmation: false));
            Assert.Equal(FinancialTransferRules.ReasonRequiredMessage, form.ErrorText);
            Assert.Empty(calls);

            form.Reason = "  مبلغ خاطئ ";
            Assert.True(form.CanSubmit);
            Assert.True(form.Submit(askConfirmation: false));
            Assert.Equal("t-1", calls.Single().TransferId);
            Assert.Equal("مبلغ خاطئ", calls.Single().Reason);
            Assert.Equal(form.ClientRequestId, calls.Single().ClientRequestId);
            Assert.Equal("r-1", form.Result!.Id);
        });
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار نافذة التحويل.");
        Assert.True(failure is null, failure?.ToString());
    }
}
