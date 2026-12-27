using System.Drawing.Printing;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Theme;

namespace Pharmacy.Desktop.Printing;

public static class ReceiptPrinter
{
    /// <returns>True when sent straight to the printer; false when only the preview was opened.</returns>
    public static bool PrintOrPreview(Sale sale, PharmacySettings settings, bool previewOnly = false, IWin32Window? owner = null)
    {
        var doc = CreateDocument(sale, settings);

        if (!previewOnly && HasAvailablePrinter(settings.PrinterName))
        {
            try
            {
                doc.Print();
                return true;
            }
            catch
            {
                // Fall back to print preview if physical printer fails
            }
        }

        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            Width = 760,
            Height = 720,
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Text = $"معاينة الفاتورة - {sale.InvoiceNumber}"
        };
        preview.ShowDialog(owner);
        return false;
    }

    public static void PrintOrPreviewReturn(
        ReturnReceiptDocument document,
        PharmacySettings settings,
        bool previewOnly = false,
        IWin32Window? owner = null)
    {
        var doc = CreateReturnDocument(document, settings);
        if (!previewOnly && HasAvailablePrinter(settings.PrinterName))
        {
            try
            {
                doc.Print();
                return;
            }
            catch
            {
                // Fall back to print preview if physical printer fails
            }
        }

        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            Width = 760,
            Height = 720,
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Text = $"معاينة سند المرتجع - {document.ReturnNumber}"
        };
        preview.ShowDialog(owner);
    }

    public static void PrintOrPreviewPurchaseReturn(
        PurchaseReturnReceiptDocument document,
        PharmacySettings settings,
        bool previewOnly = false,
        IWin32Window? owner = null)
    {
        var doc = CreatePurchaseReturnDocument(document, settings);
        if (!previewOnly && HasAvailablePrinter(settings.PrinterName))
        {
            try
            {
                doc.Print();
                return;
            }
            catch
            {
                // Fall back to print preview if physical printer fails
            }
        }

        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            Width = 760,
            Height = 720,
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Text = $"معاينة سند مرتجع المشتريات - {document.ReturnNumber}"
        };
        preview.ShowDialog(owner);
    }

    public static void PrintOrPreviewCashVoucher(
        CashVoucherReceiptDocument document,
        PharmacySettings settings,
        bool previewOnly = false,
        IWin32Window? owner = null)
    {
        var doc = CreateCashVoucherDocument(document, settings);
        if (!previewOnly && HasAvailablePrinter(settings.PrinterName))
        {
            try
            {
                doc.Print();
                return;
            }
            catch
            {
                // Fall back to print preview if physical printer fails
            }
        }

        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            Width = 760,
            Height = 720,
            StartPosition = FormStartPosition.CenterParent,
            RightToLeft = RightToLeft.Yes,
            RightToLeftLayout = true,
            Text = $"معاينة السند - {document.VoucherNumber}"
        };
        preview.ShowDialog(owner);
    }

    private static PrintDocument CreateCashVoucherDocument(CashVoucherReceiptDocument document, PharmacySettings settings)
    {
        var thermal = settings.PrinterFormat != PrinterFormats.A5;
        var size = CashVoucherReceiptLayout.PageSize(thermal);
        var doc = new PrintDocument { DocumentName = $"سند {document.VoucherNumber}" };
        if (!string.IsNullOrWhiteSpace(settings.PrinterName))
            doc.PrinterSettings.PrinterName = settings.PrinterName;
        doc.DefaultPageSettings.PaperSize = new PaperSize(thermal ? "Thermal80mm" : "A5", size.WidthHundredths, size.HeightHundredths);
        doc.DefaultPageSettings.Margins = thermal ? new Margins(12, 12, 12, 12) : new Margins(35, 35, 35, 35);
        var lines = CashVoucherReceiptLayout.Lines(document, thermal, settings.CurrencySymbol);
        doc.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            DrawReturnLines(e.Graphics, e.MarginBounds, lines, thermal);
            e.HasMorePages = false;
        };
        return doc;
    }

    private static PrintDocument CreatePurchaseReturnDocument(PurchaseReturnReceiptDocument document, PharmacySettings settings)
    {
        var thermal = settings.PrinterFormat != PrinterFormats.A5;
        var size = PurchaseReturnReceiptLayout.PageSize(thermal, document.Lines.Count);
        var doc = new PrintDocument { DocumentName = $"سند مرتجع مشتريات {document.ReturnNumber}" };
        if (!string.IsNullOrWhiteSpace(settings.PrinterName))
            doc.PrinterSettings.PrinterName = settings.PrinterName;
        doc.DefaultPageSettings.PaperSize = new PaperSize(thermal ? "Thermal80mm" : "A5", size.WidthHundredths, size.HeightHundredths);
        doc.DefaultPageSettings.Margins = thermal ? new Margins(12, 12, 12, 12) : new Margins(35, 35, 35, 35);
        var lines = PurchaseReturnReceiptLayout.Lines(document, thermal, settings.CurrencySymbol);
        doc.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            DrawReturnLines(e.Graphics, e.MarginBounds, lines, thermal);
            e.HasMorePages = false;
        };
        return doc;
    }

    private static PrintDocument CreateReturnDocument(ReturnReceiptDocument document, PharmacySettings settings)
    {
        var thermal = settings.PrinterFormat != PrinterFormats.A5;
        var size = ReturnReceiptLayout.PageSize(thermal, document.Lines.Count + (string.IsNullOrWhiteSpace(document.AllocationNote) ? 0 : 3));
        var doc = new PrintDocument { DocumentName = $"سند مرتجع {document.ReturnNumber}" };
        if (!string.IsNullOrWhiteSpace(settings.PrinterName))
            doc.PrinterSettings.PrinterName = settings.PrinterName;

        doc.DefaultPageSettings.PaperSize = new PaperSize(thermal ? "Thermal80mm" : "A5", size.WidthHundredths, size.HeightHundredths);
        doc.DefaultPageSettings.Margins = thermal ? new Margins(12, 12, 12, 12) : new Margins(35, 35, 35, 35);
        var lines = ReturnReceiptLayout.Lines(document, thermal, settings.CurrencySymbol);
        doc.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            DrawReturnLines(e.Graphics, e.MarginBounds, lines, thermal);
            e.HasMorePages = false;
        };
        return doc;
    }

    private static void DrawReturnLines(Graphics g, Rectangle bounds, IReadOnlyList<string> lines, bool thermal)
    {
        using var title = new Font(AppTheme.FontFamilyName, thermal ? 12f : 16f, FontStyle.Bold);
        using var body = new Font(AppTheme.FontFamilyName, thermal ? 8.5f : 10f, FontStyle.Regular);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Near,
            FormatFlags = StringFormatFlags.DirectionRightToLeft
        };
        float y = bounds.Top;
        foreach (var line in lines)
        {
            var titleLine = line is "سند مرتجع" or "سند مرتجع سريع" or "سند مرتجع مشتريات" or "سند قبض" or "سند صرف" or "سند تحويل" or "سند عكسي";
            var font = titleLine ? title : body;
            var height = titleLine ? (thermal ? 22f : 28f) : (thermal ? 16f : 20f);
            height = Math.Max(height, g.MeasureString(line, font, bounds.Width, format).Height + 2);
            g.DrawString(line, font, Brushes.Black, new RectangleF(bounds.Left, y, bounds.Width, height + 4), format);
            y += height;
        }
    }

    private static bool HasAvailablePrinter(string configuredPrinter)
    {
        if (PrinterSettings.InstalledPrinters.Count == 0)
            return false;

        if (!string.IsNullOrWhiteSpace(configuredPrinter))
        {
            foreach (string p in PrinterSettings.InstalledPrinters)
            {
                if (string.Equals(p, configuredPrinter, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        var defaultSettings = new PrinterSettings();
        return defaultSettings.IsValid;
    }

    private static PrintDocument CreateDocument(Sale sale, PharmacySettings settings)
    {
        var doc = new PrintDocument
        {
            DocumentName = $"فاتورة {sale.InvoiceNumber}"
        };

        if (!string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            doc.PrinterSettings.PrinterName = settings.PrinterName;
        }

        var isThermal = settings.PrinterFormat != PrinterFormats.A5;
        if (isThermal)
        {
            // 80mm thermal roll (~315 hundredths of inch width), dynamic height based on item count
            var voidBanner = sale.Status == SaleStatuses.Voided ? 80 : 0;
            var paymentBanner = SaleReceiptPaymentLines.Lines(sale).Count * 20;
            var heightHundredths = Math.Max(480, 340 + sale.Items.Count * 28 + voidBanner + paymentBanner);
            doc.DefaultPageSettings.PaperSize = new PaperSize("Thermal80mm", 315, heightHundredths);
            doc.DefaultPageSettings.Margins = new Margins(12, 12, 12, 12);
        }
        else
        {
            // A5 (5.83" x 8.27")
            doc.DefaultPageSettings.PaperSize = new PaperSize("A5", 583, 827);
            doc.DefaultPageSettings.Margins = new Margins(35, 35, 35, 35);
        }

        doc.PrintPage += (_, e) =>
        {
            if (e.Graphics is null) return;
            if (isThermal)
                DrawThermal80mm(e.Graphics, e.MarginBounds, sale, settings);
            else
                DrawA5Invoice(e.Graphics, e.MarginBounds, sale, settings);
            e.HasMorePages = false;
        };

        return doc;
    }

    private static void DrawThermal80mm(Graphics g, Rectangle bounds, Sale sale, PharmacySettings settings)
    {
        float y = bounds.Top;
        float left = bounds.Left;
        float width = bounds.Width;

        using var fTitle = new Font(AppTheme.FontFamilyName, 12f, FontStyle.Bold);
        using var fBold = new Font(AppTheme.FontFamilyName, 8.5f, FontStyle.Bold);
        using var fReg = new Font(AppTheme.FontFamilyName, 8.5f, FontStyle.Regular);
        using var fSmall = new Font(AppTheme.FontFamilyName, 7.5f, FontStyle.Regular);
        using var penDash = new Pen(Color.Black, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };

        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft };
        using var sfRight = new StringFormat { Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.DirectionRightToLeft };
        using var sfLeft = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.DirectionRightToLeft };

        void DrawCenter(string text, Font f, float h = 20)
        {
            g.DrawString(text, f, Brushes.Black, new RectangleF(left, y, width, h), sfCenter);
            y += h;
        }

        void DrawPair(string label, string value, Font f, float h = 18)
        {
            g.DrawString(label, f, Brushes.Black, new RectangleF(left, y, width, h), sfRight);
            g.DrawString(value, f, Brushes.Black, new RectangleF(left, y, width, h), sfLeft);
            y += h;
        }

        void DrawLine()
        {
            y += 4;
            g.DrawLine(penDash, left, y, left + width, y);
            y += 6;
        }

        DrawCenter(settings.PharmacyName, fTitle, 24);
        if (!string.IsNullOrWhiteSpace(settings.Address))
            DrawCenter(settings.Address, fSmall, 16);
        if (!string.IsNullOrWhiteSpace(settings.Phone))
            DrawCenter($"هاتف: {settings.Phone}", fSmall, 16);

        DrawLine();
        if (sale.Status == SaleStatuses.Voided)
        {
            DrawCenter("فاتورة ملغاة", fBold);
            if (!string.IsNullOrWhiteSpace(sale.VoidReason))
                DrawCenter(sale.VoidReason, fSmall, 16);
            if (!string.IsNullOrWhiteSpace(sale.VoidedAtUtc))
                DrawPair("تاريخ الإلغاء:", UtcClock.FormatLocalDateTime(sale.VoidedAtUtc), fSmall, 16);
        }
        DrawPair("رقم الفاتورة:", sale.InvoiceNumber, fBold);
        DrawPair("التاريخ:", UtcClock.FormatLocalDateTime(sale.SaleDateUtc), fReg);
        if (!string.IsNullOrWhiteSpace(sale.CustomerName))
            DrawPair("المشتري:", HumanIdRules.FormatNameWithCode(sale.CustomerName, sale.CustomerCode), fReg);
        if (!string.IsNullOrWhiteSpace(sale.CashierFullName))
            DrawPair("الصيدلي:", HumanIdRules.FormatNameWithCode(sale.CashierFullName, sale.CashierCode), fSmall, 16);

        DrawLine();

        // Column headers (RTL: Item on right, Qty middle, Total left)
        float colTotalW = width * 0.28f;
        float colQtyW = width * 0.16f;
        float colNameW = width - colTotalW - colQtyW;

        g.DrawString("الصنف", fBold, Brushes.Black, new RectangleF(left + colTotalW + colQtyW, y, colNameW, 18), sfRight);
        g.DrawString("كمية", fBold, Brushes.Black, new RectangleF(left + colTotalW, y, colQtyW, 18), sfCenter);
        g.DrawString("الإجمالي", fBold, Brushes.Black, new RectangleF(left, y, colTotalW, 18), sfLeft);
        y += 20;

        // Consolidate same medicine lines for a brief, clean buyer invoice
        var grouped = sale.Items
            .GroupBy(i => new { i.MedicineId, i.MedicineArabicName, i.UnitPriceMinor, i.PackagingUnitNameAr, i.PackagingFactor })
            .Select(grp =>
            {
                var baseQty = grp.Sum(x => x.Quantity);
                var packQty = grp.Select(x => x.PackagingQty).FirstOrDefault(q => q.HasValue);
                var factor = grp.Key.PackagingFactor < 1 ? 1 : grp.Key.PackagingFactor;
                var unit = string.IsNullOrWhiteSpace(grp.Key.PackagingUnitNameAr) ? "حبة" : grp.Key.PackagingUnitNameAr!;
                var qtyLabel = packQty.HasValue && factor > 1
                    ? $"{packQty.Value} {unit}"
                    : $"{baseQty} {(factor > 1 ? unit : "حبة")}";
                return new
                {
                    Name = grp.Key.MedicineArabicName,
                    QtyLabel = qtyLabel,
                    LineTotal = grp.Sum(x => x.LineTotalMinor)
                };
            });

        foreach (var item in grouped)
        {
            g.DrawString(item.Name, fReg, Brushes.Black, new RectangleF(left + colTotalW + colQtyW, y, colNameW, 20), sfRight);
            g.DrawString(item.QtyLabel, fReg, Brushes.Black, new RectangleF(left + colTotalW, y, colQtyW, 20), sfCenter);
            g.DrawString(Money.Format(item.LineTotal), fReg, Brushes.Black, new RectangleF(left, y, colTotalW, 20), sfLeft);
            y += 20;
        }

        DrawLine();

        var cur = settings.CurrencySymbol;
        DrawPair("المجموع الفرعي:", Money.Format(sale.SubtotalMinor, cur), fReg);
        if (sale.DiscountMinor > 0)
            DrawPair("الخصم:", Money.Format(sale.DiscountMinor, cur), fReg);
        DrawPair("الصافي المطلوب:", Money.Format(sale.NetTotalMinor, cur), fTitle, 24);
        DrawPair("المدفوع:", Money.Format(sale.PaidAmountMinor, cur), fReg);
        foreach (var paymentLine in SaleReceiptPaymentLines.Lines(sale))
            DrawPair(paymentLine.Label, paymentLine.Value, fReg);
        if (sale.ChangeAmountMinor > 0)
            DrawPair("الباقي للعميل:", Money.Format(sale.ChangeAmountMinor, cur), fBold);
        if (sale.RemainingMinor > 0)
            DrawPair("المستحق على العميل:", Money.Format(sale.RemainingMinor, cur), fBold);
        DrawPair("حالة الدفع:", SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus), fReg);

        DrawLine();
        if (!string.IsNullOrWhiteSpace(settings.ReceiptFooter))
            DrawCenter(settings.ReceiptFooter, fSmall, 18);
    }

    private static void DrawA5Invoice(Graphics g, Rectangle bounds, Sale sale, PharmacySettings settings)
    {
        float y = bounds.Top;
        float left = bounds.Left;
        float width = bounds.Width;

        using var fTitle = new Font(AppTheme.FontFamilyName, 16f, FontStyle.Bold);
        using var fSub = new Font(AppTheme.FontFamilyName, 10f, FontStyle.Regular);
        using var fBold = new Font(AppTheme.FontFamilyName, 10f, FontStyle.Bold);
        using var fReg = new Font(AppTheme.FontFamilyName, 9.5f, FontStyle.Regular);
        using var penSolid = new Pen(Color.FromArgb(148, 163, 184), 1);

        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.DirectionRightToLeft };
        using var sfRight = new StringFormat { Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.DirectionRightToLeft };
        using var sfLeft = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.DirectionRightToLeft };

        g.DrawString(settings.PharmacyName, fTitle, Brushes.Black, new RectangleF(left, y, width, 30), sfCenter);
        y += 32;
        if (!string.IsNullOrWhiteSpace(settings.Address) || !string.IsNullOrWhiteSpace(settings.Phone))
        {
            var info = string.Join("  |  ", new[] { settings.Address, string.IsNullOrWhiteSpace(settings.Phone) ? "" : $"هاتف: {settings.Phone}" }.Where(x => !string.IsNullOrWhiteSpace(x)));
            g.DrawString(info, fSub, Brushes.DimGray, new RectangleF(left, y, width, 22), sfCenter);
            y += 24;
        }

        g.DrawLine(penSolid, left, y, left + width, y);
        y += 12;

        if (sale.Status == SaleStatuses.Voided)
        {
            g.DrawString("فاتورة ملغاة", fBold, Brushes.Black, new RectangleF(left, y, width, 22), sfCenter);
            y += 22;
            if (!string.IsNullOrWhiteSpace(sale.VoidReason))
            {
                g.DrawString(sale.VoidReason, fReg, Brushes.Black, new RectangleF(left, y, width, 22), sfCenter);
                y += 22;
            }
            if (!string.IsNullOrWhiteSpace(sale.VoidedAtUtc))
            {
                g.DrawString($"تاريخ الإلغاء: {UtcClock.FormatLocalDateTime(sale.VoidedAtUtc)}", fReg, Brushes.Black, new RectangleF(left, y, width, 22), sfCenter);
                y += 24;
            }
        }

        g.DrawString($"فاتورة بيع مختصرة رقم: {sale.InvoiceNumber}", fBold, Brushes.Black, new RectangleF(left, y, width, 22), sfRight);
        g.DrawString($"التاريخ: {UtcClock.FormatLocalDateTime(sale.SaleDateUtc)}", fReg, Brushes.Black, new RectangleF(left, y, width, 22), sfLeft);
        y += 24;

        var a5Customer = string.IsNullOrWhiteSpace(sale.CustomerName)
            ? "عميل نقدي"
            : HumanIdRules.FormatNameWithCode(sale.CustomerName, sale.CustomerCode);
        var a5Cashier = string.IsNullOrWhiteSpace(sale.CashierFullName)
            ? "-"
            : HumanIdRules.FormatNameWithCode(sale.CashierFullName, sale.CashierCode);
        g.DrawString($"العميل: {a5Customer}", fReg, Brushes.Black, new RectangleF(left, y, width, 22), sfRight);
        g.DrawString($"الصيدلي: {a5Cashier}", fReg, Brushes.Black, new RectangleF(left, y, width, 22), sfLeft);
        y += 30;

        // Table Header
        using var headerBrush = new SolidBrush(Color.FromArgb(241, 245, 249));
        g.FillRectangle(headerBrush, left, y, width, 26);
        g.DrawRectangle(penSolid, left, y, width, 26);

        float wTotal = width * 0.22f;
        float wPrice = width * 0.20f;
        float wQty = width * 0.13f;
        float wName = width - wTotal - wPrice - wQty;

        g.DrawString("الصنف", fBold, Brushes.Black, new RectangleF(left + wTotal + wPrice + wQty, y + 3, wName - 6, 20), sfRight);
        g.DrawString("الكمية", fBold, Brushes.Black, new RectangleF(left + wTotal + wPrice, y + 3, wQty, 20), sfCenter);
        g.DrawString("السعر", fBold, Brushes.Black, new RectangleF(left + wTotal, y + 3, wPrice, 20), sfCenter);
        g.DrawString("الإجمالي", fBold, Brushes.Black, new RectangleF(left + 6, y + 3, wTotal - 6, 20), sfLeft);
        y += 28;

        var grouped = sale.Items
            .GroupBy(i => new { i.MedicineId, i.MedicineArabicName, i.UnitPriceMinor, i.PackagingUnitNameAr, i.PackagingFactor })
            .Select(grp =>
            {
                var baseQty = grp.Sum(x => x.Quantity);
                var packQty = grp.Select(x => x.PackagingQty).FirstOrDefault(q => q.HasValue);
                var factor = grp.Key.PackagingFactor < 1 ? 1 : grp.Key.PackagingFactor;
                var unit = string.IsNullOrWhiteSpace(grp.Key.PackagingUnitNameAr) ? "حبة" : grp.Key.PackagingUnitNameAr!;
                var qtyLabel = packQty.HasValue && factor > 1
                    ? $"{packQty.Value} {unit}"
                    : $"{baseQty} {(factor > 1 ? unit : "حبة")}";
                return new
                {
                    Name = grp.Key.MedicineArabicName,
                    QtyLabel = qtyLabel,
                    UnitPrice = grp.Key.UnitPriceMinor,
                    LineTotal = grp.Sum(x => x.LineTotalMinor)
                };
            });

        foreach (var item in grouped)
        {
            g.DrawString(item.Name, fReg, Brushes.Black, new RectangleF(left + wTotal + wPrice + wQty, y + 2, wName - 6, 22), sfRight);
            g.DrawString(item.QtyLabel, fReg, Brushes.Black, new RectangleF(left + wTotal + wPrice, y + 2, wQty, 22), sfCenter);
            g.DrawString(Money.Format(item.UnitPrice), fReg, Brushes.Black, new RectangleF(left + wTotal, y + 2, wPrice, 22), sfCenter);
            g.DrawString(Money.Format(item.LineTotal), fReg, Brushes.Black, new RectangleF(left + 6, y + 2, wTotal - 6, 22), sfLeft);
            y += 24;
            g.DrawLine(Pens.Gainsboro, left, y, left + width, y);
        }

        y += 14;
        var cur = settings.CurrencySymbol;
        void SummaryLine(string lbl, string val, Font f)
        {
            g.DrawString(lbl, f, Brushes.Black, new RectangleF(left, y, width * 0.5f, 24), sfRight);
            g.DrawString(val, f, Brushes.Black, new RectangleF(left, y, width * 0.5f, 24), sfLeft);
            y += 24;
        }

        SummaryLine("المجموع الفرعي:", Money.Format(sale.SubtotalMinor, cur), fReg);
        if (sale.DiscountMinor > 0)
            SummaryLine("الخصم:", Money.Format(sale.DiscountMinor, cur), fReg);
        SummaryLine("الإجمالي الصافي:", Money.Format(sale.NetTotalMinor, cur), fBold);
        SummaryLine("المدفوع:", Money.Format(sale.PaidAmountMinor, cur), fReg);
        foreach (var paymentLine in SaleReceiptPaymentLines.Lines(sale))
            SummaryLine(paymentLine.Label, paymentLine.Value, fReg);
        if (sale.ChangeAmountMinor > 0)
            SummaryLine("الباقي للعميل:", Money.Format(sale.ChangeAmountMinor, cur), fBold);
        if (sale.RemainingMinor > 0)
            SummaryLine("المستحق على العميل:", Money.Format(sale.RemainingMinor, cur), fBold);
        SummaryLine("حالة الدفع:", SalePaymentRules.DescribePaymentStatus(sale.PaymentStatus), fReg);

        y += 16;
        g.DrawLine(penSolid, left, y, left + width, y);
        y += 10;
        if (!string.IsNullOrWhiteSpace(settings.ReceiptFooter))
            g.DrawString(settings.ReceiptFooter, fSub, Brushes.DimGray, new RectangleF(left, y, width, 24), sfCenter);
    }
}
