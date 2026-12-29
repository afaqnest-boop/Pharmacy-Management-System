using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Shared look and typing of the date and time fields: Western digits whatever the Windows culture, text that is never
/// cut, and a small button area on the left. Typing replaces the whole value; clicking one part first (the day, the
/// minutes) replaces from that part on and keeps the rest.
/// </summary>
public abstract class WesternEntryField : Control
{
    protected const int ButtonWidth = 32;
    private const int TextInset = 12;
    private const int WholeValue = -1;

    private string? _edit;
    private int _part = WholeValue;

    public event EventHandler? ValueChanged;

    protected WesternEntryField()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.IBeam;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Font = AppTheme.FontRegular(10.5f);
        Size = new Size(RequiredWidth, AppTheme.InputHeight());
    }

    public abstract string DisplayText { get; }
    protected abstract string WidestText { get; }
    protected abstract char Separator { get; }

    /// <summary>The clicked part, or null while the whole value is selected.</summary>
    protected int? Part => _part == WholeValue ? null : _part;

    /// <summary>One typed character added to a partial entry, or null when it could no longer become a real value.</summary>
    protected abstract string? Append(string current, char ch);

    /// <summary>Stores the typed text; false when it is not a complete, real value.</summary>
    protected abstract bool TryStore(string text);
    protected abstract void Step(int direction);
    protected abstract void DrawButton(Graphics g);
    protected abstract void PressButton(Point location);

    protected void OnValueStored()
    {
        Text = DisplayText;
        Invalidate();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Width that fits the widest text, both insets, and the button.</summary>
    public int RequiredWidth
    {
        get
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            using var format = CreateFormat();
            var text = g.MeasureString(WidestText, Font, PointF.Empty, format).Width;
            return (int)Math.Ceiling(text) + ButtonWidth + TextInset * 2 + 4;
        }
    }

    /// <summary>Area the text is drawn in (right of the button).</summary>
    public Rectangle TextBounds => new(ButtonWidth, 0, Math.Max(0, Width - ButtonWidth - TextInset), Height);

    public bool IsEditing => _edit is not null;

    /// <summary>Applies the typed text if it is valid; otherwise keeps the previous value.</summary>
    public bool CommitEdit()
    {
        var text = _edit;
        _edit = null;
        Invalidate();
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (_part != WholeValue)
        {
            // What was not typed over stays as it was.
            var typed = text.Split(Separator);
            var parts = DisplayText.Split(Separator);
            for (var i = 0; i < parts.Length && i < typed.Length; i++)
                if (typed[i].Length > 0)
                    parts[i] = typed[i];
            text = string.Join(Separator, parts);
        }
        return TryStore(text);
    }

    /// <summary>Selects one part (0 is the first one read from the left), as clicking it does.</summary>
    public void SelectPart(int part)
    {
        CommitEdit();
        _part = Math.Clamp(part, 0, DisplayText.Count(c => c == Separator));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(Parent?.BackColor ?? Color.White);

        var bounds = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var path = Rounded(bounds, 8))
        {
            using var back = new SolidBrush(Enabled ? Color.White : Color.FromArgb(241, 245, 249));
            g.FillPath(back, path);
            using var pen = new Pen(Focused ? AppTheme.Primary : AppTheme.InputBorder, 2f);
            g.DrawPath(pen, path);
        }

        var shown = _edit ?? DisplayText;
        using (var format = CreateFormat())
        {
            var textRect = TextBounds;
            if (Focused && _edit is null)
            {
                using var sel = new SolidBrush(AppTheme.PrimaryLight);
                var area = SelectedArea(g, format);
                g.FillRectangle(sel, area.X, 8, area.Width, Height - 16);
            }
            using var brush = new SolidBrush(Enabled ? AppTheme.TextPrimary : AppTheme.TextMuted);
            if (shown.Length > 0)
                g.DrawString(shown, Font, brush, textRect, format);
            if (Focused && _edit is not null)
            {
                using var caret = new Pen(AppTheme.TextPrimary, 1f);
                var x = textRect.Right + 1;
                g.DrawLine(caret, x, textRect.Y + 10, x, textRect.Bottom - 11);
            }
        }

        DrawButton(g);
        using var line = new Pen(AppTheme.BorderColor);
        g.DrawLine(line, ButtonWidth, 8, ButtonWidth, Height - 9);
    }

    protected void DrawChevron(Graphics g, int centerY, bool up)
    {
        const int cx = ButtonWidth / 2 + 2;
        var (side, tip) = up ? (centerY + 2, centerY - 3) : (centerY - 2, centerY + 3);
        using var arrow = new Pen(Enabled ? AppTheme.TextMuted : AppTheme.InputBorder, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(arrow, [new Point(cx - 5, side), new Point(cx, tip), new Point(cx + 5, side)]);
    }

    private RectangleF SelectedArea(Graphics g, StringFormat format)
    {
        var areas = PartAreas(g, format);
        return _part == WholeValue
            ? RectangleF.FromLTRB(areas[0].Left - 2, 0, areas[^1].Right + 2, Height)
            : RectangleF.Inflate(areas[Math.Min(_part, areas.Length - 1)], 2, 0);
    }

    private RectangleF[] PartAreas(Graphics g, StringFormat format)
    {
        var ranges = new List<CharacterRange>();
        var start = 0;
        foreach (var part in DisplayText.Split(Separator))
        {
            ranges.Add(new CharacterRange(start, part.Length));
            start += part.Length + 1;
        }
        format.SetMeasurableCharacterRanges([.. ranges]);
        var regions = g.MeasureCharacterRanges(DisplayText, Font, TextBounds, format);
        var areas = regions.Select(r => r.GetBounds(g)).ToArray();
        foreach (var region in regions)
            region.Dispose();
        return areas;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left)
            return;
        CommitEdit();
        if (e.X <= ButtonWidth)
        {
            PressButton(e.Location);
            return;
        }
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        using var format = CreateFormat();
        var areas = PartAreas(g, format);
        // The separator belongs to the part before it. Beside the text the whole value is selected.
        var part = e.X < areas[0].Left - 6 || e.X > areas[^1].Right + 6 ? WholeValue : Array.FindLastIndex(areas, a => e.X >= a.Left - 1);
        _part = part < 0 && e.X >= areas[0].Left - 6 && e.X <= areas[^1].Right + 6 ? 0 : part;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = e.X <= ButtonWidth ? Cursors.Hand : Cursors.IBeam;
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Left or Keys.Right || (keyData is Keys.Enter or Keys.Escape && IsEditing) || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
            return;
        switch (e.KeyCode)
        {
            case Keys.Up:
            case Keys.Down:
                CommitEdit();
                Step(e.KeyCode == Keys.Up ? 1 : -1);
                e.Handled = true;
                break;
            case Keys.Left:
            case Keys.Right:
                SelectPart(_part == WholeValue ? 0 : _part + (e.KeyCode == Keys.Right ? 1 : -1));
                e.Handled = true;
                break;
            case Keys.Enter:
                CommitEdit();
                e.Handled = e.SuppressKeyPress = true;
                break;
            case Keys.Escape when _edit is not null:
                _edit = null;
                Invalidate();
                e.Handled = e.SuppressKeyPress = true;
                break;
            case Keys.A when e.Control:
                CommitEdit();
                _part = WholeValue;
                Invalidate();
                e.Handled = e.SuppressKeyPress = true;
                break;
            case Keys.Delete:
                _part = WholeValue;
                _edit = "";
                Invalidate();
                e.Handled = true;
                break;
            case Keys.C when e.Control:
                try { Clipboard.SetText(DisplayText); }
                catch (System.Runtime.InteropServices.ExternalException) { /* another program holds the clipboard */ }
                e.Handled = e.SuppressKeyPress = true;
                break;
            case Keys.V when e.Control:
                Paste();
                e.Handled = e.SuppressKeyPress = true;
                break;
        }
    }

    private void Paste()
    {
        if (!Clipboard.ContainsText())
            return;
        string? pasted = "";
        foreach (var c in Clipboard.GetText().Trim().Select(Normalize).Where(c => char.IsAsciiDigit(c) || c == Separator).Take(WidestText.Length))
        {
            pasted = Append(pasted, c);
            if (pasted is null)
                return;
        }
        _part = WholeValue;
        _edit = pasted;
        Invalidate();
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        e.Handled = true;
        var ch = Normalize(e.KeyChar);
        if (ch == '\b')
        {
            var current = _edit ?? TextThroughPart();
            _edit = current.Length > 0 ? current[..^1] : "";
        }
        else if (char.IsAsciiDigit(ch) || ch == Separator)
        {
            if (Append(_edit ?? TextBeforePart(), ch) is not { } next)
                return;
            _edit = next;
        }
        else
        {
            return;
        }
        Invalidate();
    }

    private string TextBeforePart() =>
        _part <= 0 ? "" : string.Join(Separator, DisplayText.Split(Separator).Take(_part)) + Separator;

    private string TextThroughPart() =>
        _part == WholeValue ? DisplayText : string.Join(Separator, DisplayText.Split(Separator).Take(_part + 1));

    /// <summary>Arabic digits become Western, and the usual ways to separate parts become this field's separator.</summary>
    private char Normalize(char c) => c switch
    {
        >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
        >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
        '-' or '.' or '/' or ':' or '\u061B' or ';' => Separator,
        _ => c
    };

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        CommitEdit();
        _part = WholeValue;
    }

    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    private static StringFormat CreateFormat()
    {
        var format = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = StringAlignment.Far,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.None
        };
        format.SetDigitSubstitution(CultureInfo.InvariantCulture.LCID, StringDigitSubstitute.None);
        return format;
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
