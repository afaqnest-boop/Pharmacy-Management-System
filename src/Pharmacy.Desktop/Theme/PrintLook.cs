using Krypton.Toolkit;

namespace Pharmacy.Desktop.Theme;

/// <summary>One look for every button that prints or saves a document: black on white, wherever it is.</summary>
public static class PrintLook
{
    private static readonly Color Ink = Color.Black;
    private static readonly Color Hover = Color.FromArgb(240, 240, 240);
    private static readonly Color Pressed = Color.FromArgb(222, 222, 222);
    private static readonly Color Off = Color.FromArgb(150, 150, 150);
    private static readonly Color OffFill = Color.FromArgb(243, 244, 246);

    /// <summary>Changes colours only. They are set again when the button is created, after whatever size and font its screen gives it.</summary>
    public static KryptonButton AsPrint(this KryptonButton button)
    {
        Paint(button);
        button.HandleCreated += (_, _) => Paint(button);
        return button;
    }

    private static void Paint(KryptonButton button)
    {
        foreach (var state in new[] { button.StateCommon, button.OverrideDefault, button.OverrideFocus })
            Set(state.Back, state.Border, state.Content, Color.White, Ink);
        Set(button.StateNormal.Back, button.StateNormal.Border, button.StateNormal.Content, Color.White, Ink);
        Set(button.StateTracking.Back, button.StateTracking.Border, button.StateTracking.Content, Hover, Ink);
        Set(button.StatePressed.Back, button.StatePressed.Border, button.StatePressed.Content, Pressed, Ink);
        Set(button.StateDisabled.Back, button.StateDisabled.Border, button.StateDisabled.Content, OffFill, Off);
    }

    private static void Set(PaletteBack back, PaletteBorder border, PaletteContent content, Color fill, Color ink)
    {
        back.Color1 = back.Color2 = fill;
        back.ColorStyle = PaletteColorStyle.Solid;
        border.Color1 = border.Color2 = ink;
        border.ColorStyle = PaletteColorStyle.Solid;
        content.ShortText.Color1 = content.ShortText.Color2 = ink;
    }
}
