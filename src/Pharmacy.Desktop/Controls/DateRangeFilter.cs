using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// "From – to" dates above a log, whole days only. Until the user changes them they follow the range the screen
/// starts with, so new records are never hidden; the button beside them returns to that range.
/// </summary>
public sealed class DateRangeFilter : FlowLayoutPanel
{
    private readonly WesternDateField _from = PopupStyle.DateField(DateTime.Today);
    private readonly WesternDateField _to = PopupStyle.DateField(DateTime.Today);
    private readonly KryptonButton _reset;
    private (DateTime From, DateTime To) _start = (DateTime.Today, DateTime.Today);
    private bool _setting;

    /// <summary>The user chose other dates, or returned to the first ones.</summary>
    public event EventHandler? RangeChanged;

    /// <param name="resetText">What the starting range is called, for example "الكل".</param>
    /// <param name="actions">Buttons shown after the dates, such as printing.</param>
    public DateRangeFilter(string resetText, params KryptonButton[] actions)
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlowDirection = FlowDirection.RightToLeft;
        WrapContents = true;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(0, 2, 0, 6);

        _reset = PopupStyle.Button(resetText, Reset);
        Controls.Add(Group("من", _from));
        Controls.Add(Group("إلى", _to));
        foreach (var button in actions.Prepend(_reset))
        {
            button.Size = new Size(TextRenderer.MeasureText(button.Text, AppTheme.FontBold(10.5f)).Width + 44, _from.Height);
            button.Margin = new Padding(8, 3, 0, 3);
            Controls.Add(button);
        }
        _from.AccessibleName = "من تاريخ";
        _to.AccessibleName = "إلى تاريخ";
        _from.ValueChanged += (_, _) => Changed();
        _to.ValueChanged += (_, _) => Changed();
    }

    /// <summary>The chosen days in order, even when they were entered the other way round.</summary>
    public ReportPeriod Period => ReportPeriod.Days(_from.Value, _to.Value);

    /// <summary>True once the user has chosen dates other than the starting ones.</summary>
    public bool IsCustom { get; private set; }

    public bool Contains(string utcIso)
    {
        var day = UtcClock.ParseUtc(utcIso).ToLocalTime().Date;
        return day >= Period.From.Date && day <= Period.To.Date;
    }

    /// <summary>The range the screen starts with. Dates the user chose stay as they are.</summary>
    public void SetStart(DateTime from, DateTime to)
    {
        _start = (from.Date, to.Date);
        if (!IsCustom)
            Show(_start.From, _start.To);
        else
            IsCustom = (_from.Value, _to.Value) != _start;
    }

    /// <summary>Starts with every one of these records, and today.</summary>
    public void SetStart(IEnumerable<string> utcDates)
    {
        var days = utcDates.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => UtcClock.ParseUtc(d).ToLocalTime().Date)
            .Append(DateTime.Today).ToList();
        SetStart(days.Min(), days.Max());
    }

    public void Reset() => Choose(_start.From, _start.To);

    public void Choose(DateTime from, DateTime to)
    {
        if ((_from.Value, _to.Value) == (from.Date, to.Date))
            return;
        Show(from, to);
        Changed();
    }

    private void Show(DateTime from, DateTime to)
    {
        _setting = true;
        try
        {
            _from.Value = from;
            _to.Value = to;
        }
        finally { _setting = false; }
    }

    private void Changed()
    {
        if (_setting)
            return;
        IsCustom = (_from.Value, _to.Value) != _start;
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The caption stays beside its date when the bar wraps. Both take the background of the bar.</summary>
    private static FlowLayoutPanel Group(string text, WesternDateField field)
    {
        var caption = PopupStyle.Caption(text);
        caption.Size = new Size(TextRenderer.MeasureText(text, caption.Font).Width + 24, field.Height);
        caption.Margin = Padding.Empty;
        caption.BackColor = Color.Empty;
        field.Margin = Padding.Empty;
        var group = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            RightToLeft = RightToLeft.No, Margin = new Padding(8, 3, 0, 3)
        };
        group.Controls.AddRange([caption, field]);
        return group;
    }
}
