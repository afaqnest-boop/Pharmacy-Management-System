using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;
using Pharmacy.Core.Sales;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    /// <summary>
    /// Adds invoice-less customer returns and their sale-line allocations.
    /// Does not change invoices, existing returns, stock, or payments.
    /// </summary>
    private static void ApplyMigration20(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        try
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    CREATE TABLE QuickSaleReturns (
                        Id TEXT PRIMARY KEY,
                        ReturnNumber TEXT NOT NULL,
                        ClientRequestId TEXT NULL,
                        ReturnDateUtc TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        RecordedByUserId TEXT NOT NULL,
                        ReturnReason TEXT NOT NULL,
                        MerchandiseValueMinor INTEGER NOT NULL CHECK (MerchandiseValueMinor >= 0),
                        DebtCancelledMinor INTEGER NOT NULL CHECK (DebtCancelledMinor >= 0),
                        RefundMinor INTEGER NOT NULL CHECK (RefundMinor >= 0),
                        RefundMethod TEXT NULL,
                        CHECK (MerchandiseValueMinor = DebtCancelledMinor + RefundMinor),
                        CHECK (RefundMethod IS NULL OR RefundMethod IN (
                            '{PaymentMethods.Cash}', '{PaymentMethods.Card}',
                            '{PaymentMethods.BankTransfer}', '{PaymentMethods.Other}')),
                        CHECK (RefundMinor = 0 OR RefundMethod IS NOT NULL),
                        FOREIGN KEY (RecordedByUserId) REFERENCES Users(Id)
                    );

                    CREATE UNIQUE INDEX UX_QuickSaleReturns_ReturnNumber
                        ON QuickSaleReturns(ReturnNumber);
                    CREATE UNIQUE INDEX UX_QuickSaleReturns_ClientRequestId
                        ON QuickSaleReturns(ClientRequestId)
                        WHERE ClientRequestId IS NOT NULL;

                    CREATE TABLE QuickSaleReturnItems (
                        Id TEXT PRIMARY KEY,
                        QuickSaleReturnId TEXT NOT NULL,
                        Quantity INTEGER NOT NULL CHECK (Quantity > 0),
                        ValueMinor INTEGER NOT NULL CHECK (ValueMinor >= 0),
                        Disposition TEXT NOT NULL,
                        WriteOffReason TEXT NULL,
                        MedicineId TEXT NOT NULL,
                        MedicineArabicName TEXT NOT NULL,
                        BatchId TEXT NULL,
                        BatchNumber TEXT NULL,
                        ExpiryDate TEXT NULL,
                        UnitCostMinor INTEGER NOT NULL CHECK (UnitCostMinor >= 0),
                        CHECK (
                            (Disposition = '{SaleReturnDispositions.Resellable}' AND WriteOffReason IS NULL)
                            OR (Disposition = '{SaleReturnDispositions.WriteOff}' AND WriteOffReason IN (
                                '{SaleReturnWriteOffReasons.Expired}',
                                '{SaleReturnWriteOffReasons.Damaged}',
                                '{SaleReturnWriteOffReasons.Unfit}'))
                        ),
                        FOREIGN KEY (QuickSaleReturnId) REFERENCES QuickSaleReturns(Id),
                        FOREIGN KEY (MedicineId) REFERENCES Medicines(Id),
                        FOREIGN KEY (BatchId) REFERENCES MedicineBatches(Id)
                    );

                    CREATE INDEX IX_QuickSaleReturnItems_ReturnId
                        ON QuickSaleReturnItems(QuickSaleReturnId);

                    CREATE TABLE QuickSaleReturnAllocations (
                        Id TEXT PRIMARY KEY,
                        QuickSaleReturnId TEXT NOT NULL,
                        QuickSaleReturnItemId TEXT NOT NULL,
                        SaleId TEXT NOT NULL,
                        SaleItemId TEXT NOT NULL,
                        Quantity INTEGER NOT NULL CHECK (Quantity > 0),
                        ValueMinor INTEGER NOT NULL CHECK (ValueMinor >= 0),
                        UnitCostMinor INTEGER NOT NULL CHECK (UnitCostMinor >= 0),
                        FOREIGN KEY (QuickSaleReturnId) REFERENCES QuickSaleReturns(Id),
                        FOREIGN KEY (QuickSaleReturnItemId) REFERENCES QuickSaleReturnItems(Id),
                        FOREIGN KEY (SaleId) REFERENCES Sales(Id),
                        FOREIGN KEY (SaleItemId) REFERENCES SaleItems(Id)
                    );

                    CREATE INDEX IX_QuickSaleReturnAllocations_SaleItemId
                        ON QuickSaleReturnAllocations(SaleItemId);
                    CREATE INDEX IX_QuickSaleReturnAllocations_SaleId
                        ON QuickSaleReturnAllocations(SaleId);

                    CREATE TABLE QuickSaleReturnSales (
                        QuickSaleReturnId TEXT NOT NULL,
                        SaleId TEXT NOT NULL,
                        CustomerId TEXT NULL,
                        MerchandiseValueMinor INTEGER NOT NULL CHECK (MerchandiseValueMinor >= 0),
                        DebtCancelledMinor INTEGER NOT NULL CHECK (DebtCancelledMinor >= 0),
                        RefundMinor INTEGER NOT NULL CHECK (RefundMinor >= 0),
                        CHECK (MerchandiseValueMinor = DebtCancelledMinor + RefundMinor),
                        PRIMARY KEY (QuickSaleReturnId, SaleId),
                        FOREIGN KEY (QuickSaleReturnId) REFERENCES QuickSaleReturns(Id),
                        FOREIGN KEY (SaleId) REFERENCES Sales(Id),
                        FOREIGN KEY (CustomerId) REFERENCES Customers(Id)
                    );

                    CREATE INDEX IX_QuickSaleReturnSales_SaleId
                        ON QuickSaleReturnSales(SaleId);
                    """;
                cmd.ExecuteNonQuery();
            }

            foreach (var table in new[] { "QuickSaleReturns", "QuickSaleReturnItems", "QuickSaleReturnAllocations", "QuickSaleReturnSales" })
            {
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = $"PRAGMA foreign_key_check({table});";
                using var problems = check.ExecuteReader();
                if (problems.Read())
                    throw new InvalidOperationException("فشل التحقق من علاقات المرتجع السريع. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (20, 'QuickSaleReturns', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    /// <summary>
    /// Allows optional customer-debt cancellation on quick returns.
    /// Does not change invoices, payments, stock, or existing return amounts.
    /// </summary>
    private static void ApplyMigration21(SqliteConnection conn)
    {
        using (var fkOff = conn.CreateCommand())
        {
            fkOff.CommandText = "PRAGMA foreign_keys = OFF;";
            fkOff.ExecuteNonQuery();
        }

        using var tx = conn.BeginTransaction();
        try
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    ALTER TABLE QuickSaleReturns ADD COLUMN ApplyDebtCancellation INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE QuickSaleReturns ADD COLUMN CustomerId TEXT NULL;

                    CREATE TABLE QuickSaleReturnSales_new (
                        QuickSaleReturnId TEXT NOT NULL,
                        SaleId TEXT NOT NULL,
                        CustomerId TEXT NULL,
                        MerchandiseValueMinor INTEGER NOT NULL CHECK (MerchandiseValueMinor >= 0),
                        DebtCancelledMinor INTEGER NOT NULL CHECK (DebtCancelledMinor >= 0),
                        RefundMinor INTEGER NOT NULL CHECK (RefundMinor >= 0),
                        CHECK (
                            MerchandiseValueMinor = DebtCancelledMinor + RefundMinor
                            OR (MerchandiseValueMinor = 0 AND RefundMinor = 0 AND DebtCancelledMinor > 0)
                        ),
                        PRIMARY KEY (QuickSaleReturnId, SaleId),
                        FOREIGN KEY (QuickSaleReturnId) REFERENCES QuickSaleReturns(Id),
                        FOREIGN KEY (SaleId) REFERENCES Sales(Id),
                        FOREIGN KEY (CustomerId) REFERENCES Customers(Id)
                    );

                    INSERT INTO QuickSaleReturnSales_new (
                        QuickSaleReturnId, SaleId, CustomerId, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor)
                    SELECT QuickSaleReturnId, SaleId, CustomerId, MerchandiseValueMinor, DebtCancelledMinor, RefundMinor
                    FROM QuickSaleReturnSales;

                    DROP TABLE QuickSaleReturnSales;
                    ALTER TABLE QuickSaleReturnSales_new RENAME TO QuickSaleReturnSales;
                    CREATE INDEX IX_QuickSaleReturnSales_SaleId
                        ON QuickSaleReturnSales(SaleId);
                    """;
                cmd.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "Sales") && TableExists(conn, tx, "Customers"))
            {
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = "PRAGMA foreign_key_check(QuickSaleReturnSales);";
                using var problems = check.ExecuteReader();
                if (problems.Read())
                    throw new InvalidOperationException("فشل التحقق من علاقات خصم دين المرتجع السريع. تم التراجع عن الترحيل.");
            }

            using var mig = conn.CreateCommand();
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (21, 'QuickSaleReturnOptionalDebt', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        finally
        {
            using var fkOn = conn.CreateCommand();
            fkOn.CommandText = "PRAGMA foreign_keys = ON;";
            fkOn.ExecuteNonQuery();
        }
    }
}
