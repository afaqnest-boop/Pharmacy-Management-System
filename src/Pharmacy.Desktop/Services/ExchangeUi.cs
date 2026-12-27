using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Accounting;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Services;

/// <summary>Shared pieces for screens that take an amount in one currency and settle it in another.</summary>
internal static class ExchangeUi
{
    public static decimal? LastRate(AppServices services, string? currency) =>
        currency is null ? null : services.FinancialAccounts.LastRate(currency);

    /// <summary>Currencies other than the base one.</summary>
    public static IReadOnlyList<CurrencyOption> Foreign(PharmacySettings settings) =>
        CurrencyCatalog.All(settings.CustomCurrencies).Where(c => !CurrencyCatalog.Same(c.Symbol, settings.CurrencySymbol)).ToList();

    /// <summary>Base currency first, then the foreign ones.</summary>
    public static void FillCurrencies(KryptonComboBox combo, IReadOnlyList<CurrencyOption> foreign, string baseSymbol)
    {
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.Items.Clear();
        combo.Items.Add($"العملة الأساسية ({baseSymbol})");
        foreach (var currency in foreign)
            combo.Items.Add(currency.ToString());
        combo.SelectedIndex = 0;
        AppTheme.FitCombo(combo);
    }

    /// <summary>Selected foreign symbol, or null for the base currency.</summary>
    public static string? Selected(KryptonComboBox combo, IReadOnlyList<CurrencyOption> foreign) =>
        combo.SelectedIndex > 0 && combo.SelectedIndex <= foreign.Count ? foreign[combo.SelectedIndex - 1].Symbol : null;

    public static KryptonNumericUpDown AmountBox()
    {
        var box = new KryptonNumericUpDown { DecimalPlaces = 2, ThousandsSeparator = true, Minimum = 0m, Maximum = 9_999_999_999m };
        AppTheme.StyleNumeric(box, 11f);
        return box;
    }

    public static KryptonNumericUpDown RateBox()
    {
        var box = new KryptonNumericUpDown { DecimalPlaces = 2, ThousandsSeparator = true, Minimum = 0m, Maximum = ExchangeRules.MaxRate };
        AppTheme.StyleNumeric(box, 11f);
        box.ValueChanged += (_, _) => box.DecimalPlaces = Decimals(box.Value);
        return box;
    }

    public static string RateCaption(string one, string other) => PopupStyle.Rtl($"سعر الصرف — كم {other} مقابل 1 {one}");

    public static string RateMissing => ExchangeRules.RateRequiredMessage;

    /// <summary>Two decimals unless the rate needs more.</summary>
    private static int Decimals(decimal rate)
    {
        for (var places = 2; places < ExchangeRules.RateDecimals; places++)
        {
            if (Math.Round(rate, places) == rate)
                return places;
        }
        return ExchangeRules.RateDecimals;
    }

    /// <summary>What a supplier is owed: each currency on its own, then the book value of all of it.</summary>
    public static string DebtText(Supplier supplier, string baseSymbol)
    {
        if (supplier.ForeignDebts.Count == 0)
            return Money.Format(supplier.BalanceMinor, baseSymbol);
        var parts = supplier.ForeignDebts.Select(d => Money.Format(d.ForeignMinor, d.CurrencyCode)).ToList();
        if (supplier.BaseCurrencyDebtMinor != 0)
            parts.Insert(0, Money.Format(supplier.BaseCurrencyDebtMinor, baseSymbol));
        return string.Join(" + ", parts);
    }

    public static void Set(KryptonNumericUpDown box, decimal value) => box.Value = Math.Clamp(value, box.Minimum, box.Maximum);
}

/// <summary>
/// Keeps a rate and a converted amount in step with a source amount. Either one can be typed: the amounts are what gets
/// saved, and the rate is only the way between them.
/// </summary>
internal sealed class ExchangeFields
{
    private readonly string _baseSymbol;
    private readonly Func<string, decimal?> _lastRate;
    private string? _from;
    private string? _to;
    private long _amount;
    private bool _updating;

    public ExchangeFields(string baseSymbol, Func<string, decimal?> lastRate)
    {
        _baseSymbol = baseSymbol;
        _lastRate = lastRate;
        Rate.ValueChanged += (_, _) => Sync(fromRate: true);
        Converted.ValueChanged += (_, _) => Sync(fromRate: false);
    }

    public KryptonNumericUpDown Rate { get; } = ExchangeUi.RateBox();
    public KryptonNumericUpDown Converted { get; } = ExchangeUi.AmountBox();

    /// <summary>For the cashier: the manager's rate and its result can be read but not typed over.</summary>
    public void Lock() => Rate.Enabled = Converted.Enabled = false;

    /// <summary>Raised after the rate or the converted amount changed.</summary>
    public event EventHandler? Changed;

    /// <summary>False when both sides share one currency, so there is nothing to convert.</summary>
    public bool Needed => !ExchangeRules.SameCurrency(_from, _to);
    public string ToSymbol => _to ?? _baseSymbol;
    public string RateCaption => RatePerTarget
        ? ExchangeUi.RateCaption(_to!, _baseSymbol)
        : ExchangeUi.RateCaption(_from ?? _baseSymbol, ToSymbol);

    /// <summary>Currency the rate is quoted for one unit of.</summary>
    public string RateUnit => (RatePerTarget ? _to : _from) ?? _baseSymbol;

    /// <summary>Converted amount, or null when no conversion applies.</summary>
    public long? ConvertedMinor => Needed ? Money.FromDecimal(Converted.Value) : null;

    /// <summary>Base to foreign: the rate stays "base units for one foreign unit".</summary>
    private bool RatePerTarget => _from is null && _to is not null;

    /// <summary>Sets the two currencies (null is the base one) and suggests the last used rate.</summary>
    public void Bind(string? from, string? to)
    {
        if (ExchangeRules.SameCurrency(_from, from) && ExchangeRules.SameCurrency(_to, to))
            return;
        (_from, _to) = (from, to);
        if (!Needed)
            return;
        var suggested = _from is null || _to is null
            ? _lastRate((_from ?? _to)!)
            : _lastRate(_from) is { } a && _lastRate(_to) is { } b ? Math.Round(a / b, ExchangeRules.RateDecimals) : null;
        _updating = true;
        ExchangeUi.Set(Rate, suggested ?? 0);
        _updating = false;
        Sync(fromRate: true);
    }

    /// <summary>Takes the suggested rate again after its source changed.</summary>
    public void Rebind()
    {
        var (from, to) = (_from, _to);
        (_from, _to) = (null, null);
        Bind(from, to);
    }

    public void SetAmount(long minor)
    {
        if (_amount == minor)
            return;
        _amount = minor;
        Sync(fromRate: true);
    }

    private void Sync(bool fromRate)
    {
        if (_updating || !Needed)
            return;
        _updating = true;
        try
        {
            if (fromRate)
                ExchangeUi.Set(Converted, Money.ToDecimal(Convert(_amount, Rate.Value)));
            else if (_amount > 0 && Converted.Value > 0)
            {
                var amount = Money.ToDecimal(_amount);
                ExchangeUi.Set(Rate, Math.Round(RatePerTarget ? amount / Converted.Value : Converted.Value / amount, ExchangeRules.RateDecimals));
            }
        }
        finally
        {
            _updating = false;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private long Convert(long amount, decimal rate)
    {
        if (amount <= 0 || rate <= 0)
            return 0;
        try
        {
            return RatePerTarget ? ExchangeRules.FromBase(amount, rate) : ExchangeRules.ToBase(amount, rate);
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }
}

/// <summary>Foreign money received against an amount due in the base currency. The amount box belongs to the screen.</summary>
internal sealed class ForeignTender
{
    private readonly string _baseSymbol;
    private readonly Func<string, decimal?> _lastRate;

    public ForeignTender(AppServices services)
    {
        _baseSymbol = services.CurrentSettings.CurrencySymbol;
        _lastRate = services.FinancialAccounts.SaleRate;
        // Set by the manager; the cashier only reads it.
        Rate.Enabled = false;
    }

    public KryptonNumericUpDown Rate { get; } = ExchangeUi.RateBox();
    public string? Currency { get; private set; }
    public string RateMissing => SaleRateStore.MissingMessage(Currency ?? _baseSymbol);
    public bool Active => Currency is not null;
    public string RateCaption => Active ? ExchangeUi.RateCaption(Currency!, _baseSymbol) : "";
    public string AmountCaption(string text) => PopupStyle.Rtl($"{text} ({Currency ?? _baseSymbol})");
    public decimal ExchangeRate => Active ? Rate.Value : 0;

    /// <summary>Follows the chosen account. True when the currency changed, so the amount box has to be refilled.</summary>
    public bool Bind(PaymentAccountOption? account)
    {
        if (ExchangeRules.SameCurrency(Currency, account?.CurrencyCode))
            return false;
        Currency = account?.CurrencyCode;
        if (Active)
            ExchangeUi.Set(Rate, _lastRate(Currency!) ?? 0);
        return true;
    }

    /// <summary>What to receive, in the account currency, to cover the whole amount due.</summary>
    public long AmountFor(long dueMinor) =>
        !Active ? dueMinor : Rate.Value > 0 ? ExchangeRules.ForeignFor(dueMinor, Rate.Value) : 0;

    /// <summary>Base value of the entered amount; zero while the rate is missing.</summary>
    public long ValueOf(long enteredMinor, long dueMinor)
    {
        if (!Active)
            return enteredMinor;
        if (enteredMinor <= 0 || Rate.Value <= 0)
            return 0;
        try
        {
            return ExchangeRules.TenderValue(enteredMinor, Rate.Value, dueMinor);
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }

    public string Describe(long enteredMinor, long dueMinor)
    {
        if (!Active)
            return "";
        if (Rate.Value <= 0)
            return PopupStyle.Rtl(RateMissing);
        var value = ValueOf(enteredMinor, dueMinor);
        var change = Math.Max(0, value - dueMinor);
        return PopupStyle.Rtl($"القيمة: {Money.Format(value, _baseSymbol)}"
            + (change > 0 ? $"\nالباقي للعميل من الصندوق الرئيسي: {Money.Format(change, _baseSymbol)}" : ""));
    }
}

/// <summary>One-line rate and converted amount for screens whose refund or payment row has little height to spare.</summary>
internal sealed class ExchangeBar : TableLayoutPanel
{
    private readonly ExchangeFields _fields;
    private readonly string _amountText;
    private readonly Label _rate = Text();
    private readonly Label _amount = Text();

    public ExchangeBar(ExchangeFields fields, string amountText)
    {
        _fields = fields;
        _amountText = amountText;
        RightToLeft = RightToLeft.Yes;
        BackColor = Color.White;
        Margin = Padding = Padding.Empty;
        Dock = DockStyle.Fill;
        RowCount = 1;
        ColumnCount = 5;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        var column = 0;
        foreach (var control in new Control[] { _rate, fields.Rate, _amount, fields.Converted })
        {
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(control, column++, 0);
        }
        Visible = false;
    }

    /// <summary>Follows the two currencies and the amount; hidden when they are the same currency.</summary>
    public void Update(string? from, string? to, long amountMinor)
    {
        _fields.Bind(from, to);
        _fields.SetAmount(amountMinor);
        Visible = _fields.Needed;
        if (!_fields.Needed)
            return;
        _rate.Text = $"\u200Fسعر 1 {_fields.RateUnit}";
        _amount.Text = $"\u200F{_amountText} ({_fields.ToSymbol})";
    }

    private static Label Text() => new()
    {
        AutoSize = true,
        Font = AppTheme.FontBold(10f),
        ForeColor = AppTheme.TextPrimary,
        Margin = new Padding(8, 0, 12, 0),
        TextAlign = ContentAlignment.MiddleLeft,
        RightToLeft = RightToLeft.Yes
    };
}
