using System.ComponentModel;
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
    private readonly List<PaymentAccountOption> _accounts = [];
    private long _previewRefundMinor;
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

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ClientRequestId => _clientRequestId;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPost => IsActiveAdmin && _workspace is not null && !_posted;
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
            _ => 0
        };
    }

    public void SetAccountForTests(string financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }

    public void RequestPost() => Post();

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
        AddColumn("Purchased", "الكمية", readOnly: true);
        AddColumn("Returnable", "القابل للإرجاع", readOnly: true);
        AddColumn("Qty", "كمية المرتجع", readOnly: false);
        AddColumn("Note", "القيد", readOnly: true);
        _grid.DataError += (_, e) => e.ThrowException = false;
        _grid.CellEndEdit += (_, _) => RefreshPreview();

        _txtReason = new KryptonTextBox();
        AppTheme.StyleTextBox(_txtReason);
        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        _cmbMethod.Items.AddRange(["—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshPreview();
        _cmbAccount = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        AppTheme.StyleCombo(_cmbAccount);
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
            ColumnCount = 3,
            RowCount = 4,
            // Left to right on purpose: Krypton clips the last letter of button text in a mirrored table.
            RightToLeft = RightToLeft.No
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        foreach (var height in new[] { 34, inputH + 4, 30, inputH + 8 })
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        fields.Height = 34 + inputH + 4 + 30 + inputH + 8 + fields.Padding.Vertical;

        void Field(string caption, Control input, int column)
        {
            var label = PopupStyle.Caption(caption);
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleRight;
            label.Margin = new Padding(column == 0 ? 0 : 12, 0, 0, 0);
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(column == 0 ? 0 : 12, 0, 0, 4);
            fields.Controls.Add(label, column, 0);
            fields.Controls.Add(input, column, 1);
        }

        Field("سبب المرتجع", _txtReason, 2);
        Field("طريقة رد المبلغ", _cmbMethod, 1);
        Field("الحساب المالي", _cmbAccount, 0);
        var notes = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.White };
        notes.Controls.Add(_lblAccountIssue);
        notes.Controls.Add(_exchangeBar);
        fields.Controls.Add(notes, 0, 2);
        fields.SetColumnSpan(notes, 3);
        _fields = fields;
        fields.Controls.Add(_lblPreview, 0, 3);
        fields.SetColumnSpan(_lblPreview, 2);
        _btnPost.Anchor = AnchorStyles.Right;
        _btnPost.Size = new Size(260, inputH);
        _btnPost.Margin = new Padding(12, 4, 0, 4);
        fields.Controls.Add(_btnPost, 2, 3);
        return fields;
    }

    public void SetReturnQuantity(int lineIndex, int quantity)
    {
        if (_workspace is null || lineIndex < 0 || lineIndex >= _workspace.Lines.Count) return;
        _qtyByItem[_workspace.Lines[lineIndex].PurchaseItemId] = quantity;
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
                line.ReturnableQuantity.ToString(CultureInfo.InvariantCulture),
                qty.ToString(CultureInfo.InvariantCulture),
                note);
            _grid.Rows[^1].Tag = line.PurchaseItemId;
        }
    }

    private void FlushVisibleQuantities()
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow || row.Tag is not string id) continue;
            var text = Convert.ToString(row.Cells["Qty"].Value, CultureInfo.InvariantCulture);
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty))
                qty = 0;
            _qtyByItem[id] = qty;
        }
    }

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

        if (!IsActiveAdmin)
        {
            _lblPreview.Text = PopupStyle.Rtl("يمكن عرض المرتجع. تسجيل مرتجع المشتريات متاح للمدير النشط فقط.");
            _btnPost.Enabled = false;
            _previewRefundMinor = 0;
            RefreshAccounts();
            return;
        }

        try
        {
            var calculation = PurchaseReturnRules.Calculate(BuildState(), ReadRequests(), MethodCode(_cmbMethod.SelectedIndex));
            _previewRefundMinor = calculation.RefundMinor;
            var cur = _services.CurrentSettings.CurrencySymbol;
            var purchase = _workspace.Purchase;
            var debt = purchase.IsForeign
                ? Money.Format(ExchangeRules.ForeignShare(purchase.CollectibleRemainingMinor, purchase.NativeRemainingMinor, calculation.DebtReliefMinor), purchase.CurrencyCode)
                : Money.Format(calculation.DebtReliefMinor, cur);
            _lblPreview.Text = PopupStyle.Rtl(
                $"قيمة البضاعة: {Money.Format(calculation.MerchandiseValueMinor, cur)}  ·  " +
                $"إلغاء الدين: {debt}  ·  " +
                $"المبلغ المرتجع: {Money.Format(calculation.RefundMinor, cur)}");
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
        }

        RefreshAccounts();
    }

    private void RefreshAccounts()
    {
        var needsAccount = CanPost && _previewRefundMinor > 0;
        _fillingAccounts = true;
        PaymentAccountUi.Reload(_services, _cmbAccount, _accounts, _lblAccountIssue,
            MethodCode(_cmbMethod.SelectedIndex) ?? PaymentMethods.Cash, needsAccount);
        _fillingAccounts = false;
        UpdateExchange();
    }

    private void UpdateExchange()
    {
        if (_fillingAccounts || _fields is null)
            return;
        _exchangeBar.Update(null, PaymentAccountUi.Selected(_cmbAccount, _accounts)?.CurrencyCode, _previewRefundMinor);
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
            StatusMessage = IsActiveAdmin ? "لا يمكن تسجيل المرتجع." : "ليست لديك صلاحية لهذه العملية.";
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
            var accountId = calculation.RefundMinor > 0
                ? PaymentAccountUi.SelectedId(_cmbAccount, _accounts)
                : null;
            if (calculation.RefundMinor > 0 && string.IsNullOrWhiteSpace(accountId))
                throw new InvalidOperationException(FinancialAccountPaymentRules.NoEligibleAccountMessage);
            if (calculation.RefundMinor > 0 && _exchange.ConvertedMinor is <= 0)
                throw new InvalidOperationException(ExchangeUi.RateMissing);

            var record = _services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
            {
                PurchaseId = _workspace.Purchase.Id,
                ActingUserId = _services.CurrentUser?.Id ?? "",
                ClientRequestId = _clientRequestId,
                Reason = _txtReason.Text,
                RefundMethod = MethodCode(_cmbMethod.SelectedIndex),
                FinancialAccountId = accountId,
                RefundForeignMinor = accountId is null ? null : _exchange.ConvertedMinor,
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
                    ReceiptPrinter.PrintOrPreviewPurchaseReturn(PostedReceipt, _services.CurrentSettings, owner: this);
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
            LineTotalMinor = line.LineTotalMinor,
            UnitCostMinor = line.UnitCostMinor,
            PreviouslyReturnedQuantity = line.PreviouslyReturnedQuantity,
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
                    Quantity = _qtyByItem.GetValueOrDefault(line.PurchaseItemId)
                });
            }
        }

        return requests.Where(request => request.Quantity > 0).ToList();
    }

    private static string? MethodCode(int index) => index switch
    {
        1 => PaymentMethods.Cash,
        2 => PaymentMethods.Card,
        3 => PaymentMethods.BankTransfer,
        4 => PaymentMethods.Other,
        _ => null
    };

    private void AddColumn(string name, string header, bool readOnly)
    {
        var index = _grid.Columns.Add(name, header);
        var column = _grid.Columns[index];
        column.ReadOnly = readOnly;
        column.SortMode = DataGridViewColumnSortMode.NotSortable;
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
