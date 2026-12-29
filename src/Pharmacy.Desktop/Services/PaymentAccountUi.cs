using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Services;

/// <summary>Binds the payment account combo. Changing the account never changes method or amount.</summary>
internal static class PaymentAccountUi
{
    /// <param name="allowForeign">Only screens that ask for the foreign amount may offer foreign accounts.</param>
    public static List<PaymentAccountOption> Load(AppServices services, string paymentMethod, bool allowForeign = false, bool forRefund = false)
    {
        if (services.CurrentUser is null)
            return [];
        try
        {
            return services.FinancialAccounts.ListForPayment(services.CurrentUser, paymentMethod, allowForeign, forRefund);
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>Account name, with its currency when the name does not say it. The mark keeps the last bracket in its place.</summary>
    public static string Label(PaymentAccountOption account) =>
        account.CurrencyCode is null || account.NameAr.Contains(account.CurrencyCode, StringComparison.Ordinal)
            ? account.NameAr
            : $"{account.NameAr} ({account.CurrencyCode})\u200F";

    public static void Fill(KryptonComboBox combo, IReadOnlyList<PaymentAccountOption> accounts, Label? issue, bool enabled)
    {
        combo.Items.Clear();
        foreach (var account in accounts)
            combo.Items.Add(Label(account));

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

    /// <summary>Reloads the list and puts the earlier choice back when it is still offered.</summary>
    public static void Reload(
        AppServices services, KryptonComboBox combo, List<PaymentAccountOption> accounts, Label? issue, string paymentMethod, bool enabled, bool forRefund = false)
    {
        var chosen = SelectedId(combo, accounts);
        accounts.Clear();
        if (enabled)
            accounts.AddRange(Load(services, paymentMethod, allowForeign: true, forRefund));
        Fill(combo, accounts, issue, enabled);
        if (issue is { Visible: true } && paymentMethod == PaymentMethods.Cash && services.CurrentUser is { UsesCashierBoxes: true })
            issue.Text = "\u200F" + CashierShiftRules.ShiftRequiredMessage;
        var index = accounts.FindIndex(a => a.Id == chosen);
        if (index >= 0)
            combo.SelectedIndex = index;
    }

    public static PaymentAccountOption? Selected(KryptonComboBox combo, IReadOnlyList<PaymentAccountOption> accounts)
    {
        var index = combo.SelectedIndex;
        return index >= 0 && index < accounts.Count ? accounts[index] : null;
    }

    public static string? SelectedId(KryptonComboBox combo, IReadOnlyList<PaymentAccountOption> accounts)
    {
        return Selected(combo, accounts)?.Id;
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
