using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;

namespace Pharmacy.Data.Database;

public sealed partial class DatabaseInitializer
{
    public const int NotificationsMigrationVersion = 36;

    /// <summary>
    /// Notification storage only: three new tables, no existing table or row is touched. The partial unique index is
    /// what guarantees one active notification per problem; resolved rows with the same key are its history.
    /// </summary>
    private static void ApplyMigration36(SqliteConnection conn)
    {
        using var tx = conn.BeginTransaction();
        Run(conn, tx, """
            CREATE TABLE IF NOT EXISTS Notifications (
                Id TEXT PRIMARY KEY,
                NotificationKey TEXT NOT NULL,
                Type TEXT NOT NULL,
                EntityId TEXT NOT NULL,
                Severity INTEGER NOT NULL CHECK (Severity BETWEEN 0 AND 3),
                Title TEXT NOT NULL,
                Message TEXT NOT NULL,
                State TEXT NOT NULL DEFAULT 'Active' CHECK (State IN ('Active', 'Resolved')),
                RaisedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                ResolvedAtUtc TEXT NULL,
                CHECK ((State = 'Resolved') = (ResolvedAtUtc IS NOT NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_Notifications_ActiveKey
                ON Notifications(NotificationKey) WHERE State = 'Active';
            CREATE INDEX IF NOT EXISTS IX_Notifications_State_Raised
                ON Notifications(State, RaisedAtUtc);

            CREATE TABLE IF NOT EXISTS NotificationReads (
                NotificationId TEXT NOT NULL,
                UserId TEXT NOT NULL,
                ReadAtUtc TEXT NOT NULL,
                PRIMARY KEY (NotificationId, UserId),
                FOREIGN KEY (NotificationId) REFERENCES Notifications(Id) ON DELETE CASCADE,
                FOREIGN KEY (UserId) REFERENCES Users(Id)
            ) WITHOUT ROWID;

            -- Already shown as a Windows notification, so a restart does not show it again.
            CREATE TABLE IF NOT EXISTS NotificationToasts (
                NotificationId TEXT NOT NULL,
                UserId TEXT NOT NULL,
                ShownAtUtc TEXT NOT NULL,
                PRIMARY KEY (NotificationId, UserId),
                FOREIGN KEY (NotificationId) REFERENCES Notifications(Id) ON DELETE CASCADE,
                FOREIGN KEY (UserId) REFERENCES Users(Id)
            ) WITHOUT ROWID;
            """);

        using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc) VALUES (36, 'Notifications', @Now);";
            mig.Parameters.AddWithValue("@Now", UtcClock.NowIso());
            mig.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
