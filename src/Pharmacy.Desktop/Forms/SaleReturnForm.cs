using System.ComponentModel;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Data.Repositories;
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
    private readonly KryptonButton _btnPost = new() { Text = "تسجيل المرتجع" };
    private readonly Label _lblHeader;
    private readonly Label _lblPreview;
    private readonly string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _loading = true;
    private bool _busy;
    private bool _posted;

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
        MinimumSize = new Size(960, 640);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _lblHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 88,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 8, 16, 4),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Font = AppTheme.FontRegular(10f),
            ForeColor = AppTheme.TextMuted,
            Padding = new Padding(16, 0, 16, 4),
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            Text = "\u200Fالكميات بالوحدة الأساسية (حبة). يمكن الجمع بين الكمية القابلة للبيع وغير القابلة للبيع في نفس البند."
        };

        _txtReason = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtReason, 10.5f);
        _txtReason.CueHint.CueHintText = "سبب المرتجع…";
        _txtReason.RightToLeft = RightToLeft.Yes;
        var reasonHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = AppTheme.InputHeight(10.5f) + 16,
            Padding = new Padding(16, 4, 16, 8),
            BackColor = Color.White
        };
        reasonHost.Controls.Add(_txtReason);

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
        _grid.CellEndEdit += (_, e) =>
        {
            if (_loading || e.RowIndex < 0 || e.RowIndex >= _edits.Count)
                return;
            ReadRow(e.RowIndex);
            RefreshPreview();
        };

        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        AppTheme.StyleCombo(_cmbMethod, 10.5f);
        _cmbMethod.Items.AddRange(new object[] { "—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى" });
        _cmbMethod.SelectedIndex = 0;
        _cmbMethod.SelectedIndexChanged += (_, _) =>
        {
            if (!_loading)
                RefreshPreview();
        };

        _lblPreview = new Label
        {
            Dock = DockStyle.Fill,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        var methodCaption = new Label
        {
            AutoSize = true,
            Text = "\u200Fطريقة الرد",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            RightToLeft = RightToLeft.No
        };
        var previewHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 168,
            BackColor = Color.White,
            Padding = new Padding(16, 8, 16, 8)
        };
        var methodRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.White,
            Padding = new Padding(0, 8, 0, 0)
        };
        methodRow.Controls.Add(methodCaption);
        methodRow.Controls.Add(_cmbMethod);
        previewHost.Controls.Add(methodRow);
        previewHost.Controls.Add(_lblPreview);

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10),
            RightToLeft = RightToLeft.No
        };
        var btnClose = new KryptonButton { Text = "إغلاق" };
        AppTheme.StyleSuccessButton(_btnPost, 10.5f);
        AppTheme.StyleSecondaryButton(btnClose, 10.5f);
        btnClose.DialogResult = DialogResult.Cancel;
        _btnPost.Click += (_, _) => RequestPost();
        footer.Controls.Add(_btnPost);
        footer.Controls.Add(btnClose);
        footer.Resize += (_, _) => LayoutFooter(footer, btnClose);
        CancelButton = btnClose;

        var host = AppTheme.ClientHost(this);
        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        gridHost.Controls.Add(_grid);
        host.Controls.Add(gridHost);
        host.Controls.Add(previewHost);
        host.Controls.Add(reasonHost);
        host.Controls.Add(hint);
        host.Controls.Add(_lblHeader);
        host.Controls.Add(footer);

        BindWorkspace();
        _loading = false;
        RefreshPreview();
        ApplyAccess();
        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            LayoutFooter(footer, btnClose);
        };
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
        _grid.Rows[index].Cells["Resellable"].Value = resellable.ToString(CultureInfo.InvariantCulture);
        _grid.Rows[index].Cells["WriteOff"].Value = writeOff.ToString(CultureInfo.InvariantCulture);
        if (reasonDisplay is not null)
            _grid.Rows[index].Cells["Reason"].Value = reasonDisplay;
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

        LastConfirmation = BuildSummary(calculation);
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
            _lblPreview.Text = "\u200F" + StatusMessage;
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
            _lblHeader.Text = "\u200F" + SaleVoidRules.NotFoundMessage;
            return;
        }

        var sale = _workspace.Sale;
        var customer = string.IsNullOrWhiteSpace(sale.CustomerName) ? "عميل نقدي" : sale.CustomerName;
        _lblHeader.Text =
            "\u200F" + $"فاتورة {sale.InvoiceNumber} · {UtcClock.FormatLocalDateTime(sale.SaleDateUtc)}\n{customer}";

        var cur = _services.CurrentSettings.CurrencySymbol;
        foreach (var line in _workspace.Lines)
        {
            _edits.Add(new LineEdit { Line = line, ReasonDisplay = "—" });
            _grid.Rows.Add(
                line.MedicineArabicName,
                string.IsNullOrWhiteSpace(line.BatchNumber) ? "—" : line.BatchNumber,
                string.IsNullOrWhiteSpace(line.ExpiryDate) ? "—" : line.ExpiryDate,
                SoldLabel(line),
                $"{line.PreviouslyReturnedQuantity} حبة",
                $"{line.RemainingQuantity} حبة",
                Money.Format(line.UnitPriceMinor, cur),
                Money.Format(line.LineTotalMinor, cur),
                "0",
                "0",
                "—");
        }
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
        if (!string.IsNullOrEmpty(StatusMessage) && string.IsNullOrEmpty(PreviewError))
            _lblPreview.Text = "\u200F" + StatusMessage + "\n" + _lblPreview.Text.TrimStart('\u200F');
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
        var error = string.IsNullOrEmpty(PreviewError) ? "" : PreviewError + "\n";
        _lblPreview.Text =
            "\u200F" + error +
            $"قيمة البضاعة: {Money.Format(PreviewMerchandiseMinor, cur)}\n" +
            $"إلغاء الدين: {Money.Format(PreviewDebtMinor, cur)}\n" +
            $"المبلغ المرتجع: {Money.Format(PreviewRefundMinor, cur)}\n" +
            "يُلغى دين العميل أولاً، ولا يُرد إلا ما يتبقى بعد إلغاء الدين.";
        _cmbMethod.Enabled = CanPost && PreviewRefundMinor > 0;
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
        for (var i = 0; i < _edits.Count; i++)
        {
            if (!ReadRow(i))
            {
                error = "أدخل كمية صحيحة.";
                return false;
            }
        }

        return true;
    }

    private bool ReadRow(int index)
    {
        var row = _grid.Rows[index];
        if (!TryParseQty(row.Cells["Resellable"].Value, out var resellable)
            || !TryParseQty(row.Cells["WriteOff"].Value, out var writeOff))
            return false;
        _edits[index].Resellable = resellable;
        _edits[index].WriteOff = writeOff;
        _edits[index].ReasonDisplay = Convert.ToString(row.Cells["Reason"].Value);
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
            _services.CurrentUser?.FullName);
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

    private static void LayoutFooter(Panel footer, KryptonButton close)
    {
        const int h = 40;
        Fit(footer, close, h, 110);
        var post = footer.Controls.OfType<KryptonButton>().First(button => button != close);
        Fit(footer, post, h, 160);
        close.Top = post.Top = footer.Padding.Top;
        post.Left = footer.ClientSize.Width - footer.Padding.Right - post.Width;
        close.Left = post.Left - 8 - close.Width;
    }

    private static void Fit(Control parent, KryptonButton button, int height, int minWidth)
    {
        _ = parent;
        var font = button.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(button.Text, font).Width;
        button.Size = new Size(Math.Max(minWidth, textW + 36), height);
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
