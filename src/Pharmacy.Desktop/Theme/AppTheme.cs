using System.Drawing.Text;
using Krypton.Toolkit;

namespace Pharmacy.Desktop.Theme;

public static class AppTheme
{
    public static readonly Color Primary = Color.FromArgb(13, 148, 136);       // Teal 600
    public static readonly Color PrimaryDark = Color.FromArgb(15, 118, 110);   // Teal 700
    public static readonly Color PrimaryLight = Color.FromArgb(204, 251, 241); // Teal 100
    public static readonly Color SidebarBg = Color.FromArgb(15, 23, 42);       // Slate 900
    public static readonly Color SidebarHover = Color.FromArgb(30, 41, 59);    // Slate 800
    public static readonly Color CanvasBg = Color.FromArgb(241, 245, 249);     // Slate 100
    public static readonly Color CardBg = Color.White;
    public static readonly Color BorderColor = Color.FromArgb(226, 232, 240);  // Slate 200
    public static readonly Color TextPrimary = Color.FromArgb(15, 23, 42);
    public static readonly Color TextMuted = Color.FromArgb(71, 85, 105);

    public static readonly Color Success = Color.FromArgb(22, 163, 74);
    public static readonly Color Warning = Color.FromArgb(217, 119, 6);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
    public static readonly Color Info = Color.FromArgb(2, 132, 199);
    public static readonly Color SidebarText = Color.FromArgb(226, 232, 240);
    public static readonly Color SidebarMuted = Color.FromArgb(148, 163, 184);

    public const int SpaceXs = 4;
    public const int SpaceSm = 8;
    public const int SpaceMd = 16;
    public const int SpaceLg = 24;
    public const int SpaceXl = 32;
    public const int Radius = 12;

    public static string FontFamilyName { get; } = DetectBestArabicFont();

    public static Font FontRegular(float size = 10f) => new(FontFamilyName, size, FontStyle.Regular);
    public static Font FontBold(float size = 10f) => new(FontFamilyName, size, FontStyle.Bold);
    public static Font FontHeading(float size = 15f) => new(FontFamilyName, size, FontStyle.Bold);

    private static string DetectBestArabicFont()
    {
        try
        {
            using var fonts = new InstalledFontCollection();
            var names = fonts.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (names.Contains("Cairo")) return "Cairo";
            if (names.Contains("Tajawal")) return "Tajawal";
            if (names.Contains("Segoe UI")) return "Segoe UI";
        }
        catch
        {
            // Fallback below
        }
        return "Tahoma";
    }

    public static void ApplyGlobalKryptonPalette(KryptonManager manager)
    {
        manager.GlobalPaletteMode = PaletteMode.Office2010Silver;
    }

    public static void ConfigureRtlForm(KryptonForm form)
    {
        form.RightToLeft = RightToLeft.Yes;
        form.RightToLeftLayout = true;
        form.Font = FontRegular(10f);
        form.BackColor = CanvasBg;
        if (form.StateCommon is not null)
        {
            form.StateCommon.Back.Color1 = CanvasBg;
            form.StateCommon.Header.Back.Color1 = SidebarBg;
            form.StateCommon.Header.Back.Color2 = SidebarBg;
            form.StateCommon.Header.Content.ShortText.Color1 = Color.White;
            form.StateCommon.Header.Content.ShortText.Font = FontBold(10.5f);
            form.StateCommon.Border.Color1 = SidebarBg;
        }
    }

    public static void StylePrimaryButton(KryptonButton btn, float fontSize = 10f)
    {
        StyleSolidButton(btn, Primary, PrimaryDark, Color.White, fontSize);
    }

    public static void StyleSuccessButton(KryptonButton btn, float fontSize = 10f)
    {
        StyleSolidButton(btn, Success, Color.FromArgb(21, 128, 61), Color.White, fontSize);
    }

    public static void StyleDangerButton(KryptonButton btn, float fontSize = 10f)
    {
        StyleSolidButton(btn, Danger, Color.FromArgb(185, 28, 28), Color.White, fontSize);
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
        btn.StateCommon.Border.Rounding = 6;
        btn.StateCommon.Border.Width = 1;
        btn.StateCommon.Content.ShortText.Color1 = TextPrimary;
        btn.StateCommon.Content.ShortText.Font = FontBold(fontSize);

        btn.StateTracking.Back.Color1 = Color.FromArgb(248, 250, 252);
        btn.StateTracking.Back.Color2 = Color.FromArgb(248, 250, 252);
        btn.StateTracking.Border.Color1 = Primary;
        btn.StateTracking.Border.Color2 = Primary;
        btn.StateTracking.Content.ShortText.Color1 = PrimaryDark;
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
        btn.StateCommon.Border.Rounding = 6;
        btn.StateCommon.Border.Width = 1;
        btn.StateCommon.Content.ShortText.Color1 = fg;
        btn.StateCommon.Content.ShortText.Font = FontBold(fontSize);

        btn.StateTracking.Back.Color1 = hoverBg;
        btn.StateTracking.Back.Color2 = hoverBg;
        btn.StateTracking.Border.Color1 = hoverBg;
        btn.StateTracking.Border.Color2 = hoverBg;
        btn.StateTracking.Content.ShortText.Color1 = fg;

        btn.StatePressed.Back.Color1 = hoverBg;
        btn.StatePressed.Back.Color2 = hoverBg;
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
        txt.StateCommon.Back.Color1 = Color.White;
        txt.StateCommon.Border.Color1 = BorderColor;
        txt.StateCommon.Border.Color2 = BorderColor;
        txt.StateCommon.Border.Rounding = 6;
        txt.StateCommon.Border.Width = 1;
        txt.StateCommon.Content.Font = FontRegular(fontSize);
        txt.StateCommon.Content.Color1 = TextPrimary;
        txt.StateActive.Border.Color1 = Primary;
        txt.StateActive.Border.Color2 = Primary;
        txt.StateActive.Border.Width = 1;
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
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = BorderColor;
        grid.ColumnHeadersHeight = 40;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.RowTemplate.Height = 36;

        grid.StateCommon.Background.Color1 = Color.White;
        grid.StateCommon.DataCell.Back.Color1 = Color.White;
        grid.StateCommon.DataCell.Content.Font = FontRegular(9.5f);
        grid.StateCommon.DataCell.Content.Color1 = TextPrimary;
        grid.StateCommon.DataCell.Content.Padding = new Padding(6, 4, 6, 4);

        grid.StateCommon.HeaderColumn.Back.Color1 = Color.FromArgb(248, 250, 252);
        grid.StateCommon.HeaderColumn.Back.Color2 = Color.FromArgb(248, 250, 252);
        grid.StateCommon.HeaderColumn.Content.Font = FontBold(9.5f);
        grid.StateCommon.HeaderColumn.Content.Color1 = TextMuted;
        grid.StateCommon.HeaderColumn.Border.Color1 = BorderColor;

        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        grid.DefaultCellStyle.SelectionBackColor = PrimaryLight;
        grid.DefaultCellStyle.SelectionForeColor = TextPrimary;
    }

    public static Panel CreateCardPanel(Padding? padding = null)
    {
        var panel = new Panel
        {
            BackColor = CardBg,
            Padding = padding ?? new Padding(16),
            RightToLeft = RightToLeft.Yes
        };
        panel.Paint += (s, e) =>
        {
            if (s is not Panel p) return;
            using var pen = new Pen(BorderColor, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        return panel;
    }

    public static (Panel Card, Label ValueLabel, Label SubLabel) CreateKpiCard(string title, string initialValue, string subtitle, Color accentColor)
    {
        var card = CreateCardPanel(new Padding(16, 14, 16, 14));
        card.Height = 112;

        var accentBar = new Panel
        {
            Dock = DockStyle.Right,
            Width = 5,
            BackColor = accentColor
        };

        var titleLbl = new Label
        {
            Text = title,
            Font = FontRegular(9.5f),
            ForeColor = TextMuted,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleRight
        };

        var valLbl = new Label
        {
            Text = initialValue,
            Font = FontHeading(17f),
            ForeColor = TextPrimary,
            Dock = DockStyle.Top,
            Height = 38,
            TextAlign = ContentAlignment.MiddleRight
        };

        var subLbl = new Label
        {
            Text = subtitle,
            Font = FontRegular(8.5f),
            ForeColor = accentColor,
            Dock = DockStyle.Bottom,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight
        };

        card.Controls.Add(subLbl);
        card.Controls.Add(valLbl);
        card.Controls.Add(titleLbl);
        card.Controls.Add(accentBar);

        return (card, valLbl, subLbl);
    }
}
