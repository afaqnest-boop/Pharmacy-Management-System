using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class DateAndComboFitTests
{
    [Fact]
    public void DateAndTimeFields_ShowTheirWholeText() => Run(() =>
    {
        foreach (WesternEntryField field in new WesternEntryField[] { new WesternDateField(), new WesternTimeField() })
        {
            Assert.True(field.Width >= field.RequiredWidth);
            Assert.True(field.TextBounds.Width >= TextRenderer.MeasureText(field.DisplayText, field.Font).Width, field.DisplayText);
            Assert.Equal(AppTheme.InputHeight(), field.Height);
        }
    });

    [Fact]
    public void TimeField_IsTypedDirectly_WithEitherDigits() => Run(() =>
    {
        var field = new WesternTimeField { Value = DateTime.Today.AddHours(23).AddMinutes(59) };
        Assert.Equal("14:30", Typed(field, "1430"));
        Assert.Equal("09:05", Typed(field, "٩:٠٥"));
        Assert.Equal("07:00", Typed(field, "7"));
        // 25:00 and 12:75 cannot be typed: the impossible digit is refused.
        Assert.Equal("20:00", Typed(field, "2500"));
        Assert.Null(WesternTimeField.TryAppend("2", '5'));
        Assert.Equal("12:07", WesternTimeField.TryAppend("12:", '7'));
        Assert.Null(WesternTimeField.TryAppend("12:30", '1'));
    });

    [Fact]
    public void ClickedPart_IsReplaced_AndTheRestStays() => Run(() =>
    {
        var time = new WesternTimeField { Value = DateTime.Today.AddHours(23).AddMinutes(59) };
        time.SelectPart(0);
        Assert.Equal("08:59", Typed(time, "8"));
        time.SelectPart(1);
        Assert.Equal("08:15", Typed(time, "15"));

        var date = new WesternDateField { Value = new DateTime(2026, 12, 31) };
        date.SelectPart(2);
        Assert.Equal("2026/12/05", Typed(date, "5"));
        date.Value = new DateTime(2026, 12, 31);
        date.SelectPart(1);
        Assert.Equal("2026/02/28", Typed(date, "2"));
        date.SelectPart(0);
        Assert.Equal("2025/02/28", Typed(date, "2025"));
        date.SelectPart(2);
        // February has no 31st, so the digit is refused and the 3rd remains.
        Assert.Equal("2025/02/03", Typed(date, "31"));
    });

    [Fact]
    public void DateField_StaysInsideItsLimits() => Run(() =>
    {
        var field = new WesternDateField { MaxDate = new DateTime(2026, 12, 29), MinDate = new DateTime(2026, 12, 1) };
        Assert.Equal("2026/12/29", Typed(field, "20270101"));
        Assert.Equal("2026/12/01", Typed(field, "20200101"));
    });

    [Fact]
    public void DateRange_FollowsTheRecords_UntilTheUserChooses() => Run(() =>
    {
        static string At(int daysAgo) => UtcClock.ToIso(DateTime.Today.AddDays(-daysAgo).AddHours(12));
        var filter = new DateRangeFilter("الكل");
        var changes = 0;
        filter.RangeChanged += (_, _) => changes++;

        filter.SetStart([At(10)]);
        Assert.True(filter.Contains(At(10)) && filter.Contains(At(0)) && !filter.Contains(At(11)));
        Assert.Equal(0, changes);

        // Entered the other way round.
        filter.Choose(DateTime.Today.AddDays(-2), DateTime.Today.AddDays(-5));
        Assert.Equal((1, true), (changes, filter.IsCustom));
        Assert.True(filter.Contains(At(2)) && filter.Contains(At(5)) && !filter.Contains(At(1)) && !filter.Contains(At(6)));
        filter.SetStart([At(40)]);
        Assert.False(filter.Contains(At(40)));

        filter.Reset();
        Assert.Equal((2, false), (changes, filter.IsCustom));
        Assert.True(filter.Contains(At(40)));
    });

    private static string Typed(WesternEntryField field, string text)
    {
        var keyPress = typeof(Control).GetMethod("OnKeyPress", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var ch in text)
            keyPress.Invoke(field, [new KeyPressEventArgs(ch)]);
        field.CommitEdit();
        return field.DisplayText;
    }

    [Fact]
    public void Combo_GrowsToFitTheLongestItem()
    {
        Run(() =>
        {
            var combo = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
            AppTheme.StyleCombo(combo);
            combo.Items.Add("تحويل بنكي");
            combo.Items.Add("الصندوق الرئيسي");
            AppTheme.FitCombo(combo);
            var font = combo.StateCommon.ComboBox.Content.Font ?? AppTheme.FontRegular(10.5f);
            var needed = TextRenderer.MeasureText("الصندوق الرئيسي", font).Width + 40;
            Assert.True(combo.Width >= needed, $"{combo.Width} < {needed}");
        });
    }

    private static void Run(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }
}
