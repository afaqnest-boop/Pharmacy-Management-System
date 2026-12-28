using System.Drawing.Drawing2D;
using Pharmacy.Core.Search;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// The Ctrl+K search window. Searching never runs on the UI thread; every keystroke cancels the search before it, and
/// an answer is shown only when it belongs to the latest text and category.
/// </summary>
public sealed class GlobalSearchForm : Form
{
    public delegate Task<GlobalSearchResponse> SearchHandler(string text, string? kind, CancellationToken cancellation);

    private const int DebounceMs = 160;
    private readonly SearchHandler _search;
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
    private bool _closing;
    private int _frame;

    /// <summary>Raised after the window has closed.</summary>
    public event Action<GlobalSearchResult>? ResultChosen;

    public GlobalSearchForm(SearchHandler search)
    {
        _search = search;
        Text = "بحث شامل";
        AccessibleName = Text;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = AppTheme.SidebarBg;
        Padding = new Padding(1);
        RightToLeft = RightToLeft.No;

        _text = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = AppTheme.FontRegular(13f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            MaxLength = SearchText.MaxLength,
            PlaceholderText = "ابحث عن دواء، عميل، فاتورة، مورد، سند أو تقرير…",
            AccessibleName = "نص البحث"
        };
        _clear = new ShellIconButton { Glyph = "\uE711", AccessibleName = "مسح", Visible = false, TabStop = false, Size = new Size(36, 36) };
        _clear.Click += (_, _) => ClearText();

        var header = new Panel { Dock = DockStyle.Top, Height = _text.PreferredHeight + 46, BackColor = AppTheme.SidebarBg };
        var glyphFont = new Font("Segoe MDL2 Assets", 13f);
        header.Disposed += (_, _) => glyphFont.Dispose();
        Rectangle Box() => new(14, 12, header.Width - 28, header.Height - 24);
        header.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = SidebarNavItem.Rounded(Box(), 8);
            e.Graphics.FillPath(Brushes.White, path);
            TextRenderer.DrawText(e.Graphics, "\uE721", glyphFont, new Rectangle(Box().Right - 44, Box().Top, 40, Box().Height), AppTheme.PrimaryDark,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        };
        header.Resize += (_, _) =>
        {
            var box = Box();
            _clear.Location = new Point(box.Left + 6, box.Top + (box.Height - _clear.Height) / 2);
            _text.SetBounds(_clear.Right + 6, box.Top + (box.Height - _text.PreferredHeight) / 2, box.Right - 50 - _clear.Right - 6, _text.PreferredHeight);
            header.Invalidate();
        };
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
            Text = PopupStyle.Rtl("السهمان للتنقل  ·  Enter للفتح  ·  Tab لتغيير الفئة  ·  Esc للإغلاق"),
            Font = AppTheme.FontRegular(9f),
            ForeColor = AppTheme.TextMuted,
            BackColor = AppTheme.CanvasBg,
            TextAlign = ContentAlignment.MiddleCenter
        };
        footer.Height = footer.Font.Height + 14;

        Controls.Add(_list);
        Controls.Add(_filters);
        Controls.Add(_progress);
        Controls.Add(header);
        Controls.Add(footer);

        _text.TextChanged += (_, _) => OnTextEdited();
        _debounce.Tick += (_, _) => _ = RunSearchAsync();
        _list.ResultOpened += Choose;
        _list.MoreRequested += category => SelectCategory(category.Kind);
        ShowIntro();
    }

    public bool IsSearching => _pending || _running is not null;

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
        _text.Focus();
        _text.SelectAll();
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
            return;
        }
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
        var failed = false;
        try
        {
            response = await _search(text, kind, mine.Token);
        }
        catch (OperationCanceledException)
        {
            // A newer search took over, or the window closed.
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
        if (_kind == kind || _closing)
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
        if (_closing)
            return;
        Close();
        ResultChosen?.Invoke(result);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Enter: Accept(); return true;
            case Keys.Down: _list.MoveSelection(1); return true;
            case Keys.Up: _list.MoveSelection(-1); return true;
            case Keys.PageDown: _list.MoveSelection(6); return true;
            case Keys.PageUp: _list.MoveSelection(-6); return true;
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
        _pending = false;
        CancelRunning();
        _animation.Stop();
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

    /// <summary>Whoever uses the computer while the tests run takes the focus away, which would close the window.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool KeepOpenForTests { get; set; }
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
