using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Printing;

/// <summary>
/// Builds print/CSV tables for the inventory list and stock-count sheets.
/// Quantities stay in base units unless a count-unit factor is supplied; money is shown in the active currency.
/// </summary>
public static class InventoryExportTables
{
    public const string UnexpiredStockNote = "الرصيد المعروض للتشغيلات غير المنتهية فقط";

    public static ReportTable BuildInventoryList(
        AppServices services,
        IReadOnlyList<Medicine> medicines,
        string filterLabel)
    {
        var currency = services.CurrentSettings.CurrencySymbol;
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var rows = new List<IReadOnlyList<string>>();
        var totalQty = 0;
        long totalValue = 0;

        foreach (var medicine in medicines)
        {
            var batches = services.Medicines.GetBatchesForMedicine(medicine.Id, includeEmpty: false)
                .Where(b => b.QuantityRemaining > 0 && string.CompareOrdinal(b.ExpiryDate, today) >= 0)
                .ToList();
            var qty = medicine.TotalQuantity;
            var value = batches.Sum(b => (long)b.QuantityRemaining * b.UnitCostMinor);
            var cost = qty > 0 ? value / qty : medicine.DefaultPurchasePriceMinor;
            var packHint = PackHint(services, medicine.Id, qty);
            var stockText = string.IsNullOrEmpty(packHint) ? qty.ToString() : $"{qty} حبة ({packHint})";

            rows.Add(
            [
                string.IsNullOrWhiteSpace(medicine.Code) ? "-" : medicine.Code,
                medicine.ArabicName,
                stockText,
                Money.FormatPlain(cost, currency),
                Money.FormatPlain(value, currency)
            ]);
            totalQty += qty;
            totalValue += value;
        }

        return new ReportTable
        {
            Title = "قائمة المخزون",
            Subtitle = UnexpiredStockNote,
            SummaryLine = $"العرض: {filterLabel}  |  الأصناف: {medicines.Count}  |  الكمية: {totalQty} حبة  |  القيمة: {Money.FormatPlain(totalValue, currency)}",
            Landscape = true,
            Columns =
            [
                new("الرمز", 1.1f),
                new("اسم الصنف", 2.4f),
                new("الرصيد", 2.2f),
                new("التكلفة", 1.3f),
                new("القيمة الإجمالية", 1.6f)
            ],
            Rows = rows,
            TotalsRow = ["", "الإجمالي", totalQty.ToString(), "", Money.FormatPlain(totalValue, currency)],
            FooterLines = [UnexpiredStockNote]
        };
    }

    public static ReportTable BuildBlankCountSheet(
        InventoryCountSession session,
        IReadOnlyList<InventoryCountLine> lines,
        string countUnitName,
        Func<InventoryCountLine, int> factorFor,
        string? counterName)
    {
        var unit = string.IsNullOrWhiteSpace(countUnitName) ? PackagingUnitNames.Base : countUnitName;
        var rows = new List<IReadOnlyList<string>>();
        foreach (var line in lines)
        {
            var factor = Math.Max(1, factorFor(line));
            var book = line.DisplayBookQty;
            var bookText = factor <= 1
                ? book.ToString()
                : PackagingUnitRules.FormatAsPacks(book, factor, unit);
            rows.Add(
            [
                string.IsNullOrWhiteSpace(line.MedicineCode) ? "-" : line.MedicineCode,
                line.MedicineArabicName,
                BatchExpiry(line),
                unit,
                bookText,
                "",
                "",
                ""
            ]);
        }

        var sessionNo = string.IsNullOrWhiteSpace(session.SessionNumber) ? session.Name : session.SessionNumber;
        var dateText = string.IsNullOrWhiteSpace(session.CountDateUtc)
            ? DateTime.Today.ToString("yyyy/MM/dd")
            : UtcClock.FormatLocalDate(session.CountDateUtc);
        var counter = string.IsNullOrWhiteSpace(counterName) ? "____________________" : counterName;

        return new ReportTable
        {
            Title = "ورقة الجرد (قبل الإدخال)",
            Subtitle = session.Name,
            SummaryLine = "خانات الرصيد الفعلي والفرق والملاحظات فارغة للعد اليدوي",
            HeaderLines =
            [
                $"رقم الجلسة: {sessionNo}    التاريخ: {dateText}",
                $"اسم الجارد: {counter}    التوقيع: ____________________"
            ],
            Landscape = true,
            RowHeight = 32f,
            Columns =
            [
                new("الرمز", 1.0f),
                new("الصنف", 2.2f),
                new("التشغيلة / الصلاحية", 1.8f),
                new("وحدة العد", 1.0f),
                new("الرصيد الدفتري", 1.3f),
                new("الرصيد الفعلي", 1.3f),
                new("الفرق", 1.0f),
                new("ملاحظات", 1.6f)
            ],
            Rows = rows,
            FooterLines =
            [
                "توقيع الجارد: ____________________          توقيع المراجع: ____________________"
            ]
        };
    }

    public static ReportTable BuildCountVarianceReport(
        InventoryCountSession session,
        IReadOnlyList<InventoryCountLine> lines,
        bool variancesOnly,
        string? currency)
    {
        var source = variancesOnly
            ? lines.Where(l => l.ObservationAccepted && l.Variance != 0)
            : lines;
        var ordered = source
            .OrderBy(l => l.MedicineArabicName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.ExpiryDate, StringComparer.Ordinal)
            .ThenBy(l => l.BatchNumber, StringComparer.Ordinal)
            .ToList();

        var rows = new List<IReadOnlyList<string>>();
        var surplusQty = 0;
        var shortageQty = 0;
        long netImpact = 0;

        foreach (var line in ordered)
        {
            var accepted = line.ObservationAccepted && line.CountedQty.HasValue;
            var variance = accepted ? line.Variance : 0;
            var impact = accepted ? (long)variance * line.UnitCostMinor : 0L;
            if (accepted)
            {
                if (variance > 0) surplusQty += variance;
                else if (variance < 0) shortageQty += -variance;
                netImpact += impact;
            }

            rows.Add(
            [
                string.IsNullOrWhiteSpace(line.MedicineCode) ? "-" : line.MedicineCode,
                line.MedicineArabicName,
                BatchExpiry(line),
                line.DisplayBookQty.ToString(),
                accepted ? line.CountedQty!.Value.ToString() : "",
                accepted ? variance.ToString() : "",
                Money.FormatPlain(line.UnitCostMinor, currency),
                accepted ? Money.FormatPlain(impact, currency) : ""
            ]);
        }

        var sessionNo = string.IsNullOrWhiteSpace(session.SessionNumber) ? session.Name : session.SessionNumber;
        var dateText = string.IsNullOrWhiteSpace(session.CountDateUtc)
            ? ""
            : UtcClock.FormatLocalDate(session.CountDateUtc);
        var scope = variancesOnly ? "الفروقات فقط" : "كل الأسطر";

        return new ReportTable
        {
            Title = "تقرير الجرد (بعد الإدخال)",
            Subtitle = $"{session.Name} — {scope}",
            SummaryLine =
                $"الجلسة: {sessionNo}  |  التاريخ: {dateText}  |  الزيادة: {surplusQty}  |  النقص: {shortageQty}  |  صافي الأثر المالي: {Money.FormatPlain(netImpact, currency)}",
            HeaderLines =
            [
                $"رقم الجلسة: {sessionNo}    التاريخ: {dateText}",
                "الكميات بالحبة."
            ],
            Landscape = true,
            Columns =
            [
                new("الرمز", 1.0f),
                new("الصنف", 2.0f),
                new("التشغيلة", 1.6f),
                new("الرصيد الدفتري", 1.1f),
                new("الفعلي", 0.9f),
                new("الفرق", 0.9f),
                new("تكلفة الوحدة", 1.3f),
                new("الأثر المالي", 1.4f)
            ],
            Rows = rows,
            TotalsRow =
            [
                "",
                "الإجمالي",
                "",
                "",
                "",
                $"زيادة {surplusQty} / نقص {shortageQty}",
                "",
                Money.FormatPlain(netImpact, currency)
            ],
            FooterLines =
            [
                $"إجمالي الزيادة: {surplusQty} حبة    إجمالي النقص: {shortageQty} حبة    صافي الأثر المالي: {Money.FormatPlain(netImpact, currency)}"
            ]
        };
    }

    private static string BatchExpiry(InventoryCountLine line)
    {
        var batch = string.IsNullOrWhiteSpace(line.BatchNumber) ? "-" : line.BatchNumber;
        var expiry = string.IsNullOrWhiteSpace(line.ExpiryDate) ? "" : line.ExpiryDate;
        return string.IsNullOrEmpty(expiry) ? batch : $"{batch} / {expiry}";
    }

    private static string PackHint(AppServices services, string medicineId, int baseQty)
    {
        var units = services.MedicineUnits.ListForMedicine(medicineId)
            .Where(u => u.FactorToBase > 1)
            .OrderByDescending(u => u.FactorToBase)
            .ToList();
        if (units.Count == 0)
            return "";
        var best = units[0];
        return PackagingUnitRules.FormatAsPacks(baseQty, best.FactorToBase, best.UnitNameAr);
    }
}
