using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>
/// Entry screen for supplier returns. Selecting a purchase opens the existing purchase-detail return workflow.
/// </summary>
public sealed class SupplierReturnControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch = new();
    private readonly KryptonDataGridView _grid = new();
    private readonly KryptonButton _btnOpen = new() { Text = "فتح فاتورة المشتريات" };
    private readonly Label _lblHint = new();
    private List<Purchase> _purchases = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PurchaseCount => _grid.Rows.Count;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedPurchaseId =>
        _grid.SelectedRows.Count == 0 ? null : _grid.SelectedRows[0].Tag as string;

    public SupplierReturnControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        var card = AppTheme.CreateCardPanel(new Padding(16));
        card.Dock = DockStyle.Fill;

        _lblHint.Dock = DockStyle.Top;
        _lblHint.Height = 36;
        _lblHint.Text = "\u200Fاختر فاتورة مشتريات لفتح تفاصيلها وتسجيل مرتجع المورد من الشاشة الحالية.";
        _lblHint.Font = AppTheme.FontRegular(10.5f);
        _lblHint.ForeColor = AppTheme.TextMuted;
        _lblHint.TextAlign = ContentAlignment.MiddleRight;
        _lblHint.RightToLeft = RightToLeft.No;

        _txtSearch.Dock = DockStyle.Top;
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.CueHint.CueHintText = "ابحث برقم الفاتورة أو المورد";
        AppTheme.ProtectInputBorders(_txtSearch);
        _txtSearch.TextChanged += (_, _) => BindRows();

        AppTheme.StyleSuccessButton(_btnOpen, 10.5f);
        _btnOpen.Dock = DockStyle.Bottom;
        _btnOpen.Height = 44;
        _btnOpen.Click += (_, _) => OpenSelectedPurchase();

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add("Inv", "رقم الفاتورة");
        _grid.Columns.Add("Date", "التاريخ");
        _grid.Columns.Add("Supplier", "المورد");
        _grid.Columns.Add("Total", "الصافي");
        _grid.Columns.Add("Remaining", "المتبقي");
        _grid.CellDoubleClick += (_, _) => OpenSelectedPurchase();

        card.Controls.Add(_grid);
        card.Controls.Add(_btnOpen);
        card.Controls.Add(_txtSearch);
        card.Controls.Add(_lblHint);
        Controls.Add(card);
    }

    public void RefreshData()
    {
        _purchases = _services.PurchaseReceiving.GetRecent(80).ToList();
        BindRows();
    }

    public void SearchForTests(string query) => _txtSearch.Text = query ?? "";

    public void SelectPurchaseForTests(int index)
    {
        if (index < 0 || index >= _grid.Rows.Count)
            return;
        _grid.ClearSelection();
        _grid.Rows[index].Selected = true;
    }

    private void BindRows()
    {
        var query = _txtSearch.Text.Trim();
        var cur = _services.CurrentSettings.CurrencySymbol;
        _grid.Rows.Clear();
        foreach (var purchase in _purchases)
        {
            if (!string.IsNullOrWhiteSpace(query)
                && !(purchase.InvoiceNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                && !(purchase.SupplierName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                continue;

            _grid.Rows.Add(
                purchase.InvoiceNumber ?? "",
                UtcClock.FormatLocalDateTime(purchase.PurchaseDateUtc) ?? "",
                string.IsNullOrWhiteSpace(purchase.SupplierName) ? "—" : purchase.SupplierName!,
                Money.Format(purchase.TotalCostMinor, cur) ?? "",
                Money.Format(purchase.CollectibleRemainingMinor, cur) ?? "");
            _grid.Rows[^1].Tag = purchase.Id;
        }

        AppTheme.FitArabicGridColumns(_grid, maxColWidth: 280);
        _btnOpen.Enabled = _grid.Rows.Count > 0;
    }

    private void OpenSelectedPurchase()
    {
        var purchaseId = SelectedPurchaseId;
        if (string.IsNullOrWhiteSpace(purchaseId) && _grid.Rows.Count > 0)
            purchaseId = _grid.Rows[0].Tag as string;
        if (string.IsNullOrWhiteSpace(purchaseId))
            return;

        using var detail = new PurchaseDetailForm(_services, purchaseId);
        AppTheme.PolishText(detail);
        detail.ShowDialog(FindForm());
        RefreshData();
    }
}
