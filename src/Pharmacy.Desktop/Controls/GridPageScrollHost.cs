using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Vertically scrolling page. Grids inside it keep horizontal scrolling only, so the mouse wheel
/// over a grid scrolls the page, and focusing a tall grid does not jump the page to its top edge.
/// </summary>
public class PageScrollPanel : Panel
{
    private const int WheelStep = 120;

    public PageScrollPanel()
    {
        AutoScroll = true;
        DoubleBuffered = true;
        RightToLeft = RightToLeft.No;
    }

    /// <summary>Wheel over <paramref name="grid"/> scrolls this page whenever the grid has no vertical scrollbar.</summary>
    public void ForwardGridWheel(DataGridView grid)
    {
        grid.MouseWheel -= OnGridMouseWheel;
        grid.MouseWheel += OnGridMouseWheel;
    }

    public void ScrollBy(int deltaY)
    {
        if (!VerticalScroll.Visible)
            return;
        var current = -AutoScrollPosition.Y;
        var max = Math.Max(0, DisplayRectangle.Height - ClientSize.Height);
        var next = Math.Clamp(current + deltaY, 0, max);
        if (next == current)
            return;
        AutoScrollPosition = new Point(-AutoScrollPosition.X, next);
        OnScroll(new ScrollEventArgs(ScrollEventType.ThumbPosition, current, next, ScrollOrientation.VerticalScroll));
    }

    protected override Point ScrollToControl(Control activeControl)
    {
        for (var c = activeControl; c is not null && c != this; c = c.Parent)
        {
            if (c is DataGridView)
                return DisplayRectangle.Location;
        }
        return base.ScrollToControl(activeControl);
    }

    private void OnGridMouseWheel(object? sender, MouseEventArgs e)
    {
        if (sender is not DataGridView grid || grid.ScrollBars is ScrollBars.Vertical or ScrollBars.Both)
            return;
        if (e is HandledMouseEventArgs handled)
            handled.Handled = true;
        ScrollBy(-e.Delta * WheelStep / 120);
    }
}

/// <summary>
/// Scrolls a whole screen or dialog body vertically so every tracked grid can show its full page
/// (up to ten rows) without a vertical scrollbar of its own. The wrapped layout keeps its docking
/// and splits; it only receives a taller content panel when the window is too short.
/// </summary>
public sealed class GridPageScrollHost : PageScrollPanel
{
    private const int MaxLayoutPasses = 12;

    private readonly Panel _content;
    private readonly List<DataGridView> _grids = [];
    private bool _layingOut;
    private bool _relayoutQueued;
    private int _minimumContentHeight;

    public GridPageScrollHost()
    {
        Dock = DockStyle.Fill;
        _content = new Panel
        {
            Location = Point.Empty,
            RightToLeft = RightToLeft.No
        };
        Controls.Add(_content);

        // Both fire before a docked page gets its real size; measuring then would only be thrown away.
        HandleCreated += (_, _) => RequestRelayout();
        VisibleChanged += (_, _) => RequestRelayout();
    }

    /// <summary>Panel that holds the scrolling layout. Children may dock inside it as before.</summary>
    public Panel Content => _content;

    public IReadOnlyList<DataGridView> TrackedGrids => _grids;

    /// <summary>Lowest content height, for layouts that need more room than the grids alone.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MinimumContentHeight
    {
        get => _minimumContentHeight;
        set
        {
            _minimumContentHeight = Math.Max(0, value);
            RelayoutNow();
        }
    }

    /// <summary>
    /// Moves every child of <paramref name="owner"/> except <paramref name="pinned"/> into a new scroll host.
    /// Pinned controls (action bars, footers) stay docked on the owner and remain visible.
    /// </summary>
    public static GridPageScrollHost Wrap(Control owner, IEnumerable<Control>? pinned, params DataGridView[] grids)
    {
        var keep = new HashSet<Control>(pinned ?? []);
        // The dialog title stays outside the page: moved into it, the form would not find it and would add a second one.
        keep.UnionWith(owner.Controls.OfType<Panel>().Where(p => Equals(p.Tag, AppTheme.ClientTitleTag)));
        var host = new GridPageScrollHost { BackColor = owner.BackColor };
        host._content.BackColor = owner.BackColor;
        host._content.RightToLeft = owner.RightToLeft;

        owner.SuspendLayout();
        var moving = owner.Controls.Cast<Control>().Where(c => !keep.Contains(c)).ToArray();
        foreach (var control in moving)
            owner.Controls.Remove(control);
        host._content.Controls.AddRange(moving);
        owner.Controls.Add(host);
        host.BringToFront();
        owner.ResumeLayout(true);

        foreach (var grid in grids)
            host.Track(grid);
        host.RelayoutNow();
        return host;
    }

    public void Track(DataGridView grid)
    {
        if (_grids.Contains(grid))
            return;
        _grids.Add(grid);
        AppTheme.UseHorizontalGridScroll(grid);
        grid.RowsAdded += (_, _) => RequestRelayout();
        grid.RowsRemoved += (_, _) => RequestRelayout();
        grid.RowHeightChanged += (_, _) => RequestRelayout();
        grid.ColumnWidthChanged += (_, _) => RequestRelayout();
        grid.ColumnAdded += (_, _) => RequestRelayout();
        grid.ColumnStateChanged += (_, _) => RequestRelayout();
        grid.ColumnHeadersHeightChanged += (_, _) => RequestRelayout();
        grid.VisibleChanged += (_, _) => RequestRelayout();
        ForwardGridWheel(grid);
        RequestRelayout();
    }

    /// <summary>Grows the content until each visible tracked grid fits its rows.</summary>
    public void RelayoutNow()
    {
        if (_layingOut || IsContentFitted())
            return;
        _layingOut = true;
        // Measuring starts from the shortest page, which would otherwise throw the reader back to the top.
        var position = AutoScrollPosition;
        try
        {
            // Sized from the whole host, not from what the current bars leave: a bar that was needed
            // a moment ago would otherwise keep the page too small to ever get rid of it.
            // More rows on a page that already scrolls: grow it from where it is instead of measuring it again from the top.
            var barWidth = Math.Max(0, Width - SystemInformation.VerticalScrollBarWidth);
            var grows = VScroll && _content.Width == barWidth && _content.Height > Height && MaxGridDeficit() > 0;
            if (!grows)
                FitContent(Width, Height);
            // The bar only takes a little width, so the height just found is where the second fitting starts.
            if (_content.Height > Height)
                FitContent(barWidth, _content.Height);
            if (HScroll || VScroll != _content.Height > Height)
                PerformLayout();
            // Windows can keep drawing a bar that the panel has already given up.
            if (IsHandleCreated && !HScroll)
                ShowScrollBar(Handle, 0, false);
            if (AutoScrollPosition != position)
                AutoScrollPosition = new Point(-position.X, -position.Y);
        }
        finally
        {
            _layingOut = false;
        }
    }

    /// <summary>True when the page is already as short as its grids allow, so reloading a grid leaves it still.</summary>
    private bool IsContentFitted()
    {
        if (!Visible || HScroll || _content.Width != ClientSize.Width || VScroll != _content.Height > Height)
            return false;
        var shortest = Math.Max(ClientSize.Height, MinimumContentHeight);
        if (_content.Height < shortest)
            return false;
        var needs = _grids.Where(g => g.Visible && !g.IsDisposed).Select(g => AppTheme.GridHeightForContent(g) - g.Height).ToList();
        return needs.All(n => n <= 0) && (_content.Height == shortest || needs.Contains(0));
    }

    public void RequestRelayout()
    {
        // The fitting itself resizes the columns. Answering that with another fitting never ends
        // when the page is only just too short, and the window stops responding.
        if (_relayoutQueued || _layingOut)
            return;
        if (!IsHandleCreated)
        {
            RelayoutNow();
            return;
        }
        _relayoutQueued = true;
        BeginInvoke(() =>
        {
            _relayoutQueued = false;
            RelayoutNow();
        });
    }

    /// <summary>
    /// Grows <paramref name="form"/>, up to its screen's working area, so less of the body needs to scroll.
    /// The form keeps its vertical centre; anything still taller scrolls in this host.
    /// </summary>
    public void GrowFormToFit(Form form)
    {
        RelayoutNow();
        var extra = _content.Height - ClientSize.Height;
        if (extra <= 0)
            return;
        var area = Screen.FromControl(form).WorkingArea;
        var limit = area.Height - 20;
        if (form.MaximumSize.Height > 0)
            limit = Math.Min(limit, form.MaximumSize.Height);
        var wanted = Math.Min(limit, form.Height + extra);
        if (wanted <= form.Height)
            return;
        var onScreen = area.IntersectsWith(form.Bounds);
        var grow = wanted - form.Height;
        form.Height = wanted;
        if (!onScreen)
            return;
        var top = form.Top - grow / 2;
        top = Math.Min(top, area.Bottom - 10 - form.Height);
        form.Top = Math.Max(area.Top + 10, top);
    }

    /// <summary>How many pixels the shortest visible tracked grid is missing; 0 when all rows fit.</summary>
    public int MaxGridDeficit()
    {
        var deficit = 0;
        foreach (var grid in _grids)
        {
            if (!grid.Visible || grid.IsDisposed)
                continue;
            deficit = Math.Max(deficit, AppTheme.GridHeightForContent(grid) - grid.Height);
        }
        return deficit;
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        RelayoutNow();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowScrollBar(IntPtr window, int bar, bool show);

    private void FitContent(int width, int startHeight)
    {
        var height = Math.Max(startHeight, MinimumContentHeight);
        SetContentSize(width, height);
        if (!Visible)
            return;

        var previous = int.MaxValue;
        var lastUseful = height;
        for (var i = 0; i < MaxLayoutPasses; i++)
        {
            var deficit = MaxGridDeficit();
            if (deficit <= 0)
                return;
            if (deficit >= previous)
            {
                // Extra height no longer reaches the grids (fixed-size cards); stop growing.
                SetContentSize(width, lastUseful);
                return;
            }
            // Grids often get only a share of the added height. Aim by the share the last step gave them,
            // rounded down so the page never ends up taller than its rows.
            var step = previous == int.MaxValue
                ? deficit
                : Math.Max(deficit, (int)((long)deficit * (height - lastUseful) / (previous - deficit)));
            previous = deficit;
            lastUseful = height;
            height += step;
            SetContentSize(width, height);
        }
    }

    private void SetContentSize(int width, int height)
    {
        if (_content.Width == width && _content.Height == height)
            return;
        _content.Size = new Size(Math.Max(0, width), Math.Max(0, height));
        _content.PerformLayout();
    }
}
