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
    public string PreviewText => _lblPreview.Text;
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
        Size = new Size(980, 680);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var purchase = _workspace?.Purchase;
        var cur = services.CurrentSettings.CurrencySymbol;
        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 78,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.White,
            Padding = new Padding(16, 8, 16, 8),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            Text = purchase is null
                ? "فاتورة المشتريات غير موجودة."
                : $"\u200Fفاتورة {purchase.InvoiceNumber}  ·  {HumanIdRules.FormatNameWithCode(purchase.SupplierName ?? "—", purchase.SupplierCode)}\n" +
                  $"الصافي: {Money.Format(purchase.TotalCostMinor, cur)}  ·  المدفوع: {Money.Format(purchase.PaidAmountMinor, cur)}  ·  " +
                  $"المتبقي القابل للتحصيل: {Money.Format(purchase.CollectibleRemainingMinor, cur)}"
        };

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

        var fields = new Panel { Dock = DockStyle.Bottom, Height = 216, BackColor = Color.White, Padding = new Padding(16, 8, 16, 8) };
        _txtReason = new KryptonTextBox { Width = 420 };
        AppTheme.StyleTextBox(_txtReason);
        var lblReason = new Label { Text = "سبب المرتجع", AutoSize = true, Font = AppTheme.FontBold(9.5f) };
        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        _cmbMethod.Items.AddRange(["—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshPreview();
        var lblMethod = new Label { Text = "طريقة رد المبلغ", AutoSize = true, Font = AppTheme.FontBold(9.5f) };
        _cmbAccount = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        AppTheme.StyleCombo(_cmbAccount);
        var lblAccount = new Label { Text = "الحساب المالي", AutoSize = true, Font = AppTheme.FontBold(9.5f) };
        _lblAccountIssue = PaymentAccountUi.CreateIssueLabel();
        _lblAccountIssue.Width = 280;
        _lblPreview = new Label
        {
            AutoSize = false,
            Height = 48,
            Dock = DockStyle.Bottom,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No
        };
        AppTheme.StyleSuccessButton(_btnPost, 10f);
        _btnPost.Enabled = CanPost;
        _btnPost.Click += (_, _) => Post();
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 72,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            RightToLeft = RightToLeft.No
        };
        row.Controls.Add(_btnPost);
        row.Controls.Add(_cmbMethod);
        row.Controls.Add(lblMethod);
        row.Controls.Add(_txtReason);
        row.Controls.Add(lblReason);
        var accountRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            RightToLeft = RightToLeft.No
        };
        accountRow.Controls.Add(_cmbAccount);
        accountRow.Controls.Add(lblAccount);
        accountRow.Controls.Add(_lblAccountIssue);
        fields.Controls.Add(_lblPreview);
        fields.Controls.Add(accountRow);
        fields.Controls.Add(row);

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
        Shown += (_, _) => bodyScroll.GrowFormToFit(this);
        LoadLines();
        RefreshPreview();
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
            _lblPreview.Text = "فاتورة المشتريات غير موجودة.";
            _previewRefundMinor = 0;
            RefreshAccounts();
            return;
        }

        FlushVisibleQuantities();

        if (!IsActiveAdmin)
        {
            _lblPreview.Text = "يمكن عرض المرتجع. تسجيل مرتجع المشتريات متاح للمدير النشط فقط.";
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
            _lblPreview.Text =
                $"قيمة البضاعة: {Money.Format(calculation.MerchandiseValueMinor, cur)}  ·  " +
                $"إلغاء الدين: {Money.Format(calculation.DebtReliefMinor, cur)}  ·  " +
                $"المبلغ المرتجع: {Money.Format(calculation.RefundMinor, cur)}";
        }
        catch (ArgumentException ex)
        {
            _lblPreview.Text = ex.Message;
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
        _accounts.Clear();
        if (needsAccount)
        {
            var method = MethodCode(_cmbMethod.SelectedIndex) ?? PaymentMethods.Cash;
            _accounts.AddRange(PaymentAccountUi.Load(_services, method));
        }
        PaymentAccountUi.Fill(_cmbAccount, _accounts, _lblAccountIssue, needsAccount);
    }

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

            var record = _services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
            {
                PurchaseId = _workspace.Purchase.Id,
                ActingUserId = _services.CurrentUser?.Id ?? "",
                ClientRequestId = _clientRequestId,
                Reason = _txtReason.Text,
                RefundMethod = MethodCode(_cmbMethod.SelectedIndex),
                FinancialAccountId = accountId,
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
