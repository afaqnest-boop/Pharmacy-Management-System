using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public class GridPageScrollHostTests
{
    [Fact]
    public void HeightHelper_CountsHeaderTenRowsAndPager()
    {
        RunSta(() =>
        {
            using var grid = NewGrid();
            var rowH = grid.RowTemplate.Height;

            Assert.Equal(10, AppTheme.MinVisibleGridRows);
            Assert.Equal(10 * rowH, AppTheme.GridHeightForRows(grid, 10) - AppTheme.GridHeightForRows(grid, 0));
            Assert.Equal(AppTheme.GridHeightForRows(grid, 10, 48), AppTheme.MinimumGridHeight(grid, 48));
            Assert.Equal(48, AppTheme.MinimumGridHeight(grid, 48) - AppTheme.MinimumGridHeight(grid));
            Assert.True(AppTheme.GridHeightForRows(grid, 0) >= grid.ColumnHeadersHeight);
            Assert.Equal(AppTheme.GridHeightForRows(grid, 0), AppTheme.GridHeightForRows(grid, -3));
        });
    }

    [Fact]
    public void HorizontalOnlyScroll_SurvivesColumnRefit_OtherGridsKeepBoth()
    {
        RunSta(() =>
        {
            using var paged = NewGrid();
            using var plain = NewGrid();
            AppTheme.UseHorizontalGridScroll(paged);

            AppTheme.FitArabicGridColumns(paged);
            AppTheme.FitArabicGridColumns(plain);
            AppTheme.StyleDataGrid(paged);

            Assert.True(AppTheme.UsesHorizontalGridScroll(paged));
            Assert.Equal(ScrollBars.Horizontal, paged.ScrollBars);
            Assert.False(AppTheme.UsesHorizontalGridScroll(plain));
            Assert.Equal(ScrollBars.Both, plain.ScrollBars);
        });
    }

    [Fact]
    public void FullPage_ShowsTenWholeRows_PageScrolls_FooterPinned_PagerAndShowAllKept()
    {
        RunSta(() =>
        {
            using var screen = BuildScreen(new Size(900, 420), rows: 25, wideColumns: false);
            var (form, host, grid, pager, footerButton) = screen;

            Assert.Equal(ScrollBars.Horizontal, grid.ScrollBars);
            Assert.Equal(10, pager.Bar.PageSize);
            Assert.Equal(25, pager.TotalCount);
            Assert.Equal(10, grid.Rows.Count);
            Assert.Equal(10, grid.DisplayedRowCount(false));
            Assert.True(grid.Height >= AppTheme.GridHeightForContent(grid), $"{grid.Height} < {AppTheme.GridHeightForContent(grid)}");

            Assert.True(host.VerticalScroll.Visible, "page should scroll when ten rows do not fit the window");
            Assert.True(host.Content.Height > host.ClientSize.Height);

            Assert.False(host.Content.Contains(footerButton));
            Assert.True(form.ClientRectangle.Contains(form.RectangleToClient(footerButton.RectangleToScreen(footerButton.ClientRectangle))));

            var before = -host.AutoScrollPosition.Y;
            grid.Wheel(-120);
            Application.DoEvents();
            Assert.True(-host.AutoScrollPosition.Y > before, "wheel over the grid should scroll the page");
            Assert.True(form.ClientRectangle.Contains(form.RectangleToClient(footerButton.RectangleToScreen(footerButton.ClientRectangle))));

            pager.Bar.GoToPage(1);
            Application.DoEvents();
            Assert.Equal(10, grid.Rows.Count);
            Assert.Equal("11", grid.Rows[0].Cells[0].Value?.ToString());

            pager.ShowAll();
            Assert.Equal(25, grid.Rows.Count);
            pager.ShowPage();
            Assert.Equal(10, grid.Rows.Count);
        });
    }

    [Fact]
    public void FewerThanTenRows_NoPageScroll_NoPaddingRows()
    {
        RunSta(() =>
        {
            using var screen = BuildScreen(new Size(900, 900), rows: 3, wideColumns: false);
            var (_, host, grid, pager, _) = screen;

            Assert.Equal(3, grid.Rows.Count);
            Assert.Equal(3, pager.TotalCount);
            Assert.Equal(3, grid.DisplayedRowCount(false));
            Assert.False(host.VerticalScroll.Visible);
            Assert.Equal(host.ClientSize.Height, host.Content.Height);
            Assert.Equal(ScrollBars.Horizontal, grid.ScrollBars);
        });
    }

    [Fact]
    public void WideColumns_KeepHorizontalScroll_AndStillShowTenWholeRows()
    {
        RunSta(() =>
        {
            using var screen = BuildScreen(new Size(700, 420), rows: 12, wideColumns: true);
            var (_, host, grid, _, _) = screen;

            Assert.Equal(ScrollBars.Horizontal, grid.ScrollBars);
            Assert.Contains(grid.Controls.OfType<HScrollBar>(), bar => bar.Visible);
            Assert.DoesNotContain(grid.Controls.OfType<VScrollBar>(), bar => bar.Visible);
            Assert.Equal(10, grid.DisplayedRowCount(false));
            Assert.True(host.VerticalScroll.Visible);
        });
    }

    private static TestGrid NewGrid()
    {
        var grid = new TestGrid { Dock = DockStyle.Fill };
        AppTheme.StyleDataGrid(grid);
        grid.AllowUserToAddRows = false;
        grid.Columns.Add("No", "الرقم");
        grid.Columns.Add("Name", "الاسم");
        grid.Columns.Add("Qty", "الكمية");
        return grid;
    }

    private static TestScreen BuildScreen(Size size, int rows, bool wideColumns)
    {
        var form = new Form
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-2400, -2400),
            Size = size,
            ShowInTaskbar = false
        };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 60 };
        var footerButton = new Button { Text = "حفظ", Location = new Point(12, 10), Size = new Size(120, 40) };
        footer.Controls.Add(footerButton);
        var toolbar = new Panel { Dock = DockStyle.Top, Height = 50 };
        var gridHost = new Panel { Dock = DockStyle.Fill };

        var grid = NewGrid();
        if (wideColumns)
        {
            foreach (DataGridViewColumn column in grid.Columns)
            {
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                column.Width = 400;
            }
        }
        gridHost.Controls.Add(grid);
        var pager = CapturedGridPager.Attach(gridHost, grid);
        form.Controls.Add(gridHost);
        form.Controls.Add(toolbar);
        form.Controls.Add(footer);

        for (var i = 1; i <= rows; i++)
            grid.Rows.Add(i.ToString(), $"صنف {i}", i * 2);
        pager.Capture(resetPage: true);

        var host = GridPageScrollHost.Wrap(form, [footer], grid);
        form.Show();
        for (var i = 0; i < 4; i++)
            Application.DoEvents();
        host.RelayoutNow();
        Application.DoEvents();
        return new TestScreen(form, host, grid, pager, footerButton);
    }

    private sealed record TestScreen(Form Form, GridPageScrollHost Host, TestGrid Grid, CapturedGridPager Pager, Button FooterButton) : IDisposable
    {
        public void Dispose() => Form.Dispose();
    }

    private sealed class TestGrid : KryptonDataGridView
    {
        public void Wheel(int delta) => OnMouseWheel(new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, delta));
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار تخطيط الجداول.");
        Assert.True(failure is null, failure?.ToString());
    }
}
