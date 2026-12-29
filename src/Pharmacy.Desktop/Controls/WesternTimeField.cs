using System.ComponentModel;
using System.Globalization;

namespace Pharmacy.Desktop.Controls;

/// <summary>Time of day as HH:mm (24 hours). Typed directly, or changed with the two arrows on the left.</summary>
public sealed class WesternTimeField : WesternEntryField
{
    public const string DisplayFormat = "HH:mm";
    private const int Minutes = 1;

    private DateTime _value = DateTime.Today;

    public WesternTimeField() => Text = DisplayText;

    /// <summary>Only the hour and minute matter; the day is always today.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DateTime Value
    {
        get => _value;
        set
        {
            var time = DateTime.Today.AddHours(value.Hour).AddMinutes(value.Minute);
            if (time.TimeOfDay == _value.TimeOfDay)
                return;
            _value = time;
            OnValueStored();
        }
    }

    public override string DisplayText => _value.ToString(DisplayFormat, CultureInfo.InvariantCulture);
    protected override string WidestText => "20:58";
    protected override char Separator => ':';

    protected override string? Append(string current, char ch) => TryAppend(current, ch);

    /// <summary>Appends one typed character to a partial HH:mm entry, or returns null when it is no longer a real time.</summary>
    public static string? TryAppend(string current, char ch)
    {
        var parts = current.Split(':');
        var part = parts[^1];
        if (parts.Length == 1)
        {
            if (ch == ':')
                return part.Length switch { 1 => "0" + part + ":", 2 => part + ":", _ => null };
            if (!char.IsAsciiDigit(ch))
                return null;
            return part.Length switch
            {
                0 => ch <= '2' ? ch.ToString() : "0" + ch,
                1 => int.Parse(part + ch, CultureInfo.InvariantCulture) <= 23 ? part + ch : null,
                _ => TryAppend(current + ":", ch)
            };
        }
        if (parts.Length > 2 || !char.IsAsciiDigit(ch))
            return null;
        return part.Length switch
        {
            0 => ch <= '5' ? current + ch : current + "0" + ch,
            1 => current + ch,
            _ => null
        };
    }

    protected override bool TryStore(string text)
    {
        if (!DateTime.TryParseExact(text.TrimEnd(':').PadLeft(2, '0'), ["HH", "H:m", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return false;
        Value = time;
        return true;
    }

    protected override void Step(int direction) =>
        Value = _value.Add(Part == Minutes ? TimeSpan.FromMinutes(direction) : TimeSpan.FromHours(direction));

    protected override void DrawButton(Graphics g)
    {
        DrawChevron(g, Height / 2 - 7, up: true);
        DrawChevron(g, Height / 2 + 7, up: false);
    }

    protected override void PressButton(Point location) => Step(location.Y < Height / 2 ? 1 : -1);
}
