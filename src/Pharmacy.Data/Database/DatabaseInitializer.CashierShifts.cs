using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Entities;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int CashierShiftsMigrationVersion = 41;

    /// <summary>
    /// Cashier boxes, shifts and handover vouchers. Only new tables: no existing row, balance or user workflow changes
    /// until the manager activates a cashier. CashierBoxes.FloatMinor and the RetainedMinor columns come from an earlier
    /// rule that let change money stay after closing; nothing writes an amount to them now.
    /// </summary>
    private static void ApplyMigration41(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        var before = SnapshotFinancialAndStockChecksum(conn, tx);
        Run(conn, tx, """
            CREATE TABLE IF NOT EXISTS CashierBoxes (
                Id TEXT PRIMARY KEY,
                FinancialAccountId TEXT NOT NULL UNIQUE REFERENCES FinancialAccounts(Id),
                CurrencyCode TEXT NOT NULL,
                MainFinancialAccountId TEXT NOT NULL REFERENCES FinancialAccounts(Id),
                FloatMinor INTEGER NOT NULL DEFAULT 0 CHECK (FloatMinor >= 0),
                IsActive INTEGER NOT NULL DEFAULT 1,
                ClientRequestId TEXT NOT NULL UNIQUE,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CreatedByUserId TEXT NOT NULL REFERENCES Users(Id),
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                CHECK (FinancialAccountId <> MainFinancialAccountId)
            );

            CREATE TABLE IF NOT EXISTS CashierBoxAssignments (
                Id TEXT PRIMARY KEY,
                BoxId TEXT NOT NULL REFERENCES CashierBoxes(Id),
                UserId TEXT NOT NULL REFERENCES Users(Id),
                CurrencyCode TEXT NOT NULL,
                AssignedAtUtc TEXT NOT NULL,
                AssignedByUserId TEXT NOT NULL REFERENCES Users(Id),
                EndedAtUtc TEXT NULL,
                EndedByUserId TEXT NULL REFERENCES Users(Id)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_CashierBoxAssignments_Box ON CashierBoxAssignments(BoxId) WHERE EndedAtUtc IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS UX_CashierBoxAssignments_UserCurrency ON CashierBoxAssignments(UserId, CurrencyCode) WHERE EndedAtUtc IS NULL;

            CREATE TABLE IF NOT EXISTS CashierProfiles (
                UserId TEXT PRIMARY KEY REFERENCES Users(Id),
                IsActive INTEGER NOT NULL,
                ChangedAtUtc TEXT NOT NULL,
                ChangedByUserId TEXT NOT NULL REFERENCES Users(Id),
                RowVersion INTEGER NOT NULL DEFAULT 1
            );

            CREATE TABLE IF NOT EXISTS CashierShifts (
                Id TEXT PRIMARY KEY,
                ShiftNumber TEXT NOT NULL UNIQUE,
                CashierUserId TEXT NOT NULL REFERENCES Users(Id),
                DeviceId TEXT NOT NULL,
                BusinessDate TEXT NOT NULL,
                OpenedAtUtc TEXT NOT NULL,
                Status TEXT NOT NULL CHECK (Status IN ('Open', 'Closed')),
                ClosedAtUtc TEXT NULL,
                ClosedByUserId TEXT NULL REFERENCES Users(Id),
                CashierNotes TEXT NULL,
                SummaryJson TEXT NULL,
                OpenRequestId TEXT NOT NULL UNIQUE,
                CloseRequestId TEXT NULL UNIQUE,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CHECK ((Status = 'Open') = (ClosedAtUtc IS NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_CashierShifts_OneOpen ON CashierShifts(CashierUserId) WHERE Status = 'Open';
            CREATE INDEX IF NOT EXISTS IX_CashierShifts_Opened ON CashierShifts(OpenedAtUtc);

            CREATE TABLE IF NOT EXISTS CashierShiftBoxes (
                ShiftId TEXT NOT NULL REFERENCES CashierShifts(Id),
                BoxId TEXT NOT NULL REFERENCES CashierBoxes(Id),
                CurrencyCode TEXT NOT NULL,
                OpeningMinor INTEGER NOT NULL CHECK (OpeningMinor >= 0),
                ExpectedMinor INTEGER NULL,
                CountedMinor INTEGER NULL,
                DifferenceMinor INTEGER NULL,
                DifferenceReason TEXT NULL,
                RetainedMinor INTEGER NOT NULL DEFAULT 0,
                BookMinor INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (ShiftId, BoxId)
            );
            CREATE INDEX IF NOT EXISTS IX_CashierShiftBoxes_Box ON CashierShiftBoxes(BoxId);

            CREATE TABLE IF NOT EXISTS CashierShiftEntries (
                JournalEntryId TEXT PRIMARY KEY REFERENCES JournalEntries(Id),
                ShiftId TEXT NOT NULL REFERENCES CashierShifts(Id),
                LinkedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CashierShiftEntries_Shift ON CashierShiftEntries(ShiftId);

            CREATE TABLE IF NOT EXISTS ShiftHandovers (
                Id TEXT PRIMARY KEY,
                VoucherNumber TEXT NOT NULL UNIQUE,
                ShiftId TEXT NOT NULL REFERENCES CashierShifts(Id),
                CashierUserId TEXT NOT NULL REFERENCES Users(Id),
                RevisionNo INTEGER NOT NULL,
                ReplacesHandoverId TEXT NULL UNIQUE REFERENCES ShiftHandovers(Id),
                Status TEXT NOT NULL CHECK (Status IN ('Pending', 'Approved', 'Returned')),
                SubmittedAtUtc TEXT NOT NULL,
                SubmittedByUserId TEXT NOT NULL REFERENCES Users(Id),
                CashierNotes TEXT NULL,
                DecidedAtUtc TEXT NULL,
                DecidedByUserId TEXT NULL REFERENCES Users(Id),
                DecisionNotes TEXT NULL,
                JournalEntryId TEXT NULL UNIQUE REFERENCES JournalEntries(Id),
                ClientRequestId TEXT NOT NULL UNIQUE,
                DecisionRequestId TEXT NULL UNIQUE,
                RowVersion INTEGER NOT NULL DEFAULT 1,
                CHECK ((Status = 'Pending') = (DecidedAtUtc IS NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_ShiftHandovers_OneLive ON ShiftHandovers(ShiftId) WHERE Status <> 'Returned';
            CREATE INDEX IF NOT EXISTS IX_ShiftHandovers_Pending ON ShiftHandovers(SubmittedAtUtc) WHERE Status = 'Pending';
            CREATE INDEX IF NOT EXISTS IX_ShiftHandovers_Shift ON ShiftHandovers(ShiftId, RevisionNo);

            CREATE TABLE IF NOT EXISTS ShiftHandoverLines (
                HandoverId TEXT NOT NULL REFERENCES ShiftHandovers(Id),
                BoxId TEXT NOT NULL REFERENCES CashierBoxes(Id),
                CurrencyCode TEXT NOT NULL,
                ExpectedMinor INTEGER NOT NULL,
                CountedMinor INTEGER NOT NULL CHECK (CountedMinor >= 0),
                DifferenceMinor INTEGER NOT NULL,
                DifferenceReason TEXT NULL,
                RetainedMinor INTEGER NOT NULL CHECK (RetainedMinor >= 0),
                BookMinor INTEGER NOT NULL CHECK (BookMinor >= 0),
                HandoverMinor INTEGER NOT NULL CHECK (HandoverMinor >= 0),
                ReceivedMinor INTEGER NULL CHECK (ReceivedMinor >= 0),
                MainFinancialAccountId TEXT NULL REFERENCES FinancialAccounts(Id),
                PRIMARY KEY (HandoverId, BoxId)
            );

            CREATE TABLE IF NOT EXISTS CashierEvents (
                Id TEXT PRIMARY KEY,
                EventType TEXT NOT NULL,
                UserId TEXT NOT NULL REFERENCES Users(Id),
                OccurredAtUtc TEXT NOT NULL,
                CashierUserId TEXT NULL REFERENCES Users(Id),
                BoxId TEXT NULL REFERENCES CashierBoxes(Id),
                ShiftId TEXT NULL REFERENCES CashierShifts(Id),
                HandoverId TEXT NULL REFERENCES ShiftHandovers(Id),
                PreviousStatus TEXT NULL,
                NewStatus TEXT NULL,
                Notes TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CashierEvents_Shift ON CashierEvents(ShiftId);

            CREATE TRIGGER IF NOT EXISTS TR_CashierShifts_NoDelete BEFORE DELETE ON CashierShifts
            BEGIN SELECT RAISE(ABORT, 'لا تُحذف الورديات.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierShifts_ClosedLocked BEFORE UPDATE ON CashierShifts WHEN OLD.Status = 'Closed'
            BEGIN SELECT RAISE(ABORT, 'الوردية المغلقة لا تُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierShifts_IdentityLocked
            BEFORE UPDATE OF Id, ShiftNumber, CashierUserId, OpenedAtUtc, BusinessDate, OpenRequestId ON CashierShifts
            BEGIN SELECT RAISE(ABORT, 'بيانات فتح الوردية لا تُعدَّل.'); END;

            CREATE TRIGGER IF NOT EXISTS TR_CashierShiftBoxes_NoDelete BEFORE DELETE ON CashierShiftBoxes
            BEGIN SELECT RAISE(ABORT, 'لا تُحذف أرصدة الورديات.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierShiftBoxes_ClosedLocked BEFORE UPDATE ON CashierShiftBoxes
            WHEN (SELECT Status FROM CashierShifts WHERE Id = OLD.ShiftId) = 'Closed'
            BEGIN SELECT RAISE(ABORT, 'أرصدة الوردية المغلقة لا تُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierShiftBoxes_NoLateInsert BEFORE INSERT ON CashierShiftBoxes
            WHEN (SELECT Status FROM CashierShifts WHERE Id = NEW.ShiftId) = 'Closed'
            BEGIN SELECT RAISE(ABORT, 'الوردية المغلقة لا تقبل صناديق جديدة.'); END;

            CREATE TRIGGER IF NOT EXISTS TR_CashierShiftEntries_NoLateInsert BEFORE INSERT ON CashierShiftEntries
            WHEN (SELECT Status FROM CashierShifts WHERE Id = NEW.ShiftId) = 'Closed'
            BEGIN SELECT RAISE(ABORT, 'الوردية المغلقة لا تقبل حركات جديدة.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierShiftEntries_NoUpdate BEFORE UPDATE ON CashierShiftEntries
            BEGIN SELECT RAISE(ABORT, 'حركات الوردية لا تُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierShiftEntries_NoDelete BEFORE DELETE ON CashierShiftEntries
            BEGIN SELECT RAISE(ABORT, 'حركات الوردية لا تُحذف.'); END;

            CREATE TRIGGER IF NOT EXISTS TR_ShiftHandovers_NoDelete BEFORE DELETE ON ShiftHandovers
            BEGIN SELECT RAISE(ABORT, 'لا تُحذف سندات التسليم.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_ShiftHandovers_DecidedLocked BEFORE UPDATE ON ShiftHandovers WHEN OLD.Status <> 'Pending'
            BEGIN SELECT RAISE(ABORT, 'سند التسليم بعد البت فيه لا يُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_ShiftHandovers_IdentityLocked
            BEFORE UPDATE OF Id, VoucherNumber, ShiftId, CashierUserId, RevisionNo, ReplacesHandoverId, SubmittedAtUtc, SubmittedByUserId, CashierNotes, ClientRequestId ON ShiftHandovers
            BEGIN SELECT RAISE(ABORT, 'بيانات سند التسليم لا تُعدَّل.'); END;

            CREATE TRIGGER IF NOT EXISTS TR_ShiftHandoverLines_NoDelete BEFORE DELETE ON ShiftHandoverLines
            BEGIN SELECT RAISE(ABORT, 'لا تُحذف مبالغ سند التسليم.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_ShiftHandoverLines_AmountsLocked
            BEFORE UPDATE OF HandoverId, BoxId, CurrencyCode, ExpectedMinor, CountedMinor, DifferenceMinor, DifferenceReason, RetainedMinor, BookMinor, HandoverMinor ON ShiftHandoverLines
            BEGIN SELECT RAISE(ABORT, 'مبالغ سند التسليم لا تُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_ShiftHandoverLines_DecidedLocked BEFORE UPDATE ON ShiftHandoverLines
            WHEN (SELECT Status FROM ShiftHandovers WHERE Id = OLD.HandoverId) <> 'Pending'
            BEGIN SELECT RAISE(ABORT, 'سند التسليم بعد البت فيه لا يُعدَّل.'); END;

            CREATE TRIGGER IF NOT EXISTS TR_CashierEvents_NoUpdate BEFORE UPDATE ON CashierEvents
            BEGIN SELECT RAISE(ABORT, 'سجل الورديات لا يُعدَّل.'); END;
            CREATE TRIGGER IF NOT EXISTS TR_CashierEvents_NoDelete BEFORE DELETE ON CashierEvents
            BEGIN SELECT RAISE(ABORT, 'سجل الورديات لا يُحذف.'); END;
            """);

        // The new screen is for the manager. Accounts without stored tabs get it from the role defaults.
        if (ColumnExists(conn, tx, "Users", "AllowedTabs"))
            Run(conn, tx, $"""
                UPDATE Users SET AllowedTabs = AllowedTabs || ',{AppNavKeys.CashierBoxes}'
                WHERE Role = '{UserRoles.Admin}' COLLATE NOCASE
                  AND TRIM(COALESCE(AllowedTabs, '')) <> ''
                  AND ',' || REPLACE(AllowedTabs, ' ', '') || ',' NOT LIKE '%,{AppNavKeys.CashierBoxes},%';
                """);

        if (before != SnapshotFinancialAndStockChecksum(conn, tx))
            throw new InvalidOperationException("تغيّرت الأرصدة أثناء ترقية صناديق الكاشير. أُلغيت الترقية.");

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (41, 'CashierShifts', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
