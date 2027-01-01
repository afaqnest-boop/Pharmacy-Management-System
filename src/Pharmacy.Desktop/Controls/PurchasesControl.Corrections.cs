using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Controls;

/// <summary>Editing a line before saving, and correcting a saved invoice through an editable copy.</summary>
public sealed partial class PurchasesControl
{
    private const string AddLineText = "+ إضافة للفاتورة";
    private const string SaveLineText = "حفظ السطر";
    private const string PendingLineMessage = "يوجد سطر قيد التعديل. اضغط «حفظ السطر» أو «إلغاء التعديل» أولاً.";

    private readonly KryptonButton _btnAddLine = new() { Text = AddLineText };
    private readonly KryptonButton _btnEditDraft = new() { Text = "تعديل السطر", Enabled = false, Margin = new Padding(8, 0, 0, 0) };
    private readonly Panel _correctionBar = new() { Dock = DockStyle.Top, Visible = false };
    private readonly Label _lblCorrection = new();
    /// <summary>The line being edited stays in the invoice until its new values replace it.</summary>
    private DraftPurchaseItem? _editingLine;
    private PurchaseCorrectionDraft? _correction;

    private void BuildCorrectionBar(int buttonHeight)
    {
        _correctionBar.Height = buttonHeight + 24;
        _correctionBar.BackColor = Color.FromArgb(255, 247, 224);
        _correctionBar.Padding = new Padding(12, 8, 12, 8);
        _correctionBar.RightToLeft = RightToLeft.No;
        _lblCorrection.Dock = DockStyle.Fill;
        _lblCorrection.Font = AppTheme.FontBold(10f);
        _lblCorrection.ForeColor = AppTheme.TextPrimary;
        _lblCorrection.BackColor = _correctionBar.BackColor;
        _lblCorrection.TextAlign = ContentAlignment.MiddleRight;
        _lblCorrection.RightToLeft = RightToLeft.No;
        var cancel = new KryptonButton { Text = "ترك التصحيح", Dock = DockStyle.Left };
        AppTheme.StyleSecondaryButton(cancel, 9.5f);
        FitActionButton(cancel, buttonHeight, 130);
        cancel.Click += (_, _) => ClearDraft();
        _correctionBar.Controls.Add(_lblCorrection);
        _correctionBar.Controls.Add(cancel);
    }

    private DraftPurchaseItem? SelectedDraftItem()
    {
        if (_gridDraft.SelectedRows.Count == 0) return null;
        var index = _draftPager.AbsoluteIndex(_gridDraft.SelectedRows[0].Index);
        return index >= 0 && index < _draftItems.Count ? _draftItems[index] : null;
    }

    private void ToggleLineEdit()
    {
        if (_editingLine is not null)
            EndLineEdit();
        else if (SelectedDraftItem() is { } item)
            BeginLineEdit(item);
    }

    private void BeginLineEdit(DraftPurchaseItem item)
    {
        FillMedicineItems(_medicineChoices);
        var choice = _medicineChoices.FirstOrDefault(c => c.Medicine.Id == item.MedicineId);
        if (choice is not null)
        {
            _fillingMedicines = true;
            try { _cmbMedicine.SelectedItem = choice; }
            finally { _fillingMedicines = false; }
            OnMedicineOrPackChanged(reloadUnits: true);
        }

        var mixed = item.Breakdown is { Count: > 0 };
        var (unitName, factor) = mixed ? (item.PriceUnitName, item.PriceUnitFactor) : (item.PackagingUnitNameAr, item.PackagingFactor);
        var unit = _packUnits.FindIndex(u => u.UnitNameAr == unitName && u.FactorToBase == factor);
        if (choice is null || unit < 0)
        {
            AppTheme.ShowRtlMessage(this, "تغيّر هذا الدواء أو وحداته منذ إدخال السطر. احذف السطر وأضفه من جديد.", "تنبيه",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _cmbPackUnit.SelectedIndex = unit;
        if (mixed)
            SetComposite(item.Breakdown!, item.Quantity);
        else
        {
            ClearComposite();
            _numQty.Value = ClampTo(_numQty, item.Quantity);
        }
        var free = item.FreeQuantity * item.FreeUnitFactor;
        _numFree.Value = ClampTo(_numFree, free / factor);
        _exactFreeBase = free % factor == 0 ? null : free;
        SetAmount(_numUnitCost, item.UnitCostMinor);
        SetAmount(_numSalePrice, item.UnitSalePriceMinor);
        _txtBatchNumber.Text = item.BatchNumber;
        if (DateTime.TryParseExact(item.ExpiryDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            _dtExpiry.Value = expiry;
        _editingLine = item;
        ShowLineEditState();
        UpdateEntryStatus();
    }

    private void EndLineEdit()
    {
        _editingLine = null;
        // An offer belongs to one line; carried over, it would stock goods that never came.
        _exactFreeBase = null;
        _numFree.Value = 0;
        ShowLineEditState();
    }

    private void ShowLineEditState()
    {
        _btnAddLine.Values.Text = _editingLine is null ? AddLineText : SaveLineText;
        _btnEditDraft.Values.Text = _editingLine is null ? "تعديل السطر" : "إلغاء التعديل";
        UpdateDraftActionButtons();
    }

    /// <summary>Invoices settled in full may exceed the field's usual limit; a saved amount is never cut to fit it.</summary>
    private static void SetAmount(KryptonNumericUpDown field, long minor)
    {
        var value = Money.ToDecimal(minor);
        if (value > field.Maximum)
            field.Maximum = value;
        field.Value = value;
    }

    private PurchaseCorrectionMedicine CorrectionMedicine(string medicineId) => new(
        PackagingUnitRules.BaseDisplayName(_services.MedicineUnits.ListForMedicine(medicineId).Select(u => (u.UnitNameAr, u.FactorToBase))),
        _services.Medicines.GetById(medicineId)?.SalePriceMinor ?? 0);

    /// <summary>Opens an editable copy of the invoice. The original changes only when the copy is saved.</summary>
    public bool StartCorrection(string purchaseId)
    {
        PurchaseCorrectionDraft draft;
        try
        {
            draft = _services.PurchaseReceiving.PrepareCorrection(purchaseId, CorrectionMedicine);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر التصحيح", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (_draftItems.Count > 0 && AppTheme.ShowRtlMessage(this,
                "في شاشة الإدخال فاتورة لم تُحفظ بعد. هل تريد تركها وفتح التصحيح مكانها؟", "تأكيد",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return false;

        ClearDraft();
        var currency = -1;
        if (draft.CurrencyCode is not null)
        {
            currency = _currencies.ToList().FindIndex(c => CurrencyCatalog.Same(c.Symbol, draft.CurrencyCode));
            if (currency < 0)
            {
                AppTheme.ShowRtlMessage(this, $"عملة الفاتورة ({draft.CurrencyCode}) غير موجودة في الإعدادات. أضفها أولاً ثم أعد التصحيح.",
                    "تعذر التصحيح", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        var supplier = _supplierChoices.FirstOrDefault(c => c.Supplier?.Id == draft.SupplierId);
        _cmbSupplier.SelectedItem = supplier ?? _supplierChoices[0];

        _cmbCurrency.SelectedIndex = currency + 1;
        if (currency >= 0)
            _numRate.Value = draft.ExchangeRate;

        _txtSupplierRef.Text = draft.SupplierInvoiceRef ?? "";
        _txtNotes.Text = draft.Notes;
        foreach (var line in draft.Lines)
        {
            _draftItems.Add(new DraftPurchaseItem
            {
                MedicineId = line.Item.MedicineId,
                MedicineName = line.MedicineName,
                BatchNumber = line.Item.BatchNumber,
                ExpiryDate = line.Item.ExpiryDate,
                Quantity = line.Item.Quantity,
                FreeQuantity = line.Item.FreeQuantity,
                FreeUnitFactor = line.Item.FreeUnitFactor,
                BaseUnitName = CorrectionMedicine(line.Item.MedicineId).BaseUnitName,
                UnitCostMinor = line.Item.UnitCostMinor,
                UnitSalePriceMinor = line.Item.UnitSalePriceMinor,
                PackagingUnitNameAr = line.Item.PackagingUnitNameAr ?? line.PriceUnitName,
                PackagingFactor = line.Item.PackagingFactor,
                PriceUnitFactor = line.Item.PriceUnitFactor,
                PriceUnitName = line.PriceUnitName,
                Breakdown = line.Breakdown
            });
        }
        SetAmount(_numDiscount, draft.DiscountMinor);
        SetPaymentMethod(draft.PaymentMethod);
        SetAmount(_numPaid, draft.PaidMinor);
        RenderDraft();
        SelectAccount(draft.FinancialAccountId);

        _correction = draft;
        _lblCorrection.Text = RtlLine(
            $"تصحيح الفاتورة {draft.InvoiceNumber}: بعد الحفظ ترجع كمياتها القديمة وتحل محلها فاتورة جديدة."
            + (draft.KeptMedicines.Count > 0
                ? $"\nتبقى في الفاتورة القديمة كميات بيعت أو اختلطت بمخزون آخر من: {string.Join("، ", draft.KeptMedicines)}."
                : ""));
        _correctionBar.Visible = true;
        _tabs.SelectPage(0);
        return true;
    }

    private void SetPaymentMethod(string? method) =>
        _cmbPaymentMethod.SelectedIndex = method switch
        {
            PaymentMethods.Card => 1,
            PaymentMethods.BankTransfer => 2,
            PaymentMethods.Other => 3,
            _ => 0
        };

    private void SelectAccount(string? financialAccountId)
    {
        var index = _accounts.FindIndex(a => a.Id == financialAccountId);
        if (index >= 0)
            _cmbAccount.SelectedIndex = index;
    }

    private void ClearDraft()
    {
        _correction = null;
        _correctionBar.Visible = false;
        EndLineEdit();
        _draftItems.Clear();
        _txtSupplierRef.Clear();
        _txtNotes.Clear();
        _numDiscount.Value = 0;
        _numPaid.Value = 0;
        _cmbCurrency.SelectedIndex = 0;
        if (_supplierChoices.Count > 0)
            _cmbSupplier.SelectedItem = _supplierChoices[0];
        _clientRequestId = Guid.NewGuid().ToString("D");
        RenderDraft();
    }

    public bool IsCorrectingForTests => _correction is not null;

    public string CorrectionTextForTests => StripBidiMarks(_lblCorrection.Text);

    public PurchaseLogPanel LogForTests => _log;

    public void EditDraftLineForTests(int index) => BeginLineEdit(_draftItems[index]);

    public (decimal Discount, decimal Paid, string Notes) PaymentForTests => (_numDiscount.Value, _numPaid.Value, _txtNotes.Text);

    public Purchase SaveForTests(PurchasePaymentMode mode, DateTime? dueDate = null, long creditMinor = 0) =>
        PostDraft(BuildRequest(mode, ResolvedSupplier()?.Id, FinancialAccountId, null, dueDate, creditMinor));

    /// <summary>
    /// Credit held by the supplier in the invoice currency. A correction first gives back what the old invoice took from it.
    /// </summary>
    private long AvailableCredit(string? supplierId)
    {
        if (supplierId is null)
            return 0;
        var held = _services.Suppliers.GetById(supplierId)?.Credits
            .FirstOrDefault(c => ExchangeRules.SameCurrency(c.CurrencyCode, InvoiceCurrency))?.NativeMinor ?? 0;
        return held + (_correction is { } draft && draft.SupplierId == supplierId
            && ExchangeRules.SameCurrency(draft.CurrencyCode, InvoiceCurrency) ? draft.SupplierCreditMinor : 0);
    }

    private Supplier? ResolvedSupplier() => TryResolveSupplier(out var supplier) ? supplier : null;

    private PurchaseCreateRequest BuildRequest(PurchasePaymentMode mode, string? supplierId, string? accountId, long? paidFromAccount, DateTime? dueDate, long creditMinor) => new()
    {
        DueDate = dueDate,
        CurrencyCode = InvoiceCurrency,
        ExchangeRate = _numRate.Value,
        PaidFromAccountMinor = paidFromAccount,
        SupplierCreditMinor = creditMinor,
        SupplierId = supplierId,
        SupplierInvoiceRef = _txtSupplierRef.Text.Trim(),
        Notes = _txtNotes.Text.Trim(),
        RecordedByUserId = _services.RequireUserId(),
        DiscountMinor = Money.FromDecimal(_numDiscount.Value),
        PaidAmountMinor = Money.FromDecimal(_numPaid.Value),
        PaymentMode = mode,
        PaymentMethod = PaymentMethodCode(),
        FinancialAccountId = accountId,
        ClientRequestId = _clientRequestId,
        Items = _draftItems.Select(d => d.ToRequest()).ToList()
    };

    private Purchase PostDraft(PurchaseCreateRequest request) =>
        _correction is null
            ? _services.PurchaseReceiving.Receive(request)
            : _services.PurchaseReceiving.Correct(_correction, request);
}
