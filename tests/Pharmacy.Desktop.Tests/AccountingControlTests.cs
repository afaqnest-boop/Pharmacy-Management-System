using Krypton.Toolkit;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

public sealed class AccountingControlTests
{
    [Fact]
    public void AccountingScreen_OpensAndRefreshesWithoutError()
    {
        Run(services =>
        {
            using var main = new MainForm(services)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                Size = new Size(1280, 800)
            };
            main.Show();
            Application.DoEvents();
            main.NavigateTo("accounting");
            Application.DoEvents();
            Assert.Contains(Flatten(main), c => c is AccountingControl);
        });
    }

    [Fact]
    public void AccountingControl_RestyledLayoutKeepsPeriodFiltersAndPagerVisible()
    {
        Run(services =>
        {
            using var host = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2400, -2400),
                Size = new Size(1280, 800)
            };
            using var accounting = new AccountingControl(services) { Dock = DockStyle.Fill };
            host.Controls.Add(accounting);
            host.Show();
            accounting.RefreshData();
            Application.DoEvents();
            host.PerformLayout();
            Application.DoEvents();

            var periodBar = accounting.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Top);
            Assert.True(periodBar.AutoSize);
            var periodBounds = periodBar.RectangleToScreen(periodBar.ClientRectangle);
            foreach (var picker in Flatten(periodBar).OfType<KryptonDateTimePicker>())
            {
                Assert.True(picker.Height >= picker.MinimumSize.Height);
                var pickerBounds = picker.RectangleToScreen(picker.ClientRectangle);
                Assert.True(periodBounds.Contains(pickerBounds), "منتقي التاريخ مقصوص داخل شريط الفترة.");
            }

            var transfers = Assert.Single(Flatten(accounting).OfType<FinancialTransfersPanel>());
            Assert.DoesNotContain(Flatten(transfers), c => c is DateTimePicker or KryptonDateTimePicker);

            var reportPagerButtons = VisiblePagerButtons(accounting);
            Assert.Equal(2, reportPagerButtons.Count);
            Assert.All(reportPagerButtons, button => AssertFullyInside(host, button));

            SelectTab(accounting, "السجل الموحد");
            Application.DoEvents();
            host.PerformLayout();

            var controls = Flatten(accounting).ToList();
            Assert.Contains(controls, c => c.Visible && c.Text == "تصدير السجل");
            Assert.Contains(controls, c => c.Visible && c.Text == "طباعة السجل");
            Assert.Contains(controls, c => c.Visible && c.Text == "تصدير كشف الفترة");
            Assert.Contains(controls, c => c.Visible && c.Text == "طباعة كشف الفترة");
            AssertFullyInside(host, controls.First(c => c.Text == "تصدير السجل"));
            AssertFullyInside(host, controls.First(c => c.Text == "طباعة كشف الفترة"));

            foreach (var title in new[] { "افتتاحي", "وارد", "صادر", "تحويلات داخلية", "ختامي" })
            {
                var caption = controls.OfType<Label>().First(c => c.Text == title);
                var card = caption.Parent!;
                var value = card.Controls.OfType<Label>().First(c => c != caption);
                Assert.False(string.IsNullOrWhiteSpace(value.Text), title + " بلا قيمة.");
                var cardBounds = card.RectangleToScreen(card.ClientRectangle);
                var valueBounds = value.RectangleToScreen(value.ClientRectangle);
                Assert.True(cardBounds.Contains(valueBounds), "قيمة " + title + " مقصوصة داخل البطاقة.");
                Assert.True(value.Height >= 32, "ارتفاع قيمة " + title + " غير كافٍ.");
            }

            var periodGrid = controls.OfType<DataGridView>().First(g => g.Columns.Contains("تحويل_وارد"));
            Assert.False(periodGrid.AllowUserToAddRows);
            Assert.False(periodGrid.RowHeadersVisible);
            Assert.True(periodGrid.Rows.Count > 0);
            Assert.DoesNotContain(periodGrid.Rows.Cast<DataGridViewRow>(), r => r.IsNewRow);
            Assert.All(periodGrid.Rows.Cast<DataGridViewRow>(), row =>
            {
                Assert.True(row.Height >= 40, "ارتفاع صف كشف الفترة صغير.");
                Assert.False(string.IsNullOrWhiteSpace(row.Cells["الحساب"]?.Value?.ToString()), "صف كشف الفترة بلا حساب.");
            });
            Assert.True(periodGrid.ColumnHeadersVisible);
            Assert.True(periodGrid.Height >= periodGrid.ColumnHeadersHeight + 10 * 54, "كشف الفترة لا يعرض 10 صفوف.");
            Assert.Equal("تحويل وارد", periodGrid.Columns["تحويل_وارد"]!.HeaderText);
            Assert.Equal("تحويل صادر", periodGrid.Columns["تحويل_صادر"]!.HeaderText);
            Assert.DoesNotContain(periodGrid.Columns.Cast<DataGridViewColumn>(), c => c.HeaderText is "تحويل_وارد" or "تحويل_صادر");

            var ledgerGrid = controls.OfType<DataGridView>().First(g => g.Columns.Contains("مدين") && g.Columns.Contains("البيان"));
            Assert.False(ledgerGrid.AllowUserToAddRows);
            Assert.False(ledgerGrid.RowHeadersVisible);
            Assert.DoesNotContain(ledgerGrid.Rows.Cast<DataGridViewRow>(), r => r.IsNewRow);
            Assert.True(ledgerGrid.ColumnHeadersVisible);
            Assert.True(ledgerGrid.Height >= ledgerGrid.ColumnHeadersHeight + 10 * 54, "السجل التفصيلي لا يعرض 10 صفوف.");
            Assert.NotEqual(ScrollBars.Vertical, periodGrid.ScrollBars);
            Assert.NotEqual(ScrollBars.Both, periodGrid.ScrollBars);
            Assert.NotEqual(ScrollBars.Vertical, ledgerGrid.ScrollBars);
            Assert.NotEqual(ScrollBars.Both, ledgerGrid.ScrollBars);
            var scroll = Assert.Single(Flatten(accounting).OfType<PageScrollPanel>(), p => p.Visible && p.Controls.Count == 1);
            Assert.True(scroll.VerticalScroll.Visible || scroll.AutoScrollMinSize.Height > scroll.ClientSize.Height, "لا يوجد تمرير للشاشة.");
            AssertGridClearsItsPager(periodGrid, host);
            AssertGridClearsItsPager(ledgerGrid, host);
            scroll.AutoScrollPosition = new Point(0, scroll.AutoScrollMinSize.Height);
            Application.DoEvents();
            var ledgerPager = ledgerGrid.Parent!.Parent!.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<GridPagerBar>()).Single();
            AssertFullyInside(host, ledgerPager.Controls.Cast<Control>().SelectMany(Flatten).First(c => c.Text == "التالي"));
            if (ledgerGrid.Rows.Count == 0)
            {
                Assert.Contains(controls, c => c.Visible && c.Text.Contains("لا توجد حركات في الفترة", StringComparison.Ordinal));
                var ledgerPagers = VisiblePagerButtons(accounting);
                Assert.All(ledgerPagers, b => Assert.False(b.Enabled));
                Assert.Contains(controls, c => c.Visible && c.Text.Contains("لا توجد نتائج", StringComparison.Ordinal));
            }
            else
            {
                Assert.All(ledgerGrid.Rows.Cast<DataGridViewRow>(), row =>
                    Assert.False(string.IsNullOrWhiteSpace(row.Cells["الحساب"]?.Value?.ToString()), "صف السجل بلا حساب."));
            }

            SelectTab(accounting, "التحويلات");
            Application.DoEvents();
            Assert.Contains(Flatten(transfers), c => c.Visible && c.Text == "تحويل جديد");
            Assert.DoesNotContain(Flatten(transfers), c => c is DateTimePicker or KryptonDateTimePicker);
        });
    }

    private static void SelectTab(Control root, string title)
    {
        var tabs = Assert.Single(Flatten(root).OfType<PharmacyTabHost>());
        var index = title switch
        {
            "التقارير المحاسبية" => 0,
            "السجل الموحد" => 1,
            "الحسابات المالية" => 2,
            "التحويلات" => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(title), title, "تبويب محاسبي غير معروف.")
        };
        tabs.SelectPage(index);
    }

    private static List<Control> VisiblePagerButtons(Control root) =>
        Flatten(root)
            .Where(c => c.Text is "السابق" or "التالي" && AncestorsVisible(c))
            .ToList();

    private static bool AncestorsVisible(Control control)
    {
        for (var current = control; current is not null; current = current.Parent)
        {
            if (!current.Visible)
                return false;
        }

        return true;
    }

    private static void AssertGridClearsItsPager(DataGridView grid, Form host)
    {
        var section = grid.Parent!.Parent!;
        var pager = section.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<GridPagerBar>()).Single();
        var gridBounds = grid.RectangleToScreen(grid.ClientRectangle);
        var pagerBounds = pager.RectangleToScreen(pager.ClientRectangle);
        Assert.True(gridBounds.Bottom <= pagerBounds.Top, "الجدول يمتد فوق شريط الترقيم.");
        Assert.True(pagerBounds.Height >= 36, "شريط الترقيم بلا ارتفاع ظاهر.");
        foreach (var button in pager.Controls.Cast<Control>().SelectMany(Flatten).Where(c => c.Text is "السابق" or "التالي"))
        {
            Assert.True(button.Width > 0 && button.Height > 0, button.Text + " بلا مساحة ظاهرة.");
            var pagerRect = pager.RectangleToScreen(pager.ClientRectangle);
            var buttonRect = button.RectangleToScreen(button.ClientRectangle);
            Assert.True(pagerRect.Contains(buttonRect), button.Text + " مقصوص داخل شريط الترقيم.");
        }
        _ = host;
    }

    private static void AssertFullyInside(Form host, Control control)
    {
        var bounds = host.RectangleToScreen(host.ClientRectangle);
        var rect = control.RectangleToScreen(new Rectangle(Point.Empty, control.Size));
        Assert.True(rect.Width > 0 && rect.Height > 0, control.Text + " بلا مساحة ظاهرة.");
        Assert.True(bounds.Contains(rect), control.Text + " مقصوص خارج النافذة.");
    }

    private static IEnumerable<Control> Flatten(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Flatten(child))
                yield return nested;
        }
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_accounting_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "انتهت مهلة اختبار المحاسبة.");
        Assert.True(failure is null, failure?.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
