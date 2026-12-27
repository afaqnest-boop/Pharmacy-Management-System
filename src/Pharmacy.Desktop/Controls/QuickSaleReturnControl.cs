using System.ComponentModel;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class QuickSaleReturnControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly List<LineEdit> _lines = [];
    private readonly List<QuickSaleReturnMedicineOption> _results = [];
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonDataGridView _gridResults;
    private readonly KryptonDataGridView _gridLines;
    private readonly KryptonTextBox _txtReason;
    private readonly KryptonComboBox _cmbMethod;
    private readonly KryptonComboBox _cmbAccount;
    private readonly Label _lblAccountIssue;
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly ExchangeFields _exchange;
    private readonly ExchangeBar _exchangeBar;
    private bool _fillingAccounts;
    private readonly KryptonCheckBox _chkDebt;
    private readonly KryptonCheckBox _chkShowZero;
    private readonly KryptonTextBox _txtCustomerSearch;
    private readonly KryptonDataGridView _gridCustomerResults;
    private readonly Panel _customerResultsHost;
    private readonly TableLayoutPanel _optionsStack;
    private readonly Panel _optionsHost;
    private readonly Label _hint;
    private readonly Label _lblWarning;
    private readonly Panel _content;
    private readonly Panel _suggestHost;
    private const int SuggestMaxRows = GridPaging.PageSize;
    private const int RowGap = 6;
    private const int WarningMaxLines = 3;
    private readonly List<Customer> _customerMatches = [];
    private Customer? _selectedCustomer;
    private readonly KryptonButton _btnPost = new() { Text = "مرتجع" };
    private readonly KryptonButton _btnDelete = new() { Text = "حذف" };
    private readonly KryptonTextBox _txtInvoice = new() { Dock = DockStyle.Fill };
    private string? _invoiceNotice;
    private readonly KryptonButton _btnVoid = new() { Text = "إلغاء الفاتورة" };
    private readonly Panel _voidHost;
    private readonly KryptonButton _btnInvoiceReturn = new() { Text = SaleReturnRoutes.InvoiceReturnTitle };
    private readonly Panel _invoiceReturnHost;
    private readonly Panel _warningHost;
    private readonly ToolTip _actionTip = new();
    private readonly Label _customerCaption;
    private static readonly Color ErrorStripBack = Color.FromArgb(254, 242, 242);
    private CapturedGridPager _resultsPager = null!;
    private CapturedGridPager _customerPager = null!;
    private GridPagerBar _linesPager = null!;
    private GridPageScrollHost _linesScroll = null!;
    private const int MinLinesGridHeight = 140;
    private static readonly Color ErrorStripText = Color.FromArgb(185, 28, 28);
    private static readonly Color ActionStripBack = Color.FromArgb(240, 253, 250);
    private readonly Dictionary<string, string> _invoiceNumbers = new(StringComparer.Ordinal);
    private string _allocationNotice = "";
    private const string HintText =
        "ابحث بالاسم أو امسح الباركود، أو أدخل رقم الفاتورة واضغط Enter لربط المرتجع بها. الكميات بالوحدة الأساسية (حبة). سعر الرد يُحسب من البيع الأصلي ولا يمكن تعديله. يُرجع فقط من المبيعات المدفوعة بالكامل. خصم الدين اختياري ويتطلب اختيار العميل.";
    private bool _invoiceReturnAvailable;
    private Sale? _loadedSale;
    private readonly Label _lblPreview;
    private string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _loading;
    private bool _busy;
    private bool _posted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ClientRequestId => _clientRequestId;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPost => IsActiveAdmin && !_posted;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PostButtonEnabled => _btnPost.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool DeleteButtonEnabled => _btnDelete.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool VoidInvoiceVisible => _voidHost.Visible;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool InvoiceReturnVisible => _invoiceReturnAvailable;
    /// <summary>«مرتجع الفاتورة» is shown inside the notice strip itself, not only described by it.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool InvoiceReturnInNoticeStrip => _warningHost.Visible && _invoiceReturnHost.Visible && _invoiceReturnHost.Parent == _warningHost;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle InvoiceReturnButtonBounds => _warningHost.RectangleToClient(_btnInvoiceReturn.RectangleToScreen(_btnInvoiceReturn.ClientRectangle));
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Size NoticeStripSize => _warningHost.Size;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color VoidButtonBorder => _btnVoid.StateNormal.Border.Color1;
    /// <summary>Room the void button leaves around its label as measured by GDI; Krypton needs a clear margin or it drops the text.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int VoidButtonLabelSlack => _btnVoid.Width - TextRenderer.MeasureText(_btnVoid.Text, _btnVoid.StateCommon.Content.ShortText.Font ?? Font).Width;
    /// <summary>Bounds of the bottom bar items in bar coordinates, keyed by role.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyDictionary<string, Rectangle> OptionsBarBounds => new Dictionary<string, Rectangle>
    {
        ["method"] = BarRect(_cmbMethod),
        ["debt"] = BarRect(_chkDebt.Parent!),
        ["customer"] = BarRect(_txtCustomerSearch),
        ["preview"] = BarRect(_lblPreview),
        ["reason"] = BarRect(_txtReason),
        ["account"] = BarRect(_cmbAccount),
        ["post"] = BarRect(_btnPost)
    };
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle OptionsBarClient => _optionsHost.ClientRectangle;

    private Rectangle BarRect(Control control) => _optionsHost.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
    /// <summary>Where the listed quantities will be taken from: the loaded invoice or the oldest fully paid sales.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string AllocationNoticeText => _allocationNotice;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<SaleReturnForm, DialogResult>? InvoiceReturnHandlerForTests { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ReturnReason
    {
        get => _txtReason.Text;
        set => _txtReason.Text = value ?? "";
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedRefundMethodCode => MethodCode(_cmbMethod.SelectedIndex);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AccountSelectorEnabled => _cmbAccount.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? FinancialAccountId => PreviewRefundMinor > 0
        ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
        : null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ApplyDebtCancellation
    {
        get => _chkDebt.Checked;
        set => _chkDebt.Checked = value;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedCustomerId => _selectedCustomer?.Id;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedCustomerName => _selectedCustomer?.Name;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CustomerMatchCount => _customerMatches.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewMerchandiseMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewDebtMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewRefundMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewRemainingDebtMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? PreviewError { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool RefundMethodRequired { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? PostedReturnNumber { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ReturnReceiptDocument? PostedReceipt { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StatusMessage { get; private set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, bool>? ConfirmForTests { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ResultCount => _results.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ZeroRemainingResultCount => _results.Count(option => option.RemainingQuantity <= 0);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowZeroRemaining
    {
        get => _chkShowZero.Checked;
        set => _chkShowZero.Checked = value;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LineCount => _lines.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LinesGridHeight => _gridLines.Height;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PriceColumnReadOnly => _gridLines.Columns["Price"]?.ReadOnly ?? false;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PreviewText => _lblPreview.Text;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PreviewLabelHeight => _lblPreview.Height;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PreviewPreferredHeight => TextRenderer.MeasureText(
        _lblPreview.Text.Replace("\u200F", "", StringComparison.Ordinal),
        _lblPreview.Font,
        new Size(Math.Max(200, _lblPreview.Width), int.MaxValue),
        TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;

    public QuickSaleReturnControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Font = AppTheme.FontRegular(10f);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 72,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(20, 10, 20, 6),
            TextAlign = ContentAlignment.TopLeft,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            UseCompatibleTextRendering = false,
            Text = "\u200F" + HintText
        };

        _txtSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtSearch, 10.5f);
        _txtSearch.CueHint.CueHintText = "اسم الدواء أو الباركود";
        _txtSearch.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtSearch.CueHint.Color1 = AppTheme.TextMuted;
        _txtSearch.CueHint.Padding = new Padding(6, 0, 6, 0);
        _txtSearch.CueHint.TextH = PaletteRelativeAlign.Near;
        _txtSearch.StateCommon.Content.Padding = new Padding(12, 6, 12, 6);
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.KeyDown += SearchKeyDown;
        _txtSearch.TextChanged += (_, _) =>
        {
            if (!_loading)
                ShowSuggestions(_txtSearch.Text.Trim());
        };
        _txtSearch.LostFocus += (_, _) => HideSuggestionsUnlessFocused();
        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = AppTheme.InputHeight(10.5f) + 16,
            Padding = new Padding(16, 4, 16, 8),
            BackColor = Color.White
        };
        searchHost.Controls.Add(_txtSearch);

        _btnDelete.Dock = DockStyle.Fill; // fill the fixed-width host so the theme does not widen the button
        AppTheme.StyleSecondaryButton(_btnDelete, 10.5f);
        StyleButtonLikeInput(_btnDelete, AppTheme.InputBorder, AppTheme.TextPrimary, Color.FromArgb(248, 250, 252), Color.FromArgb(241, 245, 249), AppTheme.Primary);
        _btnDelete.Enabled = false;
        _btnDelete.Click += (_, _) => RemoveSelectedLine();
        var deleteHost = new Panel { Dock = DockStyle.Left, Width = 96, Padding = new Padding(0, 0, 8, 4), BackColor = Color.White };
        deleteHost.Controls.Add(_btnDelete);
        searchHost.Controls.Add(deleteHost);

        AppTheme.StyleTextBox(_txtInvoice, 10.5f);
        _txtInvoice.CueHint.CueHintText = "رقم الفاتورة";
        _txtInvoice.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtInvoice.CueHint.Color1 = AppTheme.TextMuted;
        _txtInvoice.CueHint.Padding = new Padding(6, 0, 6, 0);
        _txtInvoice.CueHint.TextH = PaletteRelativeAlign.Near;
        _txtInvoice.StateCommon.Content.Padding = new Padding(12, 6, 12, 6);
        _txtInvoice.RightToLeft = RightToLeft.Yes;
        _txtInvoice.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            LoadInvoice(_txtInvoice.Text);
        };
        _txtInvoice.TextChanged += (_, _) =>
        {
            if (!_loading && _txtInvoice.Text.Trim().Length > 0)
                SetLoadedInvoice(null);
        };

        // Destructive but optional: neutral frame (red is reserved for active errors), red label so the role stays clear.
        _btnVoid.Dock = DockStyle.Fill;
        StyleButtonLikeInput(_btnVoid, AppTheme.InputBorder, Color.FromArgb(185, 28, 28), Color.FromArgb(254, 242, 242), Color.FromArgb(254, 226, 226), Color.FromArgb(248, 113, 113));
        _btnVoid.Click += (_, _) => VoidLoadedInvoice();
        _voidHost = new Panel { Dock = DockStyle.Right, Width = ButtonHostWidth(_btnVoid), Padding = new Padding(8, 0, 0, 4), BackColor = Color.White, Visible = false };
        _voidHost.Controls.Add(_btnVoid);
        _actionTip.SetToolTip(_btnVoid, "إلغاء الفاتورة المحمّلة وإرجاع كمياتها إلى المخزون");
        searchHost.Controls.Add(_voidHost);

        StyleButtonLikeInput(_btnInvoiceReturn, AppTheme.PrimaryDark, Color.White, Color.FromArgb(17, 94, 89), Color.FromArgb(17, 94, 89), Color.FromArgb(17, 94, 89), AppTheme.PrimaryDark);
        _btnInvoiceReturn.Click += (_, _) => OpenInvoiceReturn();
        _actionTip.SetToolTip(_btnInvoiceReturn, "يفتح مرتجع الفاتورة: يُخصم المرتجع من دينها المتبقي أولاً ثم يُرد الفائض");
        _invoiceReturnHost = new Panel { Dock = DockStyle.Left, Padding = new Padding(12, 6, 8, 6), BackColor = Color.Transparent, Visible = false };
        _invoiceReturnHost.Controls.Add(_btnInvoiceReturn);
        var invoiceHost = new Panel { Dock = DockStyle.Right, Width = 230, Padding = new Padding(8, 0, 0, 0), BackColor = Color.White };
        invoiceHost.Controls.Add(_txtInvoice);
        searchHost.Controls.Add(invoiceHost);

        _chkShowZero = new KryptonCheckBox { Text = "", AutoSize = false, Width = 28, Height = 28, Checked = false };
        AppTheme.StyleCheck(_chkShowZero, 10f);
        _chkShowZero.Margin = new Padding(0, 1, 0, 0);
        _chkShowZero.CheckedChanged += (_, _) =>
        {
            if (!_loading && _txtSearch.Text.Trim().Length > 0)
                ShowSuggestions(_txtSearch.Text.Trim());
        };
        var showZeroCaption = new Label
        {
            AutoSize = true,
            Margin = new Padding(0, 0, 4, 0),
            Padding = new Padding(6, 0, 0, 0),
            MinimumSize = new Size(0, 28),
            Text = "\u200Fإظهار الأصناف ذات المتبقي 0",
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
            RightToLeft = RightToLeft.Yes,
            UseCompatibleTextRendering = false,
            Cursor = Cursors.Hand
        };
        showZeroCaption.Click += (_, _) => _chkShowZero.Checked = !_chkShowZero.Checked;
        var showZeroFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Dock = DockStyle.Right,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        showZeroFlow.Controls.Add(_chkShowZero);
        showZeroFlow.Controls.Add(showZeroCaption);
        var showZeroHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = 34,
            Padding = new Padding(16, 0, 16, 4),
            BackColor = Color.White
        };
        showZeroHost.Controls.Add(showZeroFlow);

        _gridResults = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_gridResults);
        FitGridRows(_gridResults);
        _gridResults.RightToLeft = RightToLeft.Yes;
        _gridResults.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridResults.MultiSelect = false;
        AddResultColumn("Code", "الرمز", 18);
        AddResultColumn("Name", "الصنف", 37);
        AddResultColumn("Barcode", "الباركود", 22);
        AddResultColumn("Remaining", "المتبقي القابل للإرجاع", 23);
        _gridResults.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                AddSelectedResult();
        };
        _gridResults.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                AddSelectedResult();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                HideSuggestions();
                _txtSearch.Focus();
            }
        };
        _gridResults.LostFocus += (_, _) => HideSuggestionsUnlessFocused();

        _suggestHost = new Panel
        {
            Visible = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White
        };
        _suggestHost.Controls.Add(_gridResults);
        _resultsPager = CapturedGridPager.Attach(_suggestHost, _gridResults);
        _resultsPager.PageChanged += (_, _) =>
        {
            if (_gridResults.Rows.Count > 0)
                _gridResults.CurrentCell = _gridResults.Rows[0].Cells[0];
            PlaceSuggestions();
        };

        _gridLines = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridLines);
        FitGridRows(_gridLines);
        _gridLines.RightToLeft = RightToLeft.Yes;
        _gridLines.ReadOnly = false;
        _gridLines.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _gridLines.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        AddLineColumn("Name", "الصنف", 18, true);
        AddLineColumn("Remaining", "المتبقي", 10, true);
        AddLineColumn("Resellable", "قابلة للبيع", 10, false);
        AddLineColumn("WriteOff", "غير قابلة للبيع", 12, false);
        var reason = new DataGridViewComboBoxColumn
        {
            Name = "Reason",
            HeaderText = "سبب الإسقاط",
            FlatStyle = FlatStyle.Flat,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
            FillWeight = 12,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        reason.DefaultCellStyle.Padding = new Padding(6, 7, 6, 7);
        reason.Items.AddRange("—", "منتهي", "تالف", "غير صالح");
        _gridLines.Columns.Add(reason);
        AddLineColumn("Price", "قيمة الرد", 14, true);
        _gridLines.DataError += (_, e) => { e.ThrowException = false; };
        _gridLines.AllowUserToDeleteRows = false;
        _gridLines.ShowCellToolTips = false; // a cell tooltip would otherwise linger after its row is removed
        _gridLines.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Delete || _gridLines.IsCurrentCellInEditMode)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            RemoveSelectedLine();
        };
        _gridLines.CellEndEdit += (_, _) =>
        {
            if (_loading)
                return;
            ReadLines();
            RefreshPreview();
        };

        _txtReason = new KryptonTextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0) };
        AppTheme.StyleTextBox(_txtReason, 10.5f);
        _txtReason.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtReason.CueHint.Color1 = AppTheme.TextMuted;
        _txtReason.RightToLeft = RightToLeft.Yes;

        _chkDebt = new KryptonCheckBox
        {
            Text = "",
            AutoSize = false,
            Width = 28,
            Height = 28,
            Checked = false
        };
        AppTheme.StyleCheck(_chkDebt, 10.5f);
        var debtCaption = new Label
        {
            AutoSize = true,
            Margin = new Padding(0, 0, 6, 0),
            Text = "\u200Fخصم قيمة المرتجع من ديون العميل",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true,
            Cursor = Cursors.Hand
        };
        debtCaption.Click += (_, _) =>
        {
            if (_chkDebt.Enabled)
                _chkDebt.Checked = !_chkDebt.Checked;
        };
        _txtCustomerSearch = new KryptonTextBox { Width = 280, Enabled = false };
        AppTheme.StyleTextBox(_txtCustomerSearch, 10.5f);
        _txtCustomerSearch.CueHint.CueHintText = "ابحث بالاسم أو الهاتف أو رمز العميل";
        _txtCustomerSearch.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtCustomerSearch.CueHint.Color1 = AppTheme.TextMuted;
        _txtCustomerSearch.RightToLeft = RightToLeft.Yes;
        _txtCustomerSearch.TextChanged += (_, _) =>
        {
            if (_loading)
                return;
            if (_selectedCustomer is not null
                && !string.Equals(_txtCustomerSearch.Text.Trim(), _selectedCustomer.Name, StringComparison.Ordinal))
            {
                _selectedCustomer = null;
            }
            SearchCustomers();
            RefreshPreview();
        };
        _txtCustomerSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_customerMatches.Count > 0)
                SelectCustomerMatch(0);
        };
        _chkDebt.CheckedChanged += (_, _) =>
        {
            var enabled = CanPost && _chkDebt.Checked;
            _txtCustomerSearch.Enabled = enabled;
            if (!enabled)
                HideCustomerResults();
            if (!_loading)
                RefreshPreview();
        };

        _gridCustomerResults = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_gridCustomerResults);
        FitGridRows(_gridCustomerResults);
        _gridCustomerResults.RightToLeft = RightToLeft.Yes;
        _gridCustomerResults.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCustomerResults.MultiSelect = false;
        AddCustomerResultColumn("Code", "الرمز", 22);
        AddCustomerResultColumn("Name", "العميل", 35);
        AddCustomerResultColumn("Phone", "الهاتف", 23);
        AddCustomerResultColumn("Balance", "الدين", 20);
        _gridCustomerResults.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                SelectCustomerMatch(_customerPager.AbsoluteIndex(e.RowIndex));
        };
        _gridCustomerResults.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _gridCustomerResults.CurrentRow is not null)
            {
                e.Handled = true;
                SelectCustomerMatch(_customerPager.AbsoluteIndex(_gridCustomerResults.CurrentRow.Index));
            }
        };
        _customerResultsHost = new Panel
        {
            Height = 0,
            Visible = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White
        };
        _customerResultsHost.Controls.Add(_gridCustomerResults);
        _customerPager = CapturedGridPager.Attach(_customerResultsHost, _gridCustomerResults);
        _customerPager.PageChanged += (_, _) => PlaceCustomerResults();

        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        AppTheme.StyleCombo(_cmbMethod, 10.5f);
        _cmbMethod.Items.AddRange(["—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        _cmbMethod.SelectedIndexChanged += (_, _) =>
        {
            if (!_loading)
                RefreshPreview();
            RefreshAccounts();
        };

        _cmbAccount = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        AppTheme.StyleCombo(_cmbAccount, 10.5f);
        _exchange = new ExchangeFields(services.CurrentSettings.CurrencySymbol, services.FinancialAccounts.SaleRate);
        _exchange.Lock();
        _exchangeBar = new ExchangeBar(_exchange, "المبلغ المردود");
        _cmbAccount.SelectedIndexChanged += (_, _) => UpdateExchange();
        _cmbAccount.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _cmbAccount.Margin = new Padding(0);
        _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();

        _lblPreview = new Label
        {
            AutoSize = false,
            Size = new Size(200, 80),
            Anchor = AnchorStyles.None,
            Margin = new Padding(4, 0, 4, 0),
            Padding = new Padding(6, 0, 0, 0),
            Font = AppTheme.FontRegular(9f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            UseCompatibleTextRendering = false
        };

        Label Caption(string text) => new()
        {
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Margin = new Padding(4, 0, 2, 0),
            Padding = new Padding(6, 0, 0, 0),
            Text = text,
            Font = AppTheme.FontBold(9.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft,
            RightToLeft = RightToLeft.Yes,
            UseCompatibleTextRendering = false
        };

        var methodCaption = Caption("طريقة الرد");
        _cmbMethod.MinimumSize = new Size(104, _cmbMethod.MinimumSize.Height);
        _cmbMethod.Width = 104;
        _cmbMethod.Anchor = AnchorStyles.None;
        _cmbMethod.Margin = new Padding(0, 0, 4, 0);

        debtCaption.Font = AppTheme.FontRegular(9.5f);
        debtCaption.Text = "خصم قيمة المرتجع من ديون العميل";
        debtCaption.RightToLeft = RightToLeft.Yes;
        debtCaption.TextAlign = ContentAlignment.MiddleLeft;
        debtCaption.UseCompatibleTextRendering = false;
        debtCaption.Margin = new Padding(0, 0, 4, 0);
        debtCaption.Padding = new Padding(6, 0, 0, 0);
        var debtRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Anchor = AnchorStyles.None,
            Margin = new Padding(4, 0, 4, 0),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _chkDebt.Margin = new Padding(0, 3, 0, 0);
        debtRow.Controls.Add(_chkDebt);
        debtRow.Controls.Add(debtCaption);

        _txtCustomerSearch.CueHint.Font = AppTheme.FontRegular(9.5f);
        _txtCustomerSearch.StateCommon.Content.Padding = new Padding(8, 8, 8, 8);
        var customerCueW = TextRenderer.MeasureText(_txtCustomerSearch.CueHint.CueHintText, _txtCustomerSearch.CueHint.Font).Width;
        _txtCustomerSearch.Width = customerCueW + _txtCustomerSearch.StateCommon.Content.Padding.Horizontal + 8;
        _txtCustomerSearch.Anchor = AnchorStyles.None;
        _txtCustomerSearch.Margin = new Padding(4, 0, 4, 0);

        var reasonCaption = Caption("سبب المرتجع");
        _txtReason.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _txtReason.Margin = new Padding(0, 0, 4, 0);
        _txtReason.MinimumSize = new Size(80, _txtReason.MinimumSize.Height);

        AppTheme.StyleSuccessButton(_btnPost, 10.5f);
        _btnPost.StateDisabled.Back.Color1 = Color.FromArgb(243, 244, 246);
        _btnPost.StateDisabled.Back.Color2 = Color.FromArgb(243, 244, 246);
        _btnPost.StateDisabled.Border.Color1 = Color.FromArgb(209, 213, 219);
        _btnPost.StateDisabled.Border.Color2 = Color.FromArgb(209, 213, 219);
        _btnPost.StateDisabled.Content.ShortText.Color1 = Color.FromArgb(107, 114, 128);
        _btnPost.StateDisabled.Content.ShortText.Color2 = Color.FromArgb(107, 114, 128);
        // Krypton clips the label to its measured box, which cut the left tail of the final ع. Centred multi-line layout gives it room.
        foreach (var content in new[] { _btnPost.StateCommon.Content, _btnPost.StateNormal.Content, _btnPost.StateTracking.Content, _btnPost.StatePressed.Content, _btnPost.StateDisabled.Content, _btnPost.OverrideDefault.Content, _btnPost.OverrideFocus.Content })
        {
            content.ShortText.MultiLine = InheritBool.True;
            content.ShortText.MultiLineH = PaletteRelativeAlign.Center;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
        }
        _btnPost.StateCommon.Content.Padding = new Padding(18, 4, 18, 4);
        _btnPost.Anchor = AnchorStyles.None;
        _btnPost.Margin = new Padding(6, 0, 0, 0);
        _btnPost.HandleCreated += (_, _) => SizePostButton();
        _btnPost.Click += (_, _) => RequestPost();

        _customerCaption = Caption("العميل");

        // RTL table, column 0 at the right edge. Two rows of inputs, then the totals and the post button spanning both rows:
        //   [طريقة الرد][method]  [سبب المرتجع][reason ......]  [totals]  [مرتجع]
        //   [☐ خصم من ديون العميل ]  [العميل][customer ......]
        methodCaption.Margin = new Padding(0, 0, 8, 0);
        _cmbMethod.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _cmbMethod.Margin = new Padding(0, 0, 0, 0);
        _cmbMethod.MinimumSize = new Size(150, _cmbMethod.MinimumSize.Height);
        debtRow.Anchor = AnchorStyles.Right;
        debtRow.Margin = new Padding(0);
        reasonCaption.Margin = _customerCaption.Margin = new Padding(8, 0, 24, 0);
        _txtReason.Margin = new Padding(0);
        _txtCustomerSearch.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _txtCustomerSearch.Margin = new Padding(0);
        _txtCustomerSearch.MinimumSize = new Size(_txtCustomerSearch.Width, 0);
        _lblPreview.Margin = new Padding(12, 0, 20, 0);
        _btnPost.Margin = new Padding(0, 0, 4, 0);
        var accountCaption = Caption("الحساب المالي");
        accountCaption.Margin = new Padding(0, 0, 8, 0);
        _optionsStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 3,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        _optionsStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _optionsStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _optionsStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _optionsStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _optionsStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _optionsStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _optionsStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        _optionsStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        _optionsStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        _optionsStack.Controls.Add(methodCaption, 0, 0);
        _optionsStack.Controls.Add(_cmbMethod, 1, 0);
        _optionsStack.Controls.Add(reasonCaption, 2, 0);
        _optionsStack.Controls.Add(_txtReason, 3, 0);
        _optionsStack.Controls.Add(debtRow, 0, 1);
        _optionsStack.SetColumnSpan(debtRow, 2);
        _optionsStack.Controls.Add(_customerCaption, 2, 1);
        _optionsStack.Controls.Add(_txtCustomerSearch, 3, 1);
        _optionsStack.Controls.Add(accountCaption, 0, 2);
        _optionsStack.Controls.Add(_cmbAccount, 1, 2);
        _optionsStack.SetColumnSpan(_cmbAccount, 2);
        var accountNotes = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
        accountNotes.Controls.Add(_lblAccountIssue);
        accountNotes.Controls.Add(_exchangeBar);
        _optionsStack.Controls.Add(accountNotes, 3, 2);
        _optionsStack.Controls.Add(_lblPreview, 4, 0);
        _optionsStack.SetRowSpan(_lblPreview, 3);
        _optionsStack.Controls.Add(_btnPost, 5, 0);
        _optionsStack.SetRowSpan(_btnPost, 3);

        _optionsHost = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.White,
            Padding = new Padding(12, 6, 16, 6),
            RightToLeft = RightToLeft.No
        };
        _optionsHost.Controls.Add(_optionsStack);
        _optionsHost.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = AppTheme.BorderColor });

        _lblWarning = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            Font = AppTheme.FontBold(10f),
            ForeColor = ErrorStripText,
            BackColor = Color.Transparent,
            Padding = new Padding(16, 0, 16, 0),
            TextAlign = ContentAlignment.MiddleLeft,
            RightToLeft = RightToLeft.Yes,
            UseCompatibleTextRendering = false
        };
        // The strip carries the message and, when the loaded invoice needs it, the «مرتجع الفاتورة» action at its far (left) end.
        _warningHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Visible = false,
            BackColor = ErrorStripBack,
            RightToLeft = RightToLeft.No,
            Height = TextRenderer.MeasureText("أبجد", _lblWarning.Font).Height + 12
        };
        _warningHost.Controls.Add(_lblWarning);
        _warningHost.Controls.Add(_invoiceReturnHost);

        var linesHost = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 0, 16, 4),
            BackColor = Color.White
        };
        linesHost.Controls.Add(_gridLines);
        _linesPager = new GridPagerBar();
        _linesPager.PageChanged += (_, _) =>
        {
            ReadLines();
            RenderReturnLines();
        };
        linesHost.Controls.Add(_linesPager);
        // Docked stack lives in a content panel with a minimum height; short windows scroll instead of squeezing grids.
        _content = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, RightToLeft = RightToLeft.No };
        _content.Controls.Add(linesHost);
        _content.Controls.Add(_warningHost);
        _content.Controls.Add(_optionsHost);
        _content.Controls.Add(showZeroHost);
        _content.Controls.Add(searchHost);
        _content.Controls.Add(hint);
        _content.Controls.Add(_customerResultsHost);
        _content.Controls.Add(_suggestHost);
        // The post bar and its warning strip stay pinned; the lines page scrolls above them.
        _linesScroll = GridPageScrollHost.Wrap(_content, [_optionsHost, _warningHost, _customerResultsHost, _suggestHost], _gridLines);
        _linesScroll.Scroll += (_, _) =>
        {
            PlaceSuggestions();
            PlaceCustomerResults();
        };
        _customerResultsHost.BringToFront();
        _suggestHost.BringToFront();
        Controls.Add(_content);

        _hint = hint;
        ClientSizeChanged += (_, _) => UpdateOptionsHeight();

        ApplyAccess();
        RefreshPreview();
        HandleCreated += (_, _) => LayoutWorkspace(methodCaption, debtCaption);
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
                return;
            LayoutWorkspace(methodCaption, debtCaption);
            FocusSearch();
        };
    }

    public void RefreshData()
    {
        ApplyAccess();
        RefreshPreview();
        FocusSearch();
    }

    public void FocusSearch()
    {
        if (IsHandleCreated && Visible)
            _txtSearch.Focus();
    }

    public void Search(string text)
    {
        _txtSearch.Text = text ?? "";
        SearchOrScan();
    }

    public void AddMedicine(string medicineId)
    {
        var option = _results.FirstOrDefault(item => item.MedicineId == medicineId)
            ?? _services.SalesCheckout.SearchQuickReturnMedicines(null).FirstOrDefault(item => item.MedicineId == medicineId);
        if (option is null)
            throw new ArgumentException("الدواء غير موجود في المبيعات.");
        AddOption(option);
    }

    public int Remaining(string medicineId) =>
        _lines.First(line => line.MedicineId == medicineId).RemainingQuantity;

    public void SetQuantities(string medicineId, int resellable, int writeOff, string? reasonDisplay = null)
    {
        var index = _lines.FindIndex(line => line.MedicineId == medicineId);
        if (index < 0)
            throw new ArgumentException("الدواء غير مضاف إلى المرتجع.");
        _loading = true;
        _lines[index].Resellable = resellable;
        _lines[index].WriteOff = writeOff;
        if (reasonDisplay is not null)
            _lines[index].ReasonDisplay = reasonDisplay;
        _linesPager.JumpToIndex(index);
        RenderReturnLines();
        _loading = false;
        RefreshPreview();
    }

    public void SearchCustomers(string text)
    {
        _txtCustomerSearch.Text = text ?? "";
        SearchCustomers();
    }

    public void SelectCustomer(string? customerId)
    {
        if (string.IsNullOrWhiteSpace(customerId))
        {
            ClearSelectedCustomer();
            return;
        }

        var customer = _services.Customers.GetById(customerId);
        if (customer is null || customer.DeletedAtUtc is not null)
        {
            ClearSelectedCustomer();
            return;
        }

        ApplySelectedCustomer(customer);
    }

    public void SelectRefundMethod(string? code)
    {
        _cmbMethod.SelectedIndex = code switch
        {
            PaymentMethods.Cash => 1,
            PaymentMethods.Card => 2,
            PaymentMethods.BankTransfer => 3,
            PaymentMethods.Other => 4,
            _ => 0
        };
    }

    public void RequestPost()
    {
        if (_busy || _posted)
            return;
        if (!CanPost)
        {
            Notify("ليست لديك صلاحية لهذه العملية.", "صلاحيات", MessageBoxIcon.Warning);
            return;
        }

        ReadLines();
        var requests = BuildRequests();
        if (requests.Count == 0)
        {
            Notify(SaleReturnRules.QuantityRequiredMessage, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReturnReason))
        {
            Notify(SalesRepository.QuickReturnReasonRequiredMessage, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        QuickSaleReturnCalculation calculation;
        try
        {
            calculation = _services.SalesCheckout.PreviewQuickSaleReturn(BuildRequest(requests, SelectedRefundMethodCode));
        }
        catch (Exception ex)
        {
            Notify(ex.Message, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        if (calculation.RefundMinor > 0 && string.IsNullOrWhiteSpace(PaymentAccountUi.SelectedId(_cmbAccount, _accounts)))
        {
            Notify(FinancialAccountPaymentRules.NoEligibleAccountMessage, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        if (calculation.RefundMinor > 0 && _exchange.ConvertedMinor is <= 0)
        {
            Notify(Pharmacy.Data.Accounting.SaleRateStore.MissingMessage(_exchange.ToSymbol), "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        var confirmation =
            $"قيمة المرتجع: {Money.Format(calculation.MerchandiseValueMinor, _services.CurrentSettings.CurrencySymbol)}\n" +
            $"المبلغ المخصوم من الدين: {Money.Format(calculation.DebtReliefMinor, _services.CurrentSettings.CurrencySymbol)}\n" +
            $"المبلغ النقدي المسترد: {Money.Format(calculation.RefundMinor, _services.CurrentSettings.CurrencySymbol)}\n" +
            $"الدين المتبقي: {Money.Format(calculation.RemainingDebtMinor, _services.CurrentSettings.CurrencySymbol)}";
        if (calculation.RefundMinor > 0 && _exchange.ConvertedMinor is { } refund)
            confirmation += $"\nيُسلَّم للعميل: {Money.Format(refund, _exchange.ToSymbol)}";
        var (boundInvoices, autoInvoices) = AllocationInvoices(CalculatedPairs(calculation));
        var allocation = ReturnReceiptDocument.DescribeAllocation(boundInvoices, autoInvoices);
        if (allocation.Length > 0)
            confirmation += "\n" + allocation;
        var accepted = ConfirmForTests?.Invoke(confirmation)
            ?? AppTheme.ShowRtlMessage(this, confirmation, "تأكيد المرتجع السريع",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        if (!accepted)
            return;

        _busy = true;
        _btnPost.Enabled = false;
        try
        {
            var saved = _services.SalesCheckout.PostQuickSaleReturn(BuildRequest(requests, calculation.RefundMinor > 0 ? calculation.RefundMethod : null));
            _posted = true;
            PostedReturnNumber = saved.ReturnNumber;
            var customerName = string.IsNullOrWhiteSpace(saved.CustomerId)
                ? null
                : _services.Customers.GetById(saved.CustomerId)?.Name;
            var remainingDebt = string.IsNullOrWhiteSpace(saved.CustomerId)
                ? 0
                : _services.CustomerAccounts.GetAccount(saved.CustomerId).Customer.BalanceMinor;
            var medicineByItem = saved.Items.ToDictionary(item => item.Id, item => item.MedicineId, StringComparer.Ordinal);
            var (savedBound, savedAuto) = AllocationInvoices(saved.Allocations
                .Select(item => (medicineByItem.GetValueOrDefault(item.QuickSaleReturnItemId) ?? "", item.SaleId)));
            PostedReceipt = ReturnReceiptDocument.FromQuick(
                saved,
                _services.CurrentUser?.FullName,
                customerName,
                remainingDebt,
                savedBound,
                savedAuto,
                _selectedCustomer?.Code,
                _services.CurrentUser?.Code);
            StatusMessage = $"تم تسجيل المرتجع {saved.ReturnNumber}";
            _lblPreview.Text = "\u200F" + StatusMessage;
            if (ConfirmForTests is null)
            {
                AppTheme.ShowRtlMessage(this, StatusMessage, "مرتجع سريع", MessageBoxButtons.OK, MessageBoxIcon.Information);
                var print = AppTheme.ShowRtlMessage(this, "طباعة سند المرتجع؟", "سند مرتجع سريع",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (print == DialogResult.Yes)
                    ReceiptPrinter.PrintOrPreviewReturn(PostedReceipt, _services.CurrentSettings, previewOnly: false, this);
                ResetWorkspace();
            }
        }
        catch (Exception ex)
        {
            Notify(ex.Message, "تعذر تسجيل المرتجع", MessageBoxIcon.Warning);
            UpdatePostEnabled();
        }
        finally
        {
            _busy = false;
        }
    }

    private void ResetWorkspace()
    {
        _loading = true;
        _posted = false;
        _clientRequestId = Guid.NewGuid().ToString("D");
        _lines.Clear();
        _results.Clear();
        _gridLines.Rows.Clear();
        _linesPager.Bind(0);
        _gridResults.Rows.Clear();
        _txtSearch.Clear();
        _txtInvoice.Clear();
        _invoiceNotice = null;
        _allocationNotice = "";
        SetLoadedInvoice(null);
        HideSuggestions();
        _txtReason.Clear();
        _cmbMethod.SelectedIndex = 0;
        _chkDebt.Checked = false;
        _selectedCustomer = null;
        _txtCustomerSearch.Clear();
        HideCustomerResults();
        _loading = false;
        ApplyAccess();
        RefreshPreview();
        FocusSearch();
    }

    private void LayoutWorkspace(Label methodCaption, Label debtCaption)
    {
        SizePostButton();
        UpdateOptionsHeight();
    }

    private void SizePostButton()
    {
        var textW = TextRenderer.MeasureText(_btnPost.Text, _btnPost.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f)).Width;
        var size = new Size(Math.Max(112, textW + 65), _txtReason.Height);
        _btnPost.MaximumSize = Size.Empty;
        _btnPost.MinimumSize = size;
        _btnPost.MaximumSize = size;
        _btnPost.Size = size;
    }

    // AppTheme.PolishText forces labels to LTR; multi-sentence Arabic needs RTL reading order to keep punctuation in place.
    private void RestoreRtlLabels()
    {
        foreach (var (label, align) in new[] { (_hint, ContentAlignment.TopLeft), (_lblWarning, ContentAlignment.MiddleLeft), (_lblPreview, ContentAlignment.MiddleLeft) })
        {
            label.RightToLeft = RightToLeft.Yes;
            label.TextAlign = align;
            label.UseCompatibleTextRendering = false;
        }
        _lblWarning.AutoEllipsis = true;
    }

    private void UpdateOptionsHeight()
    {
        var hintH = _hint.GetPreferredSize(new Size(Math.Max(200, _hint.Width), 0)).Height + 6;
        if (_hint.Height != hintH)
            _hint.Height = hintH;

        var lines = _lblPreview.Text.Replace("\u200F", "", StringComparison.Ordinal).Split('\n');
        var textW = lines.Max(line => TextRenderer.MeasureText(line, _lblPreview.Font).Width) + _lblPreview.Padding.Horizontal + 2;
        var previewW = Math.Max(160, textW);
        if (_lblPreview.Width != previewW)
            _lblPreview.Width = previewW;
        var previewH = PreviewPreferredHeight + 6;
        if (_lblPreview.Height != previewH)
            _lblPreview.Height = previewH;

        var inputH = 0;
        foreach (Control control in _optionsStack.Controls)
        {
            if (control == _lblPreview || control == _btnPost)
                continue;
            var h = control.AutoSize ? control.GetPreferredSize(Size.Empty).Height : control.Height;
            inputH = Math.Max(inputH, h + control.Margin.Vertical);
        }
        var rowH = inputH + RowGap;
        foreach (RowStyle row in _optionsStack.RowStyles)
        {
            if (row.Height != rowH)
                row.Height = rowH;
        }
        var contentH = Math.Max(3 * rowH, previewH + _lblPreview.Margin.Vertical);

        var barH = contentH + _optionsHost.Padding.Vertical + 1;
        if (_optionsHost.Height != barH)
            _optionsHost.Height = barH;

        LayoutWarning();

        // Everything around the lines grid keeps its height, so short windows scroll instead of leaving only the grid header.
        var linesHost = _gridLines.Parent!;
        var aroundGrid = linesHost.Padding.Vertical + _linesPager.Height
            + _linesScroll.Content.Controls.Cast<Control>().Where(c => c != linesHost).Sum(c => c.Height);
        if (_linesScroll.MinimumContentHeight != aroundGrid + MinLinesGridHeight)
            _linesScroll.MinimumContentHeight = aroundGrid + MinLinesGridHeight;

        PlaceCustomerResults();
        PlaceSuggestions();
    }

    private void LayoutWarning()
    {
        var showAction = _invoiceReturnAvailable && _warningHost.Visible;
        _invoiceReturnHost.Visible = showAction;
        if (showAction)
        {
            var size = new Size(ButtonHostWidth(_btnInvoiceReturn) - 8, Math.Max(36, _txtInvoice.Height));
            _btnInvoiceReturn.MinimumSize = _btnInvoiceReturn.MaximumSize = Size.Empty;
            _btnInvoiceReturn.Bounds = new Rectangle(_invoiceReturnHost.Padding.Left, _invoiceReturnHost.Padding.Top, size.Width, size.Height);
            _btnInvoiceReturn.MinimumSize = _btnInvoiceReturn.MaximumSize = size;
            _invoiceReturnHost.Width = size.Width + _invoiceReturnHost.Padding.Horizontal;
        }
        _warningHost.BackColor = showAction ? ActionStripBack : ErrorStripBack;
        _lblWarning.ForeColor = showAction ? AppTheme.PrimaryDark : ErrorStripText;

        var textW = Math.Max(200, _warningHost.ClientSize.Width - (showAction ? _invoiceReturnHost.Width : 0) - _lblWarning.Padding.Horizontal);
        var oneLine = TextRenderer.MeasureText("أبجد", _lblWarning.Font).Height;
        var textH = TextRenderer.MeasureText(_lblWarning.Text.Replace("\u200F", "", StringComparison.Ordinal), _lblWarning.Font,
            new Size(textW, int.MaxValue), TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
        var stripH = Math.Min(textH, oneLine * WarningMaxLines) + 14;
        if (showAction)
            stripH = Math.Max(stripH, _btnInvoiceReturn.Height + _invoiceReturnHost.Padding.Vertical);
        if (_warningHost.Height != stripH)
            _warningHost.Height = stripH;
    }

    /// <summary>Host width that fits the button's label as Krypton renders it (Cairo draws wider than TextRenderer measures).</summary>
    private static int ButtonHostWidth(KryptonButton button)
    {
        var font = button.StateCommon.Content.ShortText.Font ?? AppTheme.FontRegular(10.5f);
        return Math.Max(150, TextRenderer.MeasureText(button.Text, font).Width + 72) + 8;
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter:
                e.Handled = true;
                e.SuppressKeyPress = true;
                var text = _txtSearch.Text.Trim();
                var exact = string.IsNullOrWhiteSpace(text) ? null : _services.SalesCheckout.FindQuickReturnMedicineByBarcode(text);
                if (exact is null && _suggestHost.Visible && _gridResults.CurrentRow is not null)
                    AddSelectedResult();
                else
                    SearchOrScan();
                break;
            case Keys.Down or Keys.Up when _suggestHost.Visible && _gridResults.Rows.Count > 0:
                e.Handled = true;
                e.SuppressKeyPress = true;
                var current = _gridResults.CurrentRow?.Index ?? -1;
                var next = Math.Clamp(current + (e.KeyCode == Keys.Down ? 1 : -1), 0, _gridResults.Rows.Count - 1);
                _gridResults.CurrentCell = _gridResults.Rows[next].Cells[0];
                break;
            case Keys.Escape when _suggestHost.Visible:
                e.Handled = true;
                e.SuppressKeyPress = true;
                HideSuggestions();
                break;
        }
    }

    private void ShowSuggestions(string text)
    {
        _results.Clear();
        _gridResults.Rows.Clear();
        if (string.IsNullOrWhiteSpace(text))
        {
            HideSuggestions();
            return;
        }

        _results.AddRange(_services.SalesCheckout.SearchQuickReturnMedicines(text)
            .Where(option => option.RemainingQuantity > 0 || _chkShowZero.Checked));
        foreach (var option in _results)
        {
            var index = _gridResults.Rows.Add(
                string.IsNullOrWhiteSpace(option.Code) ? "—" : option.Code,
                option.ArabicName,
                string.IsNullOrWhiteSpace(option.Barcode) ? "—" : option.Barcode,
                option.RemainingQuantity > 0 ? $"{option.RemainingQuantity} حبة" : "0 حبة · لا يوجد متبقٍ للإرجاع");
            if (option.RemainingQuantity <= 0)
            {
                var style = _gridResults.Rows[index].DefaultCellStyle;
                style.ForeColor = AppTheme.TextMuted;
                style.BackColor = Color.FromArgb(248, 250, 252);
            }
        }

        if (_results.Count == 0)
        {
            HideSuggestions();
            return;
        }

        _resultsPager.Capture(resetPage: true);
        if (_gridResults.Rows.Count > 0)
            _gridResults.CurrentCell = _gridResults.Rows[0].Cells[0];
        _suggestHost.Visible = true;
        PlaceSuggestions();
    }

    private void HideSuggestions() => _suggestHost.Visible = false;

    private void HideSuggestionsUnlessFocused()
    {
        if (!IsHandleCreated)
            return;
        BeginInvoke(() =>
        {
            if (!_txtSearch.ContainsFocus && !_gridResults.ContainsFocus)
                HideSuggestions();
        });
    }

    private void PlaceSuggestions()
    {
        if (!_suggestHost.Visible || !_txtSearch.IsHandleCreated || !IsHandleCreated)
            return;
        var origin = _content.PointToClient(_txtSearch.PointToScreen(Point.Empty));
        var rows = Math.Clamp(_gridResults.Rows.Count, 1, SuggestMaxRows);
        var maxHeight = Math.Max(GridHeightForRows(_gridResults, 1), _optionsHost.Top - (origin.Y + _txtSearch.Height) - 8);
        var height = Math.Min(GridHeightForRows(_gridResults, rows) + 2 + _resultsPager.Bar.Height, maxHeight);
        _suggestHost.SetBounds(origin.X, origin.Y + _txtSearch.Height + 2, _txtSearch.Width, height);
        _suggestHost.BringToFront();
    }

    private void PlaceCustomerResults()
    {
        if (!_customerResultsHost.Visible || !_txtCustomerSearch.IsHandleCreated || !IsHandleCreated)
            return;
        var origin = _content.PointToClient(_txtCustomerSearch.PointToScreen(Point.Empty));
        var width = Math.Max(_txtCustomerSearch.Width, 380);
        var rows = Math.Clamp(_gridCustomerResults.Rows.Count, 1, GridPaging.PageSize);
        var height = GridHeightForRows(_gridCustomerResults, rows) + 2 + _customerPager.Bar.Height;
        var x = Math.Max(0, origin.X + _txtCustomerSearch.Width - width);
        var y = Math.Max(0, Math.Min(origin.Y, _optionsHost.Top) - height - 4);
        _customerResultsHost.SetBounds(x, y, width, height);
        _customerResultsHost.BringToFront();
    }

    private static void FitGridRows(KryptonDataGridView grid)
    {
        grid.ScrollBars = ScrollBars.Vertical;
        grid.ColumnHeadersHeight = 46;
        grid.RowTemplate.Height = 44;
        grid.StateCommon.HeaderColumn.Content.Padding = new Padding(8, 0, 8, 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.StateCommon.DataCell.Content.Padding = new Padding(8, 0, 8, 0);
        grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
    }

    private static int GridHeightForRows(DataGridView grid, int rows) =>
        grid.ColumnHeadersHeight + rows * grid.RowTemplate.Height + 2;

    private void SearchOrScan()
    {
        var text = _txtSearch.Text.Trim();
        var exact = string.IsNullOrWhiteSpace(text) ? null : _services.SalesCheckout.FindQuickReturnMedicineByBarcode(text);
        if (exact is not null && exact.RemainingQuantity <= 0 && !_chkShowZero.Checked)
        {
            HideSuggestions();
            ShowInvoiceNotice($"الصنف «{exact.ArabicName}» ليس له متبقٍ قابل للإرجاع. فعّل «إظهار الأصناف ذات المتبقي 0» لعرضه.");
            return;
        }
        if (exact is not null)
        {
            AddOption(exact);
            _txtSearch.Clear();
            HideSuggestions();
            return;
        }

        ShowSuggestions(text);
    }

    /// <summary>Loads the returnable items of a fully paid invoice into the list. Existing rows are kept; nothing changes when the invoice is not usable.</summary>
    public void LoadInvoice(string? invoiceNumber)
    {
        ClearInvoiceNotice();
        SetLoadedInvoice(null);
        var text = (invoiceNumber ?? "").Trim();
        if (text.Length == 0)
            return;

        var matches = _services.SalesCheckout.Search(new SaleHistoryQuery
        {
            LocalFrom = new DateTime(2000, 1, 1),
            LocalTo = DateTime.Today.AddYears(1),
            Text = text,
            Limit = 50
        });
        var sale = matches.FirstOrDefault(item => string.Equals(item.InvoiceNumber, text, StringComparison.OrdinalIgnoreCase));
        if (sale is null)
        {
            var suffix = matches.Where(item => item.InvoiceNumber.EndsWith(text, StringComparison.OrdinalIgnoreCase)).ToList();
            if (suffix.Count == 1)
                sale = suffix[0];
        }

        var workspace = sale is null ? null : _services.SalesCheckout.GetSaleReturnWorkspace(sale.Id);
        if (sale is null || workspace is null)
        {
            ShowInvoiceNotice($"لم يتم العثور على الفاتورة رقم {text}.");
            return;
        }
        SetLoadedInvoice(workspace.Sale);
        var number = workspace.Sale.InvoiceNumber;
        if (workspace.Sale.Status != SaleStatuses.Completed)
        {
            ShowInvoiceNotice($"الفاتورة {number} ملغاة ولا يمكن الإرجاع منها.");
            return;
        }
        if (SaleReturnRoutes.UsesInvoiceReturn(workspace.Sale.Status, workspace.Sale.NetTotalMinor, workspace.Sale.PaidAmountMinor))
        {
            ShowInvoiceNotice(_invoiceReturnAvailable
                ? $"الفاتورة {number} مدفوعة جزئياً، والمرتجع السريع لا يقبلها. استخدم زر «{SaleReturnRoutes.InvoiceReturnTitle}»: يُخصم المرتجع أولاً من دينها المتبقي، ويُرد الفائض فقط."
                : $"الفاتورة {number} مدفوعة جزئياً، والمرتجع السريع لا يقبلها. إرجاعها يتم من «{SaleReturnRoutes.InvoiceReturnTitle}» ويتطلب صلاحية المدير.");
            return;
        }
        if (workspace.Sale.PaidAmountMinor < workspace.Sale.NetTotalMinor)
        {
            ShowInvoiceNotice($"الفاتورة {number} غير مدفوعة بالكامل، والمرتجع السريع يقبل المبيعات المدفوعة بالكامل فقط.");
            return;
        }

        _invoiceNumbers[workspace.Sale.Id] = number;
        var medicineBySaleItem = workspace.Sale.Items.ToDictionary(item => item.Id, item => item.MedicineId, StringComparer.Ordinal);
        var nameByMedicine = workspace.Sale.Items
            .GroupBy(item => item.MedicineId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().MedicineArabicName, StringComparer.Ordinal);

        // Rows loaded from an invoice are bound to it: the return is taken from this invoice only, up to its remaining quantity.
        var additions = new List<QuickSaleReturnMedicineOption>();
        foreach (var group in workspace.Lines
                     .Where(line => line.RemainingQuantity > 0 && medicineBySaleItem.ContainsKey(line.SaleItemId))
                     .GroupBy(line => medicineBySaleItem[line.SaleItemId], StringComparer.Ordinal))
        {
            if (_lines.Any(line => line.MedicineId == group.Key))
                continue;
            additions.Add(new QuickSaleReturnMedicineOption
            {
                MedicineId = group.Key,
                ArabicName = nameByMedicine.GetValueOrDefault(group.Key) ?? group.First().MedicineArabicName,
                RemainingQuantity = group.Sum(line => line.RemainingQuantity)
            });
        }

        if (additions.Count == 0)
        {
            ShowInvoiceNotice($"لا توجد أصناف قابلة للإرجاع في الفاتورة {number} غير الموجودة في القائمة.");
            return;
        }

        foreach (var option in additions)
            AddOption(option, workspace.Sale.Id, number);
        _txtInvoice.Clear();
    }

    /// <summary>Opens «مرتجع الفاتورة» for the loaded partially paid invoice.</summary>
    public void OpenInvoiceReturn()
    {
        if (_loadedSale is null || _busy || !_invoiceReturnAvailable)
            return;
        var saleId = _loadedSale.Id;
        using var form = new SaleReturnForm(_services, saleId);
        AppTheme.PolishText(form);
        var result = InvoiceReturnHandlerForTests?.Invoke(form)
            ?? form.ShowDialog(FindForm() ?? (IWin32Window)this);
        if (result != DialogResult.OK || form.PostedReturnNumber is null)
            return;

        SetLoadedInvoice(null);
        _txtInvoice.Clear();
        ShowInvoiceNotice($"تم تسجيل {SaleReturnRoutes.InvoiceReturnTitle} {form.PostedReturnNumber}.");
    }

    // «إلغاء الفاتورة» is offered only for the loaded invoice and only while the existing cancel rules allow it.
    private void SetLoadedInvoice(Sale? sale)
    {
        _loadedSale = sale;
        _voidHost.Visible = sale is not null
            && SaleVoidPrompt.IsAdmin(_services)
            && SaleVoidRules.IsEligible(sale.Status, sale.PaidAmountMinor)
            && !_services.SalesCheckout.HasPostedReturn(sale.Id);
        _invoiceReturnAvailable = sale is not null
            && SaleVoidPrompt.IsAdmin(_services)
            && SaleReturnRoutes.UsesInvoiceReturn(sale.Status, sale.NetTotalMinor, sale.PaidAmountMinor);
        LayoutWarning();
    }

    private void VoidLoadedInvoice()
    {
        if (_loadedSale is null || _busy)
            return;
        IWin32Window owner = FindForm() ?? (IWin32Window)this;
        try
        {
            var fresh = _services.SalesCheckout.GetById(_loadedSale.Id);
            if (fresh is null)
            {
                AppTheme.ShowRtlMessage(owner, SaleVoidRules.NotFoundMessage, "إلغاء الفاتورة",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SetLoadedInvoice(null);
                return;
            }
            if (!SaleVoidPrompt.TryVoid(owner, _services, fresh))
            {
                SetLoadedInvoice(_services.SalesCheckout.GetById(fresh.Id));
                return;
            }
            SetLoadedInvoice(null);
            ClearInvoiceNotice();
            RefreshPreview();
            AppTheme.ShowRtlMessage(owner, "تم إلغاء الفاتورة وإرجاع الكميات إلى المخزون.", "إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(owner, ex.Message, "تعذر إلغاء الفاتورة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetLoadedInvoice(_services.SalesCheckout.GetById(_loadedSale.Id));
        }
    }

    private void ShowInvoiceNotice(string text)
    {
        _invoiceNotice = text;
        StatusMessage = text;
        ShowPreview();
    }

    private void ClearInvoiceNotice()
    {
        if (_invoiceNotice is null)
            return;
        if (StatusMessage == _invoiceNotice)
            StatusMessage = "";
        _invoiceNotice = null;
        ShowPreview();
    }

    private void AddSelectedResult()
    {
        if (_gridResults.CurrentRow is null)
            return;
        var index = _resultsPager.AbsoluteIndex(_gridResults.CurrentRow.Index);
        if (index < 0 || index >= _results.Count)
            return;
        AddOption(_results[index]);
        HideSuggestions();
        _txtSearch.Clear();
        _txtSearch.Focus();
    }

    private void AddOption(QuickSaleReturnMedicineOption option, string? sourceSaleId = null, string? sourceInvoiceNumber = null)
    {
        ClearInvoiceNotice();
        if (_lines.Any(line => line.MedicineId == option.MedicineId))
            return;
        _lines.Add(new LineEdit
        {
            MedicineId = option.MedicineId,
            ArabicName = option.ArabicName,
            RemainingQuantity = option.RemainingQuantity,
            SourceSaleId = sourceSaleId,
            SourceInvoiceNumber = sourceInvoiceNumber,
            ReasonDisplay = "—"
        });
        _linesPager.JumpToIndex(_lines.Count - 1);
        RenderReturnLines();
        if (_gridLines.Rows.Count > 0 && !_loading)
            _gridLines.CurrentCell = _gridLines.Rows[^1].Cells["Name"];
        UpdatePostEnabled();
        RefreshPreview();
    }

    private void RenderReturnLines()
    {
        _linesPager.Bind(_lines.Count);
        _gridLines.Rows.Clear();
        foreach (var line in _linesPager.CurrentSlice(_lines))
        {
            var name = line.SourceInvoiceNumber is null ? line.ArabicName : $"{line.ArabicName} · فاتورة {line.SourceInvoiceNumber}";
            var row = _gridLines.Rows.Add(
                name,
                $"{line.RemainingQuantity} حبة",
                line.Resellable.ToString(CultureInfo.InvariantCulture),
                line.WriteOff.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(line.ReasonDisplay) ? "—" : line.ReasonDisplay,
                "—");
            if (line.RemainingQuantity <= 0)
                _gridLines.Rows[row].DefaultCellStyle.ForeColor = AppTheme.TextMuted;
        }
    }

    /// <summary>Removes the selected return row (button or Delete key) and refreshes totals. Save logic is untouched.</summary>
    public void RemoveSelectedLine()
    {
        if (!CanPost || _lines.Count == 0 || _busy)
            return;
        if (_gridLines.IsCurrentCellInEditMode)
            _gridLines.CancelEdit();
        var visible = _gridLines.CurrentCell?.RowIndex ?? (_gridLines.SelectedCells.Count > 0 ? _gridLines.SelectedCells[0].RowIndex : -1);
        var index = visible < 0 ? -1 : _linesPager.AbsoluteIndex(visible);
        if (index < 0 || index >= _lines.Count)
            return;

        _loading = true;
        try
        {
            _lines.RemoveAt(index);
            _linesPager.Bind(_lines.Count);
            if (index > 0 && index >= _lines.Count)
                _linesPager.JumpToIndex(_lines.Count - 1);
            RenderReturnLines();
            if (_gridLines.Rows.Count > 0)
                _gridLines.CurrentCell = _gridLines.Rows[Math.Min(visible, _gridLines.Rows.Count - 1)].Cells["Name"];
        }
        finally
        {
            _loading = false;
        }
        UpdatePostEnabled();
        RefreshPreview();
    }

    // Same border, rounding, height and text as the search field beside it; clearly greyed out when disabled.
    private static void StyleButtonLikeInput(KryptonButton b, Color line, Color text, Color hoverFill, Color pressedFill, Color hoverLine, Color? normalFill = null)
    {
        var fill = normalFill ?? Color.White;
        var font = AppTheme.FontRegular(10.5f);
        var disabledFill = Color.FromArgb(241, 245, 249);
        var disabledLine = Color.FromArgb(203, 213, 225);

        void Paint(PaletteBack back, PaletteBorder border, Color fill, Color line)
        {
            back.Color1 = fill;
            back.Color2 = fill;
            back.ColorStyle = PaletteColorStyle.Solid;
            border.Color1 = line;
            border.Color2 = line;
            border.Width = 2;
            border.Rounding = 8;
            border.Draw = InheritBool.True;
            border.DrawBorders = PaletteDrawBorders.All;
            border.ColorStyle = PaletteColorStyle.Solid;
        }

        Paint(b.OverrideDefault.Back, b.OverrideDefault.Border, fill, line);
        Paint(b.StateCommon.Back, b.StateCommon.Border, fill, line);
        Paint(b.StateNormal.Back, b.StateNormal.Border, fill, line);
        Paint(b.StateTracking.Back, b.StateTracking.Border, hoverFill, hoverLine);
        Paint(b.StatePressed.Back, b.StatePressed.Border, pressedFill, hoverLine);
        Paint(b.StateDisabled.Back, b.StateDisabled.Border, disabledFill, disabledLine);

        b.StateCommon.Content.ShortText.Font = font;
        b.StateCommon.Content.ShortText.Color1 = text;
        b.StateNormal.Content.ShortText.Color1 = text;
        b.StateTracking.Content.ShortText.Color1 = text;
        b.StatePressed.Content.ShortText.Color1 = text;
        b.OverrideDefault.Content.ShortText.Color1 = text;
        b.OverrideFocus.Content.ShortText.Color1 = text;
        b.StateDisabled.Content.ShortText.Font = font;
        b.StateDisabled.Content.ShortText.Color1 = Color.FromArgb(148, 163, 184);
        b.StateDisabled.Content.ShortText.Color2 = Color.FromArgb(148, 163, 184);

        foreach (var content in new[] { b.StateCommon.Content, b.StateNormal.Content, b.StateTracking.Content, b.StatePressed.Content, b.StateDisabled.Content, b.OverrideDefault.Content, b.OverrideFocus.Content })
        {
            // Centred multi-line layout stops Krypton from clipping the edge of the last letter.
            content.ShortText.MultiLine = InheritBool.True;
            content.ShortText.MultiLineH = PaletteRelativeAlign.Center;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
        }

        b.StateCommon.Content.Padding = new Padding(12, 8, 12, 8);
        b.MinimumSize = new Size(0, 0);
    }
    /// <summary>The save button is available only to an active admin and only once at least one item is listed.</summary>
    private void UpdatePostEnabled()
    {
        _btnPost.Enabled = CanPost && _lines.Count > 0;
        _btnDelete.Enabled = CanPost && _lines.Count > 0;
    }

    private void ApplyAccess()
    {
        var editable = CanPost;
        _gridLines.ReadOnly = !editable;
        _txtReason.Enabled = editable;
        _chkDebt.Enabled = editable;
        _txtCustomerSearch.Enabled = editable && _chkDebt.Checked;
        UpdatePostEnabled();
        if (!IsActiveAdmin)
            StatusMessage = "يمكن عرض المرتجع السريع. تسجيل المرتجع متاح للمدير النشط فقط.";
    }

    private void RefreshPreview()
    {
        PreviewMerchandiseMinor = 0;
        PreviewDebtMinor = 0;
        PreviewRefundMinor = 0;
        PreviewRemainingDebtMinor = 0;
        PreviewError = null;
        RefundMethodRequired = false;
        _allocationNotice = LinesAllocationNotice();
        ReadLines();
        var requests = BuildRequests();
        if (requests.Count == 0)
        {
            ShowPreview();
            return;
        }

        try
        {
            ApplyCalculation(_services.SalesCheckout.PreviewQuickSaleReturn(BuildRequest(requests, SelectedRefundMethodCode)), false, null);
        }
        catch (ArgumentException ex) when (ex.Message == SaleReturnRules.RefundMethodRequiredMessage)
        {
            try
            {
                var probe = _services.SalesCheckout.PreviewQuickSaleReturn(BuildRequest(requests, PaymentMethods.Cash));
                ApplyCalculation(probe, true, ex.Message);
            }
            catch (Exception probeEx)
            {
                PreviewError = probeEx.Message;
                ShowPreview();
            }
        }
        catch (Exception ex)
        {
            PreviewError = ex.Message;
            ShowPreview();
        }
    }

    private void ApplyCalculation(QuickSaleReturnCalculation calculation, bool methodRequired, string? error)
    {
        PreviewMerchandiseMinor = calculation.MerchandiseValueMinor;
        PreviewDebtMinor = calculation.DebtReliefMinor;
        PreviewRefundMinor = calculation.RefundMinor;
        PreviewRemainingDebtMinor = calculation.RemainingDebtMinor;
        RefundMethodRequired = methodRequired || calculation.RefundMinor > 0 && SelectedRefundMethodCode is null;
        PreviewError = error;
        if (!methodRequired && calculation.RefundMinor == 0)
            RefundMethodRequired = false;
        var (bound, auto) = AllocationInvoices(CalculatedPairs(calculation));
        var described = ReturnReceiptDocument.DescribeAllocation(bound, auto);
        if (described.Length > 0)
            _allocationNotice = described;

        var byMedicine = calculation.Items
            .GroupBy(item => item.MedicineId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.ValueMinor), StringComparer.Ordinal);
        var cur = _services.CurrentSettings.CurrencySymbol;
        var page = _linesPager.CurrentSlice(_lines);
        for (var i = 0; i < page.Count && i < _gridLines.Rows.Count; i++)
        {
            _gridLines.Rows[i].Cells["Price"].Value = byMedicine.TryGetValue(page[i].MedicineId, out var value)
                ? Money.Format(value, cur)
                : "—";
        }

        ShowPreview();
    }

    private void ShowPreview()
    {
        RestoreRtlLabels();
        var cur = _services.CurrentSettings.CurrencySymbol;
        var notices = new[] { StatusMessage, PreviewError }
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text!.Replace('\n', ' ').Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        _lblWarning.Text = "\u200F" + string.Join("  —  ", notices);
        _lblWarning.AutoEllipsis = true;
        _warningHost.Visible = notices.Count > 0;
        _lblPreview.Text =
            "\u200F" +
            $"قيمة المرتجع: {Money.Format(PreviewMerchandiseMinor, cur)}\n\u200F" +
            $"المبلغ المخصوم من الدين: {Money.Format(PreviewDebtMinor, cur)}\n\u200F" +
            $"المبلغ النقدي المسترد: {Money.Format(PreviewRefundMinor, cur)}\n\u200F" +
            $"الدين المتبقي: {Money.Format(PreviewRemainingDebtMinor, cur)}";
        _hint.Text = "\u200F" + HintText + (_allocationNotice.Length > 0 ? "\n\u200F" + _allocationNotice : "");
        _cmbMethod.Enabled = CanPost && PreviewRefundMinor > 0;
        RefreshAccounts();
        UpdateOptionsHeight();
    }

    private void RefreshAccounts()
    {
        var needsAccount = CanPost && PreviewRefundMinor > 0;
        _fillingAccounts = true;
        PaymentAccountUi.Reload(_services, _cmbAccount, _accounts, _lblAccountIssue, SelectedRefundMethodCode ?? PaymentMethods.Cash, needsAccount);
        _fillingAccounts = false;
        UpdateExchange();
    }

    private void UpdateExchange()
    {
        if (!_fillingAccounts)
            _exchangeBar.Update(null, PaymentAccountUi.Selected(_cmbAccount, _accounts)?.CurrencyCode, PreviewRefundMinor);
    }

    private void ReadLines()
    {
        if (_gridLines.IsHandleCreated)
        {
            if (_gridLines.IsCurrentCellDirty)
                _gridLines.CommitEdit(DataGridViewDataErrorContexts.Commit);
            if (_gridLines.IsCurrentCellInEditMode)
                _gridLines.EndEdit();
        }

        var page = _linesPager.CurrentSlice(_lines);
        for (var i = 0; i < page.Count && i < _gridLines.Rows.Count; i++)
        {
            page[i].Resellable = ParseQty(_gridLines.Rows[i].Cells["Resellable"].Value);
            page[i].WriteOff = ParseQty(_gridLines.Rows[i].Cells["WriteOff"].Value);
            page[i].ReasonDisplay = Convert.ToString(_gridLines.Rows[i].Cells["Reason"].Value);
        }
    }

    private List<QuickSaleReturnMedicineRequest> BuildRequests()
    {
        var requests = new List<QuickSaleReturnMedicineRequest>();
        foreach (var line in _lines)
        {
            if (line.Resellable == 0 && line.WriteOff == 0)
                continue;
            requests.Add(new QuickSaleReturnMedicineRequest
            {
                MedicineId = line.MedicineId,
                ResellableQuantity = line.Resellable,
                WriteOffQuantity = line.WriteOff,
                WriteOffReason = line.WriteOff > 0 ? ReasonCode(line.ReasonDisplay) : null,
                SourceSaleId = line.SourceSaleId
            });
        }

        return requests;
    }

    private string LinesAllocationNotice()
    {
        var parts = new List<string>();
        var bound = _lines
            .Where(line => line.SourceSaleId is not null)
            .Select(line => InvoiceNumberOf(line.SourceSaleId!))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (bound.Count > 0)
            parts.Add($"من الفاتورة المحددة فقط: {string.Join("، ", bound)}");
        if (_lines.Any(line => line.SourceSaleId is null))
            parts.Add("الأصناف المضافة بالبحث تُوزَّع تلقائياً على أقدم المبيعات المدفوعة بالكامل");
        return parts.Count == 0 ? "" : "توزيع المرتجع: " + string.Join(" · ", parts);
    }

    private static IEnumerable<(string MedicineId, string SaleId)> CalculatedPairs(QuickSaleReturnCalculation calculation)
    {
        var medicineByItem = calculation.Items.ToDictionary(item => item.Key, item => item.MedicineId, StringComparer.Ordinal);
        return calculation.Allocations.Select(item => (medicineByItem.GetValueOrDefault(item.ItemKey) ?? "", item.SaleId));
    }

    /// <summary>Invoice numbers the return draws from, split into rows bound to a loaded invoice and rows allocated automatically.</summary>
    private (List<string> Bound, List<string> Auto) AllocationInvoices(IEnumerable<(string MedicineId, string SaleId)> allocations)
    {
        var boundMedicines = _lines
            .Where(line => line.SourceSaleId is not null)
            .Select(line => line.MedicineId)
            .ToHashSet(StringComparer.Ordinal);
        var bound = new List<string>();
        var auto = new List<string>();
        foreach (var (medicineId, saleId) in allocations)
        {
            var number = InvoiceNumberOf(saleId);
            var target = boundMedicines.Contains(medicineId) ? bound : auto;
            if (!target.Contains(number))
                target.Add(number);
        }

        return (bound, auto);
    }

    private string InvoiceNumberOf(string saleId)
    {
        if (_invoiceNumbers.TryGetValue(saleId, out var number))
            return number;
        number = _services.SalesCheckout.GetById(saleId)?.InvoiceNumber ?? "—";
        _invoiceNumbers[saleId] = number;
        return number;
    }

    private QuickSaleReturnRequest BuildRequest(List<QuickSaleReturnMedicineRequest> lines, string? method) => new()
    {
        ActingUserId = _services.CurrentUser?.Id ?? "",
        ClientRequestId = _clientRequestId,
        Reason = string.IsNullOrWhiteSpace(ReturnReason) ? "معاينة" : ReturnReason.Trim(),
        RefundMethod = method,
        FinancialAccountId = !string.IsNullOrWhiteSpace(method) && PreviewRefundMinor > 0
            ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
            : null,
        RefundForeignMinor = !string.IsNullOrWhiteSpace(method) && PreviewRefundMinor > 0 ? _exchange.ConvertedMinor : null,
        ApplyDebtCancellation = ApplyDebtCancellation,
        CustomerId = ApplyDebtCancellation ? SelectedCustomerId : null,
        Lines = lines
    };

    private void SearchCustomers()
    {
        _customerMatches.Clear();
        _gridCustomerResults.Rows.Clear();
        var query = _txtCustomerSearch.Text.Trim();
        if (!_chkDebt.Checked || string.IsNullOrWhiteSpace(query) || _selectedCustomer is not null)
        {
            HideCustomerResults();
            return;
        }

        _customerMatches.AddRange(_services.CustomerAccounts.Search(query));
        foreach (var customer in _customerMatches)
        {
            _gridCustomerResults.Rows.Add(
                string.IsNullOrWhiteSpace(customer.Code) ? "—" : customer.Code,
                customer.Name,
                string.IsNullOrWhiteSpace(customer.Phone) ? "—" : customer.Phone,
                Money.Format(customer.BalanceMinor, _services.CurrentSettings.CurrencySymbol));
        }

        _customerPager.Capture(resetPage: true);
        _customerResultsHost.Visible = _customerMatches.Count > 0;
        PlaceCustomerResults();
    }

    private void SelectCustomerMatch(int index)
    {
        if (index < 0 || index >= _customerMatches.Count)
            return;
        ApplySelectedCustomer(_customerMatches[index]);
        RefreshPreview();
    }

    private void ApplySelectedCustomer(Customer customer)
    {
        _selectedCustomer = customer;
        _loading = true;
        _txtCustomerSearch.Text = customer.Name;
        _loading = false;
        HideCustomerResults();
    }

    private void ClearSelectedCustomer()
    {
        _selectedCustomer = null;
        _loading = true;
        _txtCustomerSearch.Clear();
        _loading = false;
        HideCustomerResults();
    }

    private void HideCustomerResults()
    {
        _customerMatches.Clear();
        _gridCustomerResults.Rows.Clear();
        _customerResultsHost.Visible = false;
    }

    private void AddCustomerResultColumn(string name, string header, float weight)
    {
        var index = _gridCustomerResults.Columns.Add(name, header);
        _gridCustomerResults.Columns[index].FillWeight = weight;
        _gridCustomerResults.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void Notify(string text, string title, MessageBoxIcon icon)
    {
        StatusMessage = text;
        PreviewError = text;
        ShowPreview();
        if (ConfirmForTests is not null)
            return;
        AppTheme.ShowRtlMessage(this, text, title, MessageBoxButtons.OK, icon);
    }

    private bool IsActiveAdmin
    {
        get
        {
            var user = _services.CurrentUser;
            return user is not null
                && user.IsActive
                && user.DeletedAtUtc is null
                && string.Equals(user.Role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void AddResultColumn(string name, string header, float weight)
    {
        var index = _gridResults.Columns.Add(name, header);
        _gridResults.Columns[index].FillWeight = weight;
        _gridResults.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void AddLineColumn(string name, string header, float weight, bool readOnly)
    {
        var index = _gridLines.Columns.Add(name, header);
        var column = _gridLines.Columns[index];
        column.FillWeight = weight;
        column.ReadOnly = readOnly;
        column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private static void Fit(KryptonButton button, int height, int minWidth)
    {
        var font = button.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(button.Text, font).Width;
        button.Size = new Size(Math.Max(minWidth, textW + 36), height);
    }

    private static int ParseQty(object? value)
    {
        var text = Convert.ToString(value)?.Trim();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty) ? qty : 0;
    }

    private static string? MethodCode(int index) => index switch
    {
        1 => PaymentMethods.Cash,
        2 => PaymentMethods.Card,
        3 => PaymentMethods.BankTransfer,
        4 => PaymentMethods.Other,
        _ => null
    };

    private static string? ReasonCode(string? display) => display switch
    {
        "منتهي" => SaleReturnWriteOffReasons.Expired,
        "تالف" => SaleReturnWriteOffReasons.Damaged,
        "غير صالح" => SaleReturnWriteOffReasons.Unfit,
        _ => null
    };

    private sealed class LineEdit
    {
        public string MedicineId { get; init; } = string.Empty;
        public string ArabicName { get; init; } = string.Empty;
        public int RemainingQuantity { get; init; }
        public string? SourceSaleId { get; init; }
        public string? SourceInvoiceNumber { get; init; }
        public int Resellable;
        public int WriteOff;
        public string? ReasonDisplay;
    }
}
