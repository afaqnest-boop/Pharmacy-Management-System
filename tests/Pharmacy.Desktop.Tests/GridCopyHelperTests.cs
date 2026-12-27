using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;
using Xunit;

namespace Pharmacy.Desktop.Tests;

public sealed class GridCopyHelperTests
{
    private static readonly string LongDetails = string.Join(" ", Enumerable.Repeat("تفصيل طويل", 60));

    [Fact]
    public void Fields_UseArabicHeadersAndFullValues_WithoutInternalColumnsOrMarks()
    {
        RunSta(() =>
        {
            using var grid = SampleGrid();
            var fields = GridCopyHelper.BuildFields(grid.Rows[0]);
            Assert.Equal(["الوقت", "رمز الحساب", "التفاصيل", "ملاحظة"], fields.Select(f => f.Header));
            Assert.Equal(["2026/12/27 14:51", "ACC-1", LongDetails, ""], fields.Select(f => f.Value));

            var withBatch = GridCopyHelper.BuildFields(grid.Rows[0], "Batch");
            Assert.Contains(new GridField("التشغيلة", "B-7"), withBatch);

            grid.Columns["Details"]!.DisplayIndex = 0;
            Assert.Equal("التفاصيل", GridCopyHelper.BuildFields(grid.Rows[0])[0].Header);
        });
    }

    [Fact]
    public void Row_IsFormattedAsHeaderColonValueLines()
    {
        var text = GridCopyHelper.FormatRow([new("النوع", "مرتجع"), new("المبلغ", "15.00"), new("ملاحظة", "")]);
        Assert.Equal(string.Join(Environment.NewLine, "النوع: مرتجع", "المبلغ: 15.00", "ملاحظة: —"), text);
    }

    [Fact]
    public void Dialog_ShowsReadOnlySelectableText_AndCopiesAll()
    {
        RunSta(() =>
        {
            using var grid = SampleGrid();
            var fields = GridCopyHelper.BuildFields(grid.Rows[0]);
            using var dialog = new GridRowDetailDialog(fields) { StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400) };
            dialog.Show();
            var box = dialog.TextForTests;
            Assert.True(box.ReadOnly && box.Multiline && box.Enabled);
            Assert.Equal(ScrollBars.Vertical, box.ScrollBars);
            Assert.Equal(GridCopyHelper.FormatRow(fields), box.Text);
            Assert.Contains(LongDetails, box.Text);

            Assert.Equal([box.Text], Copied(dialog.CopyAllForTests));
        });
    }

    [Fact]
    public void MenuAndShortcuts_CopyTheClickedCellOrTheWholeRow()
    {
        RunSta(() =>
        {
            using var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-2400, -2400), Size = new Size(900, 400) };
            using var grid = SampleGrid();
            grid.Dock = DockStyle.Fill;
            var menu = GridCopyHelper.Attach(grid);
            host.Controls.Add(grid);
            host.Show();
            grid.Rows.Add("id-2", "2026/12/28 09:00", "ACC-2", "B-8", "قصير", "");
            grid.CurrentCell = grid.Rows[0].Cells["When"];
            var secondRow = GridCopyHelper.FormatRow(GridCopyHelper.BuildFields(grid.Rows[1]));

            // Right-click on another row's cell moves the selection there and copies from it.
            var cell = grid.GetCellDisplayRectangle(grid.Columns["Account"]!.Index, 1, false);
            RightClick(grid, cell.X + cell.Width / 2, cell.Y + cell.Height / 2);
            Assert.Equal(1, grid.CurrentCell!.RowIndex);
            menu.Show(host, Point.Empty);
            Assert.Equal(["عرض التفاصيل", "نسخ الخلية", "نسخ الصف"], menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text));
            Assert.Equal(["ACC-2"], Copied(() => Item(menu, "نسخ الخلية").PerformClick()));
            Assert.Equal([secondRow], Copied(() => Item(menu, "نسخ الصف").PerformClick()));
            menu.Close();

            // A right-click on the header has no row, so no menu opens.
            RightClick(grid, cell.X + cell.Width / 2, 5);
            menu.Show(host, Point.Empty);
            Assert.False(menu.Visible);

            Assert.Equal(["ACC-2"], Copied(() => Press(grid, Keys.Control | Keys.C)));
            Assert.Equal([secondRow], Copied(() => Press(grid, Keys.Control | Keys.Shift | Keys.C)));
            grid.CurrentCell = grid.Rows[1].Cells["Note"];
            Assert.Empty(Copied(() => Press(grid, Keys.Control | Keys.C)));
        });
    }

    [Fact]
    public void RequestedScreens_AllOfferTheMenuOnEveryGrid()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_grid_copy_{Guid.NewGuid():N}.db");
        RunSta(() =>
        {
            using var services = new AppServices(dbPath);
            services.CurrentUser = services.Users.Authenticate("admin", "1234");
            Control[] screens =
            [
                new UserActivityForm(services), new ReturnsLogControl(services), new InventoryControl(services),
                new InventoryCountControl(services), new AccountingControl(services), new CashboxControl(services),
                new ReportsControl(services), new CustomersControl(services), new SuppliersControl(services)
            ];
            foreach (var screen in screens)
            {
                using (screen)
                {
                    var grids = Flatten(screen is KryptonForm form ? AppTheme.ClientHost(form) : screen).OfType<DataGridView>().ToList();
                    Assert.True(grids.Count > 0, screen.GetType().Name);
                    Assert.All(grids, g => Assert.True(g.ContextMenuStrip?.Items.Count == 4, screen.GetType().Name));
                }
            }
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); } catch { /* best-effort */ }
        }
    }

    private static KryptonDataGridView SampleGrid()
    {
        var grid = new KryptonDataGridView { AllowUserToAddRows = false, ReadOnly = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
        grid.Columns.Add("Id", "Id");
        grid.Columns["Id"]!.Visible = false;
        grid.Columns.Add("When", "الوقت");
        grid.Columns.Add("Account", "رمز_الحساب");
        grid.Columns.Add("Batch", "التشغيلة");
        grid.Columns["Batch"]!.Visible = false;
        grid.Columns.Add("Details", "التفاصيل");
        grid.Columns.Add("Note", "ملاحظة");
        grid.Columns.Add(new DataGridViewButtonColumn { Name = "Edit", HeaderText = "تعديل" });
        grid.Rows.Add("id-1", "\u202A2026/12/27 14:51\u202C", "\u200EACC-1", "B-7", LongDetails, "");
        return grid;
    }

    private static ToolStripMenuItem Item(ContextMenuStrip menu, string text) =>
        menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == text);

    private static List<string> Copied(Action action)
    {
        var copied = new List<string>();
        var original = GridCopyHelper.WriteClipboard;
        GridCopyHelper.WriteClipboard = copied.Add;
        try { action(); }
        finally { GridCopyHelper.WriteClipboard = original; }
        return copied;
    }

    private static void RightClick(DataGridView grid, int x, int y) =>
        Raise(grid, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, x, y, 0));

    private static void Press(DataGridView grid, Keys keys) => Raise(grid, "OnKeyDown", new KeyEventArgs(keys));

    private static void Raise(DataGridView grid, string method, EventArgs args) =>
        typeof(DataGridView).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(grid, [args]);

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة اختبار النسخ.");
        Assert.True(failure is null, failure?.ToString());
    }
}
