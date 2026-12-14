using Microsoft.Data.Sqlite;
var db = Environment.GetEnvironmentVariable("PHARM_DB")!;
using var c = new SqliteConnection("Data Source="+db);
c.Open();
using var cmd = c.CreateCommand();
cmd.CommandText = @"INSERT INTO AppSettings(Key,Value,IsEncrypted,UpdatedAtUtc) VALUES('FirstRunCompleted','true',0,datetime('now'))
ON CONFLICT(Key) DO UPDATE SET Value='true', UpdatedAtUtc=datetime('now');";
Console.WriteLine("rows="+cmd.ExecuteNonQuery());
