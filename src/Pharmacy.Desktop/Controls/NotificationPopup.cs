using System.ComponentModel;
using System.Drawing.Drawing2D;
using Pharmacy.Core.Common;
using Pharmacy.Core.Notifications;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Severity look within the teal and navy palette: the glyph and the label tell levels apart, not hue alone.</summary>
internal static class NotificationVisuals
{
    public static string Glyph(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Critical => "\uEA39",
        NotificationSeverity.Warning => "\uE7BA",
        NotificationSeverity.Success => "\uE930",
        _ => "\uE946"
    };

    public static Color Accent(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Critical => AppTheme.SidebarBg,
        NotificationSeverity.Warning => AppTheme.PrimaryDark,
        NotificationSeverity.Success => AppTheme.Primary,
        _ => AppTheme.TextMuted
    };
}

/// <summary>Header bell with the number of unread notifications.</summary>
public sealed class NotificationBell : Control
{
    private readonly Font _glyphFont = new("Segoe MDL2 Assets", 18f);
    private readonly Font _countFont = AppTheme.FontBold(8.5f);
    private int _unread;
    private bool _hot;

    public NotificationBell()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        var side = Math.Max(44, _glyphFont.Height + 20);
        // Room for the widest badge on the right, and the same on the left so that the bell stays in the middle.
        Size = new Size(side + side * 3 / 5, side);
        BackColor = Color.White;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = "الإشعارات";
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int UnreadCount
    {
        get => _unread;
        set
        {
            if (_unread == value)
                return;
            _unread = value;
            AccessibleName = value == 0 ? "الإشعارات" : $"الإشعارات، غير المقروءة {value}";
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        if (_hot || Focused)
        {
            using var back = new SolidBrush(AppTheme.CanvasBg);
            using var path = SidebarNavItem.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8);
            g.FillPath(back, path);
        }
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, "\uEA8F", _glyphFont, ClientRectangle, AppTheme.TextPrimary, center);
        if (_unread == 0)
            return;

        var text = _unread > 99 ? "99+" : _unread.ToString();
        // Placed by the drawn shape of the digits: the line height of the Arabic font would push them off the middle.
        using var digits = new GraphicsPath();
        digits.AddString(text, _countFont.FontFamily, (int)_countFont.Style, _countFont.SizeInPoints * g.DpiY / 72f, PointF.Empty, StringFormat.GenericTypographic);
        var ink = digits.GetBounds();
        var bell = _glyphFont.SizeInPoints * g.DpiY / 72f;
        var h = (int)Math.Round(bell * 0.75f);
        var badge = new Rectangle(0, 0, Math.Max(h, (int)Math.Ceiling(ink.Width) + h / 2 + 2), h);
        // On the upper right corner of the bell, leaving most of it in view.
        badge.X = Math.Min(Width - badge.Width - 3, (int)(Width / 2f + bell * 0.14f));
        badge.Y = Math.Max(3, (int)(Height / 2f - bell * 0.5f - h * 0.4f));

        // A ring of the background separates the badge from the bell.
        var ring = Rectangle.Inflate(badge, 2, 2);
        using (var gap = new SolidBrush(_hot || Focused ? AppTheme.CanvasBg : BackColor))
        using (var path = SidebarNavItem.Rounded(ring, ring.Height / 2))
            g.FillPath(gap, path);
        using (var fill = new SolidBrush(AppTheme.PrimaryDark))
        using (var path = SidebarNavItem.Rounded(badge, h / 2))
            g.FillPath(fill, path);
        using var move = new Matrix();
        move.Translate(badge.X + badge.Width / 2f - (ink.X + ink.Width / 2f), badge.Y + badge.Height / 2f - (ink.Y + ink.Height / 2f));
        digits.Transform(move);
        g.FillPath(Brushes.White, digits);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _glyphFont.Dispose();
            _countFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Recent active notifications under the bell. Closes when the user clicks elsewhere or presses Escape.</summary>
public sealed class NotificationPopup : ToolStripDropDown
{
    private readonly Panel _panel;
    private readonly Label _title;
    private readonly Button _allRead;
    private readonly Button _center;
    private readonly NotificationList _list;
    private readonly ToolStripControlHost _host;

    private Control? _anchor;

    public event Action<Notification>? ItemOpened;
    public event Action<Notification>? ReadRequested;
    public event Action? AllReadRequested;
    public event Action? CenterRequested;

    public NotificationPopup()
    {
        RightToLeft = RightToLeft.No;
        Padding = new Padding(1);
        Margin = Padding.Empty;
        BackColor = AppTheme.InputBorder;
        DropShadowEnabled = true;
        AccessibleName = "الإشعارات";

        _title = new Label
        {
            Font = AppTheme.FontBold(12f),
            ForeColor = Color.White,
            BackColor = AppTheme.SidebarBg,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(8, 0, 14, 0)
        };
        _allRead = FlatButton("تحديد الكل كمقروء", AppTheme.SidebarBg, AppTheme.SidebarText, AppTheme.SidebarHover);
        _allRead.Dock = DockStyle.Left;
        _allRead.Width = TextRenderer.MeasureText(_allRead.Text, _allRead.Font).Width + 28;
        _allRead.Click += (_, _) => AllReadRequested?.Invoke();
        _center = FlatButton("عرض كل الإشعارات", Color.White, AppTheme.PrimaryDark, AppTheme.CanvasBg);
        _center.Dock = DockStyle.Bottom;
        _center.Height = _center.Font.Height + 22;
        _center.Click += (_, _) => CloseThen(() => CenterRequested?.Invoke());

        _list = new NotificationList { Dock = DockStyle.Fill };
        _list.ItemOpened += item => CloseThen(() => ItemOpened?.Invoke(item));
        _list.ReadRequested += item => ReadRequested?.Invoke(item);

        var header = new Panel { Dock = DockStyle.Top, Height = _title.Font.Height + 24, BackColor = AppTheme.SidebarBg };
        header.Controls.Add(_title);
        header.Controls.Add(_allRead);

        _panel = new Panel { BackColor = Color.White, RightToLeft = RightToLeft.No };
        _panel.Controls.Add(_list);
        _panel.Controls.Add(header);
        _panel.Controls.Add(_center);
        _host = new ToolStripControlHost(_panel) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
        Items.Add(_host);
        SetSnapshot(null);
    }

    /// <param name="snapshot">Null while the first refresh is still running.</param>
    public void SetSnapshot(NotificationSnapshot? snapshot)
    {
        var unread = snapshot?.UnreadCount ?? 0;
        _title.Text = unread == 0 ? "\u200Fالإشعارات" : $"\u200Fالإشعارات ({unread})";
        _allRead.Visible = unread > 0;
        var chrome = _title.Font.Height + 24 + _center.Height;
        // Only whole rows that fit under the header; the center lists the rest.
        var screen = _anchor is { IsHandleCreated: true } ? Screen.FromControl(_anchor) : Screen.PrimaryScreen;
        var room = (screen?.WorkingArea.Height ?? 768) - 160 - chrome;
        var recent = (snapshot?.Recent ?? []).Take(Math.Max(2, room / _list.RowHeight)).ToList();
        _list.SetItems(recent, snapshot is null ? "جارٍ تحميل الإشعارات..." : "لا توجد إشعارات نشطة.");

        var width = Math.Max(500, TextRenderer.MeasureText(new string('م', 44), AppTheme.FontRegular(10f)).Width);
        _panel.Size = new Size(width, chrome + _list.ContentHeight);
        _host.Size = _panel.Size;
    }

    public void ShowUnder(Control anchor)
    {
        _anchor = anchor;
        Show(anchor, new Point(0, anchor.Height + 4));
    }

    public NotificationList ListForTests => _list;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _list.Focus();
    }

    /// <summary>The menu loop must end before a screen or a dialog opens.</summary>
    private void CloseThen(Action action)
    {
        Close(ToolStripDropDownCloseReason.ItemClicked);
        if (_anchor is { IsHandleCreated: true } anchor)
            anchor.BeginInvoke(action);
        else
            action();
    }

    private static Button FlatButton(string text, Color back, Color fore, Color hover)
    {
        var button = new Button
        {
            Text = text,
            Font = AppTheme.FontBold(10f),
            BackColor = back,
            ForeColor = fore,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = hover;
        button.FlatAppearance.MouseDownBackColor = hover;
        return button;
    }
}

/// <summary>Painted rows, read from right to left: severity, title and text, then the "mark as read" button on the left.</summary>
public sealed class NotificationList : Control
{
    private const int IconWidth = 46;
    private const int ReadWidth = 44;

    private readonly Font _glyphFont = new("Segoe MDL2 Assets", 14f);
    private readonly Font _titleFont = AppTheme.FontBold(10.5f);
    private readonly Font _textFont = AppTheme.FontRegular(10f);
    private readonly ToolTip _tip = new();
    private string _emptyText = "";
    private int _current = -1;
    private bool _overRead;

    public event Action<Notification>? ItemOpened;
    public event Action<Notification>? ReadRequested;

    public NotificationList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.White;
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<Notification> Items { get; private set; } = [];

    private int TitleHeight => _titleFont.Height + 4;
    private int LineHeight => _textFont.Height + 2;
    /// <summary>Title, two lines of text, and the time.</summary>
    public int RowHeight => 10 + TitleHeight + LineHeight * 3 + 10;

    public int ContentHeight => Items.Count == 0 ? RowHeight : RowHeight * Items.Count;

    public void SetItems(IReadOnlyList<Notification> items, string emptyText)
    {
        Items = items;
        _emptyText = emptyText;
        _current = Math.Min(_current, items.Count - 1);
        AccessibleName = items.Count == 0 ? emptyText : string.Join("\n", items.Select(i => i.Title));
        Invalidate();
    }

    public void OpenForTests(int index) => ItemOpened?.Invoke(Items[index]);
    public void ReadForTests(int index) => ReadRequested?.Invoke(Items[index]);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var index = e.Y / RowHeight;
        if (index >= Items.Count)
            index = -1;
        var overRead = index >= 0 && !Items[index].IsRead && e.X < ReadWidth;
        if (index != _current || overRead != _overRead)
        {
            _current = index;
            _overRead = overRead;
            Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
            _tip.SetToolTip(this, index < 0 ? null : overRead ? "تحديد كمقروء" : Items[index].Title + "\n" + Items[index].Message);
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _current = -1;
        _overRead = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var index = e.Y / RowHeight;
        if (e.Button != MouseButtons.Left || index >= Items.Count)
            return;
        if (e.X < ReadWidth && !Items[index].IsRead)
            ReadRequested?.Invoke(Items[index]);
        else
            ItemOpened?.Invoke(Items[index]);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Down when Items.Count > 0:
                _current = Math.Min(_current + 1, Items.Count - 1);
                break;
            case Keys.Up when Items.Count > 0:
                _current = Math.Max(_current - 1, 0);
                break;
            case Keys.Enter when _current >= 0:
                ItemOpened?.Invoke(Items[_current]);
                break;
            case Keys.Space when _current >= 0 && !Items[_current].IsRead:
                ReadRequested?.Invoke(Items[_current]);
                break;
            default:
                return;
        }
        e.Handled = true;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        const TextFormatFlags line = TextFormatFlags.Right | TextFormatFlags.RightToLeft | TextFormatFlags.EndEllipsis
                                     | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        if (Items.Count == 0)
        {
            TextRenderer.DrawText(g, _emptyText, _textFont, ClientRectangle, AppTheme.TextMuted, center | TextFormatFlags.RightToLeft);
            return;
        }

        using var border = new Pen(AppTheme.BorderColor);
        using var unreadBack = new SolidBrush(Color.FromArgb(240, 253, 250));
        using var hoverBack = new SolidBrush(AppTheme.CanvasBg);
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var row = new Rectangle(0, i * RowHeight, Width, RowHeight);
            if (i == _current)
                g.FillRectangle(hoverBack, row);
            else if (!item.IsRead)
                g.FillRectangle(unreadBack, row);

            var accent = NotificationVisuals.Accent(item.Severity);
            if (!item.IsRead)
            {
                using var stripe = new SolidBrush(accent);
                g.FillRectangle(stripe, row.Right - 4, row.Top, 4, row.Height);
            }
            TextRenderer.DrawText(g, NotificationVisuals.Glyph(item.Severity), _glyphFont,
                new Rectangle(row.Right - IconWidth - 2, row.Top + 8, IconWidth, TitleHeight + 4), accent, center);

            var width = row.Width - IconWidth - ReadWidth - 4;
            var y = row.Top + 10;
            TextRenderer.DrawText(g, item.Title, item.IsRead ? _textFont : _titleFont, new Rectangle(ReadWidth, y, width, TitleHeight),
                AppTheme.TextPrimary, line | TextFormatFlags.SingleLine);
            y += TitleHeight;
            TextRenderer.DrawText(g, item.Message, _textFont, new Rectangle(ReadWidth, y, width, LineHeight * 2),
                AppTheme.TextMuted, line | TextFormatFlags.WordBreak);
            y += LineHeight * 2;
            TextRenderer.DrawText(g,
                NotificationRules.SeverityLabel(item.Severity) + "  ·  " + PopupStyle.Ltr(UtcClock.FormatLocalDateTime(item.RaisedAtUtc)),
                _textFont, new Rectangle(ReadWidth, y, width, LineHeight), accent, line | TextFormatFlags.SingleLine);

            if (!item.IsRead)
                TextRenderer.DrawText(g, "\uE73E", _glyphFont, new Rectangle(0, row.Top, ReadWidth, row.Height),
                    i == _current && _overRead ? AppTheme.PrimaryDark : AppTheme.InputBorder, center);
            g.DrawLine(border, 0, row.Bottom - 1, row.Width, row.Bottom - 1);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _glyphFont.Dispose();
            _titleFont.Dispose();
            _textFont.Dispose();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
