using System.Drawing;
using System.Drawing.Printing;
using System.Reflection;
using System.Windows.Forms;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Desktop.Controls;
using Pharmacy.Desktop.Forms;
using Pharmacy.Desktop.Printing;
using Pharmacy.Desktop.Services;

namespace Pharmacy.Desktop.Tests;

public sealed class HumanReadableIdsDesktopTests
{
    [Fact]
    public void EditorSubtitles_AndTables_DisplayShortIds_AndKeepGlCodesSeparate()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            Assert.Equal("E-00001", admin.Code);

            var med = services.Medicines.Save(new Medicine
            {
                ArabicName = "بانادول إكسترا",
                Barcode = "6285000011112",
                SalePriceMinor = 750
            }, admin.Id);
            services.Medicines.AddOrAdjustBatch(med.Id, "PAN-1", "2028-06-01", 15, 350, StockMovementTypes.Adjustment, "افتتاحي", admin.Id);

            var customer = services.Customers.Save(new Customer
            {
                Name = "خالد المنصوري",
                OpeningDebtMinor = 2_000,
                ClientRequestId = "cust-ui-1"
            }, admin.Id);
            var cp = services.Sales.CollectOutstandingDebt(customer.Id, 500, PaymentMethods.Cash, admin.Id, "دفعة", "cp-ui-1");

            var supplier = services.Suppliers.Save(new Supplier { Name = "مؤسسة الأمل الدوائية" }, admin.Id);
            services.Purchases.CreatePurchase(new PurchaseCreateRequest
            {
                SupplierId = supplier.Id,
                RecordedByUserId = admin.Id,
                PaidAmountMinor = 400,
                PaymentMethod = PaymentMethods.Cash,
                Items = [new PurchaseCreateItemRequest { MedicineId = med.Id, BatchNumber = "PAN-2", ExpiryDate = "2028-12-01", Quantity = 4, UnitCostMinor = 300 }]
            });
            var sp = services.Purchases.GetPaymentsForSupplier(supplier.Id).Single();

            var bank = services.FinancialAccounts.Create(new FinancialAccountCreateRequest
            {
                NameAr = "بنك التضامن",
                Kind = FinancialAccountKinds.Bank,
                ClientRequestId = "fa-ui-1",
                ActingUserId = admin.Id
            });

            // Editor read-only subtitles show the permanent short ID.
            using var medEditor = new MedicineEditorForm(services, med);
            Assert.Contains("M-00001", medEditor.SubtitleForTests);

            using var custEditor = new CustomerEditorForm(services, customer);
            Assert.Contains("C-00001", custEditor.SubtitleForTests);

            using var supEditor = new SupplierEditorForm(services, supplier);
            Assert.Contains("S-00001", supEditor.SubtitleForTests);

            using var userEditor = new UserEditorForm(services, admin);
            Assert.Contains("E-00001", userEditor.SubtitleForTests);

            using var faEditor = FinancialAccountEditorForm.ForEdit(
                bank,
                services.FinancialAccounts.List(admin),
                services.CurrentSettings.CurrencySymbol,
                admin.Id,
                req => services.FinancialAccounts.Update(req));
            Assert.Contains("A-00005", faEditor.CodeSubtitleText);

            // Customer & Supplier account payment grids display CP-00001 and SP-00001.
            using var custAcc = new CustomerAccountForm(services, customer.Id);
            var custPayGrid = GetField<DataGridView>(custAcc, "_gridPayments");
            Assert.True(custPayGrid.Columns.Contains("PaymentNumber"));
            Assert.Equal(cp.PaymentNumber, custPayGrid.Rows[0].Cells["PaymentNumber"].Value?.ToString());

            using var supAcc = new SupplierAccountForm(services, supplier.Id);
            var supPayGrid = GetField<DataGridView>(supAcc, "_gridPayments");
            Assert.True(supPayGrid.Columns.Contains("PaymentNumber"));
            Assert.Equal(sp.PaymentNumber, supPayGrid.Rows[0].Cells["PaymentNumber"].Value?.ToString());

            // FinancialAccountsPanel shows both short code (A-00001) and GL code (1110) separately.
            using var faPanel = new FinancialAccountsPanel(services);
            faPanel.RefreshData();
            var faGrid = GetField<DataGridView>(faPanel, "_accountsGrid");
            Assert.True(faGrid.Columns.Contains("رمز_الحساب"));
            Assert.True(faGrid.Columns.Contains("رمز_الدفتر"));
            var cashRow = faGrid.Rows.Cast<DataGridViewRow>()
                .First(r => r.Cells["رمز_الدفتر"].Value?.ToString() == "1110");
            Assert.Equal("A-00001", cashRow.Cells["رمز_الحساب"].Value?.ToString());

            // UsersControl shows E-00001 and filters by employee short code (including Arabic-Indic digits).
            using var usersControl = new UsersControl(services);
            usersControl.RefreshData();
            var usersGrid = GetField<DataGridView>(usersControl, "_gridUsers");
            Assert.True(usersGrid.Columns.Contains("Code"));
            usersControl.SearchForTests("e-١");
            Assert.Single(usersGrid.Rows);
            Assert.Equal("E-00001", usersGrid.Rows[0].Cells["Code"].Value?.ToString());
        });
    }

    [Fact]
    public void Pos_Inventory_AndCountScreens_SupportHumanIdSearch_AndArabicIndicDigits()
    {
        Run(services =>
        {
            var admin = services.CurrentUser!;
            var med1 = services.Medicines.Save(new Medicine { ArabicName = "لوراتادين", SalePriceMinor = 500 }, admin.Id);
            var med2 = services.Medicines.Save(new Medicine { ArabicName = "أزيثرومايسين", SalePriceMinor = 1500 }, admin.Id);
            services.Medicines.AddOrAdjustBatch(med1.Id, "L-1", "2028-07-01", 10, 200, StockMovementTypes.Adjustment, null, admin.Id);
            services.Medicines.AddOrAdjustBatch(med2.Id, "AZ-1", "2028-07-01", 10, 700, StockMovementTypes.Adjustment, null, admin.Id);

            // InventoryControl displays Code column and filters by Arabic-Indic shorthand M-٢ -> M-00002.
            using var inv = new InventoryControl(services);
            inv.RefreshData();
            var invGrid = GetField<DataGridView>(inv, "_gridMedicines");
            var invSearch = GetField<Control>(inv, "_txtSearch");
            Assert.True(invGrid.Columns.Contains("Code"));
            invSearch.Text = "m-٢";
            Assert.Single(invGrid.Rows);
            Assert.Equal("M-00002", invGrid.Rows[0].Cells["Code"].Value?.ToString());

            // POS catalog displays Code column and resolves M-٠٠٠٠١ on quick entry!
            using var pos = new PosControl(services);
            pos.RefreshData();
            var posCatalog = GetField<DataGridView>(pos, "_gridCatalog");
            var posCart = GetField<DataGridView>(pos, "_gridCart");
            var posQuick = GetField<Control>(pos, "_txtQuick");
            Assert.True(posCatalog.Columns.Contains("Code"));

            posQuick.Text = "M-٠٠٠٠١";
            InvokeMethod(pos, "HandleQuickEnter");
            var cart = GetField<System.Collections.ICollection>(pos, "_cart");
            Assert.Single(cart);

            // InventoryCountControl shows IC-00001 session number and Code column in lines.
            var session = services.InventoryCounts.Start(new InventoryCountStartRequest
            {
                Name = "جرد المساء",
                CreatedByUserId = admin.Id
            });
            Assert.Equal("IC-00001", session.SessionNumber);
            using var icControl = new InventoryCountControl(services);
            icControl.RefreshData();
            var sessionsGrid = GetField<DataGridView>(icControl, "_gridSessions");
            var linesGrid = GetField<DataGridView>(icControl, "_gridLines");
            Assert.Contains("IC-00001", sessionsGrid.Rows[0].Cells["Name"].Value?.ToString() ?? "");
            Assert.True(linesGrid.Columns.Contains("Code"));
        });
    }

    [Fact]
    public void Receipts_Thermal80mmAndA5_IncludeShortIds_WithoutReplacingExistingDocumentNumbers()
    {
        // 1. Sale receipt payment lines + Thermal 80mm & A5 rendering
        var sale = new Sale
        {
            InvoiceNumber = "INV-2026-000042",
            SaleDateUtc = "2026-12-25T12:00:00Z",
            CustomerName = "سالم العولقي",
            CustomerCode = "C-00007",
            CashierFullName = "أحمد الصيدلي",
            CashierCode = "E-00002",
            SubtotalMinor = 1500,
            NetTotalMinor = 1500,
            PaidAmountMinor = 1500,
            PaymentMethod = PaymentMethods.BankTransfer,
            PaymentStatus = SalePaymentStatuses.Paid,
            FinancialAccountId = "fin-custom-bank",
            FinancialAccountCode = "A-00005",
            FinancialAccountNameAr = "بنك الكريمي",
            FinancialAccountIsActive = true,
            Items =
            [
                new SaleItem
                {
                    MedicineArabicName = "أموكسيسيلين",
                    MedicineCode = "M-00001",
                    Quantity = 1,
                    UnitPriceMinor = 1500,
                    LineTotalMinor = 1500
                }
            ]
        };

        var paymentLines = SaleReceiptPaymentLines.Lines(sale);
        Assert.Contains(paymentLines, l => l.Label == "الحساب المالي:" && l.Value == "بنك الكريمي");
        Assert.Contains(paymentLines, l => l.Label == "رمز الحساب:" && l.Value == "A-00005");

        // Render both Thermal80mm and A5 PrintDocuments to verify layout drawing succeeds cleanly.
        var createDoc = typeof(ReceiptPrinter).GetMethod("CreateDocument", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var paperFormat in new[] { PrinterFormats.Thermal80mm, PrinterFormats.A5 })
        {
            var settings = new PharmacySettings { PrinterFormat = paperFormat, PharmacyName = "صيدلية آفاق" };
            using var doc = (PrintDocument)createDoc.Invoke(null, [sale, settings])!;
            RenderSinglePage(doc);
        }

        // 2. Sale return & quick return receipts preserve RET-/QRET-/INV- and show C-, E-, A- codes
        var retLines = ReturnReceiptLayout.Lines(new ReturnReceiptDocument
        {
            ReturnNumber = "RET-D01-2026-000001",
            ReturnDateUtc = "2026-12-25T13:00:00Z",
            InvoiceNumber = "INV-2026-000042",
            CustomerName = "سالم العولقي",
            CustomerCode = "C-00007",
            RecordedByName = "أحمد الصيدلي",
            RecordedByCode = "E-00002",
            MerchandiseValueMinor = 1500,
            RefundMinor = 1500,
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = "fin-custom-bank",
            FinancialAccountCode = "A-00005",
            FinancialAccountNameAr = "بنك الكريمي"
        }, thermal: true, "ر.ي");

        Assert.Contains(retLines, l => l.Contains("RET-D01-2026-000001"));
        Assert.Contains(retLines, l => l.Contains("INV-2026-000042"));
        Assert.Contains(retLines, l => l.Contains("سالم العولقي (C-00007)"));
        Assert.Contains(retLines, l => l.Contains("أحمد الصيدلي (E-00002)"));
        Assert.Contains(retLines, l => l == "الحساب المالي: بنك الكريمي");
        Assert.Contains(retLines, l => l == "رمز الحساب: A-00005");

        // 3. Purchase return receipts preserve PRT-/PUR- and show S-, E-, A- codes
        var purRetLines = PurchaseReturnReceiptLayout.Lines(new PurchaseReturnReceiptDocument
        {
            ReturnNumber = "PRT-D01-2026-000003",
            ReturnDateUtc = "2026-12-25T14:00:00Z",
            PurchaseNumber = "PUR-2026-000011",
            SupplierName = "شركة الدواء",
            SupplierCode = "S-00004",
            RecordedByName = "مدير النظام",
            RecordedByCode = "E-00001",
            MerchandiseValueMinor = 2000,
            RefundMinor = 2000,
            RefundMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = "fin-custom-bank",
            FinancialAccountCode = "A-00005",
            FinancialAccountNameAr = "بنك الكريمي"
        }, thermal: false, "ر.ي");

        Assert.Contains(purRetLines, l => l.Contains("PRT-D01-2026-000003"));
        Assert.Contains(purRetLines, l => l.Contains("PUR-2026-000011"));
        Assert.Contains(purRetLines, l => l.Contains("شركة الدواء (S-00004)"));
        Assert.Contains(purRetLines, l => l.Contains("مدير النظام (E-00001)"));
        Assert.Contains(purRetLines, l => l == "الحساب المالي: بنك الكريمي");
        Assert.Contains(purRetLines, l => l == "رمز الحساب: A-00005");

        // 4. Cash voucher receipts preserve RCV-/PAY-/REV- and show E- and A- codes
        var voucherLines = CashVoucherReceiptLayout.Lines(new CashVoucherReceiptDocument
        {
            VoucherNumber = "RCV-D01-2026-000009",
            VoucherType = CashVoucherTypes.Receipt,
            VoucherDateUtc = "2026-12-25T15:00:00Z",
            AmountMinor = 1000,
            PaymentMethod = PaymentMethods.BankTransfer,
            FinancialAccountId = "fin-custom-bank",
            FinancialAccountCode = "A-00005",
            FinancialAccountNameAr = "بنك الكريمي",
            CategoryNameAr = "خدمات",
            Description = "إيراد خدمة",
            ResponsibleName = "مدير النظام",
            ResponsibleCode = "E-00001"
        }, thermal: true, "ر.ي");

        Assert.Contains(voucherLines, l => l.Contains("RCV-D01-2026-000009"));
        Assert.Contains(voucherLines, l => l.Contains("مدير النظام (E-00001)"));
        Assert.Contains(voucherLines, l => l == "الحساب المالي: بنك الكريمي");
        Assert.Contains(voucherLines, l => l == "رمز الحساب: A-00005");
    }

    private static void RenderSinglePage(PrintDocument doc)
    {
        using var bmp = new Bitmap(900, 1200);
        using var g = Graphics.FromImage(bmp);
        var bounds = new Rectangle(0, 0, 800, 1100);
        var args = new PrintPageEventArgs(g, bounds, bounds, new PageSettings());
        var method = typeof(PrintDocument).GetMethod("OnPrintPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(doc, [args]);
    }

    private static T GetField<T>(object target, string fieldName) where T : class =>
        (T)(target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target)
            ?? throw new InvalidOperationException($"Field {fieldName} not found on {target.GetType().Name}."));

    private static void InvokeMethod(object target, string methodName) =>
        (target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Method {methodName} not found on {target.GetType().Name}."))
            .Invoke(target, null);

    private static void InvokeClick(Control control) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, [EventArgs.Empty]);

    private static void Run(Action<AppServices> body)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_human_ids_ui_{Guid.NewGuid():N}.db");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            AppServices? services = null;
            try
            {
                services = new AppServices(dbPath);
                services.CurrentUser = services.Users.Authenticate("admin", "1234");
                body(services);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                services?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException($"Desktop UI test failed: {failure}", failure);
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
            if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal");
            if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm");
        }
        catch
        {
        }
    }
}
