using Krypton.Toolkit;

namespace Pharmacy.Desktop.Theme;

/// <summary>
/// Pill-style page switcher built on Krypton buttons, used instead of the classic WinForms tab strip.
/// </summary>
public sealed class PharmacyTabHost : UserControl
{
    private readonly Panel _barHost;
    private readonly FlowLayoutPanel _bar;
    private readonly Panel _body;
    private readonly List<(KryptonButton Button, Control Page)> _pages = [];
    private readonly bool _emphasized;
    private readonly int _tabHeight;
    private int _selected;

    private Func<int, int, bool>? _beforeSelect;

    /// <summary>Return false from the callback to keep the current page.</summary>
    public void SetBeforeSelect(Func<int, int, bool> guard) => _beforeSelect = guard;

    public PharmacyTabHost(bool emphasized = false)
    {
        _emphasized = emphasized;
        _tabHeight = emphasized ? Math.Max(40, AppTheme.InputHeight(10.5f) - 4) : 36;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        // Keep the host LTR so Dock.Right on the strip is physical right (RTL content pages still set Yes).
        RightToLeft = RightToLeft.No;

        _barHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = _tabHeight + (_emphasized ? 10 : 14),
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 4, 0, 4),
            RightToLeft = RightToLeft.No
        };

        _bar = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0),
            Margin = new Padding(0),
            RightToLeft = RightToLeft.No
        };
        _barHost.Controls.Add(_bar);

        _body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, _emphasized ? 4 : 8, 0, 0),
            RightToLeft = RightToLeft.Yes
        };

        Controls.Add(_body);
        Controls.Add(_barHost);
    }

    public void AddPage(string title, Control page)
    {
        var font = AppTheme.FontBold(10.5f);
        var width = Math.Clamp(TextRenderer.MeasureText(title, font).Width + (_emphasized ? 40 : 36), 120, 280);
        var button = new KryptonButton
        {
            Text = title,
            Size = new Size(width, _tabHeight),
            // Physical-left margin only: spaces tabs apart while the rightmost hugs the strip edge.
            Margin = new Padding(8, 0, 0, 0),
            RightToLeft = RightToLeft.No
        };
        var index = _pages.Count;
        button.Click += (_, _) => Select(index);

        page.Dock = DockStyle.Fill;
        page.Visible = false;
        page.RightToLeft = RightToLeft.Yes;

        _pages.Add((button, page));
        _bar.Controls.Add(button);
        _body.Controls.Add(page);

        if (_pages.Count == 1)
            Select(0);
        else
            PaintTab(button, false);
    }

    public void SelectPage(int index) => Select(index);

    private void Select(int index)
    {
        if (index < 0 || index >= _pages.Count)
            return;
        if (index != _selected && _beforeSelect is not null && !_beforeSelect(_selected, index))
            return;

        _selected = index;
        for (var i = 0; i < _pages.Count; i++)
        {
            var (button, page) = _pages[i];
            var active = i == index;
            page.Visible = active;
            PaintTab(button, active);
            if (active)
                page.BringToFront();
        }
    }

    private void PaintTab(KryptonButton button, bool active)
    {
        if (!_emphasized)
        {
            if (active)
                AppTheme.StylePrimaryButton(button, 10f);
            else
                AppTheme.StyleSecondaryButton(button, 10f);
            return;
        }

        var back = active ? AppTheme.Primary : Color.White;
        var border = active ? AppTheme.PrimaryDark : AppTheme.BorderColor;
        var fg = active ? Color.White : AppTheme.TextPrimary;
        var font = AppTheme.FontBold(10.5f);
        button.Cursor = Cursors.Hand;
        button.RightToLeft = RightToLeft.No;
        ApplyRedirect(button.StateCommon, back, border, fg, font, active);
        Apply(button.StateNormal, back, border, fg, font, active);
        ApplyRedirect(button.OverrideDefault, back, border, fg, font, active);
        var hover = active ? AppTheme.PrimaryDark : AppTheme.PrimaryLight;
        var hoverFg = active ? Color.White : AppTheme.PrimaryDark;
        Apply(button.StateTracking, hover, active ? AppTheme.PrimaryDark : AppTheme.Primary, hoverFg, font, active);
        Apply(button.StatePressed, hover, border, hoverFg, font, active);
    }

    private static void ApplyRedirect(PaletteTripleRedirect state, Color back, Color border, Color fg, Font font, bool active)
    {
        state.Back.Color1 = back;
        state.Back.Color2 = back;
        state.Border.Color1 = border;
        state.Border.Color2 = border;
        state.Border.Width = active ? 2 : 1;
        state.Border.Rounding = 8;
        state.Border.DrawBorders = PaletteDrawBorders.All;
        state.Content.ShortText.Color1 = fg;
        state.Content.ShortText.Font = font;
        state.Content.ShortText.TextH = PaletteRelativeAlign.Center;
        state.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        state.Content.Padding = new Padding(12, 2, 12, 2);
    }

    private static void Apply(PaletteTriple state, Color back, Color border, Color fg, Font font, bool active)
    {
        state.Back.Color1 = back;
        state.Back.Color2 = back;
        state.Border.Color1 = border;
        state.Border.Color2 = border;
        state.Border.Width = active ? 2 : 1;
        state.Border.Rounding = 8;
        state.Border.DrawBorders = PaletteDrawBorders.All;
        state.Content.ShortText.Color1 = fg;
        state.Content.ShortText.Font = font;
        state.Content.ShortText.TextH = PaletteRelativeAlign.Center;
        state.Content.ShortText.TextV = PaletteRelativeAlign.Center;
        state.Content.Padding = new Padding(12, 2, 12, 2);
    }
}
