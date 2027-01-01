using System.ComponentModel;
using System.Globalization;
using Krypton.Toolkit;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Catalog registration/edit dialog. A new medicine can also receive opening stock.
/// </summary>
public sealed class MedicineEditorForm : KryptonForm
{
    private readonly AppServices _services;
    private readonly Medicine? _existing;

    private readonly Panel _body = new ScrollKeepingPanel();

    /// <summary>Ready-made unit names offered in the units grid; any other name can still be typed.</summary>
    private static readonly string[] PresetUnitNames =
        [PackagingUnitNames.Pack, PackagingUnitNames.Carton, "شريط", "علبة", "أمبولة", "قارورة"];

    /// <summary>Ready choices for «أصغر وحدة بيع»; a custom name can be typed too.</summary>
    private static readonly string[] PresetBaseNames =
        [PackagingUnitNames.Base, PackagingUnitNames.Pack, "علبة", "أمبولة", "شريط", "قارورة"];
    private readonly Panel _footer = new();
    private readonly Label _lblSubtitle = new();
    private readonly Label _lblArabicName = new();
    private readonly Label _lblBarcode = new();
    private readonly Label _lblScientific = new();
    private readonly Label _lblCategory = new();
    private readonly Label _lblStrength = new();
    private readonly Label _lblUnit = new();
    private readonly Label _lblPurchase = new();
    private readonly Label _lblSale = new();
    private readonly Label _lblReorder = new();
    private readonly Label _lblUnits = new();
    private readonly Label _lblBaseUnit = new();
    private readonly KryptonComboBox _txtBaseUnit = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private string _lastBaseName = PackagingUnitNames.Base;
    private readonly Label _lblUnitsStatus = new();
    private readonly Label _lblPackHint = new();
    private readonly Label _lblHint = new();
    private readonly Label _lblOpeningQty = new();
    private readonly Label _lblBatch = new();
    private readonly Label _lblExpiry = new();
    private readonly KryptonNumericUpDown _numOpeningQty = new();
    private readonly KryptonTextBox _txtBatch = new();
    private readonly WesternDateField _dtExpiry = new();
    private readonly KryptonTextBox _txtBarcode = new();
    private readonly KryptonTextBox _txtArabicName = new();
    private readonly KryptonTextBox _txtScientific = new();
    private readonly KryptonTextBox _txtCategory = new();
    private readonly KryptonTextBox _txtStrength = new();
    private readonly KryptonTextBox _txtUnit = new();
    private readonly KryptonNumericUpDown _numPurchasePrice = new();
    private readonly KryptonNumericUpDown _numSalePrice = new();
    private readonly KryptonNumericUpDown _numReorder = new();
    private readonly KryptonDataGridView _gridUnits = new();
    private bool _refreshingUnits;
    private string _nameBeforeEdit = "";
    private readonly KryptonButton _btnSave = new() { Text = "حفظ الدواء" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    public Medicine? SavedMedicine { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SuppressDialogsForTests { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? LastErrorForTests { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SubtitleForTests => _lblSubtitle.Text.Trim('\u200F');

    public MedicineEditorForm(AppServices services, Medicine? existing = null)
    {
        _services = services;
        _existing = existing;

        Text = existing is null ? "إضافة دواء جديد" : $"تعديل الدواء: {HumanIdRules.FormatNameWithCode(existing.ArabicName, existing.Code)}";
        Size = new Size(780, 900);
        MinimumSize = new Size(760, 860);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _body.Dock = DockStyle.Fill;
        _body.BackColor = Color.White;
        _body.Padding = new Padding(28, 16, 28, 12);
        _body.RightToLeft = RightToLeft.No;
        _body.AutoScroll = true;

        StyleFieldLabel(_lblSubtitle,
            existing is null
                ? "\u200Fأدخل بيانات الدواء للكتالوج · الرمز: يُولَّد تلقائياً عند الحفظ"
                : $"\u200Fتعديل: {existing.ArabicName} · الرمز: {existing.Code}",
            muted: true);
        // LRM before * keeps the star at the end of the Arabic phrase (visual left).
        StyleFieldLabel(_lblArabicName, "\u200Fاسم الدواء التجاري عربي\u200E *");
        StyleFieldLabel(_lblBarcode, "\u200Fالباركود — اختياري");
        StyleFieldLabel(_lblScientific, "\u200Fالاسم العلمي / العام");
        StyleFieldLabel(_lblCategory, "\u200Fالتصنيف — مثال مسكنات");
        StyleFieldLabel(_lblStrength, "\u200Fالتركيز — مثال 500mg");
        StyleFieldLabel(_lblUnit, "\u200Fشكل الدواء — أقراص أو كبسول أو شراب");
        StyleFieldLabel(_lblPurchase, "");
        StyleFieldLabel(_lblSale, "");
        UpdatePriceCaptions();
        StyleFieldLabel(_lblReorder, "\u200Fحد إعادة الطلب للتنبيه");
        StyleFieldLabel(_lblUnits, "\u200Fوحدات التعبئة");
        StyleFieldLabel(_lblBaseUnit, "\u200Fأصغر وحدة بيع");
        StyleFieldLabel(_lblUnitsStatus, "", muted: true);
        StyleFieldLabel(_lblPackHint,
            "\u200Fمثال: كرتون = 5 باكت، باكت = 20 حبة. المخزون يُحفظ بأصغر وحدة، والمعامل يُحوَّل إليها عند الحفظ. " +
            "سعرا الشراء والبيع في الجدول اختياريان؛ الفارغ يُحسب من سعر الوحدة الأساسية × المعادل.",
            muted: true);
        // Multi-run Arabic sentences (numbers, «=», a closing full stop) need an RTL paragraph, or the runs and the full
        // stop land in LTR order.
        foreach (var sentence in new[] { _lblUnitsStatus, _lblPackHint })
        {
            sentence.RightToLeft = RightToLeft.Yes;
            sentence.TextAlign = ContentAlignment.TopLeft;
            sentence.Padding = new Padding(4, 6, 4, 8);
        }
        AppTheme.StyleCombo(_txtBaseUnit);
        _txtBaseUnit.RightToLeft = RightToLeft.Yes;
        _txtBaseUnit.Items.AddRange(PresetBaseNames.Cast<object>().ToArray());
        _txtBaseUnit.SelectedItem = PackagingUnitNames.Base;
        // A picked name applies at once; a typed one when Enter is pressed or the field is left, so half-typed names
        // never reshape the units table.
        _txtBaseUnit.SelectedIndexChanged += (_, _) =>
        {
            if (_txtBaseUnit.SelectedIndex >= 0)
                OnBaseUnitChanged();
        };
        _txtBaseUnit.Validated += (_, _) => OnBaseUnitChanged();
        _txtBaseUnit.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            OnBaseUnitChanged();
        };
        BuildUnitsGrid();
        StyleFieldLabel(_lblOpeningQty, "\u200Fالكمية الافتتاحية بالحبة");
        StyleFieldLabel(_lblBatch, "\u200Fرقم التشغيلة");
        StyleFieldLabel(_lblExpiry, "\u200Fتاريخ الانتهاء");
        StyleFieldLabel(_lblHint,
            existing is null
                ? "\u200Fأدخل الكمية الافتتاحية مع الدواء. اتركها صفراً إذا سيُضاف المخزون لاحقاً من المشتريات."
                : "\u200Fتعديل بيانات الكتالوج. لتغيير الكمية استخدم زر تعديل الكمية في المخزون.",
            muted: true);
        _lblHint.RightToLeft = RightToLeft.Yes;
        _lblHint.TextAlign = ContentAlignment.TopLeft;
        _lblHint.Padding = new Padding(4, 6, 4, 8);

        AppTheme.StyleTextBox(_txtArabicName);
        AppTheme.StyleTextBox(_txtBarcode);
        AppTheme.StyleTextBox(_txtScientific);
        AppTheme.StyleTextBox(_txtCategory);
        AppTheme.StyleTextBox(_txtStrength);
        AppTheme.StyleTextBox(_txtUnit);
        foreach (var txt in new[] { _txtArabicName, _txtBarcode, _txtScientific, _txtCategory, _txtStrength, _txtUnit })
        {
            txt.RightToLeft = RightToLeft.Yes;
            AppTheme.ProtectInputBorders(txt);
        }

        // Barcode scanners send Enter after the code. That must stay in the field
        // and must not save the medicine before the rest of the form is filled.
        _txtBarcode.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            e.Handled = true;
            SelectNextControl(_txtBarcode, true, true, true, true);
        };

        _numPurchasePrice.DecimalPlaces = 2;
        _numPurchasePrice.Maximum = 1_000_000m;
        AppTheme.StyleNumeric(_numPurchasePrice);
        _numSalePrice.DecimalPlaces = 2;
        _numSalePrice.Maximum = 1_000_000m;
        AppTheme.StyleNumeric(_numSalePrice);
        _numPurchasePrice.ValueChanged += (_, _) => RefreshUnitPriceTips();
        _numSalePrice.ValueChanged += (_, _) => RefreshUnitPriceTips();
        _numReorder.Maximum = 100_000;
        _numReorder.Value = 10;
        AppTheme.StyleNumeric(_numReorder);
        _numOpeningQty.Minimum = 0;
        _numOpeningQty.Maximum = 100_000;
        _numOpeningQty.DecimalPlaces = 0;
        AppTheme.StyleNumeric(_numOpeningQty);
        AppTheme.StyleTextBox(_txtBatch);
        _txtBatch.RightToLeft = RightToLeft.Yes;
        AppTheme.ProtectInputBorders(_txtBatch);
        _txtBatch.Text = $"B-{DateTime.Today:yyyyMM}";
        _dtExpiry.Value = DateTime.Today.AddYears(1);

        if (existing is not null)
        {
            _txtBarcode.Text = existing.Barcode ?? "";
            _txtArabicName.Text = existing.ArabicName;
            _txtScientific.Text = existing.ScientificName ?? "";
            _txtCategory.Text = existing.Category ?? "";
            _txtStrength.Text = existing.Strength ?? "";
            _txtUnit.Text = existing.Unit;
            _numPurchasePrice.Value = Money.ToDecimal(existing.DefaultPurchasePriceMinor);
            _numSalePrice.Value = Money.ToDecimal(existing.SalePriceMinor);
            _numReorder.Value = existing.ReorderLevel;
            var stored = _services.MedicineUnits.ListForMedicine(existing.Id);
            var units = stored.Select(u => (u.UnitNameAr, u.FactorToBase)).ToList();
            SelectBaseUnit(PackagingUnitRules.BaseDisplayName(units));
            SetUnitRows(PackagingUnitRules.ToNestedDefinitions(units));
            ApplyUnitPrices(stored);
        }
        else
        {
            _txtUnit.Text = "أقراص";
            SetUnitRows(SuggestedRows(PackagingUnitNames.Base));
        }

        foreach (Control c in new Control[]
                 {
                     _lblSubtitle,
                     _lblArabicName, _txtArabicName, _lblBarcode, _txtBarcode,
                     _lblScientific, _txtScientific, _lblCategory, _txtCategory,
                     _lblStrength, _txtStrength, _lblUnit, _txtUnit,
                     _lblPurchase, _numPurchasePrice, _lblSale, _numSalePrice,
                     _lblReorder, _numReorder,
                     _lblBaseUnit, _txtBaseUnit, _lblUnits, _gridUnits, _lblUnitsStatus,
                     _lblPackHint, _lblOpeningQty, _numOpeningQty, _lblBatch, _txtBatch,
                     _lblExpiry, _dtExpiry, _lblHint
                 })
        {
            _body.Controls.Add(c);
        }

        var adding = existing is null;
        _lblOpeningQty.Visible = adding;
        _numOpeningQty.Visible = adding;
        _lblBatch.Visible = adding;
        _txtBatch.Visible = adding;
        _lblExpiry.Visible = adding;
        _dtExpiry.Visible = adding;

        _body.Resize += (_, _) => LayoutBody();

        const int btnH = 46;
        _footer.Dock = DockStyle.Bottom;
        _footer.Height = btnH + 32;
        _footer.BackColor = Color.White;
        _footer.Padding = new Padding(28, 14, 28, 14);
        _footer.RightToLeft = RightToLeft.No;

        AppTheme.StylePrimaryButton(_btnSave, 10f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10f);
        PolishDialogButton(_btnSave, btnH, 140);
        PolishDialogButton(_btnCancel, btnH, 110);
        _btnSave.Click += (_, _) => SaveMedicine();
        _btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _footer.Controls.Add(_btnCancel);
        _footer.Controls.Add(_btnSave);
        _footer.Resize += (_, _) => LayoutFooter(btnH);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_body);
        host.Controls.Add(_footer);
        CancelButton = _btnCancel;

        Shown += (_, _) =>
        {
            AppTheme.ApplyFormHeader(this, lightChrome: true);
            PolishDialogButton(_btnSave, btnH, 140);
            PolishDialogButton(_btnCancel, btnH, 110);
            LayoutBody();
            LayoutFooter(btnH);
        };
    }

    private static void StyleFieldLabel(Label lbl, string text, bool muted = false)
    {
        lbl.Text = text;
        lbl.Font = muted ? AppTheme.FontRegular(10.5f) : AppTheme.FontBold(10.5f);
        lbl.ForeColor = muted ? AppTheme.TextMuted : AppTheme.TextPrimary;
        lbl.AutoSize = false;
        lbl.AutoEllipsis = false;
        lbl.UseCompatibleTextRendering = false;
        lbl.RightToLeft = RightToLeft.No;
        lbl.TextAlign = ContentAlignment.MiddleRight;
        // Extra vertical padding so Arabic ascenders/descenders are not clipped.
        lbl.Padding = new Padding(4, 4, 4, 4);
        lbl.BackColor = Color.White;
    }

    private bool _bodyLayoutQueued;

    private void RequestBodyLayout()
    {
        if (_bodyLayoutQueued || !IsHandleCreated)
            return;
        _bodyLayoutQueued = true;
        BeginInvoke(() =>
        {
            _bodyLayoutQueued = false;
            LayoutBody();
        });
    }

    private void LayoutBody()
    {
        var pad = _body.Padding;
        var viewW = _body.ClientSize.Width;
        if (_body.VerticalScroll.Visible)
            viewW += SystemInformation.VerticalScrollBarWidth;
        var contentW = Math.Max(80, viewW - pad.Horizontal);
        var gap = 14;
        var colW = (contentW - gap) / 2;
        var xRight = pad.Left + colW + gap; // visual right column in LTR coords = second column
        var xLeft = pad.Left;
        // With RightToLeft reading, place primary fields on the right side of the dialog.
        var xPrimary = xRight;
        var xSecondary = xLeft;

        var y = pad.Top;
        // Match AppTheme caption stack — fixed 26px was clipping Arabic glyph tops.
        var labelH = Math.Max(AppTheme.CaptionHeight(10.5f), 34);
        const int gapLabelField = 8;
        const int gapRows = 16;
        var inputH = Math.Max(AppTheme.InputHeight(), 40);

        var adding = _existing is null;
        foreach (Control c in _body.Controls)
        {
            var openingField = c == _lblOpeningQty || c == _numOpeningQty || c == _lblBatch || c == _txtBatch || c == _lblExpiry || c == _dtExpiry;
            c.Visible = !openingField || adding;
        }

        // Children of a scrolled panel are positioned in view coordinates; placing them at their content offsets while
        // scrolled made the whole form jump (e.g. after picking «أصغر وحدة بيع»).
        var scroll = new Point(-_body.AutoScrollPosition.X, -_body.AutoScrollPosition.Y);
        void Put(Control c, int x, int top, int w, int h) => c.SetBounds(x - scroll.X, top - scroll.Y, w, h);

        Put(_lblSubtitle, pad.Left, y, contentW, labelH);
        y += labelH + 10;

        void PlacePair(Label l1, Control f1, Label l2, Control f2)
        {
            Put(l1, xPrimary, y, colW, labelH);
            Put(l2, xSecondary, y, colW, labelH);
            y += labelH + gapLabelField;
            Put(f1, xPrimary, y, colW, inputH);
            Put(f2, xSecondary, y, colW, inputH);
            y += inputH + gapRows;
        }

        PlacePair(_lblArabicName, _txtArabicName, _lblBarcode, _txtBarcode);
        PlacePair(_lblScientific, _txtScientific, _lblCategory, _txtCategory);
        PlacePair(_lblStrength, _txtStrength, _lblUnit, _txtUnit);
        PlacePair(_lblPurchase, _numPurchasePrice, _lblSale, _numSalePrice);

        PlacePair(_lblReorder, _numReorder, _lblBaseUnit, _txtBaseUnit);

        Put(_lblUnits, pad.Left, y, contentW, labelH);
        y += labelH + gapLabelField;
        // At least the familiar four-row box; grows so every unit row shows without a grid scrollbar.
        var gridH = Math.Max(AppTheme.GridHeightForRows(_gridUnits, 4), AppTheme.GridHeightForContent(_gridUnits));
        Put(_gridUnits, pad.Left, y, contentW, gridH);
        y += gridH + 4;
        var statusH = SentenceHeight(_lblUnitsStatus, contentW);
        Put(_lblUnitsStatus, pad.Left, y, contentW, statusH);
        y += statusH;

        var hintH = SentenceHeight(_lblPackHint, contentW);
        Put(_lblPackHint, pad.Left, y, contentW, hintH);
        y += hintH + 4;

        if (adding)
        {
            PlacePair(_lblOpeningQty, _numOpeningQty, _lblBatch, _txtBatch);
            Put(_lblExpiry, xPrimary, y, colW, labelH);
            y += labelH + gapLabelField;
            Put(_dtExpiry, xPrimary, y, colW, inputH);
            y += inputH + gapRows;
        }

        var bottomHintH = SentenceHeight(_lblHint, contentW);
        Put(_lblHint, pad.Left, y, contentW, bottomHintH);
        y += bottomHintH + pad.Bottom;

        if (_body.AutoScrollMinSize.Height != y)
            _body.AutoScrollMinSize = new Size(0, y);
        if (-_body.AutoScrollPosition.Y != scroll.Y)
            _body.AutoScrollPosition = scroll;
    }

    /// <summary>
    /// Keeps the scroll position when a control that is already in view takes focus; the default scrolls a focused
    /// control's container to its top, which threw the form upward when the base-unit list or the grid was used.
    /// </summary>
    private sealed class ScrollKeepingPanel : PageScrollPanel
    {
        protected override Point ScrollToControl(Control activeControl)
        {
            var bounds = RectangleToClient(activeControl.RectangleToScreen(activeControl.ClientRectangle));
            var view = ClientRectangle;
            var fullyVisible = bounds.Top >= view.Top && bounds.Bottom <= view.Bottom;
            var tallButShown = bounds.Height > view.Height && bounds.IntersectsWith(view);
            return fullyVisible || tallButShown ? AutoScrollPosition : base.ScrollToControl(activeControl);
        }
    }

    /// <summary>Height for a wrapped sentence label: its measured lines plus padding, never below one caption row.</summary>
    private static int SentenceHeight(Label label, int width)
    {
        var text = string.IsNullOrEmpty(label.Text) ? "أبجد" : label.Text;
        var measured = TextRenderer.MeasureText(text, label.Font, new Size(Math.Max(40, width - label.Padding.Horizontal), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.RightToLeft);
        // A few extra pixels: the label's own wrap can break slightly later than the measurement, clipping the last line.
        return Math.Max(Math.Max(AppTheme.CaptionHeight(10.5f), 34), measured.Height + label.Padding.Vertical + 12);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UnitSentencesAreRtl =>
        _lblUnitsStatus.RightToLeft == RightToLeft.Yes && _lblPackHint.RightToLeft == RightToLeft.Yes;

    /// <summary>True when the status label is tall enough for its wrapped text (no clipped bottom line).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UnitsStatusFits =>
        _lblUnitsStatus.Height >= SentenceHeight(_lblUnitsStatus, _lblUnitsStatus.Width);

    private void LayoutFooter(int btnH)
    {
        const int gap = 10;
        _btnSave.Size = new Size(Math.Max(140, _btnSave.Width), btnH);
        _btnCancel.Size = new Size(Math.Max(110, _btnCancel.Width), btnH);
        _btnSave.Location = new Point(_footer.ClientSize.Width - _footer.Padding.Right - _btnSave.Width, _footer.Padding.Top);
        _btnCancel.Location = new Point(_btnSave.Left - gap - _btnCancel.Width, _footer.Padding.Top);
        AppShortcuts.MarkSave(_btnSave);
    }

    /// <summary>
    /// Enter saves, except where it already has a job: a scanned code in the barcode, the base unit and the units table.
    /// There is no accept button because that would take Enter away from those fields.
    /// </summary>
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Enter || ActiveControl is not { } active)
            return base.ProcessDialogKey(keyData);
        bool On(Control field) => field == active || field.Contains(active) || field.ContainsFocus;
        if (On(_txtBarcode) || On(_txtBaseUnit) || On(_gridUnits) || On(_btnSave) || On(_btnCancel))
            return base.ProcessDialogKey(keyData);
        // The window opens on the name, so a code scanned too early lands there.
        if (On(_txtArabicName) && _txtArabicName.Text.Trim() is { Length: >= 6 } name && name.All(char.IsDigit))
            return true;
        _btnSave.PerformClick();
        return true;
    }

    private static void PolishDialogButton(KryptonButton btn, int height, int minWidth)
    {
        var font = btn.StateCommon.Content.ShortText.Font ?? AppTheme.FontBold(10f);
        var textW = TextRenderer.MeasureText(btn.Text, font).Width;
        var pad = new Padding(20, 8, 20, 8);
        var width = Math.Max(minWidth, textW + pad.Horizontal + 16);
        btn.MinimumSize = new Size(width, height);
        btn.Size = new Size(width, height);
        foreach (var content in new[]
                 {
                     btn.StateCommon.Content,
                     btn.StateNormal.Content,
                     btn.StateTracking.Content,
                     btn.StatePressed.Content,
                     btn.StateDisabled.Content,
                     btn.OverrideDefault.Content,
                     btn.OverrideFocus.Content
                 })
        {
            content.Padding = pad;
            content.ShortText.Trim = PaletteTextTrim.Hide;
            content.ShortText.TextH = PaletteRelativeAlign.Center;
            content.ShortText.TextV = PaletteRelativeAlign.Center;
        }
    }

    // ---- packaging units: free names, each defined by what it contains; resolved to direct حبة factors on save ----

    private void BuildUnitsGrid()
    {
        AppTheme.StyleDataGrid(_gridUnits);
        _gridUnits.RightToLeft = RightToLeft.Yes;
        _gridUnits.AllowUserToAddRows = true;
        // Rows are removed by the حذف column and the Delete key (HandleUnitsKey), which keep dependent rows' factors.
        _gridUnits.AllowUserToDeleteRows = false;
        _gridUnits.ReadOnly = false;
        _gridUnits.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _gridUnits.MultiSelect = false;
        _gridUnits.EditMode = DataGridViewEditMode.EditOnEnter;
        _gridUnits.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        // Columns never shrink below their content (FitUnitColumns); a narrow window scrolls sideways instead of clipping.
        AppTheme.UseHorizontalGridScroll(_gridUnits);
        ((PageScrollPanel)_body).ForwardGridWheel(_gridUnits);
        _gridUnits.ShowCellToolTips = true;
        // A short editor table: compact rows, but tall enough that Arabic descenders and the combo editors are not clipped.
        _gridUnits.ColumnHeadersHeight = 46;
        _gridUnits.RowTemplate.Height = 46;
        _gridUnits.StateCommon.DataCell.Content.Padding = new Padding(8, 2, 8, 2);
        _gridUnits.StateCommon.HeaderColumn.Content.Padding = new Padding(8, 2, 8, 2);
        _gridUnits.DefaultCellStyle.Padding = new Padding(6, 2, 6, 2);
        _gridUnits.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 2, 6, 2);
        var nameColumn = new DataGridViewComboBoxColumn
        {
            Name = "Name",
            HeaderText = "الوحدة",
            FillWeight = 32,
            FlatStyle = FlatStyle.Flat,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton
        };
        nameColumn.Items.AddRange(PresetUnitNames.Cast<object>().ToArray());
        _gridUnits.Columns.Add(nameColumn);
        _gridUnits.Columns.Add(new DataGridViewTextBoxColumn { Name = "Count", HeaderText = "العدد", FillWeight = 18 });
        _gridUnits.Columns.Add(new DataGridViewComboBoxColumn
        {
            Name = "Contains",
            HeaderText = "تحتوي على",
            FillWeight = 28,
            FlatStyle = FlatStyle.Flat,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton
        });
        _gridUnits.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Factor",
            HeaderText = EquivalentHeader(PackagingUnitNames.Base),
            ReadOnly = true,
            // Sized to its longest sentence by FitEquivalentColumn; the other columns share the rest.
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            MinimumWidth = EquivalentMinWidth,
            Width = EquivalentMinWidth
        });
        // Optional per-unit prices: blank = base price × the unit's factor (shown in each cell's tooltip).
        foreach (var (name, header, tip) in new[]
                 {
                     (PurchasePriceColumn, "شراء خاص", "سعر الشراء الخاص لهذه الوحدة (اتركه فارغاً للحساب التلقائي)"),
                     (SalePriceColumn, "بيع خاص", "سعر البيع الخاص لهذه الوحدة (اتركه فارغاً للحساب التلقائي)")
                 })
        {
            _gridUnits.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, ToolTipText = tip });
        }
        _gridUnits.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "Delete",
            HeaderText = "",
            Text = "حذف",
            UseColumnTextForButtonValue = true,
            FlatStyle = FlatStyle.Flat
        });
        _gridUnits.Columns["Delete"]!.DefaultCellStyle.ForeColor = Color.FromArgb(185, 28, 28);
        _gridUnits.Columns["Delete"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        foreach (DataGridViewColumn column in _gridUnits.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
        foreach (var numeric in new[] { "Count", "Factor", PurchasePriceColumn, SalePriceColumn })
            _gridUnits.Columns[numeric]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        FitUnitColumns();

        ArabicDropDown.AttachGrid(_gridUnits);
        // The unit name list also accepts a typed name: the editor turns editable and the typed text joins the cell's list.
        _gridUnits.EditingControlShowing += (_, e) =>
        {
            if (e.Control is not ComboBox combo)
                return;
            var isName = _gridUnits.CurrentCell?.OwningColumn.Name == "Name";
            combo.DropDownStyle = isName ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            combo.RightToLeft = RightToLeft.Yes;
            // A name being typed already shows in «سيُحفظ» and in the other rows' «تحتوي على».
            combo.TextUpdate -= EditingNameTyped;
            if (isName)
                combo.TextUpdate += EditingNameTyped;
        };
        _gridUnits.CellValidating += (_, e) =>
        {
            if (e.RowIndex < 0 || _gridUnits.Columns[e.ColumnIndex].Name != "Name")
                return;
            var typed = Convert.ToString(e.FormattedValue, CultureInfo.InvariantCulture)?.Trim() ?? "";
            if (typed.Length == 0)
                return;
            var cell = (DataGridViewComboBoxCell)_gridUnits.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (!cell.Items.Contains(typed))
                cell.Items.Add(typed);
            if (!Equals(cell.Value, typed))
                cell.Value = typed;
        };

        // Container names follow the typed unit names; a stale value must not raise the grid's error dialog.
        _gridUnits.DataError += (_, e) => e.ThrowException = false;
        _gridUnits.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (!_gridUnits.IsCurrentCellDirty)
                return;
            // Counts commit on every key so «سيُحفظ» follows the typing, not only leaving the cell.
            if (_gridUnits.CurrentCell?.OwningColumn.Name == "Count")
            {
                _gridUnits.CommitEdit(DataGridViewDataErrorContexts.Commit);
                return;
            }
            if (_gridUnits.CurrentCell is not DataGridViewComboBoxCell)
                return;
            // A name still being typed is committed when the cell is left, not on every key.
            if (_gridUnits.EditingControl is ComboBox { DropDownStyle: ComboBoxStyle.DropDown, SelectedIndex: < 0 })
                return;
            _gridUnits.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _gridUnits.CellBeginEdit += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridUnits.Columns[e.ColumnIndex].Name == "Name")
                _nameBeforeEdit = CellText(_gridUnits.Rows[e.RowIndex], "Name");
        };
        _gridUnits.CellValueChanged += (_, e) =>
        {
            if (!_refreshingUnits && e.RowIndex >= 0 && _gridUnits.Columns[e.ColumnIndex].Name == "Name")
            {
                RenameContainer(_nameBeforeEdit, CellText(_gridUnits.Rows[e.RowIndex], "Name"));
                _nameBeforeEdit = CellText(_gridUnits.Rows[e.RowIndex], "Name");
            }
            RefreshUnits();
        };
        _gridUnits.RowsRemoved += (_, _) => RefreshUnits();
        _gridUnits.RowsAdded += (_, _) => RequestBodyLayout();
        _gridUnits.RowsRemoved += (_, _) => RequestBodyLayout();
        _gridUnits.CellContentClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridUnits.Columns[e.ColumnIndex].Name == "Delete")
                BeginInvoke(() => DeleteUnitRow(e.RowIndex));
        };
        // Delete removes the row from a cell that is not being typed in (حذف / = columns); Ctrl+Delete works anywhere.
        _gridUnits.KeyDown += (_, e) => HandleUnitsKey(e);
        _gridUnits.EditingControlShowing += (_, e) =>
        {
            e.Control.KeyDown -= EditingControlKeyDown;
            e.Control.KeyDown += EditingControlKeyDown;
        };
        _gridUnits.UserAddedRow += (_, e) =>
        {
            var row = e.Row.Index - 1;
            if (row >= 0 && _gridUnits.Rows[row].Cells["Contains"].Value is null)
            {
                var cell = (DataGridViewComboBoxCell)_gridUnits.Rows[row].Cells["Contains"];
                if (!cell.Items.Contains(BaseName))
                    cell.Items.Add(BaseName);
                cell.Value = BaseName;
            }
            RefreshUnits();
        };
    }

    private void HandleUnitsKey(KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Delete || _gridUnits.CurrentCell is not { } cell)
            return;
        var typing = _gridUnits.IsCurrentCellInEditMode && !cell.ReadOnly && cell.OwningColumn.Name != "Delete";
        if (typing && !e.Control)
            return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        var row = cell.RowIndex;
        BeginInvoke(() => DeleteUnitRow(row));
    }

    private void EditingNameTyped(object? sender, EventArgs e) => RefreshUnits();

    private void EditingControlKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete && e.Control)
            HandleUnitsKey(e);
    }

    /// <summary>
    /// Removes a unit row. Rows defined through it are re-pointed to what it contained, keeping their factors
    /// (removing باكت = 10 حبة turns كرتون = 10 باكت into كرتون = 100 حبة).
    /// </summary>
    private void DeleteUnitRow(int index)
    {
        if (index < 0 || index >= _gridUnits.Rows.Count || _gridUnits.Rows[index].IsNewRow)
            return;
        if (_gridUnits.IsCurrentCellInEditMode)
            _gridUnits.CancelEdit();
        _gridUnits.EndEdit();

        var removed = _gridUnits.Rows[index];
        var name = CellText(removed, "Name");
        var container = CellText(removed, "Contains");
        var count = int.TryParse(CellText(removed, "Count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0;
        _refreshingUnits = true;
        try
        {
            if (name.Length > 0 && count > 0 && container.Length > 0)
            {
                foreach (var row in UnitRows().Where(r => r != removed && CellText(r, "Contains") == name))
                {
                    if (!int.TryParse(CellText(row, "Count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var own))
                        continue;
                    var merged = (long)own * count;
                    if (merged > int.MaxValue)
                        continue;
                    row.Cells["Count"].Value = merged.ToString(CultureInfo.InvariantCulture);
                    var cell = (DataGridViewComboBoxCell)row.Cells["Contains"];
                    if (!cell.Items.Contains(container))
                        cell.Items.Add(container);
                    cell.Value = container;
                }
            }

            _gridUnits.Rows.Remove(removed);
        }
        finally
        {
            _refreshingUnits = false;
        }

        RefreshUnits();
    }

    public void DeleteUnitRowForTests(int index) => DeleteUnitRow(index);

    /// <summary>Simulates the Delete key on a cell (Ctrl for Ctrl+Delete); returns whether the row was removed.</summary>
    public bool PressDeleteForTests(int row, string column, bool control = false)
    {
        _gridUnits.CurrentCell = _gridUnits.Rows[row].Cells[column];
        var before = UnitRows().Count();
        var e = new KeyEventArgs(Keys.Delete | (control ? Keys.Control : Keys.None));
        HandleUnitsKey(e);
        Application.DoEvents();
        return UnitRows().Count() < before;
    }

    /// <summary>Types into a Count cell without leaving it, as a user does.</summary>
    public void TypeCountForTests(int row, string text)
    {
        _gridUnits.CurrentCell = _gridUnits.Rows[row].Cells["Count"];
        _gridUnits.BeginEdit(true);
        if (_gridUnits.EditingControl is { } editor)
            editor.Text = text;
        Application.DoEvents();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HasDeleteColumnForTests => _gridUnits.Columns["Delete"] is DataGridViewButtonColumn;

    /// <summary>Smallest sellable unit: حبة by default, or e.g. باكت for a medicine sold only by the pack.</summary>
    private string BaseName => _lastBaseName;

    private void SelectBaseUnit(string name)
    {
        // Older data may carry another alias as its base; keep it selectable.
        if (!_txtBaseUnit.Items.Contains(name))
            _txtBaseUnit.Items.Add(name);
        _txtBaseUnit.SelectedItem = name;
        OnBaseUnitChanged();
    }

    private readonly ToolTip _priceTip = new();

    /// <summary>The catalog prices are per base unit; the captions name it so they are not read as pack prices.</summary>
    private void UpdatePriceCaptions()
    {
        var unit = BaseName;
        _lblPurchase.Text = $"\u200Fسعر الشراء الافتراضي لكل {unit}";
        _lblSale.Text = $"\u200Fسعر البيع للجمهور لكل {unit}\u200E *";
        var tip = $"\u200Fهذا السعر لأصغر وحدة بيع ({unit}). عند الشراء أو البيع بالباكت أو الكرتون يُضرب تلقائياً في معامل العبوة.";
        foreach (Control c in new Control[] { _lblPurchase, _numPurchasePrice, _lblSale, _numSalePrice })
            _priceTip.SetToolTip(c, tip);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PurchasePriceCaptionForTests => _lblPurchase.Text.Replace("\u200F", "").Replace("\u200E", "");

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool PriceCaptionsFitForTests =>
        new[] { _lblPurchase, _lblSale }.All(l =>
            TextRenderer.MeasureText(l.Text, l.Font).Width <= l.Width - l.Padding.Horizontal);

    private void OnBaseUnitChanged()
    {
        var typed = _txtBaseUnit.Text.Trim();
        var next = typed.Length == 0 ? PackagingUnitNames.Base : typed;
        var previous = _lastBaseName;
        if (next == previous)
            return;
        try
        {
            PackagingUnitRules.ValidateUnitName(next);
        }
        catch (ArgumentException)
        {
            _txtBaseUnit.Text = previous;
            return;
        }

        if (!_txtBaseUnit.Items.Contains(next))
            _txtBaseUnit.Items.Add(next);
        _lastBaseName = next;
        UpdatePriceCaptions();

        // Untouched suggestions follow the new base (حبة: باكت + كرتون; باكت: كرتون = 10 باكت).
        if (UnitRowsForTests.SequenceEqual(SuggestedRows(previous).Select(d => (d.UnitNameAr, d.Count, d.ContainsUnitNameAr!))))
        {
            SetUnitRows(SuggestedRows(next));
            return;
        }

        _refreshingUnits = true;
        try
        {
            // A row redefining the new base goes; whatever it contained-in now sits directly on the base
            // (كرتون = 10 باكت stays كرتون = 10 باكت once باكت is the base).
            var replaced = new HashSet<string> { previous };
            foreach (var row in UnitRows().Where(r => CellText(r, "Name") == next).ToList())
            {
                replaced.Add(next);
                _gridUnits.Rows.Remove(row);
            }

            foreach (var row in UnitRows())
            {
                if (!replaced.Contains(CellText(row, "Contains")))
                    continue;
                var cell = (DataGridViewComboBoxCell)row.Cells["Contains"];
                if (!cell.Items.Contains(next))
                    cell.Items.Add(next);
                cell.Value = next;
            }
        }
        finally
        {
            _refreshingUnits = false;
        }

        RefreshUnits();
    }

    private static IReadOnlyList<NestedUnitDefinition> SuggestedRows(string baseName) =>
        baseName == PackagingUnitNames.Base
            ?
            [
                new NestedUnitDefinition(PackagingUnitNames.Pack, 10, PackagingUnitNames.Base),
                new NestedUnitDefinition(PackagingUnitNames.Carton, 10, PackagingUnitNames.Pack)
            ]
            : baseName == PackagingUnitNames.Carton
                ? []
                : [new NestedUnitDefinition(PackagingUnitNames.Carton, 10, baseName)];

    private void SetUnitRows(IEnumerable<NestedUnitDefinition> definitions)
    {
        _refreshingUnits = true;
        try
        {
            _gridUnits.Rows.Clear();
            foreach (var def in definitions)
            {
                var index = _gridUnits.Rows.Add();
                var row = _gridUnits.Rows[index];
                var nameCell = (DataGridViewComboBoxCell)row.Cells["Name"];
                if (!nameCell.Items.Contains(def.UnitNameAr))
                    nameCell.Items.Add(def.UnitNameAr);
                nameCell.Value = def.UnitNameAr;
                row.Cells["Count"].Value = def.Count.ToString(CultureInfo.InvariantCulture);
                // Items first: a combo value outside its list is not shown.
                var contains = string.IsNullOrWhiteSpace(def.ContainsUnitNameAr) ? BaseName : def.ContainsUnitNameAr.Trim();
                ((DataGridViewComboBoxCell)row.Cells["Contains"]).Items.Add(contains);
                row.Cells["Contains"].Value = contains;
            }
        }
        finally
        {
            _refreshingUnits = false;
        }

        RefreshUnits();
    }

    private IEnumerable<DataGridViewRow> UnitRows() =>
        _gridUnits.Rows.Cast<DataGridViewRow>().Where(row => !row.IsNewRow);

    private static string CellText(DataGridViewRow row, string column) =>
        Convert.ToString(row.Cells[column].Value, CultureInfo.InvariantCulture)?.Trim() ?? "";

    /// <summary>A row's unit name, including a name still being typed in its cell.</summary>
    private string NameOf(DataGridViewRow row)
    {
        if (_gridUnits.IsCurrentCellInEditMode && _gridUnits.CurrentCell?.RowIndex == row.Index
            && _gridUnits.CurrentCell.OwningColumn.Name == "Name" && _gridUnits.EditingControl is ComboBox editor)
            return editor.Text.Trim();
        return CellText(row, "Name");
    }

    /// <summary>Rows defined through a renamed unit follow the new name, so a nested chain stays connected.</summary>
    private void RenameContainer(string oldName, string newName)
    {
        if (oldName.Length == 0 || newName.Length == 0 || oldName == newName)
            return;
        var wasRefreshing = _refreshingUnits;
        _refreshingUnits = true;
        try
        {
            foreach (var row in UnitRows().Where(r => CellText(r, "Contains") == oldName))
            {
                var cell = (DataGridViewComboBoxCell)row.Cells["Contains"];
                if (!cell.Items.Contains(newName))
                    cell.Items.Add(newName);
                cell.Value = newName;
            }
        }
        finally
        {
            _refreshingUnits = wasRefreshing;
        }
    }

    /// <summary>Rows with a name; a blank row is ignored so a half-typed new row does not block saving.</summary>
    private List<NestedUnitDefinition> ReadUnitDefinitions()
    {
        var list = new List<NestedUnitDefinition>();
        // While a name is being retyped, rows defined through its old name already follow the new one.
        var renamingFrom = _gridUnits.IsCurrentCellInEditMode && _gridUnits.CurrentCell?.OwningColumn.Name == "Name"
            ? _nameBeforeEdit
            : "";
        var renamingTo = renamingFrom.Length > 0 ? NameOf(_gridUnits.Rows[_gridUnits.CurrentCell!.RowIndex]) : "";
        foreach (var row in UnitRows())
        {
            var name = NameOf(row);
            var countText = CellText(row, "Count");
            if (name.Length == 0 && countText.Length == 0)
                continue;
            if (name.Length == 0)
                throw new ArgumentException("اكتب اسم الوحدة في كل سطر من وحدات التعبئة.");
            if (name == BaseName || name == PackagingUnitNames.Base)
                throw new ArgumentException(name == BaseName
                    ? $"«{name}» هي أصغر وحدة بيع؛ لا تعرّفها مرة أخرى في الجدول."
                    : $"«{name}» ليست أصغر وحدة بيع هنا؛ اختر «{name}» في أصغر وحدة بيع أو احذف هذا السطر.");
            if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
                throw new ArgumentException($"اكتب عدداً صحيحاً لما تحتويه «{name}».");
            var contains = CellText(row, "Contains");
            if (renamingTo.Length > 0 && contains == renamingFrom)
                contains = renamingTo;
            list.Add(new NestedUnitDefinition(name, count, contains.Length == 0 ? BaseName : contains));
        }

        return list;
    }

    /// <summary>
    /// Factors to store, relative to the internal حبة (= 1). A base other than حبة is stored as an extra unit with
    /// factor 1, which pickers and displays then show instead of حبة.
    /// </summary>
    private IReadOnlyList<(string UnitNameAr, int FactorToBase)> ResolveUnits()
    {
        var resolved = PackagingUnitRules.ResolveNestedFactors(ReadUnitDefinitions(), BaseName);
        // A second unit worth exactly one base unit would be read back as the base (see BaseDisplayName).
        var single = resolved.FirstOrDefault(u => u.FactorToBase == PackagingUnitRules.BaseFactor);
        if (single.UnitNameAr is not null)
            throw new ArgumentException(
                $"«{single.UnitNameAr}» تساوي {BaseName} واحدة؛ اكتب عدداً أكبر من 1، أو اختر «{single.UnitNameAr}» كأصغر وحدة بيع.");
        if (BaseName == PackagingUnitNames.Base)
            return resolved;
        PackagingUnitRules.ValidateUnitName(BaseName);
        return resolved.Prepend((BaseName, PackagingUnitRules.BaseFactor)).ToList();
    }

    /// <summary>Refreshes the container choices and the computed base column, and shows any definition error.</summary>
    private void RefreshUnits()
    {
        if (_refreshingUnits)
            return;
        _refreshingUnits = true;
        try
        {
            var baseName = BaseName;
            _gridUnits.Columns["Factor"]!.HeaderText = EquivalentHeader(baseName);
            _lblOpeningQty.Text = $"\u200Fالكمية الافتتاحية ({baseName})";
            var names = UnitRows().Select(NameOf).Where(n => n.Length > 0).Distinct().ToList();
            foreach (var row in UnitRows())
            {
                var own = NameOf(row);
                var cell = (DataGridViewComboBoxCell)row.Cells["Contains"];
                var current = CellText(row, "Contains");
                var choices = new List<string> { baseName };
                choices.AddRange(names.Where(n => n != own && n != baseName && n != PackagingUnitNames.Base));
                if (current.Length > 0 && !choices.Contains(current))
                    choices.Add(current);
                SetChoices(row, "Contains", choices);

                // Ready names except the base (and the internal حبة); the row's own name stays listed unless it is the base.
                var nameChoices = PresetUnitNames.Where(n => n != baseName).ToList();
                if (own.Length > 0 && own != baseName && !nameChoices.Contains(own))
                    nameChoices.Add(own);
                SetChoices(row, "Name", nameChoices);

                row.Cells["Factor"].Value = "";
                row.Cells["Factor"].Tag = null;
                row.Cells["Factor"].ToolTipText = "";
            }

            try
            {
                var resolved = ResolveUnits();
                foreach (var row in UnitRows())
                {
                    var name = NameOf(row);
                    var match = resolved.FirstOrDefault(u => u.UnitNameAr == name);
                    if (match.UnitNameAr is null)
                        continue;
                    row.Cells["Factor"].Tag = match.FactorToBase;
                    row.Cells["Factor"].Value = $"\u200F1 {name} = {match.FactorToBase} {baseName}";
                    row.Cells["Factor"].ToolTipText = $"\u200F1 {name} = {match.FactorToBase} {baseName}";
                }

                // Each unit as entered, with its total in the base when it is defined through another unit:
                // «1 كرتون = 10 باكت (100 حبة)».
                var defined = ReadUnitDefinitions().ToDictionary(d => d.UnitNameAr);
                string Describe((string UnitNameAr, int FactorToBase) unit)
                {
                    var def = defined[unit.UnitNameAr];
                    var container = string.IsNullOrEmpty(def.ContainsUnitNameAr) ? baseName : def.ContainsUnitNameAr;
                    return container == baseName
                        ? $"1 {unit.UnitNameAr} = {unit.FactorToBase} {baseName}"
                        : $"1 {unit.UnitNameAr} = {def.Count} {container} ({unit.FactorToBase} {baseName})";
                }

                var larger = resolved.Where(u => u.UnitNameAr != baseName).OrderBy(u => u.FactorToBase).ToList();
                var baseNote = baseName == PackagingUnitNames.Base ? "" : $"وحدة الأساس: {baseName}. ";
                _lblUnitsStatus.ForeColor = AppTheme.TextMuted;
                _lblUnitsStatus.Text = "\u200F" + baseNote + (larger.Count == 0
                    ? $"لا توجد وحدات أكبر من {baseName}."
                    : "سيُحفظ: " + string.Join(" · ", larger.Select(Describe)));
            }
            catch (ArgumentException ex)
            {
                _lblUnitsStatus.ForeColor = Color.FromArgb(185, 28, 28);
                _lblUnitsStatus.Text = "\u200F" + ex.Message;
            }
        }
        finally
        {
            _refreshingUnits = false;
        }

        RefreshUnitPriceTips();
        FitEquivalentColumn();
        FitUnitColumns();
        if (IsHandleCreated)
            LayoutBody();
    }

    /// <summary>Replaces a combo cell's list unless the user is editing that very cell.</summary>
    private void SetChoices(DataGridViewRow row, string column, IReadOnlyList<string> choices)
    {
        var cell = (DataGridViewComboBoxCell)row.Cells[column];
        if (cell.Items.Cast<object>().Select(o => o.ToString()).SequenceEqual(choices))
            return;
        if (_gridUnits.IsCurrentCellInEditMode && _gridUnits.CurrentCell == cell)
            return;
        cell.Items.Clear();
        foreach (var choice in choices)
            cell.Items.Add(choice);
    }

    private const string PurchasePriceColumn = "PurchasePrice";
    private const string SalePriceColumn = "SalePrice";

    private void ApplyUnitPrices(IEnumerable<MedicineUnit> units)
    {
        var byName = units.ToDictionary(u => u.UnitNameAr, StringComparer.Ordinal);
        foreach (var row in UnitRows())
        {
            if (!byName.TryGetValue(NameOf(row), out var unit))
                continue;
            row.Cells[PurchasePriceColumn].Value = FormatUnitPrice(unit.PurchasePriceMinor);
            row.Cells[SalePriceColumn].Value = FormatUnitPrice(unit.SalePriceMinor);
        }
        RefreshUnitPriceTips();
    }

    /// <summary>Editable text, so a bare number: the currency is shown in the cell's tooltip.</summary>
    private static string FormatUnitPrice(long? minor) =>
        minor is > 0 ? Money.ToDecimal(minor.Value).ToString("0.00", CultureInfo.InvariantCulture) : "";

    /// <summary>Optional prices typed per unit; blank or 0 = automatic (null). Rejects text and negatives.</summary>
    private Dictionary<string, (long? Purchase, long? Sale)> ReadUnitPrices()
    {
        long? Parse(DataGridViewRow row, string column, string caption, string unit)
        {
            var text = CellText(row, column);
            if (text.Length == 0)
                return null;
            if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
                && !decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out value))
                throw new ArgumentException($"{caption} لـ«{unit}» يجب أن يكون رقماً، أو اتركه فارغاً للحساب التلقائي.");
            if (value < 0)
                throw new ArgumentException($"{caption} لـ«{unit}» لا يمكن أن يكون سالباً.");
            var minor = Money.FromDecimal(value);
            return minor > 0 ? minor : null;
        }

        var prices = new Dictionary<string, (long? Purchase, long? Sale)>(StringComparer.Ordinal);
        foreach (var row in UnitRows())
        {
            var name = NameOf(row);
            if (name.Length == 0)
                continue;
            prices[name] = (Parse(row, PurchasePriceColumn, "سعر الشراء", name), Parse(row, SalePriceColumn, "سعر البيع", name));
        }
        return prices;
    }

    /// <summary>Each price cell's tooltip shows what a blank cell means for that unit (base price × factor).</summary>
    private void RefreshUnitPriceTips()
    {
        var baseName = BaseName;
        var purchase = Money.FromDecimal(_numPurchasePrice.Value);
        var sale = Money.FromDecimal(_numSalePrice.Value);
        var currency = _services.CurrentSettings.CurrencySymbol;
        foreach (var row in UnitRows())
        {
            var name = NameOf(row);
            var factor = row.Cells["Factor"].Tag as int?;
            foreach (var (column, basePrice) in new[] { (PurchasePriceColumn, purchase), (SalePriceColumn, sale) })
            {
                row.Cells[column].ToolTipText = factor is int f && name.Length > 0
                    ? $"\u200Fاختياري. فارغ = تلقائي: {Money.FormatPlain(basePrice, currency)} لكل {baseName} × {f} = " +
                      $"{Money.FormatPlain(PackagingUnitRules.UnitPrice(basePrice, f, null), currency)} لكل {name}."
                    : "\u200Fاختياري. اتركه فارغاً ليُحسب تلقائياً من سعر الوحدة الأساسية × المعادل.";
            }
        }
    }

    public void SetUnitPriceForTests(int row, decimal? purchase, decimal? sale)
    {
        var r = UnitRows().ElementAt(row);
        r.Cells[PurchasePriceColumn].Value = purchase?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        r.Cells[SalePriceColumn].Value = sale?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(string Purchase, string Sale)> UnitPricesForTests =>
        UnitRows().Select(r => (CellText(r, PurchasePriceColumn), CellText(r, SalePriceColumn))).ToList();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SalePriceTipForTests(int row) =>
        UnitRows().ElementAt(row).Cells[SalePriceColumn].ToolTipText.Replace("\u200F", "", StringComparison.Ordinal);

    public void SetUnitRowsForTests(IEnumerable<(string Name, int Count, string Contains)> rows) =>
        SetUnitRows(rows.Select(r => new NestedUnitDefinition(r.Name, r.Count, r.Contains)));

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(string Name, int Count, string Contains)> UnitRowsForTests =>
        UnitRows().Select(row => (CellText(row, "Name"),
            int.TryParse(CellText(row, "Count"), out var count) ? count : 0, CellText(row, "Contains"))).ToList();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> ComputedFactorsForTests =>
        UnitRows().Select(row => row.Cells["Factor"].Tag is int factor ? factor.ToString(CultureInfo.InvariantCulture) : "").ToList();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> EquivalentCellsForTests =>
        UnitRows().Select(row => CellText(row, "Factor").Replace("\u200F", "", StringComparison.Ordinal)).ToList();

    private const int EquivalentMinWidth = 165;

    /// <summary>Preferred minimum widths of the packaging columns; «المعادل» is sized separately by FitEquivalentColumn.</summary>
    private static readonly (string Column, int Width)[] UnitColumnWidths =
    [
        ("Name", 100), ("Count", 65), ("Contains", 100), (PurchasePriceColumn, 85), (SalePriceColumn, 85), ("Delete", 55)
    ];

    /// <summary>Width a column needs so its header and every value (plus a combo's drop-down button) show whole.</summary>
    private int UnitColumnWidthNeeded(DataGridViewColumn column, int preferred)
    {
        var cellFont = _gridUnits.StateCommon.DataCell.Content.Font ?? _gridUnits.Font;
        var headerFont = _gridUnits.StateCommon.HeaderColumn.Content.Font ?? _gridUnits.Font;
        var cellPad = _gridUnits.StateCommon.DataCell.Content.Padding.Horizontal + _gridUnits.DefaultCellStyle.Padding.Horizontal;
        var headerPad = _gridUnits.StateCommon.HeaderColumn.Content.Padding.Horizontal
                        + _gridUnits.ColumnHeadersDefaultCellStyle.Padding.Horizontal;
        var widest = TextRenderer.MeasureText(column.HeaderText, headerFont).Width + headerPad;

        var values = UnitRows().Select(row => CellText(row, column.Name));
        if (_gridUnits.IsCurrentCellInEditMode && _gridUnits.CurrentCell?.OwningColumn == column && _gridUnits.EditingControl is { } editor)
            values = values.Append(editor.Text);
        var extra = 0;
        if (column is DataGridViewComboBoxColumn)
        {
            values = values.Concat(PresetUnitNames);
            extra = SystemInformation.VerticalScrollBarWidth;
        }
        else if (column is DataGridViewButtonColumn button)
            values = [button.Text];
        else if (column.Name is PurchasePriceColumn or SalePriceColumn)
            values = values.Append("0000.00");

        foreach (var value in values)
            widest = Math.Max(widest, TextRenderer.MeasureText(value, cellFont).Width + cellPad + extra);
        return Math.Max(preferred, widest);
    }

    /// <summary>Fill columns share the spare width but never shrink below <see cref="UnitColumnWidthNeeded"/>.</summary>
    private void FitUnitColumns()
    {
        foreach (var (name, preferred) in UnitColumnWidths)
        {
            var column = _gridUnits.Columns[name]!;
            var needed = UnitColumnWidthNeeded(column, preferred);
            if (column.MinimumWidth != needed)
                column.MinimumWidth = needed;
            column.FillWeight = needed;
        }
    }

    /// <summary>True when every packaging column is at least as wide as its header and values need.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UnitColumnsFitForTests =>
        UnitColumnWidths.All(c => _gridUnits.Columns[c.Column]!.Width >= UnitColumnWidthNeeded(_gridUnits.Columns[c.Column]!, c.Width))
        && EquivalentCellsFitForTests;

    /// <summary>True when all columns fit the grid's width, so no horizontal scrolling is needed.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UnitColumnsFitWithoutScrollForTests =>
        _gridUnits.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.Width) <= _gridUnits.DisplayRectangle.Width;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(string Header, string ToolTip)> UnitColumnHeadersForTests =>
        _gridUnits.Columns.Cast<DataGridViewColumn>().OrderBy(c => c.DisplayIndex).Select(c => (c.HeaderText, c.ToolTipText)).ToList();

    /// <summary>Width the «المعادل» column needs so its header and every sentence show whole.</summary>
    private int EquivalentWidthNeeded()
    {
        var column = _gridUnits.Columns["Factor"]!;
        var cellFont = _gridUnits.StateCommon.DataCell.Content.Font ?? _gridUnits.Font;
        var headerFont = _gridUnits.StateCommon.HeaderColumn.Content.Font ?? _gridUnits.Font;
        var cellPad = _gridUnits.StateCommon.DataCell.Content.Padding.Horizontal + column.DefaultCellStyle.Padding.Horizontal
                      + _gridUnits.DefaultCellStyle.Padding.Horizontal;
        var headerPad = _gridUnits.StateCommon.HeaderColumn.Content.Padding.Horizontal
                        + _gridUnits.ColumnHeadersDefaultCellStyle.Padding.Horizontal;
        var widest = TextRenderer.MeasureText(column.HeaderText, headerFont).Width + headerPad;
        foreach (var row in UnitRows())
            widest = Math.Max(widest, TextRenderer.MeasureText(CellText(row, "Factor"), cellFont).Width + cellPad);
        return Math.Max(EquivalentMinWidth, widest + 16);
    }

    private void FitEquivalentColumn()
    {
        var column = _gridUnits.Columns["Factor"]!;
        var needed = EquivalentWidthNeeded();
        if (column.Width != needed)
            column.Width = needed;
    }

    /// <summary>True when the «المعادل» column shows its header and every sentence without an ellipsis, with full tooltips.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool EquivalentCellsFitForTests =>
        _gridUnits.Columns["Factor"]!.Width >= EquivalentWidthNeeded()
        && UnitRows().All(row => row.Cells["Factor"].ToolTipText == Convert.ToString(row.Cells["Factor"].Value, CultureInfo.InvariantCulture));

    /// <summary>«المعادل بالحبة», «المعادل بالباكت»; names that already carry «ال» take «بـ».</summary>
    private static string EquivalentHeader(string baseName) =>
        baseName.StartsWith("ال", StringComparison.Ordinal) ? $"المعادل بـ{baseName}" : $"المعادل بال{baseName}";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string UnitsStatusForTests => _lblUnitsStatus.Text.Replace("\u200F", "", StringComparison.Ordinal);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> ContainerChoicesForTests(int row) =>
        ((DataGridViewComboBoxCell)UnitRows().ElementAt(row).Cells["Contains"]).Items.Cast<object>().Select(o => o.ToString()!).ToList();

    public void SetBaseUnitForTests(string name) => SelectBaseUnit(name);

    /// <summary>Types a custom base name and presses Enter.</summary>
    public void TypeBaseUnitForTests(string text)
    {
        _txtBaseUnit.Text = text;
        OnBaseUnitChanged();
    }

    /// <summary>Types a unit name into a row; <paramref name="commit"/> leaves the cell afterwards.</summary>
    public void TypeNameForTests(int row, string text, bool commit)
    {
        _gridUnits.CurrentCell = _gridUnits.Rows[row].Cells["Name"];
        _gridUnits.BeginEdit(true);
        if (_gridUnits.EditingControl is ComboBox editor)
            editor.Text = text;
        RefreshUnits();
        if (commit)
            _gridUnits.EndEdit();
        Application.DoEvents();
    }

    /// <summary>Picks the base unit the way a user does: focus the list, then change its selection.</summary>
    public void PickBaseUnitForTests(string name)
    {
        _txtBaseUnit.Focus();
        SelectBaseUnit(name);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int BodyScrollForTests
    {
        get => -_body.AutoScrollPosition.Y;
        set => _body.AutoScrollPosition = new Point(0, value);
    }

    /// <summary>True when the base-unit list is inside the visible part of the scrolled body.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool BaseUnitVisibleForTests => _body.ClientRectangle.Contains(_txtBaseUnit.Bounds);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UnitNameIsDropDownForTests => _gridUnits.Columns["Name"] is DataGridViewComboBoxColumn;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> NameChoicesForTests(int row) =>
        ((DataGridViewComboBoxCell)UnitRows().ElementAt(row).Cells["Name"]).Items.Cast<object>().Select(o => o.ToString()!).ToList();

    /// <summary>True when the «أصغر وحدة بيع» caption fits its label on one line.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool BaseUnitCaptionFits =>
        TextRenderer.MeasureText(_lblBaseUnit.Text, _lblBaseUnit.Font).Width <= _lblBaseUnit.Width - _lblBaseUnit.Padding.Horizontal;

    /// <summary>True when the bottom hint is an RTL paragraph tall enough for its wrapped text.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool BottomHintIsRtlAndFits =>
        _lblHint.RightToLeft == RightToLeft.Yes && _lblHint.Height >= SentenceHeight(_lblHint, _lblHint.Width)
        && _lblPackHint.Height >= SentenceHeight(_lblPackHint, _lblPackHint.Width);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> BaseUnitChoicesForTests => _txtBaseUnit.Items.Cast<object>().Select(o => o.ToString()!).ToList();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string BaseUnitForTests => BaseName;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string FactorHeaderForTests => _gridUnits.Columns["Factor"]!.HeaderText;

    public void SaveForTests()
    {
        SuppressDialogsForTests = true;
        SaveMedicine();
    }

    private void SaveMedicine()
    {
        try
        {
            // Resolve before touching the catalog so an invalid unit definition saves nothing.
            var extras = ResolveUnits();
            var prices = ReadUnitPrices();
            LastErrorForTests = null;
            var med = _existing ?? SavedMedicine ?? new Medicine();
            med.ArabicName = _txtArabicName.Text.Trim();
            med.Barcode = string.IsNullOrWhiteSpace(_txtBarcode.Text) ? null : _txtBarcode.Text.Trim();
            med.ScientificName = string.IsNullOrWhiteSpace(_txtScientific.Text) ? null : _txtScientific.Text.Trim();
            med.Category = string.IsNullOrWhiteSpace(_txtCategory.Text) ? null : _txtCategory.Text.Trim();
            med.Strength = string.IsNullOrWhiteSpace(_txtStrength.Text) ? null : _txtStrength.Text.Trim();
            med.Unit = string.IsNullOrWhiteSpace(_txtUnit.Text) ? "أقراص" : _txtUnit.Text.Trim();
            med.DefaultPurchasePriceMinor = Money.FromDecimal(_numPurchasePrice.Value);
            med.SalePriceMinor = Money.FromDecimal(_numSalePrice.Value);
            med.ReorderLevel = (int)_numReorder.Value;
            med.IsActive = true;

            var userId = _services.RequireUserId();
            SavedMedicine = _services.MedicineRegistration.RegisterOrUpdate(med, userId);

            _services.MedicineUnits.ReplaceForMedicine(SavedMedicine.Id,
                extras.Select(u => prices.TryGetValue(u.UnitNameAr, out var p)
                    ? (u.UnitNameAr, u.FactorToBase, p.Purchase, p.Sale)
                    : (u.UnitNameAr, u.FactorToBase, (long?)null, (long?)null)),
                userId);

            if (_existing is null)
            {
                var openingQty = (int)_numOpeningQty.Value;
                if (openingQty > 0)
                {
                    var batch = _txtBatch.Text.Trim();
                    if (string.IsNullOrWhiteSpace(batch))
                        throw new ArgumentException("أدخل رقم التشغيلة للكمية الافتتاحية.");

                    _services.Medicines.AddOrAdjustBatch(
                        SavedMedicine.Id,
                        batch,
                        _dtExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        openingQty,
                        SavedMedicine.DefaultPurchasePriceMinor,
                        StockMovementTypes.Adjustment,
                        "كمية افتتاحية عند إضافة الدواء",
                        userId);
                }
            }

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            var message = ex.Message;
            if (_existing is null && SavedMedicine is not null)
                message += "\nتم حفظ الدواء. أعد الحفظ لإضافة الكمية، أو استخدم تعديل الكمية من المخزون.";
            LastErrorForTests = message;
            if (SuppressDialogsForTests)
                return;
            AppTheme.ShowRtlMessage(this, message, "تعذر حفظ الدواء",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
