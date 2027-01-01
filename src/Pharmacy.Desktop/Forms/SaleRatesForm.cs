using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Where the manager sets the exchange rates that the point of sale uses.</summary>
public sealed class SaleRatesForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly List<(string Symbol, KryptonNumericUpDown Rate)> _rows = [];
    private readonly Label _error = new();

    public SaleRatesForm(AppServices services)
    {
        _services = services;
        var symbol = services.CurrentSettings.CurrencySymbol;
        var saved = services.FinancialAccounts.SaleRates();
        var currencies = ExchangeUi.Foreign(services.CurrentSettings);

        Text = "أسعار الصرف في البيع";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 8),
            RightToLeft = RightToLeft.No,
            AutoScroll = true
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210f));

        void Wide(Label label, Color color, string text)
        {
            label.Text = text.Length == 0 ? "" : PopupStyle.Rtl(text);
            label.Font = AppTheme.FontRegular(10.5f);
            label.ForeColor = color;
            label.Dock = DockStyle.Fill;
            label.AutoSize = true;
            label.TextAlign = ContentAlignment.TopRight;
            label.Margin = new Padding(0, 4, 0, 10);
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(label, 0, body.RowCount++);
            body.SetColumnSpan(label, 2);
        }

        body.RowCount = 0;
        Wide(new Label(), AppTheme.TextMuted,
            $"كم {symbol} مقابل الوحدة الواحدة من كل عملة.\nيُستخدم في البيع والتحصيل من العملاء والمرتجعات، ولا يستطيع الكاشير تغييره.\nاترك السعر صفراً لمنع استخدام العملة.");
        foreach (var currency in currencies)
        {
            var rate = ExchangeUi.RateBox();
            ExchangeUi.Set(rate, saved.GetValueOrDefault(CurrencyCatalog.Clean(currency.Symbol)));
            rate.Dock = DockStyle.Fill;
            rate.Margin = new Padding(0, 4, 8, 4);
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(rate, 0, body.RowCount);
            body.Controls.Add(new Label
            {
                Text = PopupStyle.Rtl($"{currency.Name} ({currency.Symbol}):"),
                Font = AppTheme.FontBold(10.5f),
                ForeColor = AppTheme.TextMuted,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight
            }, 1, body.RowCount++);
            _rows.Add((currency.Symbol, rate));
        }
        Wide(_error, AppTheme.Danger, "");

        var save = new KryptonButton { Text = "حفظ الأسعار", Size = new Size(160, 40) };
        var cancel = new KryptonButton { Text = "إلغاء", Size = new Size(120, 40), DialogResult = DialogResult.Cancel };
        AppTheme.StylePrimaryButton(save, 10.5f);
        AppTheme.StyleSecondaryButton(cancel, 10.5f);
        save.Click += (_, _) => Save();
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = Color.White, Padding = new Padding(20, 8, 20, 12), RightToLeft = RightToLeft.No };
        cancel.Location = save.Location = new Point(20, 8);
        footer.Controls.Add(cancel);
        footer.Controls.Add(save);
        footer.Layout += (_, _) => save.Left = cancel.Right + 10;

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        CancelButton = cancel;
        AcceptButton = save;
        ClientSize = new Size(560, Math.Min(640, 400 + _rows.Count * 62));
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
    }

    public void SetRateForTests(string symbol, decimal rate) => _rows.Single(r => r.Symbol == symbol).Rate.Value = rate;

    public void Save()
    {
        try
        {
            _services.FinancialAccounts.SetSaleRates(_rows.ToDictionary(r => r.Symbol, r => r.Rate.Value), _services.RequireUserId());
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _error.Text = PopupStyle.Rtl(ex.Message);
        }
    }
}
