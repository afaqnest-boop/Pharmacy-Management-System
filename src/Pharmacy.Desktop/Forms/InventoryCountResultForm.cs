using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>Shown once a count is completed: what matched, what was missing or extra, and what it cost.</summary>
public sealed class InventoryCountResultForm : KryptonForm
{
    private static readonly Color Loss = Color.FromArgb(185, 28, 28);
    private static readonly Color Gain = Color.FromArgb(21, 128, 61);

    private readonly List<(string Label, string Value)> _rows = [];
    private readonly TableLayoutPanel _table;
    private readonly KryptonButton _print;

    public InventoryCountResultForm(InventoryCountSummary summary, string sessionTitle, string? currency, Action printDifferences)
    {
        Text = "نتيجة الجرد";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var headline = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontBold(11.5f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, 0, 0, 10),
            Text = PopupStyle.Rtl($"تم إتمام الجرد: {sessionTitle}\n" + (summary switch
            {
                { Counted: 0 } => "لم تُعدّ أي تشغيلة، فلم يتغير المخزون.",
                { HasDifferences: false } => "كل ما عددته مطابق، فلم يتغير المخزون.",
                _ => "عُدّل المخزون حسب ما عددته."
            }))
        };
        PopupStyle.AutoHeight(headline);

        _table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
        Row("تشغيلات معدودة", $"{summary.Counted:N0}");
        Row("مطابقة", $"{summary.Matching:N0}");
        Row("فيها عجز", Difference(summary.ShortBatches, summary.ShortQuantity, summary.ShortValueMinor), summary.ShortBatches > 0 ? Loss : null);
        Row("فيها زيادة", Difference(summary.ExtraBatches, summary.ExtraQuantity, summary.ExtraValueMinor), summary.ExtraBatches > 0 ? Gain : null);
        Row("لم تُعدّ (بقيت كما هي)", $"{summary.NotCounted:N0}");
        Row("صافي الأثر بالتكلفة", summary.NetMinor switch
        {
            < 0 => $"خسارة {Money.FormatPlain(-summary.NetMinor, currency)}",
            > 0 => $"ربح {Money.FormatPlain(summary.NetMinor, currency)}",
            _ => "لا يوجد"
        }, summary.NetMinor switch { < 0 => Loss, > 0 => Gain, _ => null }, strong: true);

        _print = PopupStyle.PrintButton("طباعة الفروق", printDifferences);
        _print.Visible = summary.HasDifferences;
        var close = new KryptonButton { Text = "إغلاق", DialogResult = DialogResult.OK };
        AppTheme.StyleSecondaryButton(close, 10.5f);
        _print.MinimumSize = close.MinimumSize = Size.Empty;
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 74, BackColor = Color.White, RightToLeft = RightToLeft.No };
        footer.Controls.Add(_print);
        footer.Controls.Add(close);
        footer.Resize += (_, _) =>
        {
            _print.SetBounds(footer.ClientSize.Width - 28 - 170, 14, 170, 46);
            close.SetBounds(28, 14, 120, 46);
        };

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(28, 16, 28, 8), AutoScroll = true };
        body.Controls.Add(_table);
        body.Controls.Add(headline);
        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        AcceptButton = CancelButton = close;
        ClientSize = PopupStyle.FormSize(620, 500);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            Height += _table.Bottom + body.Padding.Bottom + 8 - body.ClientSize.Height;
            PopupStyle.KeepOnScreen(this);
        };

        string Difference(int batches, long quantity, long value) =>
            batches == 0 ? "0" : $"{batches:N0} (الكمية {quantity:N0})\nبتكلفة {Money.FormatPlain(value, currency)}";
    }

    public string TextForTests => string.Join("\n", _rows.Select(r => $"{r.Label}: {r.Value}"));
    public bool OffersPrintForTests => _print.Visible;
    public void PrintForTests() => _print.PerformClick();

    private void Row(string label, string value, Color? color = null, bool strong = false)
    {
        _rows.Add((label, PopupStyle.Plain(value)));
        var row = _table.RowCount = _rows.Count;
        _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _table.Controls.Add(Cell(label, AppTheme.TextPrimary, strong), 1, row - 1);
        _table.Controls.Add(Cell(value, color ?? AppTheme.TextPrimary, bold: true), 0, row - 1);
    }

    private static Label Cell(string text, Color color, bool bold) => new()
    {
        Text = PopupStyle.Rtl(text),
        AutoSize = true,
        Anchor = AnchorStyles.Right,
        Font = bold ? AppTheme.FontBold(10.5f) : AppTheme.FontRegular(10.5f),
        ForeColor = color,
        TextAlign = ContentAlignment.MiddleRight,
        RightToLeft = RightToLeft.No,
        Margin = new Padding(8)
    };
}
