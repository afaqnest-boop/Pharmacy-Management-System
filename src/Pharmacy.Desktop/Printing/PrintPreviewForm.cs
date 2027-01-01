using System.Drawing.Printing;
using Krypton.Toolkit;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

/// <summary>Shows the pages exactly as they will print.</summary>
public sealed class PrintPreviewForm : KryptonForm
{
    private readonly SheetPrintDocument _document;
    private readonly PrintPreviewControl _pages = new();
    private readonly Label _position = new();
    private readonly KryptonButton _print, _choose, _previous, _next;

    public PrintPreviewForm(PrintSheet sheet, string? printerName)
    {
        _document = new SheetPrintDocument(sheet, printerName);
        Text = $"معاينة الطباعة - {sheet.DocumentName}";
        Size = PopupStyle.FormSize(sheet.Paper == PrintPaper.A4Landscape ? 1180 : 900, 860);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        AppTheme.ConfigureRtlForm(this);
        RightToLeftLayout = false;
        AppTheme.ApplyFormHeader(this, lightChrome: true);

        _pages.Dock = DockStyle.Fill;
        _pages.RightToLeft = RightToLeft.No;
        _pages.UseAntiAlias = true;
        _pages.BackColor = AppTheme.BorderColor;
        _pages.Document = _document;
        _pages.StartPageChanged += (_, _) => ShowPosition();
        // The page count is known only after the first drawing.
        _pages.Paint += (_, _) => { if (_position.Text.Length == 0) BeginInvoke(ShowPosition); };

        _print = Button("طباعة", () => Print(chooseFirst: !sheet.IsThermal && sheet.Paper != PrintPaper.A5));
        _choose = Button("اختيار الطابعة", () => Print(chooseFirst: true));
        // Reports always ask: the usual printer here is often the receipt printer.
        _choose.Visible = sheet.IsThermal || sheet.Paper == PrintPaper.A5;
        AppTheme.StyleToolbarButton(_print, emphasize: true);
        _previous = Button("السابقة", () => Go(-1));
        _next = Button("التالية", () => Go(1));
        _position.AutoSize = true;
        _position.Font = AppTheme.FontRegular(10.5f);
        _position.ForeColor = AppTheme.TextMuted;
        _position.Margin = new Padding(8, 12, 8, 0);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White,
            Padding = new Padding(12, 8, 12, 8)
        };
        bar.Controls.AddRange([_print, _choose, _previous, _position, _next,
            Button("تكبير", () => Zoom(1.25)), Button("تصغير", () => Zoom(0.8)), Button("ملاءمة", () => _pages.AutoZoom = true)]);

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_pages);
        host.Controls.Add(bar);
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
    }

    /// <summary>Receives the sheet instead of opening the window, on the thread that set it.</summary>
    [ThreadStatic] public static Action<PrintSheet>? ShowForTests;

    public static void Show(PrintSheet sheet, string? printerName, IWin32Window? owner)
    {
        if (ShowForTests is { } show)
        {
            show(sheet);
            return;
        }
        // Windows draws a preview through a printer, even one that only writes files.
        if (PrinterSettings.InstalledPrinters.Count == 0)
        {
            AppTheme.ShowRtlMessage(owner, "لا توجد طابعة معرّفة في ويندوز. أضف طابعة ثم أعد المحاولة.", "تعذر عرض المعاينة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using var form = new PrintPreviewForm(sheet, printerName);
        AppTheme.PolishText(form);
        form.ShowDialog(owner);
    }

    public string PositionForTests => _position.Text;
    public void GoForTests(int step) => Go(step);

    private static KryptonButton Button(string text, Action click)
    {
        var button = new KryptonButton { Text = text, Margin = new Padding(4) };
        AppTheme.StyleToolbarButton(button);
        button.Click += (_, _) => click();
        return button;
    }

    private void Print(bool chooseFirst)
    {
        try
        {
            if (chooseFirst)
            {
                using var dialog = new PrintDialog { Document = _document, UseEXDialog = true, AllowSomePages = true };
                dialog.PrinterSettings.MinimumPage = 1;
                dialog.PrinterSettings.MaximumPage = Math.Max(1, _document.PageCount);
                dialog.PrinterSettings.FromPage = 1;
                dialog.PrinterSettings.ToPage = Math.Max(1, _document.PageCount);
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
            }
            _document.Print();
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذرت الطباعة", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Go(int step)
    {
        _pages.StartPage = Math.Clamp(_pages.StartPage + step, 0, Math.Max(0, _document.PageCount - 1));
        ShowPosition();
    }

    private void Zoom(double factor) => _pages.Zoom = Math.Clamp(_pages.Zoom * factor, 0.2, 4);

    private void ShowPosition()
    {
        if (_document.PageCount == 0)
            return;
        _position.Text = $"صفحة {_pages.StartPage + 1} من {_document.PageCount}";
        _previous.Enabled = _pages.StartPage > 0;
        _next.Enabled = _pages.StartPage < _document.PageCount - 1;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _document.Dispose();
        base.Dispose(disposing);
    }
}
