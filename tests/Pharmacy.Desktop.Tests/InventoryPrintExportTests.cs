using Pharmacy.Core.Entities;
using Pharmacy.Data.Database;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class InventoryPrintExportTests
{
    [Fact]
    public void InventoryList_PrintTable_UsesFilteredUnexpiredStock_CostAndValue()
    {
        var live = SnapshotLivePharmacyDb();
        Run(services =>
        {
            var userId = services.RequireUserId();
            var keep = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء طباعة مخزون",
                DefaultPurchasePriceMinor = 250,
                SalePriceMinor = 400
            }, userId);
            var other = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء آخر",
                DefaultPurchasePriceMinor = 100,
                SalePriceMinor = 200
            }, userId);

            services.Medicines.AddOrAdjustBatch(keep.Id, "OK-1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 200, StockMovementTypes.Adjustment, null, userId);
            services.Medicines.AddOrAdjustBatch(keep.Id, "EXP-1", DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd"),
                7, 900, StockMovementTypes.Adjustment, null, userId);
            services.Medicines.AddOrAdjustBatch(other.Id, "OT-1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                4, 100, StockMovementTypes.Adjustment, null, userId);

            using var screen = new InventoryControl(services);
            screen.RefreshData();
            Assert.True(screen.HasPrintAndExportButtonsForTests());
            screen.SearchForTests("طباعة مخزون");

            var table = screen.BuildInventoryExportTableForTests();
            Assert.Equal("قائمة المخزون", table.Title);
            Assert.Contains(InventoryExportTables.UnexpiredStockNote, table.Subtitle);
            Assert.Contains(table.Columns, c => c.Header == "الرمز");
            Assert.Contains(table.Columns, c => c.Header == "اسم الصنف");
            Assert.Contains(table.Columns, c => c.Header == "الرصيد");
            Assert.Contains(table.Columns, c => c.Header == "التكلفة");
            Assert.Contains(table.Columns, c => c.Header == "القيمة الإجمالية");
            Assert.Single(table.Rows);
            Assert.Equal("دواء طباعة مخزون", table.Rows[0][1]);
            Assert.StartsWith("10", table.Rows[0][2]);
            Assert.Equal("2.00 ر.ي", table.Rows[0][3]);
            Assert.Equal("20.00 ر.ي", table.Rows[0][4]);
            Assert.Equal("20.00 ر.ي", table.TotalsRow![4]);
            Assert.EndsWith("20.00 ر.ي", table.SummaryLine);
            AssertNoRawMinor(table);

            var csv = ReportExportHelper.BuildCsv(table);
            Assert.Contains("الرمز,اسم الصنف,الرصيد,التكلفة,القيمة الإجمالية", csv);
            Assert.Contains("20.00 ر.ي", csv);
            Assert.DoesNotContain("دواء آخر", csv);
        });
        AssertLivePharmacyDbUnchanged(live);
    }

    [Fact]
    public void BlankCountSheet_LeavesActualVarianceAndNotesEmpty()
    {
        var live = SnapshotLivePharmacyDb();
        Run(services =>
        {
            var userId = services.RequireUserId();
            var med = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء ورقة جرد",
                DefaultPurchasePriceMinor = 150,
                SalePriceMinor = 300
            }, userId);
            services.Medicines.AddOrAdjustBatch(med.Id, "LOT-S", DateTime.Today.AddMonths(10).ToString("yyyy-MM-dd"),
                18, 150, StockMovementTypes.Adjustment, null, userId);

            var session = services.InventoryCounts.Start(new InventoryCountStartRequest
            {
                Name = "جرد الرف",
                CreatedByUserId = userId
            });

            using var host = new Form { Width = 1400, Height = 800 };
            using var screen = new InventoryCountControl(services);
            host.Controls.Add(screen);
            host.Show();
            screen.RefreshData();
            screen.SelectSessionForTests(session.Id);
            Assert.True(screen.HasCountPrintButtonsForTests());

            var table = screen.BuildBlankCountSheetForTests();
            Assert.Equal("ورقة الجرد (قبل الإدخال)", table.Title);
            Assert.Contains(table.HeaderLines, l => l.Contains(session.SessionNumber));
            Assert.Contains(table.HeaderLines, l => l.Contains("اسم الجارد"));
            Assert.Contains(table.HeaderLines, l => l.Contains("التوقيع"));
            Assert.Equal(
                ["الرمز", "الصنف", "التشغيلة / الصلاحية", "وحدة العد", "الرصيد الدفتري", "الرصيد الفعلي", "الفرق", "ملاحظات"],
                table.Columns.Select(c => c.Header).ToArray());
            Assert.Single(table.Rows);
            Assert.Equal("دواء ورقة جرد", table.Rows[0][1]);
            Assert.Contains("LOT-S", table.Rows[0][2]);
            Assert.Equal("حبة", table.Rows[0][3]);
            Assert.Equal("18", table.Rows[0][4]);
            Assert.Equal("", table.Rows[0][5]);
            Assert.Equal("", table.Rows[0][6]);
            Assert.Equal("", table.Rows[0][7]);
            Assert.True(table.RowHeight >= 30f);

            var csv = ReportExportHelper.BuildCsv(table);
            Assert.Contains("الرصيد الفعلي,الفرق,ملاحظات", csv);
        });
        AssertLivePharmacyDbUnchanged(live);
    }

    [Fact]
    public void CountVarianceReport_IncludesMinorCostImpact_AndTotals()
    {
        var live = SnapshotLivePharmacyDb();
        Run(services =>
        {
            var userId = services.RequireUserId();
            var shortage = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء نقص",
                DefaultPurchasePriceMinor = 1000,
                SalePriceMinor = 1500
            }, userId);
            var surplus = services.Medicines.Save(new Medicine
            {
                ArabicName = "دواء زيادة",
                DefaultPurchasePriceMinor = 400,
                SalePriceMinor = 700
            }, userId);
            services.Medicines.AddOrAdjustBatch(shortage.Id, "SH-1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                10, 1000, StockMovementTypes.Adjustment, null, userId);
            services.Medicines.AddOrAdjustBatch(surplus.Id, "SU-1", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                5, 400, StockMovementTypes.Adjustment, null, userId);

            var session = services.InventoryCounts.Start(new InventoryCountStartRequest
            {
                Name = "جرد الأثر",
                CreatedByUserId = userId
            });
            var shortageLine = session.Lines.Single(l => l.MedicineId == shortage.Id);
            var surplusLine = session.Lines.Single(l => l.MedicineId == surplus.Id);
            Accept(services, session.Id, shortageLine.Id, 7, userId);
            Accept(services, session.Id, surplusLine.Id, 8, userId);

            using var host = new Form { Width = 1400, Height = 800 };
            using var screen = new InventoryCountControl(services);
            host.Controls.Add(screen);
            host.Show();
            screen.RefreshData();
            screen.SelectSessionForTests(session.Id);

            var all = screen.BuildCountVarianceReportForTests(variancesOnly: false);
            Assert.Equal("تقرير الجرد (بعد الإدخال)", all.Title);
            Assert.Equal(2, all.Rows.Count);
            Assert.Contains("كل الأسطر", all.Subtitle);

            var variances = screen.BuildCountVarianceReportForTests(variancesOnly: true);
            Assert.Equal(2, variances.Rows.Count);
            Assert.Contains(variances.Columns, c => c.Header == "تكلفة الوحدة");
            Assert.Contains(variances.Columns, c => c.Header == "الأثر المالي");

            var shortageRow = variances.Rows.Single(r => r[1] == "دواء نقص");
            Assert.Equal("10", shortageRow[3]);
            Assert.Equal("7", shortageRow[4]);
            Assert.Equal("-3", shortageRow[5]);
            Assert.Equal("10.00 ر.ي", shortageRow[6]);
            Assert.Equal("-30.00 ر.ي", shortageRow[7]);

            var surplusRow = variances.Rows.Single(r => r[1] == "دواء زيادة");
            Assert.Equal("5", surplusRow[3]);
            Assert.Equal("8", surplusRow[4]);
            Assert.Equal("3", surplusRow[5]);
            Assert.Equal("4.00 ر.ي", surplusRow[6]);
            Assert.Equal("12.00 ر.ي", surplusRow[7]);

            Assert.Contains("الزيادة: 3", variances.SummaryLine);
            Assert.Contains("النقص: 3", variances.SummaryLine);
            Assert.Contains("صافي الأثر المالي: -18.00 ر.ي", variances.SummaryLine);
            Assert.Equal("-18.00 ر.ي", variances.TotalsRow![7]);

            var csv = ReportExportHelper.BuildCsv(variances);
            Assert.StartsWith("الرمز,الصنف,التشغيلة,الرصيد الدفتري,الفعلي,الفرق,تكلفة الوحدة,الأثر المالي", csv);
            AssertNoRawMinor(variances);
            Assert.Contains("-30.00 ر.ي", csv);
            Assert.Contains("12.00 ر.ي", csv);
            Assert.Contains("-18.00 ر.ي", csv);
        });
        AssertLivePharmacyDbUnchanged(live);
    }

    [Fact]
    public void ReportExportHelper_CustomTableCsv_KeepsGridExportShape()
    {
        using var grid = new DataGridView();
        grid.Columns.Add("A", "عمود أ");
        grid.Columns.Add("B", "عمود ب");
        grid.Rows.Add("1", "قيمة,فاصلة");
        var table = ReportExportHelper.FromGrid(grid, "تقرير", "فرعي", "ملخص");
        Assert.Equal(["عمود أ", "عمود ب"], table.Columns.Select(c => c.Header).ToArray());
        var csv = ReportExportHelper.BuildCsv(table);
        Assert.Contains("عمود أ,عمود ب", csv);
        Assert.Contains("\"قيمة,فاصلة\"", csv);
    }

    [Fact]
    public void StockReports_UseTheSelectedCurrency()
    {
        Run(services =>
        {
            var userId = services.RequireUserId();
            var settings = services.Settings.GetSettings();
            settings.CurrencySymbol = "$";
            services.Settings.SaveSettings(settings, actingUserId: userId);
            services.RefreshSettings();
            var med = services.Medicines.Save(new Medicine { ArabicName = "دواء", DefaultPurchasePriceMinor = 125, SalePriceMinor = 200 }, userId);
            services.Medicines.AddOrAdjustBatch(med.Id, "B", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"),
                1000, 125, StockMovementTypes.Adjustment, null, userId);

            using var screen = new InventoryControl(services);
            screen.RefreshData();
            var table = screen.BuildInventoryExportTableForTests();
            Assert.Equal("1.25 $", table.Rows[0][3]);
            Assert.Equal("1,250.00 $", table.Rows[0][4]);
        });
    }

    private static void AssertNoRawMinor(ReportTable table)
    {
        var texts = table.Columns.Select(c => c.Header).Concat(table.HeaderLines).Concat(table.FooterLines)
            .Append(table.Title).Append(table.Subtitle).Append(table.SummaryLine);
        Assert.DoesNotContain(texts, t => t.Contains("Minor", StringComparison.OrdinalIgnoreCase));
    }

    private static void Accept(AppServices services, string sessionId, string lineId, int counted, string userId)
    {
        services.InventoryCounts.ArmLine(sessionId, lineId, userId);
        var result = services.InventoryCounts.AcceptLineEdit(sessionId, lineId, counted, null, userId);
        Assert.True(result.Accepted);
    }

    private static LiveDbSnapshot SnapshotLivePharmacyDb()
    {
        var path = SqliteConnectionFactory.GetDefaultDatabasePath();
        if (!File.Exists(path))
            return new LiveDbSnapshot(path, Exists: false, Length: 0, WriteUtc: DateTime.MinValue);
        var info = new FileInfo(path);
        return new LiveDbSnapshot(path, Exists: true, info.Length, info.LastWriteTimeUtc);
    }

    private static void AssertLivePharmacyDbUnchanged(LiveDbSnapshot before)
    {
        if (!before.Exists)
        {
            Assert.False(File.Exists(before.Path), "أُنشئ pharmacy.db الحي أثناء الاختبار.");
            return;
        }

        var info = new FileInfo(before.Path);
        Assert.True(info.Exists);
        Assert.Equal(before.Length, info.Length);
        Assert.Equal(before.WriteUtc, info.LastWriteTimeUtc);
    }

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_inv_print_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
                foreach (var form in Application.OpenForms.Cast<Form>().ToList())
                    form.Dispose();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "انتهت مهلة الاختبار.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix);
            }
            catch
            {
            }
        }
        Assert.True(failure is null, failure?.ToString());
    }

    private readonly record struct LiveDbSnapshot(string Path, bool Exists, long Length, DateTime WriteUtc);
}
