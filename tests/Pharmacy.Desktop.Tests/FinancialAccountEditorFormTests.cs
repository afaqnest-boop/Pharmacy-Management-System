using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;

namespace Pharmacy.Desktop.Tests;

public sealed class FinancialAccountEditorFormTests
{
    private static readonly List<FinancialAccount> SystemAccounts =
    [
        new() { Id = "fin-1110", AccountCode = "1110", NameAr = "الصندوق الرئيسي", Kind = FinancialAccountKinds.Cash, DefaultPaymentMethod = PaymentMethods.Cash, IsSystem = true },
        new() { Id = "fin-1120", AccountCode = "1120", NameAr = "البنك", Kind = FinancialAccountKinds.Bank, DefaultPaymentMethod = PaymentMethods.BankTransfer, IsSystem = true },
        new() { Id = "fin-1130", AccountCode = "1130", NameAr = "مستحقات البطاقات", Kind = FinancialAccountKinds.Card, DefaultPaymentMethod = PaymentMethods.Card, IsSystem = true },
        new() { Id = "fin-1140", AccountCode = "1140", NameAr = "طرق دفع أخرى", Kind = FinancialAccountKinds.Other, DefaultPaymentMethod = PaymentMethods.Other, IsSystem = true }
    ];

    [Fact]
    public void CreateMode_BankFieldsFollowKind_AndDefaultsAreReserved()
    {
        RunSta(() =>
        {
            using var form = FinancialAccountEditorForm.ForCreate(SystemAccounts, "ر.ي", "admin", _ => throw new InvalidOperationException());
            Assert.True(form.IsCreateMode);
            Assert.Equal(FinancialAccountKinds.Bank, form.SelectedKind);
            Assert.DoesNotContain(FinancialAccountKinds.Cash, form.KindChoices);
            Assert.True(form.BankDetailsEnabled);
            Assert.True(form.KindEditable);
            Assert.True(form.OpeningEditable);
            Assert.False(form.AllowNegativeBalance);

            form.SelectedKind = FinancialAccountKinds.Cash;
            Assert.Equal(FinancialAccountKinds.Bank, form.SelectedKind);
            Assert.True(form.BankDetailsEnabled);
            form.SelectedKind = FinancialAccountKinds.Wallet;
            Assert.True(form.BankDetailsEnabled);
            form.SelectedKind = FinancialAccountKinds.Card;
            Assert.False(form.BankDetailsEnabled);

            Assert.False(form.DefaultMethodSelectable);
            foreach (var owner in SystemAccounts)
                Assert.Contains(owner.NameAr + " (" + owner.AccountCode + ")", form.ReservedDefaultsText);
            Assert.Contains("نقدي", form.ReservedDefaultsText);
            Assert.Contains("بطاقة", form.ReservedDefaultsText);
        });
    }

    [Fact]
    public void OpeningPreview_TracksAmountSignAndNegativeSetting()
    {
        RunSta(() =>
        {
            using var form = FinancialAccountEditorForm.ForCreate(SystemAccounts, "ر.ي", "admin", _ => throw new InvalidOperationException());
            form.AccountName = "بنك الاختبار";
            Assert.Contains("لا يُنشأ قيد افتتاحي", form.PreviewText);

            form.OpeningBalanceMinor = 150_000;
            Assert.True(form.PreviewValid);
            Assert.StartsWith("مدين: بنك الاختبار", form.PreviewText);
            Assert.Contains("دائن: أرصدة افتتاحية (3100)", form.PreviewText);
            Assert.Contains("1,500.00", form.PreviewText);

            form.OpeningBalanceMinor = -2_000;
            Assert.False(form.PreviewValid);
            Assert.Equal(FinancialAccountRules.NegativeOpeningMessage, form.PreviewText);

            form.AllowNegativeBalance = true;
            Assert.True(form.PreviewValid);
            Assert.StartsWith("مدين: أرصدة افتتاحية (3100)", form.PreviewText);
            Assert.Contains("دائن: بنك الاختبار", form.PreviewText);
        });
    }

    [Fact]
    public void Submit_ValidatesInput_KeepsRequestIdAcrossRetries()
    {
        RunSta(() =>
        {
            var calls = new List<FinancialAccountCreateRequest>();
            var fail = true;
            using var form = FinancialAccountEditorForm.ForCreate(SystemAccounts, "ر.ي", "admin-1", request =>
            {
                calls.Add(request);
                if (fail)
                    throw new InvalidOperationException("خطأ مؤقت");
                return new FinancialAccount { Id = "fin-new", NameAr = request.NameAr };
            });
            var requestId = form.ClientRequestId;

            Assert.False(form.Submit(askConfirmation: false));
            Assert.Equal(FinancialAccountRules.NameRequiredMessage, form.ErrorText);
            Assert.Empty(calls);

            form.AccountName = "بنك";
            form.OpeningBalanceMinor = -100;
            Assert.False(form.Submit(askConfirmation: false));
            Assert.Equal(FinancialAccountRules.NegativeOpeningMessage, form.ErrorText);
            Assert.Empty(calls);

            form.OpeningBalanceMinor = 5_000;
            form.BankName = "بنك الكريمي";
            Assert.False(form.Submit(askConfirmation: false));
            Assert.Equal("خطأ مؤقت", form.ErrorText);

            fail = false;
            Assert.True(form.Submit(askConfirmation: false));
            Assert.Equal(DialogResult.OK, form.DialogResult);
            Assert.Equal("fin-new", form.Result!.Id);

            Assert.Equal(2, calls.Count);
            Assert.All(calls, c => Assert.Equal(requestId, c.ClientRequestId));
            Assert.Equal(requestId, form.ClientRequestId);
            Assert.Equal("admin-1", calls[1].ActingUserId);
            Assert.Equal(5_000, calls[1].OpeningBalanceMinor);
            Assert.Equal("بنك الكريمي", calls[1].BankName);
            Assert.False(calls[1].AllowNegativeBalance);
        });
    }

    [Fact]
    public void Cancel_DoesNotSubmit_OrChangeRequestId()
    {
        RunSta(() =>
        {
            var called = false;
            using var form = FinancialAccountEditorForm.ForCreate(SystemAccounts, "ر.ي", "admin", _ => { called = true; return new FinancialAccount(); });
            var requestId = form.ClientRequestId;
            form.AccountName = "بنك";

            Assert.NotNull(form.CancelButton);
            Assert.Equal(DialogResult.Cancel, form.CancelButton!.DialogResult);
            form.DialogResult = form.CancelButton.DialogResult;

            Assert.False(called);
            Assert.Equal(0, form.SubmitCount);
            Assert.Null(form.Result);
            Assert.Equal(requestId, form.ClientRequestId);
        });
    }

    [Fact]
    public void EditMode_LocksKindAndOpening_AndCarriesRowVersion()
    {
        RunSta(() =>
        {
            var account = new FinancialAccount
            {
                Id = "fin-x", AccountCode = "1151-ABC-001", NameAr = "صندوق فرعي", Kind = FinancialAccountKinds.Cash,
                Notes = "قديم", RowVersion = 4, AllowNegativeBalance = false
            };
            FinancialAccountUpdateRequest? sent = null;
            using var form = FinancialAccountEditorForm.ForEdit(account, SystemAccounts, "ر.ي", "admin", r => { sent = r; return account; });

            Assert.False(form.IsCreateMode);
            Assert.False(form.KindEditable);
            Assert.False(form.OpeningEditable);
            Assert.False(form.DefaultMethodSelectable);
            Assert.False(form.BankDetailsEnabled);
            Assert.Equal("صندوق فرعي", form.AccountName);
            Assert.Equal("قديم", form.Notes);

            form.AccountName = "صندوق الفرع";
            Assert.True(form.Submit(askConfirmation: false));
            Assert.Equal("fin-x", sent!.Id);
            Assert.Equal(4, sent.ExpectedRowVersion);
            Assert.Equal("صندوق الفرع", sent.NameAr);
            Assert.Null(sent.BankName);
            Assert.Null(sent.AccountNumber);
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار نافذة الحساب المالي.");
        Assert.True(failure is null, failure?.ToString());
    }
}
