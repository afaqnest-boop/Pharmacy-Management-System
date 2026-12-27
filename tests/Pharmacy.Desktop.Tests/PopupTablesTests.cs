using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class PopupTablesTests
{
    [Fact]
    public void Rtl_KeepsDatesCodesAndRangesWhole_AndPlainRestoresTheText()
    {
        const string text = "فاتورة PUR-D01-2026-000001 · 2026/12/04 17:00\n31-60: 0.00 ر.ي · +90: 5.00 ر.ي";
        var shown = PopupStyle.Rtl(text);

        Assert.All(shown.Split('\n'), line => Assert.True(line.StartsWith('\u202B') && line.EndsWith('\u202C')));
        foreach (var run in new[] { "PUR-D01-2026-000001", "2026/12/04 17:00", "31-60", "+90" })
            Assert.Contains("\u202A" + run + "\u202C", shown);
        Assert.Equal(text, PopupStyle.Plain(shown));
        Assert.Equal(shown, PopupStyle.Rtl(shown));
    }

    [Fact]
    public void EveryPopupTable_OffersRowDetails()
    {
        // The packaging-units editor is typed into directly, so it has no row details.
        string[] editors = ["MedicineEditorForm.cs"];
        var forms = Path.Combine(RepositoryRoot(), "src", "Pharmacy.Desktop", "Forms");
        var missing = Directory.GetFiles(forms, "*.cs")
            .Where(file => !editors.Contains(Path.GetFileName(file)))
            .Where(file => File.ReadAllText(file) is var code && code.Contains("StyleDataGrid(")
                && !code.Contains("PopupStyle.PrepareGrid(") && !code.Contains("GridCopyHelper.Attach("))
            .Select(Path.GetFileName);
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(11, true)]
    public void Pager_HidesOnlyWhileRowsFitOnePage(int rows, bool shown)
    {
        RunSta(() =>
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-6000, 0), Size = new Size(600, 700) };
            var grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false };
            grid.Columns.Add("A", "A");
            form.Controls.Add(grid);
            var pager = CapturedGridPager.Attach(form, grid, hideWhenSinglePage: true);
            for (var i = 0; i < rows; i++)
                grid.Rows.Add($"{i}");
            pager.Capture(resetPage: true);
            form.Show();
            Assert.Equal(shown, pager.Bar.Visible);
            Assert.Equal(shown ? pager.Bar.Height : 0, pager.BarHeight);
        });
    }

    [Fact]
    public void PageScroll_DropsBothBarsWhenTheRowsFitAgain()
    {
        RunSta(() =>
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-6000, 0), Size = new Size(600, 400) };
            var body = new Panel { Dock = DockStyle.Fill };
            var grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false };
            grid.Columns.Add("A", "A");
            body.Controls.Add(grid);
            form.Controls.Add(body);
            var scroll = GridPageScrollHost.Wrap(body, null, grid);
            for (var i = 0; i < 30; i++)
                grid.Rows.Add($"{i}");
            form.Show();
            Application.DoEvents();
            Assert.True(scroll.VerticalScroll.Visible);
            Assert.False(scroll.HorizontalScroll.Visible);

            while (grid.Rows.Count > 2)
                grid.Rows.RemoveAt(0);
            Application.DoEvents();
            Assert.False(scroll.VerticalScroll.Visible);
            Assert.Equal(scroll.Size, scroll.ClientSize);
        });
    }

    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
