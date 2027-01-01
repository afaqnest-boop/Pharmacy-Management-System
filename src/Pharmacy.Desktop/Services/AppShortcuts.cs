using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Services;

public enum ShortcutKind { New, Save, Print, Export, Details, Edit, NextPage, PreviousPage }

public enum ShortcutResult
{
    /// <summary>The screen has no such button.</summary>
    Missing,
    /// <summary>The button is there but cannot be pressed now.</summary>
    Disabled,
    Done
}

/// <summary>
/// The keyboard shortcuts of the whole program. A shortcut presses the button the user would have clicked, so permissions,
/// checks and confirmations stay those of the button. Deleting, cancelling, closing the day and returns have no shortcut.
/// </summary>
public static partial class AppShortcuts
{
    /// <summary>What the help window lists, and the only text describing the keys.</summary>
    public static readonly (string Group, string Keys, string Action)[] All =
    [
        ("عام", "F1", "عرض هذه القائمة"),
        ("عام", "Ctrl+K", "البحث الشامل في كل السجلات"),
        ("عام", "Ctrl+F", "الانتقال إلى خانة البحث في الشاشة"),
        ("عام", "Ctrl+N", "إضافة جديد: عميل، مورد، دواء، حساب…"),
        ("عام", "Ctrl+S", "حفظ"),
        ("عام", "Ctrl+P", "طباعة"),
        ("عام", "Ctrl+E", "تصدير الجدول إلى ملف"),
        ("عام", "F5", "تحديث البيانات"),
        ("عام", "Ctrl+B", "إظهار القائمة الجانبية أو إخفاؤها"),
        ("عام", "Esc", "إغلاق النافذة أو إلغاؤها"),
        ("الجداول", "Ctrl+↓", "الانتقال من البحث إلى الجدول"),
        ("الجداول", "↑ ↓", "التنقل بين الصفوف"),
        ("الجداول", "Enter", "فتح تفاصيل الصف"),
        ("الجداول", "F2", "تعديل الصف المحدد"),
        ("الجداول", "Ctrl+PageDown", "الصفحة التالية"),
        ("الجداول", "Ctrl+PageUp", "الصفحة السابقة"),
        ("الجداول", "Ctrl+C", "نسخ الخلية، أو رقم الفاتورة في سجل المبيعات"),
        ("الجداول", "Ctrl+Shift+C", "نسخ الصف كاملاً"),
        ("التنقل", "Ctrl+Tab", "التبويب التالي داخل الشاشة"),
        ("التنقل", "Ctrl+Shift+Tab", "التبويب السابق"),
        .. Screens.Select(s => ("التنقل", $"Alt+{s.Digit}", AppNavKeys.All.Single(n => n.Key == s.Key).Title)),
        ("نقطة البيع", "F2", "خانة الباركود"),
        ("نقطة البيع", "F4", "الكمية"),
        ("نقطة البيع", "F6", "الخصم"),
        ("نقطة البيع", "F9", "حفظ الفاتورة"),
        ("نقطة البيع", "Delete", "حذف السطر المحدد من السلة")
    ];

    /// <summary>The digits of the top row. Alt with the number pad types characters in Windows.</summary>
    public static IReadOnlyList<(char Digit, string Key)> Screens =>
    [
        ('1', AppNavKeys.Dashboard), ('2', AppNavKeys.Pos), ('3', AppNavKeys.SalesLog), ('4', AppNavKeys.Inventory), ('5', AppNavKeys.Purchases),
        ('6', AppNavKeys.Customers), ('7', AppNavKeys.Suppliers), ('8', AppNavKeys.Cashbox), ('9', AppNavKeys.Reports), ('0', AppNavKeys.Accounting)
    ];

    public static string? ScreenFor(Keys keyData) =>
        (keyData & Keys.Modifiers) == Keys.Alt && (keyData & Keys.KeyCode) is >= Keys.D0 and <= Keys.D9 and var digit
            ? Screens.Single(s => s.Digit == (char)('0' + (digit - Keys.D0))).Key
            : null;

    private static readonly ConditionalWeakTable<Control, object> SearchFields = [];
    private static readonly ConditionalWeakTable<KryptonButton, object> SaveButtons = [];

    /// <summary>Ctrl+F goes to this field while it is on screen.</summary>
    public static void MarkSearch(Control field) => SearchFields.AddOrUpdate(field, field);

    /// <summary>For a window whose Enter key does not save: Ctrl+S presses this button.</summary>
    public static void MarkSave(KryptonButton button) => SaveButtons.AddOrUpdate(button, button);

    // Matched on the caption, so a new screen gets its shortcuts from the usual words.
    [GeneratedRegex(@"^\+ |^إضافة \S|\sجديدة?$")] private static partial Regex NewText();
    [GeneratedRegex("للفاتورة$")] private static partial Regex NotNewText();
    [GeneratedRegex("^حفظ(?! السطر)")] private static partial Regex SaveText();
    [GeneratedRegex("^(إعادة )?طباعة|وطباعة$")] private static partial Regex PrintText();
    [GeneratedRegex("^تصدير")] private static partial Regex ExportText();
    [GeneratedRegex("^(عرض )?(ال)?تفاصيل|^فتح السجل$")] private static partial Regex DetailsText();
    [GeneratedRegex("^تعديل")] private static partial Regex EditText();
    [GeneratedRegex("^التالية?$")] private static partial Regex NextText();
    [GeneratedRegex("^السابقة?$")] private static partial Regex PreviousText();

    /// <summary>Printing one document goes before printing the list it is selected in.</summary>
    [GeneratedRegex("السند|سند|الفاتورة|^إعادة")] private static partial Regex OneDocumentText();

    private static bool Matches(KryptonButton button, ShortcutKind kind)
    {
        var text = PopupStyle.Plain(button.Text).Trim();
        return kind switch
        {
            ShortcutKind.New => NewText().IsMatch(text) && !NotNewText().IsMatch(text),
            ShortcutKind.Save => SaveText().IsMatch(text),
            ShortcutKind.Print => PrintText().IsMatch(text),
            ShortcutKind.Export => ExportText().IsMatch(text),
            ShortcutKind.Details => DetailsText().IsMatch(text),
            ShortcutKind.Edit => EditText().IsMatch(text),
            ShortcutKind.NextPage => NextText().IsMatch(text),
            _ => PreviousText().IsMatch(text)
        };
    }

    /// <summary>The button nearest to where the user is: same table first, then its card, then the whole screen.</summary>
    public static KryptonButton? Find(Control root, ShortcutKind kind)
    {
        KryptonButton? disabled = null;
        foreach (var scope in Scopes(root))
        {
            var found = VisibleIn(scope).OfType<KryptonButton>().Where(b => Matches(b, kind))
                .OrderByDescending(b => b.Enabled)
                .ThenByDescending(b => kind == ShortcutKind.Print && OneDocumentText().IsMatch(b.Text))
                .ThenBy(b => b.PointToScreen(Point.Empty).Y)
                .ThenByDescending(b => b.PointToScreen(Point.Empty).X)
                .FirstOrDefault();
            if (found is { Enabled: true })
                return found;
            disabled ??= found;
        }
        return disabled;
    }

    public static ShortcutResult Press(Control root, ShortcutKind kind) => Press(Find(root, kind), takeFocus: kind == ShortcutKind.Save);

    /// <param name="takeFocus">Leaving the field first stores what was typed in it, as a mouse click does.</param>
    private static ShortcutResult Press(KryptonButton? button, bool takeFocus)
    {
        if (button is null)
            return ShortcutResult.Missing;
        if (!button.Enabled)
            return ShortcutResult.Disabled;
        if (takeFocus)
        {
            var before = Deepest(button.FindForm());
            button.Focus();
            // The value just stored may have disabled the button.
            if (!button.Enabled)
                return ShortcutResult.Disabled;
            button.PerformClick();
            if (button.Focused && before is { IsDisposed: false, Visible: true })
                before.Focus();
            return ShortcutResult.Done;
        }
        button.PerformClick();
        return ShortcutResult.Done;
    }

    /// <summary>The keys shared by the screens and the windows. Returns null when the key is not one of them.</summary>
    public static ShortcutResult? Handle(Control root, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.N: return Press(root, ShortcutKind.New);
            case Keys.Control | Keys.P: return Press(root, ShortcutKind.Print);
            case Keys.Control | Keys.E: return Press(root, ShortcutKind.Export);
            case Keys.Control | Keys.F: return FocusSearch(root);
            case Keys.Control | Keys.PageDown: return TurnPage(root, ShortcutKind.NextPage);
            case Keys.Control | Keys.PageUp: return TurnPage(root, ShortcutKind.PreviousPage);
            case Keys.Control | Keys.Tab: return TurnTab(root, 1);
            case Keys.Control | Keys.Shift | Keys.Tab: return TurnTab(root, -1);
            // Inside a table the key already goes to the last row.
            case Keys.Control | Keys.Down when Deepest(root.FindForm()) is not DataGridView: return FocusTable(root);
            default: return null;
        }
    }

    /// <summary>Enter and F2 on the selected row. Null leaves the key to the table, for example where a cell can be edited.</summary>
    public static ShortcutResult? HandleRow(Control root, Keys keyData)
    {
        if (keyData is not (Keys.Enter or Keys.F2) || Deepest(root.FindForm()) is not DataGridView { ReadOnly: true, CurrentRow: not null } grid || !root.Contains(grid))
            return null;
        return Press(root, keyData == Keys.Enter ? ShortcutKind.Details : ShortcutKind.Edit) is var result and not ShortcutResult.Missing ? result : null;
    }

    /// <summary>Ctrl+S in a window does what Enter does there. Where Enter was kept away on purpose it does nothing, unless a button is marked.</summary>
    public static ShortcutResult SaveWindow(Form form)
    {
        var marked = VisibleIn(form).OfType<KryptonButton>().FirstOrDefault(b => SaveButtons.TryGetValue(b, out _));
        return Press(marked ?? (form.AcceptButton != form.CancelButton ? form.AcceptButton as KryptonButton : null), takeFocus: true);
    }

    private static ShortcutResult FocusSearch(Control root)
    {
        var field = Scopes(root).SelectMany(VisibleIn).FirstOrDefault(c => c.Enabled && SearchFields.TryGetValue(c, out _));
        if (field is null)
            return ShortcutResult.Missing;
        field.Focus();
        (field as KryptonTextBox)?.SelectAll();
        return ShortcutResult.Done;
    }

    private static ShortcutResult FocusTable(Control root)
    {
        var grid = Scopes(root).Select(scope => VisibleIn(scope).OfType<DataGridView>().Where(g => g.Enabled && g.Rows.Count > 0)
            .OrderBy(g => g.PointToScreen(Point.Empty).Y).FirstOrDefault()).FirstOrDefault(g => g is not null);
        if (grid is null)
            return ShortcutResult.Missing;
        grid.Focus();
        SelectFirstRow(grid);
        return ShortcutResult.Done;
    }

    private static ShortcutResult TurnPage(Control root, ShortcutKind kind)
    {
        var grid = Deepest(root.FindForm()) as DataGridView;
        var result = Press(root, kind);
        // The table is filled again without a current row, which would leave the arrow keys with nowhere to start.
        if (result == ShortcutResult.Done && grid is { IsDisposed: false })
            SelectFirstRow(grid);
        return result;
    }

    private static ShortcutResult TurnTab(Control root, int step)
    {
        var tabs = Scopes(root).SelectMany(VisibleIn).OfType<PharmacyTabHost>().FirstOrDefault();
        if (tabs is null || tabs.PageCount < 2)
            return ShortcutResult.Missing;
        tabs.SelectPage((tabs.SelectedPage + step + tabs.PageCount) % tabs.PageCount);
        return ShortcutResult.Done;
    }

    private static void SelectFirstRow(DataGridView grid)
    {
        if (grid.CurrentCell is not null || grid.Rows.Count == 0)
            return;
        if (grid.Columns.GetFirstColumn(DataGridViewElementStates.Visible) is { } column)
            grid.CurrentCell = grid.Rows[0].Cells[column.Index];
    }

    private static IEnumerable<Control> Scopes(Control root)
    {
        var start = Deepest(root.FindForm());
        if (start is null || !start.Visible || !root.Contains(start))
            start = root;
        for (var scope = start; scope is not null; scope = scope.Parent)
        {
            yield return scope;
            if (scope == root)
                yield break;
        }
    }

    private static Control? Deepest(Form? form)
    {
        Control? active = form?.ActiveControl;
        while (active is ContainerControl { ActiveControl: { } inner })
            active = inner;
        return active;
    }

    private static IEnumerable<Control> VisibleIn(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (!child.Visible)
                continue;
            yield return child;
            foreach (var inner in VisibleIn(child))
                yield return inner;
        }
    }

    /// <summary>Gives the shortcuts to every window of the program without each one asking for them. The main window handles its own.</summary>
    public sealed class WindowFilter : IMessageFilter
    {
        private const int KeyDown = 0x100;
        private const long Repeated = 1L << 30;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != KeyDown || Control.FromChildHandle(m.HWnd)?.FindForm() is not { } form)
                return false;
            return HandleWindow(form, (Keys)(int)m.WParam | Control.ModifierKeys, (m.LParam.ToInt64() & Repeated) != 0);
        }
    }

    /// <summary>True when the key was used.</summary>
    public static bool HandleWindow(Form form, Keys keyData, bool repeated = false)
    {
        // Message boxes come from other assemblies: Ctrl+S must never answer a question.
        if (form.GetType().Assembly != typeof(AppShortcuts).Assembly || form is MainForm or LoginForm or GlobalSearchForm)
            return false;
        if (keyData == Keys.F1)
        {
            if (!repeated && form is not ShortcutsForm)
                ShortcutsForm.Open(form);
            return true;
        }
        if (repeated && IsOnce(keyData))
            return true;
        var result = keyData == (Keys.Control | Keys.S) ? SaveWindow(form) : Handle(form, keyData);
        return result is ShortcutResult.Done or ShortcutResult.Disabled;
    }

    /// <summary>Holding the key down must not save, print or open twice.</summary>
    public static bool IsOnce(Keys keyData) =>
        keyData is (Keys.Control | Keys.S) or (Keys.Control | Keys.P) or (Keys.Control | Keys.N) or (Keys.Control | Keys.E) or Keys.F1 or Keys.F5;
}
