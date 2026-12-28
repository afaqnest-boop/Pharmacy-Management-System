using System.Reflection;
using System.Text.Json;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;
using Xunit;

namespace Pharmacy.Tests;

public sealed class UserActivityCoverageTests
{
    [Fact]
    public void Medicine_SaveShowsOldAndNewPrice_AndDeleteIsItsOwnAction()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "بانادول", SalePriceMinor = 1000, DefaultPurchasePriceMinor = 700 });
        Assert.Contains("دواء جديد", Last(fx, UserActivityActions.MedicineSaved));

        med.SalePriceMinor = 1250;
        fx.SaveMedicine(med);
        var details = Last(fx, UserActivityActions.MedicineSaved);
        Assert.Contains(med.Code, details);
        Assert.Contains("سعر البيع: من 10.00 ر.ي إلى 12.50 ر.ي", details);
        Assert.DoesNotContain("سعر الشراء", details);

        med.ReorderLevel = 5;
        fx.SaveMedicine(med);
        Assert.Contains("دون تغيير السعر", Last(fx, UserActivityActions.MedicineSaved));

        fx.Medicines.SoftDelete(med.Id, fx.Admin.Id);
        Assert.Contains("بانادول", Last(fx, UserActivityActions.MedicineDeleted));
        Assert.Equal(3, Count(fx, UserActivityActions.MedicineSaved));
    }

    [Fact]
    public void Purchase_LogsPriceChangeOncePerMedicine_AndOnlyWhenItChanged()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "أموكسيل", SalePriceMinor = 1000, DefaultPurchasePriceMinor = 700 });

        var first = Buy(fx, med.Id, (700, 1000));
        Assert.Equal(0, Count(fx, UserActivityActions.MedicinePriceChangedByPurchase));

        var second = Buy(fx, med.Id, (750, 1050), (800, 1100));
        Assert.NotEqual(first.InvoiceNumber, second.InvoiceNumber);
        Assert.Equal(1, Count(fx, UserActivityActions.MedicinePriceChangedByPurchase));
        var details = Last(fx, UserActivityActions.MedicinePriceChangedByPurchase);
        Assert.Contains("سعر الشراء: من 7.00 ر.ي إلى 8.00 ر.ي", details);
        Assert.Contains("سعر البيع: من 10.00 ر.ي إلى 11.00 ر.ي", details);
        Assert.Contains(second.InvoiceNumber, details);
    }

    [Fact]
    public void Sale_DetailsIncludeDiscountAndReason_OnlyWhenDiscounted()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine { ArabicName = "فيتامين", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "B1", "2030-01-01", 10, 500, StockMovementTypes.Adjustment);

        Sell(fx, med.Id, 0, null);
        Assert.DoesNotContain("خصم", Last(fx, UserActivityActions.SaleCompleted));
        Sell(fx, med.Id, 150, "عميل دائم");
        Assert.Contains("خصم: 1.50 ر.ي، السبب: عميل دائم", Last(fx, UserActivityActions.SaleCompleted));
    }

    [Fact]
    public void UserUpdate_ListsChangedFieldsAndScreens_WithoutThePassword()
    {
        using var fx = new TestDatabaseFixture();
        var user = fx.Users.Create("cash9", "1234", "سالم", UserRoles.Cashier, null,
            AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Customers]), fx.Admin.Id);

        fx.Users.Update(user.Id, "سالم علي", UserRoles.Cashier, true, "secret-99", null,
            AppNavKeys.Serialize([AppNavKeys.Pos, AppNavKeys.Inventory]), fx.Admin.Id);

        var details = Last(fx, UserActivityActions.PasswordChanged);
        Assert.Contains("الاسم الكامل: من «سالم» إلى «سالم علي»", details);
        Assert.Contains("صلاحيات مضافة: المخزون", details);
        Assert.Contains("صلاحيات محذوفة: العملاء", details);
        Assert.Contains("تغيير كلمة المرور", details);
        Assert.DoesNotContain("secret-99", details);
    }

    [Fact]
    public void CustomerAndSupplier_CreateEditDelete_AreLogged()
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "أحمد", CreditLimitMinor = 50_000 });
        Assert.Contains("حد الائتمان: 500.00 ر.ي", Last(fx, UserActivityActions.CustomerCreated));
        customer.CreditLimitMinor = 80_000;
        fx.SaveCustomer(customer);
        Assert.Contains("حد الائتمان: من 500.00 ر.ي إلى 800.00 ر.ي", Last(fx, UserActivityActions.CustomerUpdated));
        fx.Customers.SoftDelete(customer.Id, fx.Admin.Id);
        Assert.Contains(customer.Code, Last(fx, UserActivityActions.CustomerDeleted));

        var supplier = fx.SaveSupplier(new Supplier { Name = "النور" });
        Assert.Contains("مورد جديد", Last(fx, UserActivityActions.SupplierCreated));
        supplier.Phone = "777";
        fx.SaveSupplier(supplier);
        Assert.Contains("الهاتف: من فارغ إلى «777»", Last(fx, UserActivityActions.SupplierUpdated));
        fx.Suppliers.SoftDelete(supplier.Id, fx.Admin.Id);
        Assert.Contains("النور", Last(fx, UserActivityActions.SupplierDeleted));
    }

    [Fact]
    public void RejectedCustomerDelete_LeavesNoEntry()
    {
        using var fx = new TestDatabaseFixture();
        var customer = fx.SaveCustomer(new Customer { Name = "مدين", OpeningDebtMinor = 1000 });
        Assert.Throws<InvalidOperationException>(() => fx.Customers.SoftDelete(customer.Id, fx.Admin.Id));
        Assert.Equal(0, Count(fx, UserActivityActions.CustomerDeleted));
    }

    [Fact]
    public void Units_LogRealChangesOnly()
    {
        using var fx = new TestDatabaseFixture();
        var units = new MedicineUnitRepository(fx.Factory, fx.UnitOfWork);
        var med = fx.SaveMedicine(new Medicine { ArabicName = "شراب", SalePriceMinor = 100 });

        units.ReplaceForMedicine(med.Id, [("باكت", 10, (long?)null, (long?)900)], fx.Admin.Id);
        Assert.Contains("إضافة وحدة باكت × 10", Last(fx, UserActivityActions.MedicineUnitsUpdated));
        units.ReplaceForMedicine(med.Id, [("باكت", 10, (long?)null, (long?)900)], fx.Admin.Id);
        Assert.Equal(1, Count(fx, UserActivityActions.MedicineUnitsUpdated));

        var pack = units.ListForMedicine(med.Id).Single(u => u.UnitNameAr == "باكت");
        pack.SalePriceMinor = 950;
        units.Save(pack, fx.Admin.Id);
        Assert.Contains("سعر بيع باكت: من «9.00 ر.ي» إلى «9.50 ر.ي»", Last(fx, UserActivityActions.MedicineUnitsUpdated));

        units.ReplaceForMedicine(med.Id, Array.Empty<(string, int, long?, long?)>(), fx.Admin.Id);
        Assert.Contains("إزالة وحدة باكت", Last(fx, UserActivityActions.MedicineUnitsUpdated));
    }

    [Fact]
    public void ClearingACount_LogsTheDiscardedQuantity_ButNotAnEmptyLine()
    {
        using var fx = new TestDatabaseFixture();
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var med = fx.SaveMedicine(new Medicine { ArabicName = "مرهم", SalePriceMinor = 100 });
        fx.AdjustBatch(med.Id, "MR-1", "2030-01-01", 10, 50, StockMovementTypes.Adjustment);
        var session = counts.Start(new InventoryCountStartRequest { Name = "جرد", CreatedByUserId = fx.Admin.Id });
        var line = counts.GetById(session.Id)!.Lines.Single();

        counts.ArmLine(session.Id, line.Id, fx.Admin.Id);
        counts.ClearArm(session.Id, line.Id, fx.Admin.Id);
        Assert.Equal(0, Count(fx, UserActivityActions.CountLineCleared));

        counts.ArmLine(session.Id, line.Id, fx.Admin.Id);
        counts.AcceptLineEdit(session.Id, line.Id, 7, null, fx.Admin.Id);
        counts.ClearArm(session.Id, line.Id, fx.Admin.Id);
        var details = Last(fx, UserActivityActions.CountLineCleared);
        Assert.Contains("MR-1", details);
        Assert.EndsWith("الممسوحة: 7", details);
    }

    [Fact]
    public void SettingsAndPairing_AreLogged_WithoutSecrets()
    {
        using var fx = new TestDatabaseFixture();
        var settings = fx.Settings.GetSettings();
        settings.PharmacyName = "صيدلية الأمل";
        settings.CloudBaseUrl = "https://user:hidden@cloud.test/path?key=hidden";
        settings.CloudApiToken = "token-hidden";
        fx.Settings.SaveSettings(settings, actingUserId: fx.Admin.Id);
        var details = Last(fx, UserActivityActions.SettingsUpdated);
        Assert.Contains("صيدلية الأمل", details);
        Assert.Contains("cloud.test", details);
        Assert.Contains("تغيير مفتاح السحابة", details);
        Assert.DoesNotContain("hidden", details);

        fx.Settings.SaveSettings(fx.Settings.GetSettings(), actingUserId: fx.Admin.Id);
        Assert.Equal(ActivityChanges.NoChange, Last(fx, UserActivityActions.SettingsUpdated));

        var token = JsonSerializer.Serialize(new { cloudBaseUrl = "https://pair.test", cloudApiToken = "pair-hidden", deviceCode = "D02" });
        Assert.True(fx.Settings.TryApplyPairingToken(token, out var error, fx.Admin.Id), error);
        Assert.Equal("خادم السحابة: pair.test، رمز الجهاز: D02", Last(fx, UserActivityActions.CloudPairingApplied));
    }

    [Fact]
    public void BackupAndRestore_AreLogged_AndAutomaticBackupIsNot()
    {
        using var fx = new TestDatabaseFixture();
        var dir = Path.Combine(Path.GetTempPath(), $"pharmacy_activity_{Guid.NewGuid():N}");
        try
        {
            var service = new DatabaseBackupService(fx.Factory);
            service.RunAutoDailyBackupIfDue(dir, "");
            Assert.Equal(0, Count(fx, UserActivityActions.BackupCreated));

            var file = Path.Combine(dir, "manual.db");
            service.CreateBackup(file, fx.Admin.Id);
            Assert.Equal("ملف manual.db", Last(fx, UserActivityActions.BackupCreated));

            service.RestoreBackup(file, fx.Admin.Id);
            Assert.Equal("ملف manual.db", Last(fx, UserActivityActions.BackupRestored));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FailedLogin_IsLoggedForKnownUserOnly()
    {
        using var fx = new TestDatabaseFixture();
        var activity = new UserActivityRepository(fx.Factory);
        Assert.True(activity.LogFailedLogin("ADMIN"));
        Assert.False(activity.LogFailedLogin("no-such-user"));
        var entry = Assert.Single(activity.Search(new UserActivityQuery { Action = UserActivityActions.LoginFailed }));
        Assert.Equal("فشل", entry.Result);
        Assert.Equal(fx.Admin.Id, entry.UserId);
        Assert.Contains("غير مطابق", entry.Details);

        Assert.True(activity.LogFailedLogin("admin"));
        Assert.Contains(activity.Search(new UserActivityQuery { Action = UserActivityActions.LoginFailed }),
            e => e.Details!.Contains("كلمة المرور غير صحيحة"));
    }

    [Fact]
    public void Search_FiltersByUserActionPeriodAndText()
    {
        using var fx = new TestDatabaseFixture();
        var activity = new UserActivityRepository(fx.Factory);
        var other = fx.Users.Create("mona", "1234", "منى", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        activity.Log(fx.Admin.Id, UserActivityActions.SaleCompleted, "فاتورة INV-100%");
        activity.Log(other.Id, UserActivityActions.SaleCompleted, "فاتورة INV-1000");
        activity.Log(other.Id, UserActivityActions.Logout, "تسجيل خروج");

        Assert.Equal(2, activity.Count(new UserActivityQuery { Action = UserActivityActions.SaleCompleted }));
        Assert.Equal(2, activity.Count(new UserActivityQuery { UserId = other.Id }));
        Assert.Equal(1, activity.Count(new UserActivityQuery { UserId = other.Id, Action = UserActivityActions.Logout }));

        // A typed % is text, not a wildcard; the Arabic action name and the user name are searchable too.
        Assert.Single(activity.Search(new UserActivityQuery { Search = "100%" }));
        Assert.Equal(2, activity.Count(new UserActivityQuery { Search = "إتمام بيع" }));
        Assert.Equal("منى", activity.Search(new UserActivityQuery { Search = "منى", Action = UserActivityActions.Logout }).Single().UserFullName);
        Assert.Equal(1, activity.Count(new UserActivityQuery { Search = "INV-١٠٠٠" }));

        SetTime(fx, UserActivityActions.Logout, new DateTime(2026, 5, 10, 23, 59, 0, DateTimeKind.Local));
        var day = new DateTime(2026, 5, 10);
        Assert.Equal(1, activity.Count(new UserActivityQuery { LocalFrom = day, LocalTo = day }));
        Assert.Equal(1, activity.Count(new UserActivityQuery { LocalFrom = day.AddDays(1), LocalTo = day.AddDays(-1) }));
        Assert.Equal(0, activity.Count(new UserActivityQuery { LocalFrom = day.AddDays(1), LocalTo = day.AddDays(1) }));
        Assert.Equal(0, activity.Count(new UserActivityQuery { LocalFrom = day.AddDays(-1), LocalTo = day.AddDays(-1) }));

        var all = activity.Search(new UserActivityQuery());
        Assert.Equal(activity.Count(new UserActivityQuery()), all.Count);
        Assert.Equal(all.Skip(1).Take(2).Select(x => x.Id), activity.Search(new UserActivityQuery(), 2, 1).Select(x => x.Id));
    }

    [Fact]
    public void EveryAction_HasAUniqueArabicLabel()
    {
        var actions = typeof(UserActivityActions)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.Equal(actions.Order(), UserActivityLabels.All.Select(x => x.Action).Order());
        Assert.Equal(actions.Count, UserActivityLabels.All.Select(x => x.Label).Distinct().Count());
        Assert.All(UserActivityLabels.All, x => Assert.DoesNotContain(x.Label, char.IsAsciiLetter));
        Assert.Equal(UserActivityLabels.Unknown, UserActivityLabels.Label("SomethingNew"));
    }

    private static Purchase Buy(TestDatabaseFixture fx, string medicineId, params (long Cost, long Sale)[] lines) =>
        fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = lines.Sum(l => l.Cost),
            PaymentMethod = PaymentMethods.Cash,
            Items = lines.Select((l, i) => new PurchaseCreateItemRequest
            {
                MedicineId = medicineId,
                BatchNumber = $"P{i}",
                ExpiryDate = "2030-01-01",
                Quantity = 1,
                UnitCostMinor = l.Cost,
                UnitSalePriceMinor = l.Sale
            }).ToList()
        });

    private static void Sell(TestDatabaseFixture fx, string medicineId, long discount, string? reason) =>
        fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            PaymentMethod = PaymentMethods.Cash,
            DiscountMinor = discount,
            DiscountReason = reason,
            PaidAmountMinor = 1000 - discount,
            Items = [new SaleCheckoutItemRequest { MedicineId = medicineId, Quantity = 1, UnitPriceMinor = 1000 }]
        });

    private static string Last(TestDatabaseFixture fx, string action) =>
        new UserActivityRepository(fx.Factory).Search(new UserActivityQuery { Action = action }, 1).Single().Details!;

    private static int Count(TestDatabaseFixture fx, string action) =>
        new UserActivityRepository(fx.Factory).Count(new UserActivityQuery { Action = action });

    private static void SetTime(TestDatabaseFixture fx, string action, DateTime local)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE UserActivityLogs SET OccurredAtUtc = @At WHERE Action = @Action;";
        cmd.Parameters.AddWithValue("@At", UtcClock.ToIso(local));
        cmd.Parameters.AddWithValue("@Action", action);
        cmd.ExecuteNonQuery();
    }
}
