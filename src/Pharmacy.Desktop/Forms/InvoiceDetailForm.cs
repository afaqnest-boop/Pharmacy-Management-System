using System.Diagnostics.CodeAnalysis;
using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class InvoiceDetailForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _saleId;
    private readonly SelectableText _lblHeader;
    private readonly SelectableText _lblNotice;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonButton _btnPrint = new KryptonButton { Text = "إعادة طباعة" }.AsPrint();
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private readonly KryptonButton _btnReturn = new() { Text = SaleReturnRoutes.InvoiceReturnTitle, Visible = false };
    private bool _returnAvailable;
    private readonly KryptonDataGridView _returnsGrid;
    private readonly Panel _returnsHost;
    private readonly Panel _footer;
    private readonly FlowLayoutPanel _actions;
    private readonly Bitmap _returnIcon;
    private readonly Label _returnsCaption;
    private CapturedGridPager _linesPager = null!;
    private CapturedGridPager _returnsPager = null!;
    private readonly Control _host;
    private readonly Panel _gridHost;
    private readonly Label _copyNote;
    private readonly Panel _numberRow;
    private readonly Label _lblNumberCaption;
    private readonly Label _lblNumber;
    private readonly CopyIconButton _btnCopy = new();
    private readonly System.Windows.Forms.Timer _copyTimer = new() { Interval = 2000 };
    private Sale? _sale;
    private List<SaleReturnRecord> _returns = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Changed { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool VoidActionAvailable => false;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ReturnActionVisible => _returnAvailable;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<SaleReturnForm, DialogResult>? ReturnFormHandlerForTests { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string CopyNoticeText => _copyNote.Text.TrimStart('\u200F');
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HeaderText => PopupStyle.Plain(_lblHeader.Text);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StatusNoticeText => _lblNotice.Visible ? _lblNotice.Text.TrimStart('\u200F') : "";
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
        Size = new Size(Math.Min(1000, (Screen.PrimaryScreen?.WorkingArea.Width ?? 1000) - 20), Math.Min(760, Math.Max(620, Screen.PrimaryScreen?.WorkingArea.Height - 60 ?? 760)));
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        // Read-only text boxes (not labels) so invoice number, date, customer and amounts can be selected and copied.
        _lblHeader = new SelectableText(AppTheme.FontRegular(10.5f), AppTheme.TextPrimary, new Padding(16, 8, 16, 4))
        {
            Dock = DockStyle.Top,
            Height = 96
        };
        _lblNotice = new SelectableText(AppTheme.FontRegular(10f), AppTheme.PrimaryDark, new Padding(16, 0, 16, 8))
        {
            Dock = DockStyle.Top,
            Height = 0,
            Visible = false
        };

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        ApplyGridRtlAlignment(_grid);
        // Cell selection with drag + Ctrl+C copies names, quantities and prices. The grid stays read-only.
        _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _grid.MultiSelect = true;
        _grid.ReadOnly = true;
        _grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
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
            // Button row + top/bottom padding, so the full height of every button (bottom edge included) fits inside.
            Height = FooterPadding.Vertical + FooterButtonHeight,
            BackColor = Color.White,
            // Generous right/bottom room keeps the buttons clear of the window's resize grip.
            Padding = FooterPadding,
            RightToLeft = RightToLeft.No
        };
        // One style per role: the invoice return is the solid teal action, print black on white like every print button, close quiet gray.
        StyleFooterButton(_btnReturn, FooterButtonKind.Action);
        StyleFooterButton(_btnPrint, FooterButtonKind.Neutral);
        StyleFooterButton(_btnClose, FooterButtonKind.Quiet);
        _returnIcon = DrawReturnIcon(Color.White);
        _btnReturn.Values.Image = _returnIcon;
        _btnPrint.Click += (_, _) => Reprint();
        _btnClose.Click += (_, _) => Close();
        CancelButton = _btnClose;
        _btnReturn.Click += (_, _) => OpenInvoiceReturn();
        // One right-anchored group read right to left: invoice return (when allowed), print, close.
        _actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0),
            Margin = new Padding(0)
        };
        _actions.Controls.AddRange([_btnReturn, _btnPrint, _btnClose]);
        // In a right-to-left flow the gap between two buttons is the left margin of the one on the right.
        foreach (Control c in _actions.Controls)
            c.Margin = new Padding(ButtonGap, 0, 0, 0);
        _copyNote = new Label
        {
            AutoSize = true,
            MinimumSize = new Size(0, FooterButtonHeight),
            Margin = new Padding(16, 0, 0, 0),
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.PrimaryDark,
            BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            RightToLeft = RightToLeft.Yes
        };
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            _copyNote.Text = "";
        };
        _actions.Controls.Add(_copyNote);
        _footer.Controls.Add(_actions);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.BorderColor);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        _returnsGrid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_returnsGrid);
        ApplyGridRtlAlignment(_returnsGrid);
        _returnsGrid.Columns.Add("Number", "رقم المرتجع");
        _returnsGrid.Columns.Add("Date", "التاريخ");
        _returnsGrid.Columns.Add("Merchandise", "قيمة البضاعة");
        _returnsGrid.Columns.Add("Debt", "إلغاء الدين");
        _returnsGrid.Columns.Add("Refund", "المرتجع");
        _returnsGrid.Columns.Add("Account", "الحساب المالي");
        // Compact rows keep the section short; the number and date columns get measured widths so nothing is ellipsized.
        _returnsGrid.ColumnHeadersHeight = ReturnsHeaderHeight;
        _returnsGrid.RowTemplate.Height = ReturnsRowHeight;
        _returnsGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                OpenSelectedReturn();
        };

        // Same right edge as the grid, text inset like the grid's header cells, so the title sits over the first column.
        const int headerInset = 6;
        _returnsCaption = new Label
        {
            Dock = DockStyle.Top,
            Height = ReturnsCaptionHeight,
            Text = "المرتجعات المسجلة",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.White,
            RightToLeft = RightToLeft.Yes,
            Padding = new Padding(headerInset, 0, headerInset, 0)
        };
        var returnsCaption = _returnsCaption;
        _returnsHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 0,
            Visible = false,
            BackColor = Color.White,
            Padding = new Padding(12, 0, 12, 8)
        };
        _returnsHost.Controls.Add(_returnsGrid);
        _returnsPager = CapturedGridPager.Attach(_returnsHost, _returnsGrid, hideWhenSinglePage: true);
        PopupStyle.PrepareGrid(_returnsGrid, openOnDoubleClick: false);
        _returnsHost.Controls.Add(returnsCaption);

        var host = AppTheme.ClientHost(this);
        _host = host;
        _gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        _gridHost.Controls.Add(_grid);
        _linesPager = CapturedGridPager.Attach(_gridHost, _grid, hideWhenSinglePage: true);
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: true);
        host.Controls.Add(_gridHost);
        host.Controls.Add(_returnsHost);
        host.Controls.Add(_footer);
        host.Controls.Add(_lblNotice);
        host.Controls.Add(_lblHeader);

        // Invoice number with a copy icon right beside it (the header text below keeps the full details).
        _lblNumberCaption = new Label
        {
            AutoSize = true,
            Text = "رقم الفاتورة",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Padding = new Padding(0)
        };
        _lblNumber = new Label
        {
            AutoSize = true,
            Font = AppTheme.FontBold(11f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        _btnCopy.Click += (_, _) => CopyInvoiceNumber();
        _numberRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = Color.White,
            Padding = new Padding(22, 0, 22, 0),
            RightToLeft = RightToLeft.No
        };
        _numberRow.Controls.Add(_lblNumberCaption);
        _numberRow.Controls.Add(_lblNumber);
        _numberRow.Controls.Add(_btnCopy);
        _numberRow.Layout += (_, _) => LayoutNumberRow();
        _lblNumber.TextChanged += (_, _) => LayoutNumberRow();
        host.Controls.Add(_numberRow);
        GridPageScrollHost.Wrap(host, [_footer], _grid, _returnsGrid);
        host.Resize += (_, _) => FitWrappedLabels();

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            LayoutFooter();
            LayoutNumberRow();
            FitWrappedLabels();
            EnsureRoom(recenter: true);
            _grid.ClearSelection();
            // Theme button widths settle after handle creation; lay the footer out once more with the final sizes.
            BeginInvoke(LayoutFooter);
        };
        Load += (_, _) => Reload();
        Reload();
    }

    /// <summary>Call before showing the window: it points at the line of one medicine.</summary>
    public void HighlightLine(string medicineId) => Shown += (_, _) =>
        AttentionFlash.Row(_grid, _linesPager, _sale?.Items.ToList().FindIndex(i => i.MedicineId == medicineId) ?? -1);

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
            _lblNumber.Text = "";
            _btnCopy.Visible = false;
            _returnAvailable = false;
            _btnReturn.Visible = false;
            _linesPager.Capture(resetPage: true);
            ShowReturns([]);
            return;
        }

        _lblNumber.Text = _sale.InvoiceNumber;
        _btnCopy.Visible = true;
        var cur = _services.CurrentSettings.CurrencySymbol;
        var voidBlock = _sale.Status == SaleStatuses.Voided
            ? $"\nملغاة بواسطة {(_sale.VoidedByFullName ?? "—")} في {FormatWhen(_sale.VoidedAtUtc)}\nالسبب: {_sale.VoidReason ?? "—"}"
            : "";
        var customerLabel = string.IsNullOrWhiteSpace(_sale.CustomerName)
            ? "عميل نقدي"
            : HumanIdRules.FormatNameWithCode(_sale.CustomerName, _sale.CustomerCode);
        var cashierLabel = string.IsNullOrWhiteSpace(_sale.CashierFullName)
            ? "—"
            : HumanIdRules.FormatNameWithCode(_sale.CashierFullName, _sale.CashierCode);
        _lblHeader.Text =
            "\u200F" + $"فاتورة {_sale.InvoiceNumber} · {SaleStatuses.Describe(_sale.Status)}\n" +
            $"{PopupStyle.Ltr(UtcClock.FormatLocalDateTime(_sale.SaleDateUtc))} · {customerLabel} · الصيدلي: {cashierLabel}\n" +
            $"الصافي: {Money.Format(_sale.NetTotalMinor, cur)} · المدفوع: {Money.Format(_sale.PaidAmountMinor, cur)} · المتبقي: {Money.Format(_sale.CollectibleRemainingMinor, cur)} · {SalePaymentRules.DescribePaymentStatus(_sale.PaymentStatus)}" +
            (_sale.DueDate is { } due && _sale.CollectibleRemainingMinor > 0 ? $" · موعد السداد: {PopupStyle.Ltr(due.Replace('-', '/'))}" : "") +
            PaymentDetailsSuffix(_sale) +
            voidBlock;

        _lblNotice.Text = "\u200F" + DescribeStatusNotice(_sale, _services.SalesCheckout.HasPostedReturn(_sale.Id));
        _lblNotice.Visible = true;
        FitWrappedLabels();

        foreach (var item in _sale.Items)
        {
            _grid.Rows.Add(
                item.MedicineArabicName,
                QtyLabel(item),
                Money.Format(item.UnitPriceMinor, cur),
                Money.Format(item.LineTotalMinor, cur));
        }
        _grid.ClearSelection();
        _linesPager.Capture(resetPage: true);

        _btnPrint.Enabled = true;
        _returnAvailable = SaleVoidPrompt.CanReverse(_services)
            && SaleReturnRoutes.UsesInvoiceReturn(_sale.Status, _sale.NetTotalMinor, _sale.PaidAmountMinor)
            && workspace.Lines.Any(line => line.RemainingQuantity > 0);
        _btnReturn.Visible = _returnAvailable;
        ShowReturns(workspace.Returns);
        LayoutFooter();
        if (IsHandleCreated)
            EnsureRoom(recenter: false);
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
                "\u202A" + UtcClock.FormatLocalDateTime(item.ReturnDateUtc) + "\u202C",
                Money.Format(item.MerchandiseValueMinor, cur),
                Money.Format(item.DebtCancelledMinor, cur),
                Money.Format(item.RefundMinor, cur),
                item.RefundMinor > 0
                    ? FinancialAccountDisplay.AccountColumn(item.FinancialAccountId, item.FinancialAccountNameAr, item.FinancialAccountIsActive)
                    : "—");
            _returnsGrid.Rows[index].Tag = item.Id;
        }

        var show = _returns.Count > 0;
        if (show)
            FitReturnColumns();
        _returnsPager.Capture(resetPage: true);
        _returnsHost.Visible = show;
        // Caption + header + every return on the current page (up to ten); the dialog body scrolls when that is too tall.
        _returnsHost.Height = show
            ? ReturnsCaptionHeight + _returnsHost.Padding.Vertical + 4
              + AppTheme.GridHeightForRows(_returnsGrid, _returnsGrid.Rows.GetRowCount(DataGridViewElementStates.Visible), _returnsPager.BarHeight)
            : 0;
    }

    private const int ReturnsCaptionHeight = 36;
    private const int ReturnsHeaderHeight = 48;
    private const int ReturnsRowHeight = 46;

    private void FitReturnColumns()
    {
        PopupStyle.FitColumns(_returnsGrid, "Account");
    }

    /// <summary>
    /// Grows the dialog, up to the screen's working area, until the items grid shows every row of its page
    /// with the warning and returns visible. Anything taller scrolls in the dialog body.
    /// </summary>
    private void EnsureRoom(bool recenter)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            FitWrappedLabels();
            var itemsMin = AppTheme.GridHeightForContent(_grid) + _linesPager.BarHeight + _gridHost.Padding.Vertical;
            var required = _lblHeader.Height + _numberRow.Height
                + (_lblNotice.Visible ? _lblNotice.Height : 0)
                + itemsMin
                + (_returnsHost.Visible ? _returnsHost.Height : 0)
                + _footer.Height;
            var shortBy = required - _host.ClientSize.Height;
            if (shortBy <= 0)
                break;

            var limit = Screen.FromControl(this).WorkingArea.Height - 20;
            var wanted = Math.Min(limit, Height + shortBy);
            MinimumSize = new Size(MinimumSize.Width, Math.Max(MinimumSize.Height, wanted));
            if (Height >= wanted)
                break;
            Height = wanted;
            if (recenter)
            {
                if (Owner is not null)
                    CenterToParent();
                else
                    CenterToScreen();
            }
        }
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
            recorder?.FullName,
            _sale?.CustomerCode,
            recorder?.Code);
        using var dialog = new SaleReturnDetailForm(
            record,
            _services.CurrentSettings.CurrencySymbol,
            receipt,
            _services.CurrentSettings);
        AppTheme.PolishText(dialog);
        dialog.ShowDialog(this);
    }

    /// <summary>Opens «مرتجع الفاتورة» for a partially paid invoice and reloads the details after a posted return.</summary>
    public void OpenInvoiceReturn()
    {
        if (_sale is null || !_returnAvailable)
            return;
        using var form = new SaleReturnForm(_services, _sale.Id);
        AppTheme.PolishText(form);
        var result = ReturnFormHandlerForTests?.Invoke(form) ?? form.ShowDialog(this);
        if (result != DialogResult.OK || form.PostedReturnNumber is null)
            return;
        Changed = true;
        Reload();
        LayoutFooter();
    }

    private void Reprint()
    {
        if (_sale is null) return;
        var fresh = _services.SalesCheckout.GetById(_sale.Id) ?? _sale;
        var printed = ReceiptPrinter.Preview(fresh, _services.CurrentSettings, owner: this);
        _services.LogReprint(fresh.InvoiceNumber, printed);
    }

    private static string PaymentDetailsSuffix(Sale sale)
    {
        var line = FinancialAccountDisplay.PaymentDetailsLine(
            sale.PaymentMethod, sale.FinancialAccountId, sale.FinancialAccountNameAr, sale.FinancialAccountIsActive, sale.PaidAmountMinor);
        if (!string.IsNullOrWhiteSpace(sale.ForeignPaidText))
            line += $" · استُلم بعملة أجنبية: {sale.ForeignPaidText}";
        return string.IsNullOrWhiteSpace(line) ? "" : "\n" + line;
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

    internal static string DescribeStatusNotice(Sale sale, bool hasPostedReturn)
    {
        if (sale.Status == SaleStatuses.Voided)
            return "حالة الفاتورة: ملغاة. لا يمكن إجراء إلغاء أو مرتجع عليها.";

        var state = $"حالة الفاتورة: {SaleStatuses.Describe(sale.Status)} · {SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus)}.";
        if (SaleVoidRules.IsEligible(sale.Status, sale.PaidAmountMinor))
            return state + (hasPostedReturn
                ? " لا يمكن إلغاؤها لأن عليها مرتجعاً مسجلاً."
                : " يمكن للمدير إلغاؤها من شاشة «مرتجع سريع» بعد تحميلها برقمها.");
        if (sale.Status == SaleStatuses.Completed && sale.PaidAmountMinor >= sale.NetTotalMinor)
            return state + " المرتجع يتم من شاشة «مرتجع سريع».";
        if (SaleReturnRoutes.UsesInvoiceReturn(sale.Status, sale.NetTotalMinor, sale.PaidAmountMinor))
            return state + $" لا يمكن إلغاء فاتورة مدفوعة جزئياً. يمكن للمدير إرجاع أصنافها من زر «{SaleReturnRoutes.InvoiceReturnTitle}»: يُخصم المرتجع أولاً من دينها المتبقي، ويُرد الفائض فقط بما لا يتجاوز ما دُفع.";
        return state + $" الإلغاء للفاتورة غير المدفوعة من شاشة «مرتجع سريع»، والمرتجع للفاتورة المدفوعة بالكامل من «مرتجع سريع»، وللمدفوعة جزئياً من «{SaleReturnRoutes.InvoiceReturnTitle}».";
    }

    private void FitWrappedLabels()
    {
        FitWrappedLabel(_lblHeader, 72);
        if (_lblNotice.Visible)
            FitWrappedLabel(_lblNotice, 28);
    }

    private static void FitWrappedLabel(Control label, int minimumHeight)
    {
        var needed = WrappedTextHeight(label);
        var height = Math.Max(minimumHeight, needed);
        if (label.Height != height)
            label.Height = height;
    }

    private static bool WrappedTextFits(Control label) =>
        label.ClientSize.Height >= WrappedTextHeight(label) - label.Padding.Vertical;

    private static int WrappedTextHeight(Control label)
    {
        var available = label.Width > label.Padding.Horizontal
            ? label.Width
            : label.Parent?.ClientSize.Width ?? 760;
        available = Math.Max(80, available - label.Padding.Horizontal - 8);
        var measured = TextRenderer.MeasureText(
            label.Text,
            label.Font,
            new Size(available, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.Right | TextFormatFlags.TextBoxControl);
        return measured.Height + label.Padding.Vertical + 10;
    }

    // Caption, number and copy icon run right-to-left from the right edge, icon directly after the number.
    private void LayoutNumberRow()
    {
        var mid = _numberRow.ClientSize.Height / 2;
        var right = _numberRow.ClientSize.Width - _numberRow.Padding.Right;
        _lblNumberCaption.Location = new Point(right - _lblNumberCaption.Width, mid - _lblNumberCaption.Height / 2);
        right = _lblNumberCaption.Left - 12;
        _lblNumber.Location = new Point(right - _lblNumber.Width, mid - _lblNumber.Height / 2);
        right = _lblNumber.Left - 6;
        _btnCopy.Location = new Point(right - _btnCopy.Width, mid - _btnCopy.Height / 2);
    }

    private const int FooterButtonHeight = 40;
    private const int ButtonGap = 12;
    private static readonly Padding FooterPadding = new(16, 14, 32, 22);

    private enum FooterButtonKind { Action, Neutral, Quiet }

    // Theme teal: the darker shade keeps white text above 5:1; hover steps one shade deeper.
    private static readonly Color ActionFill = AppTheme.PrimaryDark;
    private static readonly Color ActionHover = Color.FromArgb(17, 94, 89);
    private static readonly Color QuietBorder = AppTheme.InputBorder;

    private void LayoutFooter()
    {
        // Text is measured with slack because Krypton draws Cairo wider than TextRenderer reports.
        int Width(KryptonButton b, int extra = 0) =>
            TextRenderer.MeasureText(b.Text, AppTheme.FontBold(10.5f)).Width + 72 + extra;
        var shared = Math.Max(132, Math.Max(Width(_btnPrint), Width(_btnClose)));
        SizeButton(_btnPrint, shared);
        SizeButton(_btnClose, shared);
        SizeButton(_btnReturn, Math.Max(shared, Width(_btnReturn, extra: 28)));
        _actions.PerformLayout(_actions, "Bounds");
    }

    private static void SizeButton(KryptonButton btn, int width)
    {
        var size = new Size(width, FooterButtonHeight);
        btn.MinimumSize = size;
        btn.MaximumSize = size;
        btn.Size = size;
    }

    private static void StyleFooterButton(KryptonButton btn, FooterButtonKind kind)
    {
        var (fill, hover, pressed, border, text) = kind switch
        {
            FooterButtonKind.Action => (ActionFill, ActionHover, ActionHover, ActionFill, Color.White),
            FooterButtonKind.Neutral => (Color.White, AppTheme.PrimaryLight, Color.FromArgb(167, 243, 208), AppTheme.Primary, AppTheme.PrimaryDark),
            _ => (Color.White, Color.FromArgb(248, 250, 252), Color.FromArgb(241, 245, 249), QuietBorder, AppTheme.TextPrimary)
        };

        btn.Cursor = Cursors.Hand;
        btn.RightToLeft = RightToLeft.No;
        btn.StateCommon.Content.ShortText.Font = AppTheme.FontBold(10.5f);
        Paint(btn.StateCommon.Back, btn.StateCommon.Border, btn.StateCommon.Content, fill, border, text);
        Paint(btn.StateNormal.Back, btn.StateNormal.Border, btn.StateNormal.Content, fill, border, text);
        Paint(btn.StateTracking.Back, btn.StateTracking.Border, btn.StateTracking.Content, hover, kind == FooterButtonKind.Neutral ? AppTheme.PrimaryDark : border, kind == FooterButtonKind.Action ? Color.White : text);
        Paint(btn.StatePressed.Back, btn.StatePressed.Border, btn.StatePressed.Content, pressed, border, kind == FooterButtonKind.Action ? Color.White : text);
        Paint(btn.OverrideDefault.Back, btn.OverrideDefault.Border, btn.OverrideDefault.Content, fill, border, text);
        Paint(btn.OverrideFocus.Back, btn.OverrideFocus.Border, btn.OverrideFocus.Content, fill, border, text);
        Paint(btn.StateDisabled.Back, btn.StateDisabled.Border, btn.StateDisabled.Content,
            Color.FromArgb(243, 244, 246), Color.FromArgb(209, 213, 219), Color.FromArgb(107, 114, 128));

        static void Paint(PaletteBack back, PaletteBorder edge, PaletteContent content, Color backColor, Color edgeColor, Color textColor)
        {
            back.Color1 = backColor;
            back.Color2 = backColor;
            back.ColorStyle = PaletteColorStyle.Solid;
            edge.Color1 = edgeColor;
            edge.Color2 = edgeColor;
            edge.ColorStyle = PaletteColorStyle.Solid;
            edge.Width = 1;
            edge.Rounding = 8;
            edge.Draw = InheritBool.True;
            edge.DrawBorders = PaletteDrawBorders.All;
            content.ShortText.Color1 = textColor;
            content.ShortText.Color2 = textColor;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.Padding = new Padding(12, 2, 12, 2);
        }
    }

    /// <summary>A small "return" arrow (curved, pointing back), drawn so the action button reads without relying on a font glyph.</summary>
    private static Bitmap DrawReturnIcon(Color color)
    {
        var bmp = new Bitmap(18, 18);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 2f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
        g.DrawLines(pen, [new Point(7, 2), new Point(3, 6), new Point(7, 10)]);
        g.DrawLine(pen, 3, 6, 11, 6);
        g.DrawArc(pen, 7, 6, 8, 8, -90, 180);
        g.DrawLine(pen, 11, 14, 6, 14);
        return bmp;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<Rectangle> FooterButtonBounds =>
        [.. new[] { _btnReturn, _btnPrint, _btnClose }.Where(b => b != _btnReturn || _returnAvailable).Select(b => _footer.RectangleToClient(b.RectangleToScreen(b.ClientRectangle)))];

    /// <summary>Vertical extent of the footer's content box (inside its padding), in footer coordinates.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public (int Top, int Bottom) FooterContentRange => (_footer.Padding.Top, _footer.ClientSize.Height - _footer.Padding.Bottom);

    /// <summary>Fill colours by role; Return is null while that button is hidden.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public (Color? Return, Color Print, Color Close) FooterButtonFills =>
        (_returnAvailable ? _btnReturn.StateCommon.Back.Color1 : null, _btnPrint.StateCommon.Back.Color1, _btnClose.StateCommon.Back.Color1);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int FooterWidth => _footer.ClientSize.Width - _footer.Padding.Right;

    /// <summary>Space between the buttons and the dialog's right and bottom client edges.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public (int Right, int Bottom) FooterButtonClearance
    {
        get
        {
            var all = new[] { _btnReturn, _btnPrint, _btnClose }
                .Where(b => b != _btnReturn || _returnAvailable)
                .Select(b => RectangleToClient(b.RectangleToScreen(b.ClientRectangle)))
                .ToList();
            return (ClientSize.Width - all.Max(r => r.Right), ClientSize.Height - all.Max(r => r.Bottom));
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ReturnsCaptionRight => _returnsCaption.Right;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ReturnsGridRight => _returnsGrid.Right;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+C copies the invoice number unless the user has selected text or item cells to copy.
        if (keyData == (Keys.Control | Keys.C) && !FocusedTextIsSelected() && CopyInvoiceNumber())
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public bool CopyInvoiceNumber()
    {
        if (_sale is null || string.IsNullOrWhiteSpace(_sale.InvoiceNumber))
            return false;
        Clipboard.SetText(_sale.InvoiceNumber);
        _copyTimer.Stop();
        _copyNote.Text = "\u200Fتم نسخ رقم الفاتورة";
        _copyTimer.Start();
        return true;
    }

    private bool FocusedTextIsSelected()
    {
        Control focused = this;
        while (focused.Controls.Cast<Control>().FirstOrDefault(c => c.ContainsFocus) is { } next)
            focused = next;
        if (focused is TextBoxBase box)
            return box.SelectionLength > 0;
        return focused == _grid && _grid.SelectedCells.Count > 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _copyTimer.Dispose();
            _returnIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Borderless read-only multi-line text that looks like a label but supports mouse selection and Ctrl+C.</summary>
    private sealed class SelectableText : Panel
    {
        private readonly TextBox _box;

        public SelectableText(Font font, Color color, Padding padding)
        {
            Font = font;
            BackColor = Color.White;
            Padding = padding;
            RightToLeft = RightToLeft.No;
            _box = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                BorderStyle = BorderStyle.None,
                ScrollBars = ScrollBars.None,
                BackColor = Color.White,
                ForeColor = color,
                Font = font,
                RightToLeft = RightToLeft.Yes,
                // Mirrored by RightToLeft: Left is the right edge, where Arabic lines start.
                TextAlign = HorizontalAlignment.Left,
                TabStop = false,
                ShortcutsEnabled = true
            };
            Controls.Add(_box);
        }

        [AllowNull]
        public override string Text
        {
            get => _box.Text;
            set
            {
                _box.Text = (value ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
                _box.Select(0, 0);
            }
        }
    }

    private static void ApplyGridRtlAlignment(KryptonDataGridView grid)
    {
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(240, 253, 250);
        grid.DefaultCellStyle.SelectionForeColor = AppTheme.TextPrimary;
    }
}
