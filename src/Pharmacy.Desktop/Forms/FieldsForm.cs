using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>A short right-to-left dialog: notes and labelled fields from top to bottom, then save and cancel.</summary>
public class FieldsForm : KryptonForm
{
    private readonly TableLayoutPanel _body = new()
    {
        Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Color.White, Padding = new Padding(20, 14, 20, 8), RightToLeft = RightToLeft.No, AutoScroll = true
    };
    /// <summary>Above the buttons, so it is seen however far the fields are scrolled.</summary>
    private readonly Label _error = new()
    {
        Dock = DockStyle.Bottom, Visible = false, BackColor = Color.White, ForeColor = AppTheme.Danger, Padding = new Padding(20, 4, 20, 2),
        TextAlign = ContentAlignment.MiddleRight, RightToLeft = RightToLeft.No
    };
    private readonly KryptonButton _save = new();
    private readonly KryptonButton _cancel = new() { Text = "إلغاء" };
    private readonly Panel _footer = new() { Dock = DockStyle.Bottom, Height = 66, BackColor = Color.White, RightToLeft = RightToLeft.No };
    private readonly Action _submit;
    private readonly int _width;

    /// <summary>Text of the last question to the user, or null to save without asking.</summary>
    protected Func<string?>? Confirm { get; init; }
    public string ErrorText => PopupStyle.Plain(_error.Text);

    /// <param name="submit">Saves. An argument or operation error is shown and the dialog stays open with what was typed.</param>
    public FieldsForm(string title, string saveText, Action submit, int width = 560)
    {
        _submit = submit;
        _width = width;
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _save.Text = saveText;
        AppTheme.StylePrimaryButton(_save, 10.5f);
        AppTheme.StyleSecondaryButton(_cancel, 10.5f);
        _save.Size = new Size(Math.Max(150, TextRenderer.MeasureText(saveText, AppTheme.FontBold(10.5f)).Width + 44), 42);
        _cancel.Size = new Size(120, 42);
        _cancel.Location = new Point(20, 10);
        _save.Location = new Point(150, 10);
        _save.Click += (_, _) => Submit(ask: true);
        _cancel.DialogResult = DialogResult.Cancel;
        _footer.Controls.AddRange([_cancel, _save]);
        CancelButton = _cancel;
        AcceptButton = _save;

        var host = AppTheme.ClientHost(this);
        _error.Font = AppTheme.FontBold(10.5f);
        PopupStyle.AutoHeight(_error);
        host.Controls.Add(_body);
        host.Controls.Add(_error);
        host.Controls.Add(_footer);
        ClientSize = new Size(width, 400);
        Load += (_, _) =>
        {
            AppTheme.PolishText(this);
            // Styling widens a button to its text.
            _save.Left = _cancel.Right + 12;
            FitHeight();
        };
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            FitHeight();
            PopupStyle.KeepOnScreen(this);
        };
    }

    public Label AddNote(string text, bool strong = false)
    {
        var label = FinancialTransferForm.Note(new Label { Text = PopupStyle.Rtl(text) }, strong ? AppTheme.TextPrimary : AppTheme.TextMuted, strong ? 11f : 10.5f);
        label.MaximumSize = new Size(_width - 60, 0);
        if (strong)
            label.Font = AppTheme.FontBold(11f);
        Add(label);
        return label;
    }

    /// <returns>The caption, so a field can be hidden together with it.</returns>
    public Label AddField(string caption, Control input)
    {
        var label = AddNote(caption + ":");
        input.AccessibleName = caption;
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(3, 0, 3, 8);
        Add(input);
        return label;
    }

    public KryptonNumericUpDown AddAmount(string caption, long minor)
    {
        var input = new KryptonNumericUpDown { DecimalPlaces = 2, ThousandsSeparator = true, Maximum = 999_999_999m };
        AppTheme.StyleNumeric(input, 11f);
        input.Value = Math.Clamp(Money.ToDecimal(minor), 0, input.Maximum);
        AddField(caption, input);
        return input;
    }

    public KryptonTextBox AddText(string caption, string value = "", bool tall = false)
    {
        var input = new KryptonTextBox { RightToLeft = RightToLeft.Yes, MaxLength = 500 };
        AppTheme.StyleTextBox(input, 10.5f);
        input.Text = value;
        if (tall)
        {
            input.Multiline = true;
            // Enter starts a new line in long notes; everywhere else it saves.
            input.AcceptsReturn = true;
            input.Height = 70;
        }
        AddField(caption, input);
        return input;
    }

    public KryptonComboBox AddChoice(string caption, IEnumerable<string> items, int selected = 0)
    {
        var combo = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        AppTheme.StyleCombo(combo, 10.5f);
        foreach (var item in items)
            combo.Items.Add(item);
        combo.SelectedIndex = combo.Items.Count == 0 ? -1 : Math.Max(0, selected);
        AddField(caption, combo);
        return combo;
    }

    private void Add(Control control)
    {
        _body.RowCount++;
        _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _body.Controls.Add(control, 0, _body.RowCount - 1);
    }

    protected void FitHeight()
    {
        var header = Height - ClientSize.Height;
        var limit = Screen.FromControl(this).WorkingArea.Height - header - 20;
        ClientSize = new Size(_width, Math.Clamp(_body.GetPreferredSize(new Size(_width, 0)).Height + _footer.Height + (_error.Visible ? _error.Height : 0) + 50, 260, Math.Max(260, limit)));
    }

    private void ShowError(string message)
    {
        _error.Text = message.Length == 0 ? "" : PopupStyle.Rtl(message);
        _error.ForeColor = AppTheme.Danger;
        _error.Visible = message.Length > 0;
        if (!IsHandleCreated)
            return;
        // The label takes its real height only once it has its width, so it is placed again after that.
        _error.Parent?.PerformLayout();
        FitHeight();
        _error.Parent?.PerformLayout();
    }

    public bool Submit(bool ask)
    {
        ShowError("");
        if (ask && Confirm?.Invoke() is { } question
            && AppTheme.ShowRtlMessage(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return false;
        try
        {
            _submit();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        {
            ShowError(ex.Message.Split(" (Parameter", 2)[0]);
            return false;
        }
        DialogResult = DialogResult.OK;
        Close();
        return true;
    }
}
