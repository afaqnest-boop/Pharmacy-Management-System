using Microsoft.Data.Sqlite;
var db = Environment.GetEnvironmentVariable("PHARM_DB")!;
using var conn = new SqliteConnection($"Data Source={db}");
conn.Open();
using (var c = conn.CreateCommand()) { c.CommandText = "SELECT COUNT(*) FROM SyncOutbox"; Console.WriteLine("before="+c.ExecuteScalar()); }
using var tx = conn.BeginTransaction();
for (int i = 0; i < 12; i++) {
  using var cmd = conn.CreateCommand();
  cmd.Transaction = tx;
  cmd.CommandText = @"INSERT INTO SyncOutbox (EventId, AggregateType, AggregateId, Operation, SchemaVersion, PayloadJson, CreatedAtUtc, Status, RetryCount)
    VALUES (@e, 'Medicine', @a, 'Upsert', 1, '{}', @t, 'Pending', 0)";
  cmd.Parameters.AddWithValue("@e", Guid.NewGuid().ToString("D"));
  cmd.Parameters.AddWithValue("@a", "seed-demo-" + i);
  cmd.Parameters.AddWithValue("@t", DateTime.UtcNow.AddMinutes(-i).ToString("o"));
  cmd.ExecuteNonQuery();
}
tx.Commit();
using (var c = conn.CreateCommand()) { c.CommandText = "SELECT COUNT(*) FROM SyncOutbox"; Console.WriteLine("after="+c.ExecuteScalar()); }
