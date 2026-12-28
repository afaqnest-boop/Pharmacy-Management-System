using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Accounting;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Inventory;
using Pharmacy.Core.Purchases;
using Pharmacy.Core.Sales;
using Pharmacy.Core.Sync;
using Pharmacy.Data.Database;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Tests;

public sealed class HumanReadableIdsTests
{
    [Fact]
    public void Formatting_FiveDigitMinimum_NaturalGrowth_AndDeviceQualification()
    {
        Assert.Equal("M-00001", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 1));
        Assert.Equal("M-00001", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 1, "D01"));
        Assert.Equal("M-00001", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 1, "  d01 "));
        Assert.Equal("M-99999", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 99_999));
        Assert.Equal("M-100000", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 100_000));
        Assert.Equal("M-1234567", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 1_234_567));

        Assert.Equal("M-D02-00001", HumanIdRules.Format(HumanIdRules.MedicinePrefix, 1, "D02"));
        Assert.Equal("CP-D02-00015", HumanIdRules.Format(HumanIdRules.CustomerPaymentPrefix, 15, "d02"));
        Assert.Equal("ADJ-D03-100005", HumanIdRules.Format(HumanIdRules.ManualStockAdjustmentPrefix, 100_005, "D03"));

        Assert.Equal("باراسيتامول (M-00001)", HumanIdRules.FormatNameWithCode("باراسيتامول", "M-00001"));
        Assert.Equal("باراسيتامول", HumanIdRules.FormatNameWithCode("باراسيتامول", null));
        Assert.Equal("M-00001", HumanIdRules.FormatNameWithCode("", "M-00001"));
    }

    [Fact]
    public void Normalization_ArabicIndic_EasternArabic_Lowercase_AndShorthandExpansion()
    {
        Assert.True(HumanIdRules.TryCanonicalize("m-1", out var c1) && c1 == "M-00001");
        Assert.True(HumanIdRules.TryCanonicalize("  m-٠٠٠٠١ ", out var c2) && c2 == "M-00001");
        Assert.True(HumanIdRules.TryCanonicalize("cp-١٢", out var c3) && c3 == "CP-00012");
        Assert.True(HumanIdRules.TryCanonicalize("sp-۹", out var c4) && c4 == "SP-00009");
        Assert.True(HumanIdRules.TryCanonicalize("adj-١٠٥", out var c5) && c5 == "ADJ-00105");
        Assert.True(HumanIdRules.TryCanonicalize("m-100000", out var c6) && c6 == "M-100000");
        Assert.True(HumanIdRules.TryCanonicalize("m-d02-٧", out var c7) && c7 == "M-D02-00007");

        Assert.True(HumanIdRules.MatchesCode("M-00001", "M-00001"));
        Assert.True(HumanIdRules.MatchesCode("M-00001", "m-1"));
        Assert.True(HumanIdRules.MatchesCode("M-00001", "M-٠٠٠٠١"));
        Assert.True(HumanIdRules.MatchesCode("M-D02-00007", "m-d02-7"));
        Assert.True(HumanIdRules.MatchesCode("CP-00025", "٠٠٠٢٥"));
        Assert.False(HumanIdRules.MatchesCode("M-00001", "C-00001"));
    }

    [Fact]
    public void Migration34_FromSchema33_DeterministicBackfill_SoftDeleted_ApprovedReconciliations_AndInvariants()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        var finAccounts = new FinancialAccountRepository(fx.Factory, fx.UnitOfWork);
        var transfers = new FinancialTransferRepository(fx.Factory, fx.UnitOfWork);
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);

        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 50_000,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "open-mig34"
        });

        var medActive = fx.SaveMedicine(new Medicine { ArabicName = "أموكسيسيلين", Barcode = "6281000000019", SalePriceMinor = 1200 });
        var medDeleted = fx.SaveMedicine(new Medicine { ArabicName = "دواء محذوف", SalePriceMinor = 800 });
        fx.Medicines.SoftDelete(medDeleted.Id, fx.Admin.Id);

        fx.AdjustBatch(medActive.Id, "B-100", "2028-06-01", 30, 600, StockMovementTypes.Adjustment, "جرد افتتاحي");

        var custActive = fx.SaveCustomer(new Customer { Name = "عميل نشط", Phone = "777111222" });
        var custDeleted = fx.SaveCustomer(new Customer { Name = "عميل محذوف" });
        fx.Customers.SoftDelete(custDeleted.Id, fx.Admin.Id);

        var supActive = fx.SaveSupplier(new Supplier { Name = "مورد الشفاء", Phone = "771222333" });
        var supDeleted = fx.SaveSupplier(new Supplier { Name = "مورد محذوف" });
        fx.Suppliers.SoftDelete(supDeleted.Id, fx.Admin.Id);

        var cashier = fx.Users.Create("cashier1", "1234", "صالح الصيدلي", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        var deactivatedUser = fx.Users.Create("olduser", "1234", "موظف سابق", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        using (var c = fx.Factory.OpenConnection())
            Exec(c, "UPDATE Users SET IsActive = 0, DeletedAtUtc = '2026-12-25T00:00:00Z' WHERE Id = @Id;", deactivatedUser.Id);

        var customBank = finAccounts.Create(new FinancialAccountCreateRequest
        {
            NameAr = "بنك الكريمي التجريبي",
            Kind = FinancialAccountKinds.Bank,
            OpeningBalanceMinor = 20_000,
            ClientRequestId = "fa-mig34",
            ActingUserId = fx.Admin.Id
        });

        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = supActive.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 2_000,
            PaymentMethod = PaymentMethods.Cash,
            ClientRequestId = "pur-mig34",
            Items =
            [
                new PurchaseCreateItemRequest
                {
                    MedicineId = medActive.Id,
                    BatchNumber = "B-200",
                    ExpiryDate = "2028-12-01",
                    Quantity = 10,
                    UnitCostMinor = 500
                }
            ]
        });

        // Partially paid sale so PostSaleReturn (RET-) applies cleanly.
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = custActive.Id,
            PaidAmountMinor = 1_000,
            PaymentMethod = PaymentMethods.Cash,
            ClientRequestId = "sale-mig34",
            Items = [new SaleCheckoutItemRequest { MedicineId = medActive.Id, Quantity = 2, UnitPriceMinor = 1200 }]
        });

        var saleReturn = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            Reason = "تجربة مرتجع",
            ClientRequestId = "sret-mig34",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = fx.Sales.GetById(sale.Id)!.Items[0].Id, ResellableQuantity = 1 }]
        });

        var purReturn = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id,
            ActingUserId = fx.Admin.Id,
            Reason = "مرتجع مورد",
            ClientRequestId = "pret-mig34",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = fx.Purchases.GetById(purchase.Id)!.Items[0].Id, Quantity = 1 }]
        });

        var voucher = cashbox.PostVoucher(new CashVoucherRequest
        {
            VoucherType = CashVoucherTypes.Receipt,
            CategoryId = "cat-svc",
            AmountMinor = 500,
            PaymentMethod = PaymentMethods.Cash,
            Description = "خدمة قياس ضغط",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "rcv-mig34"
        });

        var transfer = transfers.Create(new FinancialTransferRequest
        {
            FromFinancialAccountId = "fin-1110",
            ToFinancialAccountId = customBank.Id,
            AmountMinor = 1_000,
            Notes = "تحويل تجريبي",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "ftr-mig34"
        });

        var session = counts.Start(new InventoryCountStartRequest
        {
            Name = "جرد الرف الأول",
            CreatedByUserId = fx.Admin.Id
        });

        var recPending = cashbox.RecordCount(new CashCountRequest
        {
            CountedMinor = cashbox.GetSnapshot().CurrentBalanceMinor,
            Notes = "عدّ أول",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "rc-1"
        });
        var recApproved = cashbox.RecordCount(new CashCountRequest
        {
            CountedMinor = cashbox.GetSnapshot().CurrentBalanceMinor,
            Notes = "عدّ معتمد",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "rc-2"
        });
        cashbox.Approve(recApproved.Id, fx.Admin.Id);

        // Revert database cleanly to Schema Version 33 (pre-HumanIds) while keeping all operational/accounting data.
        RevertToSchema33(fx);

        string snapshotBefore;
        using (var before = fx.Factory.OpenConnection())
        {
            Assert.Equal(33L, Scalar(before, "SELECT MAX(Version) FROM SchemaMigrations;"));
            foreach (var (table, col, _, _) in DatabaseInitializer.HumanIdTargets)
                Assert.Equal(0L, Scalar(before, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{col}';"));
            Assert.Equal(0L, Scalar(before, "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name = 'AdjustmentNumber';"));
            snapshotBefore = CaptureFinancialAndDocumentSnapshot(before);
        }

        // Run Migration 34 twice to verify determinism & idempotency.
        fx.Initializer.Initialize();
        fx.Initializer.Initialize();

        using var after = fx.Factory.OpenConnection();
        Assert.Equal(40L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM SchemaMigrations WHERE Version = 34 AND Name = 'HumanReadableEntityCodes';"));

        // Financial balances, journal entries, stock quantities, and existing document numbers are untouched.
        Assert.Equal(snapshotBefore, CaptureFinancialAndDocumentSnapshot(after));
        Assert.StartsWith("INV-", sale.InvoiceNumber);
        Assert.StartsWith("PUR-", purchase.InvoiceNumber);
        Assert.StartsWith("RET-", saleReturn.ReturnNumber);
        Assert.StartsWith("PRT-", purReturn.ReturnNumber);
        Assert.StartsWith("RCV-", voucher.VoucherNumber);
        Assert.StartsWith("FTR-", transfer.TransferNumber);
        Assert.Equal(sale.InvoiceNumber, Text(after, "SELECT InvoiceNumber FROM Sales WHERE Id = @Id;", sale.Id));
        Assert.Equal(purchase.InvoiceNumber, Text(after, "SELECT InvoiceNumber FROM Purchases WHERE Id = @Id;", purchase.Id));
        Assert.Equal(saleReturn.ReturnNumber, Text(after, "SELECT ReturnNumber FROM SaleReturns WHERE Id = @Id;", saleReturn.Id));
        Assert.Equal(purReturn.ReturnNumber, Text(after, "SELECT ReturnNumber FROM PurchaseReturns WHERE Id = @Id;", purReturn.Id));

        // Soft-deleted historical rows were backfilled so IDs are never reused.
        Assert.Equal("M-00001", Text(after, "SELECT Code FROM Medicines WHERE Id = @Id;", medActive.Id));
        Assert.Equal("M-00002", Text(after, "SELECT Code FROM Medicines WHERE Id = @Id;", medDeleted.Id));
        Assert.Equal("C-00001", Text(after, "SELECT Code FROM Customers WHERE Id = @Id;", custActive.Id));
        Assert.Equal("C-00002", Text(after, "SELECT Code FROM Customers WHERE Id = @Id;", custDeleted.Id));
        Assert.Equal("S-00001", Text(after, "SELECT Code FROM Suppliers WHERE Id = @Id;", supActive.Id));
        Assert.Equal("S-00002", Text(after, "SELECT Code FROM Suppliers WHERE Id = @Id;", supDeleted.Id));
        Assert.Equal("E-00001", Text(after, "SELECT Code FROM Users WHERE Id = @Id;", fx.Admin.Id));
        Assert.Equal("E-00002", Text(after, "SELECT Code FROM Users WHERE Id = @Id;", cashier.Id));
        Assert.Equal("E-00003", Text(after, "SELECT Code FROM Users WHERE Id = @Id;", deactivatedUser.Id));

        // System financial accounts receive A-00001..A-00004 while GL codes (1110..1140) remain distinct.
        Assert.Equal("A-00001", Text(after, "SELECT Code FROM FinancialAccounts WHERE Id = 'fin-1110';"));
        Assert.Equal("A-00002", Text(after, "SELECT Code FROM FinancialAccounts WHERE Id = 'fin-1120';"));
        Assert.Equal("A-00003", Text(after, "SELECT Code FROM FinancialAccounts WHERE Id = 'fin-1130';"));
        Assert.Equal("A-00004", Text(after, "SELECT Code FROM FinancialAccounts WHERE Id = 'fin-1140';"));
        Assert.Equal("A-00005", Text(after, "SELECT Code FROM FinancialAccounts WHERE Id = @Id;", customBank.Id));
        Assert.Equal("1110", Text(after, "SELECT a.Code FROM Accounts a INNER JOIN FinancialAccounts fa ON fa.AccountId = a.Id WHERE fa.Id = 'fin-1110';"));

        // Payments, inventory count session, approved & pending reconciliations, and manual stock adjustment.
        Assert.Equal("CP-00001", Text(after, "SELECT PaymentNumber FROM SalePayments LIMIT 1;"));
        Assert.Equal("SP-00001", Text(after, "SELECT PaymentNumber FROM PurchasePayments LIMIT 1;"));
        Assert.Equal("IC-00001", Text(after, "SELECT SessionNumber FROM InventoryCountSessions WHERE Id = @Id;", session.Id));
        Assert.Equal("RC-00001", Text(after, "SELECT ReconciliationNumber FROM CashReconciliations WHERE Id = @Id;", recPending.Id));
        Assert.Equal("RC-00002", Text(after, "SELECT ReconciliationNumber FROM CashReconciliations WHERE Id = @Id;", recApproved.Id));

        Assert.Equal(1L, Scalar(after, "SELECT COUNT(*) FROM StockMovements WHERE ReferenceType = 'Manual' AND AdjustmentNumber = 'ADJ-00001';"));
        Assert.Equal(0L, Scalar(after, "SELECT COUNT(*) FROM StockMovements WHERE ReferenceType <> 'Manual' AND AdjustmentNumber IS NOT NULL;"));

        // Approved reconciliation trigger was restored and blocks modifications to approved rows.
        var ex = Assert.Throws<SqliteException>(() =>
            Exec(after, "UPDATE CashReconciliations SET Notes = 'تعديل مرفوض' WHERE Id = @Id;", recApproved.Id));
        Assert.Contains("التسوية المعتمدة", ex.Message);

        // Next medicine skips soft-deleted M-00002 and receives M-00003.
        var medNext = fx.SaveMedicine(new Medicine { ArabicName = "سيتريزين", SalePriceMinor = 500 });
        Assert.Equal("M-00003", medNext.Code);
    }

    [Fact]
    public void Migration34_Triggers_EnforceUniqueness_NonEmpty_Immutability_AndNullFallback()
    {
        using var fx = new TestDatabaseFixture();
        var m1 = fx.SaveMedicine(new Medicine { ArabicName = "دواء أول", SalePriceMinor = 400 });
        Assert.Equal("M-00001", m1.Code);

        using var conn = fx.Factory.OpenConnection();

        // Immutability: cannot change or clear Code once assigned.
        Assert.Throws<SqliteException>(() =>
            Exec(conn, "UPDATE Medicines SET Code = 'M-99999' WHERE Id = @Id;", m1.Id));
        Assert.Throws<SqliteException>(() =>
            Exec(conn, "UPDATE Medicines SET Code = NULL WHERE Id = @Id;", m1.Id));

        // Non-empty: cannot insert empty/whitespace code.
        Assert.Throws<SqliteException>(() =>
            Exec(conn, """
                INSERT INTO Medicines (Id, Code, ArabicName, SalePriceMinor, CreatedAtUtc, UpdatedAtUtc)
                VALUES ('raw-empty', '   ', 'فارغ', 100, '2026-12-25T00:00:00Z', '2026-12-25T00:00:00Z');
                """));

        // Uniqueness: cannot reuse an existing code even after soft-delete.
        fx.Medicines.SoftDelete(m1.Id, fx.Admin.Id);
        Assert.Throws<SqliteException>(() =>
            Exec(conn, """
                INSERT INTO Medicines (Id, Code, ArabicName, SalePriceMinor, CreatedAtUtc, UpdatedAtUtc)
                VALUES ('raw-dup', 'M-00001', 'مكرر', 100, '2026-12-25T00:00:00Z', '2026-12-25T00:00:00Z');
                """));

        // AutoAssign safety net: raw SQL insert with NULL Code automatically gets M-00002.
        Exec(conn, """
            INSERT INTO Medicines (Id, Code, ArabicName, SalePriceMinor, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('raw-null', NULL, 'تلقائي', 100, '2026-12-25T00:00:00Z', '2026-12-25T00:00:00Z');
            """);
        Assert.Equal("M-00002", Text(conn, "SELECT Code FROM Medicines WHERE Id = 'raw-null';"));
    }

    [Fact]
    public void Migration34_FailureRollsBackAtomically_AndRetrySucceeds()
    {
        using var fx = new TestDatabaseFixture();
        fx.SaveMedicine(new Medicine { ArabicName = "اختبار تراجع", SalePriceMinor = 500 });
        RevertToSchema33(fx);

        using (var conn = fx.Factory.OpenConnection())
        {
            Exec(conn, """
                CREATE TRIGGER TR_Test_Block34 BEFORE INSERT ON SchemaMigrations
                WHEN NEW.Version = 34 BEGIN SELECT RAISE(ABORT, 'forced-34-failure'); END;
                """);
        }

        Assert.ThrowsAny<Exception>(() => fx.Initializer.Initialize());

        using (var conn = fx.Factory.OpenConnection())
        {
            Assert.Equal(33L, Scalar(conn, "SELECT MAX(Version) FROM SchemaMigrations;"));
            Exec(conn, "DROP TRIGGER TR_Test_Block34;");
        }

        fx.Initializer.Initialize();
        using var after = fx.Factory.OpenConnection();
        Assert.Equal(40L, Scalar(after, "SELECT MAX(Version) FROM SchemaMigrations;"));
        Assert.Equal("M-00001", Text(after, "SELECT Code FROM Medicines LIMIT 1;"));
    }

    [Fact]
    public async Task Concurrency_ParallelCreation_ProducesUniqueCodesWithoutCollisions()
    {
        using var fx = new TestDatabaseFixture();
        const int workers = 12;

        var medTasks = Enumerable.Range(1, workers).Select(i => Task.Run(() =>
            fx.SaveMedicine(new Medicine { ArabicName = $"دواء متزامن {i}", SalePriceMinor = 500 + i }))).ToArray();
        var custTasks = Enumerable.Range(1, workers).Select(i => Task.Run(() =>
            fx.SaveCustomer(new Customer { Name = $"عميل متزامن {i}" }))).ToArray();
        var supTasks = Enumerable.Range(1, workers).Select(i => Task.Run(() =>
            fx.SaveSupplier(new Supplier { Name = $"مورد متزامن {i}" }))).ToArray();

        var meds = await Task.WhenAll(medTasks);
        var custs = await Task.WhenAll(custTasks);
        var sups = await Task.WhenAll(supTasks);

        Assert.Equal(workers, meds.Select(m => m.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(workers, custs.Select(c => c.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(workers, sups.Select(s => s.Code).Distinct(StringComparer.Ordinal).Count());

        var adjTasks = meds.Select((m, i) => Task.Run(() =>
            fx.AdjustBatch(m.Id, $"B-{i}", "2028-05-01", 5, 200, StockMovementTypes.Adjustment, "تعديل متزامن"))).ToArray();
        await Task.WhenAll(adjTasks);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(workers, Scalar(conn, "SELECT COUNT(DISTINCT AdjustmentNumber) FROM StockMovements WHERE ReferenceType = 'Manual';"));
    }

    [Fact]
    public void Idempotency_RetriedClientRequestId_RetainsOriginalCode_WithoutConsumingSequence()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        var finAccounts = new FinancialAccountRepository(fx.Factory, fx.UnitOfWork);

        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 10_000,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "open-idem"
        });

        // 1. Customer registration idempotency
        var c1 = fx.Customers.Save(new Customer { Name = "عميل مكرر الطلب", OpeningDebtMinor = 2_000, ClientRequestId = "cust-req-1" }, fx.Admin.Id);
        var c2 = fx.Customers.Save(new Customer { Name = "عميل مكرر الطلب", OpeningDebtMinor = 2_000, ClientRequestId = "cust-req-1" }, fx.Admin.Id);
        Assert.Equal("C-00001", c1.Code);
        Assert.Equal(c1.Code, c2.Code);

        // 2. Financial account creation idempotency
        var faReq = new FinancialAccountCreateRequest
        {
            NameAr = "محفظة إلكترونية",
            Kind = FinancialAccountKinds.Wallet,
            ClientRequestId = "fa-req-1",
            ActingUserId = fx.Admin.Id
        };
        var fa1 = finAccounts.Create(faReq);
        var fa2 = finAccounts.Create(faReq);
        Assert.Equal("A-00005", fa1.Code);
        Assert.Equal(fa1.Code, fa2.Code);

        // 3. Sale payment & customer debt payment idempotency
        var med = fx.SaveMedicine(new Medicine { ArabicName = "أيبوبروفين", SalePriceMinor = 1000 });
        fx.AdjustBatch(med.Id, "B1", "2028-01-01", 20, 400, StockMovementTypes.Adjustment);

        var saleReq = new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = c1.Id,
            PaidAmountMinor = 400,
            PaymentMethod = PaymentMethods.Cash,
            ClientRequestId = "sale-idem-1",
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 1, UnitPriceMinor = 1000 }]
        };
        var s1 = fx.Sales.CompleteSale(saleReq);
        var s2 = fx.Sales.CompleteSale(saleReq);
        Assert.Equal(s1.Id, s2.Id);

        var cpReq = new CustomerPaymentRequest
        {
            CustomerId = c1.Id,
            AmountMinor = 300,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = "cp-idem-1",
            Allocations = [new CustomerPaymentAllocationRequest { SaleId = s1.Id, AmountMinor = 300 }]
        };
        var cp1 = fx.Sales.RecordCustomerPayment(cpReq);
        var cp2 = fx.Sales.RecordCustomerPayment(cpReq);
        Assert.Equal("CP-00002", cp1.PaymentNumber);
        Assert.Equal(cp1.PaymentNumber, cp2.PaymentNumber);

        var col1 = fx.Sales.CollectOutstandingDebt(c1.Id, 500, PaymentMethods.Cash, fx.Admin.Id, "تحصيل", "collect-idem-1");
        var col2 = fx.Sales.CollectOutstandingDebt(c1.Id, 500, PaymentMethods.Cash, fx.Admin.Id, "تحصيل", "collect-idem-1");
        Assert.Equal("CP-00003", col1.PaymentNumber);
        Assert.Equal(col1.PaymentNumber, col2.PaymentNumber);

        // 4. Purchase & supplier payment idempotency
        var sup = fx.SaveSupplier(new Supplier { Name = "مورد الإعادة" });
        var purReq = new PurchaseCreateRequest
        {
            SupplierId = sup.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 500,
            PaymentMethod = PaymentMethods.Cash,
            ClientRequestId = "pur-idem-1",
            Items = [new PurchaseCreateItemRequest { MedicineId = med.Id, BatchNumber = "B2", ExpiryDate = "2028-09-01", Quantity = 5, UnitCostMinor = 400 }]
        };
        var p1 = fx.Purchases.CreatePurchase(purReq);
        var p2 = fx.Purchases.CreatePurchase(purReq);
        Assert.Equal(p1.Id, p2.Id);

        var spReq = new SupplierPaymentRequest
        {
            SupplierId = sup.Id,
            AmountMinor = 400,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = "sp-idem-1",
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = p1.Id, AmountMinor = 400 }]
        };
        var sp1 = fx.Purchases.RecordSupplierPayment(spReq);
        var sp2 = fx.Purchases.RecordSupplierPayment(spReq);
        Assert.Equal("SP-00002", sp1.PaymentNumber);
        Assert.Equal(sp1.PaymentNumber, sp2.PaymentNumber);

        // 5. Cash reconciliation idempotency
        var rcReq = new CashCountRequest
        {
            CountedMinor = cashbox.GetSnapshot().CurrentBalanceMinor,
            Notes = "إعادة نفس الطلب",
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "rc-idem-1"
        };
        var rc1 = cashbox.RecordCount(rcReq);
        var rc2 = cashbox.RecordCount(rcReq);
        Assert.Equal("RC-00001", rc1.ReconciliationNumber);
        Assert.Equal(rc1.ReconciliationNumber, rc2.ReconciliationNumber);

        using var conn = fx.Factory.OpenConnection();
        Assert.Equal(1L, Scalar(conn, "SELECT CurrentValue FROM LocalSequences WHERE Name = 'EntityCode_C';"));
        Assert.Equal(5L, Scalar(conn, "SELECT CurrentValue FROM LocalSequences WHERE Name = 'EntityCode_A';"));
        Assert.Equal(3L, Scalar(conn, "SELECT CurrentValue FROM LocalSequences WHERE Name = 'EntityCode_CP';"));
        Assert.Equal(2L, Scalar(conn, "SELECT CurrentValue FROM LocalSequences WHERE Name = 'EntityCode_SP';"));
        Assert.Equal(1L, Scalar(conn, "SELECT CurrentValue FROM LocalSequences WHERE Name = 'EntityCode_RC';"));
    }

    [Fact]
    public void SecondaryDevice_AndMultiDeviceSync_NoCollision_PreservesExistingCodes_AndHandlesLegacyEvents()
    {
        using var primary = new TestDatabaseFixture();
        using var secondary = new TestDatabaseFixture();

        using (var secConn = secondary.Factory.OpenConnection())
            Exec(secConn, "UPDATE SyncState SET DeviceId = 'dev-02', DeviceCode = 'D02' WHERE Id = 1;");

        var primaryMed = primary.SaveMedicine(new Medicine { ArabicName = "أسبرين رئيسي", SalePriceMinor = 300 });
        var secondaryMed = secondary.SaveMedicine(new Medicine { ArabicName = "أسبرين فرعي", SalePriceMinor = 350 });
        var secondaryCust = secondary.SaveCustomer(new Customer { Name = "عميل الجهاز الثاني" });
        var secondarySup = secondary.SaveSupplier(new Supplier { Name = "مورد الجهاز الثاني" });

        Assert.Equal("M-00001", primaryMed.Code);
        Assert.Equal("M-D02-00001", secondaryMed.Code);
        Assert.Equal("C-D02-00001", secondaryCust.Code);
        Assert.Equal("S-D02-00001", secondarySup.Code);

        // Pull secondary's offline events into primary: no collision with M-00001!
        var eventsFromSecondary = ReadOutboxAsPullEvents(secondary);
        primary.SyncRepo.ApplyPulledEvents(eventsFromSecondary, null);

        var pulledMed = primary.Medicines.GetById(secondaryMed.Id)!;
        Assert.Equal("M-D02-00001", pulledMed.Code);

        // Subsequent update event with empty Code preserves existing local Code (never overwrites or clears).
        var updatedPayload = new Medicine
        {
            Id = secondaryMed.Id,
            Code = "",
            ArabicName = "أسبرين فرعي محدّث",
            SalePriceMinor = 400,
            RowVersion = pulledMed.RowVersion + 1,
            CreatedAtUtc = pulledMed.CreatedAtUtc,
            UpdatedAtUtc = "2099-01-01T00:00:00Z"
        };
        primary.SyncRepo.ApplyPulledEvents(
        [
            new SyncPullEvent
            {
                EventId = Guid.NewGuid().ToString("D"),
                AggregateType = SyncAggregateTypes.Medicine,
                AggregateId = secondaryMed.Id,
                Operation = SyncOperations.Upsert,
                UpdatedAtUtc = updatedPayload.UpdatedAtUtc,
                PayloadJson = JsonSerializer.Serialize(updatedPayload)
            }
        ], null);
        Assert.Equal("M-D02-00001", primary.Medicines.GetById(secondaryMed.Id)!.Code);
        Assert.Equal("أسبرين فرعي محدّث", primary.Medicines.GetById(secondaryMed.Id)!.ArabicName);

        // Legacy sync event for a brand-new medicine that has no Code field allocates a valid local code.
        var legacyId = Guid.NewGuid().ToString("D");
        primary.SyncRepo.ApplyPulledEvents(
        [
            new SyncPullEvent
            {
                EventId = Guid.NewGuid().ToString("D"),
                AggregateType = SyncAggregateTypes.Medicine,
                AggregateId = legacyId,
                Operation = SyncOperations.Upsert,
                UpdatedAtUtc = "2026-12-25T10:00:00Z",
                PayloadJson = $"{{\"Id\":\"{legacyId}\",\"ArabicName\":\"دواء قديم المزامنة\",\"SalePriceMinor\":250,\"RowVersion\":1,\"CreatedAtUtc\":\"2026-12-25T10:00:00Z\",\"UpdatedAtUtc\":\"2026-12-25T10:00:00Z\"}}"
            }
        ], null);
        var legacyMed = primary.Medicines.GetById(legacyId)!;
        Assert.Equal("M-00002", legacyMed.Code);
    }

    [Fact]
    public void SearchAndExactLookup_SupportShortCodes_Shorthand_ArabicIndicDigits_AndReturnNumbers()
    {
        using var fx = new TestDatabaseFixture();
        var med = fx.SaveMedicine(new Medicine
        {
            ArabicName = "أوميبرازول 20 ملغ",
            ScientificName = "Omeprazole",
            Barcode = "6291100123456",
            SalePriceMinor = 900
        });
        fx.AdjustBatch(med.Id, "OMP-1", "2028-04-01", 25, 450, StockMovementTypes.Adjustment);

        // POS exact lookup by short code, shorthand, Arabic-Indic digits, and manufacturer barcode (kept separate!).
        Assert.Equal(med.Id, fx.Medicines.FindByCodeOrBarcode("M-00001")?.Id);
        Assert.Equal(med.Id, fx.Medicines.FindByCodeOrBarcode("m-1")?.Id);
        Assert.Equal(med.Id, fx.Medicines.FindByCodeOrBarcode("M-٠٠٠٠١")?.Id);
        Assert.Equal(med.Id, fx.Medicines.FindByCodeOrBarcode("6291100123456")?.Id);

        // Medicine search.
        Assert.Single(fx.Medicines.Search("M-00001"));
        Assert.Single(fx.Medicines.Search("m-١"));

        // Customer & Supplier search by ID (even without knowing the name).
        var cust = fx.SaveCustomer(new Customer { Name = "فاطمة الزهراء" });
        var sup = fx.SaveSupplier(new Supplier { Name = "شركة الدواء العربية" });
        Assert.Single(fx.Customers.Search("C-00001"));
        Assert.Single(fx.Customers.Search("c-١"));
        Assert.Single(fx.Suppliers.GetAll("S-00001"));
        Assert.Single(fx.Suppliers.GetAll("s-١"));

        // Sales history search by CustomerCode, CashierCode, and SaleReturn RET-, plus QuickReturn medicine search.
        var sale = fx.Sales.CompleteSale(new SaleCheckoutRequest
        {
            CashierUserId = fx.Admin.Id,
            CustomerId = cust.Id,
            PaidAmountMinor = 900,
            PaymentMethod = PaymentMethods.Cash,
            Items = [new SaleCheckoutItemRequest { MedicineId = med.Id, Quantity = 2, UnitPriceMinor = 900 }]
        });
        Assert.Single(fx.Sales.SearchQuickReturnMedicines("M-٠٠٠٠١"));
        var sret = fx.Sales.PostSaleReturn(new SaleReturnRequest
        {
            SaleId = sale.Id,
            ActingUserId = fx.Admin.Id,
            Reason = "فحص بحث",
            ClientRequestId = "sret-search",
            Lines = [new SaleReturnQuantityRequest { SaleItemId = fx.Sales.GetById(sale.Id)!.Items[0].Id, ResellableQuantity = 1 }]
        });

        var from = DateTime.Today.AddDays(-7);
        var to = DateTime.Today.AddDays(1);
        Assert.Contains(fx.Sales.Search(new SaleHistoryQuery { LocalFrom = from, LocalTo = to, Text = "C-00001" }), s => s.Id == sale.Id);
        Assert.Contains(fx.Sales.Search(new SaleHistoryQuery { LocalFrom = from, LocalTo = to, Text = "c-١" }), s => s.Id == sale.Id);
        Assert.Contains(fx.Sales.Search(new SaleHistoryQuery { LocalFrom = from, LocalTo = to, Text = "E-00001" }), s => s.Id == sale.Id);
        Assert.Contains(fx.Sales.Search(new SaleHistoryQuery { LocalFrom = from, LocalTo = to, Text = sret.ReturnNumber }), s => s.Id == sale.Id);

        // Purchase history search by SupplierCode and PurchaseReturn PRT-.
        var purchase = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = sup.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 1000,
            PaymentMethod = PaymentMethods.Cash,
            Items = [new PurchaseCreateItemRequest { MedicineId = med.Id, BatchNumber = "OMP-2", ExpiryDate = "2028-11-01", Quantity = 5, UnitCostMinor = 400 }]
        });
        var pret = fx.Purchases.PostPurchaseReturn(new PurchaseReturnRequest
        {
            PurchaseId = purchase.Id,
            ActingUserId = fx.Admin.Id,
            Reason = "فحص بحث مشتريات",
            ClientRequestId = "pret-search",
            Lines = [new PurchaseReturnQuantityRequest { PurchaseItemId = fx.Purchases.GetById(purchase.Id)!.Items[0].Id, Quantity = 1 }]
        });

        Assert.Contains(fx.Purchases.GetRecent(20, "S-00001"), p => p.Id == purchase.Id);
        Assert.Contains(fx.Purchases.GetRecent(20, "s-١"), p => p.Id == purchase.Id);
        Assert.Contains(fx.Purchases.GetRecent(20, pret.ReturnNumber), p => p.Id == purchase.Id);
    }

    [Fact]
    public void ActivityLogs_UseHumanReadableIds_InsteadOfRawUuids()
    {
        using var fx = new TestDatabaseFixture();
        var cashbox = new CashboxRepository(fx.Factory, fx.UnitOfWork);
        var counts = new InventoryCountRepository(fx.Factory, fx.UnitOfWork);
        var activity = new UserActivityRepository(fx.Factory);

        cashbox.ConfirmOpening(new OpeningConfirmRequest
        {
            CountedCashMinor = 10_000,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "open-logs"
        });

        var emp = fx.Users.Create("emp_log", "1234", "موظف السجل", UserRoles.Cashier, actingUserId: fx.Admin.Id);
        var med = fx.SaveMedicine(new Medicine { ArabicName = "فيتامين سي", SalePriceMinor = 600 });
        fx.AdjustBatch(med.Id, "VC-1", "2028-08-01", 10, 300, StockMovementTypes.Adjustment, "جرد");

        var cust = fx.SaveCustomer(new Customer { Name = "عميل السجل", OpeningDebtMinor = 1000 });
        var cp = fx.Sales.CollectOutstandingDebt(cust.Id, 400, PaymentMethods.Cash, fx.Admin.Id, "تحصيل", "cp-log-1");

        var sup = fx.SaveSupplier(new Supplier { Name = "مورد السجل" });
        var pur = fx.Purchases.CreatePurchase(new PurchaseCreateRequest
        {
            SupplierId = sup.Id,
            RecordedByUserId = fx.Admin.Id,
            PaidAmountMinor = 0,
            PaymentMethod = PaymentMethods.Cash,
            Items = [new PurchaseCreateItemRequest { MedicineId = med.Id, BatchNumber = "VC-2", ExpiryDate = "2028-10-01", Quantity = 4, UnitCostMinor = 250 }]
        });
        var sp = fx.Purchases.RecordSupplierPayment(new SupplierPaymentRequest
        {
            SupplierId = sup.Id,
            AmountMinor = 300,
            PaymentMethod = PaymentMethods.Cash,
            RecordedByUserId = fx.Admin.Id,
            ClientRequestId = "sp-log-1",
            Allocations = [new SupplierPaymentAllocationRequest { PurchaseId = pur.Id, AmountMinor = 300 }]
        });

        var ic = counts.Start(new InventoryCountStartRequest
        {
            Name = "جرد السجل",
            CreatedByUserId = fx.Admin.Id
        });
        var rc = cashbox.RecordCount(new CashCountRequest
        {
            CountedMinor = cashbox.GetSnapshot().CurrentBalanceMinor,
            ActingUserId = fx.Admin.Id,
            ClientRequestId = "rc-log"
        });

        var logs = activity.GetRecentForUser(fx.Admin.Id, limit: 100);
        var combinedDetails = string.Join("\n", logs.Select(l => l.Details ?? ""));

        Assert.Contains(emp.Code, combinedDetails);
        Assert.Contains(med.Code, combinedDetails);
        Assert.Contains("ADJ-00001", combinedDetails);
        Assert.Contains(cp.PaymentNumber, combinedDetails);
        Assert.Contains(sp.PaymentNumber, combinedDetails);
        Assert.Contains(ic.SessionNumber, combinedDetails);
        Assert.Contains(rc.ReconciliationNumber, combinedDetails);

        var uuidRegex = new Regex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b");
        Assert.DoesNotMatch(uuidRegex, combinedDetails);
    }

    private static List<SyncPullEvent> ReadOutboxAsPullEvents(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT EventId, AggregateType, AggregateId, Operation, PayloadJson, CreatedAtUtc
            FROM SyncOutbox
            ORDER BY SeqNo ASC;
            """;
        var list = new List<SyncPullEvent>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new SyncPullEvent
            {
                EventId = reader.GetString(0),
                AggregateType = reader.GetString(1),
                AggregateId = reader.GetString(2),
                Operation = reader.GetString(3),
                PayloadJson = reader.GetString(4),
                UpdatedAtUtc = reader.GetString(5)
            });
        }
        return list;
    }

    private static void RevertToSchema33(TestDatabaseFixture fx)
    {
        using var conn = fx.Factory.OpenConnection();
        // The search index of version 37 refers to the columns that are dropped here.
        Exec(conn, Text(conn, "SELECT group_concat('DROP TRIGGER ' || name, ';') FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'TR_Search%';"));
        Exec(conn, "DROP TABLE SearchIndex; DROP TABLE SearchDocuments;");
        foreach (var (table, col, _, _) in DatabaseInitializer.HumanIdTargets)
        {
            Exec(conn, $"DROP TRIGGER IF EXISTS TR_{table}_{col}_NonEmpty;");
            Exec(conn, $"DROP TRIGGER IF EXISTS TR_{table}_{col}_AutoAssign;");
            Exec(conn, $"DROP TRIGGER IF EXISTS TR_{table}_{col}_Immutable;");
            Exec(conn, $"DROP INDEX IF EXISTS UX_{table}_{col};");
            if (Scalar(conn, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{col}';") == 1)
                Exec(conn, $"ALTER TABLE {table} DROP COLUMN {col};");
        }

        Exec(conn, "DROP TRIGGER IF EXISTS TR_StockMovements_AdjustmentNumber_NonEmpty;");
        Exec(conn, "DROP TRIGGER IF EXISTS TR_StockMovements_AdjustmentNumber_AutoAssign;");
        Exec(conn, "DROP TRIGGER IF EXISTS TR_StockMovements_AdjustmentNumber_Immutable;");
        Exec(conn, "DROP INDEX IF EXISTS UX_StockMovements_AdjustmentNumber;");
        if (Scalar(conn, "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name = 'AdjustmentNumber';") == 1)
            Exec(conn, "ALTER TABLE StockMovements DROP COLUMN AdjustmentNumber;");

        Exec(conn, "DELETE FROM LocalSequences WHERE Name LIKE 'EntityCode_%';");
        Exec(conn, "DELETE FROM SchemaMigrations WHERE Version >= 34;");
    }

    private static string CaptureFinancialAndDocumentSnapshot(SqliteConnection conn) =>
        string.Join("|",
            Scalar(conn, "SELECT COALESCE(SUM(DebitMinor), 0) FROM JournalLines;"),
            Scalar(conn, "SELECT COALESCE(SUM(CreditMinor), 0) FROM JournalLines;"),
            Scalar(conn, "SELECT COUNT(*) FROM JournalEntries;"),
            Scalar(conn, "SELECT COALESCE(SUM(BalanceMinor), 0) FROM Customers;"),
            Scalar(conn, "SELECT COALESCE(SUM(BalanceMinor), 0) FROM Suppliers;"),
            Scalar(conn, "SELECT COALESCE(SUM(QuantityRemaining), 0) FROM MedicineBatches;"),
            Text(conn, "SELECT COALESCE(group_concat(InvoiceNumber, ','), '') FROM (SELECT InvoiceNumber FROM Sales ORDER BY Id);"),
            Text(conn, "SELECT COALESCE(group_concat(InvoiceNumber, ','), '') FROM (SELECT InvoiceNumber FROM Purchases ORDER BY Id);"),
            Text(conn, "SELECT COALESCE(group_concat(ReturnNumber, ','), '') FROM (SELECT ReturnNumber FROM SaleReturns ORDER BY Id);"),
            Text(conn, "SELECT COALESCE(group_concat(ReturnNumber, ','), '') FROM (SELECT ReturnNumber FROM PurchaseReturns ORDER BY Id);"),
            Text(conn, "SELECT COALESCE(group_concat(VoucherNumber, ','), '') FROM (SELECT VoucherNumber FROM CashVouchers ORDER BY Id);"),
            Text(conn, "SELECT COALESCE(group_concat(TransferNumber, ','), '') FROM (SELECT TransferNumber FROM FinancialTransfers ORDER BY Id);"),
            Text(conn, "SELECT COALESCE(group_concat(EntryNumber, ','), '') FROM (SELECT EntryNumber FROM JournalEntries ORDER BY Id);"));

    private static long Scalar(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string Text(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        return cmd.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private static void Exec(SqliteConnection conn, string sql, string? id = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id is not null)
            cmd.Parameters.AddWithValue("@Id", id);
        cmd.ExecuteNonQuery();
    }
}
