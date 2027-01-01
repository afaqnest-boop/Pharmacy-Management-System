using System.ComponentModel;
using Pharmacy.Core.Security;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class PurchaseDetailForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly string _purchaseId;
    private readonly Label _lblHeader;
    private readonly KryptonDataGridView _gridLines;
    private readonly KryptonDataGridView _gridReturns;
    private readonly KryptonButton _btnReturn = new() { Text = "إرجاع للمورد" };
    private readonly KryptonButton _btnCorrect = new() { Text = "تصحيح الفاتورة" };
    private readonly KryptonButton _btnCancelInvoice = new() { Text = "إلغاء الفاتورة" };
    private readonly bool _allowCorrection;
    private readonly KryptonButton _btnPrint = new KryptonButton { Text = "طباعة سند المرتجع" }.AsPrint();
    private readonly KryptonButton _btnPrintInvoice = new KryptonButton { Text = "طباعة الفاتورة" }.AsPrint();
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private readonly PharmacyTabHost _tabs = new() { Dock = DockStyle.Fill };
    private PurchaseReturnWorkspace? _workspace;
    private CapturedGridPager _linesPager = null!;
    private CapturedGridPager _returnsPager = null!;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanReturn => IsAuthorized && _workspace is { Purchase.IsCancelled: false };
    /// <summary>The user chose to correct the invoice; the screen that opened this form shows the editable copy.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CorrectionRequested { get; private set; }
    private bool HasReturnable => _workspace?.Lines.Any(l => l.ReturnableQuantity > 0) == true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanCorrect => _allowCorrection && CanReturn
        && OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.PurchaseReceive);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPrint => SelectedReturn() is not null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HeaderText => PopupStyle.Plain(_lblHeader.Text);

    public PurchaseDetailForm(AppServices services, string purchaseId, bool allowCorrection = false)
    {
        _allowCorrection = allowCorrection;
        _services = services;
        _purchaseId = purchaseId;
        Text = "تفاصيل فاتورة المشتريات";
        Size = PopupStyle.FormSize(1080, 740);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 8),
            TextAlign = ContentAlignment.TopRight,
            RightToLeft = RightToLeft.No
        };
        PopupStyle.AutoHeight(_lblHeader);

        _gridLines = CreateGrid();
        _gridLines.Columns.Add("Medicine", "الصنف");
        _gridLines.Columns.Add("Batch", "التشغيلة");
        _gridLines.Columns.Add("Expiry", "الصلاحية");
        _gridLines.Columns.Add("Qty", "الكمية");
        _gridLines.Columns.Add("Free", "المجاني");
        _gridLines.Columns.Add("Received", "إجمالي المستلم");
        _gridLines.Columns.Add("Returned", "المرتجع");
        _gridLines.Columns.Add("Returnable", "القابل للإرجاع");
        _gridLines.Columns.Add("Price", "سعر شراء الوحدة");
        _gridLines.Columns.Add("Cost", "تكلفة الوحدة");

        _gridReturns = CreateGrid();
        _gridReturns.Columns.Add("Number", "رقم المرتجع");
        _gridReturns.Columns.Add("Date", "التاريخ");
        _gridReturns.Columns.Add("Value", "قيمة البضاعة");
        _gridReturns.Columns.Add("Debt", "إلغاء الدين");
        _gridReturns.Columns.Add("Refund", "المبلغ المرتجع");
        _gridReturns.Columns.Add("Account", "الحساب المالي");
        _gridReturns.Columns.Add("User", "سجّله");

        var linesHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        linesHost.Controls.Add(_gridLines);
        _linesPager = CapturedGridPager.Attach(linesHost, _gridLines, hideWhenSinglePage: true);
        var returnsHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        returnsHost.Controls.Add(_gridReturns);
        _returnsPager = CapturedGridPager.Attach(returnsHost, _gridReturns, hideWhenSinglePage: true);
        _tabs.AddPage("بنود الفاتورة", linesHost);
        _tabs.AddPage("المرتجعات", returnsHost);
        _tabs.UseDialogLayout();
        _tabs.PageSelected += (_, _) => ShowFooterButtons();
        PopupStyle.PrepareGrid(_gridLines, openOnDoubleClick: true);
        PopupStyle.PrepareGrid(_gridReturns, openOnDoubleClick: true);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Color.White, Padding = new Padding(12),
            // Placed by hand below; right to left, Krypton cuts the last letter of button text.
            RightToLeft = RightToLeft.No
        };
        AppTheme.StylePrimaryButton(_btnReturn, 10f);
        AppTheme.StyleSecondaryButton(_btnCorrect, 10f);
        AppTheme.StyleDangerButton(_btnCancelInvoice, 10f);
        AppTheme.StyleSecondaryButton(_btnPrint, 10f);
        AppTheme.StyleSecondaryButton(_btnPrintInvoice, 10f);
        AppTheme.StyleSecondaryButton(_btnClose, 10f);
        _btnReturn.Click += (_, _) => OpenReturn();
        _btnCorrect.Click += (_, _) =>
        {
            CorrectionRequested = CanCorrect;
            Close();
        };
        _btnCancelInvoice.Click += (_, _) => CancelInvoice();
        _btnPrint.Click += (_, _) => PrintSelected();
        _btnPrintInvoice.Click += (_, _) => PrintInvoice();
        _btnClose.Click += (_, _) => Close();
        CancelButton = _btnClose;
        footer.Controls.Add(_btnClose);
        footer.Controls.Add(_btnCancelInvoice);
        footer.Controls.Add(_btnPrint);
        footer.Controls.Add(_btnPrintInvoice);
        footer.Controls.Add(_btnCorrect);
        footer.Controls.Add(_btnReturn);
        // Posted: a height changed in the middle of the form's own layout would leave the footer off the bottom edge.
        footer.Resize += (_, _) =>
        {
            if (IsHandleCreated)
                BeginInvoke(() => LayoutFooter(footer));
        };

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_tabs);
        host.Controls.Add(footer);
        host.Controls.Add(_lblHeader);
        var bodyScroll = GridPageScrollHost.Wrap(host, [footer], _gridLines, _gridReturns);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            WidenForFooter(footer);
            WidenForTables();
            LayoutFooter(footer);
            bodyScroll.GrowFormToFit(this);
        };
        Reload();
    }

    /// <summary>Call before showing the window: it points at the number, supplier and amounts of the invoice.</summary>
    public void HighlightHeader() => Shown += (_, _) => AttentionFlash.Figure(_lblHeader);

    /// <summary>Call before showing the window: it points at the line of one batch.</summary>
    public void HighlightLine(string batchId) => Shown += (_, _) =>
        AttentionFlash.Row(_gridLines, _linesPager, _workspace?.Lines.ToList().FindIndex(l => l.BatchId == batchId) ?? -1);

    private void OpenReturn()
    {
        if (!CanReturn) return;
        using var dlg = new PurchaseReturnForm(_services, _purchaseId);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Reload();
    }

    private void CancelInvoice()
    {
        if (!CanReturn || _workspace is null) return;
        try
        {
            var money = _services.PurchaseReceiving.PreviewCancellationMoney(_purchaseId);
            var preview = money.Calculation;
            var number = _workspace.Purchase.InvoiceNumber;
            var cur = _services.CurrentSettings.CurrencySymbol;
            var own = _workspace.Purchase.CurrencyCode ?? cur;
            var account = _workspace.Purchase.PaymentMethod == PaymentMethods.SupplierCredit
                ? "الحساب الذي دُفع منه"
                : _workspace.Purchase.FinancialAccountNameAr ?? "الحساب الافتراضي";
            var toAccount = money.NativeRefundMinor - money.NativeCreditMinor;
            // What came from the credit goes back to it; only the rest is a choice.
            var asks = toAccount > 0 && money.AccountProblem is null;
            using var reason = asks
                ? new SaleVoidReasonForm(number, $"أين يذهب المبلغ المدفوع ({Money.Format(toAccount, own)})؟",
                    $"استلمته الآن ويعود إلى «{account}»", "يبقى رصيداً لي عند المورد")
                : new SaleVoidReasonForm(number);
            AppTheme.PolishText(reason);
            if (reason.ShowDialog(this) != DialogResult.OK)
                return;

            var keepAsCredit = toAccount > 0 && (!asks || reason.MoneyChoice == 1);
            var kept = keepAsCredit ? money.NativeRefundMinor : money.NativeCreditMinor;
            var effects = "تخرج كل كمياتها من المخزون."
                + (preview.DebtReliefMinor > 0 ? $"\nيُلغى من دين المورد: {Money.Format(preview.DebtReliefMinor, cur)}" : "")
                + (toAccount > 0 && !keepAsCredit ? $"\nيعود إلى «{account}»: {Money.Format(toAccount, own)}" : "")
                + (kept > 0 ? $"\nيبقى رصيداً لك عند المورد: {Money.Format(kept, own)}" : "")
                + (money.AccountProblem is { } problem && toAccount > 0 ? $"\nلا يمكن إعادته إلى الحساب: {problem}" : "");
            if (AppTheme.ShowRtlMessage(this, $"إلغاء الفاتورة {number}؟\n{effects}\nلا يمكن التراجع عن الإلغاء.", "تأكيد الإلغاء",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            _services.PurchaseReceiving.Cancel(_purchaseId, reason.Reason, _services.RequireUserId(), keepAsCredit);
            _services.SyncCoordinator.NotifyLocalChange();
            Reload();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الإلغاء", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void PrintInvoice()
    {
        if (_services.Purchases.GetById(_purchaseId) is not { } purchase)
            return;
        // The stored lines hold only the medicine's id.
        foreach (var item in purchase.Items)
            item.MedicineArabicName = _services.Medicines.GetById(item.MedicineId)?.ArabicName ?? "—";
        ReceiptPrinter.Preview(PrintDocuments.Purchase(purchase, _services.PrintContext), this);
    }

    private void PrintSelected()
    {
        var record = SelectedReturn();
        if (_workspace is null) return;
        if (record is null)
        {
            AppTheme.ShowRtlMessage(this, "حدد المرتجع الذي تريد طباعته من القائمة أولاً.", "طباعة سند المرتجع", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var document = PurchaseReturnReceiptDocument.From(
            record,
            _workspace.Purchase.InvoiceNumber,
            _workspace.Purchase.SupplierName,
            _workspace.Purchase.SupplierCode);
        ReceiptPrinter.PreviewPurchaseReturn(document, _services.CurrentSettings, owner: this);
    }

    private PurchaseReturnRecord? SelectedReturn()
    {
        if (_workspace is null) return null;
        // With a single return there is nothing to choose.
        if (_workspace.Returns.Count == 1) return _workspace.Returns[0];
        if (_gridReturns.SelectedRows.Count == 0) return null;
        var number = _gridReturns.SelectedRows[0].Cells["Number"].Value?.ToString();
        return _workspace.Returns.FirstOrDefault(item => item.ReturnNumber == number);
    }

    private void Reload()
    {
        _workspace = _services.SupplierAccounts.GetReturnWorkspace(_purchaseId);
        var cur = _services.CurrentSettings.CurrencySymbol;
        if (_workspace is null)
        {
            _lblHeader.Text = "فاتورة المشتريات غير موجودة.";
            _btnReturn.Enabled = false;
            _btnPrintInvoice.Enabled = false;
            _linesPager.Capture(resetPage: true);
            _returnsPager.Capture(resetPage: true);
            return;
        }

        var purchase = _workspace.Purchase;
        var supplierLabel = string.IsNullOrWhiteSpace(purchase.SupplierName)
            ? "—"
            : HumanIdRules.FormatNameWithCode(purchase.SupplierName, purchase.SupplierCode);
        var own = purchase.CurrencyCode ?? cur;
        _lblHeader.Text = PopupStyle.Rtl(
            $"فاتورة {purchase.InvoiceNumber}  ·  {supplierLabel}  ·  {UtcClock.FormatLocalDateTime(purchase.PurchaseDateUtc)}\n" +
            $"الصافي: {Money.Format(purchase.NativeTotalMinor, own)}  ·  المدفوع: {Money.Format(purchase.NativePaidMinor, own)}  ·  " +
            $"{PurchaseReceivingRules.DescribeStatus(purchase)}\n" +
            $"المتبقي القابل للتحصيل: {Money.Format(purchase.NativeRemainingMinor, own)}" +
            (purchase.IsForeign ? $"\nسعر الصرف: {ExchangeRules.RateText(purchase.ExchangeRate ?? 0)}  ·  قيمة الفاتورة: {Money.Format(purchase.TotalCostMinor, cur)}" : "") +
            (purchase.DueDate is { } due && purchase.NativeRemainingMinor > 0 ? $"  ·  موعد السداد: \u200E{due.Replace('-', '/')}\u200E" : "") +
            PaymentDetailsSuffix(purchase) +
            (CanReturn && !HasReturnable
                ? "\nلا يمكن إرجاعها أو تصحيحها أو إلغاؤها: كمياتها بيعت أو أُرجعت، أو تشغيلاتها مشتركة مع مخزون آخر."
                : ""));

        _gridLines.Rows.Clear();
        // An invoice without free goods or a discount looks as it always did.
        var costDiffers = _workspace.Purchase.DiscountMinor > 0;
        var hasFree = _workspace.Lines.Any(l => l.FreeQuantity > 0);
        foreach (var name in new[] { "Free", "Received", "Price" })
            _gridLines.Columns[name]!.Visible = hasFree;
        _gridLines.Columns["Price"]!.Visible = hasFree || costDiffers;
        _gridLines.Columns["Qty"]!.HeaderText = hasFree ? "الكمية المشتراة" : "الكمية";
        _gridLines.Columns["Cost"]!.HeaderText = hasFree || costDiffers ? "التكلفة الفعلية" : "تكلفة الوحدة";
        foreach (var line in _workspace.Lines)
        {
            _gridLines.Rows.Add(
                line.MedicineArabicName,
                line.BatchNumber ?? "—",
                line.ExpiryDate ?? "—",
                line.PurchasedQuantity.ToString(CultureInfo.InvariantCulture),
                line.FreeQuantity.ToString(CultureInfo.InvariantCulture),
                line.ReceivedQuantity.ToString(CultureInfo.InvariantCulture),
                line.PreviouslyReturnedFreeQuantity > 0
                    ? $"\u200F{line.PreviouslyReturnedQuantity} + {line.PreviouslyReturnedFreeQuantity} مجاني"
                    : line.PreviouslyReturnedQuantity.ToString(CultureInfo.InvariantCulture),
                line.ReturnableQuantity.ToString(CultureInfo.InvariantCulture),
                line.PurchasedQuantity == 0 ? "—" : Money.Format(line.LineTotalMinor / line.PurchasedQuantity, cur),
                Money.Format(line.UnitCostMinor, cur));
        }

        _gridReturns.Rows.Clear();
        foreach (var item in _workspace.Returns)
        {
            _gridReturns.Rows.Add(
                item.ReturnNumber,
                UtcClock.FormatLocalDateTime(item.ReturnDateUtc),
                Money.Format(item.MerchandiseValueMinor, cur),
                purchase.IsForeign ? Money.Format(item.ForeignDebtCancelledMinor, own) : Money.Format(item.DebtCancelledMinor, cur),
                item.RefundForeignMinor is { } refund ? Money.Format(refund, item.RefundCurrencyCode) : Money.Format(item.RefundMinor, cur),
                item.RefundMinor > 0
                    ? FinancialAccountDisplay.AccountColumn(item.FinancialAccountId, item.FinancialAccountNameAr, item.FinancialAccountIsActive)
                    : "—",
                string.IsNullOrWhiteSpace(item.RecordedByFullName)
                    ? "—"
                    : HumanIdRules.FormatNameWithCode(item.RecordedByFullName, item.RecordedByCode));
        }

        PopupStyle.FitColumns(_gridLines, "Medicine");
        PopupStyle.FitColumns(_gridReturns, "Account", "User");
        _linesPager.Capture(resetPage: true);
        _returnsPager.Capture(resetPage: true);
        _btnReturn.Enabled = CanReturn;
        if (IsHandleCreated)
            WidenForTables();
        ShowFooterButtons();
    }

    /// <summary>Each tab prints what it shows: the invoice beside its lines, a return voucher beside the returns.</summary>
    private void ShowFooterButtons()
    {
        var onReturns = _tabs.SelectedPage == 1;
        _btnReturn.Visible = CanReturn && HasReturnable;
        _btnCancelInvoice.Visible = CanReturn && HasReturnable;
        _btnCorrect.Visible = CanCorrect && HasReturnable;
        _btnPrint.Visible = onReturns && _workspace?.Returns.Count > 0;
        _btnPrintInvoice.Visible = !onReturns;
        if (IsHandleCreated && _btnReturn.Parent is Panel footer)
            LayoutFooter(footer);
    }

    private static string PaymentDetailsSuffix(Purchase purchase)
    {
        var line = FinancialAccountDisplay.PaymentDetailsLine(
            purchase.PaymentMethod, purchase.FinancialAccountId, purchase.FinancialAccountNameAr, purchase.FinancialAccountIsActive, purchase.PaidAmountMinor);
        return string.IsNullOrWhiteSpace(line) ? "" : "\n" + line;
    }

    /// <summary>Right to left, continuing on another row when the window is too narrow for all the buttons.</summary>
    private static void LayoutFooter(Panel footer)
    {
        var right = footer.ClientSize.Width - 16;
        var x = right;
        var top = 12;
        var bottom = top;
        foreach (Control control in footer.Controls.Cast<Control>().Where(c => c.Visible).Reverse().ToArray())
        {
            // A styled button may keep a larger minimum, so its real width is what counts.
            control.Size = new Size(Math.Max(120, TextRenderer.MeasureText(control.Text, AppTheme.FontBold(10f)).Width + 36), 40);
            if (x < right && x - control.Width < 16)
            {
                x = right;
                top = bottom + 8;
            }
            control.Location = new Point(x - control.Width, top);
            bottom = Math.Max(bottom, control.Bottom);
            x -= control.Width + 8;
        }
        footer.Height = bottom + 12;
    }

    /// <summary>Larger display scaling makes the buttons wider; the window follows them while the screen has room.</summary>
    private void WidenForFooter(Panel footer)
    {
        LayoutFooter(footer);
        var needed = 32 + footer.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.Width + 8);
        PopupStyle.Widen(this, needed - footer.ClientSize.Width);
    }

    /// <summary>Both tabs share one width, so the wider table decides it. The hidden one may not be laid out yet.</summary>
    private void WidenForTables()
    {
        PopupStyle.Widen(this, Math.Max(PopupStyle.FullWidth(_gridLines), PopupStyle.FullWidth(_gridReturns)) - Math.Max(_gridLines.Width, _gridReturns.Width));
        var available = Math.Max(_gridLines.Width, _gridReturns.Width);
        PopupStyle.KeepFullText(_gridLines, available);
        PopupStyle.KeepFullText(_gridReturns, available);
    }

    /// <summary>True when neither table scrolls sideways or cuts its text at the current width.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool TablesFitForTests =>
        Math.Max(PopupStyle.FullWidth(_gridLines), PopupStyle.FullWidth(_gridReturns)) <= Math.Max(_gridLines.Width, _gridReturns.Width);

    private static KryptonDataGridView CreateGrid()
    {
        var grid = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(grid);
        grid.RightToLeft = RightToLeft.Yes;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        return grid;
    }

    private bool IsAuthorized => OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.PurchaseReturn);
}
