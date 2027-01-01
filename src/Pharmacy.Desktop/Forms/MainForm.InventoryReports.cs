using Pharmacy.Core.Entities;
using Pharmacy.Core.Security;
using Pharmacy.Desktop.Controls;

namespace Pharmacy.Desktop.Forms;

public sealed partial class MainForm
{
    private InventoryReportsControl CreateInventoryReports()
    {
        var reports = new InventoryReportsControl(_services);
        reports.OpenRequested += OpenReportRecord;
        return reports;
    }

    /// <summary>
    /// From a row of an inventory report to the record itself, on its own screen and marked. A movement leads to the document
    /// that made it; a row without a document, or a manual adjustment, leads to the medicine and its batch.
    /// </summary>
    private void OpenReportRecord(InventoryReportLine line)
    {
        const string title = "تقارير المخزون";
        var screen = line.DocumentType switch
        {
            "Sale" or "SaleVoid" or "ShortageCorrection" => AppNavKeys.SalesLog,
            "SaleReturn" or "QuickSaleReturn" or "PurchaseReturn" => AppNavKeys.ReturnsLog,
            "Purchase" => AppNavKeys.Purchases,
            "InventoryCount" => AppNavKeys.InventoryCount,
            _ => AppNavKeys.Inventory
        };
        if (!_services.CanOpenScreen(screen))
        {
            ShowSearchMessage(AccessPolicy.DeniedMessage, title);
            return;
        }
        NavigateTo(screen);
        if (_activeKey != screen)
            return;
        try
        {
            var id = line.DocumentId ?? "";
            var shown = true;
            switch (_screens[screen])
            {
                case SalesHistoryPanel sales when _services.SalesCheckout.GetById(id) is not null:
                    sales.OpenInvoice(id, line.MedicineId);
                    break;
                case ReturnsLogControl returns:
                    returns.OpenReturn(id, line.MedicineId, line.BatchId);
                    break;
                case PurchasesControl purchases:
                    shown = purchases.ShowPurchase(id, line.BatchId);
                    break;
                case InventoryCountControl counts:
                    shown = counts.ShowSession(id, line.BatchId);
                    break;
                case InventoryControl inventory when line.MedicineId is { } medicineId:
                    shown = inventory.ShowMedicine(medicineId, line.BatchId);
                    break;
                default:
                    shown = false;
                    break;
            }
            if (!shown)
                ShowSearchMessage("لم يعد هذا السجل متاحاً.", title);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
        {
            ShowSearchMessage(ex.Message, title);
        }
    }
}
