using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class InvoiceDetailForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _saleId;
    private readonly Label _lblHeader;
    private readonly Label _lblNotice;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnPrint = new() { Text = "إعادة طباعة" };
    private readonly KryptonButton _btnReturn = new() { Text = "إرجاع" };
    private readonly KryptonButton _btnVoid = new() { Text = "إلغاء الفاتورة" };
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private readonly KryptonDataGridView _returnsGrid;
    private readonly Panel _returnsHost;
    private readonly Panel _footer;
    private Sale? _sale;
    private List<SaleReturnRecord> _returns = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Changed { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool VoidActionAvailable => _btnVoid.Visible;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ReturnActionVisible => _btnReturn.Visible;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HeaderText => _lblHeader.Text;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HeaderTextIsFullyVisible => WrappedTextFits(_lblHeader);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? FirstItemName =>
        _grid.Rows.Count == 0 ? null : Convert.ToString(_grid.Rows[0].Cells["Name"].Value);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PostedReturnCount => _returns.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SaleReturnRecord? PostedReturn(int index) =>
        index >= 0 && index < _returns.Count ? _returns[index] : null;

    public InvoiceDetailForm(AppServices services, string saleId)
    {
        _services = services;
        _saleId = saleId;

        Text = "تفاصيل الفاتورة";
        Size = new Size(820, 620);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 96,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 8, 16, 4),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _lblNotice = new Label
        {
            Dock = DockStyle.Top,
            Height = 0,
            Visible = false,
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.Danger,
            Padding = new Padding(16, 0, 16, 8),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        ApplyGridRtlAlignment(_grid);
        _grid.Columns.Add("Name", "الصنف");
        _grid.Columns.Add("Qty", "الكمية");
        _grid.Columns.Add("Price", "السعر");
        _grid.Columns.Add("Total", "الإجمالي");
        _grid.Columns["Name"]!.FillWeight = 40;
        _grid.Columns["Qty"]!.FillWeight = 18;
        _grid.Columns["Price"]!.FillWeight = 20;
        _grid.Columns["Total"]!.FillWeight = 22;

        _footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        AppTheme.StylePrimaryButton(_btnPrint, 10.5f);
        AppTheme.StyleSecondaryButton(_btnReturn, 10.5f);
        AppTheme.StyleDangerButton(_btnVoid, 10.5f);
        AppTheme.StyleSecondaryButton(_btnClose, 10.5f);
        _btnPrint.Click += (_, _) => Reprint();
        _btnReturn.Click += (_, _) => OpenReturn();
        _btnVoid.Click += (_, _) => VoidInvoice();
        _btnClose.Click += (_, _) => Close();
        _footer.Controls.Add(_btnPrint);
        _footer.Controls.Add(_btnReturn);
        _footer.Controls.Add(_btnVoid);
        _footer.Controls.Add(_btnClose);
        _footer.Resize += (_, _) => LayoutFooter();

        _returnsGrid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_returnsGrid);
        ApplyGridRtlAlignment(_returnsGrid);
        _returnsGrid.Columns.Add("Number", "رقم المرتجع");
        _returnsGrid.Columns.Add("Date", "التاريخ");
        _returnsGrid.Columns.Add("Merchandise", "قيمة البضاعة");
        _returnsGrid.Columns.Add("Debt", "إلغاء الدين");
        _returnsGrid.Columns.Add("Refund", "المرتجع");
        _returnsGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                OpenSelectedReturn();
        };

        var returnsCaption = new Label
        {
            Dock = DockStyle.Top,
            Height = 28,
            Text = "\u200Fالمرتجعات المسجلة",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _returnsHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 0,
            Visible = false,
            BackColor = Color.White,
            Padding = new Padding(12, 0, 12, 8)
        };
        _returnsHost.Controls.Add(_returnsGrid);
        _returnsHost.Controls.Add(returnsCaption);

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(_grid);
        host.Controls.Add(gridHost);
        host.Controls.Add(_returnsHost);
        host.Controls.Add(_footer);
        host.Controls.Add(_lblNotice);
        host.Controls.Add(_lblHeader);
        host.Resize += (_, _) => FitWrappedLabels();

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            LayoutFooter();
            FitWrappedLabels();
        };
        Load += (_, _) => Reload();
        Reload();
    }

    private void Reload()
    {
        var workspace = _services.SalesCheckout.GetSaleReturnWorkspace(_saleId);
        _sale = workspace?.Sale;
        _grid.Rows.Clear();
        if (_sale is null || workspace is null)
        {
            _lblHeader.Text = "\u200F" + SaleVoidRules.NotFoundMessage;
            _lblNotice.Visible = false;
            _lblNotice.Height = 0;
            FitWrappedLabels();
            _btnPrint.Enabled = false;
            _btnVoid.Visible = false;
            _btnReturn.Visible = false;
            ShowReturns([]);
            return;
        }

        var cur = _services.CurrentSettings.CurrencySymbol;
        var voidBlock = _sale.Status == SaleStatuses.Voided
            ? $"\nملغاة بواسطة {(_sale.VoidedByFullName ?? "—")} في {FormatWhen(_sale.VoidedAtUtc)}\nالسبب: {_sale.VoidReason ?? "—"}"
            : "";
        _lblHeader.Text =
            "\u200F" + $"فاتورة {_sale.InvoiceNumber} · {SaleStatuses.Describe(_sale.Status)}\n" +
            $"{UtcClock.FormatLocalDateTime(_sale.SaleDateUtc)} · {(_sale.CustomerName ?? "عميل نقدي")} · الصيدلي: {_sale.CashierFullName ?? "—"}\n" +
            $"الصافي: {Money.Format(_sale.NetTotalMinor, cur)} · المدفوع: {Money.Format(_sale.PaidAmountMinor, cur)} · المتبقي: {Money.Format(_sale.CollectibleRemainingMinor, cur)} · {SalePaymentRules.DescribePaymentStatus(_sale.PaymentStatus)}" +
            voidBlock;

        var collected = _sale.PaidAmountMinor > 0 && _sale.Status == SaleStatuses.Completed;
        _lblNotice.Text = collected ? "\u200F" + SaleVoidRules.CollectedMoneyMessage : "";
        _lblNotice.Visible = collected;
        if (!collected)
            _lblNotice.Height = 0;
        FitWrappedLabels();

        foreach (var item in _sale.Items)
        {
            _grid.Rows.Add(
                item.MedicineArabicName,
                QtyLabel(item),
                Money.Format(item.UnitPriceMinor, cur),
                Money.Format(item.LineTotalMinor, cur));
        }

        _btnPrint.Enabled = true;
        _btnReturn.Visible = true;
        var canVoid = SaleVoidPrompt.IsAdmin(_services) && SaleVoidRules.IsEligible(_sale.Status, _sale.PaidAmountMinor);
        _btnVoid.Visible = canVoid && workspace.Returns.Count == 0 && !_services.SalesCheckout.HasPostedReturn(_saleId);
        ShowReturns(workspace.Returns);
        LayoutFooter();
    }

    private void ShowReturns(IReadOnlyList<SaleReturnRecord> returns)
    {
        _returns = returns.ToList();
        _returnsGrid.Rows.Clear();
        var cur = _services.CurrentSettings.CurrencySymbol;
        foreach (var item in _returns)
        {
            var index = _returnsGrid.Rows.Add(
                item.ReturnNumber,
                UtcClock.FormatLocalDateTime(item.ReturnDateUtc),
                Money.Format(item.MerchandiseValueMinor, cur),
                Money.Format(item.DebtCancelledMinor, cur),
                Money.Format(item.RefundMinor, cur));
            _returnsGrid.Rows[index].Tag = item.Id;
        }

        var show = _returns.Count > 0;
        _returnsHost.Visible = show;
        _returnsHost.Height = show ? 168 : 0;
    }

    private void OpenReturn()
    {
        if (_sale is null) return;
        using var dialog = new SaleReturnForm(_services, _sale.Id);
        AppTheme.PolishText(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        Changed = true;
        Reload();
    }

    private void OpenSelectedReturn()
    {
        if (_returnsGrid.CurrentRow?.Tag is not string id)
            return;
        var record = _returns.FirstOrDefault(item => item.Id == id);
        if (record is null)
            return;
        var recorder = _services.Users.GetAll().FirstOrDefault(user => user.Id == record.RecordedByUserId);
        var receipt = ReturnReceiptDocument.From(
            record,
            _sale?.InvoiceNumber ?? "—",
            _sale?.CustomerName,
            recorder?.FullName);
        using var dialog = new SaleReturnDetailForm(
            record,
            _services.CurrentSettings.CurrencySymbol,
            receipt,
            _services.CurrentSettings);
        AppTheme.PolishText(dialog);
        dialog.ShowDialog(this);
    }

    private void Reprint()
    {
        if (_sale is null) return;
        var fresh = _services.SalesCheckout.GetById(_sale.Id) ?? _sale;
        ReceiptPrinter.PrintOrPreview(fresh, _services.CurrentSettings, previewOnly: false, owner: this);
    }

    private void VoidInvoice()
    {
        if (_sale is null) return;
        try
        {
            if (!SaleVoidPrompt.TryVoid(this, _services, _sale))
                return;
            Changed = true;
            Reload();
            AppTheme.ShowRtlMessage(this, "تم إلغاء الفاتورة وإرجاع الكميات إلى المخزون.", "إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Reload();
        }
    }

    private static string QtyLabel(SaleItem item)
    {
        var factor = item.PackagingFactor < 1 ? 1 : item.PackagingFactor;
        var unit = string.IsNullOrWhiteSpace(item.PackagingUnitNameAr) ? "حبة" : item.PackagingUnitNameAr!;
        if (item.PackagingQty is int pack && factor > 1)
            return $"{pack} {unit}";
        return $"{item.Quantity} حبة";
    }

    private static string FormatWhen(string? utc) =>
        string.IsNullOrWhiteSpace(utc) ? "—" : UtcClock.FormatLocalDateTime(utc);

    private void FitWrappedLabels()
    {
        FitWrappedLabel(_lblHeader, 72);
        if (_lblNotice.Visible)
            FitWrappedLabel(_lblNotice, 28);
    }

    private static void FitWrappedLabel(Label label, int minimumHeight)
    {
        var needed = WrappedTextHeight(label);
        var height = Math.Max(minimumHeight, needed);
        if (label.Height != height)
            label.Height = height;
    }

    private static bool WrappedTextFits(Label label) =>
        label.ClientSize.Height >= WrappedTextHeight(label) - label.Padding.Vertical;

    private static int WrappedTextHeight(Label label)
    {
        var available = label.Width > label.Padding.Horizontal
            ? label.Width
            : label.Parent?.ClientSize.Width ?? 760;
        available = Math.Max(80, available - label.Padding.Horizontal);
        var measured = TextRenderer.MeasureText(
            label.Text,
            label.Font,
            new Size(available, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.Right | TextFormatFlags.TextBoxControl);
        return measured.Height + label.Padding.Vertical + 10;
    }

    private void LayoutFooter()
    {
        const int h = 40;
        Fit(_btnPrint, h, 140);
        Fit(_btnReturn, h, 110);
        Fit(_btnVoid, h, 150);
        Fit(_btnClose, h, 110);
        var y = _footer.Padding.Top;
        _btnPrint.Top = _btnReturn.Top = _btnVoid.Top = _btnClose.Top = y;
        _btnClose.Left = _footer.Padding.Left;
        var right = _footer.ClientSize.Width - _footer.Padding.Right;
        if (_btnVoid.Visible)
        {
            _btnVoid.Left = right - _btnVoid.Width;
            right = _btnVoid.Left - 8;
        }
        _btnPrint.Left = right - _btnPrint.Width;
        right = _btnPrint.Left - 8;
        if (_btnReturn.Visible)
            _btnReturn.Left = right - _btnReturn.Width;
    }

    private static void Fit(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        btn.Size = new Size(Math.Max(minWidth, textW + 36), height);
    }

    private static void ApplyGridRtlAlignment(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
    }
}
