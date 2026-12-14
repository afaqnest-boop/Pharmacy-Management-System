using System;
using Microsoft.Data.Sqlite;
var db = @"d:\صيدلية\artifacts\diagnose\pharmacy-trial-copy.db";
using var conn = new SqliteConnection("Data Source=" + db);
conn.Open();
string[] qs = {
"users|SELECT COUNT(*) FROM Users",
"cashiers|SELECT COUNT(*) FROM Users WHERE Role='Cashier'",
"admins|SELECT COUNT(*) FROM Users WHERE Role='Admin'",
"medicines|SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL",
"batches|SELECT COUNT(*) FROM MedicineBatches",
"expired_batches|SELECT COUNT(*) FROM MedicineBatches WHERE ExpiryDate < date('now')",
"near_expiry_30d|SELECT COUNT(*) FROM MedicineBatches WHERE ExpiryDate >= date('now') AND ExpiryDate <= date('now','+30 day')",
"customers|SELECT COUNT(*) FROM Customers",
"suppliers|SELECT COUNT(*) FROM Suppliers",
"sales|SELECT COUNT(*) FROM Sales",
"discount_sales|SELECT COUNT(*) FROM Sales WHERE DiscountMinor > 0",
"purchases|SELECT COUNT(*) FROM Purchases",
"outbox|SELECT COUNT(*) FROM SyncOutbox"
};
foreach (var q in qs) {
  var p = q.Split('|');
  using var cmd = conn.CreateCommand();
  cmd.CommandText = p[1];
  Console.WriteLine(p[0] + "=" + cmd.ExecuteScalar());
}
