using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Pharmacy.Core.Search;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Global search: the box, the categories and the results. It fills the Ctrl+K window, and it is the whole dashboard,
/// where only the box shows until something is typed. Searching never runs on the UI thread; every keystroke cancels
/// the search before it, and an answer is shown only when it belongs to the latest text and category.
/// </summary>
public sealed class GlobalSearchPanel : UserControl
{
    public delegate Task<GlobalSearchResponse> SearchHandler(string text, string? kind, CancellationToken cancellation);

    private const int DebounceMs = 160;
    private const int PageWidth = 780;
    private const int SetCueBanner = 0x1501;
    private const string Hint = "ابحث عن دواء، عميل، فاتورة، مورد، سند أو تقرير…";
    private readonly SearchHandler _search;
    private readonly bool _page;
    private readonly Panel _column;
    private readonly Panel _header;
    private readonly TextBox _text;
    private readonly ShellIconButton _clear;
    private readonly FlowLayoutPanel _filters;
    private readonly SearchResultList _list = new() { Dock = DockStyle.Fill };
    private readonly Panel _progress;
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = DebounceMs };
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 30 };
    private readonly Font _chipFont = AppTheme.FontBold(9.5f);
    private CancellationTokenSource? _running;
    private IReadOnlyList<SearchCategory> _found = [];
    private string? _kind;
    private bool _pending;
    private bool _openWhenReady;
    private bool _stopped;
    private int _frame;

    public event Action<GlobalSearchResult>? ResultChosen;
    /// <summary>Escape was pressed in the window.</summary>
    public event Action? CloseRequested;

    /// <param name="page">True for the dashboard; false inside the search window.</param>
    public GlobalSearchPanel(SearchHandler search, bool page)
    {
        _search = search;
        _page = page;
        Dock = DockStyle.Fill;
        BackColor = page ? AppTheme.CanvasBg : Color.White;
        RightToLeft = RightToLeft.No;

        _text = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = AppTheme.FontRegular(page ? 14f : 13f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            MaxLength = SearchText.MaxLength,
            PlaceholderText = page ? "" : Hint,
            AccessibleName = "نص البحث"
        };
        // The page opens with the cursor in the box, where the usual placeholder is hidden; this one stays until typing.
        if (page)
            _text.HandleCreated += (_, _) => SendMessage(_text.Handle, SetCueBanner, 1, Hint);
        _clear = new ShellIconButton { Glyph = "\uE711", AccessibleName = "مسح", Visible = false, TabStop = false, Size = new Size(36, 36) };
        _clear.Click += (_, _) => ClearText();

        var header = new Panel { Dock = DockStyle.Top, Height = _text.PreferredHeight + 46, BackColor = page ? AppTheme.CanvasBg : AppTheme.SidebarBg };
        var glyphFont = new Font("Segoe MDL2 Assets", 13f);
        header.Disposed += (_, _) => glyphFont.Dispose();
        Rectangle Box() => page ? new(1, 12, header.Width - 3, header.Height - 24) : new(14, 12, header.Width - 28, header.Height - 24);
        header.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = SidebarNavItem.Rounded(Box(), page ? Box().Height / 2 : 8);
            e.Graphics.FillPath(Brushes.White, path);
            if (page)
            {
                using var border = new Pen(_text.Focused ? AppTheme.Primary : AppTheme.InputBorder, 1.5f);
                e.Graphics.DrawPath(border, path);
            }
            TextRenderer.DrawText(e.Graphics, "\uE721", glyphFont, new Rectangle(Box().Right - 44, Box().Top, 40, Box().Height), AppTheme.PrimaryDark,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        };
        header.Resize += (_, _) =>
        {
            var box = Box();
            _clear.Location = new Point(box.Left + (page ? 18 : 6), box.Top + (box.Height - _clear.Height) / 2);
            _text.SetBounds(_clear.Right + 6, box.Top + (box.Height - _text.PreferredHeight) / 2, box.Right - 50 - _clear.Right - 6, _text.PreferredHeight);
            header.Invalidate();
        };
        _text.GotFocus += (_, _) => header.Invalidate();
        _text.LostFocus += (_, _) => header.Invalidate();
        header.Click += (_, _) => _text.Focus();
        header.Controls.Add(_text);
        header.Controls.Add(_clear);

        _progress = new Panel { Dock = DockStyle.Top, Height = 3, BackColor = AppTheme.BorderColor, AccessibleName = "جارٍ البحث" };
        _progress.Paint += (_, e) =>
        {
            if (!IsSearching)
                return;
            var part = _progress.Width / 4;
            using var bar = new SolidBrush(AppTheme.Primary);
            // Right to left, like the text.
            e.Graphics.FillRectangle(bar, _progress.Width - _frame * 24 % (_progress.Width + part), 0, part, _progress.Height);
        };
        _animation.Tick += (_, _) => { _frame++; _progress.Invalidate(); };

        _filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.White,
            Padding = new Padding(12, 8, 12, 4),
            Visible = false,
            AccessibleName = "تصفية النتائج حسب الفئة"
        };
        var footer = new Label
        {
            Dock = DockStyle.Bottom,
            UseCompatibleTextRendering = false,
            Text = PopupStyle.Rtl("السهمان للتنقل  ·  Enter للفتح  ·  Tab لتغيير الفئة  ·  Esc للإغلاق"),
            Font = AppTheme.FontRegular(9f),
            ForeColor = AppTheme.TextMuted,
            BackColor = AppTheme.CanvasBg,
            TextAlign = ContentAlignment.MiddleCenter
        };
        footer.Height = footer.Font.Height + 14;

        _header = header;
        _column = new Panel { Dock = page ? DockStyle.None : DockStyle.Fill, BackColor = page ? AppTheme.CanvasBg : Color.White };
        _column.Controls.Add(_list);
        _column.Controls.Add(_filters);
        _column.Controls.Add(_progress);
        _column.Controls.Add(header);
        Controls.Add(_column);
        if (page)
            footer.Dispose();
        else
            Controls.Add(footer);

        _text.TextChanged += (_, _) => OnTextEdited();
        _debounce.Tick += (_, _) => _ = RunSearchAsync();
        _list.ResultOpened += Choose;
        _list.MoreRequested += category => SelectCategory(category.Kind);
        ShowIntro();
        Arrange();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr showWhenFocused, string text);

    /// <summary>The search box moved, or changed between waiting alone and showing results under it.</summary>
    public event Action? Arranged;

    /// <summary>The box while nothing is typed; null while results are shown.</summary>
    public Rectangle? IdleBox => _page && _text.TextLength == 0 ? _column.Bounds : null;

    public bool IsSearching => _pending || _running is not null;

    /// <summary>On the page: the box alone in the upper middle, or at the top with the results under it.</summary>
    private void Arrange()
    {
        if (!_page)
            return;
        var idle = _text.TextLength == 0;
        var width = Math.Min(PageWidth, Math.Max(200, ClientSize.Width - 32));
        var left = (ClientSize.Width - width) / 2;
        _list.Visible = _progress.Visible = !idle;
        _column.Bounds = idle
            ? new Rectangle(left, Math.Max(0, (ClientSize.Height - _header.Height) * 2 / 5), width, _header.Height)
            : new Rectangle(left, 8, width, Math.Max(_header.Height, ClientSize.Height - 16));
        Arranged?.Invoke();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (_column is not null)
            Arrange();
    }

    public void FocusText()
    {
        _text.Focus();
        _text.SelectAll();
    }

    /// <summary>Drops the search in progress; its answer is not shown.</summary>
    public void Stop()
    {
        _stopped = true;
        _pending = false;
        CancelRunning();
        _animation.Stop();
    }

    public void Reset()
    {
        if (_text.TextLength > 0)
            _text.Clear();
    }

    private void ClearText()
    {
        _text.Clear();
        _text.Focus();
    }

    private void OnTextEdited()
    {
        _clear.Visible = _text.TextLength > 0;
        _openWhenReady = false;
        _kind = null;
        CancelRunning();
        if (SearchText.Terms(_text.Text).Count == 0)
        {
            _pending = false;
            _found = [];
            BuildFilters();
            UpdateProgress();
            ShowIntro();
            Arrange();
            return;
        }
        Arrange();
        Schedule();
    }

    private void Schedule()
    {
        _pending = true;
        _debounce.Stop();
        _debounce.Start();
        UpdateProgress();
    }

    private void CancelRunning()
    {
        _debounce.Stop();
        _running?.Cancel();
        _running = null;
    }

    private async Task RunSearchAsync()
    {
        CancelRunning();
        _pending = false;
        var mine = _running = new CancellationTokenSource();
        var (text, kind) = (_text.Text, _kind);
        UpdateProgress();
        GlobalSearchResponse? response = null;
        var (failed, denied) = (false, false);
        try
        {
            response = await _search(text, kind, mine.Token);
        }
        catch (OperationCanceledException)
        {
            // A newer search took over, or the window closed.
        }
        catch (UnauthorizedAccessException)
        {
            // Thrown only when the account itself is disabled or gone; missing permissions just find nothing.
            denied = true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Global search failed: " + ex);
            failed = true;
        }

        // Anything but the latest search has been replaced already: its answer must not be shown.
        var current = ReferenceEquals(_running, mine) && !IsDisposed;
        if (current)
            _running = null;
        mine.Dispose();
        if (!current)
            return;

        UpdateProgress();
        if (denied)
        {
            _openWhenReady = false;
            _found = [];
            BuildFilters();
            _list.ShowMessage("لا يمكنك استخدام البحث", "حسابك معطّل أو محذوف. راجع مدير النظام.");
            return;
        }
        if (failed)
        {
            _openWhenReady = false;
            _list.ShowMessage("تعذر تنفيذ البحث", "حاول مرة أخرى. إذا تكرر الخطأ فأعد تشغيل البرنامج.");
            return;
        }
        if (response is not null)
            ShowResponse(response, kind);
    }

    private void ShowResponse(GlobalSearchResponse response, string? kind)
    {
        // The categories come from the search over all of them, so choosing one keeps the others within reach.
        if (kind is null)
            _found = response.Groups.Select(g => g.Category).ToList();
        BuildFilters();
        if (response.Groups.Count == 0)
        {
            _openWhenReady = false;
            _list.ShowMessage($"لا توجد نتائج لـ «{_text.Text.Trim()}»", "جرّب جزءاً من الاسم، أو رقم الفاتورة أو الهاتف أو الباركود.\nتظهر فقط السجلات التي تسمح بها صلاحياتك.");
            return;
        }
        _list.ShowGroups(response.Groups, offerMore: kind is null);
        if (_openWhenReady)
        {
            _openWhenReady = false;
            _list.Activate();
        }
    }

    private void ShowIntro() =>
        _list.ShowMessage("ابحث في الصيدلية كلها", "أدوية وتشغيلات، عملاء وموردون، فواتير ومرتجعات، سندات وقيود، تقارير وشاشات.\nيكفي جزء من الاسم أو الرقم أو الباركود.");

    private void BuildFilters()
    {
        _filters.SuspendLayout();
        foreach (var old in _filters.Controls.Cast<Control>().ToList())
            old.Dispose();
        if (_found.Count > 1)
        {
            AddChip("الكل", null);
            foreach (var category in _found)
                AddChip(category.Title, category.Kind);
        }
        _filters.Visible = _found.Count > 1;
        _filters.ResumeLayout();
    }

    private void AddChip(string title, string? kind)
    {
        var active = kind == _kind;
        var chip = new Label
        {
            Text = title,
            AutoSize = true,
            UseCompatibleTextRendering = false,
            Font = _chipFont,
            Padding = new Padding(8, 4, 8, 4),
            Margin = new Padding(3, 0, 3, 4),
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = active ? Color.White : AppTheme.TextMuted,
            BackColor = active ? AppTheme.PrimaryDark : AppTheme.CanvasBg,
            Cursor = Cursors.Hand,
            Tag = kind,
            AccessibleRole = AccessibleRole.RadioButton
        };
        // After the click is over: choosing rebuilds these labels.
        chip.Click += (_, _) => BeginInvoke(() => SelectCategory(kind));
        _filters.Controls.Add(chip);
    }

    private void SelectCategory(string? kind)
    {
        if (_kind == kind || _stopped)
            return;
        _kind = kind;
        BuildFilters();
        _text.Focus();
        _ = RunSearchAsync();
    }

    private void CycleCategory(int step)
    {
        if (_found.Count < 2)
            return;
        var kinds = new List<string?> { null };
        kinds.AddRange(_found.Select(c => c.Kind));
        SelectCategory(kinds[(kinds.IndexOf(_kind) + step + kinds.Count) % kinds.Count]);
    }

    private void Accept()
    {
        // A scanner or a fast typist presses Enter before the answer is in: open the best match once it is.
        if (IsSearching)
        {
            _openWhenReady = true;
            if (_pending)
                _ = RunSearchAsync();
            return;
        }
        _list.Activate();
    }

    private void Choose(GlobalSearchResult result)
    {
        if (_stopped)
            return;
        // The page starts empty the next time it is opened.
        if (_page)
            ClearText();
        ResultChosen?.Invoke(result);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape when _page: ClearText(); return true;
            case Keys.Escape: CloseRequested?.Invoke(); return true;
            case Keys.Enter: Accept(); return true;
            case Keys.Down: _list.MoveSelection(1); return true;
            case Keys.Up: _list.MoveSelection(-1); return true;
            case Keys.PageDown: _list.MoveSelection(6); return true;
            case Keys.PageUp: _list.MoveSelection(-6); return true;
            // With no categories to go through, Tab leaves the page as usual.
            case Keys.Tab or (Keys.Tab | Keys.Shift) when _page && _found.Count < 2: return base.ProcessCmdKey(ref msg, keyData);
            case Keys.Tab: CycleCategory(1); return true;
            case Keys.Tab | Keys.Shift: CycleCategory(-1); return true;
            case Keys.Control | Keys.K: _text.SelectAll(); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private void UpdateProgress()
    {
        _animation.Enabled = IsSearching;
        _progress.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelRunning();
            _debounce.Dispose();
            _animation.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
            _chipFont.Dispose();
    }

    public Rectangle BoxForTests => _column.Bounds;
    public bool ResultsVisibleForTests => _column.Height > _header.Height;
    public SearchResultList ListForTests => _list;
    public string? CategoryForTests => _kind;
    public IReadOnlyList<string> FiltersForTests => _filters.Controls.Cast<Control>().Select(c => c.Text).ToList();
    public bool ClearVisibleForTests => _text.TextLength > 0;
    public void TypeForTests(string text) => _text.Text = text;
    public void ClearForTests() => ClearText();
    public void PressForTests(Keys key)
    {
        var message = new Message();
        ProcessCmdKey(ref message, key);
    }
}
