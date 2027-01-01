using Krypton.Toolkit;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Services;

/// <summary>Pieces shared by the cashier's and the manager's shift screens.</summary>
internal static class CashierUi
{
    public static KryptonDataGridView Grid(params string[] headers)
    {
        var grid = new KryptonDataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        AppTheme.StyleDataGrid(grid);
        grid.RightToLeft = RightToLeft.Yes;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        SetColumns(grid, headers);
        PopupStyle.PrepareGrid(grid, openOnDoubleClick: false);
        return grid;
    }

    public static void SetColumns(DataGridView grid, IEnumerable<string> headers)
    {
        grid.Rows.Clear();
        grid.Columns.Clear();
        foreach (var header in headers)
            grid.Columns.Add(header, header);
    }

    public static void Fill(KryptonDataGridView grid, IEnumerable<string[]> rows, IReadOnlyList<object?>? tags = null)
    {
        grid.Rows.Clear();
        var index = 0;
        foreach (var row in rows)
        {
            var at = grid.Rows.Add(row.Cast<object>().ToArray());
            grid.Rows[at].Tag = tags?[index];
            index++;
        }
        AppTheme.FitArabicGridColumns(grid, maxColWidth: 260);
    }

    public static Panel Card(Control content)
    {
        var card = AppTheme.CreateCardPanel(new Padding(12));
        card.Dock = DockStyle.Fill;
        card.Controls.Add(content);
        return card;
    }

    /// <summary>Buttons or filters from the right edge, wrapping on a narrow window.</summary>
    public static FlowLayoutPanel Bar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true, BackColor = Color.White, Padding = new Padding(0, 4, 0, 8), RightToLeft = RightToLeft.No
        };
        foreach (var control in controls)
        {
            control.Margin = new Padding(8, 4, 0, 4);
            if (control is KryptonButton button)
                button.Size = new Size(TextRenderer.MeasureText(button.Text, AppTheme.FontBold(10.5f)).Width + 44, 42);
            bar.Controls.Add(control);
        }
        return bar;
    }

    public static Label Note(DockStyle dock = DockStyle.Top)
    {
        var label = new Label
        {
            Dock = dock, Font = AppTheme.FontRegular(10.5f), ForeColor = AppTheme.TextPrimary, BackColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight, RightToLeft = RightToLeft.No, Padding = new Padding(4)
        };
        PopupStyle.AutoHeight(label);
        return label;
    }

    public static string TotalsText(CashierShiftTotals t, string cur)
    {
        var parts = new List<string> { $"الفواتير: {t.SalesCount}", $"صافي المبيعات: {Money.Format(t.SalesNetMinor, cur)}", $"نقداً: {Money.Format(t.CashMinor, cur)}" };
        void Add(string label, long minor)
        {
            if (minor != 0)
                parts.Add($"{label}: {Money.Format(minor, cur)}");
        }
        Add("بطاقة", t.CardMinor);
        Add("تحويل بنكي", t.BankMinor);
        Add("أخرى", t.OtherMinor);
        Add("آجل", t.CreditMinor);
        Add("ديون محصّلة", t.DebtCollectedMinor);
        Add("مرتجع نقدي", t.CashRefundMinor);
        return string.Join(" · ", parts);
    }

    public static FieldsForm ReturnForm(AppServices services, ShiftHandover voucher)
    {
        KryptonTextBox reason = null!;
        var requestId = Guid.NewGuid().ToString("D");
        var form = new FieldsForm("إعادة سند للتصحيح", "إعادة للكاشير",
            () => services.CashierShifts.Return(voucher.Id, reason.Text, services.CurrentUser!, requestId));
        form.AddNote($"السند {voucher.VoucherNumber}\nيبقى السند في السجل، ويرسل الكاشير سنداً مصحّحاً.");
        reason = form.AddText("سبب الإعادة (إلزامي)", tall: true);
        return form;
    }

    public static void OpenShift(Control owner, AppServices services, string? shiftId)
    {
        if (shiftId is null)
            return;
        Try(owner, () =>
        {
            using var form = new ShiftDetailForm(services, shiftId);
            form.ShowDialog(owner.FindForm());
        });
    }

    /// <summary>Tells the user what is missing, so a pressed button never stays silent.</summary>
    public static void Hint(Control owner, string text) =>
        AppTheme.ShowRtlMessage(owner.FindForm(), text, "تنبيه", MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>Shows a refused operation in the user's words instead of failing.</summary>
    public static bool Try(Control owner, Action work)
    {
        try
        {
            work();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            AppTheme.ShowRtlMessage(owner.FindForm(), ex.Message, "تعذر تنفيذ العملية", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }
}
