using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Krypton.Toolkit;

namespace Pharmacy.Desktop.Theme;

/// <summary>
/// The open list of every combo box: text from the right edge, scrollbar on the left, and wide enough for its longest
/// item. Krypton measures right-to-left items too narrow and cuts their last letter, so the items are drawn here.
/// </summary>
public static class ArabicDropDown
{
    private const int TextPadding = 12;
    private const int VisibleItems = 8;

    private static readonly ConditionalWeakTable<KryptonComboBox, object> Attached = [];

    public static void Attach(KryptonComboBox combo)
    {
        combo.RightToLeft = RightToLeft.Yes;
        // Krypton does not mirror the closed box, so Far is what puts the text on the right edge.
        combo.StateCommon.ComboBox.Content.TextH = PaletteRelativeAlign.Far;
        if (!Attached.TryAdd(combo, combo))
            return;

        // Changing the height rebuilds the native window, which crashes while the list is opening; so it is set once here.
        // Windows shortens the list by itself when there are fewer items.
        combo.DropDownHeight = Math.Max(VisibleItems, combo.MaxDropDownItems) * (AppTheme.GlyphHeight(ItemFont(combo)) + 14) + 2;
        combo.DropDown += (_, _) => FitList(combo);
        var painter = new Painter(combo);
        if (combo.ComboBox.IsHandleCreated)
            painter.AssignHandle(combo.ComboBox.Handle);
        combo.ComboBox.HandleCreated += (_, _) => painter.AssignHandle(combo.ComboBox.Handle);
        combo.ComboBox.HandleDestroyed += (_, _) => painter.ReleaseHandle();
        // An editable box shows the end of a long name; go back to its start once nobody is typing.
        combo.Leave += (_, _) =>
        {
            if (combo.DropDownStyle == ComboBoxStyle.DropDown)
                combo.Select(0, 0);
        };
    }

    /// <summary>Width the open list needs so that no item is cut.</summary>
    public static int ListWidth(KryptonComboBox combo)
    {
        var font = ItemFont(combo);
        var text = combo.Items.Cast<object>().Select(item => TextRenderer.MeasureText(combo.GetItemText(item), font).Width).DefaultIfEmpty(0).Max();
        var bar = combo.Items.Count > Rows(combo) ? SystemInformation.VerticalScrollBarWidth : 0;
        return text + TextPadding * 2 + bar + 4;
    }

    private static int Rows(KryptonComboBox combo) =>
        Math.Clamp(combo.Items.Count, 1, Math.Max(VisibleItems, combo.MaxDropDownItems));

    private static void FitList(KryptonComboBox combo)
    {
        var screen = Screen.FromControl(combo).WorkingArea.Width;
        combo.DropDownWidth = Math.Max(combo.Width, Math.Min(ListWidth(combo), screen * 6 / 10));
    }

    /// <summary>The same for lists opened inside the cells of a grid.</summary>
    public static void AttachGrid(DataGridView grid) => grid.EditingControlShowing += (_, e) =>
    {
        if (e.Control is not ComboBox combo)
            return;
        combo.RightToLeft = RightToLeft.Yes;
        combo.DropDown -= FitCellList;
        combo.DropDown += FitCellList;
    };

    private static void FitCellList(object? sender, EventArgs e)
    {
        if (sender is not ComboBox combo)
            return;
        var text = combo.Items.Cast<object>().Select(item => TextRenderer.MeasureText(combo.GetItemText(item), combo.Font).Width).DefaultIfEmpty(0).Max();
        var bar = combo.Items.Count > combo.MaxDropDownItems ? SystemInformation.VerticalScrollBarWidth : 0;
        combo.DropDownWidth = Math.Max(combo.Width, text + TextPadding + bar);
    }

    private static Font ItemFont(KryptonComboBox combo) =>
        combo.StateCommon.Item.Content.ShortText.Font ?? AppTheme.FontRegular(10.5f);

    /// <summary>Background and text reach the screen in one step, so a row never shows empty for a moment.</summary>
    private static void PaintText(Graphics target, Rectangle bounds, Rectangle textArea, string? text, Font font, Color back, Color fore)
    {
        using var buffer = BufferedGraphicsManager.Current.Allocate(target, bounds);
        buffer.Graphics.Clear(back);
        TextRenderer.DrawText(buffer.Graphics, text, font, textArea, fore,
            TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
            | TextFormatFlags.PreserveGraphicsTranslateTransform);
        buffer.Render(target);
    }

    /// <summary>
    /// Paints the rows of the list instead of Krypton, and the text of the closed box over it: Krypton cuts a long one in
    /// the middle of a letter, this shows it from its start with an ellipsis.
    /// </summary>
    private sealed class Painter(KryptonComboBox combo) : NativeWindow
    {
        private const int WmPaint = 0x000F;
        private const int WmPrintClient = 0x0318;
        private const int WmReflectDrawItem = 0x2000 + 0x002B;
        private const int SelectedState = 0x0001;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmReflectDrawItem && DrawRow(m.LParam))
            {
                m.Result = 1;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg is not (WmPaint or WmPrintClient) || combo.DropDownStyle != ComboBoxStyle.DropDownList || combo.IsDisposed)
                return;
            using var g = m.Msg == WmPrintClient && m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle);
            Paint(g);
        }

        private bool DrawRow(IntPtr data)
        {
            var row = Marshal.PtrToStructure<DrawItemData>(data);
            var bounds = Rectangle.FromLTRB(row.Left, row.Top, row.Right, row.Bottom);
            if (row.Index < 0 || row.Index >= combo.Items.Count || bounds.Width <= 0 || bounds.Height <= 0)
                return false;
            using var g = Graphics.FromHdc(row.Hdc);
            PaintText(g, bounds, new Rectangle(bounds.X + TextPadding / 2, bounds.Y, bounds.Width - TextPadding, bounds.Height),
                combo.GetItemText(combo.Items[row.Index]), ItemFont(combo),
                (row.State & SelectedState) != 0 ? AppTheme.PrimaryLight : Color.White, AppTheme.TextPrimary);
            return true;
        }

        private void Paint(Graphics g)
        {
            var state = combo.Enabled ? PaletteState.Normal : PaletteState.Disabled;
            var box = combo.Enabled ? combo.StateNormal.ComboBox : combo.StateDisabled.ComboBox;
            var area = combo.ComboBox.ClientRectangle;
            var arrow = SystemInformation.VerticalScrollBarWidth + 2;
            area = new Rectangle(area.X + arrow, area.Y + 2, area.Width - arrow - 2, area.Height - 4);
            if (area.Width <= TextPadding || area.Height <= 0)
                return;
            PaintText(g, area, area with { Width = area.Width - TextPadding / 2 }, combo.Text, box.Content.GetContentShortTextFont(state) ?? combo.Font,
                box.Back.GetBackColor1(state), box.Content.GetContentShortTextColor1(state));
        }
    }

    /// <summary>The Win32 DRAWITEMSTRUCT.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DrawItemData
    {
        public int ControlType, ControlId, Index, Action, State;
        public IntPtr Window, Hdc;
        public int Left, Top, Right, Bottom;
        public IntPtr ItemData;
    }
}
