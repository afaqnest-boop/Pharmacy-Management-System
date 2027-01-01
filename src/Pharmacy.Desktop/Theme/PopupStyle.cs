using System.Text.RegularExpressions;
using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;

namespace Pharmacy.Desktop.Theme;

/// <summary>Shared look of the pop-up windows that show tables: text direction, filter bar, and column widths.</summary>
public static partial class PopupStyle
{
    // Runs that a right-to-left line would otherwise reorder: date with time, codes, number ranges, signed numbers.
    [GeneratedRegex(@"\d{4}/\d{2}/\d{2}( \d{2}:\d{2})?|[A-Za-z0-9]+(-[A-Za-z0-9]+)+|(?<![\w\-])[+\-]\d[\d.,]*")]
    private static partial Regex LeftToRightRuns();

    /// <summary>Text for a label, each line reading right to left. For drawing only; use <see cref="Plain"/> to print or compare.</summary>
    public static string Rtl(string text) =>
        string.Join("\n", Plain(text).Split('\n').Select(line =>
            "\u202B" + LeftToRightRuns().Replace(line, m => "\u200F" + Ltr(m.Value) + "\u200F") + "\u202C"));

    /// <summary>A code, phone number or date kept in its own left-to-right order.</summary>
    public static string Ltr(string text) => "\u202A" + text + "\u202C";

    /// <summary>The text without direction marks.</summary>
    public static string Plain(string text) =>
        new(text.Where(c => c is not ('\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E'))).ToArray());

    /// <summary>Keeps a top or bottom docked label exactly as tall as its text, wrapped to the current width.</summary>
    public static void AutoHeight(Label label)
    {
        void Fit()
        {
            var width = label.ClientSize.Width - label.Padding.Horizontal;
            if (width <= 0)
                return;
            var text = TextRenderer.MeasureText(label.Text, label.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
            var height = text.Height + label.Padding.Vertical + 6;
            if (label.Height != height)
                label.Height = height;
        }

        label.TextChanged += (_, _) => Fit();
        label.SizeChanged += (_, _) => Fit();
        label.FontChanged += (_, _) => Fit();
        Fit();
    }

    /// <summary>Row details, copying, and dates in reading order for a table in a pop-up window.</summary>
    /// <param name="openOnDoubleClick">False when a double click already opens the record itself.</param>
    public static void PrepareGrid(DataGridView grid, bool openOnDoubleClick)
    {
        GridCopyHelper.Attach(grid, openOnDoubleClick);
        // The stored value stays plain for printing and export.
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Date" || e.Value is not string { Length: > 0 } stamp || stamp[0] == '\u202A')
                return;
            e.Value = Ltr(stamp);
            e.FormattingApplied = true;
        };
    }

    /// <summary>
    /// Widths measured from the loaded rows, so amounts, dates and codes are never cut. The <paramref name="text"/>
    /// columns give way first when the window is narrow; their full value is in the row details. Call before paging.
    /// </summary>
    public static void FitColumns(KryptonDataGridView grid, params string[] text)
    {
        // FitArabicGridColumns leaves this much more room per column than the cell padding needs.
        const int spare = 4;
        AppTheme.FitArabicGridColumns(grid, maxColWidth: 280);
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (!column.Visible)
                continue;
            var needed = column.MinimumWidth - spare;
            var isText = text.Contains(column.Name);
            // A text column may shorten its values, never its own title.
            column.MinimumWidth = isText ? Math.Min(needed, Math.Max(110, HeaderWidth(grid, column))) : needed;
            // Room left over goes to the text columns, which are the ones that can be cut.
            if (text.Length > 0)
                column.FillWeight = isText ? needed : Math.Max(1, needed / 20f);
        }
    }

    private static int HeaderWidth(KryptonDataGridView grid, DataGridViewColumn column)
    {
        var font = grid.ColumnHeadersDefaultCellStyle.Font ?? grid.StateCommon.HeaderColumn.Content.Font ?? AppTheme.FontBold(10.5f);
        return TextRenderer.MeasureText(column.HeaderText, font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 36;
    }

    /// <summary>Width at which nothing in the table is cut, text columns included. Call after <see cref="FitColumns"/>.</summary>
    public static int FullWidth(KryptonDataGridView grid) =>
        grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => Math.Max(c.MinimumWidth, (int)Math.Ceiling(c.FillWeight))) + 4;

    /// <summary>With room for everything, each text column keeps its whole width; sharing by weight alone still cuts the longer one.</summary>
    public static void KeepFullText(KryptonDataGridView grid, int available)
    {
        if (FullWidth(grid) > available)
            return;
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (column.Visible)
                column.MinimumWidth = Math.Max(column.MinimumWidth, (int)Math.Ceiling(column.FillWeight));
        }
    }

    /// <summary>Makes a window wider, around its own centre, as far as the screen allows.</summary>
    public static void Widen(Form form, int by)
    {
        var area = Screen.FromControl(form).WorkingArea;
        var grow = Math.Min(by, area.Width - 20 - form.Width);
        if (grow <= 0 || form.WindowState != FormWindowState.Normal)
            return;
        var onScreen = area.IntersectsWith(form.Bounds);
        form.Width += grow;
        if (onScreen)
            form.Left = Math.Clamp(form.Left - grow / 2, area.Left + 10, Math.Max(area.Left + 10, area.Right - 10 - form.Width));
    }

    /// <summary>Opening size, reduced to fit a small screen.</summary>
    public static Size FormSize(int width, int height)
    {
        var area = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(width, height);
        return new Size(Math.Min(width, area.Width - 20), Math.Min(height, area.Height - 20));
    }

    /// <summary>Shrinks and moves an open window so that all of it, its buttons included, is above the taskbar.</summary>
    public static void KeepOnScreen(Form form)
    {
        var area = Screen.FromControl(form).WorkingArea;
        var size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
        form.Bounds = new Rectangle(
            Math.Clamp(form.Left, area.Left, area.Right - size.Width),
            Math.Clamp(form.Top, area.Top, area.Bottom - size.Height),
            size.Width, size.Height);
    }

    public static KryptonButton Button(string text, Action click, bool primary = false)
    {
        var button = new KryptonButton { Text = text };
        if (primary)
            AppTheme.StylePrimaryButton(button, 10.5f);
        else
            AppTheme.StyleToolbarButton(button);

        void FitLabel()
        {
            button.MinimumSize = Size.Empty;
            foreach (var content in new[] { button.StateCommon.Content, button.StateNormal.Content, button.StateTracking.Content, button.StatePressed.Content, button.StateDisabled.Content, button.OverrideDefault.Content })
            {
                content.Padding = new Padding(2);
                content.ShortText.TextH = PaletteRelativeAlign.Center;
            }
        }

        FitLabel();
        button.HandleCreated += (_, _) => FitLabel();
        button.Click += (_, _) => click();
        return button;
    }

    public static KryptonButton PrintButton(string text, Action click) => Button(text, click).AsPrint();

    public static WesternDateField DateField(DateTime value) => new() { Value = value };

    public static Label Caption(string text) => new()
    {
        Text = "\u200F" + text,
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextMuted,
        BackColor = Color.White,
        TextAlign = ContentAlignment.MiddleCenter,
        RightToLeft = RightToLeft.No
    };

    /// <summary>
    /// One row of filters: <paramref name="start"/> from the right edge in reading order, and
    /// <paramref name="end"/> from the left edge, leftmost first.
    /// </summary>
    public static TableLayoutPanel FilterBar(Control[] start, Control[] end)
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = AppTheme.InputHeight() + 16,
            Padding = new Padding(8, 8, 8, 8),
            BackColor = Color.White,
            RowCount = 1,
            ColumnCount = 0,
            // Left to right on purpose: Krypton clips the last letter of button text in a mirrored table.
            RightToLeft = RightToLeft.No
        };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        void Add(Control control, Padding margin)
        {
            control.Dock = DockStyle.Fill;
            control.Margin = margin;
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, WidthOf(control) + margin.Horizontal));
            bar.Controls.Add(control, bar.ColumnCount++, 0);
        }

        foreach (var control in end)
            Add(control, new Padding(0, 0, 8, 0));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnCount++;
        foreach (var control in start.Reverse())
            Add(control, new Padding(8, 0, 0, 0));
        return bar;
    }

    private static int WidthOf(Control control) => control switch
    {
        WesternEntryField field => field.RequiredWidth,
        KryptonButton button => TextRenderer.MeasureText(button.Text, AppTheme.FontBold(10.5f)).Width + 44,
        _ => TextRenderer.MeasureText(control.Text, control.Font).Width + 8
    };
}
