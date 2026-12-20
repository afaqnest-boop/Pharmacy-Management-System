using Pharmacy.Data.Database;
using Pharmacy.Data.Demo;

static string? ArgValue(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }

    return null;
}

var dbPath = ArgValue(args, "--db") ?? SqliteConnectionFactory.GetDemoDatabasePath();
Console.WriteLine("Demo seed target DB:");
Console.WriteLine(dbPath);
Console.WriteLine("(live pharmacy.db is NOT used)");

if (args.Any(a => string.Equals(a, "--counts", StringComparison.OrdinalIgnoreCase)))
{
    // Read-only report: counts + accounting close date. Nothing is written.
    DemoSeedService.EnsureNotLiveDatabase(dbPath);
    using var conn = new SqliteConnectionFactory(dbPath).OpenConnection();
    foreach (var (label, sql) in new (string, string)[]
    {
        ("Medicines", "SELECT COUNT(*) FROM Medicines WHERE DeletedAtUtc IS NULL"),
        ("StockRows(batches)", "SELECT COUNT(*) FROM MedicineBatches"),
        ("StockUnits(حبة)", "SELECT COALESCE(SUM(QuantityRemaining),0) FROM MedicineBatches"),
        ("Purchases", "SELECT COUNT(*) FROM Purchases"),
        ("Sales", "SELECT COUNT(*) FROM Sales"),
        ("SaleReturns", "SELECT COUNT(*) FROM SaleReturns"),
        ("QuickSaleReturns", "SELECT COUNT(*) FROM QuickSaleReturns"),
        ("Customers", "SELECT COUNT(*) FROM Customers WHERE DeletedAtUtc IS NULL"),
        ("CustomersWithDebt", "SELECT COUNT(*) FROM Customers WHERE DeletedAtUtc IS NULL AND BalanceMinor > 0"),
        ("Users", "SELECT COUNT(*) FROM Users WHERE DeletedAtUtc IS NULL"),
        ("ClosedThroughBusinessDate", "SELECT Value FROM AppSettings WHERE Key = 'ClosedThroughBusinessDate'")
    })
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        try { Console.WriteLine($"  {label} = {cmd.ExecuteScalar()}"); }
        catch (Exception ex) { Console.WriteLine($"  {label} = ? ({ex.Message})"); }
    }
    return;
}

if (args.Any(a => string.Equals(a, "--reopen-period", StringComparison.OrdinalIgnoreCase)))
{
    var previous = DemoSeedService.ReopenPeriodForDemoHistory(dbPath);
    Console.WriteLine(previous is null
        ? "Accounting period already open for the demo history window."
        : $"Demo accounting close date moved back from {previous}.");
}

var report = DemoSeedService.Run(dbPath);

Console.WriteLine();
Console.WriteLine("Inserted this run:");
Console.WriteLine($"  Users:        {report.UsersInserted}");
Console.WriteLine($"  Medicines:    {report.MedicinesInserted}");
Console.WriteLine($"  Batches:      {report.BatchesInserted}");
Console.WriteLine($"  Customers:    {report.CustomersInserted}");
Console.WriteLine($"  Suppliers:    {report.SuppliersInserted}");
Console.WriteLine($"  Purchases:    {report.PurchasesInserted}");
Console.WriteLine($"  Sales:        {report.SalesInserted}");
Console.WriteLine($"  Adjustments:  {report.AdjustmentsInserted}");
Console.WriteLine($"  Returns:      {report.ReturnsInserted}");
Console.WriteLine($"  SyncOutbox:   {report.OutboxInserted}");
Console.WriteLine($"  ActivityLogs: {report.ActivityInserted}");
Console.WriteLine();
Console.WriteLine("Totals after seed:");
foreach (var (k, v) in report.TotalsAfter.OrderBy(kv => kv.Key))
    Console.WriteLine($"  {k}={v}");
Console.WriteLine();
Console.WriteLine("Login: admin / 1234  (also cashier / 1234 , cashier2 / 1234)");
Console.WriteLine("Open demo data (canonical):");
Console.WriteLine("  " + SqliteConnectionFactory.GetDemoDesktopLaunchCommand());
Console.WriteLine($"  (DB file: {dbPath})");

