using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SalesHistoryForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly KryptonDateTimePicker _from;
    private readonly KryptonDateTimePicker _to;
    private readonly KryptonTextBox _search = new();
    private readonly KryptonComboBox _status = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnDetails = new() { Text = "تفاصيل" };
    private readonly KryptonButton _btnPrint = new() { Text = "إعادة طباعة" };
    private readonly KryptonButton _btnVoid = new() { Text = "إلغاء الفاتورة" };
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private List<Sale> _rows = [];

    public SalesHistoryForm(AppServices services)
    {
        _services = services;
        Text = "سجل المبيعات";
        Size = new Size(980, 680);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var today = DateTime.Today;
        _from = CreateDate(today.AddDays(-6));
        _to = CreateDate(today);
        AppTheme.StyleTextBox(_search, 10.5f);
        _search.CueHint.CueHintText = "رقم الفاتورة أو اسم العميل";
        _search.RightToLeft = RightToLeft.Yes;
        _search.Width = 220;
        _status.Items.AddRange(new object[] { "الكل", "مكتملة", "ملغاة" });
        _status.SelectedIndex = 0;
        _status.Width = 120;

        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 56,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(12, 8, 12, 8),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var btnSearch = new KryptonButton { Text = "بحث" };
        AppTheme.StylePrimaryButton(btnSearch, 10.5f);
        btnSearch.Size = new Size(90, AppTheme.InputHeight(10.5f));
        btnSearch.Click += (_, _) => LoadRows();
        filters.Controls.Add(btnSearch);
        filters.Controls.Add(_status);
        filters.Controls.Add(_search);
        filters.Controls.Add(_to);
        filters.Controls.Add(Caption("إلى"));
        filters.Controls.Add(_from);
        filters.Controls.Add(Caption("من"));

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _grid.Columns.Add("Inv", "رقم الفاتورة");
        _grid.Columns.Add("Date", "التاريخ");
        _grid.Columns.Add("Customer", "العميل");
        _grid.Columns.Add("Cashier", "الصيدلي");
        _grid.Columns.Add("Net", "الصافي");
        _grid.Columns.Add("Pay", "حالة الدفع");
        _grid.Columns.Add("Status", "حالة الفاتورة");
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.CellDoubleClick += (_, _) => OpenDetails();

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        AppTheme.StylePrimaryButton(_btnDetails, 10.5f);
        AppTheme.StylePrimaryButton(_btnPrint, 10.5f);
        AppTheme.StyleDangerButton(_btnVoid, 10.5f);
        AppTheme.StyleSecondaryButton(_btnClose, 10.5f);
        _btnVoid.Visible = SaleVoidPrompt.IsAdmin(_services);
        _btnDetails.Click += (_, _) => OpenDetails();
        _btnPrint.Click += (_, _) => Reprint();
        _btnVoid.Click += (_, _) => VoidSelected();
        _btnClose.Click += (_, _) => Close();
        footer.Controls.Add(_btnDetails);
        footer.Controls.Add(_btnPrint);
        footer.Controls.Add(_btnVoid);
        footer.Controls.Add(_btnClose);
        footer.Resize += (_, _) => LayoutFooter(footer);

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(_grid);
        host.Controls.Add(gridHost);
        host.Controls.Add(footer);
        host.Controls.Add(filters);

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            LayoutFooter(footer);
        };
        Load += (_, _) => LoadRows();
    }

    private void LoadRows()
    {
        var status = _status.SelectedIndex switch
        {
            1 => SaleStatuses.Completed,
            2 => SaleStatuses.Voided,
            _ => (string?)null
        };
        _rows = _services.SalesCheckout.Search(new SaleHistoryQuery
        {
            LocalFrom = _from.Value.Date,
            LocalTo = _to.Value.Date,
            Text = _search.Text,
            Status = status,
            Limit = SaleVoidRules.MaxHistoryResults
        }).ToList();

        var cur = _services.CurrentSettings.CurrencySymbol;
        _grid.Rows.Clear();
        foreach (var sale in _rows)
        {
            var index = _grid.Rows.Add(
                sale.InvoiceNumber,
                UtcClock.FormatLocalDateTime(sale.SaleDateUtc),
                string.IsNullOrWhiteSpace(sale.CustomerName) ? "عميل نقدي" : sale.CustomerName,
                sale.CashierFullName ?? "—",
                Money.Format(sale.NetTotalMinor, cur),
                SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus),
                SaleStatuses.Describe(sale.Status));
            _grid.Rows[index].Tag = sale.Id;
        }

        UpdateButtons();
    }

    private Sale? SelectedSale()
    {
        if (_grid.SelectedRows.Count == 0) return null;
        var id = _grid.SelectedRows[0].Tag as string;
        return _rows.FirstOrDefault(s => s.Id == id);
    }

    private void UpdateButtons()
    {
        var sale = SelectedSale();
        var has = sale is not null;
        _btnDetails.Enabled = has;
        _btnPrint.Enabled = has;
        _btnVoid.Enabled = has
            && SaleVoidRules.IsEligible(sale!.Status, sale.PaidAmountMinor)
            && !_services.SalesCheckout.HasPostedReturn(sale.Id);
    }

    private void OpenDetails()
    {
        var sale = SelectedSale();
        if (sale is null) return;
        using var dlg = new InvoiceDetailForm(_services, sale.Id);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(this);
        if (dlg.Changed)
            LoadRows();
    }

    private void Reprint()
    {
        var sale = SelectedSale();
        if (sale is null) return;
        var fresh = _services.SalesCheckout.GetById(sale.Id);
        if (fresh is null)
        {
            AppTheme.ShowRtlMessage(this, SaleVoidRules.NotFoundMessage, "إعادة طباعة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReceiptPrinter.PrintOrPreview(fresh, _services.CurrentSettings, previewOnly: false, owner: this);
    }

    private void VoidSelected()
    {
        var sale = SelectedSale();
        if (sale is null) return;
        try
        {
            var fresh = _services.SalesCheckout.GetById(sale.Id) ?? sale;
            if (!SaleVoidPrompt.TryVoid(this, _services, fresh))
                return;
            LoadRows();
            AppTheme.ShowRtlMessage(this, "تم إلغاء الفاتورة وإرجاع الكميات إلى المخزون.", "إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            LoadRows();
        }
    }

    private static KryptonDateTimePicker CreateDate(DateTime value)
    {
        return new KryptonDateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "yyyy/MM/dd",
            Value = value.Date,
            Width = 130,
            RightToLeft = RightToLeft.No
        };
    }

    private static Label Caption(string text) => new()
    {
        Text = "\u200F" + text,
        AutoSize = true,
        Font = AppTheme.FontBold(10.5f),
        ForeColor = AppTheme.TextPrimary,
        TextAlign = ContentAlignment.MiddleRight,
        Padding = new Padding(6, 8, 6, 0),
        BackColor = Color.White
    };

    private void LayoutFooter(Panel footer)
    {
        const int h = 40;
        Fit(_btnDetails, h, 110);
        Fit(_btnPrint, h, 140);
        Fit(_btnVoid, h, 150);
        Fit(_btnClose, h, 110);
        var y = footer.Padding.Top;
        _btnDetails.Top = _btnPrint.Top = _btnVoid.Top = _btnClose.Top = y;
        _btnClose.Left = footer.Padding.Left;
        var right = footer.ClientSize.Width - footer.Padding.Right;
        if (_btnVoid.Visible)
        {
            _btnVoid.Left = right - _btnVoid.Width;
            right = _btnVoid.Left - 8;
        }
        _btnPrint.Left = right - _btnPrint.Width;
        _btnDetails.Left = _btnPrint.Left - 8 - _btnDetails.Width;
    }

    private static void Fit(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        btn.Size = new Size(Math.Max(minWidth, textW + 36), height);
    }
}
