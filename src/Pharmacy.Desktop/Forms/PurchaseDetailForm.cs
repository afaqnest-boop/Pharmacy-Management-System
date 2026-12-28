using System.ComponentModel;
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
    private readonly KryptonButton _btnPrint = new() { Text = "طباعة سند المرتجع" };
    private readonly KryptonButton _btnPrintInvoice = new() { Text = "طباعة الفاتورة" };
    private readonly KryptonButton _btnClose = new() { Text = "إغلاق" };
    private PurchaseReturnWorkspace? _workspace;
    private CapturedGridPager _linesPager = null!;
    private CapturedGridPager _returnsPager = null!;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanReturn => IsActiveAdmin && _workspace is not null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPrint => SelectedReturn() is not null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HeaderText => PopupStyle.Plain(_lblHeader.Text);

    public PurchaseDetailForm(AppServices services, string purchaseId)
    {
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
        _gridLines.Columns.Add("Returned", "المرتجع");
        _gridLines.Columns.Add("Returnable", "القابل للإرجاع");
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
        var tabs = new PharmacyTabHost { Dock = DockStyle.Fill };
        tabs.AddPage("بنود الفاتورة", linesHost);
        tabs.AddPage("المرتجعات", returnsHost);
        tabs.UseDialogLayout();
        PopupStyle.PrepareGrid(_gridLines, openOnDoubleClick: true);
        PopupStyle.PrepareGrid(_gridReturns, openOnDoubleClick: true);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Color.White, Padding = new Padding(12) };
        AppTheme.StylePrimaryButton(_btnReturn, 10f);
        AppTheme.StyleSecondaryButton(_btnPrint, 10f);
        AppTheme.StyleSecondaryButton(_btnPrintInvoice, 10f);
        AppTheme.StyleSecondaryButton(_btnClose, 10f);
        _btnReturn.Click += (_, _) => OpenReturn();
        _btnPrint.Click += (_, _) => PrintSelected();
        _btnPrintInvoice.Click += (_, _) => PrintInvoice();
        _btnClose.Click += (_, _) => Close();
        footer.Controls.Add(_btnClose);
        footer.Controls.Add(_btnPrint);
        footer.Controls.Add(_btnPrintInvoice);
        footer.Controls.Add(_btnReturn);
        footer.Resize += (_, _) => LayoutFooter(footer);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(tabs);
        host.Controls.Add(footer);
        host.Controls.Add(_lblHeader);
        var bodyScroll = GridPageScrollHost.Wrap(host, [footer], _gridLines, _gridReturns);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            bodyScroll.GrowFormToFit(this);
        };
        Reload();
    }

    private void OpenReturn()
    {
        if (!CanReturn) return;
        using var dlg = new PurchaseReturnForm(_services, _purchaseId);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Reload();
    }

    private void PrintInvoice()
    {
        if (_services.Purchases.GetById(_purchaseId) is not { } purchase)
            return;
        // The stored lines hold only the medicine's id.
        foreach (var item in purchase.Items)
            item.MedicineArabicName = _services.Medicines.GetById(item.MedicineId)?.ArabicName ?? "—";
        ReceiptPrinter.PrintOrPreview(PrintDocuments.Purchase(purchase, _services.PrintContext), previewOnly: true, this);
    }

    private void PrintSelected()
    {
        var record = SelectedReturn();
        if (record is null || _workspace is null) return;
        var document = PurchaseReturnReceiptDocument.From(
            record,
            _workspace.Purchase.InvoiceNumber,
            _workspace.Purchase.SupplierName,
            _workspace.Purchase.SupplierCode);
        ReceiptPrinter.PrintOrPreviewPurchaseReturn(document, _services.CurrentSettings, owner: this);
    }

    private PurchaseReturnRecord? SelectedReturn()
    {
        if (_workspace is null || _gridReturns.SelectedRows.Count == 0) return null;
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
            $"{PurchaseReceivingRules.DescribePaymentStatus(purchase.PaymentStatus)}\n" +
            $"المتبقي القابل للتحصيل: {Money.Format(purchase.NativeRemainingMinor, own)}" +
            (purchase.IsForeign ? $"\nسعر الصرف: {ExchangeRules.RateText(purchase.ExchangeRate ?? 0)}  ·  قيمة الفاتورة: {Money.Format(purchase.TotalCostMinor, cur)}" : "") +
            PaymentDetailsSuffix(purchase));

        _gridLines.Rows.Clear();
        foreach (var line in _workspace.Lines)
        {
            _gridLines.Rows.Add(
                line.MedicineArabicName,
                line.BatchNumber ?? "—",
                line.ExpiryDate ?? "—",
                line.PurchasedQuantity.ToString(CultureInfo.InvariantCulture),
                line.PreviouslyReturnedQuantity.ToString(CultureInfo.InvariantCulture),
                line.ReturnableQuantity.ToString(CultureInfo.InvariantCulture),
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
        _btnReturn.Visible = CanReturn;
    }

    private static string PaymentDetailsSuffix(Purchase purchase)
    {
        var line = FinancialAccountDisplay.PaymentDetailsLine(
            purchase.PaymentMethod, purchase.FinancialAccountId, purchase.FinancialAccountNameAr, purchase.FinancialAccountIsActive, purchase.PaidAmountMinor);
        return string.IsNullOrWhiteSpace(line) ? "" : "\n" + line;
    }

    private static void LayoutFooter(Panel footer)
    {
        var x = footer.ClientSize.Width - 16;
        foreach (Control control in footer.Controls.Cast<Control>().Reverse().ToArray())
        {
            control.Height = 40;
            control.Top = 12;
            control.Width = Math.Max(120, TextRenderer.MeasureText(control.Text, AppTheme.FontBold(10f)).Width + 36);
            x -= control.Width + 8;
            control.Left = x + 8;
        }
    }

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
}
