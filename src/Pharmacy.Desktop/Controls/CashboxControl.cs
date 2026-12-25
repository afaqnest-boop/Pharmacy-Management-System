using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

public sealed class CashboxControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly Label _lblBalance = new();
    private readonly Label _lblStatus = new();
    private readonly KryptonDataGridView _grid = new();
    private readonly KryptonButton _btnOpen = new() { Text = "تهيئة الصندوق" };
    private readonly KryptonButton _btnReceipt = new() { Text = "سند قبض" };
    private readonly KryptonButton _btnPayment = new() { Text = "سند صرف" };
    private readonly KryptonButton _btnTransfer = new() { Text = "تحويل" };
    private readonly KryptonButton _btnCount = new() { Text = "مطابقة النقد" };
    private readonly KryptonButton _btnClose = new() { Text = "إقفال اليوم" };
    private readonly KryptonButton _btnReverse = new() { Text = "عكس سند" };
    private CapturedGridPager _pager = null!;

    public CashboxControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;
        Padding = new Padding(12);

        var header = AppTheme.CreateCardPanel(new Padding(16));
        header.Dock = DockStyle.Top;
        header.Height = 140;
        _lblBalance.Font = AppTheme.FontHeading(18f);
        _lblBalance.ForeColor = AppTheme.TextPrimary;
        _lblBalance.Dock = DockStyle.Top;
        _lblBalance.AutoSize = false;
        _lblBalance.Height = Math.Max(52, AppTheme.CaptionHeight(18f) + 8);
        _lblBalance.TextAlign = ContentAlignment.MiddleRight;
        _lblBalance.UseCompatibleTextRendering = true;
        _lblBalance.RightToLeft = RightToLeft.No;
        _lblStatus.Font = AppTheme.FontRegular(10.5f);
        _lblStatus.ForeColor = AppTheme.TextMuted;
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.AutoSize = false;
        _lblStatus.TextAlign = ContentAlignment.TopRight;
        _lblStatus.UseCompatibleTextRendering = true;
        _lblStatus.RightToLeft = RightToLeft.No;
        header.Controls.Add(_lblStatus);
        header.Controls.Add(_lblBalance);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 56,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = AppTheme.CanvasBg,
            Padding = new Padding(0, 8, 0, 8)
        };
        foreach (var btn in new[] { _btnOpen, _btnReceipt, _btnPayment, _btnTransfer, _btnCount, _btnClose, _btnReverse })
        {
            AppTheme.StyleSecondaryButton(btn, 10f);
            btn.Margin = new Padding(6, 0, 0, 0);
            actions.Controls.Add(btn);
        }

        AppTheme.StylePrimaryButton(_btnReceipt, 10f);
        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

        var gridCard = AppTheme.CreateCardPanel(new Padding(8));
        gridCard.Dock = DockStyle.Fill;
        gridCard.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(gridCard, _grid);

        Controls.Add(gridCard);
        Controls.Add(actions);
        Controls.Add(header);
        GridPageScrollHost.Wrap(this, null, _grid);

        _btnOpen.Click += (_, _) => OpenWizard();
        _btnReceipt.Click += (_, _) => OpenVoucher(CashVoucherTypes.Receipt);
        _btnPayment.Click += (_, _) => OpenVoucher(CashVoucherTypes.Payment);
        _btnTransfer.Click += (_, _) => OpenVoucher(CashVoucherTypes.Transfer);
        _btnCount.Click += (_, _) => OpenCount(false);
        _btnClose.Click += (_, _) => OpenCount(true);
        _btnReverse.Click += (_, _) => ReverseSelected();
    }

    public void RefreshData()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var snap = _services.Cashbox.GetSnapshot();
        _lblBalance.UseCompatibleTextRendering = true;
        _lblStatus.UseCompatibleTextRendering = true;
        _lblBalance.Text = "\u200Fرصيد الصندوق: " + Money.Format(snap.CurrentBalanceMinor, cur);
        _lblStatus.Text = snap.IsOpened
            ? "\u200Fالصندوق مفتوح. كل حركة تسجّل الموظف المسؤول."
            : "\u200Fالصندوق غير مهيأ. اعرض الأرصدة الافتتاحية قبل الاعتماد. لا يُختلق رصيد نقدي تاريخي.";
        _btnOpen.Enabled = !snap.IsOpened && _services.CurrentUser?.Role == UserRoles.Admin;

        var statement = _services.Cashbox.GetStatement(DateTime.Today.AddDays(-30), DateTime.Today);
        _grid.DataSource = statement.Rows.Select(r => new
        {
            التاريخ = UtcClock.FormatLocalDateTime(r.EntryDateUtc),
            المرجع = string.IsNullOrWhiteSpace(r.ReferenceNumber) ? "—" : r.ReferenceNumber,
            الاتجاه = r.Direction,
            المبلغ = Money.Format(r.AmountMinor, cur),
            السبب = r.Reason,
            الطريقة = SalePaymentName(r.PaymentMethod),
            الموظف = r.ResponsibleName,
            الرصيد = Money.Format(r.RunningBalanceMinor, cur)
        }).ToList();
        _pager.Capture();
    }

    private void OpenWizard()
    {
        using var dlg = new CashboxOpeningWizard(_services);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }

    private void OpenVoucher(string type)
    {
        using var dlg = new CashVoucherForm(_services, type);
        AppTheme.PolishText(dlg);
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK && dlg.PostedVoucher is not null)
            ReceiptPrinter.PrintOrPreviewCashVoucher(CashVoucherReceiptDocument.From(dlg.PostedVoucher), _services.CurrentSettings, previewOnly: true, FindForm());
        RefreshData();
    }

    private void OpenCount(bool dayClose)
    {
        using var dlg = new CashCountForm(_services, dayClose);
        AppTheme.PolishText(dlg);
        dlg.ShowDialog(FindForm());
        RefreshData();
    }

    private void ReverseSelected()
    {
        using var dlg = new CashVoucherReverseForm(_services);
        AppTheme.PolishText(dlg);
        if (!dlg.HasReversibleVoucher)
        {
            AppTheme.ShowRtlMessage(this, "لا توجد سندات لعكسها.", "الصندوق", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        dlg.ShowDialog(FindForm());
        RefreshData();
    }

    private static string SalePaymentName(string? method) => method switch
    {
        PaymentMethods.Cash => "نقدي",
        PaymentMethods.Card => "بطاقة",
        PaymentMethods.BankTransfer => "تحويل بنكي",
        PaymentMethods.Other => "أخرى",
        _ => method ?? ""
    };
}
