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
    private bool _evenTabs;
    private int _selected;

    private Func<int, int, bool>? _beforeSelect;

    /// <summary>Return false from the callback to keep the current page.</summary>
    public void SetBeforeSelect(Func<int, int, bool> guard) => _beforeSelect = guard;

    public int SelectedPage => _selected;
    public int PageCount => _pages.Count;
    public event EventHandler? PageSelected;

    public PharmacyTabHost(bool emphasized = false)
    {
        _emphasized = emphasized;
        _tabHeight = emphasized ? Math.Max(40, AppTheme.InputHeight(10.5f) - 4) : 38;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;

        _barHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = _tabHeight + 14,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 4, 0, 6),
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
        _barHost.Resize += (_, _) => ApplyEvenTabWidths();

        _body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 8, 0, 0),
            RightToLeft = RightToLeft.No
        };

        Controls.Add(_body);
        Controls.Add(_barHost);
    }

    /// <summary>White surface + equal-width tabs for dialogs (no gray leftover strip).</summary>
    public void UseDialogLayout()
    {
        _evenTabs = true;
        BackColor = Color.White;
        _barHost.BackColor = Color.White;
        _bar.BackColor = Color.White;
        _body.BackColor = Color.White;
        _bar.Dock = DockStyle.Fill;
        _bar.AutoSize = false;
        ApplyEvenTabWidths();
    }

    /// <summary>
    /// Keep the pill strip flush to the physical right (Arabic reading start) with even widths.
    /// Call after all <see cref="AddPage"/> calls on main screens (e.g. Settings).
    /// </summary>
    public void AlignTabsForArabic()
    {
        _evenTabs = true;
        _bar.Dock = DockStyle.Fill;
        _bar.AutoSize = false;
        _bar.FlowDirection = FlowDirection.RightToLeft;
        _bar.RightToLeft = RightToLeft.No;
        _barHost.Padding = new Padding(0, 4, 0, 6);
        LayoutArabicTabBar();
    }

    private void LayoutArabicTabBar()
    {
        if (!_evenTabs || _pages.Count == 0 || _barHost.ClientSize.Width <= 0)
            return;

        const int gap = 8;
        var inner = _barHost.ClientSize.Width - _barHost.Padding.Horizontal;
        var totalGap = gap * Math.Max(0, _pages.Count - 1);
        var w = Math.Max(100, (inner - totalGap) / _pages.Count);
        _bar.Width = inner;
        _bar.Height = _barHost.ClientSize.Height - _barHost.Padding.Vertical;
        for (var i = 0; i < _pages.Count; i++)
        {
            var btn = _pages[i].Button;
            btn.Size = new Size(w, _tabHeight);
            // In RTL flow, first page is rightmost; trailing gap on every tab except the last (leftmost).
            btn.Margin = new Padding(i == _pages.Count - 1 ? 0 : gap, 0, 0, 0);
        }
    }

    public void AddPage(string title, Control page)
    {
        var font = AppTheme.FontBold(10.5f);
        var width = Math.Clamp(TextRenderer.MeasureText(title, font).Width + (_emphasized ? 40 : 36), 120, 280);
        var button = new KryptonButton
        {
            Text = "\u200F" + title,
            Size = new Size(width, _tabHeight),
            Margin = new Padding(8, 0, 0, 0),
            RightToLeft = RightToLeft.No
        };
        var index = _pages.Count;
        button.Click += (_, _) => Select(index);

        page.Dock = DockStyle.Fill;
        page.Visible = false;
        page.RightToLeft = RightToLeft.No;

        _pages.Add((button, page));
        _bar.Controls.Add(button);
        _body.Controls.Add(page);

        if (_pages.Count == 1)
            Select(0);
        else
            PaintTab(button, false);

        if (_evenTabs)
            LayoutArabicTabBar();
        else
            ApplyEvenTabWidths();
    }

    public void SelectPage(int index) => Select(index);

    private void ApplyEvenTabWidths()
    {
        if (!_evenTabs || _pages.Count == 0 || _barHost.ClientSize.Width <= 0)
            return;

        if (_evenTabs)
        {
            LayoutArabicTabBar();
            return;
        }

        const int gap = 8;
        var inner = _barHost.ClientSize.Width - _barHost.Padding.Horizontal;
        var totalGap = gap * Math.Max(0, _pages.Count - 1);
        var w = Math.Max(100, (inner - totalGap) / _pages.Count);
        for (var i = 0; i < _pages.Count; i++)
        {
            var btn = _pages[i].Button;
            btn.Size = new Size(w, _tabHeight);
            // Space between pills; last (visual leftmost in RTL flow) keeps 0 trailing gap.
            btn.Margin = new Padding(i == _pages.Count - 1 ? 0 : gap, 0, 0, 0);
        }
    }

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
        PageSelected?.Invoke(this, EventArgs.Empty);
    }

    private void PaintTab(KryptonButton button, bool active)
    {
        // Avoid StylePrimary/Secondary here: FitButtonWidth + Trim.Hide breaks tab labels.
        var back = active ? AppTheme.Primary : Color.White;
        var border = active ? AppTheme.PrimaryDark : AppTheme.BorderColor;
        var fg = active ? Color.White : AppTheme.TextPrimary;
        var font = AppTheme.FontBold(10.5f);
        button.Cursor = Cursors.Hand;
        button.RightToLeft = RightToLeft.No;
        ApplyRedirect(button.StateCommon, back, border, fg, font, active);
        Apply(button.StateNormal, back, border, fg, font, active);
        ApplyRedirect(button.OverrideDefault, back, border, fg, font, active);
        ApplyRedirect(button.OverrideFocus, back, border, fg, font, active);
        var hover = active ? AppTheme.PrimaryDark : AppTheme.PrimaryLight;
        var hoverFg = active ? Color.White : AppTheme.PrimaryDark;
        Apply(button.StateTracking, hover, active ? AppTheme.PrimaryDark : AppTheme.Primary, hoverFg, font, active);
        Apply(button.StatePressed, hover, border, hoverFg, font, active);
        button.Height = _tabHeight;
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
        state.Content.ShortText.Trim = PaletteTextTrim.Character;
        state.Content.Padding = new Padding(12, 6, 12, 6);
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
        state.Content.ShortText.Trim = PaletteTextTrim.Character;
        state.Content.Padding = new Padding(12, 6, 12, 6);
    }
}
