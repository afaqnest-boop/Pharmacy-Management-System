using System.ComponentModel;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Forms;

/// <summary>
/// Mixed quantity for one purchase or count line (e.g. 2 كرتون + 3 باكت + 5 حبة), one field per unit of the medicine from the
/// largest down to its smallest sellable unit. The result is the total in that smallest unit plus the parts entered.
/// </summary>
public sealed class CompositeQuantityForm : KryptonForm
{
    private readonly List<(string Name, int Factor, KryptonNumericUpDown Field)> _rows = [];
    private readonly string _baseName;
    private readonly Label _lblSummary = new();
    private readonly KryptonButton _btnOk = new() { Text = "اعتماد" };
    private readonly KryptonButton _btnClear = new() { Text = "مسح" };
    private readonly KryptonButton _btnCancel = new() { Text = "إلغاء" };

    /// <summary>Parts with a quantity above zero, largest unit first.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<PackagingBreakdownPart> Parts { get; private set; } = [];

    /// <summary>Total in the smallest sellable unit; 0 when nothing is entered.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int BaseQuantity { get; private set; }

    /// <param name="units">The medicine's selectable units (name, factor to the stored base); the factor-1 unit is the base.</param>
    /// <param name="initial">Previously entered parts to start from.</param>
    public CompositeQuantityForm(IEnumerable<(string Name, int Factor)> units, IEnumerable<PackagingBreakdownPart>? initial = null)
    {
        var ordered = units
            .Where(u => !string.IsNullOrWhiteSpace(u.Name) && u.Factor >= 1)
            .GroupBy(u => u.Factor).Select(g => g.First())
            .OrderByDescending(u => u.Factor)
            .ToList();
        if (ordered.Count == 0 || ordered[^1].Factor != 1)
            ordered.Add((PackagingUnitNames.Base, 1));
        _baseName = ordered[^1].Name;

        Text = "كمية مركّبة";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 8),
            RightToLeft = RightToLeft.Yes
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var initialByName = (initial ?? []).GroupBy(p => p.UnitNameAr).ToDictionary(g => g.Key, g => g.Sum(p => p.Quantity));
        foreach (var (name, factor) in ordered)
        {
            var caption = new Label
            {
                Text = factor == 1 ? $"\u200F{name}" : $"\u200F{name} (= {factor} {_baseName})",
                Font = AppTheme.FontBold(10.5f),
                ForeColor = AppTheme.TextPrimary,
                AutoSize = false,
                Dock = DockStyle.Fill,
                RightToLeft = RightToLeft.Yes,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(4),
                Margin = new Padding(0, 4, 0, 4)
            };
            var field = new KryptonNumericUpDown { Minimum = 0, Maximum = 100_000, Width = 140, Margin = new Padding(0, 4, 0, 4) };
            AppTheme.StyleNumeric(field);
            if (initialByName.TryGetValue(name, out var q))
                field.Value = Math.Min(field.Maximum, q);
            field.ValueChanged += (_, _) => Recalculate();
            _rows.Add((name, factor, field));

            body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, Math.Max(AppTheme.InputHeight(), 40) + 8));
            body.Controls.Add(caption, 0, body.RowCount - 1);
            body.Controls.Add(field, 1, body.RowCount - 1);
        }

        // The summary mixes numbers, «+» and «=»: an RTL paragraph keeps the runs in reading order.
        _lblSummary.Font = AppTheme.FontBold(10.5f);
        _lblSummary.ForeColor = AppTheme.PrimaryDark;
        _lblSummary.AutoSize = false;
        _lblSummary.Dock = DockStyle.Fill;
        _lblSummary.RightToLeft = RightToLeft.Yes;
        _lblSummary.TextAlign = ContentAlignment.TopLeft;
        _lblSummary.Padding = new Padding(4, 8, 4, 8);
        body.RowCount++;
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        body.Controls.Add(_lblSummary, 0, body.RowCount - 1);
        body.SetColumnSpan(_lblSummary, 2);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 62,
            BackColor = Color.White,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(20, 8, 20, 12),
            RightToLeft = RightToLeft.No
        };
        AppTheme.StylePrimaryButton(_btnOk, 10.5f);
        AppTheme.StyleSecondaryButton(_btnClear, 10.5f);
        AppTheme.StyleSecondaryButton(_btnCancel, 10.5f);
        foreach (var b in new[] { _btnOk, _btnClear, _btnCancel })
        {
            b.Size = new Size(110, 40);
            b.Margin = new Padding(8, 0, 0, 0);
            footer.Controls.Add(b);
        }
        _btnOk.Click += (_, _) => Accept();
        _btnClear.Click += (_, _) =>
        {
            foreach (var row in _rows)
                row.Field.Value = 0;
        };
        _btnCancel.DialogResult = DialogResult.Cancel;
        CancelButton = _btnCancel;
        AcceptButton = _btnOk;

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(body);
        host.Controls.Add(footer);
        ClientSize = new Size(460, body.GetPreferredSize(new Size(460, 0)).Height + footer.Height + 24);
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
        Recalculate();
    }

    private void Recalculate()
    {
        try
        {
            Parts = _rows.Where(r => r.Field.Value > 0)
                .Select(r => new PackagingBreakdownPart(r.Name, r.Factor, (int)r.Field.Value))
                .ToList();
            BaseQuantity = PackagingUnitRules.CompositeToBase(Parts.Select(p => (p.Quantity, p.FactorToBase)));
            _lblSummary.ForeColor = AppTheme.PrimaryDark;
            _lblSummary.Text = "\u200F" + (Parts.Count == 0
                ? "أدخل كمية في وحدة واحدة على الأقل."
                : $"المجموع: {PackagingUnitRules.FormatComposite(Parts)} = {BaseQuantity} {_baseName}");
            _btnOk.Enabled = BaseQuantity > 0;
        }
        catch (ArgumentException ex)
        {
            Parts = [];
            BaseQuantity = 0;
            _lblSummary.ForeColor = Color.FromArgb(185, 28, 28);
            _lblSummary.Text = "\u200F" + ex.Message;
            _btnOk.Enabled = false;
        }
    }

    private void Accept()
    {
        if (BaseQuantity <= 0)
            return;
        DialogResult = DialogResult.OK;
        Close();
    }

    public void SetQuantityForTests(string unitName, int quantity) =>
        _rows.Single(r => r.Name == unitName).Field.Value = quantity;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<string> UnitNamesForTests => _rows.Select(r => r.Name).ToList();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SummaryForTests => _lblSummary.Text.Replace("\u200F", "", StringComparison.Ordinal);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SummaryIsRtlAndFits =>
        _lblSummary.RightToLeft == RightToLeft.Yes
        && _lblSummary.Height >= TextRenderer.MeasureText(_lblSummary.Text, _lblSummary.Font,
            new Size(Math.Max(40, _lblSummary.Width - _lblSummary.Padding.Horizontal), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.RightToLeft).Height + _lblSummary.Padding.Vertical;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CanAcceptForTests => _btnOk.Enabled;
}
