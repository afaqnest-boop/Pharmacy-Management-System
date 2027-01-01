using System.Runtime.InteropServices;
using System.Text;
using Krypton.Toolkit;
using Pharmacy.Core.Entities;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Services;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Tests;

/// <summary>A button that cannot be pressed looks grey, a pressed button always answers, and captions and hints can be read.</summary>
public sealed class ButtonFeedbackUiTests
{
    [Fact]
    public void DisabledButtons_AreDrawnGrey_AndReturnToTheirColour()
    {
        RunSta(() =>
        {
            using var host = Offscreen(new Size(500, 300));
            var styles = new Action<KryptonButton>[]
            {
                b => AppTheme.StylePrimaryButton(b), b => AppTheme.StyleSuccessButton(b), b => AppTheme.StyleDangerButton(b),
                b => AppTheme.StyleSecondaryButton(b), b => AppTheme.StyleToolbarButton(b)
            };
            var buttons = styles.Select((style, i) =>
            {
                var button = new KryptonButton { Text = "تسجيل", Location = new Point(10, 10 + i * 54), Size = new Size(200, 44) };
                style(button);
                host.Controls.Add(button);
                return button;
            }).ToList();
            host.Show();
            Application.DoEvents();
            foreach (var button in buttons)
            {
                var ready = Fill(button);
                button.Enabled = false;
                Application.DoEvents();
                Assert.Equal(AppTheme.DisabledBack.ToArgb(), Fill(button).ToArgb());
                button.Enabled = true;
                Application.DoEvents();
                Assert.Equal(ready.ToArgb(), Fill(button).ToArgb());
                Assert.NotEqual(AppTheme.DisabledBack.ToArgb(), ready.ToArgb());
            }
        });
    }

    [Fact]
    public void CashierBoxes_WithNothingToActOn_SayWhatIsMissing()
    {
        RunWithServices(services =>
        {
            using var host = Offscreen(new Size(1200, 800));
            var control = new CashierBoxesControl(services);
            host.Controls.Add(control);
            host.Show();
            control.RefreshData();
            Application.DoEvents();
            var tabs = Flatten(control).OfType<PharmacyTabHost>().Single();
            void Says(int page, string button, string expected)
            {
                tabs.SelectPage(page);
                Application.DoEvents();
                var target = Flatten(control).OfType<KryptonButton>().First(b => b.Visible && PopupStyle.Plain(b.Text) == button);
                Assert.Contains(expected, MessageFrom(target.PerformClick));
            }
            Says(0, "مراجعة واعتماد", "لا توجد سندات بانتظار الاعتماد");
            Says(0, "إعادة للتصحيح", "لا توجد سندات بانتظار الاعتماد");
            Says(1, "عرض الوردية المفتوحة", "اختر كاشيراً");
            Says(1, "تعيين لكاشير", "لا يوجد صندوق بعد");
            Says(1, "تعديل", "لا يوجد صندوق بعد");
            Says(2, "تفاصيل الوردية", "لا توجد نتائج");
        });
    }

    [Theory]
    [InlineData(1100)]
    [InlineData(1366)]
    public void PurchaseEntry_QuantityCaptions_AreDistinctAndFit(int windowWidth)
    {
        RunWithServices(services =>
        {
            using var host = new Pharmacy.Desktop.Forms.MainForm(services)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-2600, 0), Size = new Size(windowWidth, 768)
            };
            host.Show();
            host.NavigateTo(AppNavKeys.Purchases);
            Application.DoEvents();
            var labels = Flatten(host).OfType<Label>().ToList();
            foreach (var text in new[] { "كمية الشراء", "كمية مجانية" })
            {
                var label = labels.Single(l => PopupStyle.Plain(l.Text) == text);
                var needed = TextRenderer.MeasureText(label.Text, label.Font).Width;
                Assert.True(needed <= label.Width, $"{text}: {needed} > {label.Width}");
            }
        });
    }

    [Fact]
    public void TextBoxHint_UsesTheSameFontAsTheText()
    {
        RunSta(() =>
        {
            using var box = new KryptonTextBox();
            AppTheme.StyleTextBox(box);
            Assert.Equal(box.StateCommon.Content.Font, box.CueHint.Font);
        });
    }

    private static Form Offscreen(Size size) =>
        new() { StartPosition = FormStartPosition.Manual, Location = new Point(-2600, 0), ClientSize = size };

    private static Color Fill(Control button)
    {
        using var picture = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
        return picture.GetPixel(12, button.Height / 2);
    }

    /// <summary>Runs the click, reads the message box it opens and closes it.</summary>
    private static string MessageFrom(Action click)
    {
        var said = "";
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) => EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "#32770")
                return true;
            EnumChildWindows(window, (child, _) =>
            {
                var text = new StringBuilder(500);
                GetWindowText(child, text, text.Capacity);
                said += text + " ";
                return true;
            }, IntPtr.Zero);
            PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
            return false;
        }, IntPtr.Zero);
        timer.Start();
        click();
        return said;
    }

    private static IEnumerable<Control> Flatten(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Flatten(c).Prepend(c));

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Assert.True(failure is null, failure?.ToString());
    }

    private static void RunWithServices(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_button_feedback_{Guid.NewGuid():N}.db");
        RunSta(() =>
        {
            using var services = new AppServices(dbPath);
            services.CurrentUser = services.Users.Authenticate("admin", "1234");
            body(services);
        });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(dbPath + suffix);
    }

    private delegate bool WindowProc(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowProc proc, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, WindowProc proc, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
