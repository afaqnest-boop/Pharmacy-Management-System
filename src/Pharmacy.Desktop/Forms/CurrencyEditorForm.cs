using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Name and symbol of a new currency. Closes only when <see cref="AddCurrency"/> accepts them.</summary>
public sealed class CurrencyEditorForm : KryptonForm
{
    public delegate bool AddCurrency(string? name, string? symbol, out string error);

    private readonly AddCurrency _add;
    private readonly KryptonTextBox _txtName = new();
    private readonly KryptonTextBox _txtSymbol = new();
    private readonly Label _lblError = PopupStyle.Caption("");

    public CurrencyEditorForm(AddCurrency add)
    {
        _add = add;
        Text = "إضافة عملة";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        foreach (var box in new[] { _txtName, _txtSymbol })
        {
            AppTheme.StyleTextBox(box);
            box.RightToLeft = RightToLeft.Yes;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0, 0, 0, 12);
            AppTheme.ProtectInputBorders(box);
        }
        _txtName.MaxLength = CurrencyCatalog.MaxNameLength;
        _txtSymbol.MaxLength = CurrencyCatalog.MaxSymbolLength;
        _txtName.CueHint.CueHintText = "مثال: درهم إماراتي";
        _txtSymbol.CueHint.CueHintText = "مثال: د.إ";
        _lblError.ForeColor = AppTheme.Danger;

        var captionH = AppTheme.CaptionHeight(10.5f);
        var inputH = AppTheme.InputHeight();
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(24, 14, 24, 14),
            RightToLeft = RightToLeft.No,
            ColumnCount = 1
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void AddRow(Control control, int height)
        {
            control.Dock = DockStyle.Fill;
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            body.Controls.Add(control, 0, body.RowCount++);
        }

        body.RowCount = 0;
        AddRow(FieldCaption("اسم العملة"), captionH);
        AddRow(_txtName, inputH + 12);
        AddRow(FieldCaption("رمز العملة"), captionH);
        AddRow(_txtSymbol, inputH + 12);
        _lblError.TextAlign = ContentAlignment.MiddleRight;
        AddRow(_lblError, captionH * 2);

        var save = PopupStyle.Button("إضافة", Save, primary: true);
        var cancel = PopupStyle.Button("إلغاء", Close);
        var buttons = PopupStyle.FilterBar([save, cancel], []);
        buttons.Padding = Padding.Empty;
        AddRow(buttons, inputH);
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowCount++;

        var bodyHeight = captionH * 4 + inputH * 3 + 24 + body.Padding.Vertical;
        ClientSize = new Size(440, bodyHeight);
        AppTheme.ClientHost(this).Controls.Add(body);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            // The title bar inside the window takes its room from the body.
            Height += Math.Max(0, bodyHeight - body.Height);
            _txtName.Focus();
        };
    }

    private static Label FieldCaption(string text)
    {
        var label = PopupStyle.Caption(text);
        label.TextAlign = ContentAlignment.MiddleRight;
        label.ForeColor = AppTheme.TextPrimary;
        return label;
    }

    private void Save()
    {
        if (!_add(_txtName.Text, _txtSymbol.Text, out var error))
        {
            _lblError.Text = PopupStyle.Rtl(error);
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}
