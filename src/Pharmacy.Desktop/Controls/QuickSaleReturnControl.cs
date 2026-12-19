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

namespace Pharmacy.Desktop.Controls;

public sealed class QuickSaleReturnControl : UserControl, IRefreshableScreen
{
    private readonly AppServices _services;
    private readonly List<LineEdit> _lines = [];
    private readonly List<QuickSaleReturnMedicineOption> _results = [];
    private readonly KryptonTextBox _txtSearch;
    private readonly KryptonDataGridView _gridResults;
    private readonly KryptonDataGridView _gridLines;
    private readonly KryptonTextBox _txtReason;
    private readonly KryptonComboBox _cmbMethod;
    private readonly KryptonCheckBox _chkDebt;
    private readonly KryptonTextBox _txtCustomerSearch;
    private readonly KryptonDataGridView _gridCustomerResults;
    private readonly Panel _customerResultsHost;
    private readonly List<Customer> _customerMatches = [];
    private Customer? _selectedCustomer;
    private readonly KryptonButton _btnPost = new() { Text = "تسجيل المرتجع" };
    private readonly Label _lblPreview;
    private string _clientRequestId = Guid.NewGuid().ToString("D");
    private bool _loading;
    private bool _busy;
    private bool _posted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ClientRequestId => _clientRequestId;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanPost => IsActiveAdmin && !_posted;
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
    public bool ApplyDebtCancellation
    {
        get => _chkDebt.Checked;
        set => _chkDebt.Checked = value;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedCustomerId => _selectedCustomer?.Id;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedCustomerName => _selectedCustomer?.Name;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CustomerMatchCount => _customerMatches.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewMerchandiseMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewDebtMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewRefundMinor { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long PreviewRemainingDebtMinor { get; private set; }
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
    public Func<string, bool>? ConfirmForTests { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ResultCount => _results.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LineCount => _lines.Count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LinesGridHeight => _gridLines.Height;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PriceColumnReadOnly => _gridLines.Columns["Price"]?.ReadOnly ?? false;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PreviewText => _lblPreview.Text;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PreviewLabelHeight => _lblPreview.Height;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PreviewPreferredHeight => TextRenderer.MeasureText(
        _lblPreview.Text.Replace("\u200F", "", StringComparison.Ordinal),
        _lblPreview.Font,
        new Size(Math.Max(200, _lblPreview.Width), int.MaxValue),
        TextFormatFlags.RightToLeft | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;

    public QuickSaleReturnControl(AppServices services)
    {
        _services = services;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        RightToLeft = RightToLeft.No;
        Font = AppTheme.FontRegular(10f);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 72,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            Padding = new Padding(16, 8, 16, 8),
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true,
            Text = "\u200Fابحث بالاسم أو امسح الباركود. الكميات بالوحدة الأساسية (حبة). سعر الرد يُحسب من البيع الأصلي ولا يمكن تعديله. يُرجع فقط من المبيعات المدفوعة بالكامل. خصم الدين اختياري ويتطلب اختيار العميل."
        };

        _txtSearch = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtSearch, 10.5f);
        _txtSearch.CueHint.CueHintText = "اسم الدواء أو الباركود";
        _txtSearch.RightToLeft = RightToLeft.Yes;
        _txtSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            SearchOrScan();
        };
        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = AppTheme.InputHeight(10.5f) + 16,
            Padding = new Padding(16, 4, 16, 8),
            BackColor = Color.White
        };
        searchHost.Controls.Add(_txtSearch);

        _gridResults = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_gridResults);
        _gridResults.RightToLeft = RightToLeft.Yes;
        _gridResults.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridResults.MultiSelect = false;
        AddResultColumn("Name", "الصنف", 50);
        AddResultColumn("Barcode", "الباركود", 25);
        AddResultColumn("Remaining", "المتبقي القابل للإرجاع", 25);
        _gridResults.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                AddSelectedResult();
        };
        _gridResults.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                AddSelectedResult();
            }
        };

        var resultsHost = new Panel { Dock = DockStyle.Top, Height = 128, Padding = new Padding(12, 0, 12, 8), BackColor = Color.White };
        resultsHost.Controls.Add(_gridResults);

        _gridLines = new KryptonDataGridView { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(_gridLines);
        _gridLines.RightToLeft = RightToLeft.Yes;
        _gridLines.ReadOnly = false;
        _gridLines.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _gridLines.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        AddLineColumn("Name", "الصنف", 18, true);
        AddLineColumn("Remaining", "المتبقي", 10, true);
        AddLineColumn("Resellable", "قابلة للبيع", 10, false);
        AddLineColumn("WriteOff", "غير قابلة للبيع", 12, false);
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
        _gridLines.Columns.Add(reason);
        AddLineColumn("Price", "قيمة الرد", 14, true);
        _gridLines.DataError += (_, e) => { e.ThrowException = false; };
        _gridLines.CellEndEdit += (_, _) =>
        {
            if (_loading)
                return;
            ReadLines();
            RefreshPreview();
        };

        _txtReason = new KryptonTextBox { Dock = DockStyle.Fill };
        AppTheme.StyleTextBox(_txtReason, 10.5f);
        _txtReason.CueHint.CueHintText = "سبب المرتجع…";
        _txtReason.RightToLeft = RightToLeft.Yes;
        var reasonHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = AppTheme.InputHeight(10.5f) + 16,
            Padding = new Padding(16, 4, 16, 8),
            BackColor = Color.White
        };
        reasonHost.Controls.Add(_txtReason);

        _chkDebt = new KryptonCheckBox
        {
            Text = "",
            AutoSize = false,
            Width = 28,
            Height = 28,
            Checked = false
        };
        AppTheme.StyleCheck(_chkDebt, 10.5f);
        var debtCaption = new Label
        {
            AutoSize = false,
            Width = 320,
            Height = 36,
            Text = "\u200Fخصم قيمة المرتجع من ديون العميل",
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true,
            Cursor = Cursors.Hand
        };
        debtCaption.Click += (_, _) =>
        {
            if (_chkDebt.Enabled)
                _chkDebt.Checked = !_chkDebt.Checked;
        };
        _txtCustomerSearch = new KryptonTextBox { Width = 280, Enabled = false };
        AppTheme.StyleTextBox(_txtCustomerSearch, 10.5f);
        _txtCustomerSearch.CueHint.CueHintText = "ابحث باسم العميل أو الهاتف";
        _txtCustomerSearch.RightToLeft = RightToLeft.Yes;
        _txtCustomerSearch.TextChanged += (_, _) =>
        {
            if (_loading)
                return;
            if (_selectedCustomer is not null
                && !string.Equals(_txtCustomerSearch.Text.Trim(), _selectedCustomer.Name, StringComparison.Ordinal))
            {
                _selectedCustomer = null;
            }
            SearchCustomers();
            RefreshPreview();
        };
        _txtCustomerSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_customerMatches.Count > 0)
                SelectCustomerMatch(0);
        };
        _chkDebt.CheckedChanged += (_, _) =>
        {
            var enabled = CanPost && _chkDebt.Checked;
            _txtCustomerSearch.Enabled = enabled;
            if (!enabled)
                HideCustomerResults();
            if (!_loading)
                RefreshPreview();
        };

        _gridCustomerResults = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(_gridCustomerResults);
        _gridCustomerResults.RightToLeft = RightToLeft.Yes;
        _gridCustomerResults.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _gridCustomerResults.MultiSelect = false;
        AddCustomerResultColumn("Name", "العميل", 45);
        AddCustomerResultColumn("Phone", "الهاتف", 30);
        AddCustomerResultColumn("Balance", "الدين", 25);
        _gridCustomerResults.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                SelectCustomerMatch(e.RowIndex);
        };
        _gridCustomerResults.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _gridCustomerResults.CurrentRow is not null)
            {
                e.Handled = true;
                SelectCustomerMatch(_gridCustomerResults.CurrentRow.Index);
            }
        };
        _customerResultsHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 0,
            Visible = false,
            Padding = new Padding(12, 0, 12, 8),
            BackColor = Color.White
        };
        _customerResultsHost.Controls.Add(_gridCustomerResults);

        var debtHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 50,
            Padding = new Padding(16, 4, 16, 4),
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        debtHost.Controls.Add(debtCaption);
        debtHost.Controls.Add(_chkDebt);
        debtHost.Controls.Add(_txtCustomerSearch);
        debtHost.Resize += (_, _) => LayoutDebtRow(debtHost, debtCaption);

        _cmbMethod = new KryptonComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        AppTheme.StyleCombo(_cmbMethod, 10.5f);
        _cmbMethod.Items.AddRange(["—", "نقدي", "بطاقة", "تحويل بنكي", "أخرى"]);
        _cmbMethod.SelectedIndex = 0;
        _cmbMethod.SelectedIndexChanged += (_, _) =>
        {
            if (!_loading)
                RefreshPreview();
        };

        _lblPreview = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Font = AppTheme.FontRegular(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.TopRight,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true
        };
        var methodCaption = new Label
        {
            AutoSize = false,
            Width = 140,
            Height = 36,
            Text = "\u200Fطريقة الرد",
            Font = AppTheme.FontBold(10.5f),
            ForeColor = AppTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.No,
            UseCompatibleTextRendering = true
        };
        var previewHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 168,
            BackColor = Color.White,
            Padding = new Padding(16, 8, 16, 8)
        };
        var methodRow = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            BackColor = Color.White,
            RightToLeft = RightToLeft.No
        };
        methodRow.Controls.Add(methodCaption);
        methodRow.Controls.Add(_cmbMethod);
        methodRow.Resize += (_, _) => LayoutMethodRow(methodRow, methodCaption);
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
        AppTheme.StyleSuccessButton(_btnPost, 10.5f);
        _btnPost.Click += (_, _) => RequestPost();
        footer.Controls.Add(_btnPost);
        footer.Resize += (_, _) => LayoutFooter(footer);

        var linesHost = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 0, 12, 8),
            BackColor = Color.White,
            MinimumSize = new Size(0, 160)
        };
        linesHost.Controls.Add(_gridLines);
        Controls.Add(linesHost);
        Controls.Add(previewHost);
        Controls.Add(debtHost);
        Controls.Add(_customerResultsHost);
        Controls.Add(reasonHost);
        Controls.Add(resultsHost);
        Controls.Add(searchHost);
        Controls.Add(hint);
        Controls.Add(footer);

        ApplyAccess();
        RefreshPreview();
        HandleCreated += (_, _) => LayoutWorkspace(hint, methodRow, methodCaption, debtHost, debtCaption, footer);
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
                return;
            LayoutWorkspace(hint, methodRow, methodCaption, debtHost, debtCaption, footer);
            FocusSearch();
        };
    }

    public void RefreshData()
    {
        ApplyAccess();
        RefreshPreview();
        FocusSearch();
    }

    public void FocusSearch()
    {
        if (IsHandleCreated && Visible)
            _txtSearch.Focus();
    }

    public void Search(string text)
    {
        _txtSearch.Text = text ?? "";
        SearchOrScan();
    }

    public void AddMedicine(string medicineId)
    {
        var option = _results.FirstOrDefault(item => item.MedicineId == medicineId)
            ?? _services.SalesCheckout.SearchQuickReturnMedicines(null).FirstOrDefault(item => item.MedicineId == medicineId);
        if (option is null)
            throw new ArgumentException("الدواء غير موجود في المبيعات.");
        AddOption(option);
    }

    public int Remaining(string medicineId) =>
        _lines.First(line => line.MedicineId == medicineId).RemainingQuantity;

    public void SetQuantities(string medicineId, int resellable, int writeOff, string? reasonDisplay = null)
    {
        var index = _lines.FindIndex(line => line.MedicineId == medicineId);
        if (index < 0)
            throw new ArgumentException("الدواء غير مضاف إلى المرتجع.");
        _loading = true;
        _lines[index].Resellable = resellable;
        _lines[index].WriteOff = writeOff;
        if (reasonDisplay is not null)
            _lines[index].ReasonDisplay = reasonDisplay;
        _gridLines.Rows[index].Cells["Resellable"].Value = resellable.ToString(CultureInfo.InvariantCulture);
        _gridLines.Rows[index].Cells["WriteOff"].Value = writeOff.ToString(CultureInfo.InvariantCulture);
        if (reasonDisplay is not null)
            _gridLines.Rows[index].Cells["Reason"].Value = reasonDisplay;
        _loading = false;
        RefreshPreview();
    }

    public void SearchCustomers(string text)
    {
        _txtCustomerSearch.Text = text ?? "";
        SearchCustomers();
    }

    public void SelectCustomer(string? customerId)
    {
        if (string.IsNullOrWhiteSpace(customerId))
        {
            ClearSelectedCustomer();
            return;
        }

        var customer = _services.Customers.GetById(customerId);
        if (customer is null || customer.DeletedAtUtc is not null)
        {
            ClearSelectedCustomer();
            return;
        }

        ApplySelectedCustomer(customer);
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

    public void RequestPost()
    {
        if (_busy || _posted)
            return;
        if (!CanPost)
        {
            Notify("ليست لديك صلاحية لهذه العملية.", "صلاحيات", MessageBoxIcon.Warning);
            return;
        }

        ReadLines();
        var requests = BuildRequests();
        if (requests.Count == 0)
        {
            Notify(SaleReturnRules.QuantityRequiredMessage, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReturnReason))
        {
            Notify(SalesRepository.QuickReturnReasonRequiredMessage, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        QuickSaleReturnCalculation calculation;
        try
        {
            calculation = _services.SalesCheckout.PreviewQuickSaleReturn(BuildRequest(requests, SelectedRefundMethodCode));
        }
        catch (Exception ex)
        {
            Notify(ex.Message, "مرتجع سريع", MessageBoxIcon.Warning);
            return;
        }

        var confirmation =
            $"قيمة المرتجع: {Money.Format(calculation.MerchandiseValueMinor, _services.CurrentSettings.CurrencySymbol)}\n" +
            $"المبلغ المخصوم من الدين: {Money.Format(calculation.DebtReliefMinor, _services.CurrentSettings.CurrencySymbol)}\n" +
            $"المبلغ النقدي المسترد: {Money.Format(calculation.RefundMinor, _services.CurrentSettings.CurrencySymbol)}\n" +
            $"الدين المتبقي: {Money.Format(calculation.RemainingDebtMinor, _services.CurrentSettings.CurrencySymbol)}";
        var accepted = ConfirmForTests?.Invoke(confirmation)
            ?? AppTheme.ShowRtlMessage(this, confirmation, "تأكيد المرتجع السريع",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        if (!accepted)
            return;

        _busy = true;
        _btnPost.Enabled = false;
        try
        {
            var saved = _services.SalesCheckout.PostQuickSaleReturn(BuildRequest(requests, calculation.RefundMinor > 0 ? calculation.RefundMethod : null));
            _posted = true;
            PostedReturnNumber = saved.ReturnNumber;
            var customerName = string.IsNullOrWhiteSpace(saved.CustomerId)
                ? null
                : _services.Customers.GetById(saved.CustomerId)?.Name;
            var remainingDebt = string.IsNullOrWhiteSpace(saved.CustomerId)
                ? 0
                : _services.CustomerAccounts.GetAccount(saved.CustomerId).Customer.BalanceMinor;
            PostedReceipt = ReturnReceiptDocument.FromQuick(saved, _services.CurrentUser?.FullName, customerName, remainingDebt);
            StatusMessage = $"تم تسجيل المرتجع {saved.ReturnNumber}";
            _lblPreview.Text = "\u200F" + StatusMessage;
            if (ConfirmForTests is null)
            {
                AppTheme.ShowRtlMessage(this, StatusMessage, "مرتجع سريع", MessageBoxButtons.OK, MessageBoxIcon.Information);
                var print = AppTheme.ShowRtlMessage(this, "طباعة سند المرتجع؟", "سند مرتجع سريع",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (print == DialogResult.Yes)
                    ReceiptPrinter.PrintOrPreviewReturn(PostedReceipt, _services.CurrentSettings, previewOnly: false, this);
                ResetWorkspace();
            }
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

    private void ResetWorkspace()
    {
        _loading = true;
        _posted = false;
        _clientRequestId = Guid.NewGuid().ToString("D");
        _lines.Clear();
        _results.Clear();
        _gridLines.Rows.Clear();
        _gridResults.Rows.Clear();
        _txtSearch.Clear();
        _txtReason.Clear();
        _cmbMethod.SelectedIndex = 0;
        _chkDebt.Checked = false;
        _selectedCustomer = null;
        _txtCustomerSearch.Clear();
        HideCustomerResults();
        _loading = false;
        ApplyAccess();
        RefreshPreview();
        FocusSearch();
    }

    private void LayoutWorkspace(Label hint, Panel methodRow, Label methodCaption, Panel debtHost, Label debtCaption, Panel footer)
    {
        hint.UseCompatibleTextRendering = true;
        _lblPreview.UseCompatibleTextRendering = true;
        methodCaption.UseCompatibleTextRendering = true;
        debtCaption.UseCompatibleTextRendering = true;
        LayoutMethodRow(methodRow, methodCaption);
        LayoutDebtRow(debtHost, debtCaption);
        LayoutFooter(footer);
    }

    private void SearchOrScan()
    {
        var text = _txtSearch.Text.Trim();
        var exact = string.IsNullOrWhiteSpace(text) ? null : _services.SalesCheckout.FindQuickReturnMedicineByBarcode(text);
        _results.Clear();
        _gridResults.Rows.Clear();
        if (exact is not null)
        {
            AddOption(exact);
            _txtSearch.Clear();
            return;
        }

        _results.AddRange(_services.SalesCheckout.SearchQuickReturnMedicines(text));
        foreach (var option in _results)
        {
            _gridResults.Rows.Add(
                option.ArabicName,
                string.IsNullOrWhiteSpace(option.Barcode) ? "—" : option.Barcode,
                $"{option.RemainingQuantity} حبة");
        }
    }

    private void AddSelectedResult()
    {
        if (_gridResults.CurrentRow is null)
            return;
        var index = _gridResults.CurrentRow.Index;
        if (index < 0 || index >= _results.Count)
            return;
        AddOption(_results[index]);
    }

    private void AddOption(QuickSaleReturnMedicineOption option)
    {
        if (_lines.Any(line => line.MedicineId == option.MedicineId))
            return;
        _lines.Add(new LineEdit
        {
            MedicineId = option.MedicineId,
            ArabicName = option.ArabicName,
            RemainingQuantity = option.RemainingQuantity,
            ReasonDisplay = "—"
        });
        _gridLines.Rows.Add(option.ArabicName, $"{option.RemainingQuantity} حبة", "0", "0", "—", "—");
        RefreshPreview();
    }

    private void ApplyAccess()
    {
        var editable = CanPost;
        _gridLines.ReadOnly = !editable;
        _txtReason.Enabled = editable;
        _chkDebt.Enabled = editable;
        _txtCustomerSearch.Enabled = editable && _chkDebt.Checked;
        _btnPost.Enabled = editable;
        if (!IsActiveAdmin)
            StatusMessage = "يمكن عرض المرتجع السريع. تسجيل المرتجع متاح للمدير النشط فقط.";
    }

    private void RefreshPreview()
    {
        PreviewMerchandiseMinor = 0;
        PreviewDebtMinor = 0;
        PreviewRefundMinor = 0;
        PreviewRemainingDebtMinor = 0;
        PreviewError = null;
        RefundMethodRequired = false;
        ReadLines();
        var requests = BuildRequests();
        if (requests.Count == 0)
        {
            ShowPreview();
            return;
        }

        try
        {
            ApplyCalculation(_services.SalesCheckout.PreviewQuickSaleReturn(BuildRequest(requests, SelectedRefundMethodCode)), false, null);
        }
        catch (ArgumentException ex) when (ex.Message == SaleReturnRules.RefundMethodRequiredMessage)
        {
            try
            {
                var probe = _services.SalesCheckout.PreviewQuickSaleReturn(BuildRequest(requests, PaymentMethods.Cash));
                ApplyCalculation(probe, true, ex.Message);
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

    private void ApplyCalculation(QuickSaleReturnCalculation calculation, bool methodRequired, string? error)
    {
        PreviewMerchandiseMinor = calculation.MerchandiseValueMinor;
        PreviewDebtMinor = calculation.DebtReliefMinor;
        PreviewRefundMinor = calculation.RefundMinor;
        PreviewRemainingDebtMinor = calculation.RemainingDebtMinor;
        RefundMethodRequired = methodRequired || calculation.RefundMinor > 0 && SelectedRefundMethodCode is null;
        PreviewError = error;
        if (!methodRequired && calculation.RefundMinor == 0)
            RefundMethodRequired = false;

        var byMedicine = calculation.Items
            .GroupBy(item => item.MedicineId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.ValueMinor), StringComparer.Ordinal);
        var cur = _services.CurrentSettings.CurrencySymbol;
        for (var i = 0; i < _lines.Count; i++)
        {
            _gridLines.Rows[i].Cells["Price"].Value = byMedicine.TryGetValue(_lines[i].MedicineId, out var value)
                ? Money.Format(value, cur)
                : "—";
        }

        ShowPreview();
    }

    private void ShowPreview()
    {
        var cur = _services.CurrentSettings.CurrencySymbol;
        var error = string.IsNullOrEmpty(PreviewError) ? "" : PreviewError + "\n";
        var access = string.IsNullOrEmpty(StatusMessage) ? "" : StatusMessage + "\n";
        _lblPreview.Text =
            "\u200F" + access + error +
            $"قيمة المرتجع: {Money.Format(PreviewMerchandiseMinor, cur)}\n" +
            $"المبلغ المخصوم من الدين: {Money.Format(PreviewDebtMinor, cur)}\n" +
            $"المبلغ النقدي المسترد: {Money.Format(PreviewRefundMinor, cur)}\n" +
            $"الدين المتبقي: {Money.Format(PreviewRemainingDebtMinor, cur)}";
        _cmbMethod.Enabled = CanPost && PreviewRefundMinor > 0;
    }

    private void ReadLines()
    {
        if (_gridLines.IsHandleCreated)
        {
            if (_gridLines.IsCurrentCellDirty)
                _gridLines.CommitEdit(DataGridViewDataErrorContexts.Commit);
            if (_gridLines.IsCurrentCellInEditMode)
                _gridLines.EndEdit();
        }

        for (var i = 0; i < _lines.Count && i < _gridLines.Rows.Count; i++)
        {
            _lines[i].Resellable = ParseQty(_gridLines.Rows[i].Cells["Resellable"].Value);
            _lines[i].WriteOff = ParseQty(_gridLines.Rows[i].Cells["WriteOff"].Value);
            _lines[i].ReasonDisplay = Convert.ToString(_gridLines.Rows[i].Cells["Reason"].Value);
        }
    }

    private List<QuickSaleReturnMedicineRequest> BuildRequests()
    {
        var requests = new List<QuickSaleReturnMedicineRequest>();
        foreach (var line in _lines)
        {
            if (line.Resellable == 0 && line.WriteOff == 0)
                continue;
            requests.Add(new QuickSaleReturnMedicineRequest
            {
                MedicineId = line.MedicineId,
                ResellableQuantity = line.Resellable,
                WriteOffQuantity = line.WriteOff,
                WriteOffReason = line.WriteOff > 0 ? ReasonCode(line.ReasonDisplay) : null
            });
        }

        return requests;
    }

    private QuickSaleReturnRequest BuildRequest(List<QuickSaleReturnMedicineRequest> lines, string? method) => new()
    {
        ActingUserId = _services.CurrentUser?.Id ?? "",
        ClientRequestId = _clientRequestId,
        Reason = string.IsNullOrWhiteSpace(ReturnReason) ? "معاينة" : ReturnReason.Trim(),
        RefundMethod = method,
        ApplyDebtCancellation = ApplyDebtCancellation,
        CustomerId = ApplyDebtCancellation ? SelectedCustomerId : null,
        Lines = lines
    };

    private void SearchCustomers()
    {
        _customerMatches.Clear();
        _gridCustomerResults.Rows.Clear();
        var query = _txtCustomerSearch.Text.Trim();
        if (!_chkDebt.Checked || string.IsNullOrWhiteSpace(query) || _selectedCustomer is not null)
        {
            HideCustomerResults();
            return;
        }

        _customerMatches.AddRange(_services.CustomerAccounts.Search(query));
        foreach (var customer in _customerMatches)
        {
            _gridCustomerResults.Rows.Add(
                customer.Name,
                string.IsNullOrWhiteSpace(customer.Phone) ? "—" : customer.Phone,
                Money.Format(customer.BalanceMinor, _services.CurrentSettings.CurrencySymbol));
        }

        _customerResultsHost.Visible = _customerMatches.Count > 0;
        _customerResultsHost.Height = _customerMatches.Count > 0 ? 96 : 0;
    }

    private void SelectCustomerMatch(int index)
    {
        if (index < 0 || index >= _customerMatches.Count)
            return;
        ApplySelectedCustomer(_customerMatches[index]);
        RefreshPreview();
    }

    private void ApplySelectedCustomer(Customer customer)
    {
        _selectedCustomer = customer;
        _loading = true;
        _txtCustomerSearch.Text = customer.Name;
        _loading = false;
        HideCustomerResults();
    }

    private void ClearSelectedCustomer()
    {
        _selectedCustomer = null;
        _loading = true;
        _txtCustomerSearch.Clear();
        _loading = false;
        HideCustomerResults();
    }

    private void HideCustomerResults()
    {
        _customerMatches.Clear();
        _gridCustomerResults.Rows.Clear();
        _customerResultsHost.Visible = false;
        _customerResultsHost.Height = 0;
    }

    private void AddCustomerResultColumn(string name, string header, float weight)
    {
        var index = _gridCustomerResults.Columns.Add(name, header);
        _gridCustomerResults.Columns[index].FillWeight = weight;
        _gridCustomerResults.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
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

    private void AddResultColumn(string name, string header, float weight)
    {
        var index = _gridResults.Columns.Add(name, header);
        _gridResults.Columns[index].FillWeight = weight;
        _gridResults.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void AddLineColumn(string name, string header, float weight, bool readOnly)
    {
        var index = _gridLines.Columns.Add(name, header);
        var column = _gridLines.Columns[index];
        column.FillWeight = weight;
        column.ReadOnly = readOnly;
        column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void LayoutDebtRow(Panel host, Label caption)
    {
        var top = Math.Max(4, (host.ClientSize.Height - 36) / 2);
        _chkDebt.Size = new Size(28, 28);
        _chkDebt.Top = top + 4;
        _chkDebt.Left = host.ClientSize.Width - host.Padding.Right - _chkDebt.Width;

        var captionWidth = Math.Max(320, TextRenderer.MeasureText(caption.Text.Replace("\u200F", "", StringComparison.Ordinal), caption.Font).Width + 12);
        caption.Size = new Size(captionWidth, 36);
        caption.Top = top;
        caption.Left = _chkDebt.Left - 8 - caption.Width;

        _txtCustomerSearch.Width = 280;
        _txtCustomerSearch.Top = top + 2;
        _txtCustomerSearch.Left = Math.Max(host.Padding.Left, caption.Left - 16 - _txtCustomerSearch.Width);
    }

    private void LayoutMethodRow(Panel host, Label caption)
    {
        caption.Size = new Size(140, 36);
        caption.Top = Math.Max(4, (host.ClientSize.Height - caption.Height) / 2);
        caption.Left = host.ClientSize.Width - caption.Width;
        _cmbMethod.Width = 180;
        _cmbMethod.Top = caption.Top + 2;
        _cmbMethod.Left = caption.Left - 8 - _cmbMethod.Width;
    }

    private void LayoutFooter(Panel footer)
    {
        const int h = 40;
        Fit(_btnPost, h, 160);
        _btnPost.Top = footer.Padding.Top;
        _btnPost.Left = footer.ClientSize.Width - footer.Padding.Right - _btnPost.Width;
    }

    private static void Fit(KryptonButton button, int height, int minWidth)
    {
        var font = button.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10.5f);
        var textW = TextRenderer.MeasureText(button.Text, font).Width;
        button.Size = new Size(Math.Max(minWidth, textW + 36), height);
    }

    private static int ParseQty(object? value)
    {
        var text = Convert.ToString(value)?.Trim();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty) ? qty : 0;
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

    private sealed class LineEdit
    {
        public string MedicineId { get; init; } = string.Empty;
        public string ArabicName { get; init; } = string.Empty;
        public int RemainingQuantity { get; init; }
        public int Resellable;
        public int WriteOff;
        public string? ReasonDisplay;
    }
}
