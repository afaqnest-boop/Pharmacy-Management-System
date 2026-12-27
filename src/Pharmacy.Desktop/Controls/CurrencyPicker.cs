using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Currency list with add and delete. Changes stay in this control until the screen that hosts it saves its settings.
/// </summary>
public sealed class CurrencyPicker : TableLayoutPanel
{
    private readonly KryptonComboBox _combo = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly KryptonButton _btnAdd;
    private readonly KryptonButton _btnDelete;
    private IReadOnlyList<CurrencyOption> _all = [];
    private string _savedSymbol = Money.DefaultSymbol;

    /// <param name="canManage">Only the administrator adds and deletes currencies; others just pick one.</param>
    public CurrencyPicker(bool canManage)
    {
        // Left to right on purpose: Krypton clips the last letter of button text in a mirrored table.
        RightToLeft = RightToLeft.No;
        BackColor = Color.White;
        RowCount = 1;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Height = AppTheme.InputHeight();

        AppTheme.StyleCombo(_combo);
        _combo.RightToLeft = RightToLeft.Yes;
        _combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        _combo.AccessibleName = "العملة";
        _combo.SelectedIndexChanged += (_, _) => UpdateButtons();

        _btnAdd = PopupStyle.Button("إضافة", OpenAddDialog);
        _btnAdd.AccessibleName = "إضافة عملة جديدة";
        _btnDelete = PopupStyle.Button("حذف", DeleteSelected);
        _btnDelete.AccessibleName = "حذف العملة المختارة";
        if (canManage)
        {
            AddColumn(_btnDelete, new ColumnStyle(SizeType.Absolute, 78), new Padding(0, 0, 8, 0));
            AddColumn(_btnAdd, new ColumnStyle(SizeType.Absolute, 88), new Padding(0, 0, 8, 0));
        }
        AddColumn(_combo, new ColumnStyle(SizeType.Percent, 100), Padding.Empty);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<CurrencyOption> CustomCurrencies { get; private set; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedSymbol => _combo.SelectedIndex >= 0 ? _all[_combo.SelectedIndex].Symbol : _savedSymbol;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> SymbolsForTests => _all.Select(c => c.Symbol).ToList();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanDeleteForTests => _btnDelete.Enabled;

    /// <summary>Shows the saved list and marks the active currency, which cannot be deleted.</summary>
    public void Load(IReadOnlyList<CurrencyOption> customs, string? activeSymbol)
    {
        _savedSymbol = string.IsNullOrWhiteSpace(activeSymbol) ? Money.DefaultSymbol : activeSymbol;
        CustomCurrencies = customs;
        Fill(_savedSymbol);
    }

    public void SelectSymbol(string symbol)
    {
        for (var i = 0; i < _all.Count; i++)
        {
            if (CurrencyCatalog.Same(_all[i].Symbol, symbol))
                _combo.SelectedIndex = i;
        }
    }

    /// <summary>Adds a currency and selects it.</summary>
    public bool TryAdd(string? name, string? symbol, out string error)
    {
        // The saved currency may be an old typed symbol that is in the list but not in CustomCurrencies.
        var known = _all.Where(c => !CurrencyCatalog.IsDefault(c.Symbol));
        if (!CurrencyCatalog.TryCreate(known, name, symbol, out var added, out error))
            return false;
        CustomCurrencies = [.. CustomCurrencies, added];
        Fill(added.Symbol);
        return true;
    }

    /// <summary>Deletes the selected custom currency and goes back to the saved one.</summary>
    public bool TryDeleteSelected(out string error)
    {
        if (!CurrencyCatalog.TryRemove(CustomCurrencies, SelectedSymbol, _savedSymbol, out var remaining, out error))
            return false;
        CustomCurrencies = remaining;
        Fill(_savedSymbol);
        return true;
    }

    private void Fill(string selected)
    {
        _all = CurrencyCatalog.All(CustomCurrencies, _savedSymbol);
        _combo.Items.Clear();
        foreach (var currency in _all)
            _combo.Items.Add(currency.Name == currency.Symbol ? currency.Symbol : currency.ToString());
        SelectSymbol(selected);
        UpdateButtons();
    }

    private void UpdateButtons() => _btnDelete.Enabled =
        !CurrencyCatalog.IsDefault(SelectedSymbol) && !CurrencyCatalog.Same(SelectedSymbol, _savedSymbol);

    private void OpenAddDialog()
    {
        using var dialog = new CurrencyEditorForm(TryAdd);
        dialog.ShowDialog(FindForm());
    }

    private void DeleteSelected()
    {
        if (!TryDeleteSelected(out var error))
            KryptonMessageBox.Show(this, error, "حذف العملة", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Warning);
    }

    private void AddColumn(Control control, ColumnStyle style, Padding margin)
    {
        control.Dock = DockStyle.Fill;
        control.Margin = margin;
        ColumnStyles.Add(style);
        Controls.Add(control, ColumnCount++, 0);
    }
}
