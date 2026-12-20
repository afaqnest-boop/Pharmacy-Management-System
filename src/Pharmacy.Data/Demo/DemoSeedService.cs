using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Demo;

public sealed class DemoSeedReport
{
    public string DatabasePath { get; init; } = string.Empty;
    public int UsersInserted { get; set; }
    public int MedicinesInserted { get; set; }
    public int BatchesInserted { get; set; }
    public int CustomersInserted { get; set; }
    public int SuppliersInserted { get; set; }
    public int PurchasesInserted { get; set; }
    public int SalesInserted { get; set; }
    public int AdjustmentsInserted { get; set; }
    public int ReturnsInserted { get; set; }
    public int OutboxInserted { get; set; }
    public int ActivityInserted { get; set; }
    public Dictionary<string, int> TotalsAfter { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Idempotent Arabic demo seed into a dedicated DB path (default: pharmacy-demo.db).
/// Uses DEMO-/تجريبي prefixes and ClientRequestId keys — never truncates tables.
/// </summary>
public sealed class DemoSeedService
{
    public const string SeedMarkerKey = "DemoSeedPack";
    public const string SeedMarkerValue = "v1-large";

    private static readonly string[] Categories =
    [
        "مسكنات", "مضادات حيوية", "فيتامينات", "جهاز هضمي", "جلدية", "قلب وضغط", "سكر", "أطفال"
    ];

    private static readonly (string Ar, string Sci, string Unit, int Cost, int Sale)[] Catalog =
    [
        ("باراسيتامول 500 مجم", "Paracetamol", "أقراص", 800, 1500),
        ("إيبوبروفين 400 مجم", "Ibuprofen", "أقراص", 1200, 2200),
        ("أموكسيسيلين 500 مجم", "Amoxicillin", "كبسولات", 2500, 4500),
        ("أوجمنتين 1 جم", "Amoxicillin/Clavulanate", "أقراص", 8000, 14000),
        ("أزيثروميسين 250 مجم", "Azithromycin", "أقراص", 6000, 11000),
        ("سيتريزين 10 مجم", "Cetirizine", "أقراص", 1500, 2800),
        ("لوراتادين 10 مجم", "Loratadine", "أقراص", 1400, 2600),
        ("أوميبرازول 20 مجم", "Omeprazole", "كبسولات", 3000, 5500),
        ("بانتوبرازول 40 مجم", "Pantoprazole", "أقراص", 3500, 6000),
        ("ميتفورمين 500 مجم", "Metformin", "أقراص", 2000, 3800),
        ("أتورفاستاتين 20 مجم", "Atorvastatin", "أقراص", 4500, 8000),
        ("أملوديبين 5 مجم", "Amlodipine", "أقراص", 2200, 4000),
        ("لوسارتان 50 مجم", "Losartan", "أقراص", 2800, 5000),
        ("أسبرين 100 مجم", "Aspirin", "أقراص", 700, 1400),
        ("فيتامين د3 5000", "Cholecalciferol", "كبسولات", 5000, 9000),
        ("فيتامين سي 1000", "Ascorbic Acid", "أقراص", 2500, 4500),
        ("زنك 50 مجم", "Zinc Sulfate", "أقراص", 1800, 3200),
        ("حديد فولي كيد", "Iron + Folic Acid", "شراب", 4000, 7500),
        ("شراب كحة أطفال", "Cough Syrup Pediatric", "شراب", 3000, 5500),
        ("قطرة عين مرطبة", "Artificial Tears", "قطرة", 3500, 6500),
        ("مرهم جلد مضاد فطري", "Clotrimazole Cream", "مرهم", 2800, 5200),
        ("ديكلوفيناك جل", "Diclofenac Gel", "جل", 3200, 5800),
        ("هايدروكورتيزون كريم", "Hydrocortisone", "كريم", 2600, 4800),
        ("سالبوتامول بخاخ", "Salbutamol Inhaler", "بخاخ", 9000, 16000),
        ("مونتيلوكاست 10 مجم", "Montelukast", "أقراص", 7000, 12500),
        ("دوكسيسايكلين 100 مجم", "Doxycycline", "كبسولات", 4000, 7200),
        ("سيبروفلوكساسين 500", "Ciprofloxacin", "أقراص", 4500, 8200),
        ("ميترونيدازول 500", "Metronidazole", "أقراص", 1800, 3400),
        ("لابتازيم شراب", "Lactase Enzyme", "شراب", 5500, 9800),
        ("ملين لاكتولوز", "Lactulose", "شراب", 4200, 7600),
        ("مضاد حموضة معلق", "Antacid Suspension", "معلق", 2000, 3600),
        ("محلول جفاف أطفال", "ORS", "أكياس", 900, 1800),
        ("باراسيتامول شراب", "Paracetamol Syrup", "شراب", 2200, 4000),
        ("إيبوبروفين شراب", "Ibuprofen Syrup", "شراب", 2800, 5000),
        ("قطرة أذن ملطفة", "Ear Drops", "قطرة", 3000, 5600),
        ("غسول فم مطهر", "Antiseptic Mouthwash", "محلول", 3500, 6200),
        ("لاصقات جروح كبيرة", "Wound Dressing", "قطعة", 1500, 2800),
        ("قفازات فحص علبة", "Exam Gloves", "علبة", 6000, 11000),
        ("ميزان حرارة رقمي", "Digital Thermometer", "قطعة", 4500, 8500),
        ("كمامة طبية علبة", "Surgical Masks", "علبة", 2500, 4800),
        ("تعقيم يدوي جل", "Hand Sanitizer Gel", "زجاجة", 2000, 3800),
        ("كالسيوم + د3", "Calcium + D3", "أقراص", 3800, 7000),
        ("مغنيسيوم 400", "Magnesium", "أقراص", 3200, 5900),
        ("بروبيوتيك كبسول", "Probiotic", "كبسولات", 7000, 12500),
        ("مهدئ سعال ليلي", "Night Cough Suppressant", "شراب", 3600, 6500)
    ];

    private static readonly string[] CustomerNames =
    [
        "أحمد علي", "فاطمة حسن", "محمد سعيد", "نورة عبدالله", "خالد إبراهيم",
        "سارة يوسف", "عبدالرحمن طه", "مريم جابر", "يوسف كمال", "هند فؤاد",
        "عمر سليم", "ليلى نادر", "طارق محمود", "رانيا سمير", "باسم عادل",
        "دينا كريم", "حسام فهد", "إيمان راشد", "وليد أنور", "منى صالح",
        "كريم زكي", "شيماء هاني", "ماجد نور", "غادة أمين", "سامي جلال",
        "نهى وائل", "فهد عارف", "آية منصور"
    ];

    private static readonly string[] SupplierNames =
    [
        "شركة الدواء المتحدة", "مؤسسة الشفاء للتوريد", "البيت الطبي", "صيدلة الجملة الحديثة",
        "توزيع الرشيد", "معامل النور", "وكالة الأمل", "مستودعات الصحة",
        "تجارة الفارابي", "إمداد الحكمة", "شركة اليقينسمين الطبية", "توريد البركة"
    ];

    public static void EnsureNotLiveDatabase(string dbPath)
    {
        var full = Path.GetFullPath(dbPath);
        var live = Path.GetFullPath(SqliteConnectionFactory.GetDefaultDatabasePath());
        if (string.Equals(full, live, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("لا يمكن تعبئة البيانات التجريبية في قاعدة بيانات الصيدلية الحية.");
    }

    /// <summary>
    /// Demo DB only: if the accounting period is closed through a date inside the seed history window,
    /// move the close date back to just before that window so back-dated demo documents can post.
    /// Returns the previous value when it was changed, otherwise null. Nothing is deleted.
    /// </summary>
    public static string? ReopenPeriodForDemoHistory(string dbPath)
    {
        EnsureNotLiveDatabase(dbPath);
        var factory = new SqliteConnectionFactory(dbPath);
        new DatabaseInitializer(factory).Initialize();
        var windowStart = DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd");
        using var conn = factory.OpenConnection();
        using var read = conn.CreateCommand();
        read.CommandText = "SELECT Value FROM AppSettings WHERE Key = 'ClosedThroughBusinessDate' LIMIT 1;";
        var current = read.ExecuteScalar()?.ToString();
        conn.Close();
        if (string.IsNullOrWhiteSpace(current) || string.CompareOrdinal(current, windowStart) <= 0)
            return null;
        UpsertSetting(factory, "ClosedThroughBusinessDate", windowStart);
        return current;
    }

    public static DemoSeedReport Run(string? databasePath = null)
    {
        var dbPath = string.IsNullOrWhiteSpace(databasePath)
            ? SqliteConnectionFactory.GetDemoDatabasePath()
            : databasePath;
        EnsureNotLiveDatabase(dbPath);

        var factory = new SqliteConnectionFactory(dbPath);
        var uow = new SqliteUnitOfWork(factory);
        new DatabaseInitializer(factory).Initialize();

        var users = new UserRepository(factory, uow);
        var medicines = new MedicineRepository(factory, uow);
        var suppliers = new SupplierRepository(factory, uow);
        var customers = new CustomerRepository(factory, uow);
        var purchases = new PurchaseRepository(factory, uow);
        var sales = new SalesRepository(factory, uow);
        var report = new DemoSeedReport { DatabasePath = dbPath };

        var admin = users.Authenticate("admin", "1234")
            ?? users.GetAll().First(u => u.Role == UserRoles.Admin && u.IsActive);

        report.UsersInserted += EnsureCashier(users, "cashier", "كاشير تجريبي 1", "1234", admin.Id);
        report.UsersInserted += EnsureCashier(users, "cashier2", "كاشير تجريبي 2", "1234", admin.Id);
        var cashier = users.Authenticate("cashier", "1234") ?? admin;
        var cashier2 = users.Authenticate("cashier2", "1234") ?? cashier;

        var medIds = new List<string>(Catalog.Length);
        for (var i = 0; i < Catalog.Length; i++)
        {
            var (ar, sci, unit, cost, sale) = Catalog[i];
            var barcode = $"DEMO-MED-{(i + 1):00}";
            var existing = medicines.FindByBarcode(barcode);
            if (existing is not null)
            {
                medIds.Add(existing.Id);
                continue;
            }

            var saved = medicines.Save(new Medicine
            {
                Barcode = barcode,
                ArabicName = $"تجريبي — {ar}",
                ScientificName = sci,
                Category = Categories[i % Categories.Length],
                Strength = null,
                Unit = unit,
                DefaultPurchasePriceMinor = cost,
                SalePriceMinor = sale,
                ReorderLevel = i >= 35 ? 40 : 8,
                IsActive = true
            }, admin.Id);
            medIds.Add(saved.Id);
            report.MedicinesInserted++;

            // Multi-unit packaging for several demo medicines (factors → حبة directly).
            if (i < 10)
            {
                var units = new MedicineUnitRepository(factory, uow);
                units.ReplaceForMedicine(saved.Id,
                [
                    (PackagingUnitNames.Pack, 10),
                    (PackagingUnitNames.Carton, i % 2 == 0 ? 100 : 120)
                ], admin.Id);
            }
        }

        var supplierIds = new List<string>();
        for (var i = 0; i < SupplierNames.Length; i++)
        {
            var phone = $"DEMO-S-{(i + 1):00}";
            var existing = FindSupplierByPhone(suppliers, phone);
            if (existing is not null)
            {
                supplierIds.Add(existing.Id);
                continue;
            }

            var s = suppliers.Save(new Supplier
            {
                Name = $"تجريبي — {SupplierNames[i]}",
                Phone = phone,
                Notes = $"DEMO-SUP-{(i + 1):00}"
            }, admin.Id);
            supplierIds.Add(s.Id);
            report.SuppliersInserted++;
        }

        var customerIds = new List<string>();
        for (var i = 0; i < 28; i++)
        {
            var phone = $"DEMO-C-{(i + 1):00}";
            var existing = FindCustomerByPhone(customers, phone);
            if (existing is not null)
            {
                customerIds.Add(existing.Id);
                continue;
            }

            var c = customers.Save(new Customer
            {
                Name = $"تجريبي — {CustomerNames[i % CustomerNames.Length]} {(i + 1):00}",
                Phone = phone,
                Address = "صنعاء — بيانات تجريبية",
                Notes = $"DEMO-CUS-{(i + 1):00}"
            }, admin.Id);
            customerIds.Add(c.Id);
            report.CustomersInserted++;
        }

        EnsureDemoCapital(factory, admin.Id);

        // ≥15 purchases → multiple FEFO lots (healthy / near-expiry) + some AP
        for (var p = 0; p < 18; p++)
        {
            var clientId = $"DEMO-PUR-{(p + 1):00}";
            if (PurchaseExists(factory, clientId))
                continue;

            var itemCount = 3;
            var items = new List<PurchaseCreateItemRequest>();
            for (var k = 0; k < itemCount; k++)
            {
                var medIx = (p * itemCount + k) % medIds.Count;
                var med = medicines.FindByBarcode($"DEMO-MED-{(medIx + 1):00}")!;
                var cost = Math.Max(100, med.DefaultPurchasePriceMinor);
                var sale = Math.Max(cost + 100, med.SalePriceMinor);

                // Primary healthy lot
                items.Add(new PurchaseCreateItemRequest
                {
                    MedicineId = medIds[medIx],
                    BatchNumber = $"DEMO-H-{medIx + 1:00}-A",
                    ExpiryDate = DateTime.Today.AddMonths(14).ToString("yyyy-MM-dd"),
                    Quantity = 40 + (medIx % 5) * 5,
                    UnitCostMinor = cost,
                    UnitSalePriceMinor = sale
                });

                // Near-expiry lot (≤30d) for FEFO pressure
                items.Add(new PurchaseCreateItemRequest
                {
                    MedicineId = medIds[medIx],
                    BatchNumber = $"DEMO-N-{medIx + 1:00}-B",
                    ExpiryDate = DateTime.Today.AddDays(10 + (medIx % 15)).ToString("yyyy-MM-dd"),
                    Quantity = 8 + (medIx % 4),
                    UnitCostMinor = cost,
                    UnitSalePriceMinor = sale
                });
            }

            var subtotal = items.Sum(i => i.UnitCostMinor * (long)i.Quantity);
            var discount = p % 4 == 0 ? subtotal / 20 : 0;
            var net = subtotal - discount;
            // Mix paid-full / partial AP
            var paid = p % 3 == 0 ? net / 2 : (p % 3 == 1 ? net : net * 3 / 4);

            purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplierIds[p % supplierIds.Count],
                SupplierInvoiceRef = $"تجريبي-فاتورة-{p + 1:00}",
                Notes = "شراء تجريبي DEMO",
                RecordedByUserId = admin.Id,
                PurchaseDateUtcOverride = DateTime.UtcNow.Date.AddDays(-(16 - p)).AddHours(9),
                DiscountMinor = discount,
                PaidAmountMinor = paid,
                PaymentMethod = p % 2 == 0 ? PaymentMethods.Cash : PaymentMethods.BankTransfer,
                ClientRequestId = clientId,
                Items = items
            });
            report.PurchasesInserted++;
            report.BatchesInserted += items.Count;
        }

        // Expired (not sellable) + extra healthy lots to push batch count / low-stock markers
        for (var i = 0; i < medIds.Count; i++)
        {
            var medId = medIds[i];
            var cost = Catalog[i].Cost;

            if (!BatchExists(factory, medId, $"DEMO-E-{i + 1:00}", DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd")))
            {
                medicines.AddOrAdjustBatch(
                    medId,
                    $"DEMO-E-{i + 1:00}",
                    DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd"),
                    quantityDelta: 6,
                    unitCostMinor: cost,
                    movementType: StockMovementTypes.Adjustment,
                    notes: "تشغيلة منتهية تجريبية DEMO",
                    actingUserId: admin.Id);
                report.BatchesInserted++;
                report.AdjustmentsInserted++;
            }

            // Second healthy lot for every other medicine (extra FEFO depth)
            if (i % 2 == 0)
            {
                var exp = DateTime.Today.AddMonths(8).ToString("yyyy-MM-dd");
                var bn = $"DEMO-H-{i + 1:00}-C";
                if (!BatchExists(factory, medId, bn, exp))
                {
                    medicines.AddOrAdjustBatch(
                        medId, bn, exp,
                        quantityDelta: 25,
                        unitCostMinor: cost,
                        movementType: StockMovementTypes.Adjustment,
                        notes: "مخزون إضافي تجريبي DEMO",
                        actingUserId: admin.Id);
                    report.BatchesInserted++;
                    report.AdjustmentsInserted++;
                }
            }
        }

        // A few negative adjustments on high-stock lots (inventory movement mix)
        for (var i = 0; i < 8; i++)
        {
            var medId = medIds[i];
            var bn = $"DEMO-H-{i + 1:00}-A";
            var exp = DateTime.Today.AddMonths(14).ToString("yyyy-MM-dd");
            var adjKey = $"DEMO-ADJ-{i + 1:00}";
            if (SettingExists(factory, adjKey))
                continue;
            try
            {
                medicines.AddOrAdjustBatch(
                    medId, bn, exp,
                    quantityDelta: -2,
                    unitCostMinor: Catalog[i].Cost,
                    movementType: StockMovementTypes.Adjustment,
                    notes: adjKey,
                    actingUserId: admin.Id);
                UpsertSetting(factory, adjKey, "1");
                report.AdjustmentsInserted++;
            }
            catch
            {
                // Skip if lot missing/insufficient — seed remains idempotent.
            }
        }

        var paymentMethods = new[]
        {
            PaymentMethods.Cash, PaymentMethods.Card, PaymentMethods.BankTransfer, PaymentMethods.Other
        };

        for (var s = 0; s < 65; s++)
        {
            var clientId = $"DEMO-SALE-{(s + 1):00}";
            if (SaleExists(factory, clientId))
                continue;

            var medIx = s % medIds.Count;
            var med = medicines.FindByBarcode($"DEMO-MED-{(medIx + 1):00}")!;
            var qty = 1 + (s % 3);
            var unitPrice = Math.Max(100, med.SalePriceMinor);
            var line = unitPrice * qty;
            var discount = s % 7 == 0 ? Math.Min(line / 10, line - 50) : 0;
            var net = line - discount;

            string? customerId = null;
            string? customerName = null;
            long paid;
            string method = paymentMethods[s % paymentMethods.Length];

            // ~every 5th: partial/credit needing customer; some earlier "prior" AR-ish sales
            if (s % 5 == 0 || s < 12)
            {
                customerId = customerIds[s % customerIds.Count];
                customerName = null;
                paid = s % 5 == 0 ? net / 2 : (s < 12 && s % 3 == 0 ? 0 : net);
            }
            else
            {
                paid = net + (method == PaymentMethods.Cash && s % 11 == 0 ? 500 : 0);
            }

            var dayOffset = s % 14;
            var cashierId = s % 3 == 0 ? cashier.Id : (s % 3 == 1 ? cashier2.Id : admin.Id);

            try
            {
                sales.CompleteSale(new SaleCheckoutRequest
                {
                    CustomerId = customerId,
                    CustomerName = customerName,
                    DiscountMinor = discount,
                    DiscountReason = discount > 0 ? "عرض تجريبي داخلي DEMO" : null,
                    PaidAmountMinor = paid,
                    PaymentMethod = method,
                    CashierUserId = cashierId,
                    ClientRequestId = clientId,
                    SaleDateUtcOverride = DateTime.UtcNow.Date.AddDays(-dayOffset).AddHours(10 + (s % 8)),
                    Items =
                    [
                        new SaleCheckoutItemRequest
                        {
                            MedicineId = medIds[medIx],
                            Quantity = qty,
                            UnitPriceMinor = unitPrice
                        }
                    ]
                });
                report.SalesInserted++;
            }
            catch (Exception ex)
            {
                // Stock edge cases: try alternate medicine once
                var alt = (medIx + 7) % medIds.Count;
                try
                {
                    var altMed = medicines.FindByBarcode($"DEMO-MED-{(alt + 1):00}")!;
                    var altPrice = Math.Max(100, altMed.SalePriceMinor);
                    var altNet = altPrice;
                    sales.CompleteSale(new SaleCheckoutRequest
                    {
                        CustomerId = customerId,
                        DiscountMinor = 0,
                        PaidAmountMinor = customerId is null ? altNet : altNet / 2,
                        PaymentMethod = method,
                        CashierUserId = cashierId,
                        ClientRequestId = clientId,
                        SaleDateUtcOverride = DateTime.UtcNow.Date.AddDays(-dayOffset).AddHours(11),
                        Items =
                        [
                            new SaleCheckoutItemRequest
                            {
                                MedicineId = medIds[alt],
                                Quantity = 1,
                                UnitPriceMinor = altPrice
                            }
                        ]
                    });
                    report.SalesInserted++;
                }
                catch
                {
                    System.Diagnostics.Debug.WriteLine($"Demo sale skipped {clientId}: {ex.Message}");
                }
            }
        }

        report.ReturnsInserted += EnsureReturns(factory, sales, admin.Id);
        report.OutboxInserted += EnsureOutboxSamples(factory, 24);
        report.ActivityInserted += EnsureActivitySamples(factory, admin.Id, cashier.Id, 35);
        TryOpenDemoCashbox(factory, admin.Id);

        UpsertSetting(factory, SeedMarkerKey, SeedMarkerValue);
        UpsertSetting(factory, "FirstRunCompleted", "true");
        FillTotals(factory, report);
        return report;
    }

    /// <summary>
    /// Cash purchases cannot drive the drawer negative, so a one-time owner cash deposit (idempotent voucher)
    /// funds the demo drawer. Skipped silently when the accounting module rejects it.
    /// </summary>
    private static void EnsureDemoCapital(SqliteConnectionFactory factory, string adminUserId)
    {
        try
        {
            var cashbox = new CashboxRepository(factory, new SqliteUnitOfWork(factory));
            var category = cashbox.ListCategories(Pharmacy.Core.Accounting.VoucherCategoryKinds.Receipt)
                .Where(c => c.IsActive)
                .OrderBy(c => c.Id == "cat-oi" ? 0 : 1)
                .FirstOrDefault();
            if (category is null)
                return;
            cashbox.PostVoucher(new Pharmacy.Core.Accounting.CashVoucherRequest
            {
                VoucherType = Pharmacy.Core.Accounting.CashVoucherTypes.Receipt,
                AmountMinor = 20_000_000,
                PaymentMethod = PaymentMethods.Cash,
                CategoryId = category.Id,
                PartyName = "صاحب الصيدلية",
                Description = "إيداع نقدي تجريبي لتمويل مشتريات العرض DEMO",
                ActingUserId = adminUserId,
                ClientRequestId = "DEMO-CAPITAL-01"
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Demo capital skipped: " + ex.Message);
        }
    }

    private static void TryOpenDemoCashbox(SqliteConnectionFactory factory, string adminUserId)
    {
        var cashbox = new CashboxRepository(factory, new SqliteUnitOfWork(factory));
        if (cashbox.GetSnapshot().IsOpened)
            return;

        var ledgerCash = cashbox.GetSnapshot().CurrentBalanceMinor;
        var counted = Math.Max(ledgerCash, 0) + 50_000;
        cashbox.ConfirmOpening(new Pharmacy.Core.Accounting.OpeningConfirmRequest
        {
            CountedCashMinor = counted,
            ActingUserId = adminUserId,
            ClientRequestId = "DEMO-CASHBOX-OPEN"
        });
    }

    private static int EnsureCashier(UserRepository users, string username, string fullName, string password, string actingUserId)
    {
        if (users.Authenticate(username, password) is not null)
            return 0;
        if (users.GetAll().Any(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase)))
            return 0;

        users.Create(
            username,
            password,
            fullName,
            UserRoles.Cashier,
            jobDescription: "كاشير تجريبي",
            allowedTabs: AppNavKeys.DefaultsCsvForRole(UserRoles.Cashier),
            actingUserId: actingUserId);
        return 1;
    }

    private static Supplier? FindSupplierByPhone(SupplierRepository suppliers, string phone) =>
        suppliers.GetAll(phone).FirstOrDefault(s =>
            string.Equals(s.Phone, phone, StringComparison.OrdinalIgnoreCase));

    private static Customer? FindCustomerByPhone(CustomerRepository customers, string phone) =>
        customers.Search(phone).FirstOrDefault(c =>
            string.Equals(c.Phone, phone, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] ReturnReasons =
    [
        "رد دواء لعدم الحاجة إليه",
        "طلب الطبيب تغيير العلاج",
        "خطأ في صرف الصنف",
        "عبوة غير مناسبة للمريض"
    ];

    /// <summary>Adds invoice returns and quick returns on demo sales. Idempotent by ClientRequestId; never deletes.</summary>
    private static int EnsureReturns(SqliteConnectionFactory factory, SalesRepository sales, string adminId)
    {
        var inserted = 0;

        var candidates = new List<(string SaleId, string ItemId, int Qty)>();
        using (var conn = factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT s.Id, i.Id, i.Quantity
                FROM Sales s
                JOIN SaleItems i ON i.SaleId = s.Id
                WHERE s.ClientRequestId LIKE 'DEMO-SALE-%'
                  AND s.Status = 'Completed'
                  AND s.CustomerId IS NULL
                  AND s.PaidAmountMinor >= s.NetTotalMinor
                ORDER BY s.ClientRequestId, i.Id;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                candidates.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var n = 0;
        foreach (var (saleId, itemId, qty) in candidates)
        {
            if (!seen.Add(saleId))
                continue;
            if (n >= 8)
                break;
            n++;
            var clientId = $"DEMO-RET-{n:00}";
            if (ReturnExists(factory, "SaleReturns", clientId))
                continue;
            try
            {
                sales.PostSaleReturn(new SaleReturnRequest
                {
                    SaleId = saleId,
                    ActingUserId = adminId,
                    ClientRequestId = clientId,
                    Reason = ReturnReasons[n % ReturnReasons.Length],
                    RefundMethod = PaymentMethods.Cash,
                    Lines = [new SaleReturnQuantityRequest { SaleItemId = itemId, ResellableQuantity = Math.Max(1, qty / 2) }]
                });
                inserted++;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Demo return skipped {clientId}: {ex.Message}");
            }
        }

        var medicineIds = new List<string>();
        using (var conn = factory.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT DISTINCT i.MedicineId
                FROM SaleItems i JOIN Sales s ON s.Id = i.SaleId
                WHERE s.ClientRequestId LIKE 'DEMO-SALE-%' AND s.Status = 'Completed'
                ORDER BY i.MedicineId
                LIMIT 12;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                medicineIds.Add(reader.GetString(0));
        }

        for (var q = 0; q < 3 && q < medicineIds.Count; q++)
        {
            var clientId = $"DEMO-QRET-{q + 1:00}";
            if (ReturnExists(factory, "QuickSaleReturns", clientId))
                continue;
            try
            {
                sales.PostQuickSaleReturn(new QuickSaleReturnRequest
                {
                    ActingUserId = adminId,
                    ClientRequestId = clientId,
                    Reason = "مرتجع سريع تجريبي — " + ReturnReasons[q % ReturnReasons.Length],
                    RefundMethod = PaymentMethods.Cash,
                    Lines = [new QuickSaleReturnMedicineRequest { MedicineId = medicineIds[q * 3 % medicineIds.Count], ResellableQuantity = 1 }]
                });
                inserted++;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Demo quick return skipped {clientId}: {ex.Message}");
            }
        }

        return inserted;
    }

    private static bool ReturnExists(SqliteConnectionFactory factory, string table, string clientRequestId)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT 1 FROM {table} WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool PurchaseExists(SqliteConnectionFactory factory, string clientRequestId)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM Purchases WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool SaleExists(SqliteConnectionFactory factory, string clientRequestId)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM Sales WHERE ClientRequestId = @Id LIMIT 1;";
        cmd.Parameters.AddWithValue("@Id", clientRequestId);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool BatchExists(SqliteConnectionFactory factory, string medicineId, string batchNumber, string expiry)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1 FROM MedicineBatches
            WHERE MedicineId = @M AND BatchNumber = @B AND ExpiryDate = @E
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@M", medicineId);
        cmd.Parameters.AddWithValue("@B", batchNumber);
        cmd.Parameters.AddWithValue("@E", expiry);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool SettingExists(SqliteConnectionFactory factory, string key)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM AppSettings WHERE Key = @K LIMIT 1;";
        cmd.Parameters.AddWithValue("@K", key);
        return cmd.ExecuteScalar() is not null;
    }

    private static void UpsertSetting(SqliteConnectionFactory factory, string key, string value)
    {
        using var conn = factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, IsEncrypted, UpdatedAtUtc)
            VALUES (@K, @V, 0, @Now)
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("@K", key);
        cmd.Parameters.AddWithValue("@V", value);
        cmd.Parameters.AddWithValue("@Now", UtcClock.NowIso());
        cmd.ExecuteNonQuery();
    }

    private static int EnsureOutboxSamples(SqliteConnectionFactory factory, int target)
    {
        var inserted = 0;
        using var conn = factory.OpenConnection();
        for (var i = 1; i <= target; i++)
        {
            var eventId = $"aaaaaaaa-bbbb-4ccc-8ddd-{i:000000000000}";

            using (var check = conn.CreateCommand())
            {
                check.CommandText = "SELECT 1 FROM SyncOutbox WHERE EventId = @E LIMIT 1;";
                check.Parameters.AddWithValue("@E", eventId);
                if (check.ExecuteScalar() is not null)
                    continue;
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO SyncOutbox (
                    EventId, AggregateType, AggregateId, Operation, SchemaVersion,
                    PayloadJson, CreatedAtUtc, Status, RetryCount, SyncedAtUtc
                ) VALUES (
                    @E, 'Medicine', @A, 'Upsert', 1,
                    @P, @T, @S, 0, @Synced
                );
                """;
            var pending = i % 3 != 0;
            cmd.Parameters.AddWithValue("@E", eventId);
            cmd.Parameters.AddWithValue("@A", $"demo-agg-{i:00}");
            cmd.Parameters.AddWithValue("@P", $"{{\"demo\":true,\"n\":{i}}}");
            cmd.Parameters.AddWithValue("@T", DateTime.UtcNow.AddMinutes(-i).ToString("o"));
            cmd.Parameters.AddWithValue("@S", pending ? SyncOutboxStatus.Pending : SyncOutboxStatus.Synced);
            cmd.Parameters.AddWithValue("@Synced", pending ? DBNull.Value : DateTime.UtcNow.AddMinutes(-i / 2.0).ToString("o"));
            cmd.ExecuteNonQuery();
            inserted++;
        }

        return inserted;
    }

    private static int EnsureActivitySamples(SqliteConnectionFactory factory, string adminId, string cashierId, int target)
    {
        var inserted = 0;
        using var conn = factory.OpenConnection();
        for (var i = 1; i <= target; i++)
        {
            var details = $"DEMO-ACT-{i:00}";
            using (var check = conn.CreateCommand())
            {
                check.CommandText = "SELECT 1 FROM UserActivityLogs WHERE Details = @D LIMIT 1;";
                check.Parameters.AddWithValue("@D", details);
                if (check.ExecuteScalar() is not null)
                    continue;
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO UserActivityLogs (UserId, Action, Details, Result, OccurredAtUtc)
                VALUES (@U, @A, @D, @R, @T);
                """;
            cmd.Parameters.AddWithValue("@U", i % 2 == 0 ? cashierId : adminId);
            cmd.Parameters.AddWithValue("@A", i % 4 == 0 ? "تسجيل دخول" : (i % 4 == 1 ? "بيع" : (i % 4 == 2 ? "تعديل مستخدم" : "نسخ احتياطي")));
            cmd.Parameters.AddWithValue("@D", details);
            cmd.Parameters.AddWithValue("@R", "نجاح");
            cmd.Parameters.AddWithValue("@T", DateTime.UtcNow.AddHours(-i).ToString("o"));
            cmd.ExecuteNonQuery();
            inserted++;
        }

        return inserted;
    }

    private static void FillTotals(SqliteConnectionFactory factory, DemoSeedReport report)
    {
        using var conn = factory.OpenConnection();
        void Add(string key, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            report.TotalsAfter[key] = Convert.ToInt32(cmd.ExecuteScalar());
        }

        Add("Users", "SELECT COUNT(*) FROM Users WHERE DeletedAtUtc IS NULL");
        Add("Medicines", "SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL");
        Add("MedicineBatches", "SELECT COUNT(*) FROM MedicineBatches");
        Add("Customers", "SELECT COUNT(*) FROM Customers WHERE DeletedAtUtc IS NULL");
        Add("Suppliers", "SELECT COUNT(*) FROM Suppliers WHERE DeletedAtUtc IS NULL");
        Add("Purchases", "SELECT COUNT(*) FROM Purchases");
        Add("Sales", "SELECT COUNT(*) FROM Sales");
        Add("SaleReturns", "SELECT COUNT(*) FROM SaleReturns");
        Add("QuickSaleReturns", "SELECT COUNT(*) FROM QuickSaleReturns");
        Add("StockMovements", "SELECT COUNT(*) FROM StockMovements");
        Add("SyncOutbox", "SELECT COUNT(*) FROM SyncOutbox");
        Add("UserActivityLogs", "SELECT COUNT(*) FROM UserActivityLogs");
        Add("DemoMedicines", "SELECT COUNT(*) FROM Medicines WHERE Barcode LIKE 'DEMO-MED-%' AND DeletedAtUtc IS NULL");
        Add("DemoSales", "SELECT COUNT(*) FROM Sales WHERE ClientRequestId LIKE 'DEMO-SALE-%'");
    }
}
