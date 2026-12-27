using System.ComponentModel;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class SaleReturnForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly SaleReturnWorkspace? _workspace;
    private readonly List<LineEdit> _edits = [];
    private readonly KryptonDataGridView _grid;
    private readonly KryptonTextBox _txtReason;
    private readonly KryptonComboBox _cmbMethod;
    private readonly KryptonComboBox _cmbAccount;
    private readonly Label _lblAccountIssue;
    private readonly List<PaymentAccountOption> _accounts = [];
    private readonly ExchangeFields _exchange;
    private readonly ExchangeBar _exchangeBar;
    private bool _fillingAccounts;
    private readonly KryptonButton _btnPost = new() { Text = "تسجيل المرتجع" };
    private readonly Label _lblHeader;
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _loading = true;
    private bool _busy;
    private bool _posted;
    private GridPagerBar _pager = null!;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ClientRequestId => _clientRequestId;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPost => IsActiveAdmin && _workspace?.Sale.Status == SaleStatuses.Completed && !_posted;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PostButtonEnabled => _btnPost.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ReturnReason
    {
        get => _txtReason.Text;
        set => _txtReason.Text = value ?? "";
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedRefundMethodCode => MethodCode(_cmbMethod.SelectedIndex);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewMerchandiseMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewDebtMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewRefundMinor { get; private set; }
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
    public string? LastConfirmation { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, bool>? ConfirmForTests { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HeaderText => _lblHeader.Text + (_headerSummary.Length > 0 ? "\n" + _headerSummary : "");
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LineCount => _edits.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> LineIds => _edits.Select(edit => edit.Line.SaleItemId).ToList();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> MedicineNames => _edits.Select(edit => edit.Line.MedicineArabicName).ToList();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> BatchNumbers => _edits.Select(edit => edit.Line.BatchNumber ?? "").ToList();

    public SaleReturnForm(AppServices services, string saleId)
    {
        _services = services;
        _workspace = services.SalesCheckout.GetSaleReturnWorkspace(saleId);

        Text = "إرجاع فاتورة";
        Size = new Size(1120, 760);
        MinimumSize = new Size(960, 720);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        // RTL base direction everywhere below: "قيمة البضاعة: 0.00 ر.ي" then reads label → amount → currency from the right.
        _lblHeader = RtlLabel(AppTheme.FontBold(11f), AppTheme.TextPrimary);
        _lblHeader.Dock = DockStyle.Top;
        _lblHeader.Padding = new Padding(16, 4, 16, 2);
        _summary = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = SummaryCaptions.Length,
            RowCount = 1,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(12, 0, 12, 2)
        };
        _summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        foreach (var caption in SummaryCaptions)
        {
            _summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / SummaryCaptions.Length));
            var chip = new SummaryChip(caption) { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
            _summaryChips.Add(chip);
            _summary.Controls.Add(chip);
        }
        _summary.Height = _summaryChips[0].PreferredHeight + _summary.Padding.Vertical;

        var hint = RtlLabel(AppTheme.FontRegular(10f), AppTheme.TextMuted);
        hint.Dock = DockStyle.Top;
        hint.Padding = new Padding(16, 0, 16, 2);
        hint.Text = "الكميات بالوحدة الأساسية (حبة). يمكن الجمع بين الكمية القابلة للبيع وغير القابلة للبيع في نفس البند.";
        hint.Height = TextRenderer.MeasureText(hint.Text, hint.Font).Height + hint.Padding.Vertical + 2;

        _txtReason = new KryptonTextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Multiline = false, Margin = new Padding(0) };
        AppTheme.StyleTextBox(_txtReason, 10.5f);
        _txtReason.CueHint.CueHintText = "اكتب سبب المرتجع";
        _txtReason.CueHint.Font = AppTheme.FontRegular(10.5f);
        _txtReason.CueHint.Color1 = AppTheme.TextMuted;
        _txtReason.CueHint.Padding = new Padding(6, 0, 6, 0);
        _txtReason.StateCommon.Content.Padding = new Padding(10, 4, 10, 4);
        _txtReason.RightToLeft = RightToLeft.Yes;
        var reasonCaption = RtlLabel(AppTheme.FontBold(10.5f), AppTheme.TextPrimary);
        reasonCaption.AutoSize = true;
        reasonCaption.Anchor = AnchorStyles.None;
        reasonCaption.Margin = new Padding(12, 0, 0, 0);
        reasonCaption.Text = "سبب المرتجع";
        _reasonRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        _reasonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _reasonRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _reasonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _reasonRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _reasonRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _reasonRow.Controls.Add(reasonCaption, 0, 0);
        _reasonRow.Controls.Add(_txtReason, 1, 0);
        var reasonRow = _reasonRow;
        _reasonHost = new Panel
        {
            Dock = DockStyle.Top,
            Padding = new Padding(16, 0, 16, 1),
            BackColor = Color.White
        };

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.ReadOnly = false;
        _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        AddColumn("Name", "الصنف", 16, readOnly: true);
        AddColumn("Batch", "التشغيلة", 10, readOnly: true);
        AddColumn("Expiry", "الصلاحية", 10, readOnly: true);
        AddColumn("Sold", "الكمية الأصلية", 12, readOnly: true);
        AddColumn("Previous", "المرتجع سابقاً", 10, readOnly: true);
        AddColumn("Remaining", "المتبقي", 8, readOnly: true);
        AddColumn("Unit", "سعر الوحدة", 10, readOnly: true);
        AddColumn("Value", "قيمة البند", 10, readOnly: true);
        AddColumn("Resellable", "قابلة للبيع", 8, readOnly: false);
        AddColumn("WriteOff", "غير قابلة للبيع", 10, readOnly: false);
        var reason = new DataGridViewComboBoxColumn
        {
            Name = "Reason",
            HeaderText = "سبب الإسقاط",
            FlatStyle = FlatStyle.Flat,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
            FillWeight = 12,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        reason.Items.AddRange("—", "منتهي", "تالف", "غير صالح");
        _grid.Columns.Add(reason);
        _grid.DataError += (_, e) => { e.ThrowException = false; };
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);
        _grid.CellEndEdit += (_, e) =>
        {
            if (_loading || e.RowIndex < 0)
                return;
            ReadRow(e.RowIndex);
            RefreshPreview();
        };

        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.None, Margin = new Padding(0) };
        AppTheme.StyleCombo(_cmbMethod, 10.5f);
        _cmbMethod.Items.AddRange(new object[] { "—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى" });
        _cmbMethod.SelectedIndex = 0;
        var methodFont = _cmbMethod.StateCommon.ComboBox.Content.Font ?? AppTheme.FontRegular(10.5f);
        var widestMethod = _cmbMethod.Items.Cast<object>().Max(item => TextRenderer.MeasureText(item.ToString(), methodFont).Width);
        // Text + drop-down arrow + Krypton's wider Cairo rendering.
        var methodW = Math.Max(180, widestMethod + 96);
        _cmbMethod.MinimumSize = new Size(methodW, _cmbMethod.MinimumSize.Height);
        _cmbMethod.Width = methodW;
        _cmbMethod.DropDownWidth = methodW;
        _cmbMethod.SelectedIndexChanged += (_, _) =>
        {
            if (!_loading)
                RefreshPreview();
            RefreshAccounts();
        };

        _cmbAccount = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.None, Margin = new Padding(0), Width = 220 };
        AppTheme.StyleCombo(_cmbAccount, 10.5f);
        _exchange = new ExchangeFields(services.CurrentSettings.CurrencySymbol, services.FinancialAccounts.SaleRate);
        _exchange.Lock();
        _exchangeBar = new ExchangeBar(_exchange, "المبلغ المردود");
        _cmbAccount.SelectedIndexChanged += (_, _) => UpdateExchange();
        _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();

        _lblNotice = RtlLabel(AppTheme.FontBold(10f), Color.FromArgb(185, 28, 28));
        _lblNotice.AutoSize = false;
        _lblNotice.Dock = DockStyle.Fill;
        _lblNotice.Margin = new Padding(0, 0, 0, 4);
        _lblNote = RtlLabel(AppTheme.FontRegular(9.5f), AppTheme.TextMuted);
        _lblNote.AutoSize = true;
        _lblNote.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _lblNote.Margin = new Padding(0, 0, 0, 4);
        _lblNote.Text = "يُلغى دين العميل أولاً، ولا يُرد إلا ما يتبقى بعد إلغاء الدين.";
        var methodCaption = RtlLabel(AppTheme.FontBold(10.5f), AppTheme.TextPrimary);
        methodCaption.AutoSize = true;
        methodCaption.Anchor = AnchorStyles.None;
        methodCaption.Margin = new Padding(12, 0, 24, 0);
        methodCaption.Text = "طريقة الرد";

        _reasonRow.Controls.Add(methodCaption, 2, 0);
        _reasonRow.Controls.Add(_cmbMethod, 3, 0);
        const string methodTip = "تُستخدم فقط إذا بقي مبلغ يُرد للعميل بعد إلغاء دين الفاتورة.";
        _tips.SetToolTip(_cmbMethod, methodTip);
        _tips.SetToolTip(methodCaption, methodTip);

        var accountCaption = RtlLabel(AppTheme.FontBold(10.5f), AppTheme.TextPrimary);
        accountCaption.AutoSize = true;
        accountCaption.Anchor = AnchorStyles.None;
        accountCaption.Margin = new Padding(12, 0, 0, 0);
        accountCaption.Text = "الحساب المالي";
        _accountRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        _accountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _accountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _accountRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _accountRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _accountRow.Controls.Add(accountCaption, 0, 0);
        _accountRow.Controls.Add(_cmbAccount, 1, 0);
        var accountNotes = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
        accountNotes.Controls.Add(_lblAccountIssue);
        accountNotes.Controls.Add(_exchangeBar);
        _accountRow.Controls.Add(accountNotes, 2, 0);
        _reasonStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        _reasonStack.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        _reasonStack.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        _reasonStack.Controls.Add(_reasonRow, 0, 0);
        _reasonStack.Controls.Add(_accountRow, 0, 1);
        _reasonHost.Controls.Add(_reasonStack);

        // RTL table, column 0 at the right: [caption][amount] for each total, the debt-first note at the far end.
        _previewTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 4,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes
        };
        _previewTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _previewTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _previewTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _previewTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _previewTable.Controls.Add(_lblNotice, 0, 0);
        _previewTable.SetColumnSpan(_lblNotice, 4);
        var amountFont = AppTheme.FontBold(10.5f);
        for (var i = 0; i < PreviewCaptions.Length; i++)
        {
            var caption = RtlLabel(AppTheme.FontRegular(10.5f), AppTheme.TextPrimary);
            caption.AutoSize = true;
            caption.Anchor = AnchorStyles.Right;
            caption.Margin = new Padding(0);
            caption.Text = PreviewCaptions[i] + ":";
            var amount = RtlLabel(amountFont, AppTheme.TextPrimary);
            amount.AutoSize = true;
            amount.Anchor = AnchorStyles.Right;
            amount.Margin = new Padding(0, 0, 8, 0);
            _previewAmounts.Add(amount);
            _previewTable.Controls.Add(caption, 0, i + 1);
            _previewTable.Controls.Add(amount, 1, i + 1);
        }
        _previewTable.Controls.Add(_lblNote, 3, 3);
        _previewHost = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.White,
            Padding = new Padding(16, 2, 16, 2)
        };
        _previewHost.Controls.Add(_previewTable);
        _previewHost.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = AppTheme.BorderColor });

        _footer = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.White,
            Padding = new Padding(16, 6, 28, 12),
            RightToLeft = RightToLeft.No
        };
        _footer.Height = _footer.Padding.Vertical + FooterButtonHeight;
        // Fixed-size buttons: the theme's styling helpers widen buttons after layout, which made them overlap.
        StyleFooterButton(_btnPost, AppTheme.PrimaryDark, Color.White, AppTheme.PrimaryDark, Color.FromArgb(17, 94, 89));
        StyleFooterButton(_btnClose, Color.White, AppTheme.TextPrimary, AppTheme.InputBorder, Color.FromArgb(241, 245, 249));
        _btnClose.DialogResult = DialogResult.Cancel;
        _btnPost.Click += (_, _) => RequestPost();
        _footer.Controls.Add(_btnPost);
        _footer.Controls.Add(_btnClose);
        _footer.Resize += (_, _) => LayoutFooter();
        CancelButton = _btnClose;

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0), BackColor = Color.White };
        gridHost.Controls.Add(_grid);
        _pager = new GridPagerBar();
        _pager.PageChanged += (_, _) =>
        {
            FlushVisibleEdits();
            RenderEditPage();
        };
        gridHost.Controls.Add(_pager);
        host.Controls.Add(gridHost);
        host.Controls.Add(_previewHost);
        host.Controls.Add(_reasonHost);
        host.Controls.Add(hint);
        host.Controls.Add(_summary);
        host.Controls.Add(_lblHeader);
        host.Controls.Add(_footer);
        // Totals and the post button stay pinned; the header, refund fields and lines scroll together.
        _bodyScroll = GridPageScrollHost.Wrap(host, [_footer, _previewHost], _grid);

        BindWorkspace();
        FitColumns();
        _loading = false;
        RefreshPreview();
        ApplyAccess();
        LayoutSections();
        Resize += (_, _) => LayoutSections();
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            RestoreRtl();
            LayoutSections();
            ScrollGridToStart();
            BeginInvoke(() =>
            {
                LayoutSections();
                _bodyScroll.GrowFormToFit(this);
                ScrollGridToStart();
            });
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tips.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Shows the grid from its reading start (right edge): الصنف، التشغيلة، الصلاحية come first.</summary>
    private void ScrollGridToStart()
    {
        if (_grid.Rows.Count == 0 || !_grid.IsHandleCreated)
            return;
        var name = _grid.Columns["Name"]!;
        if (_grid.CurrentCell?.ColumnIndex != name.Index)
            _grid.CurrentCell = _grid.Rows[0].Cells[name.Index];
        _grid.FirstDisplayedScrollingColumnIndex = name.Index;
        _grid.HorizontalScrollingOffset = 0;
    }

    private static readonly string[] SummaryCaptions = ["الصافي", "المدفوع", "الدين المتبقي", "أقصى مبلغ قابل للرد"];
    private static readonly string[] PreviewCaptions = ["قيمة البضاعة", "إلغاء الدين", "المبلغ المرتجع"];
    private const int FooterButtonHeight = 40;
    private const int FooterButtonGap = 12;
    private readonly TableLayoutPanel _summary;
    private readonly List<SummaryChip> _summaryChips = [];
    private readonly Panel _reasonHost;
    private readonly TableLayoutPanel _reasonRow;
    private readonly TableLayoutPanel _accountRow;
    private readonly TableLayoutPanel _reasonStack;
    private readonly Panel _previewHost;
    private readonly TableLayoutPanel _previewTable;
    private readonly List<Label> _previewAmounts = [];
    private readonly Label _lblNotice;
    private readonly Label _lblNote;
    private readonly Panel _footer;
    private readonly GridPageScrollHost _bodyScroll;
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private string _headerSummary = "";
    private readonly ToolTip _tips = new();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool RefundMethodPickerEnabled => _cmbMethod.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AccountSelectorEnabled => _cmbAccount.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? FinancialAccountId => PreviewRefundMinor > 0
        ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
        : null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int AccountRowHeight => _cmbAccount.Height;

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string FirstDisplayedColumnName => _grid.FirstDisplayedScrollingColumnIndex >= 0
        ? _grid.Columns[_grid.FirstDisplayedScrollingColumnIndex].Name
        : "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int GridHorizontalOffset => _grid.HorizontalScrollingOffset;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Rectangle PostButtonBounds => _btnPost.Bounds;
    /// <summary>Room the post button leaves around its label as measured by GDI (Krypton draws Cairo wider).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PostButtonLabelSlack => _btnPost.Width - TextRenderer.MeasureText(_btnPost.Text, _btnPost.StateCommon.Content.ShortText.Font ?? Font).Width;

    /// <summary>Every summary chip (caption and amount) fits its box without clipping.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SummaryFullyVisible => _summaryChips.All(chip => chip.FullyVisible);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> SummaryValues => _summaryChips.Select(chip => chip.Value).ToList();
    /// <summary>Totals below the grid as shown, one "caption: amount" per line.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> PreviewLines => PreviewCaptions.Select((caption, i) => $"{caption}: {_previewAmounts[i].Text}").ToList();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PreviewLabelsAreRtl => _previewAmounts.All(label => label.RightToLeft == RightToLeft.Yes);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<Rectangle> FooterButtonBounds => [_btnClose.Bounds, _btnPost.Bounds];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Size FooterClientSize => _footer.ClientSize;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ReasonFieldHeight => _txtReason.Height;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ReasonHostHeight => _reasonHost.Height;
    /// <summary>Room the method picker leaves beyond its widest item (the drop-down arrow lives there).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int MethodPickerSlack => _cmbMethod.Width - _cmbMethod.Items.Cast<object>()
        .Max(item => TextRenderer.MeasureText(item.ToString(), _cmbMethod.StateCommon.ComboBox.Content.Font ?? Font).Width);
    /// <summary>Columns whose width is below what their header needs.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> ClippedColumnHeaders
    {
        get
        {
            var font = _grid.ColumnHeadersDefaultCellStyle.Font ?? _grid.StateCommon.HeaderColumn.Content.Font ?? AppTheme.FontBold(10.5f);
            return _grid.Columns.Cast<DataGridViewColumn>()
                .Where(column => column.Visible && column.Width < TextRenderer.MeasureText(column.HeaderText, font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 24)
                .Select(column => column.HeaderText)
                .ToList();
        }
    }
    /// <summary>How many full rows fit under the column headers (and above the horizontal scrollbar when shown).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int GridRowCapacity => (_grid.ClientSize.Height - _grid.ColumnHeadersHeight
        - (_grid.Controls.OfType<HScrollBar>().Any(bar => bar.Visible) ? SystemInformation.HorizontalScrollBarHeight : 0)) / Math.Max(1, _grid.RowTemplate.Height);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int GridRowCount => _grid.Rows.GetRowCount(DataGridViewElementStates.Visible);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool GridScrollsVertically => _grid.ScrollBars is ScrollBars.Both or ScrollBars.Vertical;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PostButtonOutsideScrollBody => !_bodyScroll.Content.Contains(_btnPost);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool EditableColumnsBeforePrices =>
        _grid.Columns["Resellable"]!.DisplayIndex < _grid.Columns["Unit"]!.DisplayIndex
        && _grid.Columns["Reason"]!.DisplayIndex < _grid.Columns["Unit"]!.DisplayIndex;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HorizontalScrollAvailable => _grid.ScrollBars is ScrollBars.Both or ScrollBars.Horizontal;

    private static Label RtlLabel(Font font, Color color) => new()
    {
        AutoSize = false,
        Font = font,
        ForeColor = color,
        BackColor = Color.White,
        TextAlign = ContentAlignment.MiddleLeft,
        RightToLeft = RightToLeft.Yes,
        UseCompatibleTextRendering = false
    };

    // AppTheme.PolishText may flip labels back to LTR; the summary and totals need an RTL base direction.
    private void RestoreRtl()
    {
        foreach (var label in new[] { _lblHeader, _lblNotice, _lblNote }.Concat(_previewAmounts))
        {
            label.RightToLeft = RightToLeft.Yes;
            label.TextAlign = ContentAlignment.MiddleLeft;
        }
        foreach (var chip in _summaryChips)
            chip.RestoreRtl();
    }

    private void LayoutSections()
    {
        var headerW = Math.Max(200, _lblHeader.Width - _lblHeader.Padding.Horizontal);
        var headerH = TextRenderer.MeasureText(_lblHeader.Text, _lblHeader.Font, new Size(headerW, int.MaxValue),
            TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + _lblHeader.Padding.Vertical + 4;
        if (_lblHeader.Height != headerH)
            _lblHeader.Height = headerH;

        var chipH = _summaryChips.Max(chip => chip.PreferredHeight) + _summary.Padding.Vertical;
        if (_summary.Height != chipH)
            _summary.Height = chipH;

        var reasonH = Math.Max(_txtReason.Height, _cmbMethod.Height);
        var accountH = Math.Max(_cmbAccount.Height, 32);
        var hostH = reasonH + accountH + _reasonHost.Padding.Vertical;
        if (_reasonHost.Height != hostH)
            _reasonHost.Height = hostH;

        var noticeW = Math.Max(200, _previewTable.Width);
        var noticeH = _lblNotice.Text.Length == 0 ? 0 : TextRenderer.MeasureText(_lblNotice.Text, _lblNotice.Font, new Size(noticeW, int.MaxValue),
            TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + 4;
        var amountH = TextRenderer.MeasureText("قيمة 0.00", AppTheme.FontBold(10.5f)).Height + 1;
        _previewTable.RowStyles.Clear();
        _previewTable.RowStyles.Add(new RowStyle(SizeType.Absolute, noticeH + (noticeH > 0 ? _lblNotice.Margin.Vertical : 0)));
        for (var i = 0; i < PreviewCaptions.Length; i++)
            _previewTable.RowStyles.Add(new RowStyle(SizeType.Absolute, amountH));
        var previewH = (int)_previewTable.RowStyles.Cast<RowStyle>().Sum(row => row.Height) + _previewHost.Padding.Vertical + 1;
        if (_previewHost.Height != previewH)
            _previewHost.Height = previewH;

        LayoutFooter();
    }

    public void SetQuantities(string saleItemId, int resellable, int writeOff, string? reasonDisplay = null)
    {
        var index = _edits.FindIndex(edit => edit.Line.SaleItemId == saleItemId);
        if (index < 0)
            throw new ArgumentException("بند الفاتورة غير موجود في الفاتورة الأصلية.");
        _loading = true;
        _edits[index].Resellable = resellable;
        _edits[index].WriteOff = writeOff;
        if (reasonDisplay is not null)
            _edits[index].ReasonDisplay = reasonDisplay;
        _pager.JumpToIndex(index);
        RenderEditPage();
        _loading = false;
        RefreshPreview();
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

    public int Remaining(string saleItemId) =>
        _edits.First(edit => edit.Line.SaleItemId == saleItemId).Line.RemainingQuantity;

    public int EnteredResellable(string saleItemId) =>
        _edits.First(edit => edit.Line.SaleItemId == saleItemId).Resellable;

    public int EnteredWriteOff(string saleItemId) =>
        _edits.First(edit => edit.Line.SaleItemId == saleItemId).WriteOff;

    public void RequestPost()
    {
        if (_busy || _posted)
            return;
        if (!CanPost)
        {
            Notify("ليست لديك صلاحية لهذه العملية.", "صلاحيات", MessageBoxIcon.Warning);
            return;
        }

        if (!TryReadGrid(out var readError))
        {
            Notify(readError!, "مرتجع المبيعات", MessageBoxIcon.Warning);
            return;
        }

        var requests = BuildRequests();
        if (requests.Count == 0)
        {
            Notify(SaleReturnRules.QuantityRequiredMessage, "مرتجع المبيعات", MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReturnReason))
        {
            Notify(SalesRepository.ReturnReasonRequiredMessage, "مرتجع المبيعات", MessageBoxIcon.Warning);
            return;
        }

        SaleReturnCalculation calculation;
        try
        {
            calculation = SaleReturnRules.Calculate(InvoiceState(), requests, SelectedRefundMethodCode);
        }
        catch (Exception ex)
        {
            Notify(ex.Message, "مرتجع المبيعات", MessageBoxIcon.Warning);
            return;
        }

        var accountId = calculation.RefundMinor > 0
            ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
            : null;
        if (calculation.RefundMinor > 0 && string.IsNullOrWhiteSpace(accountId))
        {
            Notify(FinancialAccountPaymentRules.NoEligibleAccountMessage, "مرتجع المبيعات", MessageBoxIcon.Warning);
            return;
        }

        if (calculation.RefundMinor > 0 && _exchange.ConvertedMinor is <= 0)
        {
            Notify(Pharmacy.Data.Accounting.SaleRateStore.MissingMessage(_exchange.ToSymbol), "مرتجع المبيعات", MessageBoxIcon.Warning);
            return;
        }

        LastConfirmation = BuildSummary(calculation)
            + (calculation.RefundMinor > 0 && _exchange.ConvertedMinor is { } refund ? $"\nيُسلَّم للعميل: {Money.Format(refund, _exchange.ToSymbol)}" : "");
        var accepted = ConfirmForTests?.Invoke(LastConfirmation)
            ?? AppTheme.ShowRtlMessage(this, LastConfirmation, "تأكيد المرتجع",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        if (!accepted)
            return;

        var request = new SaleReturnRequest
        {
            SaleId = _workspace!.Sale.Id,
            ActingUserId = _services.RequireUserId(),
            ClientRequestId = _clientRequestId,
            Reason = ReturnReason.Trim(),
            RefundMethod = calculation.RefundMinor > 0 ? calculation.RefundMethod : null,
            FinancialAccountId = accountId,
            RefundForeignMinor = accountId is null ? null : _exchange.ConvertedMinor,
            Lines = requests
        };

        _busy = true;
        _btnPost.Enabled = false;
        try
        {
            var saved = _services.SalesCheckout.PostSaleReturn(request);
            _posted = true;
            PostedReturnNumber = saved.ReturnNumber;
            PostedReceipt = BuildReceipt(saved);
            StatusMessage = $"تم تسجيل المرتجع {saved.ReturnNumber}";
            ShowPreview();
            if (ConfirmForTests is null)
            {
                AppTheme.ShowRtlMessage(this, StatusMessage, "مرتجع المبيعات",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                var print = AppTheme.ShowRtlMessage(this, "طباعة سند المرتجع؟", "سند مرتجع",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (print == DialogResult.Yes)
                    ReceiptPrinter.PrintOrPreviewReturn(PostedReceipt, _services.CurrentSettings, previewOnly: false, this);
            }

            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            Notify(ex.Message, "تعذر تسجيل المرتجع", MessageBoxIcon.Warning);
            _btnPost.Enabled = CanPost;
        }
        finally
        {
            _busy = false;
        }
    }

    private void BindWorkspace()
    {
        if (_workspace is null)
        {
            _lblHeader.Text = SaleVoidRules.NotFoundMessage;
            _summary.Visible = false;
            return;
        }

        var sale = _workspace.Sale;
        var customer = string.IsNullOrWhiteSpace(sale.CustomerName)
            ? "عميل نقدي"
            : HumanIdRules.FormatNameWithCode(sale.CustomerName, sale.CustomerCode);
        var cur = _services.CurrentSettings.CurrencySymbol;
        var remainingDebt = Math.Max(0, sale.NetTotalMinor - sale.PaidAmountMinor - _workspace.PreviouslyCancelledDebtMinor);
        var refundable = Math.Max(0, sale.PaidAmountMinor - _workspace.PreviouslyRefundedMinor);
        // Invoice number and date are LTR runs; LRE…PDF keeps each one whole inside the Arabic line.
        // RLM around the dots: a neutral between two LTR runs would otherwise join them and swap their order.
        _lblHeader.Text = $"فاتورة \u202A{sale.InvoiceNumber}\u202C\u200F · \u200F\u202A{UtcClock.FormatLocalDateTime(sale.SaleDateUtc)}\u202C\u200F · {customer}";
        long[] amounts = [sale.NetTotalMinor, sale.PaidAmountMinor, remainingDebt, refundable];
        for (var i = 0; i < amounts.Length; i++)
            _summaryChips[i].Value = Money.Format(amounts[i], cur);
        _headerSummary = string.Join(" · ", SummaryCaptions.Select((caption, i) => $"{caption}: {Money.Format(amounts[i], cur)}"));

        foreach (var line in _workspace.Lines)
            _edits.Add(new LineEdit { Line = line, ReasonDisplay = "—" });
        RenderEditPage();
    }

    private void RenderEditPage()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        _pager.Bind(_edits.Count);
        _grid.Rows.Clear();
        foreach (var edit in _pager.CurrentSlice(_edits))
        {
            var line = edit.Line;
            _grid.Rows.Add(
                line.MedicineArabicName,
                string.IsNullOrWhiteSpace(line.BatchNumber) ? "—" : line.BatchNumber,
                string.IsNullOrWhiteSpace(line.ExpiryDate) ? "—" : line.ExpiryDate,
                SoldLabel(line),
                $"{line.PreviouslyReturnedQuantity} حبة",
                $"{line.RemainingQuantity} حبة",
                Money.Format(line.UnitPriceMinor, cur),
                Money.Format(line.LineTotalMinor, cur),
                edit.Resellable.ToString(CultureInfo.InvariantCulture),
                edit.WriteOff.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(edit.ReasonDisplay) ? "—" : edit.ReasonDisplay);
        }
    }

    private void FlushVisibleEdits()
    {
        var page = _pager.CurrentSlice(_edits);
        for (var i = 0; i < page.Count && i < _grid.Rows.Count; i++)
            ReadRow(i);
    }

    private void ApplyAccess()
    {
        var editable = CanPost;
        _grid.ReadOnly = !editable;
        _txtReason.Enabled = editable;
        _btnPost.Enabled = editable;
        if (!IsActiveAdmin)
            StatusMessage = "يمكن عرض المرتجع. تسجيل المرتجع متاح للمدير النشط فقط.";
        else if (_workspace?.Sale.Status == SaleStatuses.Voided)
            StatusMessage = SalesRepository.ReturnVoidedInvoiceMessage;
        else if (_workspace is not null && _workspace.Sale.Status != SaleStatuses.Completed)
            StatusMessage = SalesRepository.ReturnNotCompletedMessage;
        ShowPreview();
    }

    private void RefreshPreview()
    {
        PreviewMerchandiseMinor = 0;
        PreviewDebtMinor = 0;
        PreviewRefundMinor = 0;
        PreviewError = null;
        RefundMethodRequired = false;
        if (_workspace is null || _edits.Count == 0)
        {
            ShowPreview();
            return;
        }

        if (!TryReadGrid(out var readError))
        {
            PreviewError = readError;
            ShowPreview();
            return;
        }

        var requests = BuildRequests();
        if (requests.Count == 0)
        {
            ShowPreview();
            return;
        }

        try
        {
            var calculation = SaleReturnRules.Calculate(InvoiceState(), requests, SelectedRefundMethodCode);
            ApplyCalculation(calculation, methodRequired: false, error: null);
        }
        catch (ArgumentException ex) when (ex.Message == SaleReturnRules.RefundMethodRequiredMessage)
        {
            try
            {
                var probe = SaleReturnRules.Calculate(InvoiceState(), requests, PaymentMethods.Cash);
                ApplyCalculation(probe, methodRequired: true, error: ex.Message);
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

    private void ApplyCalculation(SaleReturnCalculation calculation, bool methodRequired, string? error)
    {
        PreviewMerchandiseMinor = calculation.MerchandiseValueMinor;
        PreviewDebtMinor = calculation.DebtReliefMinor;
        PreviewRefundMinor = calculation.RefundMinor;
        RefundMethodRequired = methodRequired || calculation.RefundMinor > 0 && SelectedRefundMethodCode is null;
        PreviewError = error;
        if (!methodRequired && calculation.RefundMinor == 0)
            RefundMethodRequired = false;
        ShowPreview();
    }

    private void ShowPreview()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        long[] amounts = [PreviewMerchandiseMinor, PreviewDebtMinor, PreviewRefundMinor];
        for (var i = 0; i < amounts.Length; i++)
            _previewAmounts[i].Text = Money.Format(amounts[i], cur);
        var notices = new[] { PreviewError, StatusMessage }
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.Ordinal);
        var notice = string.Join(" — ", notices!);
        var posted = PostedReturnNumber is not null && notice == StatusMessage;
        _lblNotice.Text = notice;
        _lblNotice.ForeColor = posted ? AppTheme.PrimaryDark : Color.FromArgb(185, 28, 28);
        // Stays usable even while the refund is 0: the return cancels debt first, and the choice only applies to a cash remainder.
        _cmbMethod.Enabled = CanPost;
        RefreshAccounts();
        if (IsHandleCreated)
            LayoutSections();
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

    private bool TryReadGrid(out string? error)
    {
        error = null;
        if (_grid.IsHandleCreated)
        {
            if (_grid.IsCurrentCellDirty)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            if (_grid.IsCurrentCellInEditMode)
                _grid.EndEdit();
        }
        FlushVisibleEdits();
        for (var i = 0; i < _pager.CurrentSlice(_edits).Count && i < _grid.Rows.Count; i++)
        {
            if (!ReadRow(i))
            {
                error = "أدخل كمية صحيحة.";
                return false;
            }
        }

        return true;
    }

    private bool ReadRow(int visibleIndex)
    {
        var absolute = _pager.AbsoluteIndex(visibleIndex);
        if (visibleIndex < 0 || visibleIndex >= _grid.Rows.Count || absolute >= _edits.Count)
            return false;
        var row = _grid.Rows[visibleIndex];
        if (!TryParseQty(row.Cells["Resellable"].Value, out var resellable)
            || !TryParseQty(row.Cells["WriteOff"].Value, out var writeOff))
            return false;
        _edits[absolute].Resellable = resellable;
        _edits[absolute].WriteOff = writeOff;
        _edits[absolute].ReasonDisplay = Convert.ToString(row.Cells["Reason"].Value);
        return true;
    }

    private List<SaleReturnQuantityRequest> BuildRequests()
    {
        var requests = new List<SaleReturnQuantityRequest>();
        foreach (var edit in _edits)
        {
            if (edit.Resellable == 0 && edit.WriteOff == 0)
                continue;
            requests.Add(new SaleReturnQuantityRequest
            {
                SaleItemId = edit.Line.SaleItemId,
                ResellableQuantity = edit.Resellable,
                WriteOffQuantity = edit.WriteOff,
                WriteOffReason = edit.WriteOff > 0 ? ReasonCode(edit.ReasonDisplay) : null
            });
        }

        return requests;
    }

    private SaleReturnInvoiceState InvoiceState()
    {
        var sale = _workspace!.Sale;
        return new SaleReturnInvoiceState
        {
            NetTotalMinor = sale.NetTotalMinor,
            PaidAmountMinor = sale.PaidAmountMinor,
            PreviouslyCancelledDebtMinor = _workspace.PreviouslyCancelledDebtMinor,
            PreviouslyRefundedMinor = _workspace.PreviouslyRefundedMinor,
            Lines = _workspace.Lines.Select(line => new SaleReturnLineState
            {
                SaleItemId = line.SaleItemId,
                SoldQuantity = line.SoldQuantity,
                LineTotalMinor = line.LineTotalMinor,
                UnitCostMinor = line.UnitCostMinor,
                PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
                PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor,
                BatchExpired = line.BatchExpired
            }).ToList()
        };
    }

    private string BuildSummary(SaleReturnCalculation calculation)
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var resellable = _edits.Sum(edit => edit.Resellable);
        var writeOff = _edits.Sum(edit => edit.WriteOff);
        var refund = calculation.RefundMinor > 0
            ? $"المبلغ المرتجع: {Money.Format(calculation.RefundMinor, cur)} · طريقة الرد: {SalePaymentRules.DescribePaymentMethod(calculation.RefundMethod ?? "")}"
            : $"المبلغ المرتجع: {Money.Format(0, cur)}";
        return
            $"فاتورة {_workspace!.Sale.InvoiceNumber}\n" +
            $"إجمالي الكمية: {resellable + writeOff} حبة\n" +
            $"قابلة للبيع: {resellable} حبة\n" +
            $"غير قابلة للبيع: {writeOff} حبة\n" +
            $"قيمة البضاعة: {Money.Format(calculation.MerchandiseValueMinor, cur)}\n" +
            $"إلغاء الدين: {Money.Format(calculation.DebtReliefMinor, cur)}\n" +
            refund + "\n" +
            "يُلغى الدين أولاً، ويُرد فقط المبلغ المتبقي.";
    }

    private ReturnReceiptDocument BuildReceipt(SaleReturnRecord saved)
    {
        var sale = _workspace!.Sale;
        return ReturnReceiptDocument.From(
            saved,
            sale.InvoiceNumber,
            sale.CustomerName,
            _services.CurrentUser?.FullName,
            sale.CustomerCode,
            _services.CurrentUser?.Code);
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

    private static bool TryParseQty(object? value, out int quantity)
    {
        var text = Convert.ToString(value);
        if (string.IsNullOrWhiteSpace(text))
        {
            quantity = 0;
            return true;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out quantity)
            || int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out quantity);
    }

    private static string SoldLabel(SaleReturnLineOption line)
    {
        var factor = line.PackagingFactor < 1 ? 1 : line.PackagingFactor;
        var unit = string.IsNullOrWhiteSpace(line.PackagingUnitNameAr) ? "حبة" : line.PackagingUnitNameAr!;
        if (line.PackagingQty is int pack && factor > 1)
            return $"{pack} {unit} ({line.SoldQuantity} حبة)";
        return $"{line.SoldQuantity} حبة";
    }

    private void LayoutFooter()
    {
        SizeButton(_btnClose, 120);
        SizeButton(_btnPost, 170);
        _btnClose.Top = _btnPost.Top = _footer.Padding.Top;
        _btnPost.Left = _footer.ClientSize.Width - _footer.Padding.Right - _btnPost.Width;
        _btnClose.Left = _btnPost.Left - FooterButtonGap - _btnClose.Width;
    }

    private static void SizeButton(KryptonButton button, int minWidth)
    {
        var font = button.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        // Krypton renders Cairo wider than TextRenderer measures.
        var size = new Size(Math.Max(minWidth, TextRenderer.MeasureText(button.Text, font).Width + 72), FooterButtonHeight);
        button.MinimumSize = button.MaximumSize = Size.Empty;
        button.Size = size;
        button.MinimumSize = button.MaximumSize = size;
    }

    private static void StyleFooterButton(KryptonButton b, Color fill, Color text, Color line, Color hover)
    {
        var font = AppTheme.FontBold(10.5f);
        void Paint(PaletteBack back, PaletteBorder border, Color backColor, Color borderColor)
        {
            back.Color1 = back.Color2 = backColor;
            back.ColorStyle = PaletteColorStyle.Solid;
            border.Color1 = border.Color2 = borderColor;
            border.Width = 1;
            border.Rounding = 8;
            border.Draw = InheritBool.True;
            border.DrawBorders = PaletteDrawBorders.All;
        }
        var hoverLine = fill == Color.White ? line : hover;
        Paint(b.StateCommon.Back, b.StateCommon.Border, fill, line);
        Paint(b.StateNormal.Back, b.StateNormal.Border, fill, line);
        Paint(b.OverrideDefault.Back, b.OverrideDefault.Border, fill, line);
        Paint(b.OverrideFocus.Back, b.OverrideFocus.Border, fill, line);
        Paint(b.StateTracking.Back, b.StateTracking.Border, hover, hoverLine);
        Paint(b.StatePressed.Back, b.StatePressed.Border, hover, hoverLine);
        Paint(b.StateDisabled.Back, b.StateDisabled.Border, Color.FromArgb(243, 244, 246), Color.FromArgb(209, 213, 219));
        foreach (var content in new[] { b.StateCommon.Content, b.StateNormal.Content, b.StateTracking.Content, b.StatePressed.Content, b.OverrideDefault.Content, b.OverrideFocus.Content })
        {
            content.ShortText.Font = font;
            content.ShortText.Color1 = content.ShortText.Color2 = text;
        }
        b.StateDisabled.Content.ShortText.Font = font;
        b.StateDisabled.Content.ShortText.Color1 = b.StateDisabled.Content.ShortText.Color2 = Color.FromArgb(107, 114, 128);
    }

    /// <summary>One header total: muted caption over a bold amount, both with an RTL base direction.</summary>
    private sealed class SummaryChip : Panel
    {
        private readonly Label _caption;
        private readonly Label _value;

        public SummaryChip(string caption)
        {
            BackColor = Color.FromArgb(248, 250, 252);
            Padding = new Padding(12, 5, 12, 5);
            _caption = RtlLabel(AppTheme.FontRegular(9.5f), AppTheme.TextMuted);
            _caption.BackColor = BackColor;
            _caption.Dock = DockStyle.Top;
            _caption.Text = caption;
            _caption.Height = TextRenderer.MeasureText(caption, _caption.Font).Height + 4;
            _value = RtlLabel(AppTheme.FontBold(11.5f), AppTheme.TextPrimary);
            _value.BackColor = BackColor;
            _value.Dock = DockStyle.Fill;
            _value.AutoEllipsis = false;
            Controls.Add(_value);
            Controls.Add(_caption);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Value
        {
            get => _value.Text;
            set => _value.Text = value;
        }

        public int PreferredHeight =>
            Padding.Vertical + _caption.Height + TextRenderer.MeasureText("0.00 ر.ي", _value.Font).Height + 6;

        public bool FullyVisible
        {
            get
            {
                var captionSize = TextRenderer.MeasureText(_caption.Text, _caption.Font);
                var valueSize = TextRenderer.MeasureText(_value.Text, _value.Font);
                return captionSize.Width <= _caption.Width && captionSize.Height <= _caption.Height
                    && valueSize.Width <= _value.Width && valueSize.Height <= _value.Height;
            }
        }

        public void RestoreRtl()
        {
            foreach (var label in new[] { _caption, _value })
            {
                label.RightToLeft = RightToLeft.Yes;
                label.TextAlign = ContentAlignment.MiddleLeft;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            using var accent = new SolidBrush(AppTheme.Primary);
            e.Graphics.FillRectangle(accent, Width - 4, 0, 4, Height);
        }
    }

    // Each column gets at least its header (or widest sample) width; the grid scrolls horizontally when they no longer fit.
    // The editable quantity columns follow «المتبقي» so they stay in view; prices move to the far end.
    private void FitColumns()
    {
        string[] order = ["Name", "Batch", "Expiry", "Sold", "Previous", "Remaining", "Resellable", "WriteOff", "Reason", "Unit", "Value"];
        for (var i = 0; i < order.Length; i++)
            _grid.Columns[order[i]]!.DisplayIndex = i;

        _grid.ScrollBars = AppTheme.GridScrollBars(_grid);
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        var headerFont = _grid.ColumnHeadersDefaultCellStyle.Font ?? _grid.StateCommon.HeaderColumn.Content.Font ?? AppTheme.FontBold(10.5f);
        var cellFont = _grid.DefaultCellStyle.Font ?? _grid.StateCommon.DataCell.Content.Font ?? AppTheme.FontRegular(10.5f);
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            var width = TextRenderer.MeasureText(column.HeaderText, headerFont, Size.Empty, flags).Width;
            foreach (DataGridViewRow row in _grid.Rows.Cast<DataGridViewRow>().Take(40))
                width = Math.Max(width, TextRenderer.MeasureText(Convert.ToString(row.Cells[column.Index].FormattedValue) ?? "", cellFont, Size.Empty, flags).Width);
            width += column is DataGridViewComboBoxColumn ? 56 : 32;
            column.MinimumWidth = Math.Min(width, 320);
            column.FillWeight = column.MinimumWidth;
        }
    }

    private void AddColumn(string name, string header, float weight, bool readOnly)
    {
        var index = _grid.Columns.Add(name, header);
        var column = _grid.Columns[index];
        column.FillWeight = weight;
        column.ReadOnly = readOnly;
        column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private sealed class LineEdit
    {
        public SaleReturnLineOption Line { get; init; } = new();
        public int Resellable;
        public int WriteOff;
        public string? ReasonDisplay;
    }
}
