using Pharmacy.Core.Search;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>The home page: the global search box, and under it the figures of the day until something is typed.</summary>
public sealed class DashboardControl : UserControl, IRefreshableScreen
{
    private const int Gap = 12;
    private const int RefreshMs = 60_000;
    private readonly Func<IReadOnlyList<DashboardFigure>> _figures;
    private readonly List<DashboardCard> _cards = [];
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = RefreshMs };
    private readonly GlobalSearchPanel _search;

    public event Action<GlobalSearchResult>? ResultChosen;

    public DashboardControl(GlobalSearchPanel.SearchHandler search, Func<IReadOnlyList<DashboardFigure>> figures)
    {
        _figures = figures;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        _search = new GlobalSearchPanel(search, page: true);
        _search.ResultChosen += result => ResultChosen?.Invoke(result);
        Controls.Add(_search);
        _search.Arranged += ArrangeCards;
        // The page is often left open all day.
        _timer.Tick += (_, _) => { if (Visible && Parent is not null) RefreshData(); };
        _timer.Start();
    }

    public IReadOnlyList<DashboardCard> Cards => _cards;

    public void RefreshData()
    {
        IReadOnlyList<DashboardFigure> figures;
        try
        {
            figures = _figures();
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            // The search still works; the numbers come with the next refresh.
            System.Diagnostics.Trace.TraceWarning("Dashboard figures failed: " + ex.Message);
            return;
        }
        while (_cards.Count > figures.Count)
        {
            _cards[^1].Dispose();
            _cards.RemoveAt(_cards.Count - 1);
        }
        for (var i = 0; i < figures.Count; i++)
        {
            if (i < _cards.Count)
            {
                _cards[i].Show(figures[i]);
                continue;
            }
            var card = new DashboardCard(figures[i]);
            _cards.Add(card);
            // Inside the search page, which fills this one, so neither covers the other.
            _search.Controls.Add(card);
        }
        ArrangeCards();
    }

    /// <summary>One row under the box, the first card on the right.</summary>
    private void ArrangeCards()
    {
        if (_cards.Count == 0)
            return;
        var box = _search.IdleBox;
        foreach (var card in _cards)
            card.Visible = box is not null;
        if (box is not { } area)
            return;
        var width = (area.Width - Gap * (_cards.Count - 1)) / _cards.Count;
        for (var i = 0; i < _cards.Count; i++)
            _cards[i].SetBounds(area.Right - width - i * (width + Gap), area.Bottom + 16, width, _cards[i].NeededHeight);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer.Dispose();
        base.Dispose(disposing);
    }

    public GlobalSearchPanel Search => _search;

    /// <summary>Each visit starts with an empty box, ready for typing.</summary>
    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        _search.Reset();
        if (Parent is not null && IsHandleCreated)
            FocusSoon();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FocusSoon();
    }

    // Once the click or window opening that led here is over; it would take the focus back.
    private void FocusSoon() => BeginInvoke(() =>
    {
        if (!IsDisposed && Visible && Parent is not null)
            _search.FocusText();
    });
}
