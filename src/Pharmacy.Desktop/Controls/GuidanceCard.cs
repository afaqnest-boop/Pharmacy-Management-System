using System.ComponentModel;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Neutral hint card with a coloured side bar. The invoice number is drawn as its own
/// left-to-right run so Latin/digit numbers never reorder the surrounding Arabic sentence.
/// </summary>
public sealed class GuidanceCard : Control
{
    private const int AccentWidth = 5;
    private const int InnerX = 18;
    private const int InnerY = 12;
    private const int LineGap = 6;
    private const int NumberGap = 8;
    private const int MaxBodyLines = 4;

    private static readonly Color CardFill = Color.FromArgb(248, 250, 252);
    private static readonly Color CardBorder = AppTheme.BorderColor;

    private string _caption = "";
    private string? _number;
    private string _tag = "";
    private string _body = "";
    private Color _accent = AppTheme.InputBorder;

    public GuidanceCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(12, 6, 12, 6);
        AccessibleRole = AccessibleRole.StatusBar;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? InvoiceNumber => _number;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor => _accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string BodyText => _body;

    /// <summary>Plain-text form for tests and screen readers.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SpokenText => _number is null ? _body : $"{_caption} {_number}: {_body}";

    public void ShowPrompt(string body)
    {
        _caption = "";
        _number = null;
        _tag = "";
        _body = body;
        _accent = AppTheme.InputBorder;
        Changed();
    }

    public void ShowAdvice(string caption, string number, string tag, string body, Color accent)
    {
        _caption = caption;
        _number = number;
        _tag = tag;
        _body = body;
        _accent = accent;
        Changed();
    }

    private void Changed()
    {
        AccessibleDescription = SpokenText;
        FitHeight();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        FitHeight();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        FitHeight();
    }

    private Font TitleFont => AppTheme.FontBold(Font.Size);

    private Rectangle CardRect => new(
        Padding.Left, Padding.Top,
        Math.Max(0, ClientSize.Width - Padding.Horizontal - 1),
        Math.Max(0, ClientSize.Height - Padding.Vertical - 1));

    private int BodyWidth => Math.Max(80, ClientSize.Width - Padding.Horizontal - AccentWidth - InnerX * 2);

    private const TextFormatFlags BodyFlags = TextFormatFlags.RightToLeft | TextFormatFlags.Right
        | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    private const TextFormatFlags SingleFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    private int TitleWidth(string text) => TextRenderer.MeasureText(text, TitleFont, Size.Empty, SingleFlags).Width;

    /// <summary>The number drops to its own line when caption and number do not fit side by side.</summary>
    private bool NumberOnOwnLine =>
        _number is not null && TitleWidth(_caption) + NumberGap + TitleWidth(_number) > BodyWidth;

    /// <summary>True when the whole invoice number fits inside the card's text area.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool NumberFullyVisible => _number is null || TitleWidth(_number) <= BodyWidth;

    private void FitHeight()
    {
        if (Width <= 0) return;
        var lineH = Font.Height;
        var bodyH = TextRenderer.MeasureText(_body, Font, new Size(BodyWidth, int.MaxValue), BodyFlags).Height;
        bodyH = Math.Clamp(bodyH, lineH, lineH * MaxBodyLines);
        var titleH = _number is null ? 0 : TitleFont.Height * (NumberOnOwnLine ? 2 : 1) + LineGap;
        // Always reserve two lines so the card does not jump between the prompt and an advice.
        var content = Math.Max(titleH + bodyH, lineH * 2 + LineGap);
        var wanted = Padding.Vertical + InnerY * 2 + content;
        if (Height != wanted)
            Height = wanted;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var card = CardRect;
        if (card.Width <= 0 || card.Height <= 0) return;

        using (var fill = new SolidBrush(CardFill))
            g.FillRectangle(fill, card);
        using (var border = new Pen(CardBorder))
            g.DrawRectangle(border, card);
        using (var accent = new SolidBrush(_accent))
            g.FillRectangle(accent, card.Right - AccentWidth + 1, card.Top, AccentWidth, card.Height + 1);

        var right = card.Right - AccentWidth - InnerX;
        var left = card.Left + InnerX;
        var y = card.Top + InnerY;
        const TextFormatFlags single = SingleFlags;

        if (_number is not null)
        {
            var title = TitleFont;
            var captionW = TitleWidth(_caption);
            TextRenderer.DrawText(g, _caption, title, new Rectangle(right - captionW, y, captionW, title.Height),
                AppTheme.TextMuted, single | TextFormatFlags.RightToLeft | TextFormatFlags.Right);

            var numberW = TitleWidth(_number);
            var ownLine = NumberOnOwnLine;
            if (ownLine)
                y += title.Height;
            var numberX = Math.Max(left, ownLine ? right - numberW : right - captionW - NumberGap - numberW);
            TextRenderer.DrawText(g, _number, title, new Rectangle(numberX, y, numberW, title.Height),
                AppTheme.TextPrimary, single | TextFormatFlags.Left);

            if (_tag.Length > 0)
            {
                var tagW = TextRenderer.MeasureText(g, _tag, title, Size.Empty, single).Width;
                var tagX = Math.Max(left, numberX - 24 - tagW);
                if (tagX + tagW < numberX - 12)
                {
                    using var dot = new SolidBrush(_accent);
                    var d = Math.Max(6, title.Height / 3);
                    g.FillEllipse(dot, tagX + tagW + 6, y + (title.Height - d) / 2, d, d);
                    TextRenderer.DrawText(g, _tag, title, new Rectangle(tagX, y, tagW, title.Height),
                        AppTheme.TextPrimary, single | TextFormatFlags.RightToLeft | TextFormatFlags.Right);
                }
            }

            y += title.Height + LineGap;
        }

        var bodyRect = Rectangle.FromLTRB(left, y, right, card.Bottom - InnerY + 1);
        if (_number is null)
        {
            var h = TextRenderer.MeasureText(g, _body, Font, new Size(bodyRect.Width, int.MaxValue), BodyFlags).Height;
            bodyRect.Y += Math.Max(0, (bodyRect.Height - h) / 2);
        }
        TextRenderer.DrawText(g, _body, Font, bodyRect,
            _number is null ? AppTheme.TextMuted : AppTheme.TextPrimary, BodyFlags | TextFormatFlags.EndEllipsis);
    }
}
