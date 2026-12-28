using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>The Ctrl+K window around <see cref="GlobalSearchPanel"/>, for every screen but the dashboard.</summary>
public sealed class GlobalSearchForm : Form
{
    private readonly GlobalSearchPanel _panel;
    private bool _closing;

    /// <summary>Raised after the window has closed.</summary>
    public event Action<Pharmacy.Core.Search.GlobalSearchResult>? ResultChosen;

    public GlobalSearchForm(GlobalSearchPanel.SearchHandler search)
    {
        Text = "بحث شامل";
        AccessibleName = Text;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = AppTheme.SidebarBg;
        Padding = new Padding(1);
        RightToLeft = RightToLeft.No;
        _panel = new GlobalSearchPanel(search, page: false);
        _panel.CloseRequested += Close;
        _panel.ResultChosen += result =>
        {
            Close();
            ResultChosen?.Invoke(result);
        };
        Controls.Add(_panel);
    }

    public bool IsSearching => _panel.IsSearching;

    /// <summary>Upper middle of the owner, inside the visible part of its screen.</summary>
    public void ShowOver(Form owner)
    {
        var area = Screen.FromControl(owner).WorkingArea;
        var host = Rectangle.Intersect(owner.Bounds, area);
        if (host.Width < 400 || host.Height < 300)
            host = area;
        Size = new Size(Math.Min(780, host.Width - 40), Math.Min(620, host.Height - 80));
        Location = new Point(host.Left + (host.Width - Width) / 2, host.Top + Math.Max(20, (host.Height - Height) / 3));
        Show(owner);
        FocusText();
    }

    public void FocusText()
    {
        Activate();
        _panel.FocusText();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // Clicking elsewhere closes it, like a menu.
        if (!_closing && !KeepOpenForTests && IsHandleCreated)
            BeginInvoke(() => { if (!_closing) Close(); });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel)
            return;
        _closing = true;
        _panel.Stop();
    }

    /// <summary>Whoever uses the computer while the tests run takes the focus away, which would close the window.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool KeepOpenForTests { get; set; }
    public GlobalSearchPanel PanelForTests => _panel;
    public SearchResultList ListForTests => _panel.ListForTests;
    public string? CategoryForTests => _panel.CategoryForTests;
    public IReadOnlyList<string> FiltersForTests => _panel.FiltersForTests;
    public bool ClearVisibleForTests => _panel.ClearVisibleForTests;
    public void TypeForTests(string text) => _panel.TypeForTests(text);
    public void ClearForTests() => _panel.ClearForTests();
    public void PressForTests(Keys key) => _panel.PressForTests(key);
}
