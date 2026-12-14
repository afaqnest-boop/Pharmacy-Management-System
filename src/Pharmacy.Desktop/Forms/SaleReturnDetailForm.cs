using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SaleReturnDetailForm : KryptonForm
{
    private readonly Label _lblHeader;
    private readonly KryptonDataGridView _grid;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SummaryText => _lblHeader.Text;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> LineTexts { get; }

    public SaleReturnDetailForm(SaleReturnRecord record, string? currencySymbol)
    {
        Text = "تفاصيل المرتجع";
        Size = new Size(820, 480);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var method = record.RefundMinor > 0 && !string.IsNullOrWhiteSpace(record.RefundMethod)
            ? " · " + SalePaymentRules.DescribePaymentMethod(record.RefundMethod)
            : "";
        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 88,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 8, 16, 4),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Text = "\u200F" +
                $"مرتجع {record.ReturnNumber} · {UtcClock.FormatLocalDateTime(record.ReturnDateUtc)}\n" +
                $"قيمة البضاعة: {Money.Format(record.MerchandiseValueMinor, currencySymbol)} · " +
                $"إلغاء الدين: {Money.Format(record.DebtCancelledMinor, currencySymbol)} · " +
                $"المرتجع: {Money.Format(record.RefundMinor, currencySymbol)}{method}"
        };

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _grid.Columns.Add("Name", "الصنف");
        _grid.Columns.Add("Batch", "التشغيلة");
        _grid.Columns.Add("Expiry", "الصلاحية");
        _grid.Columns.Add("Qty", "الكمية");
        _grid.Columns.Add("Disposition", "الحالة");
        _grid.Columns.Add("Reason", "سبب الإسقاط");

        var lines = new List<string>();
        foreach (var item in record.Items)
        {
            var disposition = item.Disposition == SaleReturnDispositions.Resellable ? "قابلة للبيع" : "غير قابلة للبيع";
            var reason = ReasonLabel(item.WriteOffReason);
            var text = $"{item.MedicineArabicName} · {item.Quantity} حبة · {disposition} · {reason}";
            lines.Add(text);
            _grid.Rows.Add(
                item.MedicineArabicName,
                string.IsNullOrWhiteSpace(item.BatchNumber) ? "—" : item.BatchNumber,
                string.IsNullOrWhiteSpace(item.ExpiryDate) ? "—" : item.ExpiryDate,
                $"{item.Quantity} حبة",
                disposition,
                reason);
        }

        LineTexts = lines;

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        var close = new KryptonButton { Text = "إغلاق" };
        AppTheme.StyleSecondaryButton(close, 10.5f);
        close.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(close);
        footer.Resize += (_, _) =>
        {
            close.Size = new Size(110, 40);
            close.Top = footer.Padding.Top;
            close.Left = footer.Padding.Left;
        };
        CancelButton = close;

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(_grid);
        host.Controls.Add(gridHost);
        host.Controls.Add(footer);
        host.Controls.Add(_lblHeader);
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
    }

    private static string ReasonLabel(string? reason) => reason switch
    {
        SaleReturnWriteOffReasons.Expired => "منتهي",
        SaleReturnWriteOffReasons.Damaged => "تالف",
        SaleReturnWriteOffReasons.Unfit => "غير صالح",
        _ => "—"
    };
}
