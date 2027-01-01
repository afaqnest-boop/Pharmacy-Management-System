using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Help: a few words about the program and every keyboard shortcut.</summary>
public sealed class ShortcutsForm : KryptonForm
{
    private readonly KryptonDataGridView _grid = new() { Dock = DockStyle.Fill };

    public ShortcutsForm()
    {
        Text = "المساعدة واختصارات لوحة المفاتيح";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        Size = PopupStyle.FormSize(720, 700);
        MinimumSize = new Size(520, 400);

        var intro = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(0, 0, 0, 10),
            Text = "\u200Fامسح الباركود أو ابحث عن الدواء في نقطة البيع. التطبيق يعمل دون إنترنت ويُزامن العمليات عند عودة الاتصال."
        };
        PopupStyle.AutoHeight(intro);

        AppTheme.StyleDataGrid(_grid);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);
        _grid.RowTemplate.Height = 42;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Group", HeaderText = "القسم", FillWeight = 24 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Keys", HeaderText = "الاختصار", FillWeight = 28 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Action", HeaderText = "العمل", FillWeight = 48 });
        foreach (DataGridViewColumn column in _grid.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
        foreach (var (group, keys, action) in AppShortcuts.All)
            _grid.Rows.Add(group, PopupStyle.Ltr(keys), action);

        var close = PopupStyle.Button("إغلاق", Close);
        close.Location = new Point(0, 12);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = close.Height + 16, BackColor = Color.White };
        footer.Controls.Add(close);
        CancelButton = close;

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(20, 16, 20, 12) };
        body.Controls.Add(_grid);
        body.Controls.Add(intro);
        body.Controls.Add(footer);
        AppTheme.ClientHost(this).Controls.Add(body);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            _grid.Focus();
        };
    }

    /// <summary>Set by tests, so that no window waits for a click.</summary>
    [ThreadStatic] public static Action? OpenForTests;

    public static void Open(IWin32Window owner)
    {
        if (OpenForTests is not null)
        {
            OpenForTests();
            return;
        }
        using var form = new ShortcutsForm();
        form.ShowDialog(owner);
    }
}
