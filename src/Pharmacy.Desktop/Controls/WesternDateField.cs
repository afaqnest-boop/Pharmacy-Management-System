using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Date field that always shows yyyy/MM/dd with Western digits, right-aligned, regardless of the
/// Windows culture (Krypton's picker follows the current culture and can render Hijri years or
/// substituted digits). Opens a month calendar from the arrow on the left.
/// </summary>
public sealed class WesternDateField : Control
{
    public const string DisplayFormat = "yyyy/MM/dd";
    private const int ArrowWidth = 32;
    private const int TextInset = 12;

    private DateTime _value = DateTime.Today;
    private ToolStripDropDown? _dropDown;
    private string? _edit;

    public event EventHandler? ValueChanged;

    public WesternDateField()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.IBeam;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Font = AppTheme.FontRegular(10.5f);
        Text = DisplayText;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public DateTime Value
    {
        get => _value;
        set
        {
            var date = value.Date;
            if (date == _value) return;
            _value = date;
            Text = DisplayText;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string DisplayText => _value.ToString(DisplayFormat, CultureInfo.InvariantCulture);

    /// <summary>Width that fits the widest date text, both insets, and the dropdown arrow.</summary>
    public int RequiredWidth
    {
        get
        {
            using var g = CreateGraphics();
            using var format = CreateFormat();
            var text = g.MeasureString("2088/08/28", Font, PointF.Empty, format).Width;
            return (int)Math.Ceiling(text) + ArrowWidth + TextInset * 2 + 4;
        }
    }

    /// <summary>Area the date text is drawn in (right of the arrow).</summary>
    public Rectangle TextBounds => new(ArrowWidth, 0, Math.Max(0, Width - ArrowWidth - TextInset), Height);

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
            var textW = (int)Math.Ceiling(g.MeasureString(shown.Length == 0 ? " " : shown, Font, PointF.Empty, format).Width);
            var textRect = TextBounds;
            if (Focused && _edit is null)
            {
                using var sel = new SolidBrush(AppTheme.PrimaryLight);
                g.FillRectangle(sel, textRect.Right - textW, textRect.Y + 8, textW, textRect.Height - 16);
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

        var cx = ArrowWidth / 2 + 2;
        var cy = Height / 2;
        using (var arrow = new Pen(AppTheme.TextMuted, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(arrow, [new Point(cx - 5, cy - 2), new Point(cx, cy + 3), new Point(cx + 5, cy - 2)]);
        using var sep = new Pen(AppTheme.BorderColor);
        g.DrawLine(sep, ArrowWidth, 8, ArrowWidth, Height - 9);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left && e.X <= ArrowWidth)
        {
            CommitEdit();
            ShowCalendar();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = e.X <= ArrowWidth ? Cursors.Hand : Cursors.IBeam;
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Enter or Keys.Escape || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Down when e.Alt:
            case Keys.F4:
                CommitEdit();
                ShowCalendar();
                e.Handled = true;
                break;
            case Keys.Up:
                CommitEdit();
                Value = Value.AddDays(1);
                e.Handled = true;
                break;
            case Keys.Down:
                CommitEdit();
                Value = Value.AddDays(-1);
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
            case Keys.Delete:
                _edit = "";
                Invalidate();
                e.Handled = true;
                break;
            case Keys.V when e.Control:
                if (Clipboard.ContainsText())
                {
                    string? pasted = "";
                    foreach (var c in Normalize(Clipboard.GetText()))
                    {
                        pasted = TryAppend(pasted, c);
                        if (pasted is null) break;
                    }
                    if (pasted is not null)
                        _edit = pasted;
                }
                Invalidate();
                e.Handled = e.SuppressKeyPress = true;
                break;
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        var ch = ToWestern(e.KeyChar);
        if (ch == '\b')
        {
            var current = _edit ?? DisplayText;
            _edit = current.Length > 0 ? current[..^1] : "";
        }
        else if (char.IsAsciiDigit(ch) || ch is '/' or '-' or '.')
        {
            var next = TryAppend(_edit ?? "", ch is '-' or '.' ? '/' : ch);
            if (next is null)
            {
                e.Handled = true;
                return;
            }
            _edit = next;
        }
        else
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        Invalidate();
    }

    public const int MinYear = 1900;
    public const int MaxYear = 2099;

    /// <summary>
    /// Appends one typed character to a partial yyyy/MM/dd entry, or returns null when the result
    /// could no longer become a real date (month 01–12, day valid for that month and year).
    /// </summary>
    public static string? TryAppend(string current, char ch)
    {
        var parts = current.Split('/');
        var seg = parts.Length - 1;
        var part = parts[^1];

        if (ch == '/')
        {
            return seg switch
            {
                0 when part.Length == 4 => current + "/",
                1 when part.Length is 1 or 2 && int.Parse(part, CultureInfo.InvariantCulture) is >= 1 and <= 12
                    => current[..^part.Length] + int.Parse(part, CultureInfo.InvariantCulture).ToString("00", CultureInfo.InvariantCulture) + "/",
                _ => null
            };
        }

        if (!char.IsAsciiDigit(ch))
            return null;
        var d = ch - '0';

        // A full segment moves on to the next one.
        if ((seg == 0 && part.Length == 4) || (seg == 1 && part.Length == 2))
            return TryAppend(current + "/", ch);

        switch (seg)
        {
            case 0:
            {
                var prefix = part + ch;
                var scale = (int)Math.Pow(10, 4 - prefix.Length);
                var lo = int.Parse(prefix, CultureInfo.InvariantCulture) * scale;
                var hi = lo + scale - 1;
                return hi >= MinYear && lo <= MaxYear && (prefix.Length < 4 || lo is >= MinYear and <= MaxYear)
                    ? current + ch : null;
            }
            case 1:
                if (part.Length == 0)
                    return d switch { 0 or 1 => current + ch, _ => current + "0" + ch };
                var month = (part[0] - '0') * 10 + d;
                return month is >= 1 and <= 12 ? current + ch : null;
            case 2:
            {
                var year = int.Parse(parts[0], CultureInfo.InvariantCulture);
                var maxDay = DateTime.DaysInMonth(year, int.Parse(parts[1], CultureInfo.InvariantCulture));
                if (part.Length == 0)
                {
                    if (d == 0 || d * 10 <= maxDay) return current + ch;
                    return current + "0" + ch;
                }
                if (part.Length >= 2) return null;
                var day = (part[0] - '0') * 10 + d;
                return day >= 1 && day <= maxDay ? current + ch : null;
            }
            default:
                return null;
        }
    }

    /// <summary>Applies the typed text if it is a valid date; otherwise keeps the previous value.</summary>
    public bool CommitEdit()
    {
        var text = _edit;
        _edit = null;
        Invalidate();
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (DateTime.TryParseExact(text, ["yyyy/M/d", "yyyy/MM/dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year is >= MinYear and <= MaxYear)
        {
            Value = date;
            return true;
        }
        return false;
    }

    public bool IsEditing => _edit is not null;

    private static char ToWestern(char c) => c switch
    {
        >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
        >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
        _ => c
    };

    private static string Normalize(string text)
    {
        var chars = text.Trim().Select(ToWestern).Select(c => c is '-' or '.' ? '/' : c)
            .Where(c => char.IsAsciiDigit(c) || c == '/').Take(10);
        return new string(chars.ToArray());
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); CommitEdit(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    private void ShowCalendar()
    {
        if (_dropDown is { IsDisposed: false, Visible: true })
            _dropDown.Close();

        var calendar = new MonthCalendar { MaxSelectionCount = 1, SelectionStart = Value, SelectionEnd = Value };
        var host = new ToolStripControlHost(calendar) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = calendar.Size };
        var dropDown = new ToolStripDropDown { Padding = Padding.Empty };
        dropDown.Items.Add(host);
        calendar.DateSelected += (_, e) =>
        {
            Value = e.Start;
            if (!dropDown.IsDisposed)
                dropDown.Close();
        };
        dropDown.Closed += (_, _) =>
        {
            if (ReferenceEquals(_dropDown, dropDown))
                _dropDown = null;
            // Dispose after the close notification finishes; disposing inside Closed breaks ToolStrip cleanup.
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(() => dropDown.Dispose());
            else
                dropDown.Dispose();
        };
        _dropDown = dropDown;
        dropDown.Show(this, new Point(Width - calendar.Width, Height));
    }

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

    protected override void Dispose(bool disposing)
    {
        if (disposing && _dropDown is { IsDisposed: false } open)
        {
            _dropDown = null;
            open.Dispose();
        }
        base.Dispose(disposing);
    }
}
