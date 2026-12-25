using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Services;

/// <summary>Binds the payment account combo. Changing the account never changes method or amount.</summary>
internal static class PaymentAccountUi
{
    public static List<PaymentAccountOption> Load(AppServices services, string paymentMethod)
    {
        if (services.CurrentUser is null)
            return [];
        try
        {
            return services.FinancialAccounts.ListForPayment(services.CurrentUser, paymentMethod);
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    public static void Fill(KryptonComboBox combo, IReadOnlyList<PaymentAccountOption> accounts, Label? issue, bool enabled)
    {
        combo.Items.Clear();
        foreach (var account in accounts)
            combo.Items.Add(account.NameAr);

        var index = FinancialAccountPaymentRules.PreferredIndex(accounts);
        combo.SelectedIndex = accounts.Count == 0 ? -1 : index;
        combo.Enabled = enabled && accounts.Count > 0;
        AppTheme.FitCombo(combo);

        if (issue is null)
            return;
        var missing = enabled && accounts.Count == 0;
        issue.Visible = missing;
        issue.Text = missing ? "\u200F" + FinancialAccountPaymentRules.NoEligibleAccountMessage : "";
        issue.Height = missing ? 28 : 0;
    }

    public static string? SelectedId(KryptonComboBox combo, IReadOnlyList<PaymentAccountOption> accounts)
    {
        var index = combo.SelectedIndex;
        return index >= 0 && index < accounts.Count ? accounts[index].Id : null;
    }

    public static Label CreateIssueLabel()
    {
        return new Label
        {
            Text = "",
            Visible = false,
            Height = 0,
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.Danger,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            BackColor = Color.White
        };
    }
}
