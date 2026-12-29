using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Data.Accounting;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int CashierFloatsMigrationVersion = 42;

    /// <summary>
    /// One row per opening float the manager approved: reserved for a coming shift, then used by exactly one, or cancelled.
    /// Floats recorded before this version are listed from their transfers; no amount or entry changes.
    /// </summary>
    private static void ApplyMigration42(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        var before = SnapshotFinancialAndStockChecksum(conn, tx);
        Run(conn, tx, $"""
            CREATE TABLE IF NOT EXISTS CashierFloats (
                Id TEXT PRIMARY KEY,
                TransferId TEXT NOT NULL UNIQUE REFERENCES FinancialTransfers(Id),
                CashierUserId TEXT NOT NULL REFERENCES Users(Id),
                BoxId TEXT NOT NULL REFERENCES CashierBoxes(Id),
                CurrencyCode TEXT NOT NULL,
                AmountMinor INTEGER NOT NULL CHECK (AmountMinor > 0),
                ApprovedByUserId TEXT NOT NULL REFERENCES Users(Id),
                ApprovedAtUtc TEXT NOT NULL,
                ShiftId TEXT NULL REFERENCES CashierShifts(Id),
                UsedAtUtc TEXT NULL,
                CancelledByUserId TEXT NULL REFERENCES Users(Id),
                CancelledAtUtc TEXT NULL,
                CHECK ((ShiftId IS NULL) = (UsedAtUtc IS NULL)),
                CHECK ((CancelledByUserId IS NULL) = (CancelledAtUtc IS NULL)),
                CHECK (ShiftId IS NULL OR CancelledAtUtc IS NULL)
            );
            CREATE INDEX IF NOT EXISTS IX_CashierFloats_Shift ON CashierFloats(ShiftId);
            CREATE INDEX IF NOT EXISTS IX_CashierFloats_Waiting ON CashierFloats(BoxId, ApprovedAtUtc) WHERE ShiftId IS NULL AND CancelledAtUtc IS NULL;

            INSERT INTO CashierFloats (Id, TransferId, CashierUserId, BoxId, CurrencyCode, AmountMinor, ApprovedByUserId, ApprovedAtUtc, ShiftId, UsedAtUtc)
            SELECT lower(hex(randomblob(16))), x.Id, COALESCE(s.CashierUserId, x.Holder), x.BoxId, x.CurrencyCode, x.AmountMinor, x.ResponsibleUserId,
                   x.CreatedAtUtc, s.Id, s.OpenedAtUtc
            FROM (SELECT t.Id, t.AmountMinor, t.ResponsibleUserId, t.CreatedAtUtc, b.Id AS BoxId, b.CurrencyCode, g.UserId AS Holder,
                         (SELECT o.Id FROM CashierShifts o INNER JOIN CashierShiftBoxes sb ON sb.ShiftId = o.Id
                          WHERE sb.BoxId = b.Id AND o.OpenedAtUtc >= t.CreatedAtUtc ORDER BY o.OpenedAtUtc LIMIT 1) AS UsedBy
                  FROM FinancialTransfers t
                  INNER JOIN CashierBoxes b ON b.FinancialAccountId = t.ToFinancialAccountId
                  LEFT JOIN CashierBoxAssignments g ON g.BoxId = b.Id AND g.EndedAtUtc IS NULL
                  WHERE NOT EXISTS (SELECT 1 FROM CashierShiftEntries k WHERE k.JournalEntryId = t.JournalEntryId)
                    AND NOT EXISTS (SELECT 1 FROM CashierFloats c WHERE c.TransferId = t.Id)) x
            LEFT JOIN CashierShifts s ON s.Id = x.UsedBy
            WHERE COALESCE(s.CashierUserId, x.Holder) IS NOT NULL;

            -- Partly taken back before it was used: the rest stays plain cash that the manager must take back first.
            DELETE FROM CashierFloats WHERE ShiftId IS NULL AND CancelledAtUtc IS NULL
              AND BoxId IN (SELECT b.Id FROM CashierBoxes b WHERE {CashierCustody.AvailableSql} < 0);

            CREATE TRIGGER IF NOT EXISTS TR_CashierFloats_NoDelete BEFORE DELETE ON CashierFloats
            BEGIN SELECT RAISE(ABORT, 'لا تُحذف العهد.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierFloats_IdentityLocked
            BEFORE UPDATE OF Id, TransferId, CashierUserId, BoxId, CurrencyCode, AmountMinor, ApprovedByUserId, ApprovedAtUtc ON CashierFloats
            BEGIN SELECT RAISE(ABORT, 'بيانات العهدة المعتمدة لا تُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierFloats_UsedOnce BEFORE UPDATE ON CashierFloats
            WHEN OLD.ShiftId IS NOT NULL OR OLD.CancelledAtUtc IS NOT NULL
            BEGIN SELECT RAISE(ABORT, 'العهدة مستخدمة أو ملغاة، ولا تُستخدم مرة أخرى.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierFloats_OnePerShiftBox BEFORE UPDATE OF ShiftId ON CashierFloats
            WHEN NEW.ShiftId IS NOT NULL AND EXISTS (SELECT 1 FROM CashierFloats c WHERE c.ShiftId = NEW.ShiftId AND c.BoxId = NEW.BoxId)
            BEGIN SELECT RAISE(ABORT, 'لهذه الوردية عهدة افتتاحية في هذا الصندوق.'); END;
            """);

        if (before != SnapshotFinancialAndStockChecksum(conn, tx))
            throw new InvalidOperationException("تغيّرت الأرصدة أثناء ترقية عهد الكاشير. أُلغيت الترقية.");
        Run(conn, tx, $"INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (42, 'CashierFloats', '{UtcClock.NowIso()}');");
        tx.Commit();
    }
}
