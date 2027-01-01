using System.ComponentModel;
using Pharmacy.Core.Security;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

public sealed class PurchaseReturnForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly PurchaseReturnWorkspace? _workspace;
    private readonly KryptonDataGridView _grid;
    private readonly KryptonTextBox _txtReason;
    private readonly KryptonComboBox _cmbMethod;
    private readonly KryptonComboBox _cmbAccount;
    private readonly Label _lblAccountIssue;
    private readonly Label _lblNoRefund = PopupStyle.Caption("لا يوجد مبلغ يُسترد من المورد");
    private Label[] _refundCaptions = [];
    private readonly List<PaymentAccountOption> _accounts = [];
    private long _previewRefundMinor;
    /// <summary>Handed over now, in the currency of the invoice. The rest stays as credit with the supplier.</summary>
    private readonly KryptonNumericUpDown _numReceived = ExchangeUi.AmountBox();
    private long _nativeRefundMinor;
    private bool _receivedEdited;
    private bool _fillingReceived;
    private const int CreditMethodIndex = 5;
    private readonly ExchangeFields _exchange;
    private readonly ExchangeBar _exchangeBar;
    private TableLayoutPanel _fields = null!;
    private bool _fillingAccounts;
    private readonly KryptonButton _btnPost = new() { Text = "تسجيل مرتجع المشتريات" };
    private readonly Label _lblHeader;
    private readonly Label _lblPreview;
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _posted;
    private GridPagerBar _pager = null!;
    private readonly Dictionary<string, int> _qtyByItem = new(StringComparer.Ordinal);
    /// <summary>Free units going back. The supplier owes nothing for them, so they leave the stock without a value.</summary>
    private readonly Dictionary<string, int> _freeByItem = new(StringComparer.Ordinal);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ClientRequestId => _clientRequestId;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPost => IsAuthorized && _workspace is not null && !_posted;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PostButtonEnabled => _btnPost.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ReturnReason
    {
        get => _txtReason.Text;
        set => _txtReason.Text = value ?? "";
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PurchaseReturnReceiptDocument? PostedReceipt { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, bool>? ConfirmForTests { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PreviewText => PopupStyle.Plain(_lblPreview.Text);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PreviewFits => TextRenderer.MeasureText(_lblPreview.Text, _lblPreview.Font).Width <= _lblPreview.Width;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StatusMessage { get; private set; } = string.Empty;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AccountSelectorEnabled => _cmbAccount.Enabled;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? FinancialAccountId => _previewRefundMinor > 0
        ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
        : null;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> AccountNamesForTests => _accounts.Select(a => a.NameAr).ToList();

    public void SelectRefundMethod(string? code)
    {
        _cmbMethod.SelectedIndex = code switch
        {
            PaymentMethods.Cash => 1,
            PaymentMethods.Card => 2,
            PaymentMethods.BankTransfer => 3,
            PaymentMethods.Other => 4,
            PaymentMethods.SupplierCredit when CanKeepCredit => CreditMethodIndex,
            _ => 0
        };
    }

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }

    public void SetReceivedForTests(decimal amount) => _numReceived.Value = amount;

    public void RequestPost() => Post();

    /// <summary>Only a known supplier can owe the pharmacy.</summary>
    private bool CanKeepCredit => !string.IsNullOrWhiteSpace(_workspace?.Purchase.SupplierId);

    private bool KeepsAll => _cmbMethod.SelectedIndex == CreditMethodIndex;

    private long ReceivedMinor => KeepsAll ? 0 : Math.Min(_nativeRefundMinor, Money.FromDecimal(_numReceived.Value));

    private bool KeepsPart => _nativeRefundMinor > 0 && ReceivedMinor < _nativeRefundMinor;

    private string InvoiceSymbol => _workspace?.Purchase.CurrencyCode ?? _services.CurrentSettings.CurrencySymbol;

    public PurchaseReturnForm(AppServices services, string purchaseId)
    {
        _services = services;
        _workspace = services.SupplierAccounts.GetReturnWorkspace(purchaseId);

        Text = "مرتجع مشتريات";
        Size = PopupStyle.FormSize(1080, 700);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var purchase = _workspace?.Purchase;
        // A supplier normally gives back at the rate of the invoice itself.
        _exchange = new ExchangeFields(services.CurrentSettings.CurrencySymbol, currency =>
            purchase is { IsForeign: true } && ExchangeRules.SameCurrency(purchase.CurrencyCode, currency)
                ? purchase.ExchangeRate
                : services.FinancialAccounts.LastRate(currency));
        _exchangeBar = new ExchangeBar(_exchange, "المبلغ المستلم");
        var own = purchase?.CurrencyCode ?? services.CurrentSettings.CurrencySymbol;
        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            Padding = new Padding(16, 8, 16, 8),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Text = PopupStyle.Rtl(purchase is null
                ? "فاتورة المشتريات غير موجودة."
                : $"فاتورة {purchase.InvoiceNumber}  ·  {HumanIdRules.FormatNameWithCode(purchase.SupplierName ?? "—", purchase.SupplierCode)}\n" +
                  $"الصافي: {Money.Format(purchase.NativeTotalMinor, own)}  ·  المدفوع: {Money.Format(purchase.NativePaidMinor, own)}  ·  " +
                  $"المتبقي القابل للتحصيل: {Money.Format(purchase.NativeRemainingMinor, own)}")
        };
        PopupStyle.AutoHeight(_lblHeader);

        _grid = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_grid);
        _grid.RightToLeft = RightToLeft.Yes;
        _grid.ReadOnly = false;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.StateCommon.DataCell.Content.TextH = PaletteRelativeAlign.Near;
        _grid.StateCommon.HeaderColumn.Content.TextH = PaletteRelativeAlign.Near;
        AddColumn("Medicine", "الصنف", readOnly: true);
        AddColumn("Batch", "التشغيلة", readOnly: true);
        AddColumn("Expiry", "الصلاحية", readOnly: true);
        var hasFree = _workspace?.Lines.Any(line => line.FreeQuantity > 0) == true;
        AddColumn("Purchased", hasFree ? "الكمية المشتراة" : "الكمية", readOnly: true);
        AddColumn("Free", "المجاني", readOnly: true);
        AddColumn("Returnable", "القابل للإرجاع", readOnly: true);
        AddColumn("Qty", hasFree ? "مرتجع المشترى" : "كمية المرتجع", readOnly: false);
        AddColumn("FreeQty", "مرتجع المجاني", readOnly: false);
        AddColumn("Note", "سبب المنع", readOnly: true);
        _grid.Columns["Free"]!.Visible = _grid.Columns["FreeQty"]!.Visible = hasFree;
        _grid.Columns["Note"]!.Visible = _workspace?.Lines.Any(line => !line.ProvenanceEstablished) == true;
        _grid.DataError += (_, e) => e.ThrowException = false;
        _grid.CellEndEdit += (_, _) => RefreshPreview();

        _txtReason = new KryptonTextBox();
        AppTheme.StyleTextBox(_txtReason);
        _txtReason.RightToLeft = RightToLeft.Yes;
        // Same height as the combos beside it.
        _txtReason.StateCommon.Content.Padding = new Padding(12, 6, 12, 6);
        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        _cmbMethod.Items.AddRange(["—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        if (CanKeepCredit)
            _cmbMethod.Items.Add("يبقى رصيداً لي عند المورد");
        _cmbMethod.SelectedIndex = 0;
        StyleArabicCombo(_cmbMethod);
        _numReceived.ValueChanged += (_, _) =>
        {
            if (_fillingReceived)
                return;
            _receivedEdited = true;
            RefreshPreview();
        };
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshPreview();
        _cmbAccount = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        StyleArabicCombo(_cmbAccount);
        _cmbAccount.SelectedIndexChanged += (_, _) => UpdateExchange();
        _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
        _lblAccountIssue.Dock = DockStyle.Fill;
        _lblPreview = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };
        AppTheme.StylePrimaryButton(_btnPost, 10.5f);
        _btnPost.Enabled = CanPost;
        _btnPost.Click += (_, _) => Post();
        AppTheme.CloseOnEscape(this);
        var fields = BuildFields();

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_grid);
        _pager = new GridPagerBar();
        _pager.PageChanged += (_, _) =>
        {
            FlushVisibleQuantities();
            RenderLines();
        };
        host.Controls.Add(_pager);
        host.Controls.Add(fields);
        host.Controls.Add(_lblHeader);
        // Refund fields and the post button stay pinned below the scrolling lines.
        var bodyScroll = GridPageScrollHost.Wrap(host, [fields], _grid);
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            bodyScroll.GrowFormToFit(this);
        };
        PopupStyle.PrepareGrid(_grid, openOnDoubleClick: false);
        LoadLines();
        PopupStyle.FitColumns(_grid, "Medicine", "Note");
        RefreshPreview();
    }

    /// <summary>Reason, refund method and account side by side under their captions, then the totals beside the post button.</summary>
    private TableLayoutPanel BuildFields()
    {
        var inputH = AppTheme.InputHeight();
        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.White,
            Padding = new Padding(16, 6, 16, 10),
            ColumnCount = 4,
            RowCount = 5,
            // Left to right on purpose: Krypton clips the last letter of button text in a mirrored table.
            RightToLeft = RightToLeft.No
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 31));
        int[] heights = [34, inputH + 4, 30, 34, inputH + 8];
        foreach (var height in heights)
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        fields.Height = heights.Sum() + fields.Padding.Vertical;

        Label Field(string caption, Control input, int column)
        {
            var label = PopupStyle.Caption(caption);
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleRight;
            label.Margin = new Padding(column == 0 ? 0 : 12, 0, 0, 0);
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(column == 0 ? 0 : 12, 0, 0, 4);
            fields.Controls.Add(label, column, 0);
            fields.Controls.Add(input, column, 1);
            return label;
        }

        Field("سبب المرتجع", _txtReason, 3);
        _refundCaptions =
        [
            Field("طريقة رد المبلغ", _cmbMethod, 2),
            Field(PopupStyle.Rtl($"المستلم الآن ({InvoiceSymbol})"), _numReceived, 1),
            Field("الحساب المالي", _cmbAccount, 0)
        ];
        // Takes the place of both boxes: a locked empty one only looks broken.
        _lblNoRefund.Dock = DockStyle.Fill;
        _lblNoRefund.TextAlign = ContentAlignment.MiddleRight;
        _lblNoRefund.Margin = new Padding(0, 0, 0, 4);
        _lblNoRefund.ForeColor = AppTheme.TextMuted;
        _lblNoRefund.Visible = false;
        fields.Controls.Add(_lblNoRefund, 0, 1);
        fields.SetColumnSpan(_lblNoRefund, 3);
        var notes = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
        notes.Controls.Add(_lblAccountIssue);
        notes.Controls.Add(_exchangeBar);
        fields.Controls.Add(notes, 0, 2);
        fields.SetColumnSpan(notes, 4);
        _fields = fields;
        fields.Controls.Add(_lblPreview, 0, 3);
        fields.SetColumnSpan(_lblPreview, 4);
        _btnPost.Anchor = AnchorStyles.Right;
        _btnPost.Size = new Size(260, inputH);
        _btnPost.Margin = new Padding(12, 4, 0, 4);
        fields.Controls.Add(_btnPost, 3, 4);
        return fields;
    }

    private static void StyleArabicCombo(KryptonComboBox combo)
    {
        AppTheme.StyleCombo(combo);
        combo.RightToLeft = RightToLeft.Yes;
    }

    public void SetReturnQuantity(int lineIndex, int quantity)
    {
        if (_workspace is null || lineIndex < 0 || lineIndex >= _workspace.Lines.Count) return;
        _qtyByItem[_workspace.Lines[lineIndex].PurchaseItemId] = quantity;
        _pager.JumpToIndex(lineIndex);
        RenderLines();
        RefreshPreview();
    }

    public void SetReturnFreeQuantity(int lineIndex, int quantity)
    {
        if (_workspace is null || lineIndex < 0 || lineIndex >= _workspace.Lines.Count) return;
        _freeByItem[_workspace.Lines[lineIndex].PurchaseItemId] = quantity;
        _pager.JumpToIndex(lineIndex);
        RenderLines();
        RefreshPreview();
    }

    private void LoadLines()
    {
        if (_workspace is null) return;
        foreach (var line in _workspace.Lines)
            _qtyByItem[line.PurchaseItemId] = 0;
        RenderLines();
    }

    private void RenderLines()
    {
        if (_workspace is null) return;
        _pager.Bind(_workspace.Lines.Count);
        _pager.Visible = _workspace.Lines.Count > _pager.PageSize;
        _grid.Rows.Clear();
        foreach (var line in _pager.CurrentSlice(_workspace.Lines))
        {
            var note = line.ProvenanceEstablished ? "" : "غير قابل للإرجاع: المخزون لا يُنسب إلى هذا البند وحده";
            var qty = _qtyByItem.GetValueOrDefault(line.PurchaseItemId);
            _grid.Rows.Add(
                line.MedicineArabicName,
                line.BatchNumber ?? "—",
                line.ExpiryDate ?? "—",
                line.PurchasedQuantity.ToString(CultureInfo.InvariantCulture),
                line.FreeQuantity.ToString(CultureInfo.InvariantCulture),
                line.ReturnableFreeQuantity > 0
                    ? $"\u200F{line.ReturnableQuantity} (المجاني حتى {line.ReturnableFreeQuantity})"
                    : line.ReturnableQuantity.ToString(CultureInfo.InvariantCulture),
                qty.ToString(CultureInfo.InvariantCulture),
                _freeByItem.GetValueOrDefault(line.PurchaseItemId).ToString(CultureInfo.InvariantCulture),
                note);
            _grid.Rows[^1].Tag = line.PurchaseItemId;
        }
    }

    private void FlushVisibleQuantities()
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow || row.Tag is not string id) continue;
            _qtyByItem[id] = Entered(row, "Qty");
            _freeByItem[id] = Entered(row, "FreeQty");
        }
    }

    private static int Entered(DataGridViewRow row, string column) =>
        int.TryParse(Convert.ToString(row.Cells[column].Value, CultureInfo.InvariantCulture),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity) ? quantity : 0;

    private void RefreshPreview()
    {
        _btnPost.Enabled = CanPost;
        if (_workspace is null)
        {
            _lblPreview.Text = PopupStyle.Rtl("فاتورة المشتريات غير موجودة.");
            _previewRefundMinor = 0;
            RefreshAccounts();
            return;
        }

        FlushVisibleQuantities();

        if (!IsAuthorized)
        {
            _lblPreview.Text = PopupStyle.Rtl("يمكن عرض المرتجع. تسجيل مرتجع المشتريات متاح للمدير وموظف المشتريات فقط.");
            _btnPost.Enabled = false;
            _previewRefundMinor = 0;
            RefreshAccounts();
            return;
        }

        try
        {
            var calculation = PurchaseReturnRules.Calculate(BuildState(), ReadRequests(), MethodCode(_cmbMethod.SelectedIndex));
            _previewRefundMinor = calculation.RefundMinor;
            SyncReceived();
            var cur = _services.CurrentSettings.CurrencySymbol;
            var purchase = _workspace.Purchase;
            var debt = purchase.IsForeign
                ? Money.Format(ExchangeRules.ForeignShare(purchase.CollectibleRemainingMinor, purchase.NativeRemainingMinor, calculation.DebtReliefMinor), purchase.CurrencyCode)
                : Money.Format(calculation.DebtReliefMinor, cur);
            _lblPreview.Text = PopupStyle.Rtl(
                $"قيمة البضاعة: {Money.Format(calculation.MerchandiseValueMinor, cur)}  ·  " +
                $"إلغاء الدين: {debt}  ·  " +
                $"المبلغ المرتجع: {Money.Format(calculation.RefundMinor, cur)}" +
                (KeepsPart ? $"  ·  يبقى لك عند المورد: {Money.Format(_nativeRefundMinor - ReceivedMinor, InvoiceSymbol)}" : ""));
        }
        catch (ArgumentException ex)
        {
            _lblPreview.Text = PopupStyle.Rtl(ex.Message);
            try
            {
                _previewRefundMinor = PurchaseReturnRules.Calculate(BuildState(), ReadRequests(), PaymentMethods.Cash).RefundMinor;
            }
            catch (ArgumentException)
            {
                _previewRefundMinor = 0;
            }
            SyncReceived();
        }

        RefreshAccounts();
    }

    /// <summary>The whole refund is suggested until another amount is typed.</summary>
    private void SyncReceived()
    {
        _nativeRefundMinor = PurchaseCorrectionRules.NativeRefund(_workspace!.Purchase, _previewRefundMinor);
        if (_nativeRefundMinor == 0)
            _receivedEdited = false;
        var full = Money.ToDecimal(_nativeRefundMinor);
        _fillingReceived = true;
        // The limit first: it also lowers an amount typed for a larger refund.
        _numReceived.Maximum = full;
        if (!_receivedEdited)
            _numReceived.Value = full;
        _fillingReceived = false;
    }

    private void RefreshAccounts()
    {
        var hasRefund = CanPost && _previewRefundMinor > 0;
        var needsAccount = hasRefund && !KeepsAll;
        _fillingAccounts = true;
        PaymentAccountUi.Reload(_services, _cmbAccount, _accounts, _lblAccountIssue,
            KeepsAll ? PaymentMethods.Cash : MethodCode(_cmbMethod.SelectedIndex) ?? PaymentMethods.Cash, needsAccount);
        _fillingAccounts = false;
        _cmbMethod.Visible = _refundCaptions[0].Visible = hasRefund;
        _numReceived.Visible = _refundCaptions[1].Visible = needsAccount && CanKeepCredit;
        _cmbAccount.Visible = _refundCaptions[2].Visible = needsAccount;
        _lblNoRefund.Visible = !hasRefund;
        UpdateExchange();
    }

    private void UpdateExchange()
    {
        if (_fillingAccounts || _fields is null)
            return;
        // A full refund is valued by the invoice; a part of it is counted in the invoice currency.
        var source = KeepsPart ? _workspace?.Purchase.CurrencyCode : null;
        _exchangeBar.Update(source, KeepsAll ? source : PaymentAccountUi.Selected(_cmbAccount, _accounts)?.CurrencyCode,
            KeepsPart ? ReceivedMinor : _previewRefundMinor);
        var height = _exchange.Needed ? AppTheme.InputHeight() + 8 : 30;
        var added = height - (int)_fields.RowStyles[2].Height;
        if (added == 0)
            return;
        _fields.RowStyles[2].Height = height;
        _fields.Height += added;
    }

    public void SetRateForTests(decimal rate) => _exchange.Rate.Value = rate;

    private void Post()
    {
        if (!CanPost || _workspace is null)
        {
            StatusMessage = IsAuthorized ? "لا يمكن تسجيل المرتجع." : "ليست لديك صلاحية لهذه العملية.";
            return;
        }
        if (_grid.IsCurrentCellDirty)
            _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        if (_grid.IsCurrentCellInEditMode)
            _grid.EndEdit();
        FlushVisibleQuantities();

        var accepted = ConfirmForTests?.Invoke("تأكيد مرتجع المشتريات")
            ?? AppTheme.ShowRtlMessage(this, "تسجيل مرتجع المشتريات؟", "تأكيد", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        if (!accepted) return;

        try
        {
            var requests = ReadRequests();
            var calculation = PurchaseReturnRules.Calculate(BuildState(), requests, MethodCode(_cmbMethod.SelectedIndex));
            var keeps = calculation.RefundMinor > 0 && KeepsPart;
            var receives = calculation.RefundMinor > 0 && ReceivedMinor > 0;
            var accountId = receives ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts) : null;
            if (receives && string.IsNullOrWhiteSpace(accountId))
                throw new InvalidOperationException(FinancialAccountPaymentRules.NoEligibleAccountMessage);
            if (receives && _exchange.ConvertedMinor is <= 0)
                throw new InvalidOperationException(ExchangeUi.RateMissing);
            if (keeps && !CanKeepCredit)
                throw new InvalidOperationException(SupplierCreditRules.SupplierRequiredMessage);

            var record = _services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
            {
                PurchaseId = _workspace.Purchase.Id,
                ActingUserId = _services.CurrentUser?.Id ?? "",
                ClientRequestId = _clientRequestId,
                Reason = _txtReason.Text,
                RefundMethod = keeps ? PaymentMethods.SupplierCredit : MethodCode(_cmbMethod.SelectedIndex),
                FinancialAccountId = keeps ? null : accountId,
                RefundForeignMinor = keeps || accountId is null ? null : _exchange.ConvertedMinor,
                ReceivedNow = keeps && receives
                    ? new SupplierCreditReceiptRequest
                    {
                        AmountMinor = ReceivedMinor,
                        ReceivedMinor = _exchange.ConvertedMinor,
                        PaymentMethod = MethodCode(_cmbMethod.SelectedIndex) ?? PaymentMethods.Cash,
                        FinancialAccountId = accountId
                    }
                    : null,
                Lines = requests
            });
            _posted = true;
            PostedReceipt = PurchaseReturnReceiptDocument.From(
                record,
                _workspace.Purchase.InvoiceNumber,
                _workspace.Purchase.SupplierName,
                _workspace.Purchase.SupplierCode);
            StatusMessage = $"تم تسجيل المرتجع {record.ReturnNumber}";
            _services.SyncCoordinator.NotifyLocalChange();
            _btnPost.Enabled = false;
            DialogResult = DialogResult.OK;
            if (ConfirmForTests is null)
            {
                var print = AppTheme.ShowRtlMessage(this, "طباعة سند مرتجع المشتريات؟", "سند مرتجع مشتريات",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                if (print && PostedReceipt is not null)
                    ReceiptPrinter.PreviewPurchaseReturn(PostedReceipt, _services.CurrentSettings, owner: this);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            StatusMessage = ex.Message;
            if (ConfirmForTests is null)
                AppTheme.ShowRtlMessage(this, ex.Message, "تعذر المرتجع", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private PurchaseReturnInvoiceState BuildState() => new()
    {
        NetTotalMinor = _workspace!.Purchase.TotalCostMinor,
        PaidAmountMinor = _workspace.Purchase.PaidAmountMinor,
        PreviouslyCancelledDebtMinor = _workspace.Purchase.ReturnDebtCancelledMinor,
        PreviouslyRefundedMinor = _workspace.Returns.Sum(item => item.RefundMinor),
        Lines = _workspace.Lines.Select(line => new PurchaseReturnLineState
        {
            PurchaseItemId = line.PurchaseItemId,
            PurchasedQuantity = line.PurchasedQuantity,
            FreeQuantity = line.FreeQuantity,
            LineTotalMinor = line.LineTotalMinor,
            UnitCostMinor = line.UnitCostMinor,
            PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
            PreviouslyReturnedFreeQuantity = line.PreviouslyReturnedFreeQuantity,
            PreviouslyReturnedValueMinor = line.PreviouslyReturnedValueMinor,
            ProvenanceEstablished = line.ProvenanceEstablished,
            BatchQuantityRemaining = line.ReturnableQuantity
        }).ToList()
    };

    private List<PurchaseReturnQuantityRequest> ReadRequests()
    {
        FlushVisibleQuantities();
        var requests = new List<PurchaseReturnQuantityRequest>();
        if (_workspace is not null)
        {
            foreach (var line in _workspace.Lines)
            {
                requests.Add(new PurchaseReturnQuantityRequest
                {
                    PurchaseItemId = line.PurchaseItemId,
                    Quantity = _qtyByItem.GetValueOrDefault(line.PurchaseItemId),
                    FreeQuantity = _freeByItem.GetValueOrDefault(line.PurchaseItemId)
                });
            }
        }

        return requests.Where(request => request.Quantity > 0 || request.FreeQuantity > 0).ToList();
    }

    private static string? MethodCode(int index) => index switch
    {
        1 => PaymentMethods.Cash,
        2 => PaymentMethods.Card,
        3 => PaymentMethods.BankTransfer,
        4 => PaymentMethods.Other,
        CreditMethodIndex => PaymentMethods.SupplierCredit,
        _ => null
    };

    private void AddColumn(string name, string header, bool readOnly)
    {
        var index = _grid.Columns.Add(name, header);
        var column = _grid.Columns[index];
        column.ReadOnly = readOnly;
        column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private bool IsAuthorized => OperationAuthorization.IsAllowed(_services.CurrentUser, PharmacyOperation.PurchaseReturn);
}
