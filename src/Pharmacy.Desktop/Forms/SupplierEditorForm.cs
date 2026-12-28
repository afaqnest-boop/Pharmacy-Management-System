using Pharmacy.Core.Accounting;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SupplierEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Supplier? _existing;
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblName = new();
    private readonly Label _lblPhone = new();
    private readonly Label _lblAddress = new();
    private readonly Label _lblNotes = new();
    private readonly KryptonTextBox _txtName = new();
    private readonly KryptonTextBox _txtPhone = new();
    private readonly KryptonTextBox _txtAddress = new();
    private readonly KryptonTextBox _txtNotes = new();
    private readonly Label _lblOpeningBalance = new();
    private readonly KryptonNumericUpDown _numOpeningBalance = new();
    private readonly Label _lblForeignOpening = new();
    private readonly KryptonComboBox _cmbForeign = new();
    private readonly KryptonNumericUpDown _numForeign = ExchangeUi.AmountBox();
    private readonly Label _lblForeignAmount = new();
    private readonly Label _lblForeignRate = new();
    private readonly Label _lblForeignSummary = new();
    private readonly KryptonNumericUpDown _numForeignRate = ExchangeUi.RateBox();
    private IReadOnlyList<CurrencyOption> _foreign = [];
    private readonly KryptonButton _btnSave = new() { Text = "حفظ" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };
    private readonly Panel _body = new();
    private readonly Panel _footer = new();

    public Supplier? SavedSupplier { get; private set; }
    public bool OpeningBalanceVisible => _lblOpeningBalance.Visible && _numOpeningBalance.Visible;
    public bool OpeningBalanceEditable => _numOpeningBalance.Enabled;
    public long OpeningBalanceMinor => Money.FromDecimal(_numOpeningBalance.Value);
    public string SubtitleForTests => _lblSubtitle.Text.Trim('\u200F');

    public void FillForTests(string name, decimal openingBalance)
    {
        _txtName.Text = name;
        if (_numOpeningBalance.Enabled)
            _numOpeningBalance.Value = openingBalance;
    }

    public void FillForeignForTests(string currency, decimal amount, decimal rate)
    {
        _cmbForeign.SelectedIndex = _foreign.ToList().FindIndex(c => CurrencyCatalog.Same(c.Symbol, currency)) + 1;
        _numForeign.Value = amount;
        _numForeignRate.Value = rate;
    }

    public string ForeignSummaryForTests => _lblForeignSummary.Text;

    public void SaveForTests() => Save();

    public SupplierEditorForm(AppServices services, Supplier? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة مورد جديد" : "تعديل المورد";
        Size = new Size(520, 800);
        MinimumSize = new Size(500, 640);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 18, 28, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.AutoScroll = true;

        StyleFieldLabel(
            _lblSubtitle,
            existing is null
                ? "\u200Fأدخل بيانات المورد · الرمز: يُولَّد تلقائياً عند الحفظ"
                : $"\u200Fتعديل: {existing.Name} · الرمز: {existing.Code}",
            muted: true);
        StyleFieldLabel(_lblName, "\u200Fاسم المورد *");
        StyleFieldLabel(_lblPhone, "\u200Fرقم الهاتف (اختياري)");
        StyleFieldLabel(_lblAddress, "\u200Fالعنوان (اختياري)");
        StyleFieldLabel(_lblNotes, "\u200Fملاحظات (اختياري)");
        StyleFieldLabel(_lblOpeningBalance, $"\u200Fالرصيد الافتتاحي المستحق للمورد ({_services.CurrentSettings.CurrencySymbol}) — اختياري");
        _txtName.AccessibleName = "اسم المورد (إلزامي)";
        _txtName.CueHint.CueHintText = "إلزامي";
        _numOpeningBalance.AccessibleName = "الرصيد الافتتاحي للمورد";
        _numOpeningBalance.AccessibleDescription = "يُسجَّل مرة واحدة ويُسدَّد من حساب المورد.";

        _numOpeningBalance.DecimalPlaces = 2;
        _numOpeningBalance.Minimum = 0;
        _numOpeningBalance.Maximum = 1_000_000_000m;
        _numOpeningBalance.Value = 0;
        AppTheme.StyleNumeric(_numOpeningBalance);

        AppTheme.StyleTextBox(_txtName);
        AppTheme.StyleTextBox(_txtPhone);
        AppTheme.StyleTextBox(_txtAddress);
        AppTheme.StyleTextBox(_txtNotes);
        foreach (var txt in new[] { _txtName, _txtPhone, _txtAddress, _txtNotes })
        {
            txt.RightToLeft = RightToLeft.Yes;
            AppTheme.ProtectInputBorders(txt);
        }

        if (existing is not null)
        {
            _txtName.Text = existing.Name;
            _txtPhone.Text = existing.Phone ?? "";
            _txtAddress.Text = existing.Address ?? "";
            _txtNotes.Text = existing.Notes ?? "";
            var opening = _services.SupplierAccounts.GetOpeningBalance(existing.Id);
            if (opening is not null)
            {
                _numOpeningBalance.Value = Money.ToDecimal(opening.AmountMinor);
                _numOpeningBalance.Enabled = false;
            }
        }

        // One opening balance per currency: those already recorded are listed instead of offered again.
        var recorded = existing is null ? [] : _services.SupplierAccounts.GetOpeningBalances(existing.Id).Where(o => o.CurrencyCode is not null).ToList();
        _foreign = ExchangeUi.Foreign(_services.CurrentSettings).Where(c => !recorded.Any(o => CurrencyCatalog.Same(o.CurrencyCode, c.Symbol))).ToList();
        StyleFieldLabel(_lblForeignOpening, PopupStyle.Rtl("رصيد افتتاحي بعملة أخرى — اختياري"
            + (recorded.Count == 0 ? "" : " · المسجل: " + string.Join("، ", recorded.Select(o => Money.Format(o.NativeAmountMinor, o.CurrencyCode))))));
        StyleFieldLabel(_lblForeignAmount, "");
        StyleFieldLabel(_lblForeignRate, "");
        StyleFieldLabel(_lblForeignSummary, "", muted: true);
        AppTheme.StyleCombo(_cmbForeign);
        _cmbForeign.RightToLeft = RightToLeft.No;
        _cmbForeign.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _cmbForeign.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbForeign.AccessibleName = "عملة الرصيد الافتتاحي الآخر";
        _cmbForeign.Items.Add("بدون");
        foreach (var currency in _foreign)
            _cmbForeign.Items.Add(currency.ToString());
        _cmbForeign.SelectedIndex = 0;
        _cmbForeign.SelectedIndexChanged += (_, _) =>
        {
            if (ExchangeUi.Selected(_cmbForeign, _foreign) is { } symbol)
                ExchangeUi.Set(_numForeignRate, _services.FinancialAccounts.LastRate(symbol) ?? 0);
            // The list is still closing here; moving or resizing it now can crash inside Windows, so wait until it is done.
            if (IsHandleCreated)
                BeginInvoke(() =>
                {
                    LayoutBody();
                    if (_lblForeignSummary.Visible)
                        _body.ScrollControlIntoView(_lblForeignSummary);
                });
            else
                LayoutBody();
        };

        _body.Controls.Add(_lblForeignOpening);
        _body.Controls.Add(_cmbForeign);
        _body.Controls.Add(_lblForeignAmount);
        _body.Controls.Add(_numForeign);
        _body.Controls.Add(_lblForeignRate);
        _body.Controls.Add(_numForeignRate);
        _body.Controls.Add(_lblForeignSummary);
        foreach (var box in new[] { _numOpeningBalance, _numForeign, _numForeignRate })
        {
            box.TextChanged += (_, _) => UpdateForeignSummary();
            box.ValueChanged += (_, _) => UpdateForeignSummary();
        }
        _body.Controls.Add(_lblSubtitle);
        _body.Controls.Add(_lblName);
        _body.Controls.Add(_txtName);
        _body.Controls.Add(_lblPhone);
        _body.Controls.Add(_txtPhone);
        _body.Controls.Add(_lblAddress);
        _body.Controls.Add(_txtAddress);
        _body.Controls.Add(_lblNotes);
        _body.Controls.Add(_txtNotes);
        _body.Controls.Add(_lblOpeningBalance);
        _body.Controls.Add(_numOpeningBalance);
        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StylePrimaryButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 128);
        PolishDialogButton(_btnCancel, btnH, 120);
        _btnSave.Click += (_, _) => Save();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnSave);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 128);
            PolishDialogButton(_btnCancel, btnH, 120);
            LayoutBody();
            LayoutFooter(btnH);
        };
    }

    private static void StyleFieldLabel(Label lbl, string text, bool muted = false)
    {
        lbl.Text = text;
        lbl.Font = muted ? AppTheme.FontRegular(10f) : AppTheme.FontBold(10f);
        lbl.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.Padding = new Padding(4, 0, 4, 0);
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        // Use display width (ignore scrollbar) so fields stay full width.
        var viewW = _body.ClientSize.Width;
        if (_body.VerticalScroll.Visible)
            viewW += SystemInformation.VerticalScrollBarWidth;
        var w = Math.Max(40, viewW - pad.Horizontal);
        var x = pad.Left;
        // Scrolled content keeps its offset when it is laid out again.
        var y = pad.Top + _body.AutoScrollPosition.Y;
        const int labelH = 28;
        const int gapLabelField = 8;
        const int gapFields = 16;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        // Bring fields above any chrome painting issues.
        foreach (Control c in new Control[]
                 {
                     _lblSubtitle, _lblName, _txtName, _lblPhone, _txtPhone,
                     _lblAddress, _txtAddress, _lblNotes, _txtNotes,
                     _lblOpeningBalance, _numOpeningBalance
                 })
        {
            c.Visible = true;
            c.BringToFront();
        }

        _lblSubtitle.SetBounds(x, y, w, labelH);
        y += labelH + 12;

        void Place(Label label, Control field)
        {
            label.SetBounds(x, y, w, labelH);
            y += labelH + gapLabelField;
            field.SetBounds(x, y, w, inputH);
            y += inputH + gapFields;
        }

        Place(_lblName, _txtName);
        Place(_lblPhone, _txtPhone);
        Place(_lblAddress, _txtAddress);
        Place(_lblNotes, _txtNotes);
        Place(_lblOpeningBalance, _numOpeningBalance);

        var foreign = ExchangeUi.Selected(_cmbForeign, _foreign);
        _lblForeignAmount.Visible = _numForeign.Visible = _lblForeignRate.Visible = _numForeignRate.Visible = _lblForeignSummary.Visible = foreign is not null;
        Place(_lblForeignOpening, _cmbForeign);
        if (foreign is not null)
        {
            _lblForeignAmount.Text = PopupStyle.Rtl($"المبلغ المستحق للمورد ({foreign})");
            Place(_lblForeignAmount, _numForeign);
            _lblForeignRate.Text = ExchangeUi.RateCaption(foreign, _services.CurrentSettings.CurrencySymbol);
            Place(_lblForeignRate, _numForeignRate);
            UpdateForeignSummary();
            _lblForeignSummary.SetBounds(x, y, w, labelH * 2);
            y += labelH * 2 + gapFields;
        }

        _body.AutoScrollMinSize = new Size(0, y - _body.AutoScrollPosition.Y + pad.Bottom);
    }

    /// <summary>Shows what will be recorded while the numbers are typed.</summary>
    private void UpdateForeignSummary()
    {
        if (ExchangeUi.Selected(_cmbForeign, _foreign) is not { } symbol)
            return;
        var baseSymbol = _services.CurrentSettings.CurrencySymbol;
        var amount = Money.FromDecimal(Typed(_numForeign));
        var rate = Typed(_numForeignRate);
        if (amount <= 0)
        {
            _lblForeignSummary.Text = PopupStyle.Rtl("المبلغ صفر، فلن يُسجَّل رصيد بهذه العملة.");
            return;
        }
        if (rate <= 0)
        {
            _lblForeignSummary.Text = PopupStyle.Rtl("أدخل سعر الصرف لحساب قيمة هذا الرصيد.");
            return;
        }
        try
        {
            var value = ExchangeRules.ToBase(amount, rate);
            var text = $"قيمة {Money.Format(amount, symbol)} تساوي {Money.Format(value, baseSymbol)}";
            // An existing supplier may already owe or have paid other amounts, so only a new one has a simple total.
            if (_existing is null)
                text += $"\nإجمالي المستحق للمورد: {Money.Format(value + Money.FromDecimal(Typed(_numOpeningBalance)), baseSymbol)}";
            _lblForeignSummary.Text = PopupStyle.Rtl(text);
        }
        catch (ArgumentException ex)
        {
            _lblForeignSummary.Text = PopupStyle.Rtl(ex.Message);
        }
    }

    /// <summary>Reads the text itself: asking the box for its value would reformat it under the cursor.</summary>
    private static decimal Typed(KryptonNumericUpDown box) =>
        decimal.TryParse(box.Text, out var value) ? Math.Clamp(value, box.Minimum, box.Maximum) : 0;

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(128, _btnSave.Width), btnH);
        _btnCancel.Size = new Size(Math.Max(120, _btnCancel.Width), btnH);
        _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
        _btnCancel.Location = new Point(_btnSave.Left - gap - _btnCancel.Width, _footer.Padding.Top);
    }

    private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var pad = new Padding(20, 8, 20, 8);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 12);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Character;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    private void Save()
    {
        try
        {
            var supplier = _existing ?? new Supplier();
            supplier.Name = _txtName.Text.Trim();
            supplier.Phone = string.IsNullOrWhiteSpace(_txtPhone.Text) ? null : _txtPhone.Text.Trim();
            supplier.Address = string.IsNullOrWhiteSpace(_txtAddress.Text) ? null : _txtAddress.Text.Trim();
            supplier.Notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim();
            supplier.OpeningBalanceMinor = _numOpeningBalance.Enabled ? Money.FromDecimal(_numOpeningBalance.Value) : 0;
            supplier.ForeignOpenings = ExchangeUi.Selected(_cmbForeign, _foreign) is { } symbol && _numForeign.Value > 0
                ? [new SupplierForeignOpening { CurrencyCode = symbol, AmountMinor = Money.FromDecimal(_numForeign.Value), ExchangeRate = _numForeignRate.Value }]
                : [];
            SavedSupplier = _services.SupplierAccounts.RegisterOrUpdate(supplier, _services.RequireUserId());
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر حفظ المورد");
        }
    }
}
