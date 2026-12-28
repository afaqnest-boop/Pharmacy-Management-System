using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pharmacy.Core.Common;
using Pharmacy.Core.Sync;

namespace Pharmacy.Data.Database;

public sealed class SqliteUnitOfWork
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly SqliteConnectionFactory _factory;

    /// <summary>
    /// Raised on the calling thread after a transaction was committed, never for one that was rolled back.
    /// Handlers must return at once.
    /// </summary>
    public event Action? Committed;

    public SqliteUnitOfWork(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    public void Execute(Action<SqliteConnection, SqliteTransaction> work)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            work(conn, tx);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        OnCommitted();
    }

    public T Execute<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        T result;
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            result = work(conn, tx);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        OnCommitted();
        return result;
    }

    /// <summary>
    /// Takes the SQLite write lock before any read, so a stock movement cannot commit
    /// between a snapshot read and the write that depends on it.
    /// </summary>
    public void ExecuteImmediate(Action<SqliteConnection, SqliteTransaction> work)
    {
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            work(conn, tx);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        OnCommitted();
    }

    public T ExecuteImmediate<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        T result;
        using var conn = _factory.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            result = work(conn, tx);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        OnCommitted();
        return result;
    }

    /// <summary>The data is saved: whatever a listener does, the caller must not see a failed operation.</summary>
    private void OnCommitted()
    {
        try { Committed?.Invoke(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Commit listener failed: " + ex.Message); }
    }

    public static void EnqueueOutbox(
        SqliteConnection conn,
        SqliteTransaction tx,
        string aggregateType,
        string aggregateId,
        string operation,
        object payload,
        int schemaVersion = 1)
    {
        var now = UtcClock.NowIso();
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO SyncOutbox (
                EventId, AggregateType, AggregateId, Operation,
                SchemaVersion, PayloadJson, CreatedAtUtc, Status, RetryCount
            )
            VALUES (
                @EventId, @AggregateType, @AggregateId, @Operation,
                @SchemaVersion, @PayloadJson, @CreatedAtUtc, @Status, 0
            );
            """;
        cmd.Parameters.AddWithValue("@EventId", Guid.NewGuid().ToString("D"));
        cmd.Parameters.AddWithValue("@AggregateType", aggregateType);
        cmd.Parameters.AddWithValue("@AggregateId", aggregateId);
        cmd.Parameters.AddWithValue("@Operation", operation);
        cmd.Parameters.AddWithValue("@SchemaVersion", schemaVersion);
        cmd.Parameters.AddWithValue("@PayloadJson", json);
        cmd.Parameters.AddWithValue("@CreatedAtUtc", now);
        cmd.Parameters.AddWithValue("@Status", SyncOutboxStatus.Pending);
        cmd.ExecuteNonQuery();
    }

    public static long NextSequence(SqliteConnection conn, SqliteTransaction tx, string sequenceName)
    {
        using var upsert = conn.CreateCommand();
        upsert.Transaction = tx;
        upsert.CommandText = """
            INSERT INTO LocalSequences (Name, CurrentValue)
            VALUES (@Name, 1)
            ON CONFLICT(Name) DO UPDATE SET CurrentValue = CurrentValue + 1
            RETURNING CurrentValue;
            """;
        upsert.Parameters.AddWithValue("@Name", sequenceName);
        return Convert.ToInt64(upsert.ExecuteScalar());
    }

    public static (string PharmacyId, string DeviceId, string DeviceCode) GetSyncIdentity(
        SqliteConnection conn,
        SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT PharmacyId, DeviceId, DeviceCode FROM SyncState WHERE Id = 1;";
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            return (reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }

        return (Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), "D01");
    }
}
