using System.ComponentModel;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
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
    private readonly KryptonButton _btnPost = new() { Text = "تسجيل مرتجع المشتريات" };
    private readonly Label _lblHeader;
    private readonly Label _lblPreview;
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _posted;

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
                : $"\u200Fفاتورة {purchase.InvoiceNumber}  ·  {purchase.SupplierName}\n" +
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

        var fields = new Panel { Dock = DockStyle.Bottom, Height = 168, BackColor = Color.White, Padding = new Padding(16, 8, 16, 8) };
        _txtReason = new KryptonTextBox { Width = 420 };
        AppTheme.StyleTextBox(_txtReason);
        var lblReason = new Label { Text = "سبب المرتجع", AutoSize = true, Font = AppTheme.FontBold(9.5f) };
        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        _cmbMethod.Items.AddRange(["—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        AppTheme.StyleCombo(_cmbMethod);
        _cmbMethod.SelectedIndexChanged += (_, _) => RefreshPreview();
        var lblMethod = new Label { Text = "طريقة رد المبلغ", AutoSize = true, Font = AppTheme.FontBold(9.5f) };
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
        fields.Controls.Add(_lblPreview);
        fields.Controls.Add(row);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_grid);
        host.Controls.Add(fields);
        host.Controls.Add(_lblHeader);
        LoadLines();
        RefreshPreview();
    }

    public void SetReturnQuantity(int lineIndex, int quantity)
    {
        if (lineIndex < 0 || lineIndex >= _grid.Rows.Count) return;
        _grid.Rows[lineIndex].Cells["Qty"].Value = quantity.ToString(CultureInfo.InvariantCulture);
        RefreshPreview();
    }

    private void LoadLines()
    {
        if (_workspace is null) return;
        foreach (var line in _workspace.Lines)
        {
            var note = line.ProvenanceEstablished ? "" : "غير قابل للإرجاع: المخزون لا يُنسب إلى هذا البند وحده";
            _grid.Rows.Add(
                line.MedicineArabicName,
                line.BatchNumber ?? "—",
                line.ExpiryDate ?? "—",
                line.PurchasedQuantity.ToString(CultureInfo.InvariantCulture),
                line.ReturnableQuantity.ToString(CultureInfo.InvariantCulture),
                "0",
                note);
            _grid.Rows[^1].Tag = line.PurchaseItemId;
        }
    }

    private void RefreshPreview()
    {
        _btnPost.Enabled = CanPost;
        if (_workspace is null)
        {
            _lblPreview.Text = "فاتورة المشتريات غير موجودة.";
            return;
        }

        if (!IsActiveAdmin)
        {
            _lblPreview.Text = "يمكن عرض المرتجع. تسجيل مرتجع المشتريات متاح للمدير النشط فقط.";
            _btnPost.Enabled = false;
            return;
        }

        try
        {
            var calculation = PurchaseReturnRules.Calculate(BuildState(), ReadRequests(), MethodCode(_cmbMethod.SelectedIndex));
            var cur = _services.CurrentSettings.CurrencySymbol;
            _lblPreview.Text =
                $"قيمة البضاعة: {Money.Format(calculation.MerchandiseValueMinor, cur)}  ·  " +
                $"إلغاء الدين: {Money.Format(calculation.DebtReliefMinor, cur)}  ·  " +
                $"المبلغ المرتجع: {Money.Format(calculation.RefundMinor, cur)}";
        }
        catch (ArgumentException ex)
        {
            _lblPreview.Text = ex.Message;
        }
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

        var accepted = ConfirmForTests?.Invoke("تأكيد مرتجع المشتريات")
            ?? AppTheme.ShowRtlMessage(this, "تسجيل مرتجع المشتريات؟", "تأكيد", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        if (!accepted) return;

        try
        {
            var record = _services.SupplierAccounts.PostReturn(new PurchaseReturnRequest
            {
                PurchaseId = _workspace.Purchase.Id,
                ActingUserId = _services.CurrentUser?.Id ?? "",
                ClientRequestId = _clientRequestId,
                Reason = _txtReason.Text,
                RefundMethod = MethodCode(_cmbMethod.SelectedIndex),
                Lines = ReadRequests()
            });
            _posted = true;
            PostedReceipt = PurchaseReturnReceiptDocument.From(record, _workspace.Purchase.InvoiceNumber, _workspace.Purchase.SupplierName);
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
        var requests = new List<PurchaseReturnQuantityRequest>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;
            var text = Convert.ToString(row.Cells["Qty"].Value, CultureInfo.InvariantCulture);
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty))
                qty = 0;
            requests.Add(new PurchaseReturnQuantityRequest
            {
                PurchaseItemId = row.Tag as string ?? "",
                Quantity = qty
            });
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
