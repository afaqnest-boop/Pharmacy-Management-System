using System.Drawing.Printing;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;

namespace Pharmacy.Desktop.Printing;

/// <summary>Sends receipts and vouchers to the chosen printer, or shows them when there is none.</summary>
public static class ReceiptPrinter
{
    /// <returns>True when sent straight to the printer; false when only the preview was opened.</returns>
    public static bool PrintOrPreview(Sale sale, PharmacySettings settings, bool previewOnly = false, IWin32Window? owner = null) =>
        PrintOrPreview(PrintDocuments.Sale(sale, new(settings)), previewOnly, owner);

    public static void PrintOrPreviewReturn(ReturnReceiptDocument document, PharmacySettings settings, bool previewOnly = false, IWin32Window? owner = null) =>
        PrintOrPreview(PrintDocuments.SaleReturn(document, new(settings)), previewOnly, owner);

    public static void PrintOrPreviewPurchaseReturn(PurchaseReturnReceiptDocument document, PharmacySettings settings, bool previewOnly = false, IWin32Window? owner = null) =>
        PrintOrPreview(PrintDocuments.PurchaseReturn(document, new(settings)), previewOnly, owner);

    public static void PrintOrPreviewCashVoucher(CashVoucherReceiptDocument document, PharmacySettings settings, bool previewOnly = false, IWin32Window? owner = null) =>
        PrintOrPreview(PrintDocuments.Voucher(document, new(settings)), previewOnly, owner);

    public static bool PrintOrPreview(PrintSheet sheet, bool previewOnly, IWin32Window? owner)
    {
        var printerName = sheet.Context.Settings.PrinterName;
        if (!previewOnly && HasAvailablePrinter(printerName))
        {
            try
            {
                using var doc = new SheetPrintDocument(sheet, printerName);
                doc.Print();
                return true;
            }
            catch
            {
                // Fall back to print preview if physical printer fails
            }
        }

        PrintPreviewForm.Show(sheet, printerName, owner);
        return false;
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
}
