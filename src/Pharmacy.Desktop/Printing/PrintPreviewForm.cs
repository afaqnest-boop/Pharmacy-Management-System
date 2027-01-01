using Pharmacy.Desktop.Services;
using System.Diagnostics;
using System.Drawing.Printing;
using Krypton.Toolkit;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

/// <summary>Shows the pages exactly as they will print, then prints them or saves them as a file.</summary>
public sealed class PrintPreviewForm : KryptonForm
{
    private PrintSheet _sheet;
    private SheetPrintDocument _document;
    private readonly PrintPreviewControl _pages = new();
    private readonly Label _position = new();
    private readonly KryptonComboBox _paper = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly KryptonButton _print, _choose, _previous, _next;

    public PrintPreviewForm(PrintSheet sheet)
    {
        _sheet = sheet;
        _document = CreateDocument(sheet);
        Text = $"معاينة الطباعة - {sheet.DocumentName}";
        Size = PopupStyle.FormSize(sheet.Paper == PrintPaper.A4Landscape ? 1180 : 960, 880);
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

        _print = Button("طباعة", () => Print(chooseFirst: !ReceiptPrinter.FitsUsualPrinter(_sheet)));
        _choose = Button("اختيار الطابعة", () => Print(chooseFirst: true));
        _choose.Visible = ReceiptPrinter.FitsUsualPrinter(sheet);
        _previous = Button("السابقة", () => Go(-1));
        _next = Button("التالية", () => Go(1));
        _position.AutoSize = true;
        _position.Font = AppTheme.FontRegular(10.5f);
        _position.ForeColor = AppTheme.TextMuted;
        _position.Margin = new Padding(8, 12, 8, 0);

        var choices = SheetPaper.Choices(sheet);
        AppTheme.StyleCombo(_paper);
        _paper.RightToLeft = RightToLeft.Yes;
        _paper.Width = 190;
        _paper.Margin = new Padding(4, 6, 4, 4);
        _paper.Items.AddRange([.. choices.Select(SheetPaper.Name)]);
        _paper.SelectedIndex = Math.Max(0, choices.ToList().IndexOf(sheet.Paper));
        _paper.SelectedIndexChanged += (_, _) => UsePaper(choices[_paper.SelectedIndex]);
        var caption = new Label
        {
            Text = PopupStyle.Rtl("الورق:"), AutoSize = true, Font = _position.Font, ForeColor = AppTheme.TextPrimary, Margin = new Padding(4, 12, 4, 0)
        };

        var savePdf = Save("حفظ PDF", SheetFileKind.Pdf);
        AppShortcuts.MarkSave(savePdf);
        var actions = Bar(8, 0, _print, _choose, savePdf, Save("حفظ إكسل", SheetFileKind.Excel),
            Save("حفظ وورد", SheetFileKind.Word), Save("حفظ صورة", SheetFileKind.Image));
        var view = Bar(0, 8, caption, _paper, _previous, _position, _next,
            Button("تكبير", () => Zoom(1.25)), Button("تصغير", () => Zoom(0.8)), Button("ملاءمة", () => _pages.AutoZoom = true));

        var host = AppTheme.ClientHost(this);
        host.Controls.Add(_pages);
        host.Controls.Add(view);
        host.Controls.Add(actions);
        Shown += (_, _) => AppTheme.ApplyFormHeader(this, lightChrome: true);
    }

    /// <summary>Receives the sheet instead of opening the window, on the thread that set it.</summary>
    [ThreadStatic] public static Action<PrintSheet>? ShowForTests;

    /// <returns>True when the user printed it.</returns>
    public static bool Show(PrintSheet sheet, IWin32Window? owner)
    {
        if (ShowForTests is { } show)
        {
            show(sheet);
            return false;
        }
        // Windows draws a preview through a printer, even one that only writes files.
        if (PrinterSettings.InstalledPrinters.Count == 0)
        {
            AppTheme.ShowRtlMessage(owner, "لا توجد طابعة معرّفة في ويندوز. أضف طابعة ثم أعد المحاولة.", "تعذر عرض المعاينة",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        using var form = new PrintPreviewForm(sheet);
        AppTheme.PolishText(form);
        form.ShowDialog(owner);
        return form._printed;
    }

    private bool _printed;

    public string PositionForTests => _position.Text;
    public PrintPaper PaperForTests => _sheet.Paper;
    public void GoForTests(int step) => Go(step);
    public void ChoosePaperForTests(PrintPaper paper) => _paper.SelectedIndex = _paper.Items.IndexOf(SheetPaper.Name(paper));

    private static SheetPrintDocument CreateDocument(PrintSheet sheet) =>
        new(sheet, ReceiptPrinter.FitsUsualPrinter(sheet) ? sheet.Context.Settings.PrinterName : null);

    private static FlowLayoutPanel Bar(int above, int below, params Control[] controls)
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            RightToLeft = RightToLeft.No,
            BackColor = Color.White,
            Padding = new Padding(12, above, 12, below)
        };
        bar.Controls.AddRange(controls);
        return bar;
    }

    private static KryptonButton Button(string text, Action click)
    {
        var button = new KryptonButton { Text = text, Margin = new Padding(4) };
        AppTheme.StyleToolbarButton(button);
        button.Click += (_, _) => click();
        return button.AsPrint();
    }

    private KryptonButton Save(string text, SheetFileKind kind) => Button(PopupStyle.Rtl(text), () => SaveAs(kind));

    private void UsePaper(PrintPaper paper)
    {
        if (paper == _sheet.Paper)
            return;
        var old = _document;
        _sheet = _sheet with { Paper = paper };
        _document = CreateDocument(_sheet);
        _position.Text = "";
        _pages.StartPage = 0;
        _pages.Document = _document;
        _pages.AutoZoom = true;
        _pages.InvalidatePreview();
        old.Dispose();
        _choose.Visible = ReceiptPrinter.FitsUsualPrinter(_sheet);
    }

    private void SaveAs(SheetFileKind kind)
    {
        var extension = SheetExport.Extension(kind);
        using var dialog = new SaveFileDialog
        {
            Title = "حفظ المستند",
            FileName = SheetExport.FileName(_sheet) + extension,
            DefaultExt = extension,
            Filter = kind switch
            {
                SheetFileKind.Pdf => "ملف PDF (*.pdf)|*.pdf",
                SheetFileKind.Excel => "ملف إكسل (*.xlsx)|*.xlsx",
                SheetFileKind.Word => "ملف وورد (*.docx)|*.docx",
                _ => "صورة (*.png)|*.png"
            }
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            IReadOnlyList<string> files;
            UseWaitCursor = true;
            try { files = SheetExport.Save(_sheet, kind, dialog.FileName); }
            finally { UseWaitCursor = false; }
            var saved = files.Count == 1 ? "تم حفظ الملف." : $"تم حفظ {files.Count} صور، صورة لكل صفحة.";
            if (AppTheme.ShowRtlMessage(this, $"{saved} هل تريد فتحه الآن؟", "حفظ المستند", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(files[0]) { UseShellExecute = true })?.Dispose();
        }
        catch (IOException)
        {
            AppTheme.ShowRtlMessage(this, "تعذر حفظ الملف. إن كان مفتوحاً في برنامج آخر فأغلقه ثم أعد المحاولة.", "تعذر الحفظ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            AppTheme.ShowRtlMessage(this, ex.Message, "تعذر الحفظ أو الفتح", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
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
            _printed = true;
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
