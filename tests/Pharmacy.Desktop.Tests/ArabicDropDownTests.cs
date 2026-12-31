using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Krypton.Toolkit;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class ArabicDropDownTests
{
    [Theory]
    [InlineData(ComboBoxStyle.DropDownList)]
    [InlineData(ComboBoxStyle.DropDown)]
    public void OpenList_IsRightToLeft_WithTheScrollbarOnTheLeft_AndFitsItsLongestItem(ComboBoxStyle style) => OnSta(() =>
    {
        const string longest = "حساب بنك الكريمي الرئيسي للصيدلية - ريال يمني 123456";
        using var form = new Form { Size = new Size(600, 500), StartPosition = FormStartPosition.Manual, Location = new Point(20, 20) };
        var combo = new KryptonComboBox { DropDownStyle = style, Width = 200, Location = new Point(300, 10) };
        // Screens may ask for another direction before styling; the shared style has the last word.
        combo.RightToLeft = RightToLeft.No;
        AppTheme.StyleCombo(combo);
        combo.Items.Add(longest);
        for (var i = 0; i < 20; i++)
            combo.Items.Add($"نقدي {i}");
        form.Controls.Add(combo);
        form.Show();
        Application.DoEvents();

        combo.DroppedDown = true;
        Application.DoEvents();
        var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
        Assert.True(GetComboBoxInfo(combo.ComboBox.Handle, ref info));
        var exStyle = (long)GetWindowLongPtr(info.List, -20);
        GetWindowRect(info.List, out var list);
        var width = list.Right - list.Left;
        combo.DroppedDown = false;
        form.Close();

        Assert.True((exStyle & 0x4000) != 0, "scrollbar must be on the left");
        Assert.True((exStyle & 0x2000) != 0, "reading order must be right to left");
        Assert.Equal(PaletteRelativeAlign.Far, combo.StateCommon.ComboBox.Content.TextH);
        var text = TextRenderer.MeasureText(longest, combo.StateCommon.Item.Content.ShortText.Font!).Width;
        Assert.True(width >= text + SystemInformation.VerticalScrollBarWidth, $"list {width} is narrower than its text {text}");
    });

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            throw new InvalidOperationException(error.ToString());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo { public int Size; public Rect Item, Button; public int State; public IntPtr Combo, Edit, List; }

    [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr combo, ref ComboInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
}
