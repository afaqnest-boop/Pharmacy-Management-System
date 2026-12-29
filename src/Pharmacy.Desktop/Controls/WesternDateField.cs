using System.ComponentModel;
using System.Globalization;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Date as yyyy/MM/dd with Western digits, regardless of the Windows culture (Krypton's picker follows the current
/// culture, can render Hijri years or substituted digits, and cuts the text). Typed directly, or chosen from the month
/// calendar behind the arrow on the left.
/// </summary>
public sealed class WesternDateField : WesternEntryField
{
    public const string DisplayFormat = "yyyy/MM/dd";

    private DateTime _value = DateTime.Today;
    private DateTime _min = new(MinYear, 1, 1);
    private DateTime _max = new(MaxYear, 12, 31);
    private ToolStripDropDown? _dropDown;

    public WesternDateField() => Text = DisplayText;

    /// <summary>A date outside <see cref="MinDate"/> and <see cref="MaxDate"/> becomes the nearest allowed one.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DateTime Value
    {
        get => _value;
        set
        {
            var date = value.Date < _min ? _min : value.Date > _max ? _max : value.Date;
            if (date == _value) return;
            _value = date;
            OnValueStored();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DateTime MinDate { get => _min; set { _min = value.Date; Value = _value; } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DateTime MaxDate { get => _max; set { _max = value.Date; Value = _value; } }

    public override string DisplayText => _value.ToString(DisplayFormat, CultureInfo.InvariantCulture);
    protected override string WidestText => "2088/08/28";
    protected override char Separator => '/';

    protected override string? Append(string current, char ch) => TryAppend(current, ch);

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

    protected override bool TryStore(string text)
    {
        var parts = text.Split('/');
        if (parts.Length != 3 || parts[0].Length != 4
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year is < MinYear or > MaxYear
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month) || month is < 1 or > 12
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var day) || day < 1)
            return false;
        var last = DateTime.DaysInMonth(year, month);
        // Changing only the month or the year of the 31st lands on the last day of the shorter month.
        if (day > last && Part is null)
            return false;
        Value = new DateTime(year, month, Math.Min(day, last));
        return true;
    }

    /// <summary>The clicked part moves by one; with the whole date selected, the day does.</summary>
    protected override void Step(int direction) => Value = Part switch
    {
        0 => _value.AddYears(direction),
        1 => _value.AddMonths(direction),
        _ => _value.AddDays(direction)
    };

    protected override void DrawButton(Graphics g) => DrawChevron(g, Height / 2, up: false);

    protected override void PressButton(Point location) => ShowCalendar();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F4 || (e.KeyCode == Keys.Down && e.Alt))
        {
            CommitEdit();
            ShowCalendar();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private void ShowCalendar()
    {
        if (_dropDown is { IsDisposed: false, Visible: true })
            _dropDown.Close();

        var calendar = new MonthCalendar { MaxSelectionCount = 1, SelectionStart = Value, SelectionEnd = Value, MinDate = MinDate, MaxDate = MaxDate };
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
