using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Sales that took more than the book stock, waiting for someone to say which batch the units came from.</summary>
public sealed class SaleShortagesControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonDataGridView _grid = new();
    private readonly KryptonButton _btnSettle = new() { Text = "تسوية المحدد" };
    private readonly KryptonButton _btnPrint;
    private readonly Label _lblHint = new();
    private readonly CapturedGridPager _pager;
    private readonly DateRangeFilter _period;
    private List<SaleShortage> _all = [];
    private List<SaleShortage> _shortages = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ShortageCountForTests => _shortages.Count;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanSettleForTests => _btnSettle.Enabled;

    public SaleShortagesControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        var card = AppTheme.CreateCardPanel(new Padding(16));
        card.Dock = DockStyle.Fill;

        _lblHint.Dock = DockStyle.Fill;
        _lblHint.Font = AppTheme.FontRegular(10.5f);
        _lblHint.ForeColor = AppTheme.TextMuted;
        _lblHint.TextAlign = ContentAlignment.MiddleRight;

        AppTheme.StylePrimaryButton(_btnSettle, 10.5f);
        // Above the table: under it, a small screen would hide the button until the page is scrolled.
        _btnSettle.Dock = DockStyle.Left;
        _btnSettle.Width = 190;
        _btnSettle.Click += (_, _) => SettleSelected();

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add("Date", "وقت البيع");
        _grid.Columns.Add("Invoice", "رقم الفاتورة");
        _grid.Columns.Add("Medicine", "الدواء");
        _grid.Columns.Add("Qty", "الناقص (حبة)");
        _grid.Columns.Add("Cashier", "البائع");
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                SettleSelected();
        };
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);

        _btnPrint = PopupStyle.Button("طباعة", () => ReportExportHelper.PrintLog(this, _grid, _pager!, "مبيعات تحتاج تسوية",
            $"الفترة {_period!.Period.Describe()} - {_services.CurrentSettings.PharmacyName}", $"عدد السجلات: {_shortages.Count}", _services.PrintContext));
        _period = new DateRangeFilter("الكل", _btnPrint);
        _period.RangeChanged += (_, _) => ShowRows();

        card.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(card, _grid);
        card.Controls.Add(_period);
        var top = new Panel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(0, 0, 0, 12), BackColor = Color.White };
        top.Controls.Add(_lblHint);
        top.Controls.Add(_btnSettle);
        card.Controls.Add(top);
        Controls.Add(card);
        GridPageScrollHost.Wrap(this, null, _grid);
    }

    public void RefreshData()
    {
        _all = _services.Sales.GetOpenShortages(_services.RequireUserId());
        _period.SetStart(_all.Select(s => s.SaleDateUtc));
        ShowRows();
    }

    private void ShowRows()
    {
        _shortages = _all.Where(s => _period.Contains(s.SaleDateUtc)).ToList();
        _grid.Rows.Clear();
        foreach (var shortage in _shortages)
        {
            var row = _grid.Rows.Add(
                UtcClock.FormatLocalDateTime(shortage.SaleDateUtc),
                shortage.InvoiceNumber,
                HumanIdRules.FormatNameWithCode(shortage.MedicineArabicName, shortage.MedicineCode),
                shortage.OpenQuantity,
                shortage.CashierFullName);
            _grid.Rows[row].Tag = shortage;
        }

        AppTheme.FitArabicGridColumns(_grid, maxColWidth: 260);
        _pager.Capture(resetPage: true);
        _btnPrint.Enabled = _shortages.Count > 0;
        _btnSettle.Enabled = _shortages.Count > 0;
        _lblHint.Text = PopupStyle.Rtl(_all.Count == 0
            ? "لا توجد مبيعات تحتاج تسوية."
            : _shortages.Count == 0 ? $"لا نواقص في هذه الفترة. خارجها: {_all.Count}."
            : "سجّل فاتورة الشراء أو المرتجع الناقص أولاً إن وجد، ثم سوِّ النقص.");
    }

    public bool ShowShortage(string shortageId)
    {
        _period.Reset();
        RefreshData();
        return AttentionFlash.Row(_grid, _pager, _shortages.FindIndex(s => s.Id == shortageId));
    }

    private void SettleSelected()
    {
        if (_grid.SelectedRows.Count == 0 || _grid.SelectedRows[0].Tag is not SaleShortage shortage)
            return;
        try
        {
            using var form = new SaleShortageSettleForm(_services, shortage);
            if (!form.HasBatches)
            {
                AppTheme.ShowRtlMessage(this, "لا توجد تشغيلة مناسبة لهذا الدواء. أدخل فاتورة الشراء أو أضف الكمية من شاشة المخزون، ثم عد للتسوية.",
                    "تسوية النقص", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            AppTheme.PolishText(form);
            form.ShowDialog(FindForm());
        }
        catch (InvalidOperationException ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تسوية النقص", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        RefreshData();
    }
}
