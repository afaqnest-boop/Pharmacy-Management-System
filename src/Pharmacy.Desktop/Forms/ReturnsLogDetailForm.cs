using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class ReturnsLogDetailForm : KryptonForm
{
    private readonly Action? _printReceipt;
    private readonly Label _header;
    private readonly KryptonDataGridView _grid;
    private readonly CapturedGridPager _pager;

    /// <summary>The medicine and batch of each line, in the order of the lines.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(string MedicineId, string? BatchId)> LineRecords { get; init; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SummaryText { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> LineTexts { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPrintReceipt => _printReceipt is not null;

    public ReturnsLogDetailForm(
        string title,
        string summary,
        IReadOnlyList<(string Name, string Batch, string Expiry, string Qty, string Extra)> lines,
        Action? printReceipt)
    {
        Text = title;
        Size = new Size(860, 520);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);
        _printReceipt = printReceipt;
        SummaryText = summary;
        LineTexts = lines.Select(line => $"{line.Name} · {line.Qty}").ToList();

        var header = _header = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 8, 16, 4),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Text = PopupStyle.Rtl(summary)
        };
        PopupStyle.AutoHeight(header);

        var grid = _grid = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(grid);
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        grid.Columns.Add("Name", "الصنف");
        grid.Columns.Add("Batch", "التشغيلة");
        grid.Columns.Add("Expiry", "الصلاحية");
        grid.Columns.Add("Qty", "الكمية");
        grid.Columns.Add("Extra", "التفاصيل");
        foreach (var line in lines)
        {
            grid.Rows.Add(
                line.Name,
                string.IsNullOrWhiteSpace(line.Batch) ? "—" : line.Batch,
                string.IsNullOrWhiteSpace(line.Expiry) ? "—" : line.Expiry,
                line.Qty,
                string.IsNullOrWhiteSpace(line.Extra) ? "—" : line.Extra);
        }

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        var print = new KryptonButton { Text = "طباعة السند" }.AsPrint();
        var close = new KryptonButton { Text = "إغلاق" };
        AppTheme.StylePrimaryButton(print, 10.5f);
        AppTheme.StyleSecondaryButton(close, 10.5f);
        print.Visible = CanPrintReceipt;
        print.Click += (_, _) => _printReceipt?.Invoke();
        close.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(print);
        footer.Controls.Add(close);
        footer.Resize += (_, _) =>
        {
            close.Size = new Size(110, 40);
            print.Size = new Size(150, 40);
            close.Top = print.Top = footer.Padding.Top;
            close.Left = footer.Padding.Left;
            print.Left = footer.ClientSize.Width - footer.Padding.Right - print.Width;
        };
        CancelButton = close;

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(grid);
        var pager = _pager = CapturedGridPager.Attach(gridHost, grid, hideWhenSinglePage: true);
        PopupStyle.PrepareGrid(grid, openOnDoubleClick: true);
        PopupStyle.FitColumns(grid, "Name", "Extra");
        pager.Capture(resetPage: true);
        host.Controls.Add(gridHost);
        host.Controls.Add(footer);
        host.Controls.Add(header);
        var bodyScroll = GridPageScrollHost.Wrap(host, [footer], grid);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            bodyScroll.GrowFormToFit(this);
        };
    }

    /// <summary>Call before showing the window: it points at the number and amounts of the return.</summary>
    public void HighlightHeader() => Shown += (_, _) => AttentionFlash.Figure(_header);

    /// <summary>Call before showing the window: it points at the line of one medicine, from the given batch when it is there.</summary>
    public void HighlightLine(string medicineId, string? batchId) => Shown += (_, _) =>
    {
        var lines = LineRecords.ToList();
        var index = lines.FindIndex(l => l.MedicineId == medicineId && l.BatchId == batchId);
        AttentionFlash.Row(_grid, _pager, index >= 0 ? index : lines.FindIndex(l => l.MedicineId == medicineId));
    };

    public static string MoneyLine(
        long merchandise,
        long debt,
        long refund,
        string? method,
        string? accountId,
        string? accountName,
        bool accountActive,
        string? currency)
    {
        if (refund > 0 && method == PaymentMethods.SupplierCredit)
            return $"قيمة البضاعة: {Money.Format(merchandise, currency)} · " +
                   $"إلغاء الدين: {Money.Format(debt, currency)} · " +
                   $"بقي رصيداً لي عند المورد: {Money.Format(refund, currency)}";
        var methodText = refund > 0 && !string.IsNullOrWhiteSpace(method)
            ? " · " + SalePaymentRules.DescribePaymentMethod(method)
              + " · " + FinancialAccountDisplay.AccountColumn(accountId, accountName, accountActive)
            : "";
        return $"قيمة البضاعة: {Money.Format(merchandise, currency)} · " +
               $"إلغاء الدين: {Money.Format(debt, currency)} · " +
               $"المردود النقدي: {Money.Format(refund, currency)}{methodText}";
    }

    public static string DispositionLabel(string? disposition) =>
        disposition == SaleReturnDispositions.Resellable ? "قابلة للبيع" : "غير قابلة للبيع";

    public static string WriteOffLabel(string? reason) => reason switch
    {
        SaleReturnWriteOffReasons.Expired => "منتهي",
        SaleReturnWriteOffReasons.Damaged => "تالف",
        SaleReturnWriteOffReasons.Unfit => "غير صالح",
        _ => "—"
    };
}
