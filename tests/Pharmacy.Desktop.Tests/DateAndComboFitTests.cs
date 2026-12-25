using Krypton.Toolkit;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class DateAndComboFitTests
{
    [Fact]
    public void DatePicker_IsWideEnoughForTheLongArabicDate()
    {
        Run(() =>
        {
            var picker = new KryptonDateTimePicker();
            AppTheme.StyleDate(picker);
            var font = picker.StateCommon.Content.Font ?? AppTheme.FontRegular(10.5f);
            var needed = TextRenderer.MeasureText("الأحد، 28 ديسمبر، 2026", font).Width + 56;
            Assert.True(picker.Width >= needed, $"{picker.Width} < {needed}");
            Assert.Equal("yyyy/MM/dd", picker.CustomFormat);
            Assert.True(picker.Height >= AppTheme.InputHeight());
        });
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
