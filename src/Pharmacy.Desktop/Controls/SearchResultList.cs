using System.Drawing.Drawing2D;
using Pharmacy.Core.Search;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Painted, scrolling list of grouped search results. The search box keeps the focus; the form moves the selection.</summary>
public sealed class SearchResultList : Panel
{
    /// <param name="More">Category whose remaining results this row lists; null for a result row.</param>
    private sealed record Line(int Top, int Height, string? Header = null, GlobalSearchResult? Result = null, SearchCategory? More = null)
    {
        public bool Selectable => Header is null;
    }

    private const int SidePad = 18;
    private readonly Font _headerFont = AppTheme.FontBold(9.5f);
    private readonly Font _titleFont = AppTheme.FontBold(11f);
    private readonly Font _textFont = AppTheme.FontRegular(9.5f);
    private readonly int _headerHeight;
    private readonly int _rowHeight;
    private readonly int _moreHeight;
    private List<Line> _lines = [];
    private int _selected = -1;
    private string _message = "";
    private string _hint = "";

    public event Action<GlobalSearchResult>? ResultOpened;
    public event Action<SearchCategory>? MoreRequested;

    public SearchResultList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        AutoScroll = true;
        BackColor = Color.White;
        TabStop = false;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "نتائج البحث";
        _headerHeight = _headerFont.Height + 14;
        _rowHeight = _titleFont.Height + _textFont.Height + 20;
        _moreHeight = _textFont.Height + 14;
    }

    public GlobalSearchResult? Selected => _selected < 0 ? null : _lines[_selected].Result;
    public string Message => _message;
    public IReadOnlyList<GlobalSearchResult> Results => _lines.Where(l => l.Result is not null).Select(l => l.Result!).ToList();

    public void ShowGroups(IReadOnlyList<GlobalSearchGroup> groups, bool offerMore)
    {
        _message = _hint = "";
        var lines = new List<Line>();
        var top = 4;
        void Add(Line line)
        {
            lines.Add(line);
            top += line.Height;
        }

        foreach (var group in groups)
        {
            Add(new Line(top, _headerHeight, Header: group.Category.Title));
            foreach (var result in group.Results)
                Add(new Line(top, _rowHeight, Result: result));
            if (group.HasMore && offerMore)
                Add(new Line(top, _moreHeight, More: group.Category));
        }
        Reset(lines, top + 4);
    }

    /// <summary>Nothing to list: says why, and what to try.</summary>
    public void ShowMessage(string message, string hint)
    {
        (_message, _hint) = (message, hint);
        Reset([], 0);
    }

    private void Reset(List<Line> lines, int height)
    {
        _lines = lines;
        _selected = lines.FindIndex(l => l.Selectable);
        AutoScrollPosition = Point.Empty;
        AutoScrollMinSize = new Size(0, height);
        Invalidate();
    }

    public void MoveSelection(int step)
    {
        if (_selected < 0)
            return;
        var next = _selected;
        for (var moved = 0; moved < Math.Abs(step); moved++)
        {
            var candidate = next + Math.Sign(step);
            while (candidate >= 0 && candidate < _lines.Count && !_lines[candidate].Selectable)
                candidate += Math.Sign(step);
            if (candidate < 0 || candidate >= _lines.Count)
                break;
            next = candidate;
        }
        _selected = next;

        // The heading of the first row in a group comes into view with it.
        var line = _lines[next];
        var from = next > 0 && _lines[next - 1].Header is not null ? _lines[next - 1].Top : line.Top;
        var offset = -AutoScrollPosition.Y;
        if (from < offset)
            AutoScrollPosition = new Point(0, from);
        else if (line.Top + line.Height > offset + ClientSize.Height)
            AutoScrollPosition = new Point(0, line.Top + line.Height - ClientSize.Height);
        Invalidate();
    }

    public void Activate()
    {
        if (_selected < 0)
            return;
        var line = _lines[_selected];
        if (line.Result is not null)
            ResultOpened?.Invoke(line.Result);
        else if (line.More is not null)
            MoreRequested?.Invoke(line.More);
    }

    private int LineAt(int y)
    {
        y -= AutoScrollPosition.Y;
        return _lines.FindIndex(l => l.Selectable && y >= l.Top && y < l.Top + l.Height);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = LineAt(e.Y);
        Cursor = index < 0 ? Cursors.Default : Cursors.Hand;
        if (index < 0 || index == _selected)
            return;
        _selected = index;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var index = LineAt(e.Y);
        if (e.Button != MouseButtons.Left || index < 0)
            return;
        _selected = index;
        Activate();
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        const TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.EndEllipsis
                                      | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var width = ClientSize.Width;
        if (_lines.Count == 0)
        {
            const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            var y = ClientSize.Height / 3;
            TextRenderer.DrawText(g, _message, _titleFont, new Rectangle(SidePad, y, width - 2 * SidePad, _titleFont.Height * 2), AppTheme.TextPrimary, center);
            TextRenderer.DrawText(g, _hint, _textFont, new Rectangle(SidePad, y + _titleFont.Height * 2, width - 2 * SidePad, _textFont.Height * 4), AppTheme.TextMuted, center);
            return;
        }

        using var selectedBack = new SolidBrush(AppTheme.PrimaryLight);
        using var mark = new SolidBrush(AppTheme.Primary);
        using var chip = new SolidBrush(AppTheme.CanvasBg);
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var row = new Rectangle(0, line.Top + AutoScrollPosition.Y, width, line.Height);
            if (row.Bottom < 0 || row.Top > ClientSize.Height)
                continue;
            if (line.Header is not null)
            {
                TextRenderer.DrawText(g, line.Header, _headerFont, Rectangle.FromLTRB(SidePad, row.Top, row.Right - SidePad, row.Bottom),
                    AppTheme.PrimaryDark, right | TextFormatFlags.VerticalCenter);
                continue;
            }
            if (i == _selected)
            {
                g.FillRectangle(selectedBack, row);
                g.FillRectangle(mark, row.Right - 4, row.Top, 4, row.Height);
            }
            if (line.More is not null)
            {
                TextRenderer.DrawText(g, $"عرض المزيد من {line.More.Title}", _textFont, Rectangle.FromLTRB(SidePad, row.Top, row.Right - SidePad, row.Bottom),
                    AppTheme.PrimaryDark, right | TextFormatFlags.VerticalCenter);
                continue;
            }

            // Identifier and status stay whole on the left; the title and details give way to them.
            var result = line.Result!;
            var y = row.Top + 8;
            var second = y + _titleFont.Height + 4;
            var left = SidePad;
            if (result.Status.Length > 0)
            {
                var size = TextRenderer.MeasureText(result.Status, _textFont, Size.Empty, TextFormatFlags.NoPadding);
                var box = new Rectangle(SidePad, second - 1, size.Width + 16, _textFont.Height + 2);
                using var path = SidebarNavItem.Rounded(box, 6);
                g.FillPath(chip, path);
                TextRenderer.DrawText(g, result.Status, _textFont, box, AppTheme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.RightToLeft | TextFormatFlags.NoPadding);
                left = box.Right + 10;
            }
            var identifierWidth = 0;
            if (result.Identifier.Length > 0)
            {
                identifierWidth = Math.Min(width / 2, TextRenderer.MeasureText(result.Identifier, _textFont, Size.Empty, TextFormatFlags.NoPadding).Width + 4);
                TextRenderer.DrawText(g, result.Identifier, _textFont, new Rectangle(SidePad, y, identifierWidth, _titleFont.Height), AppTheme.PrimaryDark,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                identifierWidth += 10;
            }
            TextRenderer.DrawText(g, PopupStyle.Rtl(result.Title.ReplaceLineEndings(" ")), _titleFont,
                Rectangle.FromLTRB(SidePad + identifierWidth, y, width - SidePad, y + _titleFont.Height), AppTheme.TextPrimary, right);
            TextRenderer.DrawText(g, PopupStyle.Rtl(result.Details.ReplaceLineEndings(" ")), _textFont,
                Rectangle.FromLTRB(left, second, width - SidePad, second + _textFont.Height), AppTheme.TextMuted, right);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _headerFont.Dispose();
            _titleFont.Dispose();
            _textFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
