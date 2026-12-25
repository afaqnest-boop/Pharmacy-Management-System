using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class SuppliersControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnEdit;
    private readonly KryptonButton _btnDetails;
    private readonly Label _kpiTotalVal;
    private readonly Label _kpiDebtorsVal;
    private readonly Label _kpiDebtVal;
    private List<Supplier> _suppliers = [];
    private CapturedGridPager _pager = null!;
    private string _lastQuery = "";

    public SuppliersControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(16);

        const int actionBtnH = 40;
        const int actionGap = 10;
        var actionsTitleH = AppTheme.CaptionHeight(10.5f);

        // —— KPI row ——
        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 0, 0, 0),
            RightToLeft = RightToLeft.Yes
        };
        for (var i = 0; i < 3; i++)
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

        var (card1, v1, _) = AppTheme.CreateKpiCard("إجمالي الموردين", "0", "مسجّلون في النظام", AppTheme.Primary);
        var (card2, v2, _) = AppTheme.CreateKpiCard("موردون لديهم مستحقات", "0", "أرصدة غير مسددة", AppTheme.Warning);
        var (card3, v3, _) = AppTheme.CreateKpiCard("إجمالي المستحقات", "0", "مجموع الأرصدة للموردين", AppTheme.Danger);
        _kpiTotalVal = v1;
        _kpiDebtorsVal = v2;
        _kpiDebtVal = v3;
        PolishKpiLabels(card1, card2, card3);

        kpiRow.Height = card1.Height + 8;
        card1.Dock = DockStyle.Fill;
        card1.Margin = new Padding(0, 0, 8, 0);
        card2.Dock = DockStyle.Fill;
        card2.Margin = new Padding(4, 0, 4, 0);
        card3.Dock = DockStyle.Fill;
        card3.Margin = new Padding(8, 0, 0, 0);
        kpiRow.Controls.Add(card1, 0, 0);
        kpiRow.Controls.Add(card2, 1, 0);
        kpiRow.Controls.Add(card3, 2, 0);

        // —— Toolbar card ——
        var toolbar = AppTheme.CreateCardPanel(new Padding(14, 10, 14, 12));
        toolbar.Dock = DockStyle.Top;
        toolbar.RightToLeft = RightToLeft.No;
        toolbar.Margin = new Padding(0, 12, 0, 0);

        var actionsTitle = new Label
        {
            Text = "\u200Fالإجراءات",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = actionsTitleH,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            BackColor = Color.White
        };

        var btnMargin = new Padding(actionGap, 0, 0, 0);

        var btnAdd = new KryptonButton { Text = "إضافة مورد", Margin = btnMargin };
        AppTheme.StylePrimaryButton(btnAdd, 10f);
        FitActionButton(btnAdd, actionBtnH);
        btnAdd.Click += (_, _) => EditSupplier(null);

        // Disabled until a grid row is selected (same pattern as Users).
        _btnEdit = new KryptonButton { Text = "تعديل", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnEdit, 10f);
        FitActionButton(_btnEdit, actionBtnH);
        _btnEdit.Click += (_, _) =>
        {
            var s = SelectedSupplier();
            if (s is null) return;
            EditSupplier(s);
        };

        _btnDetails = new KryptonButton { Text = "عرض التفاصيل", Margin = btnMargin, Enabled = false };
        AppTheme.StyleSecondaryButton(_btnDetails, 10f);
        FitActionButton(_btnDetails, actionBtnH);
        _btnDetails.Click += (_, _) =>
        {
            var s = SelectedSupplier();
            if (s is null) return;
            OpenDetails(s);
        };

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RightToLeft = RightToLeft.No
        };
        // LTR + Dock.Right: last added = rightmost (إضافة مورد)
        actionsFlow.Controls.Add(_btnDetails);
        actionsFlow.Controls.Add(_btnEdit);
        actionsFlow.Controls.Add(btnAdd);

        var buttonsRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = actionBtnH + 6,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        buttonsRow.Controls.Add(actionsFlow);

        var searchCaption = new Label
        {
            Text = "\u200Fبحث بالاسم أو الهاتف أو رمز المورد",
            Font = AppTheme.FontBold(10f),
            ForeColor = AppTheme.TextMuted,
            Dock = DockStyle.Top,
            Height = AppTheme.CaptionHeight(10f),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            AutoEllipsis = false,
            BackColor = Color.White
        };

        _txtSearch = new KryptonTextBox { Dock = DockStyle.Top };
        AppTheme.StyleTextBox(_txtSearch);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.TextChanged += (_, _) => RefreshData();
        _txtSearch.Height = AppTheme.InputHeight();

        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = searchCaption.Height + _txtSearch.Height + 6,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0, 4, 0, 0)
        };
        searchHost.Controls.Add(_txtSearch);
        searchHost.Controls.Add(searchCaption);

        // Dock.Top stack: last added = top
        toolbar.Controls.Add(searchHost);
        toolbar.Controls.Add(buttonsRow);
        toolbar.Controls.Add(actionsTitle);
        toolbar.Height = actionsTitle.Height + buttonsRow.Height + searchHost.Height + toolbar.Padding.Vertical + 4;

        // —— Grid ——
        var gridCard = AppTheme.CreateCardPanel(new Padding(12));
        gridCard.Dock = DockStyle.Fill;
        gridCard.RightToLeft = RightToLeft.No;

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        ApplyGridRtlAlignment();
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.Columns.Add("Id", "Id");
        _grid.Columns["Id"]!.Visible = false;
        _grid.Columns.Add("Code", "الرمز");
        _grid.Columns.Add("Name", "اسم المورد");
        _grid.Columns.Add("Phone", "الهاتف");
        _grid.Columns.Add("Purchases", "إجمالي المشتريات");
        _grid.Columns.Add("Paid", "المدفوع");
        _grid.Columns.Add("Balance", "الرصيد المستحق");
        _grid.Columns.Add("Status", "حالة الحساب");
        foreach (DataGridViewColumn col in _grid.Columns)
        {
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            col.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        }

        _grid.SelectionChanged += (_, _) => UpdateActionButtons();
        _grid.CellDoubleClick += (_, _) =>
        {
            var s = SelectedSupplier();
            if (s is not null)
                OpenDetails(s);
        };
        gridCard.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(gridCard, _grid);
        _pager.PageChanged += (_, _) => ReselectSupplier();

        Controls.Add(gridCard);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(toolbar);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = AppTheme.CanvasBg });
        Controls.Add(kpiRow);
        GridPageScrollHost.Wrap(this, null, _grid);
    }

    public void RefreshData()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var overview = _services.SupplierAccounts.GetOverview();
        SetKpi(_kpiTotalVal, overview.TotalSuppliers.ToString());
        SetKpi(_kpiDebtorsVal, overview.SuppliersWithDebt.ToString());
        SetKpi(_kpiDebtVal, Money.Format(overview.TotalOutstandingMinor, cur));

        var selectedId = SelectedSupplier()?.Id;
        var query = _txtSearch.Text ?? "";
        var resetPage = !string.Equals(query, _lastQuery, StringComparison.Ordinal);
        _lastQuery = query;
        _suppliers = _services.SupplierAccounts.Search(query).ToList();
        _grid.Rows.Clear();
        foreach (var s in _suppliers)
        {
            _grid.Rows.Add(
                s.Id,
                string.IsNullOrWhiteSpace(s.Code) ? "-" : s.Code,
                s.Name,
                s.Phone ?? "-",
                Money.Format(s.TotalPurchasesMinor, cur),
                Money.Format(s.TotalPaidMinor, cur),
                Money.Format(s.BalanceMinor, cur),
                s.BalanceMinor > 0 ? "عليه مستحقات" : "مسدد");
        }

        _pager.Capture(resetPage);
        if (selectedId is not null)
        {
            var index = _suppliers.FindIndex(s => s.Id == selectedId);
            if (index >= 0)
                _pager.GoToIndex(index);
        }
        ReselectSupplier(selectedId);
        UpdateActionButtons();
    }

    private void ReselectSupplier(string? selectedId = null)
    {
        selectedId ??= SelectedSupplier()?.Id;
        if (selectedId is null)
            return;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Cells["Id"].Value?.ToString() == selectedId)
            {
                row.Selected = true;
                _grid.CurrentCell = row.Cells["Name"];
                break;
            }
        }
    }

    private void UpdateActionButtons()
    {
        var hasSelection = SelectedSupplier() is not null;
        _btnEdit.Enabled = hasSelection;
        _btnDetails.Enabled = hasSelection;
    }

    private void ApplyGridRtlAlignment()
    {
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.RowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.AlternatingRowsDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0)
                e.CellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        };
    }

    private static void PolishKpiLabels(params Panel[] cards)
    {
        foreach (var card in cards)
        {
            foreach (Control c in card.Controls)
            {
                if (c is not Label lbl)
                    continue;
                lbl.RightToLeft = RightToLeft.No;
                lbl.TextAlign = ContentAlignment.MiddleRight;
                lbl.AutoEllipsis = false;
                if (!string.IsNullOrEmpty(lbl.Text) && !lbl.Text.StartsWith('\u200F'))
                    lbl.Text = "\u200F" + lbl.Text;
            }
        }
    }

    private static void SetKpi(Label lbl, string text)
    {
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        lbl.AutoEllipsis = false;
        lbl.Text = "\u200F" + text;
    }

    private static void FitActionButton(KryptonButton btn, int height, int minWidth = 120)
    {
        void Apply()
        {
            var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
            var textW = TextRenderer.MeasureText(
                btn.Text,
                font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            var pad = new Padding(18, 6, 18, 6);
            var width = Math.Max(minWidth, textW + pad.Horizontal + 16);
            btn.MinimumSize = new Size(width, height);
            btn.Size = new Size(width, height);

            foreach (var content in new[]
                     {
                         btn.StateCommon.Content,
                         btn.StateNormal.Content,
                         btn.StateTracking.Content,
                         btn.StatePressed.Content,
                         btn.StateDisabled.Content,
                         btn.OverrideDefault.Content,
                         btn.OverrideFocus.Content
                     })
            {
                content.Padding = pad;
                content.ShortText.Trim = PaletteTextTrim.Character;
                content.ShortText.TextH = PaletteRelativeAlign.Center;
                content.ShortText.TextV = PaletteRelativeAlign.Center;
            }
        }

        Apply();
        btn.HandleCreated += (_, _) => Apply();
    }

    private Supplier? SelectedSupplier()
    {
        if (_grid.SelectedRows.Count == 0)
            return null;
        var id = _grid.SelectedRows[0].Cells["Id"].Value?.ToString();
        return _suppliers.FirstOrDefault(s => s.Id == id);
    }

    private void EditSupplier(Supplier? existing)
    {
        using var dlg = new SupplierEditorForm(_services, existing);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _services.SyncCoordinator.NotifyLocalChange();
            RefreshData();
        }
    }

    private void OpenDetails(Supplier supplier)
    {
        using var dlg = new SupplierAccountForm(_services, supplier.Id);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }
}
