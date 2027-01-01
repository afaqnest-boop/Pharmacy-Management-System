using System.Drawing.Printing;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;

namespace Pharmacy.Desktop.Printing;

/// <summary>Opens every document in the preview. Only the cashier's receipt goes straight to the printer, so no customer waits.</summary>
public static class ReceiptPrinter
{
    /// <returns>True when it was printed.</returns>
    public static bool Preview(Sale sale, PharmacySettings settings, IWin32Window? owner = null) =>
        Preview(PrintDocuments.Sale(sale, new(settings)), owner);

    public static void PreviewReturn(ReturnReceiptDocument document, PharmacySettings settings, IWin32Window? owner = null) =>
        Preview(PrintDocuments.SaleReturn(document, new(settings)), owner);

    public static void PreviewPurchaseReturn(PurchaseReturnReceiptDocument document, PharmacySettings settings, IWin32Window? owner = null) =>
        Preview(PrintDocuments.PurchaseReturn(document, new(settings)), owner);

    public static void PreviewCashVoucher(CashVoucherReceiptDocument document, PharmacySettings settings, IWin32Window? owner = null) =>
        Preview(PrintDocuments.Voucher(document, new(settings)), owner);

    public static bool Preview(PrintSheet sheet, IWin32Window? owner) => PrintPreviewForm.Show(sheet, owner);

    public static void PrintSaleAtCheckout(Sale sale, PharmacySettings settings, bool previewOnly, IWin32Window? owner = null)
    {
        var sheet = PrintDocuments.Sale(sale, new(settings));
        if (!previewOnly && HasAvailablePrinter(settings.PrinterName))
        {
            try
            {
                using var doc = new SheetPrintDocument(sheet, settings.PrinterName);
                doc.Print();
                return;
            }
            catch
            {
                // Fall back to the preview when the printer fails.
            }
        }
        Preview(sheet, owner);
    }

    /// <summary>The paper in the pharmacy's usual printer, as set in the settings.</summary>
    public static PrintPaper ReceiptPaper(PharmacySettings settings) => settings.PrinterFormat switch
    {
        PrinterFormats.A5 => PrintPaper.A5,
        PrinterFormats.A4 => PrintPaper.A4,
        _ => PrintPaper.Thermal80
    };

    /// <summary>Whether the usual printer holds the paper this document needs; otherwise the user is asked for a printer.</summary>
    public static bool FitsUsualPrinter(PrintSheet sheet) => sheet.Paper == ReceiptPaper(sheet.Context.Settings);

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
}
