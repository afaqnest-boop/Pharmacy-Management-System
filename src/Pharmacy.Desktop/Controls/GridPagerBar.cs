using Krypton.Toolkit;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Previous / next bar that shows ten rows at a time.</summary>
public sealed class GridPagerBar : Panel
{
    private readonly Label _label;
    private readonly KryptonButton _btnPrev;
    private readonly KryptonButton _btnNext;
    private bool _suppress;

    public event EventHandler? PageChanged;

    public int PageIndex { get; private set; }
    public int TotalCount { get; private set; }
    public int PageSize => GridPaging.PageSize;
    public int Offset => GridPaging.Offset(PageIndex);
    public int ShownCount => TotalCount == 0 ? 0 : Math.Min(PageSize, TotalCount - Offset);
    public bool CanGoPrevious => PageIndex > 0;
    public bool CanGoNext => Offset + ShownCount < TotalCount;
    public string PagerText => _label.Text.TrimStart('\u200F');

    public GridPagerBar()
    {
        Dock = DockStyle.Bottom;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(4, 6, 4, 6);

        _btnPrev = new KryptonButton { Text = "السابق" };
        _btnNext = new KryptonButton { Text = "التالي" };
        AppTheme.StyleSecondaryButton(_btnPrev, 10f);
        AppTheme.StyleSecondaryButton(_btnNext, 10f);
        var btnW = Math.Max(_btnPrev.Width, _btnNext.Width);
        var btnH = Math.Max(_btnPrev.Height, _btnNext.Height);
        _btnPrev.Size = new Size(btnW, btnH);
        _btnNext.Size = new Size(btnW, btnH);
        Height = btnH + Padding.Vertical + 2;
        _btnPrev.Click += (_, _) => GoToPage(PageIndex - 1);
        _btnNext.Click += (_, _) => GoToPage(PageIndex + 1);

        _label = new Label
        {
            AutoSize = true,
            MinimumSize = new Size(0, btnH),
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(8, 0, 8, 0)
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        flow.Controls.AddRange([_label, _btnPrev, _btnNext]);
        foreach (Control c in flow.Controls)
            c.Margin = new Padding(4, 0, 4, 0);
        Controls.Add(flow);

        // In a narrow card the buttons shrink (down to their text) instead of being cut off.
        var minBtnW = TextRenderer.MeasureText("السابق", AppTheme.FontBold(10.5f)).Width + 24;
        flow.Layout += (_, _) =>
        {
            var room = (flow.ClientSize.Width - _label.Width - 40) / 2;
            var width = Math.Clamp(room, Math.Min(minBtnW, btnW), btnW);
            if (_btnPrev.Width == width && _btnNext.Width == width)
                return;
            foreach (var btn in new[] { _btnPrev, _btnNext })
            {
                btn.MinimumSize = new Size(width, btnH);
                btn.Size = new Size(width, btnH);
            }
        };

        Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        };

        Bind(0, resetToFirstPage: true);
    }

    public IReadOnlyList<T> CurrentSlice<T>(IReadOnlyList<T> items) =>
        GridPaging.Slice(items, PageIndex).ToList();

    public int AbsoluteIndex(int visibleIndex) => Offset + visibleIndex;

    public void Bind(int total, bool resetToFirstPage = false)
    {
        TotalCount = Math.Max(0, total);
        if (resetToFirstPage)
            PageIndex = 0;
        PageIndex = GridPaging.ClampPage(PageIndex, TotalCount);
        UpdateUi();
    }

    public void GoToPage(int page)
    {
        var next = GridPaging.ClampPage(page, TotalCount);
        if (next == PageIndex)
        {
            UpdateUi();
            return;
        }

        PageIndex = next;
        UpdateUi();
        if (!_suppress)
            PageChanged?.Invoke(this, EventArgs.Empty);
    }

    public void GoToIndex(int absoluteIndex)
    {
        if (absoluteIndex < 0)
            return;
        GoToPage(GridPaging.PageOfIndex(absoluteIndex));
    }

    public void JumpToIndex(int absoluteIndex)
    {
        if (absoluteIndex < 0)
            return;
        _suppress = true;
        try
        {
            PageIndex = GridPaging.ClampPage(GridPaging.PageOfIndex(absoluteIndex), TotalCount);
            UpdateUi();
        }
        finally
        {
            _suppress = false;
        }
    }

    public void ShowFirstPage()
    {
        _suppress = true;
        try
        {
            PageIndex = 0;
            UpdateUi();
        }
        finally
        {
            _suppress = false;
        }
    }

    private void UpdateUi()
    {
        var first = TotalCount == 0 ? 0 : Offset + 1;
        var last = Offset + ShownCount;
        _label.Text = TotalCount == 0
            ? "\u200Fلا توجد نتائج"
            : $"\u200Fعرض {first}–{last} من {TotalCount}";
        _btnPrev.Enabled = CanGoPrevious;
        _btnNext.Enabled = CanGoNext;
    }
}
