using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SaleReturnDetailForm : KryptonForm
{
    private readonly Label _lblHeader;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnPrint = new() { Text = "طباعة السند" };
    private readonly ReturnReceiptDocument? _receipt;
    private readonly PharmacySettings? _settings;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SummaryText => PopupStyle.Plain(_lblHeader.Text);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> LineTexts { get; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPrint => _receipt is not null && _settings is not null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PrintButtonText => _btnPrint.Text;

    public SaleReturnDetailForm(
        SaleReturnRecord record,
        string? currencySymbol,
        ReturnReceiptDocument? receipt = null,
        PharmacySettings? settings = null)
    {
        Text = "تفاصيل المرتجع";
        Size = new Size(820, 480);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);
        _receipt = receipt;
        _settings = settings;

        var method = record.RefundMinor > 0 && !string.IsNullOrWhiteSpace(record.RefundMethod)
            ? " · " + SalePaymentRules.DescribePaymentMethod(record.RefundMethod)
              + " · " + FinancialAccountDisplay.AccountColumn(record.FinancialAccountId, record.FinancialAccountNameAr, record.FinancialAccountIsActive)
            : "";
        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 8, 16, 4),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Text = PopupStyle.Rtl(
                $"مرتجع {record.ReturnNumber} · {UtcClock.FormatLocalDateTime(record.ReturnDateUtc)}\n" +
                $"قيمة البضاعة: {Money.Format(record.MerchandiseValueMinor, currencySymbol)} · " +
                $"إلغاء الدين: {Money.Format(record.DebtCancelledMinor, currencySymbol)} · " +
                $"المرتجع: {Money.Format(record.RefundMinor, currencySymbol)}{method}")
        };
        PopupStyle.AutoHeight(_lblHeader);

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
        AppTheme.StylePrimaryButton(_btnPrint, 10.5f);
        AppTheme.StyleSecondaryButton(close, 10.5f);
        _btnPrint.Visible = CanPrint;
        _btnPrint.Click += (_, _) =>
        {
            if (_receipt is null || _settings is null) return;
            ReceiptPrinter.PrintOrPreviewReturn(_receipt, _settings, previewOnly: false, owner: this);
        };
        close.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(_btnPrint);
        footer.Controls.Add(close);
        footer.Resize += (_, _) =>
        {
            close.Size = new Size(110, 40);
            _btnPrint.Size = new Size(150, 40);
            close.Top = _btnPrint.Top = footer.Padding.Top;
            close.Left = footer.Padding.Left;
            _btnPrint.Left = footer.ClientSize.Width - footer.Padding.Right - _btnPrint.Width;
        };
        CancelButton = close;

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(_grid);
        var pager = CapturedGridPager.Attach(gridHost, _grid, hideWhenSinglePage: true);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: true);
        PopupStyle.FitColumns(_grid, "Name", "Reason");
        pager.Capture(resetPage: true);
        host.Controls.Add(gridHost);
        host.Controls.Add(footer);
        host.Controls.Add(_lblHeader);
        var bodyScroll = GridPageScrollHost.Wrap(host, [footer], _grid);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            bodyScroll.GrowFormToFit(this);
        };
    }

    private static string ReasonLabel(string? reason) => reason switch
    {
        SaleReturnWriteOffReasons.Expired => "منتهي",
        SaleReturnWriteOffReasons.Damaged => "تالف",
        SaleReturnWriteOffReasons.Unfit => "غير صالح",
        _ => "—"
    };
}
