using System.Drawing.Text;
using Krypton.Toolkit;

namespace Pharmacy.Desktop.Theme;

public static class AppTheme
{
    private static readonly PrivateFontCollection LoadedFonts = new();
    private static readonly FontFamily BodyFamily;
    private static readonly FontFamily EmphasisFamily;
    public static readonly Color Primary = Color.FromArgb(13, 148, 136);       // Teal 600
    public static readonly Color PrimaryDark = Color.FromArgb(15, 118, 110);   // Teal 700
    public static readonly Color PrimaryLight = Color.FromArgb(204, 251, 241); // Teal 100
    public static readonly Color SidebarBg = Color.FromArgb(15, 23, 42);       // Slate 900
    public static readonly Color SidebarHover = Color.FromArgb(30, 41, 59);    // Slate 800
    public static readonly Color CanvasBg = Color.FromArgb(241, 245, 249);     // Slate 100
    public static readonly Color CardBg = Color.White;
    public static readonly Color BorderColor = Color.FromArgb(226, 232, 240);  // Slate 200
    /// <summary>Darker neutral for input frames so all four sides stay visible on white.</summary>
    public static readonly Color InputBorder = Color.FromArgb(148, 163, 184);  // Slate 400
    public static readonly Color TextPrimary = Color.FromArgb(15, 23, 42);
    public static readonly Color TextMuted = Color.FromArgb(71, 85, 105);

    // The interface uses two hues only: teal and navy. These aliases stay so existing
    // call sites keep compiling, but they no longer introduce red, orange, green, or blue.
    public static readonly Color Success = Primary;
    public static readonly Color Warning = PrimaryDark;
    public static readonly Color Danger = SidebarBg;
    public static readonly Color Info = Primary;
    public static readonly Color SidebarText = Color.FromArgb(226, 232, 240);
    public static readonly Color SidebarMuted = Color.FromArgb(148, 163, 184);

    public const int SpaceXs = 4;
    public const int SpaceSm = 8;
    public const int SpaceMd = 16;
    public const int SpaceLg = 24;
    public const int SpaceXl = 32;
    public const int Radius = 12;

    public static string FontFamilyName => BodyFamily.Name;

    static AppTheme()
    {
        (BodyFamily, EmphasisFamily) = LoadFontFamilies();
    }

    public static Font FontRegular(float size = 11f) => new(BodyFamily, size, FontStyle.Regular, GraphicsUnit.Point);
    public static Font FontBold(float size = 11f) => new(EmphasisFamily, size, FontStyle.Regular, GraphicsUnit.Point);
    public static Font FontHeading(float size = 16f) => new(EmphasisFamily, size, FontStyle.Regular, GraphicsUnit.Point);

    public static int InputHeight(float fontSize = 10.5f)
    {
        using var font = FontRegular(Math.Max(fontSize, 10.5f));
        return GlyphHeight(font) + 22;
    }

    internal static int GlyphHeight(Font font)
    {
        var measured = TextRenderer.MeasureText(
            "أبجد 2026",
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        return Math.Max(measured.Height, font.Height);
    }

    public static int CaptionHeight(float fontSize = 10.5f)
    {
        using var font = FontBold(Math.Max(fontSize, 10.5f));
        // GlyphHeight + bottom slack so Arabic descenders are not clipped.
        return GlyphHeight(font) + 14;
    }

    public static int FieldStackHeight(float fontSize = 10.5f) => CaptionHeight(fontSize) + InputHeight(fontSize) + 16;

    /// <summary>
    /// Chrome caption font (OS-fixed title strip). Prefer Regular — SemiBold Cairo clips in that strip.
    /// Readable dialog titles use <see cref="EnsureClientTitleBar"/> instead.
    /// </summary>
    public const float FormHeaderFontSize = 8.5f;

    /// <summary>
    /// Horizontal room for close button; vertical padding must stay tiny — the caption height is OS-fixed.
    /// </summary>
    public static readonly Padding FormHeaderPadding = new(12, 1, 36, 1);

    /// <summary>In-client dialog title (Arabic-safe). Used when <c>lightChrome: true</c>.</summary>
    public const float FormClientTitleFontSize = 11f;

    internal const string ClientTitleTag = "AppTheme.ClientTitle";

    private static (FontFamily Body, FontFamily Emphasis) LoadFontFamilies()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fonts", "Cairo-Variable.ttf");
            if (File.Exists(path))
            {
                LoadedFonts.AddFontFile(path);
                var body = LoadedFonts.Families.FirstOrDefault(f => f.Name.Equals("Cairo", StringComparison.OrdinalIgnoreCase));
                var emphasis = LoadedFonts.Families.FirstOrDefault(f => f.Name.Equals("Cairo SemiBold", StringComparison.OrdinalIgnoreCase));
                if (body is not null)
                    return (body, emphasis ?? body);
            }
        }
        catch
        {
            // Fall through to an installed Arabic UI face.
        }

        var installed = InstalledFamily("Dubai") ?? InstalledFamily("Segoe UI") ?? InstalledFamily("Tahoma")
            ?? SystemFonts.MessageBoxFont?.FontFamily
            ?? FontFamily.GenericSansSerif;
        return (installed, installed);
    }

    private static FontFamily? InstalledFamily(string name)
    {
        try
        {
            return new FontFamily(name);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Puts every label on a clear face, with Arabic lines anchored to the right and enough height to avoid clipping.
    /// </summary>
    public static void PolishText(Control root)
    {
        if (root is Label label)
            RestyleLabel(label);

        foreach (Control child in root.Controls)
            PolishText(child);
    }

    private static void RestyleLabel(Label label)
    {
        if (IsIconFont(label.Font))
            return;

        var family = label.Font.FontFamily.Name;
        var alreadyCairo = family.Equals(BodyFamily.Name, StringComparison.OrdinalIgnoreCase)
            || family.Equals(EmphasisFamily.Name, StringComparison.OrdinalIgnoreCase);
        if (!alreadyCairo)
        {
            var size = label.Font.SizeInPoints < 10.5f ? 10.5f : label.Font.SizeInPoints;
            var emphasis = label.Font.Bold || size >= 15f;
            label.Font = emphasis ? FontBold(size) : FontRegular(size);
        }
        label.UseCompatibleTextRendering = false;

        if (label.TextAlign is ContentAlignment.MiddleCenter or ContentAlignment.TopCenter or ContentAlignment.BottomCenter)
        {
            label.RightToLeft = RightToLeft.No;
        }
        else if (ContainsArabic(label.Text) || IsRightAligned(label.TextAlign))
        {
            label.RightToLeft = RightToLeft.No;
            label.TextAlign = ToRight(label.TextAlign);
        }
        else
        {
            label.RightToLeft = RightToLeft.No;
            label.TextAlign = ToLeft(label.TextAlign);
        }

        if (label.Padding.Left < 6 && label.Padding.Right < 6)
            label.Padding = new Padding(8, label.Padding.Top, 8, label.Padding.Bottom);

        if (!label.AutoSize && label.Dock != DockStyle.Fill && label.Height > 0 && label.Height < label.Font.Height)
            label.Height = label.Font.Height + 2;

        label.AutoEllipsis = false;
    }

    private static bool IsIconFont(Font font) =>
        font.FontFamily.Name.Contains("MDL2", StringComparison.OrdinalIgnoreCase)
        || font.FontFamily.Name.Contains("Icon", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsArabic(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(c => c is >= '\u0600' and <= '\u06FF');

    private static bool IsRightAligned(ContentAlignment align) =>
        align is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight;

    private static ContentAlignment ToRight(ContentAlignment align) => align switch
    {
        ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => ContentAlignment.TopRight,
        ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => ContentAlignment.BottomRight,
        _ => ContentAlignment.MiddleRight
    };

    private static ContentAlignment ToLeft(ContentAlignment align) => align switch
    {
        ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => ContentAlignment.TopLeft,
        ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => ContentAlignment.BottomLeft,
        _ => ContentAlignment.MiddleLeft
    };

    public static Control ClientHost(KryptonForm form) => (Control?)form.InternalPanel ?? form;

    public static void ApplyGlobalKryptonPalette(KryptonManager manager)
    {
        manager.GlobalPaletteMode = PaletteMode.Microsoft365Blue;
    }

    public static void ConfigureRtlForm(KryptonForm form)
    {
        form.RightToLeft = RightToLeft.Yes;
        form.RightToLeftLayout = true;
        form.Font = FontRegular(10f);
        form.BackColor = CanvasBg;
        form.PaletteMode = PaletteMode.Microsoft365Blue;
        if (form.StateCommon is not null)
        {
            form.StateCommon.Back.Color1 = CanvasBg;
            form.StateCommon.Border.Color1 = SidebarBg;
            form.StateCommon.Border.Rounding = 8;
        }

        ApplyFormHeader(form);
    }

    /// <summary>
    /// Single rule for Krypton form titles. Do not restyle headers ad hoc.
    /// Light dialogs: OS chrome text is hidden; readable Arabic title is an in-client strip
    /// (<see cref="EnsureClientTitleBar"/>) because the Krypton caption height cannot grow.
    /// </summary>
    /// <param name="lightChrome">White chrome + in-client title (dialogs like user editor).</param>
    public static void ApplyFormHeader(KryptonForm form, bool lightChrome = false)
    {
        if (form.StateCommon?.Header?.Content is null)
            return;

        form.ShowIcon = false;

        var back1 = lightChrome ? Color.White : SidebarBg;
        var back2 = lightChrome ? Color.White : PrimaryDark;
        // Light chrome: paint caption the same color as the bar so form.Text stays for the taskbar
        // without a clipped Arabic glyph row. Dark chrome: small Regular font in the strip.
        var chromeText = lightChrome ? Color.White : Color.White;
        StyleFormHeaderContent(form.StateCommon.Header.Content, chromeText);
        StyleFormHeaderContent(form.StateActive.Header.Content, chromeText);
        StyleFormHeaderContent(form.StateInactive.Header.Content, chromeText);
        StyleFormHeaderBack(form.StateCommon.Header.Back, back1, back2);
        StyleFormHeaderBack(form.StateActive.Header.Back, back1, back2);
        StyleFormHeaderBack(form.StateInactive.Header.Back, back1, back2);
        if (lightChrome)
        {
            form.StateCommon.Back.Color1 = Color.White;
            EnsureClientTitleBar(form);
        }
    }

    /// <summary>
    /// Docked Arabic title under the OS chrome — full glyph height, MiddleRight, no clipping.
    /// Idempotent; safe to call from constructors and <c>Shown</c>.
    /// </summary>
    public static void EnsureClientTitleBar(KryptonForm form)
    {
        var host = ClientHost(form);
        var bar = host.Controls
            .OfType<Panel>()
            .FirstOrDefault(p => Equals(p.Tag, ClientTitleTag));

        Label title;
        if (bar is null)
        {
            var font = FontBold(FormClientTitleFontSize);
            // Cairo Arabic needs generous slack under the baseline or descenders clip.
            var height = GlyphHeight(font) + 30;
            bar = new Panel
            {
                Tag = ClientTitleTag,
                Dock = DockStyle.Top,
                Height = height,
                BackColor = Color.White,
                Padding = new Padding(20, 10, 20, 10),
                RightToLeft = RightToLeft.No
            };
            title = new Label
            {
                Name = "ClientTitleLabel",
                Dock = DockStyle.Fill,
                AutoSize = false,
                AutoEllipsis = false,
                TextAlign = ContentAlignment.MiddleRight,
                RightToLeft = RightToLeft.No,
                UseCompatibleTextRendering = false,
                Font = font,
                ForeColor = TextPrimary,
                BackColor = Color.White,
                Padding = new Padding(0, 4, 0, 6)
            };
            bar.Controls.Add(title);
            bar.Paint += (_, e) =>
            {
                using var pen = new Pen(BorderColor);
                e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
            };
            host.Controls.Add(bar);
        }
        else
        {
            title = bar.Controls.Find("ClientTitleLabel", false).OfType<Label>().FirstOrDefault()
                    ?? bar.Controls.OfType<Label>().First();
        }

        title.Text = PopupStyle.Rtl(form.Text ?? string.Empty);
        // Dock.Top: أسفل ترتيب z يُرسى أولاً على الحافة العليا.
        // BringToFront كان يدفع العنوان تحت حقول Top المضافة بعده.
        bar.SendToBack();
        form.PerformLayout();
    }

    private static void StyleFormHeaderContent(PaletteContent content, Color textColor)
    {
        // Regular (not SemiBold) — shorter metrics fit the fixed OS caption strip.
        content.ShortText.Font = FontRegular(FormHeaderFontSize);
        content.ShortText.Color1 = textColor;
        content.ShortText.Trim = PaletteTextTrim.Character;
        content.ShortText.TextH = PaletteRelativeAlign.Near;
        content.ShortText.TextV = PaletteRelativeAlign.Center;
        content.Padding = FormHeaderPadding;
    }

    private static void StyleFormHeaderBack(PaletteBack back, Color c1, Color c2)
    {
        back.Color1 = c1;
        back.Color2 = c2;
    }

    /// <summary>
    /// Arabic-friendly message box: right-aligned text + RTL reading (period/marks stay correct).
    /// </summary>
    public static DialogResult ShowRtlMessage(
        IWin32Window? owner,
        string text,
        string caption,
        MessageBoxButtons buttons = MessageBoxButtons.OK,
        MessageBoxIcon icon = MessageBoxIcon.None)
    {
        return MessageBox.Show(
            owner,
            text,
            caption,
            buttons,
            icon,
            MessageBoxDefaultButton.Button1,
            MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
    }

    public static readonly Color DisabledBack = Color.FromArgb(226, 232, 240);
    public static readonly Color DisabledBorder = Color.FromArgb(203, 213, 225);
    public static readonly Color DisabledText = Color.FromArgb(100, 116, 139);

    public static void StylePrimaryButton(KryptonButton btn, float fontSize = 10f)
    {
        StyleSolidButton(btn, Primary, PrimaryDark, Color.White, fontSize);
    }

    /// <summary>
    /// Final/commit actions (إتمام، حفظ فاتورة). Darker teal than <see cref="StylePrimaryButton"/>
    /// so start/add and complete stay visually distinct within the teal+navy palette.
    /// </summary>
    public static void StyleSuccessButton(KryptonButton btn, float fontSize = 10f)
    {
        var successHover = Color.FromArgb(17, 94, 89); // Teal 800
        StyleSolidButton(btn, PrimaryDark, successHover, Color.White, fontSize);
    }

    public static void StyleDangerButton(KryptonButton btn, float fontSize = 10f)
    {
        StyleSolidButton(btn, SidebarBg, SidebarHover, Color.White, fontSize);
    }

    public static void StyleSecondaryButton(KryptonButton btn, float fontSize = 10f)
    {
        btn.Cursor = Cursors.Hand;
        btn.OverrideDefault.Back.Color1 = Color.White;
        btn.OverrideDefault.Back.Color2 = Color.White;
        btn.StateCommon.Back.Color1 = Color.White;
        btn.StateCommon.Back.Color2 = Color.White;
        btn.StateCommon.Border.Color1 = BorderColor;
        btn.StateCommon.Border.Color2 = BorderColor;
        btn.StateCommon.Border.Rounding = 8;
        btn.StateCommon.Border.Width = 1;
        btn.StateCommon.Content.ShortText.Color1 = TextPrimary;
        btn.StateCommon.Content.ShortText.Font = FontBold(Math.Max(fontSize, 10.5f));
        PlaceLeadingPlus(btn);
        CenterButtonLabel(btn);

        btn.StateTracking.Back.Color1 = Color.FromArgb(248, 250, 252);
        btn.StateTracking.Back.Color2 = Color.FromArgb(248, 250, 252);
        btn.StateTracking.Border.Color1 = Primary;
        btn.StateTracking.Border.Color2 = Primary;
        btn.StateTracking.Content.ShortText.Color1 = PrimaryDark;
        MuteWhenDisabled(btn);
        btn.HandleCreated += (_, _) => FitButtonWidth(btn);
        FitButtonWidth(btn);
    }

    public static void StyleSolidButton(KryptonButton btn, Color bg, Color hoverBg, Color fg, float fontSize = 10f)
    {
        btn.Cursor = Cursors.Hand;
        btn.OverrideDefault.Back.Color1 = bg;
        btn.OverrideDefault.Back.Color2 = bg;
        btn.OverrideDefault.Border.Color1 = bg;
        btn.OverrideDefault.Border.Color2 = bg;

        btn.StateCommon.Back.Color1 = bg;
        btn.StateCommon.Back.Color2 = bg;
        btn.StateCommon.Border.Color1 = bg;
        btn.StateCommon.Border.Color2 = bg;
        btn.StateCommon.Border.Rounding = 8;
        btn.StateCommon.Border.Width = 1;
        btn.StateCommon.Content.ShortText.Color1 = fg;
        btn.StateCommon.Content.ShortText.Font = FontBold(Math.Max(fontSize, 10.5f));
        PlaceLeadingPlus(btn);
        CenterButtonLabel(btn);

        btn.StateTracking.Back.Color1 = hoverBg;
        btn.StateTracking.Back.Color2 = hoverBg;
        btn.StateTracking.Border.Color1 = hoverBg;
        btn.StateTracking.Border.Color2 = hoverBg;
        btn.StateTracking.Content.ShortText.Color1 = fg;

        btn.StatePressed.Back.Color1 = hoverBg;
        btn.StatePressed.Back.Color2 = hoverBg;
        MuteWhenDisabled(btn);
        btn.HandleCreated += (_, _) => FitButtonWidth(btn);
        FitButtonWidth(btn);
    }

    /// <summary>Grey fill, border and text, so a button that cannot be pressed never looks ready.</summary>
    private static void MuteWhenDisabled(KryptonButton btn)
    {
        btn.StateDisabled.Back.Color1 = DisabledBack;
        btn.StateDisabled.Back.Color2 = DisabledBack;
        btn.StateDisabled.Border.Color1 = DisabledBorder;
        btn.StateDisabled.Border.Color2 = DisabledBorder;
        btn.StateDisabled.Content.ShortText.Color1 = DisabledText;
        btn.StateDisabled.Content.ShortText.Color2 = DisabledText;
        AlignButtonText(btn.StateDisabled.Content);
    }

    private static void CenterButtonLabel(KryptonButton btn)
    {
        // Keep the label in the middle of the button. An RTL button pins that label to the right edge.
        btn.RightToLeft = RightToLeft.No;
        AlignButtonText(btn.StateCommon.Content);
        AlignButtonText(btn.StateNormal.Content);
        AlignButtonText(btn.StateTracking.Content);
        AlignButtonText(btn.StatePressed.Content);
        AlignButtonText(btn.OverrideDefault.Content);
        AlignButtonText(btn.OverrideFocus.Content);

        var font = btn.StateCommon.Content.ShortText.Font;
        if (font is null)
            return;

        var height = GlyphHeight(font) + 16;
        if (btn.Dock is not DockStyle.Fill)
        {
            btn.MinimumSize = new Size(btn.Dock is DockStyle.Top or DockStyle.Bottom ? btn.MinimumSize.Width : Math.Max(btn.MinimumSize.Width, 72), height);
            if (btn.Height < height)
                btn.Height = height;
        }
    }

    private static void AlignButtonText(PaletteContent content)
    {
        content.ShortText.TextH = PaletteRelativeAlign.Center;
        content.ShortText.TextV = PaletteRelativeAlign.Center;
        content.ShortText.Trim = PaletteTextTrim.Hide;
        content.Padding = new Padding(16, 2, 16, 2);
    }

    private static void PlaceLeadingPlus(KryptonButton btn)
    {
        var text = btn.Text;
        if (string.IsNullOrEmpty(text) || text[0] == '\u200F' || text[0] != '+')
            return;
        var rest = text.TrimStart('+', ' ').Trim();
        // Quantity marks such as "+1" stay in logical order. Arabic phrases keep the plus on the right.
        if (rest.Length > 0 && rest.All(char.IsDigit))
            return;
        btn.Text = "\u200F+ " + rest;
    }

    /// <summary>
    /// Outline toolbar button with a measured width. Does not stretch on handle creation.
    /// </summary>
    public static void StyleToolbarButton(KryptonButton btn, bool emphasize = false)
    {
        var font = FontBold(10.5f);
        var border = emphasize ? SidebarBg : BorderColor;
        var fg = emphasize ? SidebarBg : TextPrimary;
        btn.Cursor = Cursors.Hand;
        btn.AutoSize = false;
        btn.RightToLeft = RightToLeft.No;
        ApplyToolbarRedirect(btn.OverrideDefault, Color.White, border, fg, font);
        ApplyToolbarRedirect(btn.StateCommon, Color.White, border, fg, font);
        ApplyToolbarState(btn.StateNormal, Color.White, border, fg, font);
        ApplyToolbarState(btn.StateTracking, Color.FromArgb(248, 250, 252), emphasize ? SidebarBg : Primary, emphasize ? SidebarBg : PrimaryDark, font);
        ApplyToolbarState(btn.StatePressed, Color.FromArgb(241, 245, 249), emphasize ? SidebarBg : Primary, fg, font);
        btn.StateDisabled.Back.Color1 = DisabledBack;
        btn.StateDisabled.Back.Color2 = DisabledBack;
        btn.StateDisabled.Border.Color1 = DisabledBorder;
        btn.StateDisabled.Border.Color2 = DisabledBorder;
        btn.StateDisabled.Content.ShortText.Color1 = DisabledText;
        btn.StateDisabled.Content.ShortText.Color2 = DisabledText;
        btn.StateDisabled.Content.ShortText.Font = font;
        btn.OverrideDefault.Content.ShortText.Color1 = fg;

        var height = GlyphHeight(font) + 12;
        var width = Math.Max(64, TextWidth(btn.Text, font) + 36);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        btn.Margin = new Padding(5, 0, 5, 0);
    }

    private static void ApplyToolbarRedirect(PaletteTripleRedirect state, Color back, Color border, Color fg, Font font)
    {
        state.Back.Color1 = back;
        state.Back.Color2 = back;
        state.Border.Color1 = border;
        state.Border.Color2 = border;
        state.Border.Rounding = 8;
        state.Border.Width = 1;
        state.Content.ShortText.Color1 = fg;
        state.Content.ShortText.Font = font;
        state.Content.ShortText.TextH = PaletteRelativeAlign.Center;
        state.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        state.Content.Padding = new Padding(8, 2, 8, 2);
    }

    private static void ApplyToolbarState(PaletteTriple state, Color back, Color border, Color fg, Font font)
    {
        state.Back.Color1 = back;
        state.Back.Color2 = back;
        state.Border.Color1 = border;
        state.Border.Color2 = border;
        state.Border.Rounding = 8;
        state.Border.Width = 1;
        state.Content.ShortText.Color1 = fg;
        state.Content.ShortText.Font = font;
        state.Content.ShortText.TextH = PaletteRelativeAlign.Center;
        state.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        state.Content.Padding = new Padding(8, 2, 8, 2);
    }

    /// <summary>
    /// Keep the contained WinForms edit inset so all four Krypton border strokes stay visible.
    /// </summary>
    public static void ProtectInputBorders(KryptonTextBox txt)
    {
        // Width=2 + Rounding=8: keep inner edit clear of all four strokes (avoids open U).
        const int inset = 6;
        var pending = 0;
        void Apply()
        {
            if (!txt.IsHandleCreated || txt.IsDisposed || txt.Multiline)
                return;
            var inner = txt.TextBox;
            if (inner.IsDisposed)
                return;

            var w = Math.Max(8, txt.ClientSize.Width - inset * 2);
            var h = Math.Max(8, txt.ClientSize.Height - inset * 2);
            if (inner.Left == inset && inner.Top == inset
                && Math.Abs(inner.Width - w) <= 1 && Math.Abs(inner.Height - h) <= 1)
                return;

            txt.SuspendLayout();
            try
            {
                inner.SetBounds(inset, inset, w, h);
            }
            finally
            {
                // Without this the box keeps its old width when the page narrows, and its right edge is cut off.
                txt.ResumeLayout(false);
            }
        }

        void Schedule()
        {
            if (!txt.IsHandleCreated || pending > 0)
                return;
            pending = 1;
            txt.BeginInvoke(() =>
            {
                pending = 0;
                Apply();
            });
        }

        txt.HandleCreated += (_, _) => Schedule();
        txt.Layout += (_, _) => Schedule();
    }

    /// <summary>
    /// Krypton stretches the inner edit to the control height and then pins the caret to its top.
    /// Re-apply a line-height box in the vertical center after that layout pass.
    /// </summary>
    public static void CenterContainedText(KryptonTextBox txt)
    {
        var pending = 0;
        void Apply()
        {
            if (!txt.IsHandleCreated || txt.IsDisposed || txt.Multiline)
                return;
            var inner = txt.TextBox;
            if (inner.IsDisposed)
                return;
            // Inset must clear Width=2 + Rounding so the top stroke is never covered (U-gap).
            var inset = 10;
            var line = Math.Max(inner.Font.Height + 4, 18);
            var limit = Math.Max(16, txt.ClientSize.Height - inset * 2);
            if (line > limit)
                line = limit;
            var y = Math.Max(inset, (txt.ClientSize.Height - line) / 2);
            var w = Math.Max(8, txt.ClientSize.Width - inset * 2);
            if (Math.Abs(inner.Top - y) <= 1 && Math.Abs(inner.Height - line) <= 2
                && Math.Abs(inner.Left - inset) <= 1
                && Math.Abs(inner.Width - w) <= 2)
                return;
            txt.SuspendLayout();
            try
            {
                inner.SetBounds(inset, y, w, line);
            }
            finally
            {
                // Without this the box keeps its old width when the page narrows, and its right edge is cut off.
                txt.ResumeLayout(false);
            }
        }

        void Schedule()
        {
            if (!txt.IsHandleCreated || pending > 0)
                return;
            pending = 1;
            txt.BeginInvoke(() =>
            {
                pending = 0;
                Apply();
            });
        }

        txt.HandleCreated += (_, _) => Schedule();
        txt.Layout += (_, _) => Schedule();
    }

    private static void FitButtonWidth(KryptonButton btn)
    {
        if (btn.Dock is DockStyle.Fill or DockStyle.Top or DockStyle.Bottom)
            return;

        var font = btn.StateCommon.Content.ShortText.Font;
        if (font is null || string.IsNullOrEmpty(btn.Text))
            return;

        var pad = btn.StateCommon.Content.Padding;
        // Measured Cairo width plus the button's own padding and a small inset so the last letter stays inside.
        var needed = TextWidth(btn.Text, font) + pad.Horizontal + 88;
        btn.MinimumSize = new Size(Math.Max(btn.MinimumSize.Width, needed), Math.Max(btn.MinimumSize.Height, btn.Height));
        if (btn.Width < needed)
            btn.Width = needed;
    }

    private static int TextWidth(string text, Font font)
    {
        var renderer = TextRenderer.MeasureText(
            text,
            font,
            new Size(short.MaxValue, short.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;

        float drawn = renderer;
        try
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            g.PageUnit = GraphicsUnit.Pixel;
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            drawn = g.MeasureString(text, font, int.MaxValue, format).Width;
        }
        catch
        {
            drawn = renderer;
        }

        return (int)Math.Ceiling(Math.Max(renderer, drawn));
    }

    public static void StyleSidebarButton(KryptonButton btn, bool active)
    {
        var bg = active ? Primary : SidebarBg;
        var hover = active ? PrimaryDark : SidebarHover;
        btn.Cursor = Cursors.Hand;
        btn.ButtonStyle = ButtonStyle.Custom1;
        btn.OverrideDefault.Back.Color1 = bg;
        btn.OverrideDefault.Back.Color2 = bg;
        btn.OverrideDefault.Border.Width = 0;

        btn.StateCommon.Back.Color1 = bg;
        btn.StateCommon.Back.Color2 = bg;
        btn.StateCommon.Border.Width = 0;
        btn.StateCommon.Border.Rounding = 8;
        btn.StateCommon.Content.Padding = new Padding(12, 0, 14, 0);
        btn.StateCommon.Content.ShortText.TextH = PaletteRelativeAlign.Near;
        btn.StateCommon.Content.ShortText.Color1 = active ? Color.White : Color.FromArgb(203, 213, 225);
        btn.StateCommon.Content.ShortText.Font = active ? FontBold(10.5f) : FontRegular(10.5f);

        btn.StateTracking.Back.Color1 = hover;
        btn.StateTracking.Back.Color2 = hover;
        btn.StateTracking.Content.ShortText.Color1 = Color.White;

        btn.StatePressed.Back.Color1 = hover;
        btn.StatePressed.Back.Color2 = hover;
    }

    public static void StyleTextBox(KryptonTextBox txt, float fontSize = 10f)
    {
        fontSize = Math.Max(fontSize, 10.5f);
        var font = FontRegular(fontSize);
        // Extra height so Width=2 borders on all four sides stay inside the control bounds.
        var height = GlyphHeight(font) + 22;
        ApplyInputBorder(txt.StateCommon.Border, InputBorder);
        ApplyInputBorder(txt.StateNormal.Border, InputBorder);
        ApplyInputBorder(txt.StateActive.Border, Primary);
        ApplyInputBorder(txt.StateDisabled.Border, InputBorder);
        txt.StateCommon.Back.Color1 = Color.White;
        txt.StateDisabled.Back.Color1 = Color.FromArgb(241, 245, 249);
        txt.StateCommon.Content.Font = font;
        txt.StateCommon.Content.Color1 = TextPrimary;
        txt.StateDisabled.Content.Color1 = TextMuted;
        // Without its own font the hint falls back to a tiny slanted one that is hard to read in Arabic.
        txt.CueHint.Font = font;
        txt.CueHint.Color1 = TextMuted;
        // Symmetric padding insets the inner edit so it cannot cover any border edge.
        txt.StateCommon.Content.Padding = new Padding(12, 8, 12, 8);
        txt.AlwaysActive = false;
        txt.MinimumSize = new Size(Math.Max(txt.MinimumSize.Width, 72), height);
        if (txt.Height < height)
            txt.Height = height;
    }

    public static void StyleCombo(KryptonComboBox combo, float fontSize = 10f)
    {
        fontSize = Math.Max(fontSize, 10.5f);
        var font = FontRegular(fontSize);
        var height = GlyphHeight(font) + 16;
        ApplyInputBorder(combo.StateCommon.ComboBox.Border, InputBorder);
        ApplyInputBorder(combo.StateNormal.ComboBox.Border, InputBorder);
        ApplyInputBorder(combo.StateActive.ComboBox.Border, Primary);
        ApplyInputBorder(combo.StateDisabled.ComboBox.Border, InputBorder);
        combo.StateCommon.ComboBox.Back.Color1 = Color.White;
        combo.StateCommon.ComboBox.Content.Font = font;
        combo.StateCommon.ComboBox.Content.Color1 = TextPrimary;
        // The arrow has its own space on the left.
        combo.StateCommon.ComboBox.Content.Padding = new Padding(6, 6, 12, 6);
        combo.StateCommon.Item.Content.ShortText.Font = font;
        ArabicDropDown.Attach(combo);
        combo.AlwaysActive = false;
        combo.MinimumSize = new Size(Math.Max(combo.MinimumSize.Width, 120), height);
        if (combo.Height < height)
            combo.Height = height;
    }

    /// <summary>Widen a drop-down so the longest item, padding, and arrow stay fully visible.</summary>
    public static void FitCombo(KryptonComboBox combo)
    {
        var font = combo.StateCommon.ComboBox.Content.Font ?? FontRegular(10.5f);
        var textW = 0;
        foreach (var item in combo.Items)
            textW = Math.Max(textW, TextWidth(item?.ToString() ?? "", font));
        if (!string.IsNullOrEmpty(combo.Text))
            textW = Math.Max(textW, TextWidth(combo.Text, font));
        var pad = combo.StateCommon.ComboBox.Content.Padding;
        var width = Math.Max(120, textW + pad.Horizontal + 40);
        combo.MinimumSize = new Size(Math.Max(combo.MinimumSize.Width, width), combo.MinimumSize.Height);
        if (combo.Width < width)
            combo.Width = width;
        combo.DropDownWidth = Math.Max(combo.DropDownWidth, width);
    }

    private static void ApplyInputBorder(PaletteBorder border, Color color)
    {
        border.Color1 = color;
        border.Color2 = color;
        // Width 2 keeps the top stroke visible with rounded corners (1px often looks like an open U).
        border.Width = 2;
        border.Rounding = 8;
        border.Draw = InheritBool.True;
        border.DrawBorders = PaletteDrawBorders.All;
        border.ColorStyle = PaletteColorStyle.Solid;
        border.GraphicsHint = PaletteGraphicsHint.None;
    }

    /// <summary>
    /// Hide Krypton’s own border when a parent shell already draws an equal frame.
    /// </summary>
    public static void HideInputBorder(KryptonTextBox txt)
    {
        static void Clear(PaletteBorder border)
        {
            border.Draw = InheritBool.False;
            border.Width = 0;
            border.DrawBorders = PaletteDrawBorders.None;
        }

        Clear(txt.StateCommon.Border);
        Clear(txt.StateNormal.Border);
        Clear(txt.StateActive.Border);
        Clear(txt.StateDisabled.Border);
        txt.StateCommon.Content.Padding = new Padding(10, 6, 10, 6);
    }

    public static void StyleNumeric(KryptonNumericUpDown input, float fontSize = 10f)
    {
        fontSize = Math.Max(fontSize, 10.5f);
        var font = FontRegular(fontSize);
        var height = GlyphHeight(font) + 16;
        input.RightToLeft = RightToLeft.No;
        input.StateCommon.Back.Color1 = Color.White;
        input.StateCommon.Border.Color1 = BorderColor;
        input.StateCommon.Border.Color2 = BorderColor;
        input.StateCommon.Border.Rounding = 8;
        input.StateCommon.Border.Width = 1;
        input.StateCommon.Content.Font = font;
        input.StateCommon.Content.Color1 = TextPrimary;
        input.TextAlign = HorizontalAlignment.Center;
        input.StateCommon.Content.Padding = new Padding(8, 4, 8, 2);
        input.StateActive.Border.Color1 = Primary;
        input.StateActive.Border.Color2 = Primary;
        input.MinimumSize = new Size(Math.Max(input.MinimumSize.Width, 72), height);
        if (input.Height < height)
            input.Height = height;
    }

    /// <summary>
    /// A number field that looks like the text boxes and combos beside it: same border, value on the right,
    /// spinner on the left, both centred vertically.
    /// </summary>
    public static void StyleNumericField(KryptonNumericUpDown input)
    {
        StyleNumeric(input);
        ApplyInputBorder(input.StateCommon.Border, InputBorder);
        ApplyInputBorder(input.StateNormal.Border, InputBorder);
        ApplyInputBorder(input.StateActive.Border, Primary);
        ApplyInputBorder(input.StateDisabled.Border, InputBorder);
        input.AlwaysActive = false;
        foreach (var content in new[] { input.StateCommon.Content, input.StateNormal.Content, input.StateActive.Content, input.StateDisabled.Content })
            content.TextH = PaletteRelativeAlign.Far;

        var pinning = false;
        void Pin()
        {
            if (pinning || input.IsDisposed)
                return;
            pinning = true;
            var inner = input.NumericUpDown;
            if (inner.RightToLeft != RightToLeft.No)
                inner.RightToLeft = RightToLeft.No;
            if (inner.UpDownAlign != LeftRightAlignment.Left)
                inner.UpDownAlign = LeftRightAlignment.Left;
            if (inner.TextAlign != HorizontalAlignment.Right)
                inner.TextAlign = HorizontalAlignment.Right;
            // The inner box is as tall as one line and Krypton pins it to the top.
            var top = Math.Max(2, (input.Height - inner.Height) / 2);
            var bounds = new Rectangle(10, top, Math.Max(8, input.Width - 22), inner.Height);
            if (inner.Bounds != bounds)
            {
                // Suspended: Krypton would answer the move with a layout that puts the box back, without end.
                input.SuspendLayout();
                inner.Bounds = bounds;
                input.ResumeLayout(false);
            }
            pinning = false;
        }

        // After Krypton has placed the inner box itself.
        var pending = false;
        void Schedule()
        {
            if (pending || !input.IsHandleCreated)
                return;
            pending = true;
            input.BeginInvoke(() =>
            {
                pending = false;
                Pin();
            });
        }

        input.Layout += (_, _) => Schedule();
        input.HandleCreated += (_, _) => Schedule();
        Pin();
    }

    public static void StyleCheck(KryptonCheckBox check, float fontSize = 9.5f)
    {
        fontSize = Math.Max(fontSize, 10.5f);
        var font = FontRegular(fontSize);
        check.StateCommon.ShortText.Font = font;
        check.StateCommon.ShortText.Color1 = TextPrimary;
        check.StateCommon.ShortText.Trim = PaletteTextTrim.Character;
        check.StateCommon.ShortText.TextH = PaletteRelativeAlign.Far;
        check.StateCommon.ShortText.TextV = PaletteRelativeAlign.Center;
        check.StateNormal.ShortText.Color1 = TextPrimary;
        check.StateNormal.ShortText.Trim = PaletteTextTrim.Character;
        check.StateNormal.ShortText.TextH = PaletteRelativeAlign.Far;
        check.Padding = new Padding(4, 2, 4, 2);
    }

    public static void StyleDataGrid(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.ReadOnly = true;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.RowHeadersVisible = false;
        // Fill squeezes Arabic; prefer measured widths + horizontal scroll (see FitArabicGridColumns).
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ScrollBars = GridScrollBars(grid);
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = BorderColor;
        // Extra vertical room — Cairo/Arabic glyphs clip at 48/52 with Krypton padding.
        grid.ColumnHeadersHeight = 58;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.RowTemplate.Height = 54;

        grid.StateCommon.Background.Color1 = Color.White;
        grid.StateCommon.DataCell.Back.Color1 = Color.White;
        grid.StateCommon.DataCell.Content.Font = FontRegular(10.5f);
        grid.StateCommon.DataCell.Content.Color1 = TextPrimary;
        grid.StateCommon.DataCell.Content.Padding = new Padding(12, 8, 12, 8);

        grid.StateCommon.HeaderColumn.Back.Color1 = Color.FromArgb(248, 250, 252);
        grid.StateCommon.HeaderColumn.Back.Color2 = Color.FromArgb(248, 250, 252);
        grid.StateCommon.HeaderColumn.Content.Font = FontBold(10.5f);
        grid.StateCommon.HeaderColumn.Content.Color1 = TextMuted;
        grid.StateCommon.HeaderColumn.Content.Padding = new Padding(10, 8, 10, 8);
        grid.StateCommon.HeaderColumn.Border.Color1 = BorderColor;

        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        // With RightToLeft=Yes: Near = بداية القراءة العربية (يمين الشاشة).
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.DefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
        grid.DefaultCellStyle.SelectionBackColor = PrimaryLight;
        grid.DefaultCellStyle.SelectionForeColor = TextPrimary;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        // Columns made from bound fields take the field name, which cannot hold a space.
        grid.ColumnAdded += (_, e) =>
        {
            if (e.Column.HeaderText.Contains('_'))
                e.Column.HeaderText = e.Column.HeaderText.Replace('_', ' ');
        };
        // Every table copies the same way. Added on first use, when a screen with its own menu has already set it.
        // (Krypton tables do not raise HandleCreated.)
        void OfferCopy(object? sender, EventArgs e)
        {
            grid.Enter -= OfferCopy;
            grid.MouseEnter -= OfferCopy;
            if (grid.ContextMenuStrip is null)
                Controls.GridCopyHelper.Attach(grid);
        }
        grid.Enter += OfferCopy;
        grid.MouseEnter += OfferCopy;
    }

    /// <summary>Esc closes a window that has no cancel button to point at.</summary>
    public static void CloseOnEscape(Form form)
    {
        var escape = new Button();
        escape.Click += (_, _) => form.Close();
        form.CancelButton = escape;
        form.Disposed += (_, _) => escape.Dispose();
    }

    /// <summary>
    /// Sets Arabic-safe MinimumWidth + FillWeight. Keeps AutoSize Fill; horizontal scroll
    /// appears only when mins exceed width. Grids on a scrolling page keep horizontal-only scrolling.
    /// (Fixed AutoSize=None widths previously broke inventory scrolling.)
    /// </summary>
    public static void FitArabicGridColumns(KryptonDataGridView grid, int maxColWidth = 360)
    {
        if (grid.Columns.Count == 0)
            return;

        grid.ScrollBars = GridScrollBars(grid);
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;

        var headerFont = grid.ColumnHeadersDefaultCellStyle.Font
            ?? grid.StateCommon.HeaderColumn.Content.Font
            ?? FontBold(10.5f);
        var cellFont = grid.DefaultCellStyle.Font
            ?? grid.StateCommon.DataCell.Content.Font
            ?? FontRegular(10.5f);

        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        foreach (DataGridViewColumn col in grid.Columns)
        {
            if (!col.Visible || col.Name == RowNumberColumn)
                continue;

            var headerW = TextRenderer.MeasureText(col.HeaderText ?? "", headerFont, Size.Empty, flags).Width + 40;
            var contentW = headerW;
            // Sample up to 40 rows so Refresh stays fast on large catalogs.
            var sampled = 0;
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow)
                    continue;
                if (sampled++ >= 40)
                    break;
                var text = row.Cells[col.Index].FormattedValue?.ToString() ?? "";
                if (text.Length == 0)
                    continue;
                var w = TextRenderer.MeasureText(text, cellFont, Size.Empty, flags).Width + 40;
                if (w > contentW)
                    contentW = w;
            }

            var needed = Math.Clamp(contentW, 80, Math.Max(80, maxColWidth));
            col.MinimumWidth = needed;
            col.FillWeight = needed;
            col.Resizable = DataGridViewTriState.True;
        }
    }

    public const string RowNumberColumn = "RowNo";

    /// <summary>Narrow fixed-width column that numbers the entered items, so the last number is their count.</summary>
    public static void AddRowNumberColumn(DataGridView grid)
    {
        var column = grid.Columns[grid.Columns.Add(RowNumberColumn, "#")];
        column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        column.MinimumWidth = 64;
        column.Width = 64;
        column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        column.ReadOnly = true;
        column.Resizable = DataGridViewTriState.False;
        column.SortMode = DataGridViewColumnSortMode.NotSortable;
        // Cells draw their line on the left only, which leaves the right edge of the table open.
        grid.Paint += (_, e) =>
        {
            if (grid.HorizontalScrollingOffset != 0)
                return;
            var bottom = grid.ColumnHeadersHeight + grid.Rows.GetRowsHeight(DataGridViewElementStates.Displayed);
            using var pen = new Pen(BorderColor);
            e.Graphics.DrawLine(pen, grid.ClientSize.Width - 1, 0, grid.ClientSize.Width - 1, bottom - 1);
        };
    }

    /// <summary>Rows every table must show at once when it has that many records.</summary>
    public const int MinVisibleGridRows = 10;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridView, object> HorizontalOnlyGrids = new();

    /// <summary>
    /// The grid keeps horizontal scrolling only; its page scrolls vertically instead.
    /// Later <see cref="FitArabicGridColumns"/> calls keep this choice.
    /// </summary>
    public static void UseHorizontalGridScroll(DataGridView grid)
    {
        Controls.GridRowFollower.Attach(grid);
        HorizontalOnlyGrids.AddOrUpdate(grid, HorizontalOnlyGrids);
        grid.ScrollBars = ScrollBars.Horizontal;
    }

    public static bool UsesHorizontalGridScroll(DataGridView grid) =>
        HorizontalOnlyGrids.TryGetValue(grid, out _);

    public static ScrollBars GridScrollBars(DataGridView grid) =>
        UsesHorizontalGridScroll(grid) ? ScrollBars.Horizontal : ScrollBars.Both;

    /// <summary>Header + <paramref name="rows"/> rows at the grid's own row height, plus any pager below it.</summary>
    public static int GridHeightForRows(DataGridView grid, int rows, int pagerHeight = 0) =>
        GridChromeHeight(grid) + Math.Max(0, rows) * grid.RowTemplate.Height + Math.Max(0, pagerHeight);

    /// <summary>Height that shows <see cref="MinVisibleGridRows"/> complete rows plus any pager below it.</summary>
    public static int MinimumGridHeight(DataGridView grid, int pagerHeight = 0) =>
        GridHeightForRows(grid, MinVisibleGridRows, pagerHeight);

    /// <summary>Height that shows every row currently in the grid (one page when paged), using real row heights.</summary>
    public static int GridHeightForContent(DataGridView grid) =>
        GridChromeHeight(grid) + grid.Rows.GetRowsHeight(DataGridViewElementStates.Visible);

    private static int GridChromeHeight(DataGridView grid)
    {
        var header = grid.ColumnHeadersVisible ? grid.ColumnHeadersHeight : 0;
        var border = grid.IsHandleCreated ? Math.Max(0, grid.Height - grid.ClientSize.Height) : grid.BorderStyle == BorderStyle.None ? 0 : 2;
        return header + border + HorizontalScrollReserve(grid) + 1;
    }

    private static int HorizontalScrollReserve(DataGridView grid)
    {
        if (grid.ScrollBars is not (ScrollBars.Horizontal or ScrollBars.Both))
            return 0;
        var columnsW = grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)
                       + (grid.RowHeadersVisible ? grid.RowHeadersWidth : 0);
        var hBarShown = grid.Controls.OfType<HScrollBar>().Any(bar => bar.Visible);
        return hBarShown || columnsW > grid.ClientSize.Width ? SystemInformation.HorizontalScrollBarHeight : 0;
    }

    public static Panel CreateCardPanel(Padding? padding = null)
    {
        return new RoundedCardPanel
        {
            Padding = padding ?? new Padding(16)
        };
    }

    /// <summary>One-line figure above a list: the name on the right and its value beside it, so the list keeps the height.</summary>
    public static (Panel Card, Label ValueLabel) CreateKpiStrip(string title)
    {
        var titleFont = FontRegular(10.5f);
        var valueFont = FontHeading(13f);
        var card = CreateCardPanel(new Padding(12, 4, 24, 4));
        card.Height = GlyphHeight(valueFont) + 20;
        card.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(Primary);
            e.Graphics.FillRectangle(brush, new Rectangle(card.Width - 14, 10, 4, Math.Max(8, card.Height - 20)));
        };
        var value = new Label { Text = "0", Font = valueFont, ForeColor = TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, UseCompatibleTextRendering = false };
        var name = new Label
        {
            Text = title, Font = titleFont, ForeColor = TextMuted, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight,
            UseCompatibleTextRendering = false, Width = TextRenderer.MeasureText(title, titleFont).Width + 20
        };
        card.Controls.Add(value);
        card.Controls.Add(name);
        return (card, value);
    }

    public static (Panel Card, Label ValueLabel, Label SubLabel) CreateKpiCard(string title, string initialValue, string subtitle, Color accentColor)
    {
        _ = accentColor;
        var titleFont = FontRegular(10.5f);
        var valueFont = FontHeading(16f);
        var subFont = FontRegular(10.5f);
        var titleH = titleFont.Height + 6;
        var valueH = valueFont.Height + 8;
        var subH = subFont.Height + 6;
        var card = CreateCardPanel(new Padding(18, 12, 22, 12));
        card.Height = titleH + valueH + subH + 28;

        card.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var bar = new Rectangle(card.Width - 14, 16, 4, Math.Max(8, card.Height - 32));
            using var brush = new SolidBrush(Primary);
            e.Graphics.FillRectangle(brush, bar);
        };

        var titleLbl = new Label
        {
            Text = title,
            Font = titleFont,
            ForeColor = TextMuted,
            Dock = DockStyle.Top,
            Height = titleH,
            TextAlign = ContentAlignment.MiddleRight
        };

        var valLbl = new Label
        {
            Text = initialValue,
            Font = valueFont,
            ForeColor = TextPrimary,
            Dock = DockStyle.Top,
            Height = valueH,
            TextAlign = ContentAlignment.MiddleRight
        };

        var subLbl = new Label
        {
            Text = subtitle,
            Font = subFont,
            ForeColor = PrimaryDark,
            Dock = DockStyle.Bottom,
            Height = subH,
            TextAlign = ContentAlignment.MiddleRight
        };

        card.Controls.Add(subLbl);
        card.Controls.Add(valLbl);
        card.Controls.Add(titleLbl);

        return (card, valLbl, subLbl);
    }
}

public sealed class RoundedCardPanel : Panel
{
    public RoundedCardPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = AppTheme.CardBg;
        RightToLeft = RightToLeft.Yes;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        // Fill the full client with card color first so child Arabic text is never
        // painted over the canvas wedges of a rounded cutout (which looked like clipping).
        g.Clear(AppTheme.CardBg);
        var rect = CardRect();
        if (rect.Width < 8 || rect.Height < 8) return;
        // Soft outer ring matching the canvas so the card still reads as rounded.
        var parentBg = Parent?.BackColor ?? AppTheme.CanvasBg;
        using var outside = new Region(new Rectangle(0, 0, Width, Height));
        using var path = SidebarNavItem.Rounded(rect, AppTheme.Radius);
        using var inside = new Region(path);
        outside.Exclude(inside);
        using var brush = new SolidBrush(parentBg);
        g.FillRegion(brush, outside);
        using var fill = new SolidBrush(AppTheme.CardBg);
        g.FillPath(fill, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var rect = CardRect();
        if (rect.Width >= 8 && rect.Height >= 8)
        {
            using var path = SidebarNavItem.Rounded(rect, AppTheme.Radius);
            using var pen = new Pen(AppTheme.BorderColor);
            g.DrawPath(pen, path);
        }
        base.OnPaint(e);
    }

    private Rectangle CardRect() => new(1, 1, Math.Max(0, Width - 3), Math.Max(0, Height - 3));
}
