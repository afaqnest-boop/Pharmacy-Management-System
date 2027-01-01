using Pharmacy.Core.Reports;

namespace Pharmacy.Data.Repositories;

public sealed partial class ReportRepository
{
    /// <summary>Purchased and free quantities of the period, by medicine and by supplier. See <see cref="SupplierBonusReport"/>.</summary>
    public SupplierBonusReport GetSupplierBonusReport(DateTime localFromDate, DateTime localToDate)
    {
        var (fromIso, toIso) = ToUtcRange(localFromDate, localToDate);
        var report = new SupplierBonusReport { PaidToSuppliersMinor = LoadPaidToSuppliers(fromIso, toIso) };
        var lines = LoadBonusLines(fromIso, toIso);
        foreach (var line in lines)
            Add(report, line);

        var sales = LoadMedicineSales(fromIso, toIso, LoadReturnAdjustments(fromIso, toIso));
        report.Medicines = lines.GroupBy(l => l.MedicineId, StringComparer.Ordinal).Select(group =>
        {
            var first = group.First();
            var row = new BonusMedicineRow { MedicineId = first.MedicineId, Code = first.MedicineCode, ArabicName = first.MedicineName };
            Sum(row, group);
            if (sales.TryGetValue(group.Key, out var sold))
                (row.SoldUnits, row.RevenueMinor, row.CostOfSoldMinor) = (sold.Quantity, sold.Revenue, sold.Cost);
            return row;
        }).OrderByDescending(r => r.FreeUnits).ThenBy(r => r.ArabicName, StringComparer.Ordinal).ToList();

        report.Suppliers = lines.GroupBy(l => l.SupplierId ?? "", StringComparer.Ordinal).Select(group =>
        {
            var first = group.First();
            var row = new BonusSupplierRow
            {
                SupplierId = first.SupplierId,
                SupplierCode = first.SupplierCode,
                SupplierName = first.SupplierName,
                BonusInvoiceCount = group.Where(l => l.FreeUnits > 0).Select(l => l.PurchaseId).Distinct().Count()
            };
            Sum(row, group);
            return row;
        }).OrderByDescending(r => r.BonusValueMinor).ThenBy(r => r.SupplierName, StringComparer.Ordinal).ToList();

        report.Lines = lines.Where(l => l.FreeUnits > 0).ToList();
        return report;
    }

    private static void Add(SupplierBonusReport report, BonusLineRow line)
    {
        report.PurchasedUnits += line.PurchasedUnits;
        report.FreeUnits += line.FreeUnits;
        report.PurchaseValueMinor += line.PurchaseValueMinor;
        report.BonusValueMinor += line.BonusValueMinor;
    }

    private static void Sum(BonusQuantities row, IEnumerable<BonusLineRow> lines)
    {
        foreach (var line in lines)
        {
            row.PurchasedUnits += line.PurchasedUnits;
            row.FreeUnits += line.FreeUnits;
            row.PurchaseValueMinor += line.PurchaseValueMinor;
            row.BonusValueMinor += line.BonusValueMinor;
        }
    }

    /// <param name="withReturned">Also the lines that went back whole; otherwise only what the pharmacy kept.</param>
    private List<BonusLineRow> LoadBonusLines(string fromIso, string toIso, bool withReturned = false)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            WITH returned AS (
                SELECT PurchaseItemId, SUM(Quantity - FreeQuantity) AS Purchased, SUM(FreeQuantity) AS Free, SUM(ValueMinor) AS Value
                FROM PurchaseReturnItems GROUP BY PurchaseItemId)
            SELECT p.Id, p.InvoiceNumber, p.PurchaseDateUtc, p.SupplierId, s.Code, COALESCE(s.Name, 'مورد غير محدد'),
                   pi.MedicineId, COALESCE(m.Code, ''), m.ArabicName, pi.BatchNumber,
                   pi.Quantity - pi.FreeQuantity, pi.FreeQuantity, pi.LineTotalMinor,
                   COALESCE(rt.Purchased, 0), COALESCE(rt.Free, 0), COALESCE(rt.Value, 0),
                   p.TotalCostMinor, COALESCE(p.DiscountMinor, 0), m.DefaultPurchasePriceMinor,
                   pi.BatchId, COALESCE(pi.ExpiryDate, ''), pi.UnitCostMinor
            FROM PurchaseItems pi
            INNER JOIN Purchases p ON p.Id = pi.PurchaseId
            INNER JOIN Medicines m ON m.Id = pi.MedicineId
            LEFT JOIN Suppliers s ON s.Id = p.SupplierId
            LEFT JOIN returned rt ON rt.PurchaseItemId = pi.Id
            WHERE p.PurchaseDateUtc >= @From AND p.PurchaseDateUtc < @To
            ORDER BY p.PurchaseDateUtc DESC, pi.rowid;
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);

        var read = new List<(BonusLineRow Row, int Purchased, decimal Paid, long CatalogPrice)>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var purchased = r.GetInt32(10);
                var total = r.GetInt64(16);
                var subtotal = total + r.GetInt64(17);
                // The invoice discount belongs to its lines in proportion, as it does when they are returned.
                var paid = subtotal == 0 ? 0m : (decimal)r.GetInt64(12) * total / subtotal;
                var left = purchased - r.GetInt32(13);
                read.Add((new BonusLineRow
                {
                    PurchaseId = r.GetString(0),
                    InvoiceNumber = r.GetString(1),
                    PurchaseDateUtc = r.GetString(2),
                    SupplierId = r.IsDBNull(3) ? null : r.GetString(3),
                    SupplierCode = r.IsDBNull(4) ? null : r.GetString(4),
                    SupplierName = r.GetString(5),
                    MedicineId = r.GetString(6),
                    MedicineCode = r.GetString(7),
                    MedicineName = r.GetString(8),
                    BatchNumber = r.IsDBNull(9) ? "" : r.GetString(9),
                    PurchasedUnits = left,
                    FreeUnits = r.GetInt32(11) - r.GetInt32(14),
                    ReturnedUnits = r.GetInt32(13) + r.GetInt32(14),
                    ReturnedFreeUnits = r.GetInt32(14),
                    BatchId = r.IsDBNull(19) ? null : r.GetString(19),
                    ExpiryDate = r.GetString(20),
                    StockUnitCostMinor = r.GetInt64(21),
                    PurchaseValueMinor = left == 0 ? 0 : (long)Math.Round(paid, MidpointRounding.AwayFromZero) - r.GetInt64(15)
                }, purchased, paid, r.GetInt64(18)));
            }
        }

        // Free goods on a line of their own are worth what the same medicine cost on that invoice, else its catalog price.
        var prices = read.Where(l => l.Purchased > 0)
            .GroupBy(l => (l.Row.PurchaseId, l.Row.MedicineId))
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Paid) / g.Sum(l => (decimal)l.Purchased));
        foreach (var (row, purchased, paid, catalogPrice) in read)
        {
            var price = purchased > 0 ? paid / purchased
                : prices.TryGetValue((row.PurchaseId, row.MedicineId), out var same) ? same : catalogPrice;
            row.BonusValueMinor = (long)Math.Round(price * row.FreeUnits, MidpointRounding.AwayFromZero);
        }
        return read.Select(l => l.Row).Where(l => withReturned || l.ReceivedUnits > 0).ToList();
    }

    /// <summary>
    /// Payments less money returned by suppliers. Supplier credit is neither: it was paid when it was first given, and it is
    /// given back only when a receipt records it.
    /// </summary>
    private long LoadPaidToSuppliers(string fromIso, string toIso)
    {
        using var conn = _factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COALESCE(SUM(COALESCE(PaidBaseMinor, AmountMinor)), 0) FROM PurchasePayments
                 WHERE PaymentMethod <> 'SupplierCredit' AND PaidAtUtc >= @From AND PaidAtUtc < @To)
              - (SELECT COALESCE(SUM(RefundMinor), 0) FROM PurchaseReturns
                 WHERE SupplierCreditMinor = 0 AND ReturnDateUtc >= @From AND ReturnDateUtc < @To)
              + (SELECT COALESCE(SUM(AmountMinor), 0) FROM SupplierCreditMovements
                 WHERE Kind = 'Receipt' AND OccurredAtUtc >= @From AND OccurredAtUtc < @To);
            """;
        cmd.Parameters.AddWithValue("@From", fromIso);
        cmd.Parameters.AddWithValue("@To", toIso);
        return (long)cmd.ExecuteScalar()!;
    }
}
