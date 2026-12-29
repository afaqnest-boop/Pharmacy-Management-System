using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Data.Services;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>History of transfers between financial accounts, with new-transfer and reversal actions.</summary>
public sealed class FinancialTransfersPanel : UserControl
{
    private static readonly Color MutedText = Color.FromArgb(148, 163, 184);

    private readonly AppServices _services;
    private readonly KryptonDataGridView _grid = new();
    private readonly Label _summary = new();
    private readonly KryptonButton _btnNew = new() { Text = "تحويل جديد" };
    private readonly KryptonButton _btnReverse = new() { Text = "عكس التحويل" };
    private readonly KryptonButton _btnPrint = new() { Text = "طباعة السند" };
    private readonly KryptonButton _btnPrintLog = new() { Text = "طباعة السجل" };
    private readonly ToolTip _tips = new();
    private List<FinancialTransfer> _transfers = [];
    private CapturedGridPager _pager = null!;
    private ReportPeriod _period = ReportPeriod.Days(DateTime.Today.AddDays(-30), DateTime.Today);

    /// <summary>Raised after a transfer or reversal is posted so sibling views can refresh balances.</summary>
    public event EventHandler? TransfersChanged;

    public FinancialTransfersPanel(AppServices services)
    {
        _services = services;
        BackColor = AppTheme.CanvasBg;
        RightToLeft = RightToLeft.No;

        AppTheme.StyleDataGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.CellFormatting += FormatRow;
        GridCopyHelper.Attach(_grid, openOnDoubleClick: true);

        foreach (var btn in new[] { _btnNew, _btnReverse, _btnPrint, _btnPrintLog })
            AppTheme.StyleToolbarButton(btn);
        AppTheme.StyleToolbarButton(_btnNew, emphasize: true);

        _btnNew.Click += (_, _) => NewTransfer();
        _btnReverse.Click += (_, _) => ReverseSelected();
        _btnPrint.Click += (_, _) =>
        {
            if (Selected() is { } transfer)
                ReceiptPrinter.PrintOrPreview(PrintDocuments.Transfer(transfer, _services.PrintContext), previewOnly: true, FindForm());
        };

        _btnPrintLog.Click += (_, _) => ReportExportHelper.PrintLog(this, _grid, _pager, "سجل التحويلات",
            $"الفترة {_period.Describe()} - {_services.CurrentSettings.PharmacyName}", $"عدد التحويلات: {_transfers.Count}", _services.PrintContext);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            BackColor = Color.White,
            Padding = new Padding(0, 4, 0, 8),
            RightToLeft = RightToLeft.No
        };
        _btnNew.Margin = new Padding(8, 4, 0, 4);
        _btnReverse.Margin = new Padding(8, 4, 0, 4);
        _btnPrint.Margin = new Padding(8, 4, 0, 4);
        _btnPrintLog.Margin = new Padding(8, 4, 0, 4);
        toolbar.Controls.AddRange([_btnNew, _btnReverse, _btnPrint, _btnPrintLog]);

        var card = AppTheme.CreateCardPanel(new Padding(8));
        card.Dock = DockStyle.Fill;
        _summary.Dock = DockStyle.Top;
        _summary.Height = 32;
        _summary.TextAlign = ContentAlignment.MiddleRight;
        _summary.Font = AppTheme.FontBold(10.5f);
        _summary.ForeColor = AppTheme.TextPrimary;
        card.Controls.Add(_grid);
        _pager = CapturedGridPager.Attach(card, _grid);
        card.Controls.Add(toolbar);
        card.Controls.Add(_summary);
        Controls.Add(card);
        GridPageScrollHost.Wrap(this, null, _grid);
    }

    /// <summary>Uses the accounting screen period instead of a second date bar.</summary>
    public void SetPeriod(ReportPeriod period) => _period = period;

    public void RefreshData()
    {
        var user = _services.CurrentUser;
        if (user is null)
            return;

        var selectedId = Selected()?.Id;
        var cur = _services.CurrentSettings.CurrencySymbol;
        _transfers = _services.FinancialTransfers.List(user, _period);

        _grid.DataSource = _transfers.Select(t => new
        {
            التاريخ = t.BusinessDate,
            الرقم = t.TransferNumber,
            المرجع = t.Reference ?? "—",
            من = HumanIdRules.FormatNameWithCode(t.FromAccountName, t.FromAccountCode),
            إلى = HumanIdRules.FormatNameWithCode(t.ToAccountName, t.ToAccountCode),
            المبلغ = Amount(t, cur),
            الموظف = t.ResponsibleFullName,
            الحالة = Status(t)
        }).ToList();

        _pager.Capture();
        var index = selectedId is null ? -1 : _transfers.FindIndex(t => t.Id == selectedId);
        if (index >= 0)
        {
            _pager.GoToIndex(index);
            var visible = index - _pager.Offset;
            if (visible >= 0 && visible < _grid.Rows.Count)
                _grid.CurrentCell = _grid.Rows[visible].Cells[0];
        }

        _summary.Text = $"\u200Fالتحويلات بين الحسابات المالية · {_transfers.Count} حركة · {_period.Describe()}";
        UpdateButtons();
    }

    public bool ShowTransfer(string transferId)
    {
        RefreshData();
        return AttentionFlash.Row(_grid, _pager, _transfers.FindIndex(t => t.Id == transferId));
    }

    /// <summary>One amount, or what went out and what came in when the currencies differ.</summary>
    internal static string Amount(FinancialTransfer t, string baseSymbol) =>
        t.ReceivedMinor is { } received && !ExchangeRules.SameCurrency(t.FromCurrencyCode, t.ToCurrencyCode)
            ? $"{Money.Format(t.AmountMinor, t.FromCurrencyCode ?? baseSymbol)} ← {Money.Format(received, t.ToCurrencyCode ?? baseSymbol)}"
            : Money.Format(t.AmountMinor, t.FromCurrencyCode ?? baseSymbol);

    internal static string Status(FinancialTransfer t) =>
        t.IsReversal ? $"عكس لـ {t.ReversesTransferNumber}"
        : t.IsReversed ? $"معكوس ({t.ReversedByTransferNumber})"
        : "مُرحَّل";

    /// <summary>Opens the transfer dialog; returns the posted transfer or null when cancelled.</summary>
    internal static FinancialTransfer? ShowTransferDialog(IWin32Window? owner, AppServices services, string? sourceId)
    {
        var user = services.CurrentUser;
        if (user is null)
            return null;
        using var form = new FinancialTransferForm(
            services.FinancialAccounts.ListForTransfer(user),
            sourceId,
            services.FinancialTransfers.GetDateBounds(),
            services.Cashbox.GetSnapshot().IsOpened,
            services.CurrentSettings.CurrencySymbol,
            user.Id,
            services.FinancialTransfers.Create,
            services.FinancialAccounts.LastRate);
        return form.ShowDialog(owner) == DialogResult.OK ? form.Result : null;
    }

    private void NewTransfer()
    {
        if (ShowTransferDialog(FindForm(), _services, null) is null)
            return;
        RefreshData();
        TransfersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReverseSelected()
    {
        var user = _services.CurrentUser;
        var transfer = Selected();
        if (user is null || transfer is null)
            return;
        if (transfer.IsReversal || transfer.IsReversed)
        {
            AppTheme.ShowRtlMessage(FindForm(),
                transfer.IsReversal ? FinancialTransferRules.ReverseOfReverseMessage : FinancialTransferRules.AlreadyReversedMessage,
                "لا يمكن العكس", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        using var form = new FinancialTransferReverseForm(transfer, _services.CurrentSettings.CurrencySymbol, user.Id, _services.FinancialTransfers.Reverse);
        if (form.ShowDialog(FindForm()) != DialogResult.OK)
            return;
        RefreshData();
        TransfersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateButtons()
    {
        var canTransfer = FinancialTransferService.CanTransfer(_services.CurrentUser);
        var selected = Selected();
        _btnNew.Enabled = canTransfer;
        _btnPrint.Enabled = selected is not null;
        _btnPrintLog.Enabled = _transfers.Count > 0;
        _btnReverse.Enabled = canTransfer && selected is { IsReversal: false, IsReversed: false };
        _tips.SetToolTip(_btnReverse, selected switch
        {
            null => string.Empty,
            { IsReversal: true } => FinancialTransferRules.ReverseOfReverseMessage,
            { IsReversed: true } => FinancialTransferRules.AlreadyReversedMessage,
            _ => "ينشئ قيداً عكسياً بتاريخ اليوم ويبقي التحويل الأصلي في السجل."
        });
    }

    private void FormatRow(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        var absolute = _pager.AbsoluteIndex(e.RowIndex);
        if (e.RowIndex < 0 || absolute >= _transfers.Count || e.CellStyle is null)
            return;
        var t = _transfers[absolute];
        if (t.IsReversal || t.IsReversed)
            e.CellStyle.ForeColor = MutedText;
    }

    private FinancialTransfer? Selected()
    {
        var row = _grid.CurrentRow?.Index ?? -1;
        var absolute = row < 0 ? -1 : _pager.AbsoluteIndex(row);
        return absolute >= 0 && absolute < _transfers.Count ? _transfers[absolute] : null;
    }
}
