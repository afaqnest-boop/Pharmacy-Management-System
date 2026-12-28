using Pharmacy.Core.Search;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>The home page: the global search box and nothing else.</summary>
public sealed class DashboardControl : UserControl
{
    private readonly GlobalSearchPanel _search;

    public event Action<GlobalSearchResult>? ResultChosen;

    public DashboardControl(GlobalSearchPanel.SearchHandler search)
    {
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        _search = new GlobalSearchPanel(search, page: true);
        _search.ResultChosen += result => ResultChosen?.Invoke(result);
        Controls.Add(_search);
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
